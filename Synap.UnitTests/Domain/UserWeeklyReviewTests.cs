using Synap.Domain;

namespace Synap.UnitTests.Domain;

/// <summary>bandeja-y-revision-semanal 1.2 - el ajuste del aviso semanal y la regla de «¿toca?».</summary>
public class UserWeeklyReviewTests
{
    private const string Madrid = "Europe/Madrid";

    /// <summary>Domingo 20 de diciembre de 2026, 17:00 UTC = 18:00 en Madrid.</summary>
    private static readonly DateTime SundayEveningUtc = new(2026, 12, 20, 17, 0, 0, DateTimeKind.Utc);

    private static User Enabled(DayOfWeek day = DayOfWeek.Sunday, int hour = 18)
    {
        var user = UserGroqSettingsTests.NewUser();
        user.SetTimezone(Madrid);
        Assert.True(user.SetWeeklyReviewReminder(true, day, hour));
        return user;
    }

    /// <summary>specs/revision-semanal «Desactivado por defecto».</summary>
    [Fact]
    public void A_new_user_has_no_reminder()
    {
        var user = UserGroqSettingsTests.NewUser();

        Assert.False(user.WeeklyReviewReminderEnabled);
        Assert.Null(user.WeeklyReviewLastCompletedAt);
        Assert.False(user.IsWeeklyReviewReminderDue(SundayEveningUtc));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(24)]
    public void An_hour_out_of_range_is_refused(int hour)
    {
        var user = UserGroqSettingsTests.NewUser();

        Assert.False(user.SetWeeklyReviewReminder(true, DayOfWeek.Sunday, hour));
        Assert.False(user.WeeklyReviewReminderEnabled);
    }

    [Fact]
    public void Turning_it_on_needs_a_day_and_an_hour()
        => Assert.False(UserGroqSettingsTests.NewUser().SetWeeklyReviewReminder(true, null, 18));

    [Fact]
    public void Turning_it_off_keeps_the_choice()
    {
        var user = Enabled(DayOfWeek.Friday, 9);

        Assert.True(user.SetWeeklyReviewReminder(false, null, null));

        Assert.False(user.WeeklyReviewReminderEnabled);
        Assert.Equal(DayOfWeek.Friday, user.WeeklyReviewReminderDay);
        Assert.Equal(9, user.WeeklyReviewReminderHour);
    }

    /// <summary>specs/revision-semanal «Aviso en el día elegido».</summary>
    [Fact]
    public void It_is_due_on_the_chosen_day_from_the_chosen_hour()
    {
        var user = Enabled();

        Assert.True(user.IsWeeklyReviewReminderDue(SundayEveningUtc));
        Assert.False(user.IsWeeklyReviewReminderDue(SundayEveningUtc.AddHours(-1)));
        Assert.False(user.IsWeeklyReviewReminderDue(SundayEveningUtc.AddDays(-1)));
    }

    [Fact]
    public void Once_resolved_it_is_not_due_again_that_week()
    {
        var user = Enabled();

        user.MarkWeeklyReviewReminderResolved(SundayEveningUtc);

        Assert.Equal(new DateOnly(2026, 12, 14), user.WeeklyReviewReminderLastResolvedWeek);
        Assert.False(user.IsWeeklyReviewReminderDue(SundayEveningUtc.AddHours(2)));
        Assert.True(user.IsWeeklyReviewReminderDue(SundayEveningUtc.AddDays(7)));
    }

    /// <summary>specs/revision-semanal «Revisión ya hecha».</summary>
    [Fact]
    public void A_review_completed_this_week_counts_and_one_from_last_week_does_not()
    {
        var user = Enabled();

        user.CompleteWeeklyReview(SundayEveningUtc.AddDays(-2));
        Assert.True(user.WeeklyReviewDoneThisWeek(SundayEveningUtc));

        user.CompleteWeeklyReview(SundayEveningUtc.AddDays(-7));
        Assert.False(user.WeeklyReviewDoneThisWeek(SundayEveningUtc));
    }

    [Theory]
    [InlineData(2026, 12, 14, 2026, 12, 14)]
    [InlineData(2026, 12, 20, 2026, 12, 14)]
    [InlineData(2026, 12, 21, 2026, 12, 21)]
    public void The_week_starts_on_monday(int y, int m, int d, int ey, int em, int ed)
        => Assert.Equal(new DateOnly(ey, em, ed), User.WeekStart(new DateOnly(y, m, d)));
}
