using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Briefing;
using Synap.Application.Features.Calendar;
using Synap.Application.Features.Habits;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Today;

/// <summary>Cuánto enseña cada sección de «Hoy»: el resto se cuenta en el total.</summary>
public static class TodayLimits
{
    public const int ItemsPerSection = 20;

    /// <summary>Eventos que se leen de la copia antes de cortar la sección.</summary>
    public const int EventsRead = 100;
}

/// <summary>
/// Lo que toca hoy en el día local del usuario (vista-hoy design.md D1). Con
/// <paramref name="AreaId"/>, solo las tareas y los eventos de ese ámbito raíz, sin recordatorios ni
/// nota rescatada (specs/vista-hoy «Filtrar Hoy por ámbito»).
/// </summary>
public sealed record GetTodayQuery(Guid? AreaId = null) : IQuery<TodayView>;

/// <summary>Una sección de «Hoy»: lo que se enseña y cuántos hay en total.</summary>
public sealed record TodaySection<T>(IReadOnlyList<T> Items, int Total)
{
    public static TodaySection<T> Of(IReadOnlyList<T> all) => new([.. all.Take(TodayLimits.ItemsPerSection)], all.Count);
}

public sealed record TodayTaskDto(
    Guid Id,
    string Title,
    string Status,
    string Priority,
    DateOnly? DueDate,
    Guid AreaId,
    string AreaName,
    string? AreaColor,
    int ChecklistDone,
    int ChecklistTotal,
    Guid RootAreaId,
    string RootAreaName,
    string? Recurrence = null,
    int? EstimatedMinutes = null)
{
    public static TodayTaskDto From(TaskSummary task, Guid rootAreaId, string rootAreaName) => new(
        task.Id, task.Title, task.Status, task.Priority, task.DueDate, task.AreaId, task.AreaName, task.AreaColor,
        task.ChecklistDone, task.ChecklistTotal, rootAreaId, rootAreaName, task.Recurrence, task.EstimatedMinutes);
}

public sealed record TodayEventDto(
    string Title,
    DateTime StartUtc,
    DateTime EndUtc,
    bool AllDay,
    string? Location,
    string? CalendarName,
    string? CalendarColor,
    Guid? AreaId,
    string? AreaName)
{
    public static TodayEventDto From(CalendarEvent e) => new(
        e.Title, e.StartUtc, e.EndUtc, e.IsAllDay, e.Location,
        e.Calendar?.Name, e.Calendar?.Color, e.Area?.Id, e.Area?.Name);
}

/// <summary>El estado de la copia de calendarios; null cuando no hay ninguno conectado.</summary>
public sealed record TodayCalendarState(DateTime? LastSyncedAt, bool IsStale, bool NeedsReconnect);

public sealed record TodayReminderDto(Guid Id, string Text, DateTime DueAt, string? NoteTitle);

public sealed record TodayResurfacedNoteDto(Guid Id, string? Title, string? Snippet, int DormantForDays, Guid AnchorId, string? AnchorTitle);

/// <summary>Un hábito programado hoy (specs/vista-hoy, habitos design.md D4).</summary>
public sealed record TodayHabitDto(
    Guid Id, string Name, string? Icon, string? Color, bool DoneToday, int CurrentStreak, string? StartTime, int? DurationMinutes)
{
    internal static TodayHabitDto From(Habit habit, DateOnly today) => new(
        habit.Id.Value, habit.Name, habit.Icon, habit.Color, habit.IsChecked(today),
        HabitStats.Compute(habit.DaysOfWeek, habit.CreatedOn, habit.Checks.Select(c => c.Day), today).CurrentStreak,
        HabitTime.Format(habit.StartTime), habit.DurationMinutes);
}

public sealed record TodayView(
    DateOnly Date,
    Guid? AreaId,
    TodaySection<TodayTaskDto> Overdue,
    TodaySection<TodayEventDto> Events,
    TodayCalendarState? Calendar,
    TodaySection<TodayTaskDto> DueToday,
    TodaySection<TodayTaskDto> InProgress,
    TodaySection<TodayReminderDto> Reminders,
    TodayResurfacedNoteDto? ResurfacedNote,
    TodaySection<TodayHabitDto> Habits);

public sealed class GetTodayQueryHandler : IQueryHandler<GetTodayQuery, TodayView>
{
    private readonly IUserContext _userContext;
    private readonly IUserWriteRepository _userWriteRepository;
    private readonly IAreaReadRepository _areaReadRepository;
    private readonly IWorkTaskReadRepository _taskReadRepository;
    private readonly ICalendarReader _calendarReader;
    private readonly IBriefingReadRepository _briefingReadRepository;
    private readonly IDormantNotePicker _dormantNotePicker;
    private readonly IHabitWriteRepository _habitRepository;

    public GetTodayQueryHandler(
        IUserContext userContext,
        IUserWriteRepository userWriteRepository,
        IAreaReadRepository areaReadRepository,
        IWorkTaskReadRepository taskReadRepository,
        ICalendarReader calendarReader,
        IBriefingReadRepository briefingReadRepository,
        IDormantNotePicker dormantNotePicker,
        IHabitWriteRepository habitRepository)
    {
        _userContext = userContext;
        _userWriteRepository = userWriteRepository;
        _areaReadRepository = areaReadRepository;
        _taskReadRepository = taskReadRepository;
        _calendarReader = calendarReader;
        _briefingReadRepository = briefingReadRepository;
        _dormantNotePicker = dormantNotePicker;
        _habitRepository = habitRepository;
    }

    public async Task<Result<TodayView>> Handle(GetTodayQuery request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        var user = await _userWriteRepository.GetByIdAsync(userId, cancellationToken);
        if (user is null)
        {
            return Result.Failure<TodayView>(Error.NotFound("Usuario no encontrado."));
        }

        // Un ámbito ajeno, archivado o que no es raíz es uno que no existe.
        if (request.AreaId is { } areaId)
        {
            var tree = await _areaReadRepository.TreeAsync(userId, cancellationToken);
            if (!tree.Any(a => a.Id == areaId && a.ParentId is null))
            {
                return Result.Failure<TodayView>(Area.NotFound);
            }
        }

        var nowUtc = DateTime.UtcNow;
        var (dayStartUtc, dayEndUtc) = BriefingContentService.LocalDay(nowUtc, user.Timezone);
        var today = LocalDate(nowUtc, user.Timezone);

        var tasks = await _taskReadRepository.ListForTodayAsync(userId, today, request.AreaId, cancellationToken);
        List<TodayTaskDto> In(TodayTaskBucket bucket) => [.. tasks.Where(t => t.Bucket == bucket).Select(t => TodayTaskDto.From(t.Task, t.RootAreaId, t.RootAreaName))];

        var (events, calendar) = await EventsAsync(userId, dayStartUtc, dayEndUtc, request.AreaId, cancellationToken);

        var reminders = TodaySection<TodayReminderDto>.Of([]);
        TodayResurfacedNoteDto? resurfaced = null;
        var habits = TodaySection<TodayHabitDto>.Of([]);
        if (request.AreaId is null)
        {
            // Los hábitos no son de ningún ámbito: con filtro se omiten, como los recordatorios.
            var active = await _habitRepository.ListByUserAsync(userId, archived: false, cancellationToken);
            habits = TodaySection<TodayHabitDto>.Of([.. active.Where(h => h.IsScheduled(today)).Select(h => TodayHabitDto.From(h, today))]);

            var due = await _briefingReadRepository.ListRemindersDueAsync(
                userId, dayStartUtc, dayEndUtc, TodayLimits.ItemsPerSection, cancellationToken);
            reminders = new TodaySection<TodayReminderDto>(
                [.. due.Items.Select(r => new TodayReminderDto(r.Id, r.Text, r.DueAt, r.NoteTitle))], due.Total);

            var picked = await _dormantNotePicker.PickAsync(userId, nowUtc, 1, cancellationToken);
            if (picked.FirstOrDefault() is { } note)
            {
                resurfaced = new TodayResurfacedNoteDto(
                    note.Id, note.Title, note.Content, note.DormantForDays, note.Reason.Id, note.Reason.Title);
            }
        }

        return Result.Success(new TodayView(
            today,
            request.AreaId,
            TodaySection<TodayTaskDto>.Of(In(TodayTaskBucket.Overdue)),
            events,
            calendar,
            TodaySection<TodayTaskDto>.Of(In(TodayTaskBucket.DueToday)),
            TodaySection<TodayTaskDto>.Of(In(TodayTaskBucket.InProgress)),
            reminders,
            resurfaced,
            habits));
    }

    /// <summary>
    /// Los eventos de la copia, sin esperar al servidor: la página responde aunque el CalDAV no lo
    /// haga, y dice desde cuándo no se sincroniza. Ordenados como en el briefing.
    /// </summary>
    private async Task<(TodaySection<TodayEventDto> Events, TodayCalendarState? State)> EventsAsync(
        Guid userId, DateTime dayStartUtc, DateTime dayEndUtc, Guid? areaId, CancellationToken cancellationToken)
    {
        var read = await _calendarReader.ListEventsAsync(
            userId, dayStartUtc, dayEndUtc, TodayLimits.EventsRead, areaId, cancellationToken);
        if (read is not CalendarReadResult.Ok(var all, var state))
        {
            return (TodaySection<TodayEventDto>.Of([]), null);
        }

        var ordered = all.OrderBy(e => e.IsAllDay ? 0 : 1).ThenBy(e => e.StartUtc)
            .Select(TodayEventDto.From)
            .ToList();

        return (TodaySection<TodayEventDto>.Of(ordered),
            new TodayCalendarState(state.LastSyncedAt, state.IsStale, state.NeedsReconnect));
    }

    /// <summary>La fecha del día local del usuario en <paramref name="nowUtc"/>.</summary>
    internal static DateOnly LocalDate(DateTime nowUtc, string? timezone)
        => DateOnly.FromDateTime(UserClock.ToLocal(nowUtc, timezone));
}
