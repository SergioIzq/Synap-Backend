using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Application.Features.Habits;
using Synap.Domain;
using Synap.Shared.Application;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Synap.Application.Features.Journal;

public sealed record JournalEntryDto(DateOnly Day, string Text, string? Mood)
{
    public static JournalEntryDto From(JournalEntry entry) => new(entry.Day, entry.Text, JournalMoods.Name(entry.Mood));
}

/// <summary>GET /api/journal/{day}: <see cref="Entry"/> es null si ese día no tiene entrada.</summary>
public sealed record JournalDayView(DateOnly Today, DateOnly Day, JournalEntryDto? Entry);

/// <summary>Una entrada en una lista: el principio del texto, o lo que rodea a la coincidencia si es de una búsqueda.</summary>
public sealed record JournalItemDto(DateOnly Day, string? Mood, string Excerpt);

/// <summary>GET /api/journal: el día local de hoy del usuario y las entradas del intervalo.</summary>
public sealed record JournalListView(DateOnly Today, IReadOnlyList<JournalItemDto> Items);

public sealed record JournalInput(string? Text, string? Mood);

/// <summary>El ánimo en la API: <c>veryBad</c>, <c>bad</c>, <c>neutral</c>, <c>good</c> y <c>veryGood</c>.</summary>
internal static class JournalMoods
{
    public static readonly Error Invalid = Error.Validation("El estado de ánimo no es uno de los disponibles.");

    private static readonly Dictionary<string, JournalMood> ByName = new()
    {
        ["veryBad"] = JournalMood.VeryBad,
        ["bad"] = JournalMood.Bad,
        ["neutral"] = JournalMood.Neutral,
        ["good"] = JournalMood.Good,
        ["veryGood"] = JournalMood.VeryGood,
    };

    public static string? Name(JournalMood? mood) => mood is { } value ? ByName.First(m => m.Value == value).Key : null;

    public static bool TryParse(string? name, out JournalMood? mood)
    {
        mood = null;
        if (string.IsNullOrEmpty(name)) return true;
        if (!ByName.TryGetValue(name, out var found)) return false;
        mood = found;
        return true;
    }
}

internal static class JournalExcerpt
{
    private const int Length = 160;
    private const int Before = 50;

    /// <summary>El principio del texto o, con <paramref name="query"/>, lo que rodea a su primera coincidencia.</summary>
    public static string Of(string text, string? query = null)
    {
        var flat = Regex.Replace(text, @"\s+", " ");
        var at = query is null
            ? 0
            : Math.Max(0, CultureInfo.InvariantCulture.CompareInfo.IndexOf(
                flat, Regex.Replace(query, @"\s+", " "), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace));
        var start = at <= Before ? 0 : at - Before;
        var end = Math.Min(flat.Length, start + Length);
        return (start > 0 ? "…" : string.Empty) + flat[start..end].Trim() + (end < flat.Length ? "…" : string.Empty);
    }
}

// ---- Consultas (specs/diario «Consultar las entradas de un intervalo» y «Buscar en el diario») ----

public sealed record GetJournalDayQuery(DateOnly Day) : IQuery<JournalDayView>;

/// <summary>Sin fechas, el mes actual del usuario.</summary>
public sealed record ListJournalQuery(DateOnly? From, DateOnly? To) : IQuery<JournalListView>;

public sealed record SearchJournalQuery(string? Text) : IQuery<IReadOnlyList<JournalItemDto>>;

public sealed class JournalQueryHandlers :
    IQueryHandler<GetJournalDayQuery, JournalDayView>,
    IQueryHandler<ListJournalQuery, JournalListView>,
    IQueryHandler<SearchJournalQuery, IReadOnlyList<JournalItemDto>>
{
    public const int MaxDays = 62;
    public const int MaxResults = 50;
    public const int MinQueryLength = 2;

    public static readonly Error InvalidRange = Error.Validation($"El intervalo debe tener entre 1 y {MaxDays} días.");

    private readonly IJournalRepository _journal;
    private readonly HabitClock _clock;
    private readonly IUserContext _userContext;

    public JournalQueryHandlers(IJournalRepository journal, HabitClock clock, IUserContext userContext)
    {
        _journal = journal;
        _clock = clock;
        _userContext = userContext;
    }

    public async Task<Result<JournalDayView>> Handle(GetJournalDayQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var today = await _clock.TodayAsync(userId, cancellationToken);
        var found = await _journal.ListAsync(userId, request.Day, request.Day, null, 1, cancellationToken);
        return Result.Success(new JournalDayView(today, request.Day, found.Count == 0 ? null : JournalEntryDto.From(found[0])));
    }

    public async Task<Result<JournalListView>> Handle(ListJournalQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var today = await _clock.TodayAsync(userId, cancellationToken);
        var from = request.From ?? new DateOnly((request.To ?? today).Year, (request.To ?? today).Month, 1);
        var to = request.To ?? new DateOnly(from.Year, from.Month, DateTime.DaysInMonth(from.Year, from.Month));
        if (to < from || to.DayNumber - from.DayNumber >= MaxDays) return Result.Failure<JournalListView>(InvalidRange);

        var entries = await _journal.ListAsync(userId, from, to, null, MaxDays, cancellationToken);
        return Result.Success(new JournalListView(today, Items(entries, null)));
    }

    public async Task<Result<IReadOnlyList<JournalItemDto>>> Handle(SearchJournalQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var text = request.Text?.Trim() ?? string.Empty;
        if (text.Length < MinQueryLength) return Result.Success<IReadOnlyList<JournalItemDto>>([]);

        var entries = await _journal.ListAsync(userId, null, null, text, MaxResults, cancellationToken);
        return Result.Success(Items(entries, text));
    }

    private static IReadOnlyList<JournalItemDto> Items(IReadOnlyList<JournalEntry> entries, string? query)
        => [.. entries.Select(e => new JournalItemDto(e.Day, JournalMoods.Name(e.Mood), JournalExcerpt.Of(e.Text, query)))];
}

// ---- Comandos (specs/diario «Una entrada por día» y «Borrar una entrada») ----

/// <summary>Crea la entrada del día o sustituye la que hubiera; idempotente.</summary>
public sealed record SaveJournalEntryCommand(DateOnly Day, JournalInput Input) : ICommand<JournalEntryDto>;

public sealed record DeleteJournalEntryCommand(DateOnly Day) : ICommand;

public sealed class JournalCommandHandlers :
    ICommandHandler<SaveJournalEntryCommand, JournalEntryDto>,
    ICommandHandler<DeleteJournalEntryCommand>
{
    private readonly IJournalRepository _journal;
    private readonly HabitClock _clock;
    private readonly IUserContext _userContext;

    public JournalCommandHandlers(IJournalRepository journal, HabitClock clock, IUserContext userContext)
    {
        _journal = journal;
        _clock = clock;
        _userContext = userContext;
    }

    public async Task<Result<JournalEntryDto>> Handle(SaveJournalEntryCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (!JournalMoods.TryParse(request.Input.Mood, out var mood)) return Result.Failure<JournalEntryDto>(JournalMoods.Invalid);

        var today = await _clock.TodayAsync(userId, cancellationToken);
        var written = JournalEntry.Write(UserId.CreateFromDatabase(userId), request.Day, request.Input.Text, mood, today);
        if (written.IsFailure) return Result.Failure<JournalEntryDto>(written.Error);

        await _journal.SaveAsync(written.Value, cancellationToken);
        return Result.Success(JournalEntryDto.From(written.Value));
    }

    public async Task<Result> Handle(DeleteJournalEntryCommand request, CancellationToken cancellationToken)
    {
        await _journal.DeleteAsync(_userContext.RequireUserId(), request.Day, cancellationToken);
        return Result.Success();
    }
}
