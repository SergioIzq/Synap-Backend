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
/// vista-hoy tareas 1.8 y 1.9: `GET /api/today` contra el host de pruebas. El día local se toma de
/// la zona del usuario, que aquí es Europe/Madrid.
/// </summary>
[Collection(ApiCollection.Name)]
public class TodayApiTests
{
    private const string Madrid = "Europe/Madrid";

    private readonly ApiFixture _api;

    public TodayApiTests(ApiFixture api) => _api = api;

    private static DateOnly Today => DateOnly.FromDateTime(UserClock.ToLocal(DateTime.UtcNow, Madrid));

    // ---- Helpers ----

    private async Task<(HttpClient Client, Guid UserId)> SignedInAsync()
    {
        var client = _api.CreateClient();
        var (email, token) = await client.RegisterAndLoginAsync();
        client.WithBearer(token);
        var userId = await CalendarApiSupport.UserIdAsync(_api, email);

        using var scope = _api.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SynapDbContext>();
        await context.Database.ExecuteSqlAsync($"UPDATE users SET timezone = {Madrid} WHERE id = {userId}");
        return (client, userId);
    }

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value").GetGuid();
    }

    private static async Task<Guid> AreaAsync(HttpClient client, string name, Guid? parentId = null)
        => await IdOfAsync(await client.PostAsJsonAsync("/api/areas", new { parentId, name }));

    private static async Task<Guid> TaskAsync(HttpClient client, Guid areaId, string title, DateOnly? due = null, string? status = null)
        => await IdOfAsync(await client.PostAsJsonAsync(
            "/api/tasks", new { areaId, title, status, dueDate = due?.ToString("yyyy-MM-dd") }));

    private static async Task<JsonElement> TodayAsync(HttpClient client, Guid? areaId = null)
    {
        var response = await client.GetAsync(areaId is null ? "/api/today" : $"/api/today?areaId={areaId}");
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static List<string> Titles(JsonElement today, string section)
        => [.. today.GetProperty(section).GetProperty("items").EnumerateArray().Select(t => t.GetProperty("title").GetString()!)];

    // ---- Secciones de tareas (1.8) ----

    [Fact]
    public async Task Tasks_fall_into_overdue_due_today_and_in_progress()
    {
        var (client, _) = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var proyecto = await AreaAsync(client, "Proyecto", montrel);

        await TaskAsync(client, proyecto, "Vencida ayer", Today.AddDays(-1));
        await TaskAsync(client, proyecto, "Vencida y hecha", Today.AddDays(-2), "done");
        await TaskAsync(client, proyecto, "Vence hoy", Today);
        await TaskAsync(client, proyecto, "Hecha hoy", Today, "done");
        await TaskAsync(client, proyecto, "Vence mañana", Today.AddDays(1));
        await TaskAsync(client, proyecto, "En curso sin fecha", status: "inProgress");
        await TaskAsync(client, proyecto, "En curso la semana que viene", Today.AddDays(7), "inProgress");
        await TaskAsync(client, proyecto, "Pendiente sin fecha");

        var today = await TodayAsync(client);

        Assert.Equal(Today.ToString("yyyy-MM-dd"), today.GetProperty("date").GetString());
        Assert.Equal(["Vencida ayer"], Titles(today, "overdue"));
        Assert.Equal(["Vence hoy", "Hecha hoy"], Titles(today, "dueToday").OrderBy(t => t.StartsWith("Hecha")).ToList());
        Assert.Equal(["En curso sin fecha", "En curso la semana que viene"], Titles(today, "inProgress").OrderBy(t => t.Length).ToList());

        var overdue = today.GetProperty("overdue").GetProperty("items")[0];
        Assert.Equal("Proyecto", overdue.GetProperty("areaName").GetString());
        Assert.Equal(montrel, overdue.GetProperty("rootAreaId").GetGuid());
        Assert.Equal("Montrel", overdue.GetProperty("rootAreaName").GetString());

        var doneToday = today.GetProperty("dueToday").GetProperty("items").EnumerateArray()
            .Single(t => t.GetProperty("title").GetString() == "Hecha hoy");
        Assert.Equal("done", doneToday.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Tasks_under_an_archived_ancestor_are_left_out()
    {
        var (client, _) = await SignedInAsync();
        var antiguo = await AreaAsync(client, "Antiguo");
        var hijo = await AreaAsync(client, "Hijo", antiguo);
        await TaskAsync(client, hijo, "Vencida archivada", Today.AddDays(-1));
        (await client.PostAsync($"/api/areas/{antiguo}/archive", null)).EnsureSuccessStatusCode();

        var today = await TodayAsync(client);

        Assert.Empty(Titles(today, "overdue"));
    }

    [Fact]
    public async Task A_capped_section_states_its_total()
    {
        var (client, _) = await SignedInAsync();
        var area = await AreaAsync(client, "Muchas");
        for (var i = 0; i < 22; i++)
        {
            await TaskAsync(client, area, $"Vencida {i}", Today.AddDays(-1));
        }

        var overdue = (await TodayAsync(client)).GetProperty("overdue");

        Assert.Equal(20, overdue.GetProperty("items").GetArrayLength());
        Assert.Equal(22, overdue.GetProperty("total").GetInt32());
    }

    // ---- Filtro por ámbito (1.9) ----

    [Fact]
    public async Task Filtering_by_area_keeps_its_tasks_and_drops_reminders()
    {
        var (client, _) = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var uni = await AreaAsync(client, "Universidad");
        await TaskAsync(client, montrel, "De Montrel", Today);
        await TaskAsync(client, uni, "De la uni", Today);
        var dueLaterToday = BriefingDayEnd().AddMinutes(-5);
        (await client.PostAsJsonAsync("/api/reminders", new { text = "Llamar", dueAtUtc = dueLaterToday })).EnsureSuccessStatusCode();

        var all = await TodayAsync(client);
        Assert.Equal(2, Titles(all, "dueToday").Count);
        Assert.Equal(1, all.GetProperty("reminders").GetProperty("total").GetInt32());

        var filtered = await TodayAsync(client, montrel);
        Assert.Equal(["De Montrel"], Titles(filtered, "dueToday"));
        Assert.Equal(0, filtered.GetProperty("reminders").GetProperty("total").GetInt32());
        Assert.Equal(JsonValueKind.Null, filtered.GetProperty("resurfacedNote").ValueKind);
        Assert.Equal(montrel, filtered.GetProperty("areaId").GetGuid());
    }

    [Fact]
    public async Task A_foreign_child_or_archived_area_is_not_found()
    {
        var (client, _) = await SignedInAsync();
        var (other, _) = await SignedInAsync();
        var foreign = await AreaAsync(other, "Ajeno");
        var root = await AreaAsync(client, "Raíz");
        var child = await AreaAsync(client, "Hijo", root);
        var archived = await AreaAsync(client, "Archivado");
        (await client.PostAsync($"/api/areas/{archived}/archive", null)).EnsureSuccessStatusCode();

        foreach (var areaId in new[] { foreign, child, archived })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/today?areaId={areaId}")).StatusCode);
        }
    }

    [Fact]
    public async Task Without_a_calendar_the_calendar_state_is_null()
    {
        var (client, _) = await SignedInAsync();

        var today = await TodayAsync(client);

        Assert.Equal(JsonValueKind.Null, today.GetProperty("calendar").ValueKind);
        Assert.Equal(0, today.GetProperty("events").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Today_requires_a_session()
        => Assert.Equal(HttpStatusCode.Unauthorized, (await _api.CreateClient().GetAsync("/api/today")).StatusCode);

    /// <summary>El final del día local de hoy en Madrid, en UTC.</summary>
    private static DateTime BriefingDayEnd()
        => UserClock.AtLocalTimeOfDay(DateTime.UtcNow, Madrid, days: 1, TimeSpan.Zero);
}
