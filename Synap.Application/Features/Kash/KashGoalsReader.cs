using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Kash;

public abstract record KashGoalsResult
{
    private KashGoalsResult()
    {
    }

    public sealed record Ok(IReadOnlyList<KashAhorro> Goals) : KashGoalsResult;

    public sealed record NotConnected : KashGoalsResult;

    public sealed record NeedsReconnect : KashGoalsResult;

    public sealed record Unavailable : KashGoalsResult;

    /// <summary>El nombre del estado en la API.</summary>
    public string Status => this switch
    {
        Ok => "ok",
        NeedsReconnect => "needs_reconnect",
        Unavailable => "unavailable",
        _ => "not_connected",
    };
}

/// <summary>Los objetivos de ahorro de Kash de un usuario (specs/objetivos).</summary>
public sealed class KashGoalsReader : KashReader
{
    public static readonly Error NeedsReconnect = Error.Validation("Kash ya no acepta el token. Vuelve a conectarlo en Configuración.");
    public static readonly Error Unavailable = Error.Validation("No se ha podido consultar Kash. Inténtalo más tarde.");
    public static readonly Error GoalNotFound = Error.Validation("Ese ahorro ya no existe en Kash.");

    public KashGoalsReader(
        IKashConnectionRepository connections,
        IKashClient client,
        ISecretProtector protector,
        IOptions<KashOptions> options,
        ILogger<KashGoalsReader> logger)
        : base(connections, client, protector, options, logger)
    {
    }

    public async Task<KashGoalsResult> ReadAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(userId, cancellationToken) is not { } connection) return new KashGoalsResult.NotConnected();

        return await ReadAsync(connection, DateTime.UtcNow, token => Client.ReadGoalsAsync(token, cancellationToken), cancellationToken) switch
        {
            KashReadResult.Ok<IReadOnlyList<KashAhorro>>(var goals) => new KashGoalsResult.Ok(goals),
            KashReadResult.TokenRejected => new KashGoalsResult.NeedsReconnect(),
            _ => new KashGoalsResult.Unavailable(),
        };
    }

    /// <summary>Un ahorro concreto, o por qué no se puede dar.</summary>
    public async Task<Result<KashAhorro>> FindGoalAsync(Guid userId, Guid kashGoalId, CancellationToken cancellationToken = default)
        => await ReadAsync(userId, cancellationToken) switch
        {
            KashGoalsResult.Ok(var goals) => goals.FirstOrDefault(g => g.Id == kashGoalId) is { } goal
                ? Result.Success(goal)
                : Result.Failure<KashAhorro>(GoalNotFound),
            KashGoalsResult.NeedsReconnect => Result.Failure<KashAhorro>(NeedsReconnect),
            KashGoalsResult.Unavailable => Result.Failure<KashAhorro>(Unavailable),
            _ => Result.Failure<KashAhorro>(KashErrors.NotConnected),
        };
}
