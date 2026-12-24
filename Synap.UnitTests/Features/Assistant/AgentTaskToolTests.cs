using MediatR;
using Synap.Application.Features.Assistant.Agent;
using Synap.Application.Features.Calendar;
using Synap.Application.Features.Planning;
using Synap.Application.Features.Tasks;
using Synap.Domain;
using Synap.UnitTests.Features.Capture;
using Synap.UnitTests.Features.Settings;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Synap.UnitTests.Features.Assistant;

/// <summary>asistente-tareas-y-plan 2.1 a 2.4: consultar y crear tareas y proponer el plan, sobre los casos de uso reales.</summary>
public class AgentTaskToolTests
{
    private const string Madrid = "Europe/Madrid";
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly DateOnly Today = DateOnly.FromDateTime(UserClock.ToLocal(DateTime.UtcNow, Madrid));

    private readonly FakeAiServiceClient _ai = new();
    private readonly FakeAreaNodes _areas = new();
    private readonly FakePendingTasks _pending = new();
    private readonly TaskSender _sender;
    private readonly AssistantAgent _agent;

    private readonly Guid _montrel;
    private readonly Guid _acme;
    private readonly Guid _casa;

    public AgentTaskToolTests()
    {
        _montrel = _areas.Add("Montrel");
        _acme = _areas.Add("ACME", _montrel);
        _casa = _areas.Add("Casa");
        _sender = new TaskSender(_areas);
        _agent = new AssistantAgent(
            _ai, _sender, new NotesView(new FakeNoteRepository()), new Briefing.FakeCalendarReader(), new Journal.FakeJournalRepository(),
            _areas, _pending, new Kash.KashWorld().Finances(), new RecordingLogger<AssistantAgent>());
    }

    private static AgentStepResult Calls(string tool, params object[] arguments)
        => new(AgentStepStatus.Ok, null, [.. arguments.Select((a, i) => new AgentToolCall($"c{i}", tool, JsonSerializer.SerializeToElement(a)))]);

    /// <summary>Ejecuta las llamadas y devuelve sus resultados. La clasificación, si la hay, dice que no presume de nada.</summary>
    private async Task<(IReadOnlyList<AssistantAction> Actions, List<JsonNode> Results)> RunAsync(string tool, params object[] arguments)
    {
        _ai.Steps.Enqueue(Calls(tool, arguments));
        _ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, "Respuesta.", []));
        _ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, "NO", []));
        var outcome = await _agent.RunAsync(Me, "¿qué hay?", [], [], "gsk_me", "capable/model", default, Madrid);
        return (outcome.Answer!.Actions, [.. _ai.StepCalls[1].Messages.Where(m => m.Role == "tool").Select(m => JsonNode.Parse(m.Content!)!)]);
    }

    private static List<string> Texts(JsonNode? array) => [.. array!.AsArray().Select(n => (string)n!)];

    // ---- 2.1 Buscar por nombre ----

    [Fact]
    public void A_name_is_found_without_case_or_accents_and_archived_ones_never_arrive()
    {
        var lookup = new AreaLookup(_areas.Nodes);

        Assert.Equal(_montrel, Assert.Single(lookup.Find("MÓNTREL")).Id);
        Assert.Equal("Montrel › ACME", lookup.Path(Assert.Single(lookup.Find("acme")).Id));
        Assert.Empty(lookup.Find("Universidad"));
    }

    [Fact]
    public void Repeated_names_are_all_returned_and_each_choice_finds_its_own()
    {
        var web = _areas.Add("Web", _montrel);
        var deepWeb = _areas.Add("Web", _acme);
        var rootWeb = _areas.Add("Web");
        var lookup = new AreaLookup(_areas.Nodes);

        var matches = lookup.Find("web");
        Assert.Equal([web, deepWeb, rootWeb], matches.Select(m => m.Id));

        var choices = lookup.Choices(matches).ToList();
        Assert.Equal(["Montrel › Web", "Montrel › ACME › Web", "Web (ámbito)"], choices);
        Assert.Equal([web, deepWeb, rootWeb], choices.Select(c => Assert.Single(lookup.Find(c)).Id));
        Assert.Equal(deepWeb, Assert.Single(lookup.Find("acme/web")).Id);
    }

    [Fact]
    public void A_name_with_a_slash_is_a_name_first()
    {
        var id = _areas.Add("I/O", _casa);

        Assert.Equal(id, Assert.Single(new AreaLookup(_areas.Nodes).Find("i/o")).Id);
    }

    // ---- 2.2 list_tasks ----

    [Fact]
    public async Task Today_brings_overdue_ones_flagged_and_without_the_description()
    {
        _pending.Returns(
            _pending.Task("Vencida", _acme, Today.AddDays(-1), minutes: 90, done: 1, steps: 3),
            _pending.Task("De hoy", _montrel, Today));

        var (actions, results) = await RunAsync(AgentTools.ListTasks, new { range = "hoy" });

        var read = Assert.Single(_pending.Reads);
        Assert.Equal((Me, null, Today, null), (read.UserId, read.From, read.To, read.AreaId));
        var tasks = results[0]["tasks"]!.AsArray();
        Assert.True((bool)tasks[0]!["overdue"]!);
        Assert.Equal(("Montrel › ACME", 90, "1/3"), ((string)tasks[0]!["in"]!, (int)tasks[0]!["minutes"]!, (string)tasks[0]!["steps_done"]!));
        Assert.Null(tasks[1]!["overdue"]);

        var action = Assert.Single(actions);
        Assert.Equal(AssistantActionType.TasksRead, action.Type);
        Assert.StartsWith("Tareas consultadas: ", action.Text);
        Assert.DoesNotContain("Vencida", action.Text);
        Assert.Null(action.TaskId);
    }

    [Fact]
    public async Task A_later_period_starts_at_its_first_day()
    {
        var (_, results) = await RunAsync(AgentTools.ListTasks, new { range = "la semana que viene" });

        var read = Assert.Single(_pending.Reads);
        Assert.Equal(DayOfWeek.Monday, read.From!.Value.DayOfWeek);
        Assert.Equal(read.From.Value.AddDays(6), read.To);
        Assert.Contains("ninguna", (string)results[0]["say"]!);
    }

    [Fact]
    public async Task Area_and_words_reach_the_query_and_the_total_is_said()
    {
        _pending.Returns(_pending.Task("Demo", _acme));
        _pending.Total = 40;

        var (actions, results) = await RunAsync(AgentTools.ListTasks, new { area = "montrel", query = "demo  web" });

        var read = Assert.Single(_pending.Reads);
        Assert.Equal((_montrel, AgentTools.MaxTasksShown), (read.AreaId!.Value, read.Limit));
        Assert.Equal(["demo", "web"], read.Words);
        Assert.Equal(40, (int)results[0]["total"]!);
        Assert.Contains("40", (string)results[0]["say"]!);
        Assert.Equal("Tareas consultadas: en Montrel «demo  web»", Assert.Single(actions).Text);
    }

    [Theory]
    [InlineData("{\"area\":\"Universidad\"}", "unknown_area")]
    [InlineData("{\"range\":\"cuando estuve en Roma\"}", "unknown_range")]
    public async Task What_is_not_understood_reads_nothing(string arguments, string error)
    {
        var (actions, results) = await RunAsync(AgentTools.ListTasks, JsonNode.Parse(arguments)!);

        Assert.Equal(error, (string)results[0]["error"]!);
        Assert.Empty(_pending.Reads);
        Assert.Empty(actions);
        if (error == "unknown_area") Assert.Equal(["Montrel", "Casa"], Texts(results[0]["areas"]));
    }

    // ---- 2.3 create_task ----

    [Fact]
    public async Task Creates_with_every_field()
    {
        var (actions, results) = await RunAsync(AgentTools.CreateTask, new
        {
            title = " Preparar la demo ", area = "montrel", due = "mañana", priority = "high", minutes = 90, steps = new[] { "Guion", "Ensayo" },
        });

        var task = Assert.Single(_sender.Tasks.All);
        Assert.Equal(("Preparar la demo", _montrel, Today.AddDays(1)), (task.Title, task.AreaId.Value, task.DueDate!.Value));
        Assert.Equal((WorkTaskPriority.High, 90), (task.Priority, task.EstimatedMinutes!.Value));
        Assert.Equal(["Guion", "Ensayo"], task.Checklist.Select(i => i.Text));
        Assert.Null(results[0]["say"]);

        var action = Assert.Single(actions);
        Assert.Equal((AssistantActionType.TaskCreated, task.Id.Value, "Preparar la demo"), (action.Type, action.TaskId!.Value, action.Title));
        Assert.Null(action.NoteId);
    }

    [Theory]
    [InlineData("{\"title\":\"Dentista\"}", "missing_area")]
    [InlineData("{\"title\":\"Dentista\",\"area\":\"Salud\"}", "unknown_area")]
    [InlineData("{\"title\":\"Dentista\",\"area\":\"Web\"}", "ambiguous_area")]
    [InlineData("{\"title\":\"Dentista\",\"area\":\"Casa\",\"due\":\"esta semana\"}", "unknown_day")]
    [InlineData("{\"title\":\"Dentista\",\"area\":\"Casa\",\"due\":\"cuando pueda\"}", "unknown_day")]
    public async Task In_doubt_nothing_is_created_and_it_asks(string arguments, string error)
    {
        _areas.Add("Web", _montrel);
        _areas.Add("Web", _casa);

        var (actions, results) = await RunAsync(AgentTools.CreateTask, JsonNode.Parse(arguments)!);

        Assert.Equal(error, (string)results[0]["error"]!);
        Assert.False((bool)results[0]["created"]!);
        Assert.NotNull(results[0]["say"]);
        Assert.Empty(_sender.Tasks.All);
        Assert.Empty(actions);
        if (error == "ambiguous_area") Assert.Equal(["Montrel › Web", "Casa › Web"], Texts(results[0]["options"]));
    }

    [Theory]
    [InlineData("{\"title\":\" \",\"area\":\"Casa\"}")]
    [InlineData("{\"title\":\"A\",\"area\":\"Casa\",\"minutes\":20}")]
    [InlineData("{\"title\":\"A\",\"area\":\"Casa\",\"minutes\":\"hora y media\"}")]
    [InlineData("{\"title\":\"A\",\"area\":\"Casa\",\"priority\":\"urgente\"}")]
    public async Task Invalid_values_are_refused_as_on_the_web(string arguments)
    {
        var (actions, results) = await RunAsync(AgentTools.CreateTask, JsonNode.Parse(arguments)!);

        Assert.NotNull(results[0]["error"]);
        Assert.Empty(_sender.Tasks.All);
        Assert.Empty(actions);
    }

    [Theory]
    [InlineData("mañana a las 10")]
    [InlineData("mañana 10:30")]
    public async Task A_time_is_not_lost_in_silence(string due)
    {
        var (_, results) = await RunAsync(AgentTools.CreateTask, new { title = "Llamar", area = "Casa", due });

        Assert.Equal(Today.AddDays(1), Assert.Single(_sender.Tasks.All).DueDate);
        Assert.Contains("no tienen hora", (string)results[0]["say"]!);
    }

    [Fact]
    public async Task Repeating_the_call_creates_one_and_another_day_is_another_task()
    {
        var (actions, results) = await RunAsync(
            AgentTools.CreateTask,
            new { title = "Regar", area = "Casa", due = "mañana" },
            new { title = "regar", area = "casa", due = "mañana" },
            new { title = "Regar", area = "Casa", due = "pasado mañana" });

        Assert.Equal(2, _sender.Tasks.All.Count);
        Assert.Equal(2, actions.Count);
        Assert.True((bool)results[1]["already_created"]!);
        Assert.Equal((string)results[0]["id"]!, (string)results[1]["id"]!);
    }

    // ---- 2.4 propose_plan ----

    [Fact]
    public async Task Tomorrow_uses_the_default_hours_and_says_nothing_is_reserved()
    {
        _sender.Candidates = [_pending.Candidate("Informe", _acme, 60), _pending.Candidate("Enorme", _montrel, 600)];

        var (actions, results) = await RunAsync(AgentTools.ProposePlan, new { day = "tomorrow" });

        var plan = Assert.Single(results[0]["plan"]!.AsArray())!;
        Assert.Equal(("09:00", "10:00", "Montrel › ACME"), ((string)plan["start"]!, (string)plan["end"]!, (string)plan["in"]!));
        Assert.Equal("Enorme", (string)results[0]["does_not_fit"]![0]!["title"]!);
        Assert.Equal("09:00-19:00, pausa 14:00-15:00", (string)results[0]["hours"]!);
        Assert.Contains("no se ha reservado nada", (string)results[0]["say"]!);
        Assert.Contains("ningún calendario", (string)results[0]["say"]!);

        var action = Assert.Single(actions);
        Assert.Equal((AssistantActionType.DayPlanned, Today.AddDays(1), null), (action.Type, action.Day!.Value, action.AreaId));
        Assert.StartsWith("Plan propuesto: ", action.Text);
        Assert.DoesNotContain("Informe", action.Text);
        Assert.Empty(_sender.Tasks.All);
    }

    /// <summary>planificar-al-crear-tarea 1.5: el rato puede ser de otro día.</summary>
    [Fact]
    public async Task With_everything_reserved_it_says_so_without_naming_that_day()
    {
        var candidate = _pending.Candidate("Informe", _montrel, 60);
        _sender.Candidates = [candidate];
        var start = DateTime.UtcNow.AddHours(1);
        _sender.Calendar = new CalendarReadResult.Ok(
            [new CalendarEvent("Informe", start, start.AddHours(1), Block: new CalendarEventBlock(Guid.NewGuid(), candidate.Task.Id))],
            CalendarCopyState.Fresh(DateTime.UtcNow));

        var (_, results) = await RunAsync(AgentTools.ProposePlan, new { day = "tomorrow" });

        Assert.Contains("ese día u otro antes de vencer", (string)results[0]["say"]!);
    }

    [Fact]
    public async Task The_hours_and_the_ambito_said_are_used()
    {
        _sender.Candidates = [_pending.Candidate("Informe", _montrel, 60)];

        var (actions, results) = await RunAsync(AgentTools.ProposePlan, new { day = "tomorrow", area = "montrel", from = "16", to = "20:00" });

        var query = Assert.Single(_sender.Plans);
        Assert.Equal((new TimeOnly(16, 0), new TimeOnly(20, 0), null, _montrel), (query.From!.Value, query.To!.Value, query.BreakFrom, query.AreaId!.Value));
        Assert.Equal("16:00", (string)results[0]["plan"]![0]!["start"]!);
        Assert.Equal(_montrel, Assert.Single(actions).AreaId);
        Assert.EndsWith("en Montrel", actions[0].Text);
    }

    [Fact]
    public async Task Today_after_hours_says_so()
    {
        _sender.Candidates = [_pending.Candidate("Informe", _montrel, 60)];

        // Un horario de un minuto a medianoche ya ha terminado a cualquier hora del día.
        var (_, results) = await RunAsync(AgentTools.ProposePlan, new { day = "today", from = "0:00", to = "0:01" });

        Assert.Equal(Today, Assert.Single(_sender.Plans).Date);
        // En el propio minuto de medianoche el horario aún no ha acabado.
        if (UserClock.ToLocal(DateTime.UtcNow, Madrid).TimeOfDay > TimeSpan.FromMinutes(2))
        {
            Assert.Contains("ya ha terminado", (string)results[0]["say"]!);
        }
    }

    [Fact]
    public async Task Without_candidates_it_says_so_and_shows_no_plan()
    {
        var (actions, results) = await RunAsync(AgentTools.ProposePlan, new { day = "tomorrow" });

        Assert.Contains("No hay tareas", (string)results[0]["say"]!);
        Assert.Empty(actions);
    }

    [Fact]
    public async Task A_stale_copy_is_said()
    {
        _sender.Candidates = [_pending.Candidate("Informe", _montrel, 60)];
        _sender.Calendar = new CalendarReadResult.Ok([], new CalendarCopyState(DateTime.UtcNow.AddDays(-2), NeedsReconnect: true, SyncFailing: false));

        var (_, results) = await RunAsync(AgentTools.ProposePlan, new { day = "tomorrow" });

        Assert.Contains("no se sincroniza desde", (string)results[0]["say"]!);
        Assert.Contains("reconecte", (string)results[0]["say"]!);
    }

    [Theory]
    [InlineData("{\"day\":\"jueves\"}", "unsupported_day")]
    [InlineData("{\"day\":\"tomorrow\",\"from\":\"por la tarde\"}", "unknown_hours")]
    [InlineData("{\"day\":\"tomorrow\",\"area\":\"ACME\"}", "not_an_ambito")]
    [InlineData("{\"day\":\"tomorrow\",\"area\":\"Universidad\"}", "unknown_area")]
    public async Task What_cannot_be_planned_is_said(string arguments, string error)
    {
        var (actions, results) = await RunAsync(AgentTools.ProposePlan, JsonNode.Parse(arguments)!);

        Assert.Equal(error, (string)results[0]["error"]!);
        Assert.Empty(_sender.Plans);
        Assert.Empty(actions);
    }

    // ---- 2.6 y 2.7 Instrucciones y coste ----

    [Fact]
    public void Instructions_say_what_it_cannot_do_with_tasks()
    {
        Assert.Contains("unless list_tasks or propose_plan has just told you", AgentPrompt.Instructions);
        Assert.Contains("You cannot complete, change, move or delete a task", AgentPrompt.Instructions);
        Assert.Contains("only for today or tomorrow", AgentPrompt.Instructions);
    }

    /// <summary>El tope del diseño son unos 700 tokens por petición: a 4 caracteres por token, 2.800.</summary>
    [Fact]
    public void The_three_tools_stay_within_their_budget()
    {
        var size = AgentTools.All
            .Where(t => t.Name is AgentTools.ListTasks or AgentTools.CreateTask or AgentTools.ProposePlan)
            .Sum(t => t.Name.Length + t.Description.Length + JsonSerializer.Serialize(t.Parameters).Length);

        Assert.InRange(size, 1, 2_300);
    }
}

/// <summary>El árbol de un usuario; los archivados no llegan, como en la consulta real.</summary>
internal sealed class FakeAreaNodes : IAreaReadRepository
{
    private readonly List<AreaNode> _nodes = [];

    public IReadOnlyList<AreaNode> Nodes => _nodes;

    public Guid Add(string name, Guid? parent = null)
    {
        var id = Guid.NewGuid();
        _nodes.Add(new AreaNode(id, parent, name, null, null, null, null, _nodes.Count, 0, 0, 0));
        return id;
    }

    public Task<IReadOnlyList<AreaNode>> TreeAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AreaNode>>(_nodes);

    public Task<AreaLineage?> LineageAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default)
        => Task.FromResult(_nodes.Find(n => n.Id == areaId) is { } node ? new AreaLineage([new AreaCrumb(node.Id, node.Name, null, null)], false) : null);

    public Task<IReadOnlyList<ArchivedArea>> ArchivedAsync(Guid userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> IsInSubtreeAsync(Guid areaId, Guid candidateId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<AreaNode>> ChildrenAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>Devuelve las pendientes que diga el test y apunta con qué se pidieron; la consulta se prueba contra Postgres.</summary>
internal sealed class FakePendingTasks : IWorkTaskReadRepository
{
    private IReadOnlyList<TaskSummary> _items = [];

    public int? Total { get; set; }

    public List<(Guid UserId, DateOnly? From, DateOnly? To, Guid? AreaId, IReadOnlyList<string> Words, int Limit)> Reads { get; } = [];

    public void Returns(params TaskSummary[] items) => _items = items;

    public TaskSummary Task(string title, Guid areaId, DateOnly? due = null, int? minutes = null, int done = 0, int steps = 0)
        => new(Guid.NewGuid(), title, "todo", "medium", due, areaId, "x", null, done, steps, DateTime.UtcNow, null, minutes);

    public PlanCandidate Candidate(string title, Guid areaId, int? minutes) => new(Task(title, areaId, minutes: minutes), areaId, "x");

    public Task<PendingTasks> ListPendingAsync(
        Guid userId, DateOnly? from, DateOnly? to, Guid? areaId, IReadOnlyList<string> words, int limit, CancellationToken cancellationToken = default)
    {
        Reads.Add((userId, from, to, areaId, words, limit));
        return System.Threading.Tasks.Task.FromResult(new PendingTasks(_items, Total ?? _items.Count));
    }

    public Task<IReadOnlyList<TaskSummary>> ListByAreaAsync(Guid userId, Guid areaId, bool includeDescendants, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<TaskSummary>> ListByDueRangeAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<TodayTask>> ListForTodayAsync(Guid userId, DateOnly today, Guid? rootAreaId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<PlanCandidate>> ListForPlanAsync(Guid userId, DateOnly day, Guid? rootAreaId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyList<TaskSearchHit>> SearchAsync(Guid userId, string text, int limit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<Guid, string>> TitlesAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>Crea con el caso de uso real y calcula el plan con las reglas reales sobre los datos del test.</summary>
internal sealed class TaskSender(IAreaReadRepository areas) : ISender
{
    private static readonly Guid Me = Guid.NewGuid();

    public FakeTaskRepository Tasks { get; } = new();
    public List<GetDayPlanQuery> Plans { get; } = [];
    public IReadOnlyList<PlanCandidate> Candidates { get; set; } = [];
    public CalendarReadResult Calendar { get; set; } = new CalendarReadResult.NotConnected();

    public async Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
    {
        switch (request)
        {
            case CreateTaskCommand create:
                return (TResponse)(object)await new CreateTaskCommandHandler(Tasks, areas, new FakeUnitOfWork(), new FakeUserContext(Me)).Handle(create, cancellationToken);
            case GetDayPlanQuery plan:
                Plans.Add(plan);
                Assert.Null(GetDayPlanQueryHandler.Check(plan, DateTime.UtcNow, plan.Timezone));
                return (TResponse)(object)SergioIzq.Domain.Kernel.Abstractions.Results.Result.Success(
                    GetDayPlanQueryHandler.Build(plan, DateTime.UtcNow, plan.Timezone, Candidates, Calendar));
            default:
                throw new NotSupportedException(request.GetType().Name);
        }
    }

    public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();

    public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
