using Microsoft.EntityFrameworkCore;
using Synap.Application.Features.Habits;
using Synap.Application.Features.Journal;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Infrastructure.Persistence.Data.Journal;
using Synap.Shared.Domain.ValueObjects.Ids;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Journal;

internal sealed class FakeJournalRepository : IJournalRepository
{
    public List<JournalEntry> Entries { get; } = [];

    /// <summary>Las lecturas pedidas, para comprobar el intervalo y las palabras.</summary>
    public List<(Guid UserId, DateOnly? From, DateOnly? To, string? Text)> Reads { get; } = [];

    public void Write(Guid userId, DateOnly day, string text, JournalMood? mood = null)
        => Entries.Add(JournalEntry.Write(UserId.CreateFromDatabase(userId), day, text, mood, day).Value);

    public Task<IReadOnlyList<JournalEntry>> ListAsync(
        Guid userId, DateOnly? from, DateOnly? to, string? text, int limit, CancellationToken cancellationToken = default)
    {
        Reads.Add((userId, from, to, text));
        return Task.FromResult<IReadOnlyList<JournalEntry>>([.. Entries
            .Where(e => e.UserId.Value == userId && (from is null || e.Day >= from) && (to is null || e.Day <= to))
            .Where(e => text is null || e.Text.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Day)
            .Take(limit)]);
    }

    public Task SaveAsync(JournalEntry entry, CancellationToken cancellationToken = default)
    {
        Entries.RemoveAll(e => e.UserId == entry.UserId && e.Day == entry.Day);
        Entries.Add(entry);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid userId, DateOnly day, CancellationToken cancellationToken = default)
    {
        Entries.RemoveAll(e => e.UserId.Value == userId && e.Day == day);
        return Task.CompletedTask;
    }
}

/// <summary>diario 1.1, 1.4 y 1.5 (specs/diario). Sin usuario guardado, el día local es el de UTC.</summary>
public class JournalTests
{
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private readonly FakeJournalRepository _journal = new();

    private JournalCommandHandlers Commands(Guid? user = null)
        => new(_journal, new HabitClock(new FakeUserRepository()), new FakeUserContext(user ?? Me));

    private JournalQueryHandlers Queries(Guid? user = null)
        => new(_journal, new HabitClock(new FakeUserRepository()), new FakeUserContext(user ?? Me));

    private Task<SergioIzq.Domain.Kernel.Abstractions.Results.Result<JournalEntryDto>> SaveAsync(DateOnly day, string? text, string? mood = null, Guid? user = null)
        => Commands(user).Handle(new SaveJournalEntryCommand(day, new JournalInput(text, mood)), default);

    [Fact]
    public async Task Saving_the_same_day_again_replaces_text_and_mood()
    {
        Assert.Equal("good", (await SaveAsync(Today, " Primero ", "good")).Value.Mood);

        var result = await SaveAsync(Today, "Segundo");

        Assert.Equal(new JournalEntryDto(Today, "Segundo", null), result.Value);
        Assert.Single(_journal.Entries);
    }

    [Fact]
    public async Task A_day_two_years_ago_is_accepted_and_tomorrow_is_not()
    {
        Assert.True((await SaveAsync(Today.AddYears(-2), "Hace tiempo")).IsSuccess);
        Assert.Equal(JournalEntry.FutureDay, (await SaveAsync(Today.AddDays(1), "Mañana")).Error);
        Assert.Single(_journal.Entries);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  \n ")]
    public async Task An_empty_text_is_rejected_and_keeps_the_previous_entry(string? text)
    {
        await SaveAsync(Today, "Lo de antes");

        Assert.Equal(JournalEntry.EmptyText, (await SaveAsync(Today, text, "bad")).Error);
        Assert.Equal("Lo de antes", Assert.Single(_journal.Entries).Text);
    }

    [Fact]
    public async Task Too_long_a_text_and_an_unknown_mood_are_rejected()
    {
        Assert.Equal(JournalEntry.TextTooLong, (await SaveAsync(Today, new string('a', JournalEntry.MaxTextLength + 1))).Error);
        Assert.True((await SaveAsync(Today, "Hola", "euphoric")).IsFailure);
        Assert.Empty(_journal.Entries);
    }

    [Fact]
    public async Task Deleting_a_day_only_deletes_mine()
    {
        var other = Guid.NewGuid();
        await SaveAsync(Today, "Mío");
        await SaveAsync(Today, "Ajeno", user: other);

        Assert.True((await Commands().Handle(new DeleteJournalEntryCommand(Today), default)).IsSuccess);

        Assert.Null((await Queries().Handle(new GetJournalDayQuery(Today), default)).Value.Entry);
        Assert.Equal("Ajeno", (await Queries(other).Handle(new GetJournalDayQuery(Today), default)).Value.Entry!.Text);
    }

    [Fact]
    public async Task The_list_defaults_to_the_current_month_and_limits_the_interval()
    {
        await SaveAsync(Today, "Hoy", "veryGood");
        var view = (await Queries().Handle(new ListJournalQuery(null, null), default)).Value;

        Assert.Equal(Today, view.Today);
        Assert.Equal(new JournalItemDto(Today, "veryGood", "Hoy"), Assert.Single(view.Items));
        Assert.Equal(new DateOnly(Today.Year, Today.Month, 1), _journal.Reads[^1].From);

        Assert.True((await Queries().Handle(new ListJournalQuery(Today.AddDays(-61), Today), default)).IsSuccess);
        Assert.Equal(JournalQueryHandlers.InvalidRange, (await Queries().Handle(new ListJournalQuery(Today.AddDays(-62), Today), default)).Error);
        Assert.Equal(JournalQueryHandlers.InvalidRange, (await Queries().Handle(new ListJournalQuery(Today, Today.AddDays(-1)), default)).Error);
    }

    [Fact]
    public async Task A_one_letter_search_returns_nothing_without_reading()
    {
        Assert.Empty((await Queries().Handle(new SearchJournalQuery(" a "), default)).Value);
        Assert.Empty(_journal.Reads);
    }

    [Fact]
    public void The_excerpt_surrounds_the_match_ignoring_accents()
    {
        var text = new string('x', 300) + " Cené con\nMónica " + new string('y', 300);

        var excerpt = JournalExcerpt.Of(text, "monica");

        Assert.Contains("Cené con Mónica", excerpt);
        Assert.StartsWith("…", excerpt);
        Assert.EndsWith("…", excerpt);
        Assert.Equal("Corto", JournalExcerpt.Of("Corto"));
    }

    [Fact]
    public void The_search_query_is_translated_and_filters_by_owner_and_day()
    {
        using var context = new SynapDbContext(
            new DbContextOptionsBuilder<SynapDbContext>().UseNpgsql("Host=localhost;Database=no_connection").Options);

        var sql = new JournalRepository(context).Query(Me, Today, Today, "100%").OrderByDescending(e => e.Day).Take(5).ToQueryString();

        Assert.Contains("synap_search_text(text) LIKE", sql);
        Assert.Contains("user_id = ", sql);
        Assert.Contains(@"100\%", sql);
        Assert.Contains("ORDER BY", sql);
    }
}

/// <summary>diario 1.2: el periodo en palabras, mirando hacia atrás desde el martes 22/12/2026.</summary>
public class JournalRangeWordingTests
{
    private static readonly DateOnly Today = new(2026, 12, 22);

    [Theory]
    [InlineData("hoy", "2026-12-22", "2026-12-22")]
    [InlineData("Ayer.", "2026-12-21", "2026-12-21")]
    [InlineData("anteayer", "2026-12-20", "2026-12-20")]
    [InlineData("hace tres días", "2026-12-19", "2026-12-19")]
    [InlineData("el viernes", "2026-12-18", "2026-12-18")]
    [InlineData("el martes", "2026-12-15", "2026-12-15")]
    [InlineData("el pasado miércoles", "2026-12-16", "2026-12-16")]
    [InlineData("esta semana", "2026-12-21", "2026-12-22")]
    [InlineData("la semana pasada", "2026-12-14", "2026-12-20")]
    [InlineData("este mes", "2026-12-01", "2026-12-22")]
    [InlineData("el mes pasado", "2026-11-01", "2026-11-30")]
    [InlineData("en noviembre", "2026-11-01", "2026-11-30")]
    [InlineData("diciembre", "2026-12-01", "2026-12-22")]
    [InlineData("diciembre de 2025", "2025-12-01", "2025-12-31")]
    [InlineData("este año", "2026-01-01", "2026-12-22")]
    [InlineData("el año pasado", "2025-01-01", "2025-12-31")]
    [InlineData("últimos 10 días", "2026-12-13", "2026-12-22")]
    [InlineData("las últimas dos semanas", "2026-12-09", "2026-12-22")]
    [InlineData("los últimos 3 meses", "2026-09-23", "2026-12-22")]
    [InlineData("el 3 de noviembre", "2026-11-03", "2026-11-03")]
    [InlineData("24 de diciembre", "2025-12-24", "2025-12-24")]
    [InlineData("3/11/2024", "2024-11-03", "2024-11-03")]
    [InlineData("29 de febrero", "2024-02-29", "2024-02-29")]
    [InlineData("2026-11-03", "2026-11-03", "2026-11-03")]
    public void Understood(string wording, string first, string last)
        => Assert.Equal(new JournalRange(DateOnly.Parse(first), DateOnly.Parse(last)), JournalRangeWording.Resolve(wording, Today));

    [Theory]
    [InlineData("la semana pasada", "2025-12-22", "2025-12-28")]
    [InlineData("el mes pasado", "2025-12-01", "2025-12-31")]
    [InlineData("noviembre", "2025-11-01", "2025-11-30")]
    [InlineData("ayer", "2025-12-31", "2025-12-31")]
    public void Across_the_year_change(string wording, string first, string last)
        => Assert.Equal(new JournalRange(DateOnly.Parse(first), DateOnly.Parse(last)), JournalRangeWording.Resolve(wording, new DateOnly(2026, 1, 1)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mañana")]
    [InlineData("el próximo viernes")]
    [InlineData("cuando estuve en Roma")]
    [InlineData("últimos 0 días")]
    [InlineData("31 de febrero")]
    [InlineData("31/2/2025")]
    [InlineData("3/15")]
    public void Not_understood(string? wording) => Assert.Null(JournalRangeWording.Resolve(wording, Today));
}
