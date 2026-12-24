using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Synap.Application.Features.Calendar;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Infrastructure.Services.Calendar;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace Synap.IntegrationTests;

/// <summary>Hace de servidor CalDAV para los bloques de tiempo: nada sale a la red.</summary>
public sealed class CalDavServerFake : ICalDavWriteClient, ICalDavSyncClient
{
    private int _version;

    public ConcurrentDictionary<string, (string ETag, string Ics)> Resources { get; } = [];

    public Task<CalDavWriteResult> PutAsync(
        Uri resource, CalendarCredentials.CalDav credentials, string ics, string? etag, CancellationToken cancellationToken)
    {
        var href = resource.AbsoluteUri;
        var exists = Resources.TryGetValue(href, out var current);
        if (etag is null ? exists : current.ETag != etag) return Task.FromResult(CalDavWriteResult.Conflict);
        Resources[href] = ($"\"v{Interlocked.Increment(ref _version)}\"", ics);
        return Task.FromResult(CalDavWriteResult.Ok);
    }

    public Task<CalDavWriteResult> DeleteAsync(
        Uri resource, CalendarCredentials.CalDav credentials, string etag, CancellationToken cancellationToken)
        => Task.FromResult(Resources.TryRemove(resource.AbsoluteUri, out _) ? CalDavWriteResult.Ok : CalDavWriteResult.Gone);

    public Task<CalDavResult<MultigetResult>> MultigetAsync(
        Uri calendar, CalendarCredentials.CalDav credentials, IReadOnlyList<string> hrefs, CancellationToken cancellationToken)
        => Task.FromResult<CalDavResult<MultigetResult>>(new CalDavResult<MultigetResult>.Ok(new MultigetResult(
            [.. hrefs.Where(Resources.ContainsKey).Select(h => new RemoteResource(h, Resources[h].ETag, Resources[h].Ics))],
            [.. hrefs.Where(h => !Resources.ContainsKey(h))])));

    public Task<CalDavResult<IReadOnlyList<RemoteCalendar>>> ListCalendarsAsync(
        Uri home, CalendarCredentials.CalDav credentials, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<CalDavResult<SyncCollectionChanges>> SyncCollectionAsync(
        Uri calendar, CalendarCredentials.CalDav credentials, string? syncToken, CancellationToken cancellationToken) => throw new NotSupportedException();

    public Task<CalDavResult<IReadOnlyList<RemoteETag>>> ListETagsAsync(
        Uri calendar, CalendarCredentials.CalDav credentials, CancellationToken cancellationToken) => throw new NotSupportedException();
}

/// <summary>bloques-de-tiempo 1.7: la API de bloques contra Postgres, con el servidor CalDAV simulado.</summary>
[Collection(ApiCollection.Name)]
public class TimeBlocksApiTests
{
    private static readonly DateTime Ten = DateTime.UtcNow.Date.AddDays(3).AddHours(10);

    private readonly ApiFixture _api;

    public TimeBlocksApiTests(ApiFixture api) => _api = api;

    private sealed record Setup(HttpClient Client, Guid UserId, Guid TaskId, Guid CalendarId, string Href, string Title);

    private async Task<Setup> SignedInWithTaskAsync()
    {
        var client = _api.CreateClient();
        var (email, token) = await client.RegisterAndLoginAsync();
        client.WithBearer(token);
        var userId = await CalendarApiSupport.UserIdAsync(_api, email);
        await CalendarApiSupport.ConnectCalDavAsync(_api, userId, "sergio@example.com", "https://dav.example.test/sergio/", "secret-password");

        var title = $"Tarea privada {Guid.NewGuid():N}";
        var areaId = await CreatedAsync(client, "/api/areas", new { name = "Trabajo" });
        var taskId = await CreatedAsync(client, "/api/tasks", new { areaId, title });

        var href = $"https://dav.example.test/{userId}/personal/";
        using var scope = _api.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<SynapDbContext>();
        var calendar = Domain.Calendar.Create(UserId.CreateFromDatabase(userId), href, "Personal", null);
        context.Add(calendar);
        await context.SaveChangesAsync();
        return new Setup(client, userId, taskId, calendar.Id.Value, href, title);
    }

    private static async Task<Guid> CreatedAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        response.EnsureSuccessStatusCode();
        return (await response.ReadJsonAsync()).GetProperty("value").GetGuid();
    }

    private static object Reservation(Setup setup, Guid id) => new { id, calendarId = setup.CalendarId, startUtc = Ten, endUtc = Ten.AddHours(1) };

    private static async Task<int> CountAsync(Setup setup)
        => (await (await setup.Client.GetAsync($"/api/tasks/{setup.TaskId}/blocks")).ReadJsonAsync()).GetProperty("value").GetArrayLength();

    /// <summary>planificar-al-crear-tarea 1.3: el hueco respeta lo propio, salvo el bloque que se mueve, y no ve lo ajeno.</summary>
    [Fact]
    public async Task The_first_slot_skips_own_events_and_ignores_foreign_ones()
    {
        var setup = await SignedInWithTaskAsync();
        var other = await SignedInWithTaskAsync();
        var reserved = await setup.Client.PostAsJsonAsync($"/api/tasks/{setup.TaskId}/blocks", Reservation(setup, Guid.NewGuid()));
        reserved.EnsureSuccessStatusCode();
        var eventId = (await reserved.ReadJsonAsync()).GetProperty("value").GetProperty("eventId").GetGuid();

        async Task<DateTime> StartAsync(HttpClient client, string more = "")
        {
            var response = await client.GetAsync(
                $"/api/plan/slot?minutes=60&from=09:00&to=19:00&weekends=true&timezone=UTC&after={Uri.EscapeDataString(Ten.ToString("O"))}{more}");
            response.EnsureSuccessStatusCode();
            return (await response.ReadJsonAsync()).GetProperty("value").GetProperty("slot").GetProperty("startUtc").GetDateTime().ToUniversalTime();
        }

        Assert.Equal(Ten.AddHours(1), await StartAsync(setup.Client));
        Assert.Equal(Ten, await StartAsync(setup.Client, $"&ignoreEventId={eventId}"));
        Assert.Equal(Ten, await StartAsync(other.Client));
    }

    [Fact]
    public async Task A_block_is_reserved_once_moved_and_removed()
    {
        var setup = await SignedInWithTaskAsync();
        var id = Guid.NewGuid();

        var reserved = await setup.Client.PostAsJsonAsync($"/api/tasks/{setup.TaskId}/blocks", Reservation(setup, id));
        reserved.EnsureSuccessStatusCode();
        var eventId = (await reserved.ReadJsonAsync()).GetProperty("value").GetProperty("eventId").GetGuid();
        (await setup.Client.PostAsJsonAsync($"/api/tasks/{setup.TaskId}/blocks", Reservation(setup, id))).EnsureSuccessStatusCode();
        Assert.Equal(1, await CountAsync(setup));
        var href = Assert.Single(_api.CalDavServer.Resources.Keys, k => k.StartsWith(setup.Href));

        // La vista «Calendario» sabe de qué tarea es.
        using (var scope = _api.Services.CreateScope())
        {
            var reader = new CalendarReader(scope.ServiceProvider.GetRequiredService<SynapDbContext>(), NullLogger<CalendarReader>.Instance);
            var read = Assert.IsType<CalendarReadResult.Ok>(await reader.ListEventsAsync(setup.UserId, Ten.AddHours(-1), Ten.AddHours(2), 10));
            Assert.Equal(new CalendarEventBlock(eventId, setup.TaskId), Assert.Single(read.Events).Block);
        }

        var moved = await setup.Client.PutAsJsonAsync($"/api/calendar/blocks/{eventId}", new { startUtc = Ten.AddHours(6), endUtc = Ten.AddHours(8) });
        moved.EnsureSuccessStatusCode();
        Assert.Equal(Ten.AddHours(6), (await moved.ReadJsonAsync()).GetProperty("value").GetProperty("startUtc").GetDateTime().ToUniversalTime());
        Assert.Contains($"DTSTART:{Ten.AddHours(6):yyyyMMdd'T'HHmmss'Z'}", _api.CalDavServer.Resources[href].Ics);

        (await setup.Client.DeleteAsync($"/api/calendar/blocks/{eventId}")).EnsureSuccessStatusCode();
        Assert.Equal(0, await CountAsync(setup));
        Assert.False(_api.CalDavServer.Resources.ContainsKey(href));
        Assert.False(_api.Logs.Recorded(setup.Title));
    }

    [Fact]
    public async Task Another_user_cannot_see_reserve_move_or_remove()
    {
        var owner = await SignedInWithTaskAsync();
        var other = await SignedInWithTaskAsync();
        var reserved = await owner.Client.PostAsJsonAsync($"/api/tasks/{owner.TaskId}/blocks", Reservation(owner, Guid.NewGuid()));
        var eventId = (await reserved.ReadJsonAsync()).GetProperty("value").GetProperty("eventId").GetGuid();

        foreach (var response in new[]
        {
            await other.Client.GetAsync($"/api/tasks/{owner.TaskId}/blocks"),
            await other.Client.PostAsJsonAsync($"/api/tasks/{owner.TaskId}/blocks", Reservation(other, Guid.NewGuid())),
            await other.Client.PostAsJsonAsync($"/api/tasks/{other.TaskId}/blocks", Reservation(owner, Guid.NewGuid())),
            await other.Client.PutAsJsonAsync($"/api/calendar/blocks/{eventId}", new { startUtc = Ten, endUtc = Ten.AddHours(3) }),
            await other.Client.DeleteAsync($"/api/calendar/blocks/{eventId}"),
        })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(1, await CountAsync(owner));
    }

    [Fact]
    public async Task An_event_that_is_not_a_block_cannot_be_removed()
    {
        var setup = await SignedInWithTaskAsync();
        var href = setup.Href + "reunion.ics";
        const string ics = "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nBEGIN:VEVENT\r\nUID:reunion\r\nDTSTART:20300114T090000Z\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";
        _api.CalDavServer.Resources[href] = ("\"1\"", ics);
        var resource = CalendarEventResource.Create(
            CalendarId.CreateFromDatabase(setup.CalendarId), UserId.CreateFromDatabase(setup.UserId), href, "\"1\"", ics, IcsFields.TryRead(ics)!);
        using (var scope = _api.Services.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<SynapDbContext>();
            context.Add(resource);
            await context.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await setup.Client.DeleteAsync($"/api/calendar/blocks/{resource.Id.Value}")).StatusCode);
        Assert.True(_api.CalDavServer.Resources.ContainsKey(href));
    }
}
