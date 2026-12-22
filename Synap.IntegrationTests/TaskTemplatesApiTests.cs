using Dapper;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Synap.IntegrationTests;

/// <summary>plantillas-de-tareas 1.6 (specs/plantillas-tareas).</summary>
[Collection(ApiCollection.Name)]
public class TaskTemplatesApiTests
{
    private const string Url = "/api/task-templates";
    private readonly ApiFixture _api;

    public TaskTemplatesApiTests(ApiFixture api) => _api = api;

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

    private static object Trip(string name = "Viaje") => new
    {
        name,
        tasks = new object[]
        {
            new { title = "Hacer la maleta", priority = "high", checklist = new[] { "ropa", "cargador" }, offsetDays = -1 },
            new { title = "Volar", offsetDays = 0 },
            new { title = "Comprar guía" },
        },
    };

    private static async Task<Guid> TripAsync(HttpClient client, string name = "Viaje")
        => (await ValueAsync(await client.PostAsJsonAsync(Url, Trip(name)))).GetProperty("id").GetGuid();

    private static async Task<Guid> AreaAsync(HttpClient client, string name)
        => (await ValueAsync(await client.PostAsJsonAsync("/api/areas", new { name }))).GetGuid();

    private static async Task<List<JsonElement>> TasksAsync(HttpClient client, Guid area)
        => [.. (await ValueAsync(await client.GetAsync($"/api/areas/{area}/tasks"))).EnumerateArray()];

    private static Task<HttpResponseMessage> ApplyAsync(HttpClient client, Guid template, Guid area)
        => client.PostAsJsonAsync($"{Url}/{template}/apply", new { areaId = area, date = "2027-03-10" });

    [Fact]
    public async Task A_template_is_saved_edited_and_deleted()
    {
        var client = await SignedInAsync();
        var trip = await TripAsync(client);

        var saved = Assert.Single((await ValueAsync(await client.GetAsync(Url))).EnumerateArray());
        Assert.Equal(["Hacer la maleta", "Volar", "Comprar guía"], saved.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("title").GetString()));
        Assert.Equal(-1, saved.GetProperty("tasks")[0].GetProperty("offsetDays").GetInt32());

        await ValueAsync(await client.PutAsJsonAsync($"{Url}/{trip}", new { name = "Escapada", tasks = new[] { new { title = "Conducir" } } }));
        saved = Assert.Single((await ValueAsync(await client.GetAsync(Url))).EnumerateArray());
        Assert.Equal("Escapada", saved.GetProperty("name").GetString());
        Assert.Equal("Conducir", Assert.Single(saved.GetProperty("tasks").EnumerateArray()).GetProperty("title").GetString());

        (await client.DeleteAsync($"{Url}/{trip}")).EnsureSuccessStatusCode();
        Assert.Empty((await ValueAsync(await client.GetAsync(Url))).EnumerateArray());
    }

    [Fact]
    public async Task Applying_creates_the_tasks_with_their_dates_and_checklist()
    {
        var client = await SignedInAsync();
        var lisbon = await AreaAsync(client, "Lisboa");

        Assert.Equal(3, (await ValueAsync(await ApplyAsync(client, await TripAsync(client), lisbon))).GetProperty("created").GetInt32());

        var tasks = (await TasksAsync(client, lisbon)).ToDictionary(t => t.GetProperty("title").GetString()!);
        Assert.Equal("2027-03-09", tasks["Hacer la maleta"].GetProperty("dueDate").GetString());
        Assert.Equal(2, tasks["Hacer la maleta"].GetProperty("checklistTotal").GetInt32());
        Assert.Equal(0, tasks["Hacer la maleta"].GetProperty("checklistDone").GetInt32());
        Assert.Equal("2027-03-10", tasks["Volar"].GetProperty("dueDate").GetString());
        Assert.False(tasks["Comprar guía"].TryGetProperty("dueDate", out var due) && due.ValueKind != JsonValueKind.Null);
    }

    [Fact]
    public async Task An_archived_element_is_rejected()
    {
        var client = await SignedInAsync();
        var lisbon = await AreaAsync(client, "Lisboa");
        (await client.PostAsync($"/api/areas/{lisbon}/archive", null)).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.BadRequest, (await ApplyAsync(client, await TripAsync(client), lisbon)).StatusCode);
        Assert.Empty(await TasksAsync(client, lisbon));
    }

    [Fact]
    public async Task Templates_and_elements_never_cross_users()
    {
        var (mine, other) = (await SignedInAsync(), await SignedInAsync());
        var (trip, theirs) = (await TripAsync(mine), await TripAsync(other));
        var (lisbon, porto) = (await AreaAsync(mine, "Lisboa"), await AreaAsync(other, "Oporto"));

        Assert.Equal(HttpStatusCode.NotFound, (await ApplyAsync(other, trip, porto)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ApplyAsync(other, theirs, lisbon)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.PutAsJsonAsync($"{Url}/{trip}", Trip("Robada"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.DeleteAsync($"{Url}/{trip}")).StatusCode);

        Assert.Equal("Viaje", Assert.Single((await ValueAsync(await mine.GetAsync(Url))).EnumerateArray()).GetProperty("name").GetString());
        Assert.Empty(await TasksAsync(mine, lisbon));
        Assert.Empty(await TasksAsync(other, porto));
    }

    [Fact]
    public async Task Deleting_the_user_deletes_the_templates()
    {
        var name = $"Cuenta {Guid.NewGuid()}";
        await TripAsync(await SignedInAsync(), name);

        await using var connection = await _api.OpenConnectionAsync();
        await connection.ExecuteAsync("DELETE FROM users WHERE id IN (SELECT user_id FROM task_templates WHERE name = @name)", new { name });
        Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM task_templates WHERE name = @name", new { name }));
    }
}
