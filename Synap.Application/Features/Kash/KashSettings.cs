using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Kash;

public static class KashErrors
{
    public static readonly Error NotConfigured = Error.Validation("Este Synap no tiene Kash configurado.");
    public static readonly Error TokenInvalid = Error.Validation("Eso no parece un token de Kash. Cópialo entero, tal como te lo dio Kash.");
    public static readonly Error TokenRejected = Error.Validation("Kash ha rechazado el token. Crea uno nuevo en Kash y pégalo aquí.");
    public static readonly Error Unreachable = Error.Validation("No se ha podido comprobar el token con Kash. No se ha guardado; inténtalo más tarde.");
    public static readonly Error NotConnected = Error.Validation("Conecta primero tu cuenta de Kash.");
}

/// <summary>El bloque «kash» de la configuración: nunca el token, solo sus cuatro últimos caracteres.</summary>
public sealed record KashSettingsResponse(bool Available, KashConnectionStatus? Connection)
{
    public static KashSettingsResponse From(KashOptions options, KashConnection? connection) => new(
        options.IsConfigured,
        connection is null || !options.IsConfigured
            ? null
            : new KashConnectionStatus(
                connection.TokenLast4, connection.ConnectedAt, connection.NeedsReconnectSince is not null,
                connection.InBriefing, connection.InAssistant));
}

public sealed record KashConnectionStatus(string TokenLast4, DateTime ConnectedAt, bool NeedsReconnect, bool InBriefing, bool InAssistant);

/// <summary>
/// Conecta Kash tras comprobar el token con una lectura real. Si algo falla, la conexión anterior
/// queda como estaba (specs/conexion-kash «Conectar Kash con un token personal»).
/// </summary>
public sealed record ConnectKashCommand(string? Token) : ICommand<KashSettingsResponse>
{
    // Un record escribe sus campos en ToString(): así el token no llega a un registro por descuido.
    public override string ToString() => nameof(ConnectKashCommand);
}

public sealed class ConnectKashCommandHandler : ICommandHandler<ConnectKashCommand, KashSettingsResponse>
{
    private readonly IKashConnectionRepository _connections;
    private readonly IKashClient _client;
    private readonly ISecretProtector _protector;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;
    private readonly KashOptions _options;
    private readonly ILogger<ConnectKashCommandHandler> _logger;

    public ConnectKashCommandHandler(
        IKashConnectionRepository connections,
        IKashClient client,
        ISecretProtector protector,
        IUnitOfWork unitOfWork,
        IUserContext userContext,
        IOptions<KashOptions> options,
        ILogger<ConnectKashCommandHandler> logger)
    {
        _connections = connections;
        _client = client;
        _protector = protector;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<Result<KashSettingsResponse>> Handle(ConnectKashCommand request, CancellationToken cancellationToken)
    {
        if (!_options.IsConfigured)
        {
            return Result.Failure<KashSettingsResponse>(KashErrors.NotConfigured);
        }

        // Va en una cabecera HTTP: solo caracteres visibles. El mínimo evita que los cuatro últimos
        // caracteres que se muestran digan demasiado de él.
        var token = request.Token?.Trim() ?? string.Empty;
        if (token.Length is < 16 or > 512 || token.Any(c => c is < '!' or > '~'))
        {
            return Result.Failure<KashSettingsResponse>(KashErrors.TokenInvalid);
        }

        var userId = _userContext.RequireUserId();
        var now = DateTime.UtcNow;

        switch (await _client.ReadNoticesAsync(token, DateOnly.FromDateTime(now), cancellationToken))
        {
            case KashReadResult.TokenRejected:
                return Result.Failure<KashSettingsResponse>(KashErrors.TokenRejected);
            case KashReadResult.Unavailable(var cause):
                _logger.LogWarning("No se pudo comprobar el token de Kash de {UserId}: {Cause}", userId, cause);
                return Result.Failure<KashSettingsResponse>(KashErrors.Unreachable);
        }

        var connection = await _connections.GetByIdAsync(userId, cancellationToken);
        if (connection is null)
        {
            connection = KashConnection.Create(userId, _protector.Protect(token), token[^4..], now);
            _connections.Add(connection);
        }
        else
        {
            connection.ReplaceToken(_protector.Protect(token), token[^4..], now);
            _connections.Update(connection);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(KashSettingsResponse.From(_options, connection));
    }
}

/// <summary>Incluye o no los avisos, con importes, en el briefing que va por Telegram.</summary>
public sealed record SetKashBriefingCommand(bool Include) : ICommand<KashSettingsResponse>;

public sealed class SetKashBriefingCommandHandler : ICommandHandler<SetKashBriefingCommand, KashSettingsResponse>
{
    private readonly IKashConnectionRepository _connections;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;
    private readonly KashOptions _options;

    public SetKashBriefingCommandHandler(
        IKashConnectionRepository connections, IUnitOfWork unitOfWork, IUserContext userContext, IOptions<KashOptions> options)
    {
        _connections = connections;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
        _options = options.Value;
    }

    public async Task<Result<KashSettingsResponse>> Handle(SetKashBriefingCommand request, CancellationToken cancellationToken)
    {
        if (await _connections.GetByIdAsync(_userContext.RequireUserId(), cancellationToken) is not { } connection)
        {
            return Result.Failure<KashSettingsResponse>(KashErrors.NotConnected);
        }

        connection.IncludeInBriefing(request.Include);
        _connections.Update(connection);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(KashSettingsResponse.From(_options, connection));
    }
}

/// <summary>Permite o retira que el asistente lea las finanzas: lo que lea se envía a Groq.</summary>
public sealed record SetKashAssistantCommand(bool Allow) : ICommand<KashSettingsResponse>;

public sealed class SetKashAssistantCommandHandler : ICommandHandler<SetKashAssistantCommand, KashSettingsResponse>
{
    private readonly IKashConnectionRepository _connections;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;
    private readonly KashOptions _options;

    public SetKashAssistantCommandHandler(
        IKashConnectionRepository connections, IUnitOfWork unitOfWork, IUserContext userContext, IOptions<KashOptions> options)
    {
        _connections = connections;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
        _options = options.Value;
    }

    public async Task<Result<KashSettingsResponse>> Handle(SetKashAssistantCommand request, CancellationToken cancellationToken)
    {
        if (await _connections.GetByIdAsync(_userContext.RequireUserId(), cancellationToken) is not { } connection)
        {
            return Result.Failure<KashSettingsResponse>(KashErrors.NotConnected);
        }

        connection.AllowInAssistant(request.Allow);
        _connections.Update(connection);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(KashSettingsResponse.From(_options, connection));
    }
}

/// <summary>Borra la conexión y con ella el token. Sin conexión no es un error.</summary>
public sealed record DisconnectKashCommand : ICommand<KashSettingsResponse>;

public sealed class DisconnectKashCommandHandler : ICommandHandler<DisconnectKashCommand, KashSettingsResponse>
{
    private readonly IKashConnectionRepository _connections;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;
    private readonly KashOptions _options;

    public DisconnectKashCommandHandler(
        IKashConnectionRepository connections, IUnitOfWork unitOfWork, IUserContext userContext, IOptions<KashOptions> options)
    {
        _connections = connections;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
        _options = options.Value;
    }

    public async Task<Result<KashSettingsResponse>> Handle(DisconnectKashCommand request, CancellationToken cancellationToken)
    {
        if (await _connections.GetByIdAsync(_userContext.RequireUserId(), cancellationToken) is { } connection)
        {
            _connections.Delete(connection);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return Result.Success(KashSettingsResponse.From(_options, null));
    }
}
