using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Inbox;

/// <summary>Cuánto enseña cada paso de la revisión: el resto se cuenta en el total.</summary>
public static class ReviewLimits
{
    public const int ItemsPerStep = 100;

    /// <summary>Días del paso «próximos 7 días»: hoy y los 6 siguientes.</summary>
    public const int UpcomingDays = 7;
}

public sealed record ReviewStep<T>(IReadOnlyList<T> Items, int Total)
{
    public static ReviewStep<T> Of(IReadOnlyList<T> all) => new([.. all.Take(ReviewLimits.ItemsPerStep)], all.Count);
}

/// <summary>Los cuatro pasos de la revisión semanal, en su orden (specs/revision-semanal).</summary>
public sealed record ReviewView(
    DateOnly Date,
    DateTime? LastCompletedAt,
    ReviewStep<InboxEntry> Inbox,
    ReviewStep<TaskSummary> Overdue,
    ReviewStep<TaskSummary> Upcoming,
    ReviewStep<ReviewNote> Notes);

/// <summary>
/// Construye los pasos de la revisión de un usuario en su día local. Lo usan la consulta de la web
/// y el aviso semanal, que envía sus recuentos (bandeja-y-revision-semanal D4 y D5).
/// </summary>
public sealed class ReviewReader
{
    private readonly IInboxReadRepository _inbox;
    private readonly IWorkTaskReadRepository _tasks;
    private readonly IReviewReadRepository _review;

    public ReviewReader(IInboxReadRepository inbox, IWorkTaskReadRepository tasks, IReviewReadRepository review)
    {
        _inbox = inbox;
        _tasks = tasks;
        _review = review;
    }

    public async Task<ReviewView> BuildAsync(User user, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var userId = user.Id.Value;
        var today = DateOnly.FromDateTime(UserClock.ToLocal(nowUtc, user.Timezone));

        var inboxItems = await _inbox.ListAsync(userId, ReviewLimits.ItemsPerStep, cancellationToken);
        var inboxTotal = inboxItems.Count < ReviewLimits.ItemsPerStep ? inboxItems.Count : await _inbox.CountAsync(userId, cancellationToken);

        // Las vencidas, igual que en «Hoy»: no hechas, con fecha anterior a hoy, sin archivados.
        var overdue = (await _tasks.ListForTodayAsync(userId, today, null, cancellationToken))
            .Where(t => t.Bucket == TodayTaskBucket.Overdue)
            .Select(t => t.Task)
            .ToList();

        var done = WorkTaskWire.ToWire(WorkTaskStatus.Done);
        var upcoming = (await _tasks.ListByDueRangeAsync(userId, today, today.AddDays(ReviewLimits.UpcomingDays - 1), cancellationToken))
            .Where(t => t.Status != done)
            .ToList();

        var (notes, notesTotal) = await _review.ListNotesInMotionAsync(userId, ReviewLimits.ItemsPerStep, cancellationToken);

        return new ReviewView(
            today,
            user.WeeklyReviewLastCompletedAt,
            new ReviewStep<InboxEntry>(inboxItems, inboxTotal),
            ReviewStep<TaskSummary>.Of(overdue),
            ReviewStep<TaskSummary>.Of(upcoming),
            new ReviewStep<ReviewNote>(notes, notesTotal));
    }
}

/// <summary>specs/revision-semanal «Pasos de la revisión semanal», en el día local del usuario.</summary>
public sealed record GetReviewQuery : IQuery<ReviewView>;

public sealed class GetReviewQueryHandler : IQueryHandler<GetReviewQuery, ReviewView>
{
    private readonly IUserContext _userContext;
    private readonly IUserWriteRepository _users;
    private readonly ReviewReader _reader;

    public GetReviewQueryHandler(IUserContext userContext, IUserWriteRepository users, ReviewReader reader)
    {
        _userContext = userContext;
        _users = users;
        _reader = reader;
    }

    public async Task<Result<ReviewView>> Handle(GetReviewQuery request, CancellationToken cancellationToken)
    {
        var user = await _users.GetByIdAsync(_userContext.RequireUserId(), cancellationToken);
        return user is null
            ? Result.Failure<ReviewView>(Error.NotFound("Usuario no encontrado."))
            : Result.Success(await _reader.BuildAsync(user, DateTime.UtcNow, cancellationToken));
    }
}

/// <summary>
/// specs/revision-semanal «Completar la revisión»: solo registra el momento, aunque queden pasos
/// sin vaciar. Devuelve el momento registrado.
/// </summary>
public sealed record CompleteReviewCommand : ICommand<DateTime>;

public sealed class CompleteReviewCommandHandler : ICommandHandler<CompleteReviewCommand, DateTime>
{
    private readonly IUserWriteRepository _users;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public CompleteReviewCommandHandler(IUserWriteRepository users, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _users = users;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<DateTime>> Handle(CompleteReviewCommand request, CancellationToken cancellationToken)
    {
        var user = await _users.GetByIdAsync(_userContext.RequireUserId(), cancellationToken);
        if (user is null)
        {
            return Result.Failure<DateTime>(Error.NotFound("Usuario no encontrado."));
        }

        var now = DateTime.UtcNow;
        user.CompleteWeeklyReview(now);
        _users.Update(user);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(now);
    }
}
