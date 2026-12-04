using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Domain.Capture;

/// <summary>
/// Lo que se creó a partir de un mensaje al bot de Telegram (captura-por-telegram design.md D3).
/// Sirve para dos cosas: que un reintento de Telegram con el mismo mensaje no cree nada otra vez
/// (índice único por chat y mensaje), y que los botones de la respuesta sepan sobre qué actuar.
/// El id es un número corto para que quepa en los 64 bytes de los datos de un botón.
/// </summary>
public sealed class TelegramCapture
{
    private TelegramCapture()
    {
    }

    public TelegramCapture(UserId userId, string chatId, long updateMessageId, CaptureKind kind, Guid targetId, Guid? reminderId, DateTime nowUtc)
    {
        UserId = userId;
        ChatId = chatId;
        UpdateMessageId = updateMessageId;
        Kind = kind;
        TargetId = targetId;
        ReminderId = reminderId;
        CreatedAt = nowUtc;
    }

    public long Id { get; private set; }
    public UserId UserId { get; private set; }

    /// <summary>El chat del que llegó el mensaje; los botones solo valen desde el chat vinculado al dueño.</summary>
    public string ChatId { get; private set; } = null!;

    /// <summary>El message_id del mensaje del usuario en Telegram: junto al chat, identifica el reintento.</summary>
    public long UpdateMessageId { get; private set; }

    public CaptureKind Kind { get; private set; }

    /// <summary>El id de la nota (o marcador) o de la tarea creada.</summary>
    public Guid TargetId { get; private set; }

    /// <summary>El recordatorio creado con la captura, si el mensaje lo pidió.</summary>
    public Guid? ReminderId { get; private set; }

    public bool Undone { get; private set; }
    public DateTime CreatedAt { get; private set; }

    /// <summary>Tras convertir una nota en tarea o al revés: la captura apunta a lo nuevo.</summary>
    public void Retarget(CaptureKind kind, Guid targetId)
    {
        Kind = kind;
        TargetId = targetId;
    }

    public void MarkUndone() => Undone = true;
}
