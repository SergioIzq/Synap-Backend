using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Synap.Domain;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Synap.IntegrationTests;

/// <summary>
/// asistente-tareas-y-plan 2.2 a 2.4: la consulta de pendientes y las herramientas de tareas y plan
/// por la API real, contra Postgres.
/// </summary>
[Collection(ApiCollection.Name)]
public class AssistantTasksApiTests
{
    private const string Madrid = "Europe/Madrid";

    private readonly ApiFixture _api;

    public AssistantTasksApiTests(ApiFixture api)
    {
        _api = api;
        _api.CalendarEvents.Reset();
    }

    private static DateOnly Today => DateOnly.FromDateTime(UserClock.ToLocal(DateTime.UtcNow, Madrid));

    private async Task<(HttpClient Client, string Key, Guid UserId)> UserAsync()
    {
        var key = $"gsk_tasks_{Guid.NewGuid():N}";
        _api.Ai.AcceptKey(key, new LlmModel("capable/model", true));
        var client = _api.CreateClient();
        var (email, token) = await client.RegisterAndLoginAsync();
        client.WithBearer(token);
        (await client.PutAsJsonAsync("/api/settings/ai/groq-key", new { apiKey = key })).EnsureSuccessStatusCode();

        await using var connection = await _api.OpenConnectionAsync();
        return (client, key, await connection.ExecuteScalarAsync<Guid>("SELECT id FROM users WHERE email = @email", new { email }));
    }

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value").GetGuid();
    }

    private static async Task<Guid> AreaAsync(HttpClient client, string name, Guid? parentId = null)
        => await IdOfAsync(await client.PostAsJsonAsync("/api/areas", new { parentId, name }));

    private static async Task<Guid> TaskAsync(HttpClient client, Guid areaId, string title, DateOnly? due = null, string? status = null, string? priority = null)
        => await IdOfAsync(await client.PostAsJsonAsync(
            "/api/tasks", new { areaId, title, status, priority, dueDate = due?.ToString("yyyy-MM-dd") }));

    private async Task<(List<string> Titles, int Total)> PendingAsync(
        Guid userId, DateOnly? from = null, DateOnly? to = null, Guid? areaId = null, string[]? words = null, int limit = 25)
    {
        using var scope = _api.Services.CreateScope();
        var pending = await scope.ServiceProvider.GetRequiredService<IWorkTaskReadRepository>()
            .ListPendingAsync(userId, from, to, areaId, words ?? [], limit);
        return ([.. pending.Items.Select(t => t.Title)], pending.Total);
    }

    private async Task<JsonElement> AskAsync(HttpClient client, string key, string tool, object arguments)
    {
        _api.Ai.ScriptSteps(
            key,
            new AgentStepResult(AgentStepStatus.Ok, null, [new AgentToolCall("c1", tool, JsonSerializer.SerializeToElement(arguments))]),
            new AgentStepResult(AgentStepStatus.Ok, "Aquí tienes.", []));
        var response = await client.PostAsJsonAsync("/api/assistant/ask", new { question = "¿qué hay?", timezone = Madrid });
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value").GetProperty("actions");
    }

    [Fact]
    public async Task Pending_is_ordered_by_due_date_then_priority_without_done_ones()
    {
        var (client, _, userId) = await UserAsync();
        var area = await AreaAsync(client, "Montrel");
        await TaskAsync(client, area, "Sin fecha", priority: "high");
        await TaskAsync(client, area, "Hoy normal", Today);
        await TaskAsync(client, area, "Hoy alta", Today, priority: "high");
        await TaskAsync(client, area, "Vencida", Today.AddDays(-3), status: "inProgress");
        await TaskAsync(client, area, "Hecha", Today, status: "done");

        Assert.Equal((["Vencida", "Hoy alta", "Hoy normal", "Sin fecha"], 4), await PendingAsync(userId), PendingComparer);
        Assert.Equal((["Vencida", "Hoy alta", "Hoy normal"], 3), await PendingAsync(userId, to: Today), PendingComparer);
        Assert.Equal((["Hoy alta", "Hoy normal"], 2), await PendingAsync(userId, from: Today, to: Today), PendingComparer);
        Assert.Equal((["Vencida"], 4), await PendingAsync(userId, limit: 1), PendingComparer);
    }

    [Fact]
    public async Task An_area_brings_everything_inside_except_what_is_archived()
    {
        var (client, _, userId) = await UserAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var acme = await AreaAsync(client, "ACME", montrel);
        var old = await AreaAsync(client, "Antiguo", montrel);
        var casa = await AreaAsync(client, "Casa");
        await TaskAsync(client, montrel, "A");
        await TaskAsync(client, acme, "B");
        await TaskAsync(client, old, "Archivada");
        await TaskAsync(client, casa, "C");
        await using (var connection = await _api.OpenConnectionAsync())
        {
            await connection.ExecuteAsync("UPDATE areas SET archived_at = now() WHERE id = @old", new { old });
        }

        Assert.Equal((["A", "B"], 2), await PendingAsync(userId, areaId: montrel), PendingComparer);
        Assert.Equal((["A", "B", "C"], 3), await PendingAsync(userId), PendingComparer);
    }

    [Fact]
    public async Task Every_word_has_to_be_in_the_title_and_wildcards_are_text()
    {
        var (client, _, userId) = await UserAsync();
        var area = await AreaAsync(client, "Montrel");
        await TaskAsync(client, area, "Preparar la presentación de ACME");
        await TaskAsync(client, area, "Presentación interna");
        await TaskAsync(client, area, "Subir al 100%");

        Assert.Equal((["Preparar la presentación de ACME"], 1), await PendingAsync(userId, words: ["acme", "PRESENTACION"]), PendingComparer);
        Assert.Equal((["Subir al 100%"], 1), await PendingAsync(userId, words: ["%"]), PendingComparer);
    }

    [Fact]
    public async Task Another_users_tasks_are_never_read_even_with_the_same_area_name()
    {
        var (mine, key, userId) = await UserAsync();
        var (other, _, _) = await UserAsync();
        await TaskAsync(mine, await AreaAsync(mine, "Montrel"), "Mía");
        var foreign = await AreaAsync(other, "Montrel");
        await TaskAsync(other, foreign, "Ajena");

        Assert.Equal((["Mía"], 1), await PendingAsync(userId), PendingComparer);
        Assert.Equal(0, (await PendingAsync(userId, areaId: foreign)).Total);

        var action = Assert.Single((await AskAsync(mine, key, "list_tasks", new { area = "montrel" })).EnumerateArray());
        Assert.Equal("tasksRead", action.GetProperty("type").GetString());
        Assert.Equal("Tareas consultadas: en Montrel", action.GetProperty("text").GetString());
    }

    [Fact]
    public async Task The_assistant_creates_a_real_task()
    {
        var (client, key, _) = await UserAsync();
        var montrel = await AreaAsync(client, "Montrel");

        var action = Assert.Single((await AskAsync(client, key, "create_task", new
        {
            title = "Preparar la demo", area = "montrel", due = "mañana", priority = "high", minutes = 90, steps = new[] { "Guion" },
        })).EnumerateArray());

        Assert.Equal("taskCreated", action.GetProperty("type").GetString());
        var detail = (await (await client.GetAsync($"/api/tasks/{action.GetProperty("taskId").GetGuid()}")).ReadJsonAsync()).GetProperty("value");
        Assert.Equal("Preparar la demo", detail.GetProperty("title").GetString());
        Assert.Equal(montrel, detail.GetProperty("areaId").GetGuid());
        Assert.Equal(Today.AddDays(1).ToString("yyyy-MM-dd"), detail.GetProperty("dueDate").GetString());
        Assert.Equal(("high", 90), (detail.GetProperty("priority").GetString(), detail.GetProperty("estimatedMinutes").GetInt32()));
        Assert.Equal(1, detail.GetProperty("checklist").GetArrayLength());
    }

    [Fact]
    public async Task A_plan_is_proposed_and_nothing_is_written()
    {
        var (client, key, userId) = await UserAsync();
        var montrel = await AreaAsync(client, "Montrel");
        await TaskAsync(client, montrel, "Informe", Today.AddDays(1));

        var action = Assert.Single((await AskAsync(client, key, "propose_plan", new { day = "tomorrow", area = "Montrel" })).EnumerateArray());

        Assert.Equal("dayPlanned", action.GetProperty("type").GetString());
        Assert.Equal(Today.AddDays(1).ToString("yyyy-MM-dd"), action.GetProperty("day").GetString());
        Assert.Equal(montrel, action.GetProperty("areaId").GetGuid());

        await using var connection = await _api.OpenConnectionAsync();
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM calendar_events WHERE user_id = @userId", new { userId }));
        Assert.Equal(1, (await PendingAsync(userId)).Total);
    }

    private static readonly IEqualityComparer<(List<string> Titles, int Total)> PendingComparer =
        EqualityComparer<(List<string> Titles, int Total)>.Create((a, b) => a.Total == b.Total && a.Titles.SequenceEqual(b.Titles), x => x.Total);
}
