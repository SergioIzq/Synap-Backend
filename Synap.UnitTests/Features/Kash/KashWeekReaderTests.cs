using Synap.Application.Features.Inbox;
using Synap.Application.Features.Kash;
using Synap.Domain;
using Synap.UnitTests.Domain;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Kash;

/// <summary>dinero-en-revision-semanal 1.2 y 1.3 (specs/revision-semanal «Paso Dinero de la revisión»).</summary>
public class KashWeekReaderTests
{
    private const string Madrid = "Europe/Madrid";
    private static readonly Guid Me = Guid.NewGuid();

    /// <summary>Domingo 3 de enero de 2027, 12:00 en Madrid: los últimos 7 días cruzan de año.</summary>
    private static readonly DateTime Noon = new(2027, 1, 3, 11, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly ThisWeek = new(2026, 12, 28);

    private readonly KashWorld _kash = new();

    public KashWeekReaderTests()
    {
        _kash.Connect(Me);
        _kash.WeekIsQuiet();
    }

    private static KashReadResult Rows(params KashGastoCategoria[] rows) => new KashReadResult.Ok<IReadOnlyList<KashGastoCategoria>>(rows);

    private void Spent(KashGastoCategoria[] current, KashGastoCategoria[] previous)
        => _kash.Client.Spending = (from, _) => Rows(from == ThisWeek ? current : previous);

    private void Overview(KashRitmo? pace = null, params KashProgramado[] scheduled)
        => _kash.Client.Overview = new KashReadResult.Ok<KashPanorama>(
            new KashPanorama(new KashResumen(0, 0, 0), scheduled, pace ?? new KashRitmo(0, 0, []), [], [], [], []));

    private async Task<KashWeek> WeekAsync(DateTime? nowUtc = null)
        => Assert.IsType<KashWeekResult.Ok>(await _kash.Week().ReadAsync(Me, nowUtc ?? Noon, Madrid)).Week;

    /// <summary>specs/revision-semanal «Semana comparada», con inversiones y categorías repetidas de por medio.</summary>
    [Fact]
    public async Task Seven_days_are_compared_with_the_seven_before_and_the_biggest_changes_explain_it()
    {
        Spent(
            [new(100, "Comida", "ana"), new(50, "comida"), new(30, "Ocio"), new(900, "Inversión")],
            [new(60, "Comida"), new(29, "Ocio"), new(20, "Ropa"), new(11, null)]);

        var week = await WeekAsync();

        Assert.Equal((180m, 120m), (week.LastDays, week.PreviousDays));
        Assert.Equal(
            [new KashCategoryChange("Comida", 150, 60), new("Ropa", 0, 20), new("Sin categoría", 0, 11)], week.Changes);
        Assert.Equal(
            ["2026-12-21..2026-12-27", "2026-12-28..2027-01-03", "completo 2027-01-03"], _kash.Client.FinanceCalls.Order());
    }

    [Fact]
    public async Task A_previous_week_without_spending_is_zero_and_an_equal_category_is_no_change()
    {
        Spent([new(40, "Comida")], []);
        Assert.Equal((40m, 0m), ((await WeekAsync()).LastDays, (await WeekAsync()).PreviousDays));

        Spent([new(40, "Comida")], [new(40, "Comida")]);
        Assert.Empty((await WeekAsync()).Changes);
    }

    /// <summary>Las 23:30 UTC del día 2 ya son el 3 en Madrid.</summary>
    [Fact]
    public async Task The_days_are_the_users_own()
    {
        await WeekAsync(new DateTime(2027, 1, 2, 23, 30, 0, DateTimeKind.Utc));

        Assert.Contains("2026-12-28..2027-01-03", _kash.Client.FinanceCalls);
        Assert.Equal(new DateOnly(2027, 1, 3), Assert.Single(_kash.Client.Calls).Today);
    }

    [Fact]
    public async Task Points_are_accounts_budgets_rising_categories_and_price_increases_but_not_charges()
    {
        var leisure = Guid.NewGuid();
        _kash.Says(
            accounts: [new KashSaldo(-40, new DateTime(2027, 1, 20), "Nómina")],
            budgets: [new KashPresupuesto(leisure, 100, "Ocio")], spent: [new KashGastado(leisure, 130)],
            increases: [new KashSubida(12.99m, 14.99m, "Netflix")]);
        Overview(
            new KashRitmo(560, 500, [new KashSubidaCategoria(130, 60, "Ocio")]),
            new KashProgramado(new DateTime(2027, 1, 5), "gasto", 340, "Seguro"));

        var week = await WeekAsync();

        Assert.Equal(4, week.Points);
        Assert.Equal((560m, 500m), (week.MonthSpent, week.MonthUsual));
        Assert.Equal(new KashRisingCategory("Ocio", 130, 60), Assert.Single(week.RisingCategories));
        Assert.Equal(new KashUpcomingCharge("Seguro", 340, new DateOnly(2027, 1, 5)), Assert.Single(week.Charges));
    }

    [Fact]
    public async Task Charges_are_todays_still_to_come_and_the_six_days_after()
    {
        Overview(
            null,
            new KashProgramado(new DateTime(2027, 1, 10), "gasto", 1, "Octavo día"),
            new KashProgramado(new DateTime(2027, 1, 9, 23, 59, 0), "gasto", 1, "Séptimo día"),
            new KashProgramado(new DateTime(2027, 1, 3, 11, 59, 0), "gasto", 1, "Ya pasado"),
            new KashProgramado(new DateTime(2027, 1, 3, 12, 1, 0), "gasto", 1, "Hoy"),
            new KashProgramado(new DateTime(2027, 1, 4), "ingreso", 1, "Nómina"));

        var week = await WeekAsync();

        Assert.Equal(["Hoy", "Séptimo día"], week.Charges.Select(c => c.Concept));
        Assert.Equal(0, week.Points);
    }

    /// <summary>Medio resumen confunde: si falla una lectura, no hay paso.</summary>
    [Theory]
    [InlineData("avisos")]
    [InlineData("panorama")]
    [InlineData("semana anterior")]
    public async Task If_one_read_fails_there_is_no_partial_summary(string failing)
    {
        var down = new KashReadResult.Unavailable("caído");
        switch (failing)
        {
            case "avisos": _kash.Client.Result = down; break;
            case "panorama": _kash.Client.Overview = down; break;
            default: _kash.Client.Spending = (from, _) => from == ThisWeek ? Rows() : down; break;
        }

        Assert.IsType<KashWeekResult.Unavailable>(await _kash.Week().ReadAsync(Me, Noon, Madrid));
        Assert.False(_kash.Connections.Marked(Me));
    }

    [Fact]
    public async Task A_rejected_token_wins_over_an_outage_and_asks_to_reconnect()
    {
        _kash.Client.Result = new KashReadResult.Unavailable("caído");
        _kash.Client.Overview = new KashReadResult.TokenRejected();

        Assert.IsType<KashWeekResult.NeedsReconnect>(await _kash.Week().ReadAsync(Me, Noon, Madrid));
        Assert.True(_kash.Connections.Marked(Me));
    }

    /// <summary>specs/revision-semanal «Otro usuario»: sin conexión propia no se llama a Kash.</summary>
    [Fact]
    public async Task The_query_answers_only_with_the_users_own_connection()
    {
        var users = new FakeUserRepository();
        var (mine, other) = (users.Add(UserGroqSettingsTests.NewUser()), users.Add(UserGroqSettingsTests.NewUser()));
        _kash.Connect(mine.Id.Value);

        async Task<ReviewMoneyResponse> AskAsync(User user)
            => (await new GetReviewMoneyQueryHandler(users, _kash.Week(), new FakeUserContext(user.Id.Value), _kash.Options)
                .Handle(new GetReviewMoneyQuery(), default)).Value;

        Assert.Equal(new ReviewMoneyResponse("not_connected"), await AskAsync(other));
        Assert.Empty(_kash.Client.Calls);

        var ok = await AskAsync(mine);
        Assert.Equal(("ok", "https://web.kash.test", 0), (ok.Status, ok.WebUrl, ok.Week!.Points));

        _kash.Client.Result = new KashReadResult.Unavailable("caído");
        Assert.Equal(new ReviewMoneyResponse("unavailable"), await AskAsync(mine));
        _kash.Client.Result = new KashReadResult.TokenRejected();
        Assert.Equal(new ReviewMoneyResponse("needs_reconnect"), await AskAsync(mine));
    }
}
