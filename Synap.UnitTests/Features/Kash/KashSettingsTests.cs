using Synap.Application.Features.Kash;
using Synap.Domain;
using Synap.UnitTests.Features.Settings;
using System.Text.Json;

namespace Synap.UnitTests.Features.Kash;

/// <summary>conexion-y-avisos-kash 1.4: conectar, ajuste del briefing y desconectar.</summary>
public class KashSettingsTests
{
    private const string OtherToken = "kash_otro_token_nuevo_z9Y8";
    private static readonly Guid Me = Guid.NewGuid();

    private readonly KashWorld _kash = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly RecordingLogger<ConnectKashCommandHandler> _logger = new();

    private Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result<KashSettingsResponse>> ConnectAsync(string? token)
        => new ConnectKashCommandHandler(
            _kash.Connections, _kash.Client, _kash.Protector, _unitOfWork, new FakeUserContext(Me), _kash.Options, _logger)
            .Handle(new ConnectKashCommand(token), default);

    private async Task<string?> StoredTokenAsync()
        => await _kash.Connections.FindAsync(Me) is { } c && _kash.Protector.TryUnprotect(c.TokenEncrypted, out var token) ? token : null;

    [Fact]
    public async Task A_token_kash_accepts_is_stored_encrypted_and_never_returned()
    {
        var result = await ConnectAsync($"  {KashWorld.Token}\n");

        Assert.True(result.IsSuccess);
        Assert.Equal((true, "a1B2", false, false), (
            result.Value.Available, result.Value.Connection!.TokenLast4,
            result.Value.Connection.NeedsReconnect, result.Value.Connection.InBriefing));
        Assert.DoesNotContain(KashWorld.Token, JsonSerializer.Serialize(result.Value));
        Assert.NotEqual(KashWorld.Token, (await _kash.Connections.FindAsync(Me))!.TokenEncrypted);
        Assert.Equal(KashWorld.Token, await StoredTokenAsync());
        Assert.DoesNotContain(KashWorld.Token, new ConnectKashCommand(KashWorld.Token).ToString());
    }

    /// <summary>specs/conexion-kash «Token rechazado» y «Kash no responde»: mensajes distintos y nada cambia.</summary>
    [Fact]
    public async Task A_token_that_fails_keeps_the_previous_connection_and_says_which_failure_it_was()
    {
        _kash.Connect(Me);

        _kash.Client.Result = new KashReadResult.TokenRejected();
        Assert.Equal(KashErrors.TokenRejected, (await ConnectAsync(OtherToken)).Error);

        _kash.Client.Result = new KashReadResult.Unavailable("HTTP 503");
        Assert.Equal(KashErrors.Unreachable, (await ConnectAsync(OtherToken)).Error);

        Assert.Equal(KashWorld.Token, await StoredTokenAsync());
        Assert.Equal(0, _unitOfWork.SaveCalls);
        Assert.DoesNotContain(OtherToken, string.Join('\n', _logger.Records));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("corto")]
    [InlineData("kash_con espacio_dentro")]
    [InlineData("kash_con_salto\r\nX-Otra: 1")]
    public async Task What_cannot_be_a_token_is_refused_without_calling_kash(string? token)
    {
        Assert.Equal(KashErrors.TokenInvalid, (await ConnectAsync(token)).Error);
        Assert.Empty(_kash.Client.Calls);
    }

    [Fact]
    public async Task Without_kash_in_the_deployment_it_is_neither_offered_nor_connected()
    {
        _kash.Connect(Me);
        _kash.Options = Microsoft.Extensions.Options.Options.Create(new KashOptions());

        Assert.Equal(KashErrors.NotConfigured, (await ConnectAsync(OtherToken)).Error);
        Assert.Equal(new KashSettingsResponse(false, null), KashSettingsResponse.From(_kash.Options.Value, await _kash.Connections.FindAsync(Me)));
    }

    [Fact]
    public async Task Connecting_again_replaces_the_token_clears_the_mark_and_keeps_the_briefing_setting()
    {
        _kash.Connect(Me, inBriefing: true);
        await _kash.Connections.SetNeedsReconnectAsync(Me, _kash.Protector.Protect(KashWorld.Token), DateTime.UtcNow);

        var result = await ConnectAsync(OtherToken);

        Assert.Equal(("z9Y8", false, true), (
            result.Value.Connection!.TokenLast4, result.Value.Connection.NeedsReconnect, result.Value.Connection.InBriefing));
        Assert.Equal(OtherToken, await StoredTokenAsync());
    }

    [Fact]
    public async Task The_briefing_setting_needs_a_connection_and_is_saved()
    {
        var handler = new SetKashBriefingCommandHandler(_kash.Connections, _unitOfWork, new FakeUserContext(Me), _kash.Options);

        Assert.Equal(KashErrors.NotConnected, (await handler.Handle(new SetKashBriefingCommand(true), default)).Error);

        _kash.Connect(Me);
        Assert.True((await handler.Handle(new SetKashBriefingCommand(true), default)).Value.Connection!.InBriefing);
        Assert.Equal(1, _unitOfWork.SaveCalls);
    }

    /// <summary>finanzas-en-asistente 2.1 (specs/conexion-kash «Permiso del asistente para leer Kash»).</summary>
    [Fact]
    public async Task The_assistant_is_off_until_allowed_and_disconnecting_takes_it_away()
    {
        var handler = new SetKashAssistantCommandHandler(_kash.Connections, _unitOfWork, new FakeUserContext(Me), _kash.Options);
        Assert.Equal(KashErrors.NotConnected, (await handler.Handle(new SetKashAssistantCommand(true), default)).Error);

        Assert.False((await ConnectAsync(KashWorld.Token)).Value.Connection!.InAssistant);
        Assert.Equal(KashAssistantAccess.NotAllowed, await _kash.Finances().AccessAsync(Me));

        Assert.True((await handler.Handle(new SetKashAssistantCommand(true), default)).Value.Connection!.InAssistant);
        Assert.Equal(KashAssistantAccess.Allowed, await _kash.Finances().AccessAsync(Me));

        Assert.False((await handler.Handle(new SetKashAssistantCommand(false), default)).Value.Connection!.InAssistant);
        Assert.Equal(KashAssistantAccess.NotAllowed, await _kash.Finances().AccessAsync(Me));

        await handler.Handle(new SetKashAssistantCommand(true), default);
        await new DisconnectKashCommandHandler(_kash.Connections, _unitOfWork, new FakeUserContext(Me), _kash.Options)
            .Handle(new DisconnectKashCommand(), default);
        Assert.False((await ConnectAsync(KashWorld.Token)).Value.Connection!.InAssistant);
    }

    [Fact]
    public async Task Disconnecting_deletes_only_my_token_and_twice_is_not_an_error()
    {
        var other = Guid.NewGuid();
        _kash.Connect(Me);
        _kash.Connect(other);
        var handler = new DisconnectKashCommandHandler(_kash.Connections, _unitOfWork, new FakeUserContext(Me), _kash.Options);

        Assert.Null((await handler.Handle(new DisconnectKashCommand(), default)).Value.Connection);
        Assert.True((await handler.Handle(new DisconnectKashCommand(), default)).IsSuccess);

        Assert.Null(await _kash.Connections.FindAsync(Me));
        Assert.NotNull(await _kash.Connections.FindAsync(other));
        Assert.IsType<KashMoney.NotConnected>(await _kash.Reader().ReadAsync(Me, DateTime.UtcNow, null));
    }
}
