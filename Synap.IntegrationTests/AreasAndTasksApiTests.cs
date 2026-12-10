using Dapper;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace Synap.IntegrationTests;

/// <summary>
/// ambitos-y-tareas tareas 1.4 a 1.13: specs/ambitos, specs/tareas y sus cambios en recordatorios y
/// notas a través del pipeline HTTP real, con el aislamiento entre dos usuarios.
/// </summary>
[Collection(ApiCollection.Name)]
public class AreasAndTasksApiTests
{
    private readonly ApiFixture _api;

    public AreasAndTasksApiTests(ApiFixture api) => _api = api;

    // ---- Helpers ----

    private async Task<HttpClient> SignedInAsync() => (await SignedInWithEmailAsync()).Client;

    private async Task<(HttpClient Client, string Email)> SignedInWithEmailAsync()
    {
        var client = _api.CreateClient();
        var (email, token) = await client.RegisterAndLoginAsync();
        return (client.WithBearer(token), email);
    }

    private static async Task<Guid> IdOfAsync(HttpResponseMessage response)
    {
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value").GetGuid();
    }

    private static Task<Guid> AreaAsync(HttpClient client, string name, Guid? parentId = null, string[]? levels = null, string? color = null)
        => client.PostAsJsonAsync("/api/areas", new { parentId, name, levelNames = levels, color }).ContinueWith(t => IdOfAsync(t.Result)).Unwrap();

    private static Task<Guid> TaskAsync(HttpClient client, Guid areaId, string title, string? status = null, string? dueDate = null, string? priority = null)
        => client.PostAsJsonAsync("/api/tasks", new { areaId, title, status, dueDate, priority }).ContinueWith(t => IdOfAsync(t.Result)).Unwrap();

    private static async Task<JsonElement> ValueAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value");
    }

    private static async Task<Dictionary<Guid, JsonElement>> TreeAsync(HttpClient client)
        => (await ValueAsync(client, "/api/areas/tree")).EnumerateArray().ToDictionary(n => n.GetProperty("id").GetGuid());

    private static int Counter(Dictionary<Guid, JsonElement> tree, Guid id, string counter) => tree[id].GetProperty(counter).GetInt32();

    // ---- Árbol y contadores (tarea 1.4) ----

    [Fact]
    public async Task Counters_aggregate_the_whole_subtree_and_follow_task_changes()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel", levels: ["Cliente", "Proyecto"]);
        var acme = await AreaAsync(client, "ACME", montrel);
        var web = await AreaAsync(client, "Web", acme);
        var app = await AreaAsync(client, "App", acme);

        var pending = await TaskAsync(client, web, "Maquetar");
        await TaskAsync(client, web, "Desplegar");
        await TaskAsync(client, web, "Hecha", status: "done");
        await TaskAsync(client, app, "Login", status: "inProgress");

        var tree = await TreeAsync(client);
        Assert.Equal(3, Counter(tree, acme, "pending"));
        Assert.Equal(1, Counter(tree, acme, "done"));
        Assert.Equal(4, Counter(tree, acme, "total"));
        Assert.Equal(3, Counter(tree, montrel, "pending"));
        Assert.Equal(2, Counter(tree, web, "pending"));
        Assert.Equal(["Cliente", "Proyecto"], tree[montrel].GetProperty("levelNames").EnumerateArray().Select(l => l.GetString()));

        (await client.PatchAsJsonAsync($"/api/tasks/{pending}/status", new { status = "done" })).EnsureSuccessStatusCode();

        tree = await TreeAsync(client);
        Assert.Equal(1, Counter(tree, web, "pending"));
        Assert.Equal(2, Counter(tree, acme, "pending"));
        Assert.Equal(2, Counter(tree, montrel, "pending"));
    }

    [Fact]
    public async Task An_element_cannot_be_moved_under_itself_or_a_descendant()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var acme = await AreaAsync(client, "ACME", montrel);
        var web = await AreaAsync(client, "Web", acme);

        foreach (var target in new[] { montrel, web })
        {
            var response = await client.PostAsJsonAsync($"/api/areas/{montrel}/move", new { parentId = target });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Null((await TreeAsync(client))[montrel].GetProperty("parentId").GetString());
    }

    // ---- Elementos (tarea 1.5) ----

    [Fact]
    public async Task More_than_ten_levels_are_rejected_with_a_spanish_message()
    {
        var client = await SignedInAsync();

        var response = await client.PostAsJsonAsync("/api/areas", new { name = "Montrel", levelNames = Enumerable.Range(1, 11).Select(i => $"N{i}") });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("10 niveles", await response.ErrorMessageAsync());
        Assert.Empty(await TreeAsync(client));
    }

    [Fact]
    public async Task Sibling_names_are_unique_ignoring_case_and_accents()
    {
        var client = await SignedInAsync();
        var uni = await AreaAsync(client, "Universidad");
        await AreaAsync(client, "Cálculo", uni);

        var duplicate = await client.PostAsJsonAsync("/api/areas", new { parentId = uni, name = "CALCULO" });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        var duplicateRoot = await client.PostAsJsonAsync("/api/areas", new { name = "universidad" });
        Assert.Equal(HttpStatusCode.BadRequest, duplicateRoot.StatusCode);

        // Bajo otro padre, el mismo nombre está permitido.
        var other = await AreaAsync(client, "Otro");
        await AreaAsync(client, "Cálculo", other);
    }

    [Fact]
    public async Task The_detail_suggests_the_level_for_a_new_child()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel", levels: ["Cliente", "Proyecto"]);
        var acme = await AreaAsync(client, "ACME", montrel);
        var web = await AreaAsync(client, "Web", acme);

        Assert.Equal("Cliente", (await ValueAsync(client, $"/api/areas/{montrel}")).GetProperty("suggestedChildKind").GetString());
        var acmeDetail = await ValueAsync(client, $"/api/areas/{acme}");
        Assert.Equal("Proyecto", acmeDetail.GetProperty("suggestedChildKind").GetString());
        Assert.Equal(["Montrel", "ACME"], acmeDetail.GetProperty("path").EnumerateArray().Select(p => p.GetProperty("name").GetString()));
        Assert.Equal([web], acmeDetail.GetProperty("children").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()));
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(client, $"/api/areas/{web}")).GetProperty("suggestedChildKind").ValueKind);
    }

    [Fact]
    public async Task A_project_moves_to_another_client_with_its_tasks_and_an_element_can_become_a_root()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var acme = await AreaAsync(client, "ACME", montrel);
        var globex = await AreaAsync(client, "Globex", montrel);
        var web = await AreaAsync(client, "Web", acme);
        await TaskAsync(client, web, "Maquetar");

        (await client.PostAsJsonAsync($"/api/areas/{web}/move", new { parentId = globex })).EnsureSuccessStatusCode();

        var tree = await TreeAsync(client);
        Assert.Equal(globex, tree[web].GetProperty("parentId").GetGuid());
        Assert.Equal(1, Counter(tree, globex, "pending"));
        Assert.Equal(0, Counter(tree, acme, "pending"));

        (await client.PostAsJsonAsync($"/api/areas/{web}/move", new { parentId = (Guid?)null })).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await TreeAsync(client))[web].GetProperty("parentId").ValueKind);
    }

    [Fact]
    public async Task Archiving_hides_the_subtree_and_its_counts_and_restoring_brings_them_back()
    {
        var client = await SignedInAsync();
        var uni = await AreaAsync(client, "Universidad");
        var c1 = await AreaAsync(client, "C1", uni);
        var calculo = await AreaAsync(client, "Cálculo", c1);
        var tema = await AreaAsync(client, "Tema 1", calculo);
        await TaskAsync(client, calculo, "Práctica 1");
        await TaskAsync(client, calculo, "Práctica 2");

        Assert.Equal(2, Counter(await TreeAsync(client), c1, "pending"));

        (await client.PostAsync($"/api/areas/{calculo}/archive", null)).EnsureSuccessStatusCode();

        var tree = await TreeAsync(client);
        Assert.False(tree.ContainsKey(calculo));
        Assert.False(tree.ContainsKey(tema));
        Assert.Equal(0, Counter(tree, c1, "pending"));

        var archived = (await ValueAsync(client, "/api/areas/archived")).EnumerateArray().Single();
        Assert.Equal(calculo, archived.GetProperty("id").GetGuid());
        Assert.Equal(["Universidad", "C1", "Cálculo"], archived.GetProperty("path").EnumerateArray().Select(p => p.GetProperty("name").GetString()));

        // El contenido archivado sigue consultable, pero no admite nada nuevo.
        Assert.Equal(2, (await ValueAsync(client, $"/api/areas/{calculo}/tasks")).GetArrayLength());
        Assert.True((await ValueAsync(client, $"/api/areas/{calculo}")).GetProperty("archived").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/tasks", new { areaId = tema, title = "Nueva" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/areas", new { parentId = calculo, name = "Tema 2" })).StatusCode);

        (await client.PostAsync($"/api/areas/{calculo}/restore", null)).EnsureSuccessStatusCode();

        tree = await TreeAsync(client);
        Assert.Equal(c1, tree[calculo].GetProperty("parentId").GetGuid());
        Assert.True(tree.ContainsKey(tema));
        Assert.Equal(2, Counter(tree, c1, "pending"));
    }

    [Fact]
    public async Task Only_an_empty_element_can_be_deleted_and_its_notes_survive_without_it()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var acme = await AreaAsync(client, "ACME", montrel);
        var vacio = await AreaAsync(client, "Vacío", montrel);
        var conTarea = await AreaAsync(client, "Con tarea", montrel);
        await TaskAsync(client, conTarea, "Algo");

        foreach (var full in new[] { montrel, conTarea })
        {
            var refused = await client.DeleteAsync($"/api/areas/{full}");
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
            Assert.Contains("archivar", await refused.ErrorMessageAsync());
        }

        var noteId = await IdOfAsync(await client.PostAsJsonAsync("/api/notes", new { type = "Text", title = "Acta", content = "x", areaId = vacio }));

        (await client.DeleteAsync($"/api/areas/{vacio}")).EnsureSuccessStatusCode();

        var note = await ValueAsync(client, $"/api/notes/{noteId}");
        Assert.Equal(JsonValueKind.Null, note.GetProperty("areaId").ValueKind);
        Assert.True((await TreeAsync(client)).ContainsKey(acme));
    }

    // ---- Tareas y checklist (tarea 1.6) ----

    [Fact]
    public async Task A_task_is_created_with_defaults_edited_moved_and_deleted_with_its_checklist()
    {
        var client = await SignedInAsync();
        var uni = await AreaAsync(client, "Universidad");
        var calculo = await AreaAsync(client, "Cálculo", uni);
        var algebra = await AreaAsync(client, "Álgebra", uni);

        var taskId = await TaskAsync(client, calculo, "Entregar práctica 2");
        var task = await ValueAsync(client, $"/api/tasks/{taskId}");
        Assert.Equal("todo", task.GetProperty("status").GetString());
        Assert.Equal("medium", task.GetProperty("priority").GetString());
        Assert.Equal(JsonValueKind.Null, task.GetProperty("dueDate").ValueKind);
        Assert.Equal(["Universidad", "Cálculo"], task.GetProperty("areaPath").EnumerateArray().Select(p => p.GetProperty("name").GetString()));

        var empty = await client.PostAsJsonAsync("/api/tasks", new { areaId = calculo, title = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        (await client.PutAsJsonAsync($"/api/tasks/{taskId}", new
        {
            title = "Entregar práctica 2",
            status = "inProgress",
            priority = "high",
            dueDate = "2026-12-15",
        })).EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync($"/api/tasks/{taskId}/checklist", new { text = "Redactar" })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync($"/api/tasks/{taskId}/move", new { areaId = algebra })).EnsureSuccessStatusCode();

        Assert.Empty((await ValueAsync(client, $"/api/areas/{calculo}/tasks")).EnumerateArray());
        var moved = (await ValueAsync(client, $"/api/areas/{algebra}/tasks")).EnumerateArray().Single();
        Assert.Equal("inProgress", moved.GetProperty("status").GetString());
        Assert.Equal("high", moved.GetProperty("priority").GetString());
        Assert.Equal("2026-12-15", moved.GetProperty("dueDate").GetString());
        Assert.Equal(1, moved.GetProperty("checklistTotal").GetInt32());

        (await client.DeleteAsync($"/api/tasks/{taskId}")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/tasks/{taskId}")).StatusCode);

        await using var connection = await _api.OpenConnectionAsync();
        Assert.Equal(0, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM task_checklist_items WHERE task_id = @taskId", new { taskId }));
    }

    [Fact]
    public async Task Tasks_of_descendants_come_with_their_element_and_stop_at_archived_ones()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var acme = await AreaAsync(client, "ACME", montrel);
        var web = await AreaAsync(client, "Web", acme);
        var app = await AreaAsync(client, "App", acme);
        await TaskAsync(client, acme, "Contrato");
        await TaskAsync(client, web, "Maquetar");
        await TaskAsync(client, app, "Login");

        Assert.Single((await ValueAsync(client, $"/api/areas/{acme}/tasks")).EnumerateArray());

        var all = (await ValueAsync(client, $"/api/areas/{acme}/tasks?includeDescendants=true")).EnumerateArray().ToList();
        Assert.Equal(["ACME", "App", "Web"], all.Select(t => t.GetProperty("areaName").GetString()).Order());

        (await client.PostAsync($"/api/areas/{app}/archive", null)).EnsureSuccessStatusCode();
        all = (await ValueAsync(client, $"/api/areas/{acme}/tasks?includeDescendants=true")).EnumerateArray().ToList();
        Assert.Equal(["ACME", "Web"], all.Select(t => t.GetProperty("areaName").GetString()).Order());
    }

    [Fact]
    public async Task The_checklist_is_added_marked_reordered_and_reports_progress()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Casa");
        var taskId = await TaskAsync(client, area, "Mudanza", status: "inProgress");

        var ids = new List<Guid>();
        foreach (var text in new[] { "Cajas", "Furgoneta", "Limpiar" })
        {
            var added = await client.PostAsJsonAsync($"/api/tasks/{taskId}/checklist", new { text });
            added.EnsureSuccessStatusCode();
            ids.Add((await added.ReadJsonAsync()).GetProperty("value").GetProperty("items").EnumerateArray().Last().GetProperty("id").GetGuid());
        }

        var marked = await client.PutAsJsonAsync($"/api/tasks/{taskId}/checklist/{ids[0]}", new { done = true });
        var progress = (await marked.ReadJsonAsync()).GetProperty("value");
        Assert.Equal(1, progress.GetProperty("done").GetInt32());
        Assert.Equal(3, progress.GetProperty("total").GetInt32());

        var reordered = await client.PutAsJsonAsync($"/api/tasks/{taskId}/checklist/order", new { itemIds = new[] { ids[2], ids[0], ids[1] } });
        reordered.EnsureSuccessStatusCode();
        var detail = await ValueAsync(client, $"/api/tasks/{taskId}");
        Assert.Equal(["Limpiar", "Cajas", "Furgoneta"], detail.GetProperty("checklist").EnumerateArray().Select(i => i.GetProperty("text").GetString()));

        var incomplete = await client.PutAsJsonAsync($"/api/tasks/{taskId}/checklist/order", new { itemIds = new[] { ids[0], ids[1] } });
        Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);

        foreach (var id in ids)
        {
            (await client.PutAsJsonAsync($"/api/tasks/{taskId}/checklist/{id}", new { done = true })).EnsureSuccessStatusCode();
        }

        Assert.Equal("inProgress", (await ValueAsync(client, $"/api/tasks/{taskId}")).GetProperty("status").GetString());

        (await client.DeleteAsync($"/api/tasks/{taskId}/checklist/{ids[1]}")).EnsureSuccessStatusCode();
        Assert.Equal(2, (await ValueAsync(client, $"/api/tasks/{taskId}")).GetProperty("checklist").GetArrayLength());
    }

    /// <summary>crear-tarea-con-checklist tarea 1.3: la checklist inicial se guarda con la tarea o no se guarda nada.</summary>
    [Fact]
    public async Task A_task_is_created_with_its_checklist_atomically()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Viajes");

        var created = await client.PostAsJsonAsync("/api/tasks", new { areaId = area, title = "Preparar viaje", checklist = new[] { "reservar hotel", "sacar billetes", "hacer maleta" } });
        var taskId = await IdOfAsync(created);
        var detail = await ValueAsync(client, $"/api/tasks/{taskId}");
        var items = detail.GetProperty("checklist").EnumerateArray().ToList();
        Assert.Equal(["reservar hotel", "sacar billetes", "hacer maleta"], items.Select(i => i.GetProperty("text").GetString()));
        Assert.All(items, i => Assert.False(i.GetProperty("done").GetBoolean()));
        var row = (await ValueAsync(client, $"/api/areas/{area}/tasks")).EnumerateArray().Single();
        Assert.Equal(3, row.GetProperty("checklistTotal").GetInt32());

        var tooMany = await client.PostAsJsonAsync("/api/tasks", new { areaId = area, title = "Demasiados", checklist = Enumerable.Range(0, 101).Select(i => $"Paso {i}") });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("100 ítems", await tooMany.ErrorMessageAsync());

        var blank = await client.PostAsJsonAsync("/api/tasks", new { areaId = area, title = "Con vacío", checklist = new[] { "comprar", " " } });
        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Contains("vacío", await blank.ErrorMessageAsync());

        Assert.Equal(["Preparar viaje"], (await ValueAsync(client, $"/api/areas/{area}/tasks")).EnumerateArray().Select(t => t.GetProperty("title").GetString()));
        await using var connection = await _api.OpenConnectionAsync();
        Assert.Equal(3, await connection.ExecuteScalarAsync<long>(
            "SELECT count(*) FROM task_checklist_items i JOIN tasks t ON t.id = i.task_id WHERE t.area_id = @area", new { area }));
    }

    // ---- Completar cancela recordatorios (tarea 1.7) ----

    [Fact]
    public async Task Completing_a_task_cancels_its_pending_reminders_and_reopening_does_not_restore_them()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Montrel");
        var taskId = await TaskAsync(client, area, "Enviar presupuesto");
        var otherTask = await TaskAsync(client, area, "Otra");

        var dueAtUtc = DateTime.UtcNow.AddDays(1);
        (await client.PostAsJsonAsync("/api/reminders", new { text = "Puntual", dueAtUtc, taskId })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/reminders", new { text = "Semanal", dueAtUtc, taskId, recurrence = "weekly:2" })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/reminders", new { text = "Ajeno", dueAtUtc, taskId = otherTask })).EnsureSuccessStatusCode();

        var completed = await client.PatchAsJsonAsync($"/api/tasks/{taskId}/status", new { status = "done" });
        completed.EnsureSuccessStatusCode();
        Assert.Equal(2, (await completed.ReadJsonAsync()).GetProperty("value").GetProperty("cancelledReminders").GetInt32());

        Assert.Empty((await ValueAsync(client, $"/api/reminders/task/{taskId}")).EnumerateArray());
        Assert.Single((await ValueAsync(client, $"/api/reminders/task/{otherTask}")).EnumerateArray());

        (await client.PatchAsJsonAsync($"/api/tasks/{taskId}/status", new { status = "todo" })).EnsureSuccessStatusCode();
        Assert.Empty((await ValueAsync(client, $"/api/reminders/task/{taskId}")).EnumerateArray());

        await using var connection = await _api.OpenConnectionAsync();
        Assert.Equal(0, await connection.ExecuteScalarAsync<long>(
            "SELECT count(*) FROM reminders WHERE task_id = @taskId AND (dismissed_at IS NULL OR recurrence IS NOT NULL)", new { taskId }));
    }

    [Fact]
    public async Task Archiving_an_element_does_not_cancel_its_task_reminders()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Montrel");
        var taskId = await TaskAsync(client, area, "Enviar presupuesto");
        (await client.PostAsJsonAsync("/api/reminders", new { text = "Avisar", dueAtUtc = DateTime.UtcNow.AddDays(1), taskId })).EnsureSuccessStatusCode();

        (await client.PostAsync($"/api/areas/{area}/archive", null)).EnsureSuccessStatusCode();

        Assert.Single((await ValueAsync(client, $"/api/reminders/task/{taskId}")).EnumerateArray());
    }

    // ---- Recordatorios ligados a tareas (tarea 1.8) ----

    [Fact]
    public async Task Reminders_link_to_a_task_show_its_title_and_outlive_it()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Montrel");
        var taskId = await TaskAsync(client, area, "Enviar presupuesto");
        var noteId = await IdOfAsync(await client.PostAsJsonAsync("/api/notes", new { type = "Text", title = "N", content = "x" }));
        var dueAtUtc = DateTime.UtcNow.AddDays(1);

        var both = await client.PostAsJsonAsync("/api/reminders", new { text = "Doble", dueAtUtc, noteId, taskId });
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);

        var created = await client.PostAsJsonAsync("/api/reminders", new { text = "Primero", dueAtUtc, taskId });
        created.EnsureSuccessStatusCode();
        Assert.Equal("Enviar presupuesto", (await created.ReadJsonAsync()).GetProperty("value").GetProperty("taskTitle").GetString());
        (await client.PostAsJsonAsync("/api/reminders", new { text = "Segundo", dueAtUtc = dueAtUtc.AddHours(1), taskId })).EnsureSuccessStatusCode();

        Assert.Equal(2, (await ValueAsync(client, $"/api/reminders/task/{taskId}")).GetArrayLength());
        var listed = (await ValueAsync(client, "/api/reminders")).GetProperty("reminders").EnumerateArray().ToList();
        Assert.All(listed, r => Assert.Equal(taskId, r.GetProperty("taskId").GetGuid()));
        Assert.All(listed, r => Assert.Equal("Enviar presupuesto", r.GetProperty("taskTitle").GetString()));

        (await client.DeleteAsync($"/api/tasks/{taskId}")).EnsureSuccessStatusCode();

        listed = (await ValueAsync(client, "/api/reminders")).GetProperty("reminders").EnumerateArray().ToList();
        Assert.Equal(2, listed.Count);
        Assert.All(listed, r => Assert.Equal(JsonValueKind.Null, r.GetProperty("taskId").ValueKind));
    }

    [Fact]
    public async Task A_reminder_can_be_linked_to_a_task_when_edited()
    {
        var client = await SignedInAsync();
        var area = await AreaAsync(client, "Casa");
        var taskId = await TaskAsync(client, area, "Pagar el agua");
        var created = await client.PostAsJsonAsync("/api/reminders", new { text = "Libre", dueAtUtc = DateTime.UtcNow.AddDays(1) });
        var reminderId = (await created.ReadJsonAsync()).GetProperty("value").GetProperty("id").GetGuid();

        (await client.PutAsJsonAsync($"/api/reminders/{reminderId}", new { text = "Libre", dueAtUtc = DateTime.UtcNow.AddDays(2), taskId })).EnsureSuccessStatusCode();

        Assert.Single((await ValueAsync(client, $"/api/reminders/task/{taskId}")).EnumerateArray());
    }

    // ---- Notas en un elemento (tarea 1.10) ----

    [Fact]
    public async Task A_note_is_assigned_changed_and_filtered_by_element_without_touching_its_modification_date()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var web = await AreaAsync(client, "Web", montrel);
        var app = await AreaAsync(client, "App", montrel);

        var inWeb = await IdOfAsync(await client.PostAsJsonAsync("/api/notes", new { type = "Text", title = "Acta web", content = "x", areaId = web }));
        await IdOfAsync(await client.PostAsJsonAsync("/api/notes", new { type = "Text", title = "Suelta", content = "y" }));

        var created = await ValueAsync(client, $"/api/notes/{inWeb}");
        Assert.Equal(web, created.GetProperty("areaId").GetGuid());
        Assert.Equal("Web", created.GetProperty("areaName").GetString());

        var filtered = (await ValueAsync(client, $"/api/notes/search?areaId={web}")).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([inWeb], filtered.Select(n => n.GetProperty("id").GetGuid()));

        (await client.PatchAsJsonAsync($"/api/notes/{inWeb}/area", new { areaId = app })).EnsureSuccessStatusCode();

        var moved = await ValueAsync(client, $"/api/notes/{inWeb}");
        Assert.Equal(app, moved.GetProperty("areaId").GetGuid());
        Assert.Equal(created.GetProperty("updatedAt").GetString(), moved.GetProperty("updatedAt").GetString());
        Assert.Empty((await ValueAsync(client, $"/api/notes/search?areaId={web}")).GetProperty("items").EnumerateArray());

        (await client.PatchAsJsonAsync($"/api/notes/{inWeb}/area", new { areaId = (Guid?)null })).EnsureSuccessStatusCode();
        Assert.Equal(JsonValueKind.Null, (await ValueAsync(client, $"/api/notes/{inWeb}")).GetProperty("areaId").ValueKind);
    }

    // ---- Aislamiento (tarea 1.11) ----

    [Fact]
    public async Task Another_users_elements_and_tasks_are_treated_as_missing()
    {
        var mine = await SignedInAsync();
        var theirs = await SignedInAsync();
        var myArea = await AreaAsync(mine, "Mío");
        var theirArea = await AreaAsync(theirs, "Suyo");
        var theirTask = await TaskAsync(theirs, theirArea, "Suya");
        var theirNote = await IdOfAsync(await theirs.PostAsJsonAsync("/api/notes", new { type = "Text", title = "Suya", content = "x" }));
        var myNote = await IdOfAsync(await mine.PostAsJsonAsync("/api/notes", new { type = "Text", title = "Mía", content = "x" }));

        Assert.Equal(HttpStatusCode.NotFound, (await mine.GetAsync($"/api/areas/{theirArea}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.GetAsync($"/api/areas/{theirArea}/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PutAsJsonAsync($"/api/areas/{theirArea}", new { name = "Robado" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PostAsJsonAsync($"/api/areas/{theirArea}/move", new { parentId = myArea })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PostAsync($"/api/areas/{theirArea}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.DeleteAsync($"/api/areas/{theirArea}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PostAsJsonAsync("/api/areas", new { parentId = theirArea, name = "Hijo" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PostAsJsonAsync($"/api/areas/{myArea}/move", new { parentId = theirArea })).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await mine.GetAsync($"/api/tasks/{theirTask}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PatchAsJsonAsync($"/api/tasks/{theirTask}/status", new { status = "done" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PostAsJsonAsync($"/api/tasks/{theirTask}/checklist", new { text = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.DeleteAsync($"/api/tasks/{theirTask}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PostAsJsonAsync("/api/tasks", new { areaId = theirArea, title = "Intrusa" })).StatusCode);

        var myTask = await TaskAsync(mine, myArea, "Mía");
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PostAsJsonAsync($"/api/tasks/{myTask}/move", new { areaId = theirArea })).StatusCode);

        var foreignTaskReminder = await mine.PostAsJsonAsync("/api/reminders", new { text = "x", dueAtUtc = DateTime.UtcNow.AddDays(1), taskId = theirTask });
        Assert.Equal(HttpStatusCode.NotFound, foreignTaskReminder.StatusCode);
        Assert.Empty((await ValueAsync(mine, $"/api/reminders/task/{theirTask}")).EnumerateArray());

        Assert.Equal(HttpStatusCode.NotFound, (await mine.PatchAsJsonAsync($"/api/notes/{myNote}/area", new { areaId = theirArea })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mine.PatchAsJsonAsync($"/api/notes/{theirNote}/area", new { areaId = myArea })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await mine.PostAsJsonAsync("/api/notes", new { type = "Text", title = "x", content = "x", areaId = theirArea })).StatusCode);

        Assert.DoesNotContain(theirArea, (await TreeAsync(mine)).Keys);
        Assert.Equal("Suyo", (await ValueAsync(theirs, $"/api/areas/{theirArea}")).GetProperty("name").GetString());
        Assert.Equal("todo", (await ValueAsync(theirs, $"/api/tasks/{theirTask}")).GetProperty("status").GetString());
    }

    // ---- Borrado de usuario (tarea 1.12) ----

    [Fact]
    public async Task Deleting_the_account_deletes_its_elements_tasks_and_checklists()
    {
        var (client, email) = await SignedInWithEmailAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var acme = await AreaAsync(client, "ACME", montrel);
        var taskId = await TaskAsync(client, acme, "Contrato");
        (await client.PostAsJsonAsync($"/api/tasks/{taskId}/checklist", new { text = "Firmar" })).EnsureSuccessStatusCode();
        (await client.PostAsJsonAsync("/api/reminders", new { text = "Avisar", dueAtUtc = DateTime.UtcNow.AddDays(1), taskId })).EnsureSuccessStatusCode();

        var survivor = await SignedInAsync();
        var survivorArea = await AreaAsync(survivor, "Montrel");

        await using var connection = await _api.OpenConnectionAsync();
        var userId = await connection.ExecuteScalarAsync<Guid>("SELECT id FROM users WHERE email = @email", new { email });

        (await client.DeleteAsJsonAsync("/api/users/me", new { password = ApiClientExtensions.Password })).EnsureSuccessStatusCode();

        Assert.Equal(0, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM areas WHERE user_id = @userId", new { userId }));
        Assert.Equal(0, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM tasks WHERE id = @taskId", new { taskId }));
        Assert.Equal(0, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM task_checklist_items WHERE task_id = @taskId", new { taskId }));
        Assert.Equal(1, await connection.ExecuteScalarAsync<long>("SELECT count(*) FROM areas WHERE id = @survivorArea", new { survivorArea }));
    }

    // ---- Tareas por fecha límite para el calendario (tarea 1.13) ----

    [Fact]
    public async Task Tasks_by_due_date_cover_the_range_skip_archived_elements_and_never_cross_users()
    {
        var client = await SignedInAsync();
        var other = await SignedInAsync();
        var uni = await AreaAsync(client, "Universidad", color: "green");
        var calculo = await AreaAsync(client, "Cálculo", uni);
        var archivada = await AreaAsync(client, "Archivada", uni);

        var inRange = await TaskAsync(client, calculo, "Entregar práctica 2", dueDate: "2026-12-15");
        var done = await TaskAsync(client, calculo, "Hecha", status: "done", dueDate: "2026-12-16");
        await TaskAsync(client, calculo, "Fuera", dueDate: "2027-03-01");
        await TaskAsync(client, calculo, "Sin fecha");
        await TaskAsync(client, archivada, "Oculta", dueDate: "2026-12-15");
        (await client.PostAsync($"/api/areas/{archivada}/archive", null)).EnsureSuccessStatusCode();

        var theirArea = await AreaAsync(other, "Suyo");
        await TaskAsync(other, theirArea, "Suya", dueDate: "2026-12-15");

        var tasks = (await ValueAsync(client, "/api/tasks?dueFrom=2026-12-01&dueTo=2026-12-31")).EnumerateArray().ToList();

        Assert.Equal([inRange, done], tasks.Select(t => t.GetProperty("id").GetGuid()));
        Assert.Equal("2026-12-15", tasks[0].GetProperty("dueDate").GetString());
        Assert.Equal("green", tasks[0].GetProperty("areaColor").GetString());
        Assert.Equal("Cálculo", tasks[0].GetProperty("areaName").GetString());
        Assert.Equal("done", tasks[1].GetProperty("status").GetString());

        var tooLong = await client.GetAsync("/api/tasks?dueFrom=2026-12-01&dueTo=2027-02-15");
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Contains("62 días", await tooLong.ErrorMessageAsync());
    }

    // ---- Orden manual (tarea 1.14) ----

    /// <summary>Los nombres de los hijos visibles de un padre (null para los ámbitos) en el orden en que los devuelve el árbol.</summary>
    private static async Task<string?[]> OrderAsync(HttpClient client, Guid? parentId)
        => (await ValueAsync(client, "/api/areas/tree")).EnumerateArray()
            .Where(n => (n.TryGetProperty("parentId", out var p) && p.ValueKind != JsonValueKind.Null ? p.GetGuid() : (Guid?)null) == parentId)
            .Select(n => n.GetProperty("name").GetString())
            .ToArray();

    [Fact]
    public async Task Siblings_are_reordered_by_hand_and_new_ones_go_last()
    {
        var client = await SignedInAsync();
        var uni = await AreaAsync(client, "Universidad");
        var cuarto = await AreaAsync(client, "Cuarto", uni);
        var primero = await AreaAsync(client, "Primero", uni);
        var segundo = await AreaAsync(client, "Segundo", uni);
        var tercero = await AreaAsync(client, "Tercero", uni);

        // Sin tocar nada, el orden es el de creación.
        Assert.Equal(["Cuarto", "Primero", "Segundo", "Tercero"], await OrderAsync(client, uni));

        (await client.PutAsJsonAsync($"/api/areas/{uni}/children/order", new { areaIds = new[] { primero, segundo, tercero, cuarto } })).EnsureSuccessStatusCode();
        Assert.Equal(["Primero", "Segundo", "Tercero", "Cuarto"], await OrderAsync(client, uni));
        Assert.Equal(["Primero", "Segundo", "Tercero", "Cuarto"],
            (await ValueAsync(client, $"/api/areas/{uni}")).GetProperty("children").EnumerateArray().Select(c => c.GetProperty("name").GetString()));

        await AreaAsync(client, "Quinto", uni);
        Assert.Equal(["Primero", "Segundo", "Tercero", "Cuarto", "Quinto"], await OrderAsync(client, uni));

        // Los ámbitos también se ordenan.
        var casa = await AreaAsync(client, "Casa");
        (await client.PutAsJsonAsync("/api/areas/order", new { areaIds = new[] { casa, uni } })).EnsureSuccessStatusCode();
        Assert.Equal(["Casa", "Universidad"], await OrderAsync(client, null));
    }

    [Fact]
    public async Task An_incomplete_or_foreign_order_is_rejected_and_the_order_does_not_change()
    {
        var (client, _) = await SignedInWithEmailAsync();
        var other = await SignedInAsync();
        var uni = await AreaAsync(client, "Universidad");
        var a = await AreaAsync(client, "A", uni);
        var b = await AreaAsync(client, "B", uni);
        var notASibling = await AreaAsync(client, "Casa");
        var foreign = await AreaAsync(other, "Ajeno");

        foreach (var ids in new[] { new[] { b }, new[] { b, a, notASibling }, new[] { b, a, foreign } })
        {
            var response = await client.PutAsJsonAsync($"/api/areas/{uni}/children/order", new { areaIds = ids });
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Equal(["A", "B"], await OrderAsync(client, uni));

        // Un padre ajeno es un padre que no existe.
        var foreignParent = await other.PutAsJsonAsync($"/api/areas/{uni}/children/order", new { areaIds = new[] { b, a } });
        Assert.Equal(HttpStatusCode.NotFound, foreignParent.StatusCode);
    }

    [Fact]
    public async Task A_moved_element_goes_last_and_an_archived_one_returns_to_its_place()
    {
        var client = await SignedInAsync();
        var montrel = await AreaAsync(client, "Montrel");
        var acme = await AreaAsync(client, "ACME", montrel);
        var globex = await AreaAsync(client, "Globex", montrel);
        var zeta = await AreaAsync(client, "Zeta", montrel);
        var aWeb = await AreaAsync(client, "Web", acme);

        // Reordenar con un hermano archivado: se omite y conserva su sitio al restaurarlo.
        (await client.PostAsync($"/api/areas/{globex}/archive", null)).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync($"/api/areas/{montrel}/children/order", new { areaIds = new[] { zeta, acme } })).EnsureSuccessStatusCode();
        (await client.PostAsync($"/api/areas/{globex}/restore", null)).EnsureSuccessStatusCode();
        Assert.Equal(["Zeta", "ACME", "Globex"], await OrderAsync(client, montrel));

        // Mover bajo otro padre lo deja al final de sus nuevos hermanos.
        (await client.PostAsJsonAsync($"/api/areas/{aWeb}/move", new { parentId = montrel })).EnsureSuccessStatusCode();
        Assert.Equal(["Zeta", "ACME", "Globex", "Web"], await OrderAsync(client, montrel));
    }
}
