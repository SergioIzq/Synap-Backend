using Dapper;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Synap.IntegrationTests;

/// <summary>objetivos-en-ambitos 1.3 a 1.8 (specs/objetivos y specs/ambitos «Borrar un elemento vacío»).</summary>
[Collection(ApiCollection.Name)]
public class GoalsApiTests
{
    private readonly ApiFixture _api;

    public GoalsApiTests(ApiFixture api) => _api = api;

    private async Task<HttpClient> SignedInAsync()
    {
        var client = _api.CreateClient();
        var (_, token) = await client.RegisterAndLoginAsync();
        return client.WithBearer(token);
    }

    private static async Task<Guid> PostAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value").GetGuid();
    }

    private static Task<Guid> AreaAsync(HttpClient client, string name, Guid? parentId = null)
        => PostAsync(client, "/api/areas", new { parentId, name });

    private static Task<Guid> TaskAsync(HttpClient client, Guid areaId, string title, string? dueDate = null, string? recurrence = null)
        => PostAsync(client, "/api/tasks", new { areaId, title, dueDate, recurrence });

    private static Task<Guid> GoalAsync(HttpClient client, Guid areaId, string title, Guid[]? taskIds = null, string? targetDate = null)
        => PostAsync(client, $"/api/areas/{areaId}/goals", new { measure = "tasks", title, taskIds, targetDate });

    private static async Task<List<JsonElement>> ListAsync(HttpClient client, Guid areaId)
    {
        var response = await client.GetAsync($"/api/areas/{areaId}/goals");
        response.EnsureSuccessStatusCode();
        return [.. (await response.ReadJsonAsync()).GetProperty("value").EnumerateArray()];
    }

    private static Task<HttpResponseMessage> LinkAsync(HttpClient client, Guid goal, params Guid[] taskIds)
        => client.PutAsJsonAsync($"/api/goals/{goal}", new { title = "Lanzar", taskIds });

    private static async Task DoneAsync(HttpClient client, Guid task)
        => (await client.PatchAsJsonAsync($"/api/tasks/{task}/status", new { status = "done" })).EnsureSuccessStatusCode();

    private static (int Progress, int Done, int Total) Measured(JsonElement goal)
        => (goal.GetProperty("progress").GetInt32(), goal.GetProperty("tasksDone").GetInt32(), goal.GetProperty("tasksTotal").GetInt32());

    [Fact]
    public async Task Progress_follows_the_linked_tasks_of_the_element_and_its_descendants()
    {
        var client = await SignedInAsync();
        var acme = await AreaAsync(client, "ACME");
        var web = await AreaAsync(client, "Web", acme);
        var own = await TaskAsync(client, acme, "Contrato");
        var nested = await TaskAsync(client, web, "Maquetar");
        var third = await TaskAsync(client, web, "Desplegar");
        await GoalAsync(client, acme, "Lanzar", [own, nested, third]);

        await DoneAsync(client, nested);
        Assert.Equal((33, 1, 3), Measured(Assert.Single(await ListAsync(client, acme))));

        (await client.DeleteAsync($"/api/tasks/{own}")).EnsureSuccessStatusCode();
        var goal = Assert.Single(await ListAsync(client, acme));
        Assert.Equal((50, 1, 2), Measured(goal));
        Assert.Contains(goal.GetProperty("tasks").EnumerateArray(), t => t.GetProperty("areaName").GetString() == "Web");
        Assert.Empty(await ListAsync(client, web));
    }

    [Fact]
    public async Task Tasks_from_elsewhere_are_rejected_but_a_moved_one_stays()
    {
        var client = await SignedInAsync();
        var acme = await AreaAsync(client, "ACME");
        var other = await AreaAsync(client, "Casa");
        var task = await TaskAsync(client, acme, "Contrato");
        var foreign = await TaskAsync(client, other, "Pintar");
        var goal = await GoalAsync(client, acme, "Lanzar", [task]);

        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(client, goal, task, foreign)).StatusCode);
        Assert.Equal(1, Measured(Assert.Single(await ListAsync(client, acme))).Total);

        (await client.PostAsJsonAsync($"/api/tasks/{task}/move", new { areaId = other })).EnsureSuccessStatusCode();
        (await LinkAsync(client, goal, task, await TaskAsync(client, acme, "Facturar"))).EnsureSuccessStatusCode();
        Assert.Equal(2, Measured(Assert.Single(await ListAsync(client, acme))).Total);
    }

    [Fact]
    public async Task The_next_occurrence_of_a_repeating_task_is_not_linked()
    {
        var client = await SignedInAsync();
        var acme = await AreaAsync(client, "ACME");
        await GoalAsync(client, acme, "Lanzar", [await TaskAsync(client, acme, "Informe", "2026-12-14", "daily")]);
        var task = Assert.Single(await ListAsync(client, acme)).GetProperty("tasks")[0].GetProperty("id").GetGuid();

        await DoneAsync(client, task);

        Assert.Equal((100, 1, 1), Measured(Assert.Single(await ListAsync(client, acme))));
    }

    [Fact]
    public async Task A_goal_by_value_keeps_its_decimals_and_can_be_achieved_and_reopened()
    {
        var client = await SignedInAsync();
        var home = await AreaAsync(client, "Casa");
        var goal = await PostAsync(client, $"/api/areas/{home}/goals", new { measure = "value", title = "Peso", startValue = 80, targetValue = 75, unit = "kg" });

        (await client.PutAsJsonAsync($"/api/goals/{goal}/value", new { value = 77.5 })).EnsureSuccessStatusCode();
        (await client.PostAsync($"/api/goals/{goal}/achieve", null)).EnsureSuccessStatusCode();
        var saved = Assert.Single(await ListAsync(client, home));
        Assert.Equal(77.5m, saved.GetProperty("currentValue").GetDecimal());
        Assert.Equal(50, saved.GetProperty("progress").GetInt32());
        Assert.Equal(JsonValueKind.String, saved.GetProperty("achievedAt").ValueKind);

        (await client.PostAsync($"/api/goals/{goal}/reopen", null)).EnsureSuccessStatusCode();
        saved = Assert.Single(await ListAsync(client, home));
        Assert.False(saved.TryGetProperty("achievedAt", out var achieved) && achieved.ValueKind != JsonValueKind.Null);
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(client, goal, Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task Goals_are_listed_open_first_by_date()
    {
        var client = await SignedInAsync();
        var acme = await AreaAsync(client, "ACME");
        await GoalAsync(client, acme, "Sin fecha");
        await GoalAsync(client, acme, "Marzo", targetDate: "2027-03-01");
        var achieved = await GoalAsync(client, acme, "Conseguido", targetDate: "2026-01-01");
        await GoalAsync(client, acme, "Enero", targetDate: "2027-01-01");
        (await client.PostAsync($"/api/goals/{achieved}/achieve", null)).EnsureSuccessStatusCode();

        Assert.Equal(["Enero", "Marzo", "Sin fecha", "Conseguido"], (await ListAsync(client, acme)).Select(g => g.GetProperty("title").GetString()));
    }

    [Fact]
    public async Task Another_users_goals_elements_and_tasks_do_not_exist()
    {
        var owner = await SignedInAsync();
        var acme = await AreaAsync(owner, "ACME");
        var task = await TaskAsync(owner, acme, "Contrato");
        var goal = await GoalAsync(owner, acme, "Lanzar", [task]);

        var stranger = await SignedInAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/areas/{acme}/goals")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await LinkAsync(stranger, goal)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync($"/api/goals/{goal}")).StatusCode);
        var mine = await AreaAsync(stranger, "Mío");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await stranger.PostAsJsonAsync($"/api/areas/{mine}/goals", new { measure = "tasks", title = "x", taskIds = new[] { task } })).StatusCode);

        Assert.Single(await ListAsync(owner, acme));
    }

    [Fact]
    public async Task An_element_with_goals_cannot_be_deleted_and_deleting_the_goal_keeps_its_tasks()
    {
        var client = await SignedInAsync();
        var parent = await AreaAsync(client, "ACME");
        var empty = await AreaAsync(client, "Vacío", parent);
        var task = await TaskAsync(client, parent, "Contrato");
        var blocking = await GoalAsync(client, empty, "Lanzar");
        var linked = await GoalAsync(client, parent, "Firmar", [task]);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync($"/api/areas/{empty}")).StatusCode);
        (await client.DeleteAsync($"/api/goals/{blocking}")).EnsureSuccessStatusCode();
        (await client.DeleteAsync($"/api/areas/{empty}")).EnsureSuccessStatusCode();

        (await client.DeleteAsync($"/api/goals/{linked}")).EnsureSuccessStatusCode();
        (await client.GetAsync($"/api/tasks/{task}")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Deleting_the_account_deletes_its_goals()
    {
        var client = await SignedInAsync();
        var acme = await AreaAsync(client, "ACME");
        var goal = await GoalAsync(client, acme, "Lanzar", [await TaskAsync(client, acme, "Contrato")]);

        (await client.DeleteAsJsonAsync("/api/users/me", new { password = ApiClientExtensions.Password })).EnsureSuccessStatusCode();

        await using var connection = await _api.OpenConnectionAsync();
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM goals WHERE id = @goal", new { goal }));
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT COUNT(*)::int FROM goal_tasks WHERE goal_id = @goal", new { goal }));
    }
}
