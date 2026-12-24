using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Synap.IntegrationTests;

/// <summary>
/// planificar-mi-dia 1.2, 1.4 y 1.6: la duración de una tarea y `GET /api/plan` contra Postgres. Se
/// planifica siempre mañana, para que el resultado no dependa de la hora a la que corren los tests.
/// </summary>
[Collection(ApiCollection.Name)]
public class DayPlanApiTests
{
    private const string Madrid = "Europe/Madrid";

    private readonly ApiFixture _api;

    public DayPlanApiTests(ApiFixture api) => _api = api;

    private static DateOnly Tomorrow => DateOnly.FromDateTime(UserClock.ToLocal(DateTime.UtcNow, Madrid)).AddDays(1);

    private async Task<HttpClient> SignedInAsync()
    {
        var client = _api.CreateClient();
        var (email, token) = await client.RegisterAndLoginAsync();
        client.WithBearer(token);
        var userId = await CalendarApiSupport.UserIdAsync(_api, email);

        using var scope = _api.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SynapDbContext>();
        await context.Database.ExecuteSqlAsync($"UPDATE users SET timezone = {Madrid} WHERE id = {userId}");
        return client;
    }

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value").GetGuid();
    }

    private static async Task<Guid> AreaAsync(HttpClient client, string name, Guid? parentId = null)
        => await IdOfAsync(await client.PostAsJsonAsync("/api/areas", new { parentId, name }));

    private static async Task<Guid> TaskAsync(
        HttpClient client, Guid areaId, string title, DateOnly? due = null, string? status = null, string? priority = null, int? estimatedMinutes = null)
        => await IdOfAsync(await client.PostAsJsonAsync(
            "/api/tasks", new { areaId, title, status, priority, dueDate = due?.ToString("yyyy-MM-dd"), estimatedMinutes }));

    private static string Url(DateOnly date, string hours = "from=00:00&to=23:45") => $"/api/plan?date={date:yyyy-MM-dd}&{hours}";

    private static async Task<JsonElement> ValueAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static List<string> Planned(JsonElement plan)
        => [.. plan.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("task").GetProperty("title").GetString()!)];

    [Fact]
    public async Task The_estimate_is_saved_returned_and_removed()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Trabajo");
        var id = await TaskAsync(client, area, "Demo", estimatedMinutes: 90);

        Assert.Equal(90, (await ValueAsync(client, $"/api/tasks/{id}")).GetProperty("estimatedMinutes").GetInt32());
        Assert.Equal(90, (await ValueAsync(client, $"/api/areas/{area}/tasks"))[0].GetProperty("estimatedMinutes").GetInt32());

        (await client.PatchAsJsonAsync($"/api/tasks/{id}/status", new { status = "inProgress" })).EnsureSuccessStatusCode();
        var today = await ValueAsync(client, "/api/today");
        Assert.Equal(90, today.GetProperty("inProgress").GetProperty("items")[0].GetProperty("estimatedMinutes").GetInt32());

        var invalid = await client.PutAsJsonAsync($"/api/tasks/{id}", new { title = "Demo", estimatedMinutes = 20 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        (await client.PutAsJsonAsync($"/api/tasks/{id}", new { title = "Demo" })).EnsureSuccessStatusCode();
        var removed = await ValueAsync(client, $"/api/tasks/{id}");
        Assert.False(removed.TryGetProperty("estimatedMinutes", out var value) && value.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Candidates_come_in_order_and_the_rest_stay_out()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Trabajo");
        await TaskAsync(client, area, "En 7 días, alta", Tomorrow.AddDays(7), priority: "high");
        await TaskAsync(client, area, "En 7 días, baja", Tomorrow.AddDays(7), priority: "low");
        await TaskAsync(client, area, "En curso sin fecha", status: "inProgress");
        await TaskAsync(client, area, "En curso lejana", Tomorrow.AddDays(30), "inProgress");
        await TaskAsync(client, area, "Vence mañana", Tomorrow);
        await TaskAsync(client, area, "Vencida", Tomorrow.AddDays(-5));
        await TaskAsync(client, area, "Vencida, alta", Tomorrow.AddDays(-1), priority: "high");
        await TaskAsync(client, area, "En 8 días", Tomorrow.AddDays(8), priority: "high");
        await TaskAsync(client, area, "Sin fecha", priority: "high");
        await TaskAsync(client, area, "Hecha", Tomorrow, "done");
        var archived = await AreaAsync(client, "Antiguo");
        await TaskAsync(client, await AreaAsync(client, "Hijo", archived), "Archivada", Tomorrow);
        (await client.PostAsync($"/api/areas/{archived}/archive", null)).EnsureSuccessStatusCode();

        var plan = await ValueAsync(client, Url(Tomorrow));

        Assert.Equal(
            ["Vencida, alta", "Vencida", "Vence mañana", "En curso lejana", "En curso sin fecha", "En 7 días, alta", "En 7 días, baja"],
            Planned(plan));
        Assert.Equal(Tomorrow.ToString("yyyy-MM-dd"), plan.GetProperty("date").GetString());
    }

    [Fact]
    public async Task An_area_keeps_only_its_tasks_and_a_foreign_one_does_not_exist()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        await TaskAsync(client, await AreaAsync(client, "Web", montrel), "De Montrel", Tomorrow);
        await TaskAsync(client, await AreaAsync(client, "Universidad"), "De la uni", Tomorrow);

        var plan = await ValueAsync(client, $"{Url(Tomorrow)}&areaId={montrel}");
        Assert.Equal(["De Montrel"], Planned(plan));
        Assert.Equal(montrel, plan.GetProperty("items")[0].GetProperty("task").GetProperty("rootAreaId").GetGuid());

        var other = await SignedInAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{Url(Tomorrow)}&areaId={montrel}")).StatusCode);
        Assert.Empty(Planned(await ValueAsync(other, Url(Tomorrow))));
    }

    [Fact]
    public async Task Hours_and_what_does_not_fit_come_back()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Trabajo");
        await TaskAsync(client, area, "Larga", Tomorrow, priority: "high", estimatedMinutes: 240);
        await TaskAsync(client, area, "Normal", Tomorrow);

        var plan = await ValueAsync(client, Url(Tomorrow, "from=09:00&to=12:00&breakFrom=10:00&breakTo=10:30"));

        Assert.Equal(["Normal"], Planned(plan));
        var item = plan.GetProperty("items")[0];
        Assert.True(item.GetProperty("durationAssumed").GetBoolean());
        Assert.Equal(new TimeOnly(9, 0), TimeOnly.FromDateTime(UserClock.ToLocal(item.GetProperty("startUtc").GetDateTime(), Madrid)));
        Assert.Equal(1, plan.GetProperty("unplaced").GetProperty("total").GetInt32());
        Assert.Equal(240, plan.GetProperty("unplaced").GetProperty("items")[0].GetProperty("minutes").GetInt32());
    }

    /// <summary>Quien no ha usado el asistente ni los recordatorios no tiene zona guardada: manda la del navegador.</summary>
    [Fact]
    public async Task The_browser_timezone_wins_and_an_unknown_one_is_ignored()
    {
        var client = _api.CreateClient();
        client.WithBearer((await client.RegisterAndLoginAsync()).Token);
        await TaskAsync(client, await AreaAsync(client, "Trabajo"), "Demo", Tomorrow);

        async Task<DateTime> StartAsync(HttpClient who, string zone)
            => (await ValueAsync(who, Url(Tomorrow, $"from=09:00&to=19:00&timezone={zone}"))).GetProperty("items")[0].GetProperty("startUtc").GetDateTime();

        Assert.Equal(UserClock.ToUtc(Tomorrow.ToDateTime(new TimeOnly(9, 0)), Madrid), await StartAsync(client, Madrid));

        var stored = await SignedInAsync();
        await TaskAsync(stored, await AreaAsync(stored, "Trabajo"), "Demo", Tomorrow);
        Assert.Equal(UserClock.ToUtc(Tomorrow.ToDateTime(new TimeOnly(9, 0)), Madrid), await StartAsync(stored, "No/Existe"));
    }

    /// <summary>planificar-al-crear-tarea 1.3: `GET /api/plan/slot`.</summary>
    [Fact]
    public async Task The_first_slot_comes_back_and_wrong_requests_do_not()
    {
        var client = await SignedInAsync();
        var after = Uri.EscapeDataString(UserClock.ToUtc(Tomorrow.ToDateTime(new TimeOnly(10, 7)), Madrid).ToString("O"));
        const string hours = "minutes=60&from=09:00&to=19:00&weekends=true";

        var found = await ValueAsync(client, $"/api/plan/slot?{hours}&after={after}&dueDate={Tomorrow.AddDays(-1):yyyy-MM-dd}");

        var slot = found.GetProperty("slot");
        Assert.Equal(UserClock.ToUtc(Tomorrow.ToDateTime(new TimeOnly(10, 15)), Madrid), slot.GetProperty("startUtc").GetDateTime());
        Assert.True(slot.GetProperty("afterDueDate").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/plan/slot?minutes=5&from=09:00&to=19:00")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/plan/slot?minutes=60&from=19:00&to=09:00")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.CreateClient().GetAsync($"/api/plan/slot?{hours}")).StatusCode);
    }

    [Fact]
    public async Task Wrong_requests_are_rejected()
    {
        var client = await SignedInAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(Tomorrow.AddDays(3)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(Tomorrow, "from=12:00&to=09:00"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/plan?date={Tomorrow:yyyy-MM-dd}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _api.CreateClient().GetAsync(Url(Tomorrow))).StatusCode);
    }
}
