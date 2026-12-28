using Dapper;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Synap.IntegrationTests;

/// <summary>habitos tareas 1.4 a 1.8 (specs/habitos y specs/vista-hoy).</summary>
[Collection(ApiCollection.Name)]
public class HabitsApiTests
{
    private readonly ApiFixture _api;

    public HabitsApiTests(ApiFixture api) => _api = api;

    private async Task<HttpClient> SignedInAsync()
    {
        var client = _api.CreateClient();
        var (_, token) = await client.RegisterAndLoginAsync();
        return client.WithBearer(token);
    }

    private static async Task<JsonElement> ValueAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static async Task<JsonElement> ListAsync(HttpClient client, string path = "/api/habits")
        => await ValueAsync(await client.GetAsync(path));

    private static async Task<DateOnly> TodayAsync(HttpClient client)
        => DateOnly.Parse((await ListAsync(client)).GetProperty("date").GetString()!);

    private static async Task<Guid> CreateAsync(HttpClient client, string name, int[]? days = null)
        => (await ValueAsync(await client.PostAsJsonAsync("/api/habits", new { name, days }))).GetProperty("id").GetGuid();

    /// <summary>Hace que el hábito parezca creado hace <paramref name="daysAgo"/> días, para poder marcar días pasados.</summary>
    private async Task BackdateAsync(Guid id, DateOnly today, int daysAgo)
    {
        await using var connection = await _api.OpenConnectionAsync();
        await connection.ExecuteAsync(
            "UPDATE habits SET created_on = @day WHERE id = @id", new { id, day = today.AddDays(-daysAgo).ToDateTime(TimeOnly.MinValue) });
    }

    private static Task<HttpResponseMessage> CheckAsync(HttpClient client, Guid id, DateOnly day)
        => client.PutAsync($"/api/habits/{id}/checks/{day:yyyy-MM-dd}", null);

    [Fact]
    public async Task A_daily_habit_is_created_and_listed_with_todays_state()
    {
        var client = await SignedInAsync();
        await CreateAsync(client, "Leer");

        var view = await ListAsync(client);
        var habit = Assert.Single(view.GetProperty("items").EnumerateArray());
        Assert.Equal("Leer", habit.GetProperty("name").GetString());
        Assert.Equal("daily", habit.GetProperty("frequency").GetString());
        Assert.True(habit.GetProperty("scheduledToday").GetBoolean());
        Assert.False(habit.GetProperty("doneToday").GetBoolean());
        Assert.Equal(0, habit.GetProperty("currentStreak").GetInt32());
        // La API omite los campos nulos.
        Assert.False(habit.TryGetProperty("completionRate", out _));
        Assert.False(habit.TryGetProperty("startTime", out _));
    }

    [Fact]
    public async Task Checking_today_and_yesterday_builds_a_streak_and_is_idempotent()
    {
        var client = await SignedInAsync();
        var id = await CreateAsync(client, "Leer");
        var today = await TodayAsync(client);
        await BackdateAsync(id, today, 3);

        (await CheckAsync(client, id, today.AddDays(-1))).EnsureSuccessStatusCode();
        var habit = await ValueAsync(await CheckAsync(client, id, today));
        habit = await ValueAsync(await CheckAsync(client, id, today));

        Assert.True(habit.GetProperty("doneToday").GetBoolean());
        Assert.Equal(2, habit.GetProperty("currentStreak").GetInt32());
        Assert.Equal(2, habit.GetProperty("checks").GetArrayLength());

        habit = await ValueAsync(await client.DeleteAsync($"/api/habits/{id}/checks/{today:yyyy-MM-dd}"));
        Assert.False(habit.GetProperty("doneToday").GetBoolean());
        Assert.Equal(1, habit.GetProperty("currentStreak").GetInt32());
    }

    [Fact]
    public async Task Invalid_input_and_days_are_rejected_in_spanish()
    {
        var client = await SignedInAsync();
        var noDays = await client.PostAsJsonAsync("/api/habits", new { name = "Gimnasio", days = Array.Empty<int>() });
        Assert.Equal(HttpStatusCode.BadRequest, noDays.StatusCode);
        Assert.Contains("al menos un día", await noDays.Content.ReadAsStringAsync());

        var id = await CreateAsync(client, "Leer");
        var today = await TodayAsync(client);
        Assert.Equal(HttpStatusCode.BadRequest, (await CheckAsync(client, id, today.AddDays(1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await CheckAsync(client, id, today.AddDays(-1))).StatusCode); // antes de crearlo

        var notToday = (int)(today.DayOfWeek + 1) % 7;
        var gym = await CreateAsync(client, "Gimnasio", [notToday]);
        var unscheduled = await CheckAsync(client, gym, today);
        Assert.Equal(HttpStatusCode.BadRequest, unscheduled.StatusCode);
        Assert.Contains("no está programado", await unscheduled.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Another_users_habit_does_not_exist()
    {
        var owner = await SignedInAsync();
        var id = await CreateAsync(owner, "Leer");
        var other = await SignedInAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"/api/habits/{id}", new { name = "Mío" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CheckAsync(other, id, await TodayAsync(other))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"/api/habits/{id}")).StatusCode);
        Assert.Empty((await ListAsync(other)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Archiving_hides_the_habit_and_restoring_keeps_its_checks_and_deleting_removes_it()
    {
        var client = await SignedInAsync();
        var id = await CreateAsync(client, "Meditar");
        (await CheckAsync(client, id, await TodayAsync(client))).EnsureSuccessStatusCode();

        (await client.PostAsync($"/api/habits/{id}/archive", null)).EnsureSuccessStatusCode();
        Assert.Empty((await ListAsync(client)).GetProperty("items").EnumerateArray());
        Assert.Single((await ListAsync(client, "/api/habits/archived")).GetProperty("items").EnumerateArray());

        var restored = await ValueAsync(await client.PostAsync($"/api/habits/{id}/restore", null));
        Assert.True(restored.GetProperty("doneToday").GetBoolean());

        (await client.DeleteAsync($"/api/habits/{id}")).EnsureSuccessStatusCode();
        Assert.Empty((await ListAsync(client)).GetProperty("items").EnumerateArray());
        await using var connection = await _api.OpenConnectionAsync();
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM habit_checks WHERE habit_id = @id", new { id }));
    }

    [Fact]
    public async Task Editing_changes_the_frequency_and_keeps_the_checks()
    {
        var client = await SignedInAsync();
        var id = await CreateAsync(client, "Leer");
        var today = await TodayAsync(client);
        (await CheckAsync(client, id, today)).EnsureSuccessStatusCode();

        var edited = await ValueAsync(await client.PutAsJsonAsync($"/api/habits/{id}", new { name = "Leer 20 min", days = new[] { (int)today.DayOfWeek } }));

        Assert.Equal("weekdays", edited.GetProperty("frequency").GetString());
        Assert.Equal("Leer 20 min", edited.GetProperty("name").GetString());
        Assert.True(edited.GetProperty("doneToday").GetBoolean());
    }

    // ---- Hora y duración (habitos-con-hora 1.6) ----

    private static async Task<Guid> CreateGymAsync(HttpClient client)
        => (await ValueAsync(await client.PostAsJsonAsync("/api/habits", new { name = "Gimnasio", startTime = "18:00", durationMinutes = 60 })))
            .GetProperty("id").GetGuid();

    [Fact]
    public async Task The_hour_is_saved_shown_in_today_and_removed()
    {
        var client = await SignedInAsync();
        var id = await CreateGymAsync(client);

        var habit = Assert.Single((await ListAsync(client)).GetProperty("items").EnumerateArray());
        Assert.Equal("18:00", habit.GetProperty("startTime").GetString());
        Assert.Equal(60, habit.GetProperty("durationMinutes").GetInt32());

        var today = await ValueAsync(await client.GetAsync("/api/today"));
        var todayHabit = Assert.Single(today.GetProperty("habits").GetProperty("items").EnumerateArray());
        Assert.Equal("18:00", todayHabit.GetProperty("startTime").GetString());
        Assert.Equal(60, todayHabit.GetProperty("durationMinutes").GetInt32());

        (await client.PutAsJsonAsync($"/api/habits/{id}", new { name = "Gimnasio" })).EnsureSuccessStatusCode();
        habit = Assert.Single((await ListAsync(client)).GetProperty("items").EnumerateArray());
        Assert.False(habit.TryGetProperty("startTime", out _));

        var halfway = await client.PostAsJsonAsync("/api/habits", new { name = "Yoga", startTime = "18:00" });
        Assert.Equal(HttpStatusCode.BadRequest, halfway.StatusCode);
        Assert.Contains("la hora y la duración", await halfway.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Occurrences_are_the_users_own_and_limited_to_62_days()
    {
        var client = await SignedInAsync();
        var id = await CreateGymAsync(client);
        var today = await TodayAsync(client);
        (await CheckAsync(client, id, today)).EnsureSuccessStatusCode();
        string Url(int days) => $"/api/habits/occurrences?from={today:yyyy-MM-dd}&to={today.AddDays(days):yyyy-MM-dd}";

        var days = (await ValueAsync(await client.GetAsync(Url(1)))).EnumerateArray().ToList();
        Assert.Equal(2, days.Count);
        Assert.Equal(id, days[0].GetProperty("habitId").GetGuid());
        Assert.Equal($"{today:yyyy-MM-dd}", days[0].GetProperty("day").GetString());
        Assert.Equal([(true, true), (false, false)], days.Select(d => (d.GetProperty("done").GetBoolean(), d.GetProperty("canMark").GetBoolean())));

        Assert.Empty((await ValueAsync(await (await SignedInAsync()).GetAsync(Url(1)))).EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(Url(90))).StatusCode);
    }

    // ---- «Hoy» (1.8, specs/vista-hoy) ----

    [Fact]
    public async Task Today_lists_habits_scheduled_today_and_omits_them_with_an_area_filter()
    {
        var client = await SignedInAsync();
        var reading = await CreateAsync(client, "Leer");
        var today = await TodayAsync(client);
        await CreateAsync(client, "Gimnasio", [(int)(today.DayOfWeek + 1) % 7]);
        (await CheckAsync(client, reading, today)).EnsureSuccessStatusCode();

        var view = await ValueAsync(await client.GetAsync("/api/today"));
        var habit = Assert.Single(view.GetProperty("habits").GetProperty("items").EnumerateArray());
        Assert.Equal("Leer", habit.GetProperty("name").GetString());
        Assert.True(habit.GetProperty("doneToday").GetBoolean());
        Assert.Equal(1, habit.GetProperty("currentStreak").GetInt32());

        var area = (await ValueAsync(await client.PostAsJsonAsync("/api/areas", new { name = "Montrel" }))).GetGuid();
        var filtered = await ValueAsync(await client.GetAsync($"/api/today?areaId={area}"));
        Assert.Equal(0, filtered.GetProperty("habits").GetProperty("total").GetInt32());
    }
}
