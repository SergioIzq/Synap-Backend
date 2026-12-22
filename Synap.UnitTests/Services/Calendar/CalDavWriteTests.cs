using Synap.Application.Features.Calendar;
using Synap.Domain;
using Synap.Infrastructure.Services.Calendar;
using System.Net;

namespace Synap.UnitTests.Services.Calendar;

/// <summary>bloques-de-tiempo 1.2 y 1.3: el `.ics` de un bloque y las escrituras condicionadas.</summary>
public class CalDavWriteTests
{
    private const string Title = "Cita con el oncólogo; traer análisis, y \"todo\"";
    private static readonly CalendarCredentials.CalDav Credentials = new("sergio", "clave");
    private static readonly Uri Resource = new("https://dav.example.com/sergio/personal/a.ics");
    private static readonly DateTime Start = new(2027, 1, 14, 9, 0, 0, DateTimeKind.Utc);

    private readonly RecordingLogger<CalDavCalendarClient> _log = new();
    private readonly List<(HttpMethod Method, string Url, string Conditions, string? Type, string Body)> _requests = [];

    private CalDavCalendarClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond)
        => new(new HttpClient(new Handler(respond, _requests)), _log);

    private static HttpResponseMessage Status(int status) => new((HttpStatusCode)status) { Content = new StringContent(Title) };

    // ---- .ics ----

    [Fact]
    public void A_new_block_carries_the_title_and_the_hours_and_reads_back()
    {
        var ics = TimeBlockIcs.Create("synap-task-x", Title, Start, Start.AddMinutes(90), Start.AddDays(-1));

        Assert.Equal(new CalendarEventFields("synap-task-x", Title, Start, Start.AddMinutes(90), false, false), IcsFields.TryRead(ics));
        Assert.Contains("DTSTART:20270114T090000Z", ics);
        Assert.DoesNotContain("DESCRIPTION", ics);
        Assert.DoesNotContain("VALARM", ics);
    }

    [Fact]
    public void Moving_only_touches_the_hours_and_the_version_of_the_event()
    {
        const string ics = """
            BEGIN:VCALENDAR
            VERSION:2.0
            BEGIN:VTIMEZONE
            TZID:Europe/Madrid
            BEGIN:STANDARD
            DTSTART:19701025T030000
            TZOFFSETFROM:+0200
            TZOFFSETTO:+0100
            END:STANDARD
            END:VTIMEZONE
            BEGIN:VEVENT
            UID:synap-task-x
            SEQUENCE:4
            DTSTART;TZID=Europe/Madrid;X-LARGO=uno
             dos:20270114T100000
            DURATION:PT1H
            SUMMARY:Un título que sigue
              en otra línea
            X-APPLE-TRAVEL-ADVISORY-BEHAVIOR:AUTOMATIC
            BEGIN:VALARM
            TRIGGER:-PT10M
            DURATION:PT5M
            END:VALARM
            END:VEVENT
            END:VCALENDAR
            """;

        var moved = TimeBlockIcs.Move(ics, Start.AddHours(5), Start.AddHours(7), Start)!;

        var fields = IcsFields.TryRead(moved)!;
        Assert.Equal((Start.AddHours(5), (DateTime?)Start.AddHours(7)), (fields.StartsAtUtc, fields.EndsAtUtc));
        Assert.Contains("SEQUENCE:5\r\n", moved);
        foreach (var kept in new[]
        {
            "DTSTART:19701025T030000\r\n", "SUMMARY:Un título que sigue\r\n  en otra línea\r\n",
            "X-APPLE-TRAVEL-ADVISORY-BEHAVIOR:AUTOMATIC\r\n", "TRIGGER:-PT10M\r\nDURATION:PT5M\r\n",
        })
        {
            Assert.Contains(kept, moved);
        }

        Assert.DoesNotContain("dos:2027", moved);
        Assert.DoesNotContain("DURATION:PT1H", moved);
        Assert.DoesNotContain("SEQUENCE:4", moved);
    }

    [Fact]
    public void A_resource_with_exceptions_is_not_moved()
    {
        const string vevent = "BEGIN:VEVENT\r\nUID:a\r\nDTSTART:20270114T090000Z\r\nEND:VEVENT\r\n";
        Assert.Null(TimeBlockIcs.Move($"BEGIN:VCALENDAR\r\n{vevent}{vevent}END:VCALENDAR\r\n", Start, Start.AddHours(1), Start));
    }

    // ---- PUT y DELETE ----

    [Fact]
    public async Task Every_write_is_conditional()
    {
        var client = Client(_ => Status(204));

        Assert.Equal(CalDavWriteResult.Ok, await client.PutAsync(Resource, Credentials, "ICS", null, CancellationToken.None));
        Assert.Equal(CalDavWriteResult.Ok, await client.PutAsync(Resource, Credentials, "ICS", "\"v1\"", CancellationToken.None));
        Assert.Equal(CalDavWriteResult.Ok, await client.DeleteAsync(Resource, Credentials, "sin-comillas", CancellationToken.None));

        Assert.Equal(
            [
                (HttpMethod.Put, Resource.AbsoluteUri, "If-None-Match: *", "text/calendar", "ICS"),
                (HttpMethod.Put, Resource.AbsoluteUri, "If-Match: \"v1\"", "text/calendar", "ICS"),
                (HttpMethod.Delete, Resource.AbsoluteUri, "If-Match: \"sin-comillas\"", null, ""),
            ],
            _requests);
    }

    [Theory]
    [InlineData(201, nameof(CalDavWriteResult.Ok))]
    [InlineData(401, nameof(CalDavWriteResult.Rejected))]
    [InlineData(403, nameof(CalDavWriteResult.ReadOnly))]
    [InlineData(405, nameof(CalDavWriteResult.ReadOnly))]
    [InlineData(404, nameof(CalDavWriteResult.Gone))]
    [InlineData(410, nameof(CalDavWriteResult.Gone))]
    [InlineData(412, nameof(CalDavWriteResult.Conflict))]
    [InlineData(500, nameof(CalDavWriteResult.Failed))]
    [InlineData(507, nameof(CalDavWriteResult.Failed))]
    public async Task Each_answer_is_told_apart_and_its_body_never_logged(int status, string expected)
    {
        var client = Client(_ => Status(status));

        Assert.Equal(expected, (await client.PutAsync(Resource, Credentials, Title, "\"v1\"", CancellationToken.None)).ToString());
        Assert.Equal(expected, (await client.DeleteAsync(Resource, Credentials, "\"v1\"", CancellationToken.None)).ToString());
        Assert.False(_log.Mentions("oncólogo"));
    }

    [Fact]
    public async Task No_answer_is_a_failure()
    {
        Assert.Equal(CalDavWriteResult.Failed, await Client(_ => throw new HttpRequestException("sin red"))
            .PutAsync(Resource, Credentials, "ICS", null, CancellationToken.None));
        Assert.Equal(CalDavWriteResult.Failed, await Client(_ => throw new TaskCanceledException())
            .DeleteAsync(Resource, Credentials, "\"v1\"", CancellationToken.None));
    }

    /// <summary>Ni la contraseña ni el evento salen a otro servidor.</summary>
    [Theory]
    [InlineData("https://otro.example.net/a.ics")]
    [InlineData("http://dav.example.com/a.ics")]
    public async Task A_redirect_to_another_host_or_without_https_is_not_followed(string location)
    {
        var client = Client(_ => new HttpResponseMessage(HttpStatusCode.TemporaryRedirect) { Headers = { Location = new Uri(location) } });

        Assert.Equal(CalDavWriteResult.Failed, await client.PutAsync(Resource, Credentials, "ICS", null, CancellationToken.None));
        Assert.Single(_requests);
    }

    private sealed class Handler(
        Func<HttpRequestMessage, HttpResponseMessage> respond, List<(HttpMethod, string, string, string?, string)> requests) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var conditions = string.Join(", ", request.Headers.Where(h => h.Key.StartsWith("If-")).Select(h => $"{h.Key}: {string.Join(",", h.Value)}"));
            requests.Add((request.Method, request.RequestUri!.AbsoluteUri, conditions, request.Content?.Headers.ContentType?.MediaType,
                request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            return respond(request);
        }
    }
}
