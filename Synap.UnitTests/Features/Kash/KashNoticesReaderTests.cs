using Synap.Application.Features.Kash;
using Synap.Application.Features.Today;
using Synap.Domain;
using Synap.UnitTests.Domain;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Kash;

/// <summary>conexion-y-avisos-kash 1.5 y 1.7: qué se queda Synap de lo que manda Kash, y qué registra.</summary>
public class KashNoticesReaderTests
{
    private const string Madrid = "Europe/Madrid";
    private static readonly Guid Me = Guid.NewGuid();

    /// <summary>12:00 en Madrid.</summary>
    private static readonly DateTime Noon = new(2026, 12, 23, 11, 0, 0, DateTimeKind.Utc);

    private readonly KashWorld _kash = new();

    private async Task<KashNotices> NoticesAsync(DateTime? nowUtc = null)
        => Assert.IsType<KashMoney.Ok>(await _kash.Reader().ReadAsync(Me, nowUtc ?? Noon, Madrid)).Notices;

    private static KashCargo Charge(string concept, DateTime at) => new(at, 340m, concept);

    [Fact]
    public async Task Tomorrows_charge_and_the_account_it_leaves_negative_are_shown_as_kash_gives_them()
    {
        _kash.Connect(Me);
        _kash.Says(
            charges: [Charge("Seguro", new DateTime(2026, 12, 24))],
            accounts: [new KashSaldo(-40.5m, new DateTime(2026, 12, 28), "Nómina")],
            increases: [new KashSubida(12.99m, 14.99m, "Netflix")]);

        var notices = await NoticesAsync();

        Assert.Equal(new KashCharge("Seguro", 340m, IsToday: false), Assert.Single(notices.Charges));
        Assert.Equal(new KashAccountAtRisk("Nómina", new DateOnly(2026, 12, 28), -40.5m), Assert.Single(notices.Accounts));
        Assert.Equal(new KashPriceIncrease("Netflix", 12.99m, 14.99m), Assert.Single(notices.PriceIncreases));
    }

    /// <summary>La hora de Kash es la del usuario: las 11:59 ya han pasado a las 12:00 de Madrid, no a las 11:00 UTC.</summary>
    [Fact]
    public async Task A_charge_of_today_whose_time_has_passed_is_left_out()
    {
        _kash.Connect(Me);
        _kash.Says(charges:
        [
            Charge("Pasado", new DateTime(2026, 12, 23, 11, 59, 0)),
            Charge("Por llegar", new DateTime(2026, 12, 23, 12, 1, 0)),
            Charge("Pasado mañana", new DateTime(2026, 12, 25)),
        ]);

        Assert.Equal(new KashCharge("Por llegar", 340m, IsToday: true), Assert.Single((await NoticesAsync()).Charges));
    }

    [Fact]
    public async Task Only_a_budget_spent_beyond_its_limit_is_exceeded()
    {
        var (atLimit, over, untouched) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        _kash.Connect(Me);
        _kash.Says(
            budgets: [new(atLimit, 100m, "Comida"), new(over, 100m, "Ocio"), new(untouched, 50m, "Ropa")],
            spent: [new(atLimit, 100m), new(over, 100.01m)]);

        Assert.Equal(new KashExceededBudget("Ocio", 100.01m, 100m), Assert.Single((await NoticesAsync()).Budgets));
    }

    /// <summary>Las 23:30 UTC del 23 ya son el 24 en Madrid.</summary>
    [Fact]
    public async Task The_day_asked_for_is_the_users_own()
    {
        _kash.Connect(Me);
        _kash.Says(charges: [Charge("Seguro", new DateTime(2026, 12, 24, 9, 0, 0))]);

        var notices = await NoticesAsync(new DateTime(2026, 12, 23, 23, 30, 0, DateTimeKind.Utc));

        Assert.Equal(new DateOnly(2026, 12, 24), Assert.Single(_kash.Client.Calls).Today);
        Assert.True(Assert.Single(notices.Charges).IsToday);
    }

    [Fact]
    public async Task Nothing_to_say_is_an_answer_and_not_a_failure()
    {
        _kash.Connect(Me);

        Assert.True((await NoticesAsync()).IsEmpty);
    }

    /// <summary>specs/conexion-kash «Otro usuario».</summary>
    [Fact]
    public async Task A_user_without_a_connection_gets_nothing_while_another_is_connected()
    {
        _kash.Connect(Guid.NewGuid());

        Assert.IsType<KashMoney.NotConnected>(await _kash.Reader().ReadAsync(Me, Noon, Madrid));
        Assert.Empty(_kash.Client.Calls);
    }

    [Fact]
    public async Task Without_kash_in_the_deployment_nothing_is_read()
    {
        _kash.Connect(Me);
        _kash.Options = Microsoft.Extensions.Options.Options.Create(new KashOptions());

        Assert.IsType<KashMoney.NotConnected>(await _kash.Reader().ReadAsync(Me, Noon, Madrid));
        Assert.Empty(_kash.Client.Calls);
    }

    /// <summary>specs/conexion-kash «Token revocado en Kash» y su vuelta cuando una lectura funciona.</summary>
    [Fact]
    public async Task A_rejected_token_asks_to_reconnect_until_a_read_works()
    {
        _kash.Connect(Me);
        _kash.Client.Result = new KashReadResult.TokenRejected();

        Assert.IsType<KashMoney.NeedsReconnect>(await _kash.Reader().ReadAsync(Me, Noon, Madrid));
        Assert.True(_kash.Connections.Marked(Me));

        _kash.Says();
        await NoticesAsync();
        Assert.False(_kash.Connections.Marked(Me));
    }

    /// <summary>specs/conexion-kash «Caída temporal».</summary>
    [Fact]
    public async Task An_outage_does_not_ask_to_reconnect()
    {
        _kash.Connect(Me);
        _kash.Client.Result = new KashReadResult.Unavailable("HTTP 503");

        Assert.IsType<KashMoney.Unavailable>(await _kash.Reader().ReadAsync(Me, Noon, Madrid));
        Assert.False(_kash.Connections.Marked(Me));
    }

    [Fact]
    public async Task A_token_that_cannot_be_decrypted_asks_to_reconnect_without_calling_kash()
    {
        _kash.Connections.Add(KashConnection.Create(Me, "cifrado-con-otra-clave", "a1B2", Noon));

        Assert.IsType<KashMoney.NeedsReconnect>(await _kash.Reader().ReadAsync(Me, Noon, Madrid));
        Assert.Empty(_kash.Client.Calls);
    }

    /// <summary>specs/conexion-kash «Fallo registrado»: el usuario y el motivo, nada más.</summary>
    [Fact]
    public async Task What_is_logged_carries_no_token_amounts_or_concepts()
    {
        _kash.Connect(Me);
        _kash.Says(charges: [Charge("Seguro del coche", new DateTime(2026, 12, 24))], accounts: [new(-40m, Noon, "Nómina")]);
        await NoticesAsync();
        _kash.Client.Result = new KashReadResult.Unavailable("HTTP 503");
        await _kash.Reader().ReadAsync(Me, Noon, Madrid);
        _kash.Client.Result = new KashReadResult.TokenRejected();
        await _kash.Reader().ReadAsync(Me, Noon, Madrid);

        var log = string.Join('\n', _kash.Logger.Records);
        Assert.Contains(Me.ToString(), log);
        Assert.Contains("HTTP 503", log);
        foreach (var secret in new[] { KashWorld.Token, "Seguro", "340", "Nómina", "-40" })
        {
            Assert.DoesNotContain(secret, log);
        }
    }

    // ---- «Hoy» ----

    [Fact]
    public async Task Today_answers_with_the_notices_and_the_link_or_with_the_reason_there_are_none()
    {
        var users = new FakeUserRepository();
        var user = users.Add(UserGroqSettingsTests.NewUser());
        var handler = new GetTodayMoneyQueryHandler(users, _kash.Reader(), new FakeUserContext(user.Id.Value), _kash.Options);
        async Task<TodayMoneyResponse> Ask() => (await handler.Handle(new GetTodayMoneyQuery(), default)).Value;

        Assert.Equal(new TodayMoneyResponse("not_connected"), await Ask());

        _kash.Connect(user.Id.Value);
        _kash.Says(increases: [new KashSubida(1m, 2m, "Luz")]);
        var ok = await Ask();
        Assert.Equal(("ok", "https://web.kash.test"), (ok.Status, ok.WebUrl));
        Assert.Single(ok.Notices!.PriceIncreases);

        _kash.Client.Result = new KashReadResult.Unavailable("HTTP 503");
        Assert.Equal(new TodayMoneyResponse("unavailable"), await Ask());

        _kash.Client.Result = new KashReadResult.TokenRejected();
        Assert.Equal(new TodayMoneyResponse("needs_reconnect"), await Ask());
    }
}
