using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Synap.Domain.Capture;
using Synap.Infrastructure.Services.Ai;

namespace Synap.UnitTests.Services.Ai;

/// <summary>captura-por-telegram tarea 1.3: el cliente de capturas nunca lanza y no se fía de lo que llega.</summary>
public class CaptureAiClientTests
{
    private static readonly Guid Element = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static CaptureAiClient CreateClient(FakeHttpMessageHandler handler)
        => new(new HttpClient(handler) { BaseAddress = new Uri("http://ai-service.test") }, NullLogger<CaptureAiClient>.Instance);

    private static Task<CaptureClassifyResult> Classify(FakeHttpMessageHandler handler)
        => CreateClient(handler).ClassifyAsync(
            "llamar al fontanero",
            [new CaptureElementOption(Element, "Casa")],
            new DateTime(2026, 12, 4, 10, 0, 0),
            "Europe/Madrid",
            "gsk_x",
            null);

    [Fact]
    public async Task Classify_maps_a_task_with_element_date_and_reminder()
    {
        var handler = FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, $$$"""
            {"status": "ok", "clasificacion": {"tipo": "tarea", "titulo": "Llamar al fontanero", "etiquetas": ["casa"],
             "elemento_id": "{{{Element}}}", "fecha_limite": "2026-12-11",
             "recordatorio": {"momento_local": "2026-12-05T09:00", "texto": "Llamar al fontanero"} } }
            """);

        var result = await Classify(handler);

        Assert.Equal(CaptureAiStatus.Ok, result.Status);
        var c = Assert.IsType<CaptureClassification>(result.Classification);
        Assert.Equal(CaptureKind.Task, c.Kind);
        Assert.Equal(Element, c.ElementId);
        Assert.Equal(new DateOnly(2026, 12, 11), c.DueDate);
        Assert.Equal(new DateTime(2026, 12, 5, 9, 0, 0), c.Reminder!.LocalMoment);
        Assert.Contains("\"ahora_local\":\"2026-12-04T10:00\"", handler.LastRequestBody);
        Assert.Contains(Element.ToString(), handler.LastRequestBody);
    }

    [Fact]
    public async Task Classify_drops_a_due_date_on_a_note_and_a_malformed_element()
    {
        var handler = FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, """
            {"status": "ok", "clasificacion": {"tipo": "nota", "titulo": "Idea", "etiquetas": [],
             "elemento_id": "no-es-un-guid", "fecha_limite": "2026-12-11", "recordatorio": null}}
            """);

        var c = (await Classify(handler)).Classification!;

        Assert.Equal(CaptureKind.Note, c.Kind);
        Assert.Null(c.ElementId);
        Assert.Null(c.DueDate);
    }

    [Theory]
    [InlineData("""{"status": "invalid_key"}""", CaptureAiStatus.InvalidKey)]
    [InlineData("""{"status": "rate_limited"}""", CaptureAiStatus.RateLimited)]
    [InlineData("""{"status": "ok", "clasificacion": {"tipo": "otra", "titulo": "x"}}""", CaptureAiStatus.Unavailable)]
    [InlineData("""{"status": "raro"}""", CaptureAiStatus.Unavailable)]
    public async Task Classify_maps_failures_without_a_classification(string json, CaptureAiStatus expected)
    {
        var result = await Classify(FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, json));

        Assert.Equal(expected, result.Status);
        Assert.Null(result.Classification);
    }

    [Fact]
    public async Task Classify_never_throws_when_the_service_is_down_or_refuses()
    {
        var down = await Classify(FakeHttpMessageHandler.Throwing(new HttpRequestException("caído")));
        var refused = await Classify(FakeHttpMessageHandler.ReturningJson(HttpStatusCode.Unauthorized, "{}"));

        Assert.Equal(CaptureAiStatus.Unavailable, down.Status);
        Assert.Equal(CaptureAiStatus.Unavailable, refused.Status);
    }

    [Fact]
    public async Task Transcribe_sends_the_audio_in_base64_and_returns_the_text()
    {
        var handler = FakeHttpMessageHandler.ReturningJson(HttpStatusCode.OK, """{"status": "ok", "texto": " pasar la ITV "}""");

        var result = await CreateClient(handler).TranscribeAsync([1, 2, 3], "voz.ogg", "gsk_x");

        Assert.Equal(new CaptureTranscriptionResult(CaptureAiStatus.Ok, "pasar la ITV"), result);
        Assert.Contains("\"audio_base64\":\"AQID\"", handler.LastRequestBody);
    }

    [Fact]
    public async Task Transcribe_never_throws()
    {
        var result = await CreateClient(FakeHttpMessageHandler.Throwing(new TaskCanceledException())).TranscribeAsync([1], "voz.ogg", "k");

        Assert.Equal(CaptureAiStatus.Unavailable, result.Status);
    }
}
