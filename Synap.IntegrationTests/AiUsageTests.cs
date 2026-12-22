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
/// optimizar-asistente 1.5 y 1.7: el consumo del asistente contra Postgres y por
/// `GET /api/settings/ai-usage`.
/// </summary>
[Collection(ApiCollection.Name)]
public class AiUsageTests
{
    private const string Url = "/api/settings/ai-usage";
    private const string Model = "capable/model";

    private readonly ApiFixture _api;

    public AiUsageTests(ApiFixture api) => _api = api;

    private async Task<(HttpClient Client, Guid UserId)> SignedInAsync()
    {
        var client = _api.CreateClient();
        var (email, token) = await client.RegisterAndLoginAsync();
        client.WithBearer(token);
        return (client, await CalendarApiSupport.UserIdAsync(_api, email));
    }

    private async Task<string> SaveKeyAsync(HttpClient client)
    {
        var key = $"gsk_{Guid.NewGuid():N}";
        _api.Ai.AcceptKey(key, new LlmModel(Model, true));
        (await client.PutAsJsonAsync("/api/settings/ai/groq-key", new { apiKey = key })).EnsureSuccessStatusCode();
        return key;
    }

    private async Task InScopeAsync(Func<IAiUsageRepository, Task> work)
    {
        using var scope = _api.Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<IAiUsageRepository>());
    }

    private Task AddAsync(Guid userId, DateOnly day, AiUsageDelta delta, string model = Model)
        => InScopeAsync(usage => usage.AddAsync(userId, day, model, delta));

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static LlmDailyLimit Limit(int remaining, TimeSpan resetsIn, TimeSpan? seenAgo = null)
        => new(1000, remaining, DateTime.UtcNow - (seenAgo ?? TimeSpan.Zero), DateTime.UtcNow + resetsIn);

    private static async Task<JsonElement> UsageAsync(HttpClient client)
    {
        var response = await client.GetAsync(Url);
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static bool HasLimit(JsonElement model)
        => model.TryGetProperty("limit", out var limit) && limit.ValueKind == JsonValueKind.Object;

    [Fact]
    public async Task Without_usage_everything_is_zero()
    {
        var (client, _) = await SignedInAsync();

        var usage = await UsageAsync(client);

        Assert.Equal(0, usage.GetProperty("requests").GetInt32());
        Assert.Equal(0, usage.GetProperty("inputTokens").GetInt64());
        Assert.Empty(usage.GetProperty("models").EnumerateArray());
    }

    [Fact]
    public async Task Without_a_session_it_is_rejected()
        => Assert.Equal(HttpStatusCode.Unauthorized, (await _api.CreateClient().GetAsync(Url)).StatusCode);

    [Fact]
    public async Task Two_questions_add_up_and_neither_the_call_info_nor_another_user_leaks()
    {
        var (client, _) = await SignedInAsync();
        var (other, _) = await SignedInAsync();
        var key = await SaveKeyAsync(client);
        AgentStepResult Step(int remaining) => new(AgentStepStatus.Ok, "¡Hola!", [])
        {
            Call = new LlmCallInfo(new LlmTokens(100, 10, 7), Limit(remaining, TimeSpan.FromMinutes(5))),
        };
        _api.Ai.ScriptSteps(key, Step(999), Step(998));

        for (var i = 0; i < 2; i++)
        {
            var answer = await client.PostAsJsonAsync("/api/assistant/ask", new { question = "hola", timezone = "Europe/Madrid" });
            answer.EnsureSuccessStatusCode();
            Assert.False((await answer.ReadJsonAsync()).GetProperty("value").TryGetProperty("call", out _));
        }

        var usage = await UsageAsync(client);
        Assert.Equal(2, usage.GetProperty("requests").GetInt32());
        Assert.Equal((200, 20, 14), (usage.GetProperty("inputTokens").GetInt32(), usage.GetProperty("cachedTokens").GetInt32(), usage.GetProperty("outputTokens").GetInt32()));
        var limit = Assert.Single(usage.GetProperty("models").EnumerateArray()).GetProperty("limit");
        Assert.Equal((1000, 998), (limit.GetProperty("total").GetInt32(), limit.GetProperty("remaining").GetInt32()));
        // Con «Z»: sin ella la web leería la hora como local.
        Assert.EndsWith("Z", limit.GetProperty("resetsAt").GetString());

        Assert.Equal(0, (await UsageAsync(other)).GetProperty("requests").GetInt32());
    }

    [Fact]
    public async Task Simultaneous_questions_do_not_overwrite_each_other_and_the_latest_limit_wins()
    {
        var (client, userId) = await SignedInAsync();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => AddAsync(
            userId, Today, new AiUsageDelta(2, 10, 1, 3, Limit(900 - i, TimeSpan.FromMinutes(5), seenAgo: TimeSpan.FromSeconds(80 - (i * 10)))))));
        // La que no ha visto ningún límite no borra el que había.
        await AddAsync(userId, Today, new AiUsageDelta(1, 0, 0, 0, null));

        var usage = await UsageAsync(client);
        Assert.Equal(17, usage.GetProperty("requests").GetInt32());
        Assert.Equal(80, usage.GetProperty("inputTokens").GetInt32());
        Assert.Equal(893, usage.GetProperty("models")[0].GetProperty("limit").GetProperty("remaining").GetInt32());
    }

    [Fact]
    public async Task An_expired_limit_is_not_shown_but_the_usage_is()
    {
        var (client, userId) = await SignedInAsync();
        await AddAsync(userId, Today, new AiUsageDelta(12, 10, 0, 3, Limit(5, TimeSpan.FromSeconds(-1), TimeSpan.FromMinutes(10))));

        var usage = await UsageAsync(client);

        Assert.Equal(12, usage.GetProperty("requests").GetInt32());
        Assert.False(HasLimit(usage.GetProperty("models")[0]));
    }

    [Fact]
    public async Task Yesterday_is_not_added_but_its_limit_is_shown_while_it_lasts()
    {
        var (client, userId) = await SignedInAsync();
        await AddAsync(userId, Today.AddDays(-1), new AiUsageDelta(9, 90, 0, 9, Limit(40, TimeSpan.FromMinutes(5))));
        await AddAsync(userId, Today.AddDays(-1), new AiUsageDelta(9, 90, 0, 9, null), "otro/modelo");

        var usage = await UsageAsync(client);

        Assert.Equal(0, usage.GetProperty("requests").GetInt32());
        var model = Assert.Single(usage.GetProperty("models").EnumerateArray());
        Assert.Equal((Model, true), (model.GetProperty("model").GetString(), HasLimit(model)));
    }

    [Fact]
    public async Task Saving_or_removing_the_key_forgets_the_limits_and_keeps_the_usage()
    {
        var (client, userId) = await SignedInAsync();
        var (_, otherId) = await SignedInAsync();
        await AddAsync(otherId, Today, new AiUsageDelta(1, 1, 0, 1, Limit(7, TimeSpan.FromMinutes(5))));

        foreach (var change in new Func<Task>[]
        {
            () => SaveKeyAsync(client),
            async () => (await client.DeleteAsync("/api/settings/ai/groq-key")).EnsureSuccessStatusCode(),
        })
        {
            await AddAsync(userId, Today, new AiUsageDelta(1, 1, 0, 1, Limit(8, TimeSpan.FromMinutes(5))));
            Assert.True(HasLimit((await UsageAsync(client)).GetProperty("models")[0]));

            await change();

            Assert.False(HasLimit((await UsageAsync(client)).GetProperty("models")[0]));
        }

        Assert.Equal(2, (await UsageAsync(client)).GetProperty("requests").GetInt32());
        await InScopeAsync(async usage => Assert.NotNull((await usage.ListAsync(otherId, Today, DateTime.UtcNow)).Single().Limit));
    }

    [Fact]
    public async Task The_usage_goes_with_the_user()
    {
        var (_, userId) = await SignedInAsync();
        await AddAsync(userId, Today, new AiUsageDelta(1, 1, 0, 1, null));

        using var scope = _api.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SynapDbContext>();
        await context.Database.ExecuteSqlAsync($"DELETE FROM users WHERE id = {userId}");

        await InScopeAsync(async usage => Assert.Empty(await usage.ListAsync(userId, Today, DateTime.UtcNow)));
    }
}
