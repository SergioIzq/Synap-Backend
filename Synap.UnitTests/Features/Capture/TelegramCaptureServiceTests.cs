using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Synap.Application.Features.Capture;
using Synap.Application.Features.Reminders.Commands;
using Synap.Application.Features.Users;
using Synap.Domain;
using Synap.Domain.Capture;
using Synap.Shared.Application.Interfaces;
using Synap.Shared.Domain.ValueObjects;
using Synap.Shared.Domain.ValueObjects.Ids;
using Synap.UnitTests.Features.Assistant;
using Synap.UnitTests.Features.Reminders;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Capture;

/// <summary>captura-por-telegram tareas 1.6 a 1.8 (specs/captura-telegram).</summary>
public class TelegramCaptureServiceTests
{
    private const string ChatId = "555";
    private static readonly Guid Casa = Guid.NewGuid();
    private static readonly Guid Trabajo = Guid.NewGuid();

    private readonly FakeCaptureRepository _captures = new();
    private readonly FakeNoteRepository _notes = new();
    private readonly FakeTaskRepository _tasks = new();
    private readonly FakeAreas _areas = new();
    private readonly FakeReminderRepository _reminders = new();
    private readonly FakeCaptureAi _ai = new();
    private readonly FakeTelegram _telegram = new();
    private readonly User _owner;

    public TelegramCaptureServiceTests()
    {
        _owner = User.Create(Email.CreateFromDatabase("user@example.com"), PasswordHash.CreateFromDatabase("hash"));
        _owner.SetGroqApiKey("enc(gsk_x)", "gsk_");
        _owner.SetTimezone("Europe/Madrid");
        _owner.CompleteTelegramLink(ChatId);
        _areas.Add(Casa, "Casa");
        _areas.Add(Trabajo, "Trabajo");
    }

    private TelegramCaptureService Service() => new(
        _captures, _notes, new FakeTagRepository(), _tasks, _areas, _reminders, new FakeUnitOfWork(), new NoopJobQueue(),
        _ai, new FakeSecretProtector(), _telegram, Options.Create(new AppOptions { PublicBaseUrl = "https://synap.test" }),
        NullLogger<TelegramCaptureService>.Instance);

    private Task SendAsync(string? text = null, long messageId = 1, TelegramVoice? voice = null, bool unsupported = false)
        => Service().HandleMessageAsync(_owner, new TelegramIncomingMessage(ChatId, text, messageId, voice, unsupported), CancellationToken.None);

    private Task PressAsync(string data)
        => Service().HandleCallbackAsync(_owner, new TelegramCallback("cb", ChatId, 77, data), CaptureMessage.Parse(data)!, CancellationToken.None);

    private static CaptureClassification Task_(string title, Guid? element, DateOnly? due = null, CaptureReminderRequest? reminder = null)
        => new(CaptureKind.Task, title, [], element, due, reminder);

    // ---- Texto ----

    [Fact]
    public async Task A_task_with_a_clear_element_is_created_there_with_its_due_date()
    {
        _ai.Next = Task_("Llamar al fontanero", Casa, new DateOnly(2026, 12, 11));

        await SendAsync("llamar al fontanero el viernes");

        var task = Assert.Single(_tasks.All);
        Assert.Equal(Casa, task.AreaId.Value);
        Assert.Equal(new DateOnly(2026, 12, 11), task.DueDate);
        Assert.Equal("llamar al fontanero el viernes", task.Description);
        Assert.Equal(InboxOrigin.Telegram, task.InboxOrigin);
        Assert.Empty(_notes.All);
        var reply = Assert.Single(_telegram.Sent);
        Assert.Contains("Tarea creada", reply.Text);
        Assert.Contains("📁 Casa", reply.Text);
        Assert.Contains(reply.Buttons, b => b.Data == $"cap:n:{_captures.All[0].Id}");
        Assert.Contains("Casa", _ai.LastElements!.Select(e => e.Path));
    }

    [Fact]
    public async Task A_note_keeps_its_tags_and_element()
    {
        _ai.Next = new CaptureClassification(CaptureKind.Note, "Idea de colas", ["infra"], Trabajo, null, null);

        await SendAsync("idea: usar colas #infra");

        var note = Assert.Single(_notes.All);
        Assert.Equal("Idea de colas", note.Title);
        Assert.Equal(Trabajo, note.AreaId!.Value.Value);
        Assert.Equal(["infra"], note.Tags.Select(t => t.Name));
        Assert.Equal(InboxOrigin.Telegram, note.InboxOrigin);
        Assert.Contains(_telegram.Sent[0].Buttons, b => b.Label.Contains("Es una tarea"));
    }

    [Fact]
    public async Task A_single_link_becomes_a_bookmark_without_asking_the_model()
    {
        await SendAsync("https://ejemplo.com/articulo");

        Assert.Equal(NoteType.Bookmark, Assert.Single(_notes.All).Type);
        Assert.Equal(InboxOrigin.Telegram, _notes.All[0].InboxOrigin);
        Assert.Equal(0, _ai.Calls);
        Assert.DoesNotContain(_telegram.Sent[0].Buttons, b => b.Label.Contains("Es una"));
    }

    [Fact]
    public async Task A_task_without_a_clear_element_is_kept_as_a_note_and_offered_as_a_task()
    {
        _ai.Next = Task_("Renovar el pasaporte", null);

        await SendAsync("renovar el pasaporte");

        Assert.Empty(_tasks.All);
        Assert.Single(_notes.All);
        Assert.Contains(CaptureMessage.TaskWithoutElementNotice, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task Without_a_key_the_text_is_kept_as_an_unclassified_note()
    {
        _owner.SetGroqApiKey("sin-cifrar", "x"); // ilegible: como si no hubiera clave

        await SendAsync("comprar pilas");

        Assert.Equal("comprar pilas", Assert.Single(_notes.All).Content);
        Assert.Equal(0, _ai.Calls);
        Assert.Contains(CaptureMessage.NoKeyNotice, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task A_provider_failure_keeps_the_text_as_a_note()
    {
        _ai.Status = CaptureAiStatus.Unavailable;

        await SendAsync("comprar pilas");

        Assert.Single(_notes.All);
        Assert.Contains(CaptureMessage.ProviderNotice, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task A_requested_reminder_is_created_in_the_users_timezone_and_linked()
    {
        var tomorrowNine = UserClock.ToLocal(DateTime.UtcNow, "Europe/Madrid").Date.AddDays(1).AddHours(9);
        _ai.Next = Task_("Llamar al banco", Casa, reminder: new CaptureReminderRequest(tomorrowNine, "Llamar al banco"));

        await SendAsync("recuérdame mañana a las 9 llamar al banco");

        var reminder = Assert.Single(_reminders.All);
        Assert.Equal(_tasks.All[0].Id, reminder.TaskId);
        Assert.Equal(UserClock.ToUtc(tomorrowNine, "Europe/Madrid"), reminder.DueAt);
        Assert.Contains("🔔 Te aviso", _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task A_reminder_in_the_past_is_not_created_and_the_bot_says_so()
    {
        _ai.Next = Task_("Llamar al banco", Casa, reminder: new CaptureReminderRequest(new DateTime(2020, 1, 1, 9, 0, 0), "x"));

        await SendAsync("recuérdame llamar al banco");

        Assert.Empty(_reminders.All);
        Assert.Single(_tasks.All);
        Assert.Contains(CaptureMessage.ReminderPastNotice, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task The_same_telegram_message_twice_creates_nothing_the_second_time()
    {
        await SendAsync("https://ejemplo.com", messageId: 9);
        await SendAsync("https://ejemplo.com", messageId: 9);

        Assert.Single(_notes.All);
        Assert.Single(_telegram.Sent);
    }

    [Fact]
    public async Task An_attachment_creates_nothing()
    {
        await SendAsync(unsupported: true);

        Assert.Empty(_notes.All);
        Assert.Equal(CaptureMessage.UnsupportedMessage, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task User_text_is_escaped_in_the_reply()
    {
        _ai.Next = new CaptureClassification(CaptureKind.Note, "a <b> & c", [], null, null, null);

        await SendAsync("a <b> & c");

        Assert.Contains("a &lt;b&gt; &amp; c", _telegram.Sent[0].Text);
    }

    // ---- Voz ----

    [Fact]
    public async Task A_voice_message_is_transcribed_and_captured_like_text()
    {
        _telegram.File = [1, 2, 3];
        _ai.Transcript = "apunta que el lunes paso la ITV";
        _ai.Next = Task_("Pasar la ITV", Casa);

        await SendAsync(voice: new TelegramVoice("f1", 12));

        Assert.Equal("apunta que el lunes paso la ITV", _ai.LastText);
        Assert.Single(_tasks.All);
        Assert.Contains("🎙️ «apunta que el lunes paso la ITV»", _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task A_voice_message_longer_than_five_minutes_is_not_transcribed()
    {
        await SendAsync(voice: new TelegramVoice("f1", 301));

        Assert.Equal(0, _ai.Calls);
        Assert.Equal(CaptureMessage.VoiceTooLongMessage, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task A_voice_message_without_a_key_is_not_transcribed()
    {
        _owner.SetGroqApiKey("sin-cifrar", "x");

        await SendAsync(voice: new TelegramVoice("f1", 10));

        Assert.Empty(_notes.All);
        Assert.Equal(CaptureMessage.VoiceNeedsKeyMessage, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task A_failed_transcription_creates_nothing()
    {
        _telegram.File = [1];
        _ai.Transcript = "";

        await SendAsync(voice: new TelegramVoice("f1", 10));

        Assert.Empty(_notes.All);
        Assert.Empty(_tasks.All);
        Assert.Equal(CaptureMessage.VoiceFailedMessage, _telegram.Sent[0].Text);
    }

    // ---- Botones ----

    [Fact]
    public async Task A_note_becomes_a_task_in_the_chosen_element_and_keeps_its_reminder()
    {
        var future = UserClock.ToLocal(DateTime.UtcNow, "Europe/Madrid").AddDays(2);
        _ai.Next = new CaptureClassification(CaptureKind.Note, "Revisar contrato", [], null, null, new CaptureReminderRequest(future, "Revisar"));
        await SendAsync("revisar contrato");
        var id = _captures.All[0].Id;

        await PressAsync($"cap:t:{id}");
        Assert.Contains(_telegram.Edits[^1].Buttons, b => b.Data == $"cap:te:{id}:{Trabajo:N}");

        await PressAsync($"cap:te:{id}:{Trabajo:N}");

        Assert.Empty(_notes.All);
        var task = Assert.Single(_tasks.All);
        Assert.Equal(Trabajo, task.AreaId.Value);
        Assert.Equal(InboxOrigin.Telegram, task.InboxOrigin);
        Assert.Equal(task.Id, _reminders.All[0].TaskId);
        Assert.Null(_reminders.All[0].NoteId);
        Assert.Contains("Tarea creada", _telegram.Edits[^1].Text);
    }

    [Fact]
    public async Task A_task_becomes_a_note_at_once()
    {
        _ai.Next = Task_("Llamar al fontanero", Casa);
        await SendAsync("llamar al fontanero");

        await PressAsync($"cap:n:{_captures.All[0].Id}");

        Assert.Empty(_tasks.All);
        var note = Assert.Single(_notes.All);
        Assert.Equal(Casa, note.AreaId!.Value.Value);
        Assert.Equal(InboxOrigin.Telegram, note.InboxOrigin);
        Assert.Equal(CaptureKind.Note, _captures.All[0].Kind);
    }

    [Fact]
    public async Task Changing_the_element_moves_the_task()
    {
        _ai.Next = Task_("Llamar al fontanero", Casa);
        await SendAsync("llamar al fontanero");

        await PressAsync($"cap:e:{_captures.All[0].Id}:{Trabajo:N}");

        Assert.Equal(Trabajo, _tasks.All[0].AreaId.Value);
        Assert.Contains("📁 Trabajo", _telegram.Edits[^1].Text);
    }

    [Fact]
    public async Task Undo_deletes_what_was_created_and_its_reminder_and_twice_changes_nothing()
    {
        var future = UserClock.ToLocal(DateTime.UtcNow, "Europe/Madrid").AddDays(2);
        _ai.Next = Task_("Llamar al banco", Casa, reminder: new CaptureReminderRequest(future, "Llamar"));
        await SendAsync("recuérdame llamar al banco");
        var id = _captures.All[0].Id;

        await PressAsync($"cap:u:{id}");

        Assert.Empty(_tasks.All);
        Assert.Empty(_reminders.All);
        Assert.Equal(CaptureMessage.UndoneText, _telegram.Edits[^1].Text);

        var edits = _telegram.Edits.Count;
        await PressAsync($"cap:u:{id}");
        Assert.Equal(edits, _telegram.Edits.Count);
        Assert.Equal(CaptureMessage.GoneToast, _telegram.Toasts[^1]);
    }

    [Fact]
    public async Task A_button_on_something_deleted_from_the_web_changes_nothing()
    {
        _ai.Next = Task_("Llamar al fontanero", Casa);
        await SendAsync("llamar al fontanero");
        _tasks.Delete(_tasks.All[0]);

        await PressAsync($"cap:e:{_captures.All[0].Id}:{Trabajo:N}");

        Assert.Equal(CaptureMessage.GoneToast, _telegram.Toasts[^1]);
        Assert.Empty(_telegram.Edits);
    }

    [Fact]
    public async Task A_button_for_another_users_capture_changes_nothing()
    {
        await SendAsync("https://ejemplo.com");
        var other = User.Create(Email.CreateFromDatabase("otro@example.com"), PasswordHash.CreateFromDatabase("hash"));

        var data = $"cap:u:{_captures.All[0].Id}";
        await Service().HandleCallbackAsync(other, new TelegramCallback("cb", "999", 77, data), CaptureMessage.Parse(data)!, CancellationToken.None);

        Assert.Single(_notes.All);
        Assert.Equal(CaptureMessage.GoneToast, _telegram.Toasts[^1]);
    }

    // ---- Enrutado del webhook ----

    private ProcessTelegramUpdateCommandHandler Webhook()
    {
        var users = new FakeUserSettingsView();
        users.Users.Add(_owner);
        // Ni /start ni /briefing se ejercitan aquí: el mediador y el dispatcher no se usan.
        return new ProcessTelegramUpdateCommandHandler(
            null!, _reminders, users, null!, _telegram, new FakeUnitOfWork(),
            NullLogger<ProcessTelegramUpdateCommandHandler>.Instance, Service());
    }

    private Task WebhookAsync(TelegramIncomingMessage? message = null, TelegramCallback? callback = null)
        => Webhook().Handle(new ProcessTelegramUpdateCommand(new TelegramUpdate(message, callback)), CancellationToken.None);

    [Fact]
    public async Task A_message_from_an_unlinked_chat_creates_nothing()
    {
        await WebhookAsync(new TelegramIncomingMessage("999", "https://ejemplo.com", 1));

        Assert.Empty(_notes.All);
        Assert.Equal(ProcessTelegramUpdateCommandHandler.UnknownCommandMessage, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task A_command_from_the_linked_chat_is_not_captured()
    {
        await WebhookAsync(new TelegramIncomingMessage(ChatId, "/ayuda", 1));

        Assert.Empty(_notes.All);
        Assert.Empty(_captures.All);
        Assert.Equal(ProcessTelegramUpdateCommandHandler.UnknownCommandMessage, _telegram.Sent[0].Text);
    }

    [Fact]
    public async Task A_message_from_the_linked_chat_is_captured()
    {
        await WebhookAsync(new TelegramIncomingMessage(ChatId, "https://ejemplo.com", 1));

        Assert.Single(_notes.All);
    }

    [Fact]
    public async Task A_capture_button_from_an_unlinked_chat_changes_nothing()
    {
        await SendAsync("https://ejemplo.com");

        await WebhookAsync(callback: new TelegramCallback("cb", "999", 77, $"cap:u:{_captures.All[0].Id}"));

        Assert.Single(_notes.All);
        Assert.Empty(_telegram.Edits);
        Assert.Null(_telegram.Toasts[^1]);
    }

    [Theory]
    [InlineData("cap:u:12")]
    [InlineData("cap:te:12:0123456789abcdef0123456789abcdef")]
    public void Callback_data_round_trips_within_telegrams_limit(string data)
    {
        var parsed = CaptureMessage.Parse(data);

        Assert.NotNull(parsed);
        Assert.Equal(data, CaptureMessage.Data(parsed.Action, parsed.CaptureId, parsed.AreaId));
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(data) <= 64);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("done:1")]
    [InlineData("cap:e:12")]
    [InlineData("cap:u:x")]
    [InlineData("cap:zz:1")]
    public void Foreign_or_malformed_data_is_not_a_capture(string? data) => Assert.Null(CaptureMessage.Parse(data));
}

internal sealed class FakeCaptureRepository : ITelegramCaptureRepository
{
    private readonly List<TelegramCapture> _all = [];
    private long _next = 1;

    public IReadOnlyList<TelegramCapture> All => _all;

    public Task<bool> ExistsAsync(string chatId, long updateMessageId, CancellationToken cancellationToken = default)
        => Task.FromResult(_all.Any(c => c.ChatId == chatId && c.UpdateMessageId == updateMessageId));

    public Task AddAsync(TelegramCapture capture, CancellationToken cancellationToken = default)
    {
        typeof(TelegramCapture).GetProperty(nameof(TelegramCapture.Id))!.SetValue(capture, _next++);
        _all.Add(capture);
        return Task.CompletedTask;
    }

    public Task<TelegramCapture?> GetOwnedAsync(long id, Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(_all.FirstOrDefault(c => c.Id == id && c.UserId.Value == userId));

    public Task<IReadOnlyDictionary<Guid, DateTime>> LastActivityByAreaAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<Guid, DateTime>>(new Dictionary<Guid, DateTime>());
}

internal sealed class FakeTaskRepository : IWorkTaskWriteRepository
{
    private readonly List<WorkTask> _all = [];

    public IReadOnlyList<WorkTask> All => _all;

    // Las áreas del test son todas del dueño: la propiedad la comprueba el servicio antes, con LineageAsync.
    public Task<WorkTask?> GetOwnedAsync(Guid taskId, Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult(_all.FirstOrDefault(t => t.Id.Value == taskId));

    public Task<WorkTask?> GetByIdAsync(Guid id, CancellationToken cancellationToken) => GetOwnedAsync(id, Guid.Empty, cancellationToken);

    public void Add(WorkTask entity) => _all.Add(entity);

    public Task CreateAsync(WorkTask entity, CancellationToken cancellationToken)
    {
        _all.Add(entity);
        return Task.CompletedTask;
    }

    public void Update(WorkTask entity)
    {
    }

    public void Delete(WorkTask entity) => _all.Remove(entity);
}

internal sealed class FakeAreas : IAreaReadRepository
{
    private readonly List<AreaNode> _nodes = [];

    private readonly HashSet<Guid> _archived = [];

    public void Add(Guid id, string name, bool archived = false)
    {
        _nodes.Add(new AreaNode(id, null, name, null, null, null, null, 0, 0, 0, 0));
        if (archived) _archived.Add(id);
    }

    public Task<IReadOnlyList<AreaNode>> TreeAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AreaNode>>(_nodes);

    public Task<AreaLineage?> LineageAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default)
        => Task.FromResult(_nodes.FirstOrDefault(n => n.Id == areaId) is { } node
            ? new AreaLineage([new AreaCrumb(node.Id, node.Name, null, null)], _archived.Contains(areaId))
            : null);

    public Task<IReadOnlyList<ArchivedArea>> ArchivedAsync(Guid userId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<ArchivedArea>>([]);

    public Task<bool> IsInSubtreeAsync(Guid areaId, Guid candidateId, CancellationToken cancellationToken = default) => Task.FromResult(false);

    public Task<IReadOnlyList<AreaNode>> ChildrenAsync(Guid userId, Guid areaId, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AreaNode>>([]);
}

internal sealed class FakeCaptureAi : ICaptureAiClient
{
    public CaptureClassification? Next { get; set; }
    public CaptureAiStatus Status { get; set; } = CaptureAiStatus.Ok;
    public string Transcript { get; set; } = "";
    public int Calls { get; private set; }
    public string? LastText { get; private set; }
    public IReadOnlyList<CaptureElementOption>? LastElements { get; private set; }

    public Task<CaptureClassifyResult> ClassifyAsync(
        string text, IReadOnlyList<CaptureElementOption> elements, DateTime localNow, string timezone, string groqApiKey, string? groqModel,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        (LastText, LastElements) = (text, elements);
        var next = Next ?? new CaptureClassification(CaptureKind.Note, text, [], null, null, null);
        return Task.FromResult(Status == CaptureAiStatus.Ok ? new CaptureClassifyResult(Status, next) : new CaptureClassifyResult(Status, null));
    }

    public Task<CaptureTranscriptionResult> TranscribeAsync(byte[] audio, string fileName, string groqApiKey, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(new CaptureTranscriptionResult(CaptureAiStatus.Ok, Transcript));
    }
}

internal sealed class FakeTelegram : ITelegramSender
{
    public List<TelegramMessage> Sent { get; } = [];
    public List<TelegramMessage> Edits { get; } = [];
    public List<string?> Toasts { get; } = [];
    public byte[]? File { get; set; }

    public bool IsEnabled => true;

    public Task<bool> SendAsync(TelegramMessage message, CancellationToken cancellationToken = default)
    {
        Sent.Add(message);
        return Task.FromResult(true);
    }

    public Task<bool> EditAsync(string chatId, long messageId, string text, CancellationToken cancellationToken = default)
        => EditAsync(chatId, messageId, text, [], cancellationToken);

    public Task<bool> EditAsync(string chatId, long messageId, string text, IReadOnlyList<TelegramButton> buttons, CancellationToken cancellationToken = default)
    {
        Edits.Add(new TelegramMessage(chatId, text, buttons));
        return Task.FromResult(true);
    }

    public Task<byte[]?> DownloadFileAsync(string fileId, CancellationToken cancellationToken = default) => Task.FromResult(File);

    public Task AnswerCallbackAsync(string callbackId, string? toast = null, CancellationToken cancellationToken = default)
    {
        Toasts.Add(toast);
        return Task.CompletedTask;
    }
}
