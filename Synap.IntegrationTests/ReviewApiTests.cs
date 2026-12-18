using System.Net.Http.Json;
using System.Text.Json;

namespace Synap.IntegrationTests;

/// <summary>bandeja-y-revision-semanal tarea 1.8 (specs/revision-semanal).</summary>
[Collection(ApiCollection.Name)]
public class ReviewApiTests
{
    private readonly ApiFixture _api;

    public ReviewApiTests(ApiFixture api) => _api = api;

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

    private static async Task<JsonElement> ReviewAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/review");
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static List<Guid> Ids(JsonElement step)
        => [.. step.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid())];

    private static Task<Guid> AreaAsync(HttpClient client, string name)
        => client.PostAsJsonAsync("/api/areas", new { name }).ContinueWith(t => IdOfAsync(t.Result)).Unwrap();

    private static Task<Guid> TaskAsync(HttpClient client, Guid areaId, string title, DateOnly? dueDate, string? status = null)
        => client.PostAsJsonAsync("/api/tasks", new { areaId, title, dueDate = dueDate?.ToString("yyyy-MM-dd"), status })
            .ContinueWith(t => IdOfAsync(t.Result)).Unwrap();

    /// <summary>Sin zona horaria guardada el día local es el de UTC.</summary>
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task Overdue_and_upcoming_tasks_fall_in_their_own_steps()
    {
        var client = await SignedInAsync();
        var casa = await AreaAsync(client, "Casa");

        var overdue = await TaskAsync(client, casa, "Venció ayer", Today.AddDays(-1));
        var soon = await TaskAsync(client, casa, "En 3 días", Today.AddDays(3));
        await TaskAsync(client, casa, "Dentro de 7 días", Today.AddDays(7));
        await TaskAsync(client, casa, "Ya hecha", Today.AddDays(1), "done");

        var review = await ReviewAsync(client);

        Assert.Equal([overdue], Ids(review.GetProperty("overdue")));
        Assert.Equal([soon], Ids(review.GetProperty("upcoming")));
        Assert.Equal(1, review.GetProperty("upcoming").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Tasks_of_an_archived_element_are_left_out()
    {
        var client = await SignedInAsync();
        var viejo = await AreaAsync(client, "Viejo");
        await TaskAsync(client, viejo, "Vencida archivada", Today.AddDays(-2));
        (await client.PostAsync($"/api/areas/{viejo}/archive", null)).EnsureSuccessStatusCode();

        var review = await ReviewAsync(client);

        Assert.Equal(0, review.GetProperty("overdue").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Notes_in_progress_and_paused_appear_the_longest_standing_first()
    {
        var client = await SignedInAsync();
        var first = await IdOfAsync(await client.PostAsJsonAsync("/api/notes", new { content = "primera", status = "paused" }));
        var second = await IdOfAsync(await client.PostAsJsonAsync("/api/notes", new { content = "segunda", status = "inProgress" }));
        (await client.PostAsJsonAsync("/api/notes", new { content = "pendiente", status = "pending" })).EnsureSuccessStatusCode();

        var notes = (await ReviewAsync(client)).GetProperty("notes");

        Assert.Equal([first, second], Ids(notes));
    }

    /// <summary>tarea 1.9 - el ajuste del aviso semanal en Configuración.</summary>
    [Fact]
    public async Task The_weekly_reminder_is_off_by_default_and_can_be_turned_on()
    {
        var client = await SignedInAsync();
        var before = (await (await client.GetAsync("/api/settings")).ReadJsonAsync()).GetProperty("value").GetProperty("weeklyReview");
        Assert.False(before.GetProperty("enabled").GetBoolean());

        var bad = await client.PutAsJsonAsync("/api/settings/weekly-review", new { enabled = true, day = 7, hour = 18 });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, bad.StatusCode);

        (await client.PutAsJsonAsync("/api/settings/weekly-review", new { enabled = true, day = 0, hour = 18 })).EnsureSuccessStatusCode();

        var after = (await (await client.GetAsync("/api/settings")).ReadJsonAsync()).GetProperty("value").GetProperty("weeklyReview");
        Assert.True(after.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, after.GetProperty("day").GetInt32());
        Assert.Equal(18, after.GetProperty("hour").GetInt32());
        Assert.False(after.GetProperty("canBeDelivered").GetBoolean());
    }

    [Fact]
    public async Task Completing_records_the_moment_and_changes_nothing_else()
    {
        var client = await SignedInAsync();
        var casa = await AreaAsync(client, "Casa");
        var overdue = await TaskAsync(client, casa, "Sin tocar", Today.AddDays(-1));
        Assert.Equal(JsonValueKind.Null, (await ReviewAsync(client)).GetProperty("lastCompletedAt").ValueKind);

        (await client.PostAsync("/api/review/complete", null)).EnsureSuccessStatusCode();

        var review = await ReviewAsync(client);
        Assert.NotEqual(JsonValueKind.Null, review.GetProperty("lastCompletedAt").ValueKind);
        Assert.Equal([overdue], Ids(review.GetProperty("overdue")));
    }
}
