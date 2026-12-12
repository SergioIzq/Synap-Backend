using Synap.Application.Features.Briefing;
using Synap.Application.Features.Today;
using Xunit;

namespace Synap.UnitTests.Features.Today;

/// <summary>specs/vista-hoy «Día según la zona del usuario».</summary>
public class TodayLocalDayTests
{
    private const string Madrid = "Europe/Madrid";

    [Fact]
    public void At_half_past_midnight_in_madrid_today_is_already_the_local_date()
    {
        // 00:30 del 13 de diciembre en Madrid (UTC+1) son las 23:30 UTC del 12.
        var nowUtc = new DateTime(2026, 12, 12, 23, 30, 0, DateTimeKind.Utc);

        Assert.Equal(new DateOnly(2026, 12, 13), GetTodayQueryHandler.LocalDate(nowUtc, Madrid));

        var (startUtc, endUtc) = BriefingContentService.LocalDay(nowUtc, Madrid);
        Assert.Equal(new DateTime(2026, 12, 12, 23, 0, 0, DateTimeKind.Utc), startUtc);
        Assert.Equal(new DateTime(2026, 12, 13, 23, 0, 0, DateTimeKind.Utc), endUtc);
    }

    [Fact]
    public void Without_a_timezone_the_day_is_utc()
        => Assert.Equal(
            new DateOnly(2026, 12, 12),
            GetTodayQueryHandler.LocalDate(new DateTime(2026, 12, 12, 23, 30, 0, DateTimeKind.Utc), null));
}
