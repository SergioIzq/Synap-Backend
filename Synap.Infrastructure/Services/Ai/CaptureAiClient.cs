using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Synap.Domain.Capture;
using Synap.Shared.Application.Interfaces;

namespace Synap.Infrastructure.Services.Ai;

/// <summary>
/// Cliente de /internal/capture/* del servicio de IA (captura-por-telegram design.md D1 y D5).
/// Como <see cref="AiServiceClient"/>, cualquier fallo de red o respuesta inesperada se convierte
/// en <see cref="CaptureAiStatus.Unavailable"/>; nunca se registra el contenido ni la clave.
/// </summary>
public sealed class CaptureAiClient : ICaptureAiClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<CaptureAiClient> _logger;

    public CaptureAiClient(HttpClient httpClient, ILogger<CaptureAiClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<CaptureClassifyResult> ClassifyAsync(
        string text,
        IReadOnlyList<CaptureElementOption> elements,
        DateTime localNow,
        string timezone,
        string groqApiKey,
        string? groqModel,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var request = new ClassifyRequest(
                text,
                elements.Select(e => new ElementRequest(e.Id.ToString(), e.Path)).ToList(),
                localNow.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture),
                timezone,
                groqApiKey,
                groqModel);

            using var response = await _httpClient.PostAsJsonAsync("/internal/capture/classify", request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("El servicio de IA rechazó la clasificación de una captura con {Status}", (int)response.StatusCode);
                return new CaptureClassifyResult(CaptureAiStatus.Unavailable, null);
            }

            var result = await response.Content.ReadFromJsonAsync<ClassifyResponse>(cancellationToken)
                ?? throw new InvalidOperationException("Respuesta vacía del servicio de IA.");

            var status = ParseStatus(result.Status);
            if (status != CaptureAiStatus.Ok)
            {
                return new CaptureClassifyResult(status, null);
            }

            var classification = Map(result.Clasificacion);
            return classification is null
                ? new CaptureClassifyResult(CaptureAiStatus.Unavailable, null)
                : new CaptureClassifyResult(CaptureAiStatus.Ok, classification);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            _logger.LogWarning("No se pudo clasificar una captura en el servicio de IA ({Exception})", ex.GetType().Name);
            return new CaptureClassifyResult(CaptureAiStatus.Unavailable, null);
        }
    }

    public async Task<CaptureTranscriptionResult> TranscribeAsync(
        byte[] audio,
        string fileName,
        string groqApiKey,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.PostAsJsonAsync(
                "/internal/capture/transcribe",
                new TranscribeRequest(Convert.ToBase64String(audio), fileName, groqApiKey),
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("El servicio de IA rechazó la transcripción de un audio con {Status}", (int)response.StatusCode);
                return new CaptureTranscriptionResult(CaptureAiStatus.Unavailable, "");
            }

            var result = await response.Content.ReadFromJsonAsync<TranscribeResponse>(cancellationToken)
                ?? throw new InvalidOperationException("Respuesta vacía del servicio de IA.");
            var status = ParseStatus(result.Status);
            return new CaptureTranscriptionResult(status, status == CaptureAiStatus.Ok ? (result.Texto ?? "").Trim() : "");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            _logger.LogWarning("No se pudo transcribir un audio en el servicio de IA ({Exception})", ex.GetType().Name);
            return new CaptureTranscriptionResult(CaptureAiStatus.Unavailable, "");
        }
    }

    private static CaptureAiStatus ParseStatus(string? status) => status switch
    {
        "ok" => CaptureAiStatus.Ok,
        "invalid_key" => CaptureAiStatus.InvalidKey,
        "rate_limited" => CaptureAiStatus.RateLimited,
        _ => CaptureAiStatus.Unavailable,
    };

    /// <summary>Segunda barrera tras la del servicio: lo que no encaja se descarta, no se confía.</summary>
    internal static CaptureClassification? Map(ClasificacionResponse? c)
    {
        if (c is null || string.IsNullOrWhiteSpace(c.Titulo))
        {
            return null;
        }

        var kind = c.Tipo switch
        {
            "tarea" => CaptureKind.Task,
            "nota" => CaptureKind.Note,
            _ => (CaptureKind?)null,
        };
        if (kind is null)
        {
            return null;
        }

        Guid? elementId = Guid.TryParse(c.ElementoId, out var id) ? id : null;
        DateOnly? due = DateOnly.TryParseExact(c.FechaLimite, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

        CaptureReminderRequest? reminder = null;
        if (c.Recordatorio is { } r
            && !string.IsNullOrWhiteSpace(r.Texto)
            && DateTime.TryParseExact(r.MomentoLocal, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment))
        {
            reminder = new CaptureReminderRequest(DateTime.SpecifyKind(moment, DateTimeKind.Unspecified), r.Texto.Trim());
        }

        return new CaptureClassification(
            kind.Value,
            c.Titulo.Trim(),
            c.Etiquetas?.Where(t => !string.IsNullOrWhiteSpace(t)).ToList() ?? [],
            elementId,
            kind == CaptureKind.Task ? due : null,
            reminder);
    }

    private sealed record ElementRequest(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("ruta")] string Ruta);

    private sealed record ClassifyRequest(
        [property: JsonPropertyName("texto")] string Texto,
        [property: JsonPropertyName("elementos")] List<ElementRequest> Elementos,
        [property: JsonPropertyName("ahora_local")] string AhoraLocal,
        [property: JsonPropertyName("zona_horaria")] string ZonaHoraria,
        [property: JsonPropertyName("groq_api_key")] string GroqApiKey,
        [property: JsonPropertyName("groq_model")] string? GroqModel);

    private sealed record ClassifyResponse(
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("clasificacion")] ClasificacionResponse? Clasificacion);

    internal sealed record ClasificacionResponse(
        [property: JsonPropertyName("tipo")] string? Tipo,
        [property: JsonPropertyName("titulo")] string? Titulo,
        [property: JsonPropertyName("etiquetas")] List<string>? Etiquetas,
        [property: JsonPropertyName("elemento_id")] string? ElementoId,
        [property: JsonPropertyName("fecha_limite")] string? FechaLimite,
        [property: JsonPropertyName("recordatorio")] RecordatorioResponse? Recordatorio);

    internal sealed record RecordatorioResponse(
        [property: JsonPropertyName("momento_local")] string? MomentoLocal,
        [property: JsonPropertyName("texto")] string? Texto);

    private sealed record TranscribeRequest(
        [property: JsonPropertyName("audio_base64")] string AudioBase64,
        [property: JsonPropertyName("nombre_fichero")] string NombreFichero,
        [property: JsonPropertyName("groq_api_key")] string GroqApiKey);

    private sealed record TranscribeResponse(
        [property: JsonPropertyName("status")] string? Status,
        [property: JsonPropertyName("texto")] string? Texto);
}
