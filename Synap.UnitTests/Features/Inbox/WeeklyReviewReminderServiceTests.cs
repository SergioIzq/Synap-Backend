using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Synap.Application.Features.Inbox;
using Synap.Application.Features.Users;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;
using Synap.UnitTests.Domain;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Inbox;

/// <summary>bandeja-y-revision-semanal 1.9 - specs/revision-semanal «Aviso semanal por Telegram».</summary>
public class WeeklyReviewReminderServiceTests
{
    /// <summary>Domingo 20 de diciembre de 2026, 17:00 UTC = 18:00 en Madrid.</summary>
    private static readonly DateTime SundayEveningUtc = new(2026, 12, 20, 17, 0, 0, DateTimeKind.Utc);

    private readonly FakeUserRepository _users = new();
    private readonly StubTelegram _telegram = new();
    private readonly StubInbox _inbox = new();

    private WeeklyReviewReminderService Service() => new(
        _users,
        new ReviewReader(_inbox, new StubTasks(), new StubReview()),
        _telegram,
        new FakeUnitOfWork(),
        Options.Create(new AppOptions { PublicBaseUrl = "https://synap.test/" }),
        NullLogger<WeeklyReviewReminderService>.Instance);

    private User Owner(bool telegram = true)
    {
        var user = UserGroqSettingsTests.NewUser();
        user.SetTimezone("Europe/Madrid");
        if (telegram)
        {
            user.CompleteTelegramLink("555");
        }

        Assert.True(user.SetWeeklyReviewReminder(true, DayOfWeek.Sunday, 18));
        return _users.Add(user);
    }

    [Fact]
    public async Task It_is_sent_once_a_week_with_the_counts_and_the_link()
    {
        Owner();
        _inbox.Count = 3;

        Assert.Equal(1, await Service().SweepAsync(SundayEveningUtc));
        Assert.Equal(0, await Service().SweepAsync(SundayEveningUtc.AddMinutes(15)));

        var message = Assert.Single(_telegram.Sent);
        Assert.Equal("555", message.ChatId);
        Assert.Contains("Bandeja: 3", message.Text);
        Assert.Contains("https://synap.test/app/revision", message.Text);
    }

    [Fact]
    public async Task Not_before_the_hour_nor_on_another_day()
    {
        Owner();

        Assert.Equal(0, await Service().SweepAsync(SundayEveningUtc.AddHours(-1)));
        Assert.Equal(0, await Service().SweepAsync(SundayEveningUtc.AddDays(-1)));
        Assert.Empty(_telegram.Sent);
    }

    /// <summary>specs/revision-semanal «Revisión ya hecha».</summary>
    [Fact]
    public async Task A_review_done_this_week_skips_the_reminder_and_settles_the_week()
    {
        var user = Owner();
        user.CompleteWeeklyReview(SundayEveningUtc.AddDays(-2));

        Assert.Equal(0, await Service().SweepAsync(SundayEveningUtc));

        Assert.Empty(_telegram.Sent);
        Assert.Equal(new DateOnly(2026, 12, 14), user.WeeklyReviewReminderLastResolvedWeek);
    }

    [Fact]
    public async Task A_failed_send_leaves_the_week_open_for_the_next_sweep()
    {
        var user = Owner();
        _telegram.Fail = true;

        Assert.Equal(0, await Service().SweepAsync(SundayEveningUtc));
        Assert.Null(user.WeeklyReviewReminderLastResolvedWeek);

        _telegram.Fail = false;
        Assert.Equal(1, await Service().SweepAsync(SundayEveningUtc.AddMinutes(15)));
    }

    /// <summary>specs/revision-semanal «Sin Telegram vinculado».</summary>
    [Fact]
    public async Task Without_a_linked_chat_nothing_is_sent()
    {
        var user = Owner(telegram: false);

        Assert.Equal(0, await Service().SweepAsync(SundayEveningUtc));
        Assert.Empty(_telegram.Sent);
        Assert.Null(user.WeeklyReviewReminderLastResolvedWeek);
    }

    [Fact]
    public async Task A_user_who_turned_it_off_gets_nothing()
    {
        var user = Owner();
        user.SetWeeklyReviewReminder(false, null, null);

        Assert.Equal(0, await Service().SweepAsync(SundayEveningUtc));
        Assert.Empty(_telegram.Sent);
    }

    private sealed class StubTelegram : ITelegramSender
    {
        public List<TelegramMessage> Sent { get; } = [];
        public bool Fail { get; set; }
        public bool IsEnabled => true;

        public Task<bool> SendAsync(TelegramMessage message, CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                return Task.FromResult(false);
            }

            Sent.Add(message);
            return Task.FromResult(true);
        }

        public Task<bool> EditAsync(string chatId, long messageId, string text, CancellationToken cancellationToken = default)
            => Task.FromResult(true);

        public Task AnswerCallbackAsync(string callbackId, string? text, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class StubInbox : IInboxReadRepository
    {
        public int Count { get; set; }

        public Task<IReadOnlyList<InboxEntry>> ListAsync(Guid userId, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<InboxEntry>>(
                [.. Enumerable.Range(0, Count).Select(_ => new InboxEntry("note", Guid.NewGuid(), "text", null, "x", null, "telegram", DateTime.UtcNow))]);

        public Task<int> CountAsync(Guid userId, CancellationToken cancellationToken = default) => Task.FromResult(Count);
    }

    private sealed class StubTasks : IWorkTaskReadRepository
    {
        public Task<IReadOnlyList<TaskSummary>> ListByAreaAsync(Guid userId, Guid areaId, bool includeDescendants, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TaskSummary>>([]);

        public Task<IReadOnlyList<TaskSummary>> ListByDueRangeAsync(Guid userId, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TaskSummary>>([]);

        public Task<IReadOnlyList<TodayTask>> ListForTodayAsync(Guid userId, DateOnly today, Guid? rootAreaId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TodayTask>>([]);

        public Task<IReadOnlyList<PlanCandidate>> ListForPlanAsync(Guid userId, DateOnly day, Guid? rootAreaId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<PlanCandidate>>([]);

        public Task<IReadOnlyList<TaskSearchHit>> SearchAsync(Guid userId, string text, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<TaskSearchHit>>([]);

        public Task<PendingTasks> ListPendingAsync(Guid userId, DateOnly? from, DateOnly? to, Guid? areaId, IReadOnlyList<string> words, int limit, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<Guid, string>> TitlesAsync(IReadOnlyCollection<Guid> taskIds, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

    private sealed class StubReview : IReviewReadRepository
    {
        public Task<(IReadOnlyList<ReviewNote> Items, int Total)> ListNotesInMotionAsync(Guid userId, int limit, CancellationToken cancellationToken = default)
            => Task.FromResult<(IReadOnlyList<ReviewNote>, int)>(([], 0));
    }
}
