namespace Synap.Domain.Capture;

/// <summary>Qué se crea a partir de una captura de Telegram (captura-por-telegram).</summary>
public enum CaptureKind
{
    Note,
    Task,
    Bookmark,
}

/// <summary>Un elemento no archivado que el clasificador puede elegir, con su ruta legible («Trabajo / Web»).</summary>
public sealed record CaptureElementOption(Guid Id, string Path);

/// <summary>Un aviso que el mensaje pidió expresamente, en la hora local del usuario.</summary>
public sealed record CaptureReminderRequest(DateTime LocalMoment, string Text);

/// <summary>
/// Lo que el modelo decidió para un mensaje, ya validado por el servicio de IA: el elemento es
/// uno de los ofrecidos o null, y las fechas están bien formadas (design.md D1).
/// </summary>
public sealed record CaptureClassification(
    CaptureKind Kind,
    string Title,
    IReadOnlyList<string> Tags,
    Guid? ElementId,
    DateOnly? DueDate,
    CaptureReminderRequest? Reminder);

public enum CaptureAiStatus
{
    Ok,
    InvalidKey,
    RateLimited,
    Unavailable,
}

public sealed record CaptureClassifyResult(CaptureAiStatus Status, CaptureClassification? Classification);

public sealed record CaptureTranscriptionResult(CaptureAiStatus Status, string Text);
