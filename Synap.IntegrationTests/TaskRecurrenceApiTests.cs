using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Synap.IntegrationTests;

/// <summary>
/// tareas-recurrentes tarea 1.4: completar una tarea que se repite crea la siguiente en la misma
/// operación y la devuelve, a través del pipeline HTTP real.
/// </summary>
[Collection(ApiCollection.Name)]
public class TaskRecurrenceApiTests
{
    private readonly ApiFixture _api;

    public TaskRecurrenceApiTests(ApiFixture api) => _api = api;

    // Sin zona configurada, el día del usuario es el de UTC.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    // 0 = lunes, como en la API.
    private static string WeeklyOnToday => $"weekly:{((int)Today.DayOfWeek + 6) % 7}";

    private async Task<HttpClient> SignedInAsync()
    {
        var client = _api.CreateClient();
        var (_, token) = await client.RegisterAndLoginAsync();
        return client.WithBearer(token);
    }

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value").GetGuid();
    }

    private static async Task<JsonElement> ValueAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string url) => await ValueAsync(await client.GetAsync(url));

    private static async Task<JsonElement> SetStatusAsync(HttpClient client, Guid taskId, string status)
        => await ValueAsync(await client.PatchAsJsonAsync($"/api/tasks/{taskId}/status", new { status }));

    [Fact]
    public async Task Completing_a_weekly_task_creates_and_returns_the_next_with_its_checklist_unchecked()
    {
        var client = await SignedInAsync();
        var area = await IdOfAsync(await client.PostAsJsonAsync("/api/areas", new { name = "Casa" }));
        var taskId = await IdOfAsync(await client.PostAsJsonAsync("/api/tasks", new
        {
            areaId = area,
            title = "Sacar la basura",
            priority = "high",
            dueDate = Today.ToString("yyyy-MM-dd"),
            recurrence = WeeklyOnToday,
            checklist = new[] { "Orgánico", "Envases" },
        }));

        var detail = await GetAsync(client, $"/api/tasks/{taskId}");
        Assert.Equal(WeeklyOnToday, detail.GetProperty("recurrence").GetString());
        var firstItem = detail.GetProperty("checklist")[0].GetProperty("id").GetGuid();
        (await client.PutAsJsonAsync($"/api/tasks/{taskId}/checklist/{firstItem}", new { done = true })).EnsureSuccessStatusCode();

        var change = await SetStatusAsync(client, taskId, "done");

        var occurrence = change.GetProperty("nextOccurrence");
        var nextId = occurrence.GetProperty("id").GetGuid();
        Assert.Equal(Today.AddDays(7).ToString("yyyy-MM-dd"), occurrence.GetProperty("dueDate").GetString());

        var next = await GetAsync(client, $"/api/tasks/{nextId}");
        Assert.Equal("todo", next.GetProperty("status").GetString());
        Assert.Equal("high", next.GetProperty("priority").GetString());
        Assert.Equal(WeeklyOnToday, next.GetProperty("recurrence").GetString());
        Assert.Equal(["Orgánico", "Envases"], next.GetProperty("checklist").EnumerateArray().Select(i => i.GetProperty("text").GetString()));
        Assert.All(next.GetProperty("checklist").EnumerateArray(), i => Assert.False(i.GetProperty("done").GetBoolean()));

        var completed = await GetAsync(client, $"/api/tasks/{taskId}");
        Assert.Equal("done", completed.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, completed.GetProperty("recurrence").ValueKind);

        // En las listas también viaja la repetición.
        var listed = (await GetAsync(client, $"/api/areas/{area}/tasks")).EnumerateArray().Single(t => t.GetProperty("id").GetGuid() == nextId);
        Assert.Equal(WeeklyOnToday, listed.GetProperty("recurrence").GetString());

        // Reabrir y volver a completar no crea otra.
        await SetStatusAsync(client, taskId, "todo");
        var again = await SetStatusAsync(client, taskId, "done");
        Assert.Equal(JsonValueKind.Null, again.GetProperty("nextOccurrence").ValueKind);
        Assert.Equal(2, (await GetAsync(client, $"/api/areas/{area}/tasks")).GetArrayLength());
    }

    [Fact]
    public async Task A_recurrence_needs_a_due_date_and_a_valid_rule()
    {
        var client = await SignedInAsync();
        var area = await IdOfAsync(await client.PostAsJsonAsync("/api/areas", new { name = "Casa" }));

        var undated = await client.PostAsJsonAsync("/api/tasks", new { areaId = area, title = "Regar", recurrence = "daily" });
        Assert.Equal(HttpStatusCode.BadRequest, undated.StatusCode);

        var day31 = await client.PostAsJsonAsync("/api/tasks", new { areaId = area, title = "Pagar", dueDate = "2026-12-31", recurrence = "monthly:31" });
        Assert.Equal(HttpStatusCode.BadRequest, day31.StatusCode);

        Assert.Equal(0, (await GetAsync(client, $"/api/areas/{area}/tasks")).GetArrayLength());
    }

    [Fact]
    public async Task Removing_the_due_date_removes_the_recurrence()
    {
        var client = await SignedInAsync();
        var area = await IdOfAsync(await client.PostAsJsonAsync("/api/areas", new { name = "Casa" }));
        var taskId = await IdOfAsync(await client.PostAsJsonAsync("/api/tasks", new
        {
            areaId = area, title = "Regar", dueDate = Today.ToString("yyyy-MM-dd"), recurrence = "daily",
        }));

        (await client.PutAsJsonAsync($"/api/tasks/{taskId}", new { title = "Regar", recurrence = "daily" })).EnsureSuccessStatusCode();

        var task = await GetAsync(client, $"/api/tasks/{taskId}");
        Assert.Equal(JsonValueKind.Null, task.GetProperty("dueDate").ValueKind);
        Assert.Equal(JsonValueKind.Null, task.GetProperty("recurrence").ValueKind);
    }

    [Fact]
    public async Task The_next_occurrence_is_created_even_in_an_archived_element()
    {
        var client = await SignedInAsync();
        var area = await IdOfAsync(await client.PostAsJsonAsync("/api/areas", new { name = "Proyecto viejo" }));
        var taskId = await IdOfAsync(await client.PostAsJsonAsync("/api/tasks", new
        {
            areaId = area, title = "Informe", dueDate = Today.ToString("yyyy-MM-dd"), recurrence = "daily",
        }));
        (await client.PostAsync($"/api/areas/{area}/archive", null)).EnsureSuccessStatusCode();

        var change = await SetStatusAsync(client, taskId, "done");

        var nextId = change.GetProperty("nextOccurrence").GetProperty("id").GetGuid();
        var next = await GetAsync(client, $"/api/tasks/{nextId}");
        Assert.Equal(area, next.GetProperty("areaId").GetGuid());
        Assert.Equal(Today.AddDays(1).ToString("yyyy-MM-dd"), next.GetProperty("dueDate").GetString());
    }
}
