using Dapper;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Synap.IntegrationTests;

/// <summary>bandeja-y-revision-semanal tareas 1.6 y 1.7 (specs/bandeja).</summary>
[Collection(ApiCollection.Name)]
public class InboxApiTests
{
    private readonly ApiFixture _api;

    public InboxApiTests(ApiFixture api) => _api = api;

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

    private static async Task<JsonElement> InboxAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/inbox");
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static async Task<int> CountAsync(HttpClient client)
        => (await (await client.GetAsync("/api/inbox/count")).ReadJsonAsync()).GetProperty("value").GetProperty("total").GetInt32();

    private static Task<Guid> QuickCaptureAsync(HttpClient client, string content)
        => client.PostAsJsonAsync("/api/notes/quick-capture", new { content }).ContinueWith(t => IdOfAsync(t.Result)).Unwrap();

    private static Task<Guid> AreaAsync(HttpClient client, string name)
        => client.PostAsJsonAsync("/api/areas", new { name }).ContinueWith(t => IdOfAsync(t.Result)).Unwrap();

    /// <summary>Una tarea como la que crea una captura de Telegram: se crea por la API y se marca en la base.</summary>
    private async Task<Guid> TelegramTaskAsync(HttpClient client, Guid areaId, string title)
    {
        var id = await IdOfAsync(await client.PostAsJsonAsync("/api/tasks", new { areaId, title }));
        await using var connection = await _api.OpenConnectionAsync();
        await connection.ExecuteAsync("UPDATE tasks SET inbox_origin = 'Telegram', created_at = now() WHERE id = @id", new { id });
        return id;
    }

    // ---- Qué entra y cómo se consulta (1.6) ----

    [Fact]
    public async Task Quick_capture_enters_the_inbox_and_a_web_note_does_not()
    {
        var client = await SignedInAsync();

        var captured = await QuickCaptureAsync(client, "https://ejemplo.com/articulo");
        (await client.PostAsJsonAsync("/api/notes", new { content = "desde la web" })).EnsureSuccessStatusCode();

        var inbox = await InboxAsync(client);
        Assert.Equal(1, inbox.GetProperty("total").GetInt32());
        var entry = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal(captured, entry.GetProperty("id").GetGuid());
        Assert.Equal("note", entry.GetProperty("kind").GetString());
        Assert.Equal("bookmark", entry.GetProperty("noteType").GetString());
        Assert.Equal("atajo", entry.GetProperty("origin").GetString());
        Assert.Equal(1, await CountAsync(client));
    }

    [Fact]
    public async Task Entries_come_oldest_first_with_their_element_path()
    {
        var client = await SignedInAsync();
        var casa = await AreaAsync(client, "Casa");

        var note = await QuickCaptureAsync(client, "primero");
        var task = await TelegramTaskAsync(client, casa, "Llamar al fontanero");

        var items = (await InboxAsync(client)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([note, task], items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal("task", items[1].GetProperty("kind").GetString());
        Assert.Equal("Casa", items[1].GetProperty("areaPath").GetString());
        Assert.Equal("telegram", items[1].GetProperty("origin").GetString());
    }

    [Fact]
    public async Task One_users_inbox_is_not_anothers()
    {
        var owner = await SignedInAsync();
        var other = await SignedInAsync();
        var note = await QuickCaptureAsync(owner, "mío");

        Assert.Equal(0, (await InboxAsync(other)).GetProperty("total").GetInt32());
        var response = await other.PostAsync($"/api/inbox/note/{note}/processed", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(1, await CountAsync(owner));
    }

    // ---- Procesar (1.7) ----

    [Fact]
    public async Task Marking_as_processed_takes_it_out_and_changes_nothing_else()
    {
        var client = await SignedInAsync();
        var note = await QuickCaptureAsync(client, "texto capturado");
        await using var connection = await _api.OpenConnectionAsync();
        var updatedBefore = await connection.ExecuteScalarAsync<DateTime>("SELECT updated_at FROM notes WHERE id = @note", new { note });

        (await client.PostAsync($"/api/inbox/note/{note}/processed", null)).EnsureSuccessStatusCode();

        Assert.Equal(0, await CountAsync(client));
        Assert.Equal(updatedBefore, await connection.ExecuteScalarAsync<DateTime>("SELECT updated_at FROM notes WHERE id = @note", new { note }));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/inbox/note/{note}/processed", null)).StatusCode);
    }

    [Fact]
    public async Task Putting_a_note_in_an_element_takes_it_out()
    {
        var client = await SignedInAsync();
        var uni = await AreaAsync(client, "Universidad");
        var note = await QuickCaptureAsync(client, "apuntes");

        (await client.PostAsJsonAsync($"/api/inbox/note/{note}/area", new { areaId = uni })).EnsureSuccessStatusCode();

        Assert.Equal(0, await CountAsync(client));
        var detail = (await (await client.GetAsync($"/api/notes/{note}")).ReadJsonAsync()).GetProperty("value");
        Assert.Equal(uni, detail.GetProperty("areaId").GetGuid());
    }

    [Fact]
    public async Task Moving_a_task_needs_an_element_of_the_user()
    {
        var client = await SignedInAsync();
        var casa = await AreaAsync(client, "Casa");
        var trabajo = await AreaAsync(client, "Trabajo");
        var task = await TelegramTaskAsync(client, casa, "Revisar caldera");

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync($"/api/inbox/task/{task}/area", new { areaId = (Guid?)null })).StatusCode);
        (await client.PostAsJsonAsync($"/api/inbox/task/{task}/area", new { areaId = trabajo })).EnsureSuccessStatusCode();

        Assert.Equal(0, await CountAsync(client));
        var detail = (await (await client.GetAsync($"/api/tasks/{task}")).ReadJsonAsync()).GetProperty("value");
        Assert.Equal(trabajo, detail.GetProperty("areaId").GetGuid());
    }

    [Fact]
    public async Task Converting_a_note_creates_a_task_outside_the_inbox_and_deletes_the_note()
    {
        var client = await SignedInAsync();
        var trabajo = await AreaAsync(client, "Trabajo");
        var note = await QuickCaptureAsync(client, "revisar contrato");

        var task = await IdOfAsync(await client.PostAsJsonAsync($"/api/inbox/note/{note}/to-task", new { areaId = trabajo }));

        Assert.Equal(0, await CountAsync(client));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/notes/{note}")).StatusCode);
        var detail = (await (await client.GetAsync($"/api/tasks/{task}")).ReadJsonAsync()).GetProperty("value");
        Assert.Equal("revisar contrato", detail.GetProperty("title").GetString());
        Assert.Equal(trabajo, detail.GetProperty("areaId").GetGuid());
    }

    [Fact]
    public async Task Deleting_an_entry_takes_it_out()
    {
        var client = await SignedInAsync();
        var note = await QuickCaptureAsync(client, "para borrar");

        (await client.DeleteAsync($"/api/notes/{note}")).EnsureSuccessStatusCode();

        Assert.Equal(0, await CountAsync(client));
    }

    [Fact]
    public async Task An_unknown_kind_is_rejected()
    {
        var client = await SignedInAsync();

        var response = await client.PostAsync($"/api/inbox/reminder/{Guid.NewGuid()}/processed", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
