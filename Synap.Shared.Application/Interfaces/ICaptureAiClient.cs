using Synap.Domain.Capture;

namespace Synap.Shared.Application.Interfaces;

/// <summary>
/// Clasificación y transcripción de capturas de Telegram en el servicio de IA, con la clave Groq
/// del usuario (captura-por-telegram design.md D1 y D5). Nunca lanza: un servicio inalcanzable es
/// <see cref="CaptureAiStatus.Unavailable"/>.
/// </summary>
public interface ICaptureAiClient
{
    Task<CaptureClassifyResult> ClassifyAsync(
        string text,
        IReadOnlyList<CaptureElementOption> elements,
        DateTime localNow,
        string timezone,
        string groqApiKey,
        string? groqModel,
        CancellationToken cancellationToken = default);

    Task<CaptureTranscriptionResult> TranscribeAsync(
        byte[] audio,
        string fileName,
        string groqApiKey,
        CancellationToken cancellationToken = default);
}
