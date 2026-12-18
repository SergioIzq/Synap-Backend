using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Application.Features.Notes;
using Synap.Application.Features.Reminders.Commands;
using Synap.Application.Features.Tasks;
using Synap.Application.Features.Users;
using Synap.Domain;
using Synap.Domain.Capture;
using Synap.Shared.Application.BackgroundJobs;
using Synap.Shared.Application.Interfaces;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Application.Features.Capture;

/// <summary>
/// Convierte un mensaje del chat vinculado en una tarea, una nota o un marcador, y atiende los
/// botones de la respuesta (specs/captura-telegram, design.md D1-D7). Trabaja directamente con el
/// dominio porque aquí no hay usuario autenticado: el chat vinculado es lo que identifica al dueño,
/// y lo hace con las mismas reglas que los comandos de la web.
/// </summary>
public sealed class TelegramCaptureService
{
    /// <summary>specs/captura-telegram «Mensajes de voz».</summary>
    public const int MaxVoiceSeconds = 5 * 60;

    /// <summary>Elementos que se ofrecen para elegir (design.md D4).</summary>
    public const int PickerSize = 8;

    /// <summary>Elementos que se envían al clasificador, los más recientes (design.md Risks): acota los tokens por captura.</summary>
    public const int ClassifierElements = 40;

    private readonly ITelegramCaptureRepository _captures;
    private readonly INoteWriteRepository _notes;
    private readonly ITagWriteRepository _tags;
    private readonly IWorkTaskWriteRepository _tasks;
    private readonly IAreaReadRepository _areas;
    private readonly IReminderWriteRepository _reminders;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IBackgroundJobQueue _backgroundJobQueue;
    private readonly ICaptureAiClient _ai;
    private readonly ISecretProtector _secretProtector;
    private readonly ITelegramSender _telegram;
    private readonly AppOptions _app;
    private readonly ILogger<TelegramCaptureService> _logger;

    public TelegramCaptureService(
        ITelegramCaptureRepository captures,
        INoteWriteRepository notes,
        ITagWriteRepository tags,
        IWorkTaskWriteRepository tasks,
        IAreaReadRepository areas,
        IReminderWriteRepository reminders,
        IUnitOfWork unitOfWork,
        IBackgroundJobQueue backgroundJobQueue,
        ICaptureAiClient ai,
        ISecretProtector secretProtector,
        ITelegramSender telegram,
        IOptions<AppOptions> app,
        ILogger<TelegramCaptureService> logger)
    {
        _captures = captures;
        _notes = notes;
        _tags = tags;
        _tasks = tasks;
        _areas = areas;
        _reminders = reminders;
        _unitOfWork = unitOfWork;
        _backgroundJobQueue = backgroundJobQueue;
        _ai = ai;
        _secretProtector = secretProtector;
        _telegram = telegram;
        _app = app.Value;
        _logger = logger;
    }

    // ---- Mensajes ----

    public async Task HandleMessageAsync(User owner, TelegramIncomingMessage message, CancellationToken cancellationToken)
    {
        // Telegram reintenta lo que no se contestó a tiempo: el mismo mensaje no crea nada dos veces (D3).
        if (message.MessageId != 0 && await _captures.ExistsAsync(message.ChatId, message.MessageId, cancellationToken))
        {
            return;
        }

        if (message.Unsupported)
        {
            await ReplyAsync(message.ChatId, CaptureMessage.UnsupportedMessage, cancellationToken);
            return;
        }

        var key = GroqKey(owner);
        string text;
        string? transcript = null;
        if (message.Voice is { } voice)
        {
            var transcribed = await TranscribeAsync(owner, key, voice, message.ChatId, cancellationToken);
            if (transcribed is null)
            {
                return;
            }

            text = transcript = transcribed;
        }
        else
        {
            text = message.Text?.Trim() ?? "";
        }

        if (text.Length == 0)
        {
            return;
        }

        await CaptureTextAsync(owner, key, message, text, transcript, cancellationToken);
    }

    /// <summary>La transcripción, o null cuando ya se ha contestado por qué no hay (sin clave, largo, fallo).</summary>
    private async Task<string?> TranscribeAsync(User owner, string? key, TelegramVoice voice, string chatId, CancellationToken cancellationToken)
    {
        if (key is null)
        {
            await ReplyAsync(chatId, CaptureMessage.VoiceNeedsKeyMessage, cancellationToken);
            return null;
        }

        if (voice.DurationSeconds > MaxVoiceSeconds)
        {
            await ReplyAsync(chatId, CaptureMessage.VoiceTooLongMessage, cancellationToken);
            return null;
        }

        var audio = await _telegram.DownloadFileAsync(voice.FileId, cancellationToken);
        var result = audio is null
            ? new CaptureTranscriptionResult(CaptureAiStatus.Unavailable, "")
            : await _ai.TranscribeAsync(audio, "voz.ogg", key, cancellationToken);

        if (result.Status != CaptureAiStatus.Ok || string.IsNullOrWhiteSpace(result.Text))
        {
            _logger.LogWarning(
                "No se pudo transcribir un audio del usuario {UserId}: {Reason}",
                owner.Id.Value, audio is null ? "descarga fallida" : result.Status.ToString());
            await ReplyAsync(chatId, CaptureMessage.VoiceFailedMessage, cancellationToken);
            return null;
        }

        return result.Text.Trim();
    }

    private async Task CaptureTextAsync(
        User owner, string? key, TelegramIncomingMessage message, string text, string? transcript, CancellationToken cancellationToken)
    {
        var userId = owner.Id.Value;
        var now = DateTime.UtcNow;
        var notices = new List<string>();

        CaptureKind kind;
        Guid targetId;
        NoteId? noteId = null;
        WorkTaskId? taskId = null;
        CaptureClassification? classification = null;

        if (transcript is null && NoteTypeInference.Infer(text) == NoteType.Bookmark)
        {
            // Solo un enlace: marcador sin consultar al modelo (D2).
            var note = await CreateNoteAsync(userId, NoteType.Bookmark, null, text, [], null, cancellationToken);
            (kind, targetId, noteId) = (CaptureKind.Bookmark, note.Id.Value, note.Id);
        }
        else
        {
            if (key is null)
            {
                notices.Add(CaptureMessage.NoKeyNotice);
            }
            else
            {
                var elements = await ElementsAsync(userId, ClassifierElements, cancellationToken);
                var localNow = UserClock.ToLocal(now, owner.Timezone);
                var result = await _ai.ClassifyAsync(
                    text, elements, localNow, owner.Timezone ?? "UTC", key, owner.GroqModel, cancellationToken);
                if (result.Status == CaptureAiStatus.Ok)
                {
                    classification = result.Classification;
                }
                else
                {
                    _logger.LogWarning("No se pudo clasificar una captura del usuario {UserId}: {Status}", userId, result.Status);
                    notices.Add(CaptureMessage.ProviderNotice);
                }
            }

            if (classification is { Kind: CaptureKind.Task, ElementId: { } areaId }
                && await TaskAreaAsync(userId, areaId, cancellationToken) is { } writableArea)
            {
                var task = WorkTask.Create(writableArea, classification.Title, Description(text, classification.Title), null, null, classification.DueDate);
                if (task.IsSuccess)
                {
                    task.Value.PutInInbox(InboxOrigin.Telegram);
                    await _tasks.CreateAsync(task.Value, cancellationToken);
                    await _unitOfWork.SaveChangesAsync(cancellationToken);
                    (kind, targetId, taskId) = (CaptureKind.Task, task.Value.Id.Value, task.Value.Id);
                }
                else
                {
                    var note = await CreateNoteAsync(userId, NoteType.Text, classification.Title, text, classification.Tags, null, cancellationToken);
                    (kind, targetId, noteId) = (CaptureKind.Note, note.Id.Value, note.Id);
                }
            }
            else
            {
                if (classification is { Kind: CaptureKind.Task })
                {
                    notices.Add(CaptureMessage.TaskWithoutElementNotice);
                }

                var area = classification is { Kind: CaptureKind.Note, ElementId: { } noteArea }
                    && await TaskAreaAsync(userId, noteArea, cancellationToken) is { } valid ? valid : (AreaId?)null;
                var note = await CreateNoteAsync(
                    userId, NoteType.Text, classification?.Title, text, classification?.Tags ?? [], area, cancellationToken);
                (kind, targetId, noteId) = (CaptureKind.Note, note.Id.Value, note.Id);
            }
        }

        Reminder? reminder = null;
        if (classification?.Reminder is { } requested)
        {
            var dueUtc = UserClock.ToUtc(requested.LocalMoment, owner.Timezone);
            var created = Reminder.Create(owner.Id, requested.Text, dueUtc, now, noteId, null, taskId);
            if (created.IsSuccess)
            {
                reminder = created.Value;
                await _reminders.CreateAsync(reminder, cancellationToken);
            }
            else if (created.Error == Reminder.DueInThePast)
            {
                notices.Add(CaptureMessage.ReminderPastNotice);
            }
        }

        var capture = new TelegramCapture(owner.Id, message.ChatId, message.MessageId, kind, targetId, reminder?.Id.Value, now);
        await _captures.AddAsync(capture, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var view = await ViewAsync(owner, capture, cancellationToken) ?? throw new InvalidOperationException("Captura recién creada sin destino.");
        var text2 = CaptureMessage.Text(view with { Transcript = transcript, Notices = notices });
        if (!await _telegram.SendAsync(new TelegramMessage(message.ChatId, text2, CaptureMessage.Buttons(capture.Id, kind)), cancellationToken))
        {
            _logger.LogWarning("La captura {CaptureId} se creó pero no se pudo contestar en Telegram", capture.Id);
        }
    }

    // ---- Botones ----

    public async Task HandleCallbackAsync(User owner, TelegramCallback callback, CaptureCallback parsed, CancellationToken cancellationToken)
    {
        var userId = owner.Id.Value;
        var capture = await _captures.GetOwnedAsync(parsed.CaptureId, userId, cancellationToken);
        if (capture is null || capture.Undone || !await TargetExistsAsync(capture, userId, cancellationToken))
        {
            await _telegram.AnswerCallbackAsync(callback.CallbackId, CaptureMessage.GoneToast, cancellationToken);
            return;
        }

        switch (parsed.Action)
        {
            case CaptureAction.ToTask when capture.Kind == CaptureKind.Note:
                await ShowPickerAsync(owner, callback, capture, CaptureAction.ToTaskIn, offerNoElement: false, cancellationToken);
                return;
            case CaptureAction.ChooseElement:
                await ShowPickerAsync(owner, callback, capture, CaptureAction.MoveTo, offerNoElement: capture.Kind != CaptureKind.Task, cancellationToken);
                return;
            case CaptureAction.ToTaskIn when capture.Kind == CaptureKind.Note && parsed.AreaId is { } area:
                await NoteToTaskAsync(userId, capture, area, cancellationToken);
                break;
            case CaptureAction.ToNote when capture.Kind == CaptureKind.Task:
                await TaskToNoteAsync(owner, capture, cancellationToken);
                break;
            case CaptureAction.MoveTo when parsed.AreaId is { } area:
                await MoveAsync(userId, capture, area, cancellationToken);
                break;
            case CaptureAction.NoElement when capture.Kind != CaptureKind.Task:
                var note = await _notes.GetOwnedByUserAsync(capture.TargetId, userId, cancellationToken);
                note!.SetArea(null);
                break;
            case CaptureAction.Undo:
                await UndoAsync(userId, capture, cancellationToken);
                await _unitOfWork.SaveChangesAsync(cancellationToken);
                await _telegram.AnswerCallbackAsync(callback.CallbackId, cancellationToken: cancellationToken);
                await _telegram.EditAsync(callback.ChatId, callback.MessageId, CaptureMessage.UndoneText, cancellationToken);
                return;
            case CaptureAction.Back:
                break;
            default:
                // Un botón que no encaja con el estado actual (p. ej. «Es una tarea» en algo que ya es tarea).
                await _telegram.AnswerCallbackAsync(callback.CallbackId, cancellationToken: cancellationToken);
                return;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await _telegram.AnswerCallbackAsync(callback.CallbackId, cancellationToken: cancellationToken);
        await RefreshAsync(owner, callback, capture, cancellationToken);
    }

    private async Task ShowPickerAsync(
        User owner, TelegramCallback callback, TelegramCapture capture, CaptureAction action, bool offerNoElement, CancellationToken cancellationToken)
    {
        var elements = await ElementsAsync(owner.Id.Value, PickerSize, cancellationToken);
        var view = await ViewAsync(owner, capture, cancellationToken);
        await _telegram.AnswerCallbackAsync(callback.CallbackId, cancellationToken: cancellationToken);
        await _telegram.EditAsync(
            callback.ChatId, callback.MessageId, CaptureMessage.Text(view!),
            CaptureMessage.ElementPicker(capture.Id, action, elements, offerNoElement), cancellationToken);
    }

    private async Task RefreshAsync(User owner, TelegramCallback callback, TelegramCapture capture, CancellationToken cancellationToken)
    {
        var view = await ViewAsync(owner, capture, cancellationToken);
        if (view is null)
        {
            return;
        }

        if (!await _telegram.EditAsync(callback.ChatId, callback.MessageId, CaptureMessage.Text(view), CaptureMessage.Buttons(capture.Id, capture.Kind), cancellationToken))
        {
            _logger.LogWarning("La captura {CaptureId} cambió pero su mensaje no se pudo actualizar", capture.Id);
        }
    }

    private async Task NoteToTaskAsync(Guid userId, TelegramCapture capture, Guid areaId, CancellationToken cancellationToken)
    {
        var area = await TaskAreaAsync(userId, areaId, cancellationToken);
        var note = await _notes.GetOwnedByUserAsync(capture.TargetId, userId, cancellationToken);
        if (area is null || note is null)
        {
            return;
        }

        var task = NoteToTaskConversion.Build(note, area.Value);
        if (task.IsFailure)
        {
            return;
        }

        // Lo convertido desde el bot sigue en la bandeja si la nota lo estaba (specs/captura-telegram).
        if (note.InboxOrigin is { } origin)
        {
            task.Value.PutInInbox(origin);
        }

        await _tasks.CreateAsync(task.Value, cancellationToken);
        await RelinkReminderAsync(userId, capture, null, task.Value.Id, cancellationToken);
        _notes.Delete(note);
        capture.Retarget(CaptureKind.Task, task.Value.Id.Value);
    }

    private async Task TaskToNoteAsync(User owner, TelegramCapture capture, CancellationToken cancellationToken)
    {
        var userId = owner.Id.Value;
        var task = await _tasks.GetOwnedAsync(capture.TargetId, userId, cancellationToken);
        if (task is null)
        {
            return;
        }

        var content = string.IsNullOrWhiteSpace(task.Description) ? task.Title : task.Description;
        var note = await CreateNoteAsync(userId, NoteType.Text, task.Title, content, [], task.AreaId, cancellationToken, task.InboxOrigin);
        await RelinkReminderAsync(userId, capture, note.Id, null, cancellationToken);
        _tasks.Delete(task);
        capture.Retarget(CaptureKind.Note, note.Id.Value);
    }

    private async Task MoveAsync(Guid userId, TelegramCapture capture, Guid areaId, CancellationToken cancellationToken)
    {
        if (await TaskAreaAsync(userId, areaId, cancellationToken) is not { } area)
        {
            return;
        }

        if (capture.Kind == CaptureKind.Task)
        {
            var task = await _tasks.GetOwnedAsync(capture.TargetId, userId, cancellationToken);
            task?.MoveTo(area, DateTime.UtcNow);
        }
        else
        {
            var note = await _notes.GetOwnedByUserAsync(capture.TargetId, userId, cancellationToken);
            note?.SetArea(area);
        }
    }

    private async Task UndoAsync(Guid userId, TelegramCapture capture, CancellationToken cancellationToken)
    {
        if (capture.ReminderId is { } reminderId && await _reminders.GetOwnedByUserAsync(reminderId, userId, cancellationToken) is { } reminder)
        {
            _reminders.Delete(reminder);
        }

        if (capture.Kind == CaptureKind.Task)
        {
            if (await _tasks.GetOwnedAsync(capture.TargetId, userId, cancellationToken) is { } task)
            {
                _tasks.Delete(task);
            }
        }
        else if (await _notes.GetOwnedByUserAsync(capture.TargetId, userId, cancellationToken) is { } note)
        {
            _notes.Delete(note);
        }

        capture.MarkUndone();
    }

    private async Task RelinkReminderAsync(Guid userId, TelegramCapture capture, NoteId? noteId, WorkTaskId? taskId, CancellationToken cancellationToken)
    {
        if (capture.ReminderId is { } reminderId && await _reminders.GetOwnedByUserAsync(reminderId, userId, cancellationToken) is { } reminder)
        {
            reminder.Relink(noteId, taskId);
        }
    }

    // ---- Apoyo ----

    private async Task<bool> TargetExistsAsync(TelegramCapture capture, Guid userId, CancellationToken cancellationToken)
        => capture.Kind == CaptureKind.Task
            ? await _tasks.GetOwnedAsync(capture.TargetId, userId, cancellationToken) is not null
            : await _notes.GetOwnedByUserAsync(capture.TargetId, userId, cancellationToken) is not null;

    /// <summary>El estado actual de lo creado; null si ya no existe.</summary>
    private async Task<CaptureView?> ViewAsync(User owner, TelegramCapture capture, CancellationToken cancellationToken)
    {
        var userId = owner.Id.Value;
        var baseUrl = _app.PublicBaseUrl.TrimEnd('/');
        DateTime? reminderLocal = null;
        if (capture.ReminderId is { } reminderId
            && await _reminders.GetOwnedByUserAsync(reminderId, userId, cancellationToken) is { IsPending: true } reminder)
        {
            reminderLocal = UserClock.ToLocal(reminder.DueAt, owner.Timezone);
        }

        if (capture.Kind == CaptureKind.Task)
        {
            var task = await _tasks.GetOwnedAsync(capture.TargetId, userId, cancellationToken);
            if (task is null)
            {
                return null;
            }

            var path = (await _areas.LineageAsync(userId, task.AreaId.Value, cancellationToken))?.Display;
            return new CaptureView(CaptureKind.Task, task.Title, path, task.DueDate, reminderLocal, [], $"{baseUrl}/app/tareas/{task.Id.Value}");
        }

        var note = await _notes.GetOwnedByUserAsync(capture.TargetId, userId, cancellationToken);
        if (note is null)
        {
            return null;
        }

        var notePath = note.AreaId is { } areaId ? (await _areas.LineageAsync(userId, areaId.Value, cancellationToken))?.Display : null;
        return new CaptureView(
            capture.Kind,
            Shorten(note.Title ?? note.Content, 120),
            notePath,
            null,
            reminderLocal,
            note.Tags.Select(t => t.Name).ToList(),
            $"{baseUrl}/app/notes/{note.Id.Value}");
    }

    private async Task<Note> CreateNoteAsync(
        Guid userId, NoteType type, string? title, string content, IReadOnlyList<string> tagNames, AreaId? areaId, CancellationToken cancellationToken,
        InboxOrigin? inboxOrigin = InboxOrigin.Telegram)
    {
        // Etiquetas que no pasan la validación de la web se descartan en vez de perder la captura.
        var normalized = TagAssignment.Normalize(tagNames);
        var tags = new List<Tag>();
        foreach (var name in normalized.IsSuccess ? normalized.Value : [])
        {
            tags.Add(await TagAssignment.GetOrCreateAsync(_tags, userId, name, cancellationToken));
        }

        return await NoteCreationSupport.CreateAndPersistAsync(
            _notes, _unitOfWork, _backgroundJobQueue, userId, type, string.IsNullOrWhiteSpace(title) ? null : title.Trim(), content, cancellationToken, tags, null, areaId, inboxOrigin);
    }

    /// <summary>Un elemento del usuario no archivado, o null (specs/tareas «Una tarea pertenece a un elemento»).</summary>
    private async Task<AreaId?> TaskAreaAsync(Guid userId, Guid areaId, CancellationToken cancellationToken)
    {
        var lineage = await _areas.LineageAsync(userId, areaId, cancellationToken);
        return lineage is { Archived: false } ? AreaId.CreateFromDatabase(areaId) : null;
    }

    /// <summary>Los elementos no archivados con su ruta, los de actividad más reciente primero (D4).</summary>
    private async Task<IReadOnlyList<CaptureElementOption>> ElementsAsync(Guid userId, int limit, CancellationToken cancellationToken)
    {
        var nodes = await _areas.TreeAsync(userId, cancellationToken);
        if (nodes.Count == 0)
        {
            return [];
        }

        var byId = nodes.ToDictionary(n => n.Id);
        string PathOf(AreaNode node)
        {
            var names = new List<string>();
            for (AreaNode? current = node; current is not null; current = current.ParentId is { } p && byId.TryGetValue(p, out var parent) ? parent : null)
            {
                names.Insert(0, current.Name);
            }

            return string.Join(" › ", names);
        }

        var activity = await _captures.LastActivityByAreaAsync(userId, cancellationToken);
        return nodes
            .Select(n => new CaptureElementOption(n.Id, PathOf(n)))
            .OrderByDescending(o => activity.TryGetValue(o.Id, out var at) ? at : DateTime.MinValue)
            .ThenBy(o => o.Path, StringComparer.CurrentCultureIgnoreCase)
            .Take(limit)
            .ToList();
    }

    private string? GroqKey(User owner)
        => owner.HasGroqApiKey && _secretProtector.TryUnprotect(owner.GroqApiKeyEncrypted!, out var key) ? key : null;

    private static string? Description(string text, string title) => NoteToTaskConversion.Description(text, title);

    private static string Shorten(string text, int max) => NoteToTaskConversion.Shorten(text, max);

    private Task<bool> ReplyAsync(string chatId, string text, CancellationToken cancellationToken)
        => _telegram.SendAsync(new TelegramMessage(chatId, text), cancellationToken);
}
