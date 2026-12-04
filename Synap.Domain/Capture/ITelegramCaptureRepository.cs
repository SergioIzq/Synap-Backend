namespace Synap.Domain.Capture;

public interface ITelegramCaptureRepository
{
    /// <summary>Si ya hay una captura de ese mensaje de ese chat: Telegram reintenta lo que no se contestó a tiempo.</summary>
    Task<bool> ExistsAsync(string chatId, long updateMessageId, CancellationToken cancellationToken = default);

    Task AddAsync(TelegramCapture capture, CancellationToken cancellationToken = default);

    /// <summary>Con seguimiento; null si no existe o es de otro usuario, sin distinguir.</summary>
    Task<TelegramCapture?> GetOwnedAsync(long id, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// El último momento en que se creó o modificó una nota o una tarea en cada elemento del
    /// usuario, para ofrecer primero los elementos más usados (design.md D4).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, DateTime>> LastActivityByAreaAsync(Guid userId, CancellationToken cancellationToken = default);
}
