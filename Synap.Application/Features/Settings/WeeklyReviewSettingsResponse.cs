using Synap.Domain;

namespace Synap.Application.Features.Settings;

/// <summary>
/// El bloque del aviso semanal en la configuración del usuario (specs/revision-semanal «Aviso
/// semanal por Telegram»). <paramref name="Day"/> va de 0 (domingo) a 6 (sábado), como
/// <see cref="DayOfWeek"/> y como <c>Date.getDay()</c> en la web. <paramref name="CanBeDelivered"/>
/// avisa, como en el briefing, de que falta vincular Telegram.
/// </summary>
public sealed record WeeklyReviewSettingsResponse(bool Enabled, int? Day, int? Hour, bool CanBeDelivered)
{
    public static WeeklyReviewSettingsResponse From(User user)
        => new(user.WeeklyReviewReminderEnabled, (int?)user.WeeklyReviewReminderDay, user.WeeklyReviewReminderHour, user.HasTelegram);
}
