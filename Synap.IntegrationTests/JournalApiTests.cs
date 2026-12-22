using Dapper;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Synap.IntegrationTests;

/// <summary>diario 1.6 (specs/diario).</summary>
[Collection(ApiCollection.Name)]
public class JournalApiTests
{
    private readonly ApiFixture _api;

    public JournalApiTests(ApiFixture api) => _api = api;

    private async Task<HttpClient> SignedInAsync()
    {
        var client = _api.CreateClient();
        var (_, token) = await client.RegisterAndLoginAsync();
        return client.WithBearer(token);
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static async Task<DateOnly> TodayAsync(HttpClient client)
        => DateOnly.Parse((await GetAsync(client, "/api/journal")).GetProperty("today").GetString()!);

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, DateOnly day, string text, string? mood = null)
        => client.PutAsJsonAsync($"/api/journal/{day:yyyy-MM-dd}", new { text, mood });

    private static bool HasEntry(JsonElement view)
        => view.TryGetProperty("entry", out var entry) && entry.ValueKind == JsonValueKind.Object;

    [Fact]
    public async Task Saving_twice_keeps_one_entry_with_the_last_text_and_mood()
    {
        var client = await SignedInAsync();
        var today = await TodayAsync(client);
        (await SaveAsync(client, today, "Primero", "good")).EnsureSuccessStatusCode();
        (await SaveAsync(client, today, "Segundo")).EnsureSuccessStatusCode();

        var item = Assert.Single((await GetAsync(client, "/api/journal")).GetProperty("items").EnumerateArray());
        Assert.Equal("Segundo", item.GetProperty("excerpt").GetString());
        Assert.False(item.TryGetProperty("mood", out var mood) && mood.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task Two_simultaneous_writes_of_the_same_day_do_not_fail()
    {
        var client = await SignedInAsync();
        var today = await TodayAsync(client);

        var responses = await Task.WhenAll(SaveAsync(client, today, "Uno"), SaveAsync(client, today, "Dos"));

        Assert.All(responses, r => Assert.True(r.IsSuccessStatusCode));
        Assert.Single((await GetAsync(client, "/api/journal")).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Tomorrow_is_rejected_and_today_follows_the_users_timezone()
    {
        var client = _api.CreateClient();
        var (email, token) = await client.RegisterAndLoginAsync();
        client.WithBearer(token);
        await using (var connection = await _api.OpenConnectionAsync())
        {
            // La zona más adelantada del mundo (UTC+14).
            await connection.ExecuteAsync("UPDATE users SET timezone = 'Pacific/Kiritimati' WHERE email = @email", new { email });
        }

        var today = await TodayAsync(client);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow.AddHours(14)), today);
        (await SaveAsync(client, today, "Hoy aquí")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(client, today.AddDays(1), "Mañana")).StatusCode);
    }

    [Fact]
    public async Task Search_ignores_accents_puts_the_most_recent_first_and_stays_out_of_the_notes()
    {
        var client = await SignedInAsync();
        var today = await TodayAsync(client);
        (await SaveAsync(client, today.AddDays(-200), "Cené con Mónica")).EnsureSuccessStatusCode();
        (await SaveAsync(client, today.AddDays(-3), "MONICA me llamó, 100% feliz")).EnsureSuccessStatusCode();
        (await SaveAsync(client, today, "Nada")).EnsureSuccessStatusCode();

        var found = (await GetAsync(client, "/api/journal/search?q=monica")).EnumerateArray().ToList();
        Assert.Equal(2, found.Count);
        Assert.Contains("MONICA", found[0].GetProperty("excerpt").GetString());
        Assert.Contains("Mónica", found[1].GetProperty("excerpt").GetString());

        Assert.Single((await GetAsync(client, "/api/journal/search?q=0%25")).EnumerateArray());
        Assert.Empty((await GetAsync(client, "/api/journal/search?q=m")).EnumerateArray());

        await using var connection = await _api.OpenConnectionAsync();
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM notes WHERE content ILIKE '%monica%'"));
    }

    [Fact]
    public async Task Entries_never_cross_users_and_deleting_is_idempotent()
    {
        var mine = await SignedInAsync();
        var other = await SignedInAsync();
        var today = await TodayAsync(mine);
        var path = $"/api/journal/{today:yyyy-MM-dd}";
        (await SaveAsync(mine, today, "Mi secreto")).EnsureSuccessStatusCode();

        Assert.False(HasEntry(await GetAsync(other, path)));
        Assert.Empty((await GetAsync(other, "/api/journal/search?q=secreto")).EnumerateArray());
        (await other.DeleteAsync(path)).EnsureSuccessStatusCode();
        Assert.True(HasEntry(await GetAsync(mine, path)));

        (await mine.DeleteAsync(path)).EnsureSuccessStatusCode();
        (await mine.DeleteAsync(path)).EnsureSuccessStatusCode();
        Assert.False(HasEntry(await GetAsync(mine, path)));
    }

    [Fact]
    public async Task Too_long_an_interval_is_rejected()
    {
        var client = await SignedInAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/journal?from=2025-01-01&to=2025-12-31")).StatusCode);
    }

    [Fact]
    public async Task Deleting_the_user_deletes_the_diary()
    {
        var client = await SignedInAsync();
        (await SaveAsync(client, await TodayAsync(client), "Borrame con la cuenta")).EnsureSuccessStatusCode();

        await using var connection = await _api.OpenConnectionAsync();
        await connection.ExecuteAsync("DELETE FROM users WHERE id IN (SELECT user_id FROM journal_entries WHERE text = 'Borrame con la cuenta')");
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM journal_entries WHERE text = 'Borrame con la cuenta'"));
    }
}
