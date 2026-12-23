using Synap.Application.Features.Assistant.Agent;
using Synap.Application.Features.Kash;
using Synap.Domain;
using Synap.UnitTests.Features.Kash;
using Synap.UnitTests.Features.Settings;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Synap.UnitTests.Features.Assistant;

/// <summary>finanzas-en-asistente 2.3 a 2.6: get_finances sobre un Kash de pruebas.</summary>
public class AgentFinancesToolTests
{
    private const string Madrid = "Europe/Madrid";
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly Guid Food = Guid.NewGuid();
    private static readonly DateTime Now = UserClock.ToLocal(DateTime.UtcNow, Madrid);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Now);
    private static readonly DateOnly Month = new(Today.Year, Today.Month, 1);

    private readonly FakeAiServiceClient _ai = new();
    private readonly KashWorld _kash = new();
    private readonly RecordingLogger<AssistantAgent> _logger = new();

    public AgentFinancesToolTests() => _kash.Connect(Me, inAssistant: true);

    private static KashReadResult Rows(params KashGastoCategoria[] rows) => new KashReadResult.Ok<IReadOnlyList<KashGastoCategoria>>(rows);

    private void Spent(params KashGastoCategoria[] rows) => _kash.Client.Spending = (_, _) => Rows(rows);

    private void Overview(KashPrevision[]? forecast = null, KashProgramado[]? charges = null, decimal usual = 500, decimal spent = 560)
        => _kash.Client.Overview = new KashReadResult.Ok<KashPanorama>(new KashPanorama(
            new KashResumen(3_000, 1_800, 600), charges ?? [], new KashRitmo(spent, usual, []),
            [new KashPresupuesto(Food, 200, "Comida"), new KashPresupuesto(Guid.NewGuid(), 50, "Ocio")],
            [new KashGastado(Food, 230.5m)],
            [new KashObjetivo(2_000, 750, "Viaje")], forecast ?? []));

    private static KashPrevision Account(string name, decimal lowest) => new(1_000, lowest, Now.AddDays(5), name);

    private AssistantAgent Agent() => new(
        _ai, new DispatchingSender(null!, null!, null!), new NotesView(new FakeNoteRepository()), new Briefing.FakeCalendarReader(),
        new Journal.FakeJournalRepository(), new FakeAreaNodes(), new FakePendingTasks(), _kash.Finances(), _logger);

    private async Task<(IReadOnlyList<AssistantAction> Actions, JsonNode Result)> ReadAsync(string arguments)
    {
        _ai.Steps.Enqueue(new AgentStepResult(
            AgentStepStatus.Ok, null, [new AgentToolCall("c1", AgentTools.GetFinances, JsonDocument.Parse(arguments).RootElement)]));
        _ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, "Respuesta.", []));
        var outcome = await Agent().RunAsync(Me, "¿cómo voy?", [], [], "gsk_me", "capable/model", default, Madrid);
        return (outcome.Answer!.Actions, JsonNode.Parse(_ai.StepCalls[1].Messages.Single(m => m.Role == "tool").Content!)!);
    }

    private static string Text(JsonNode? node) => (string)node!;

    // ---- 2.3 Situación y gasto ----

    [Fact]
    public async Task Without_arguments_it_gives_the_situation_with_one_read_and_the_sums_done()
    {
        Overview(
            [new KashPrevision(1_000, -40, Now.AddDays(5), "Nómina", Now.AddDays(4))],
            [
                new KashProgramado(Now.AddMinutes(-1), "gasto", 9, "Ya pasado"),
                new KashProgramado(Now.AddDays(3), "gasto", 340, "Seguro"),
                new KashProgramado(Now.AddDays(2), "ingreso", 1_800, "Nómina"),
            ]);

        var (actions, result) = await ReadAsync("{}");

        Assert.Equal([$"completo {Today:yyyy-MM-dd}"], _kash.Client.FinanceCalls);
        var situation = result["situation"]!;
        Assert.Equal("3.000,00 €", Text(situation["balance_now"]));
        Assert.Equal("60,00 € más", Text(situation["this_month"]!["compared_with_usual"]));
        Assert.Equal("30,50 €", Text(situation["budgets_this_month"]![0]!["exceeded_by"]));
        Assert.Equal("50,00 €", Text(situation["budgets_this_month"]![1]!["left"]));
        Assert.Equal("Seguro", Text(Assert.Single(situation["next_charges"]!.AsArray())!["concept"]));
        Assert.Equal("750,00 €", Text(situation["savings_goals"]![0]!["saved"]));
        Assert.Equal($"{Now.AddDays(4):yyyy-MM-dd}", Text(situation["forecast_30_days"]![0]!["negative_from"]));

        var action = Assert.Single(actions);
        Assert.Equal((AssistantActionType.FinancesRead, "Finanzas consultadas: situación general"), (action.Type, action.Text));
    }

    [Fact]
    public async Task Without_previous_months_it_does_not_compare()
    {
        Overview(usual: 0);

        var (_, result) = await ReadAsync("{}");

        Assert.Null(result["situation"]!["this_month"]!["compared_with_usual"]);
    }

    [Fact]
    public async Task A_category_adds_up_its_rows_in_the_current_month_and_the_action_has_no_amount()
    {
        Spent(new(80, "Restaurantes", "ana"), new(40.25m, "Restaurantes"), new(500, "Casa"));

        var (actions, result) = await ReadAsync("""{"category": "RESTAURANTES"}""");

        Assert.Equal([$"{Month:yyyy-MM-dd}..{Today:yyyy-MM-dd}"], _kash.Client.FinanceCalls);
        Assert.Equal(("Restaurantes", "120,25 €"), (Text(result["spending"]!["category"]), Text(result["spending"]!["total"])));
        var label = Assert.Single(actions).Text!;
        Assert.StartsWith("Finanzas consultadas: Restaurantes, ", label);
        Assert.DoesNotContain("€", label);
        Assert.DoesNotContain("120", label);
    }

    [Fact]
    public async Task A_tag_adds_up_across_categories_and_only_whole_tags_count()
    {
        Spent(new(80, "Restaurantes", "viaje, ana"), new(100, "Hoteles", "Viaje"), new(7, "Casa", "viajes"));

        var (_, result) = await ReadAsync("""{"category": "#viaje"}""");

        Assert.Equal(("viaje", "180,00 €"), (Text(result["spending"]!["tag"]), Text(result["spending"]!["total"])));
    }

    [Fact]
    public async Task A_past_period_is_resolved_backwards_and_investing_is_not_spending()
    {
        Spent(new(80, "Comida"), new(1_000, "Inversión"), new(20, null), new(15, "comida"));

        var (_, result) = await ReadAsync("""{"range": "el mes pasado"}""");

        Assert.Equal([$"{Month.AddMonths(-1):yyyy-MM-dd}..{Month.AddDays(-1):yyyy-MM-dd}"], _kash.Client.FinanceCalls);
        var spending = result["spending"]!;
        Assert.Equal("115,00 €", Text(spending["total"]));
        Assert.False((bool)spending["investments_counted"]!);
        Assert.Equal(["Comida", "Sin categoría"], spending["by_category"]!.AsArray().Select(c => Text(c!["category"])));
        Assert.Equal("95,00 €", Text(spending["by_category"]![0]!["total"]));
    }

    [Fact]
    public async Task Beyond_the_categories_shown_the_rest_is_added_up()
    {
        Spent([.. Enumerable.Range(1, 17).Select(i => new KashGastoCategoria(i, $"C{i}"))]);

        var (_, result) = await ReadAsync("""{"range": "este mes"}""");

        Assert.Equal(15, result["spending"]!["by_category"]!.AsArray().Count);
        Assert.Equal(("153,00 €", "3,00 €"), (Text(result["spending"]!["total"]), Text(result["spending"]!["other_categories"])));
    }

    /// <summary>design.md D3: cero gasto y categoría desconocida son respuestas distintas.</summary>
    [Fact]
    public async Task A_known_category_without_spending_is_zero()
    {
        _kash.Client.Spending = (from, _) => from == Today.AddDays(-365) ? Rows(new KashGastoCategoria(90, "Farmacia")) : Rows();

        var (_, result) = await ReadAsync("""{"category": "farmacia"}""");

        Assert.Equal(("Farmacia", "0,00 €"), (Text(result["spending"]!["category"]), Text(result["spending"]!["total"])));
    }

    [Fact]
    public async Task An_unknown_category_names_the_ones_there_are_and_gives_no_amount()
    {
        _kash.Client.Spending = (from, _) => from == Today.AddDays(-365)
            ? Rows(new(90, "Farmacia"), new(777, "Restaurantes", "ana"))
            : Rows(new KashGastoCategoria(777, "restaurantes"));

        var (_, result) = await ReadAsync("""{"category": "restaurante"}""");

        var spending = result["spending"]!;
        Assert.Equal("unknown_category", Text(spending["status"]));
        Assert.Equal(["restaurantes", "Farmacia"], spending["categories"]!.AsArray().Select(Text));
        Assert.Equal(["ana"], spending["tags"]!.AsArray().Select(Text));
        Assert.DoesNotContain("777", result.ToJsonString());
        Assert.DoesNotContain("€", result.ToJsonString());
    }

    [Theory]
    [InlineData("""{"range": "cuando fui feliz"}""", "unknown_range")]
    [InlineData("""{"range": "2999-01-01"}""", "future_range")]
    [InlineData("""{"range": "últimos 20 meses"}""", "range_too_long")]
    [InlineData("""{"amount": 0}""", "invalid_amount")]
    [InlineData("""{"amount": -5}""", "invalid_amount")]
    [InlineData("""{"amount": 1e30}""", "invalid_amount")]
    [InlineData("""{"amount": "mucho"}""", "invalid_amount")]
    public async Task What_it_cannot_understand_is_asked_and_not_read(string arguments, string status)
    {
        var (actions, result) = await ReadAsync(arguments);

        Assert.Equal(status, Text(result["status"]));
        Assert.Empty(_kash.Client.FinanceCalls);
        Assert.Empty(actions);
    }

    // ---- 2.4 Previsión con un importe ----

    /// <summary>specs/ai-assistant «Una cuenta aguanta y otra no».</summary>
    [Fact]
    public async Task A_purchase_is_taken_from_the_lowest_forecast_of_each_account()
    {
        Overview([Account("Nómina", 1_500), Account("Ahorro", 200), Account("Tarjeta", -10), Account("Justa", 600)]);

        var (actions, result) = await ReadAsync("""{"amount": 600}""");

        var accounts = result["purchase"]!["accounts"]!.AsArray();
        Assert.Equal(["900,00 €", "-400,00 €", "-610,00 €", "0,00 €"], accounts.Select(a => Text(a!["lowest_with_purchase"])));
        Assert.Equal([false, true, true, false], accounts.Select(a => (bool)a!["ends_negative"]!));
        Assert.Equal([false, false, true, false], accounts.Select(a => (bool)a!["already_negative_without_it"]!));
        Assert.Contains("previsión", Text(result["purchase"]!["say"]));
        Assert.Null(result["situation"]);
        Assert.Equal("Finanzas consultadas: previsión de saldo", Assert.Single(actions).Text);
    }

    [Fact]
    public async Task A_category_and_an_amount_are_two_reads_in_one_call()
    {
        Spent(new KashGastoCategoria(10, "Ropa"));
        Overview([Account("Nómina", 100)]);

        var (actions, result) = await ReadAsync("""{"category": "ropa", "amount": 50.5}""");

        Assert.Equal("10,00 €", Text(result["spending"]!["total"]));
        Assert.Equal("49,50 €", Text(result["purchase"]!["accounts"]![0]!["lowest_with_purchase"]));
        Assert.Equal(2, actions.Count);
    }

    // ---- 2.5 Permiso y fallos ----

    [Fact]
    public async Task The_tool_is_offered_only_with_permission_and_the_instructions_say_why_not()
    {
        async Task<(bool Offered, string System)> AskAsync(Guid user)
        {
            _ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, "Hola.", []));
            await Agent().RunAsync(user, "hola", [], [], "gsk_me", "capable/model", default, Madrid);
            var call = _ai.StepCalls[^1];
            return (call.Tools!.Any(t => t.Name == AgentTools.GetFinances), call.Messages[0].Content!);
        }

        var connected = Guid.NewGuid();
        _kash.Connect(connected);

        var allowed = await AskAsync(Me);
        Assert.True(allowed.Offered);
        Assert.Contains("Never give investment advice", allowed.System);

        var notAllowed = await AskAsync(connected);
        Assert.False(notAllowed.Offered);
        Assert.Contains("allow it in Settings > Kash", notAllowed.System);

        var stranger = await AskAsync(Guid.NewGuid());
        Assert.False(stranger.Offered);
        Assert.Contains("connect Kash", stranger.System);

        _kash.Options = Microsoft.Extensions.Options.Options.Create(new KashOptions());
        var notOffered = await AskAsync(Me);
        Assert.False(notOffered.Offered);
        Assert.Contains("You cannot see the user's spending", notOffered.System);
        Assert.DoesNotContain("Kash", notOffered.System);
        Assert.Empty(_kash.Client.FinanceCalls);
    }

    /// <summary>Aunque el modelo la llame sin que se le ofrezca, sin permiso no se lee nada.</summary>
    [Fact]
    public async Task Without_permission_a_call_reads_nothing()
    {
        _kash.Connect(Me);

        var (actions, result) = await ReadAsync("""{"category": "ropa"}""");

        Assert.Equal("not_allowed", Text(result["status"]));
        Assert.Empty(_kash.Client.FinanceCalls);
        Assert.Empty(actions);
    }

    [Fact]
    public async Task A_failure_gives_no_figures_and_a_rejected_token_asks_to_reconnect()
    {
        var (actions, down) = await ReadAsync("{}");
        Assert.Equal("kash_unavailable", Text(down["status"]));
        Assert.Empty(actions);
        Assert.False(_kash.Connections.Marked(Me));

        _ai.StepCalls.Clear();
        _kash.Client.Overview = new KashReadResult.TokenRejected();
        var (_, rejected) = await ReadAsync("{}");
        Assert.Equal("needs_reconnect", Text(rejected["status"]));
        Assert.True(_kash.Connections.Marked(Me));
    }

    [Fact]
    public async Task Nothing_read_reaches_the_logs()
    {
        Spent(new KashGastoCategoria(1234, "Secretos"));

        await ReadAsync("""{"category": "secretos"}""");

        var logs = string.Join('\n', _logger.Records) + string.Join('\n', _kash.FinancesLogger.Records);
        Assert.DoesNotContain("Secretos", logs);
        Assert.DoesNotContain("1234", logs);
        Assert.DoesNotContain(KashWorld.Token, logs);
    }

    // ---- 2.6 Coste ----

    /// <summary>El tope del diseño son unos 250 tokens por petición: a 4 caracteres por token, 1.000.</summary>
    [Fact]
    public void The_tool_and_its_instructions_stay_within_their_budget()
    {
        var tool = AgentTools.Finances;
        var size = tool.Name.Length + tool.Description.Length + JsonSerializer.Serialize(tool.Parameters).Length
            + AgentPrompt.Finances(KashAssistantAccess.Allowed).Length;

        Assert.InRange(size, 1, 1_000);
        Assert.InRange(AgentPrompt.Finances(KashAssistantAccess.NotConnected).Length, 1, 200);
    }
}
