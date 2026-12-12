using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Xunit;

namespace Synap.IntegrationTests;

/// <summary>
/// busqueda-global tareas 1.1 a 1.3: la búsqueda de tareas por texto (specs/busqueda-global
/// «Buscar tareas por texto») a través del pipeline HTTP real, con la migración aplicada.
/// </summary>
[Collection(ApiCollection.Name)]
public class TaskSearchApiTests
{
    private readonly ApiFixture _api;

    public TaskSearchApiTests(ApiFixture api) => _api = api;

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

    private static Task<Guid> AreaAsync(HttpClient client, string name, Guid? parentId = null, string? color = null)
        => client.PostAsJsonAsync("/api/areas", new { parentId, name, color }).ContinueWith(t => IdOfAsync(t.Result)).Unwrap();

    private static Task<Guid> TaskAsync(HttpClient client, Guid areaId, string title, string? description = null, string? status = null)
        => client.PostAsJsonAsync("/api/tasks", new { areaId, title, description, status }).ContinueWith(t => IdOfAsync(t.Result)).Unwrap();

    private static async Task<List<JsonElement>> SearchAsync(HttpClient client, string q)
    {
        var response = await client.GetAsync($"/api/tasks/search?q={Uri.EscapeDataString(q)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.ReadJsonAsync()).GetProperty("value").EnumerateArray().ToList();
    }

    private static List<string?> Titles(List<JsonElement> results) => results.Select(r => r.GetProperty("title").GetString()).ToList();

    [Fact]
    public async Task The_migration_creates_the_trigram_index()
    {
        await using var connection = await _api.OpenConnectionAsync();
        Assert.Equal(1, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM pg_indexes WHERE indexname = 'idx_tasks_title_search'"));
    }

    [Fact]
    public async Task Matches_ignore_accents_and_case_and_come_with_their_element_and_root()
    {
        var client = await SignedInAsync();
        var uni = await AreaAsync(client, "Universidad", color: "teal");
        var calculo = await AreaAsync(client, "Cálculo", uni);
        await TaskAsync(client, calculo, "Revisar la PRÁCTICA");
        await TaskAsync(client, calculo, "Otra cosa");

        var results = await SearchAsync(client, "practica");

        var hit = Assert.Single(results);
        Assert.Equal("Revisar la PRÁCTICA", hit.GetProperty("title").GetString());
        Assert.Equal(calculo, hit.GetProperty("areaId").GetGuid());
        Assert.Equal("Cálculo", hit.GetProperty("areaName").GetString());
        Assert.Equal("teal", hit.GetProperty("areaColor").GetString());
        Assert.Equal(uni, hit.GetProperty("rootAreaId").GetGuid());
        Assert.Equal("Universidad", hit.GetProperty("rootAreaName").GetString());

        // Un trozo de palabra también encuentra.
        Assert.Single(await SearchAsync(client, "prac"));
    }

    [Fact]
    public async Task Pending_come_first_and_title_matches_before_description_matches()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Trabajo");
        await TaskAsync(client, area, "Informe trimestral", status: "done");
        await TaskAsync(client, area, "Llamar a Ana", description: "Sobre el informe");
        await TaskAsync(client, area, "Informe anual");

        Assert.Equal(["Informe anual", "Llamar a Ana", "Informe trimestral"], Titles(await SearchAsync(client, "informe")));
    }

    [Fact]
    public async Task Tasks_under_an_archived_element_or_ancestor_are_left_out()
    {
        var client = await SignedInAsync();
        var root = await AreaAsync(client, "Cliente viejo");
        var child = await AreaAsync(client, "Proyecto", root);
        await TaskAsync(client, child, "Factura pendiente");
        (await client.PostAsync($"/api/areas/{root}/archive", null)).EnsureSuccessStatusCode();

        Assert.Empty(await SearchAsync(client, "factura"));
    }

    [Theory]
    [InlineData("a")]
    [InlineData(" ")]
    [InlineData("")]
    public async Task Too_short_a_text_returns_an_empty_list(string q)
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Casa");
        await TaskAsync(client, area, "Abrir la ventana");

        Assert.Empty(await SearchAsync(client, q));
    }

    [Fact]
    public async Task Like_wildcards_are_searched_as_text()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Casa");
        await TaskAsync(client, area, "Subir el 100% del precio");
        await TaskAsync(client, area, "Nada que ver");

        Assert.Equal(["Subir el 100% del precio"], Titles(await SearchAsync(client, "0%")));
        Assert.Empty(await SearchAsync(client, "%%"));
    }

    [Fact]
    public async Task Another_users_tasks_never_appear()
    {
        var owner = await SignedInAsync();
        await TaskAsync(owner, await AreaAsync(owner, "Privado"), "Plan secreto");

        var other = await SignedInAsync();

        Assert.Empty(await SearchAsync(other, "secreto"));
        Assert.Single(await SearchAsync(owner, "secreto"));
    }
}
