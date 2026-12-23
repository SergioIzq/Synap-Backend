using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Application.Features.Kash;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Goals;

// ---- Elegir un ahorro (specs/objetivos «Vincular un objetivo a un ahorro de Kash») ----

public sealed record KashGoalOption(Guid Id, string Name, decimal Saved, decimal Target, DateOnly? Deadline);

/// <summary><paramref name="Status"/>: not_connected, needs_reconnect, unavailable u ok. Solo «ok» puede llevar ahorros.</summary>
public sealed record KashGoalOptionsResponse(string Status, IReadOnlyList<KashGoalOption> Goals);

public sealed record ListKashGoalsQuery : IQuery<KashGoalOptionsResponse>;

public sealed class ListKashGoalsQueryHandler : IQueryHandler<ListKashGoalsQuery, KashGoalOptionsResponse>
{
    private readonly KashGoalsReader _kash;
    private readonly IUserContext _userContext;

    public ListKashGoalsQueryHandler(KashGoalsReader kash, IUserContext userContext)
    {
        _kash = kash;
        _userContext = userContext;
    }

    public async Task<Result<KashGoalOptionsResponse>> Handle(ListKashGoalsQuery request, CancellationToken cancellationToken)
    {
        var result = await _kash.ReadAsync(_userContext.RequireUserId(), cancellationToken);
        var goals = result is KashGoalsResult.Ok(var read) ? read : [];
        return Result.Success(new KashGoalOptionsResponse(result.Status,
        [
            .. goals.Select(g => new KashGoalOption(
                g.Id,
                string.IsNullOrWhiteSpace(g.Nombre) ? "Ahorro sin nombre" : g.Nombre.Trim(),
                g.ImporteAhorrado,
                g.ImporteObjetivo,
                g.FechaLimite is { } deadline ? DateOnly.FromDateTime(deadline) : null)),
        ]));
    }
}

// ---- Actualizar los vinculados de un elemento (specs/objetivos «Actualizar los objetivos vinculados») ----

public sealed record SyncAreaKashGoalsCommand(Guid AreaId) : ICommand<KashGoalsSyncResponse>;

/// <summary>
/// <paramref name="Missing"/> son los objetivos cuyo ahorro ya no está en Kash. Solo se sabe con una
/// respuesta correcta: un fallo nunca cuenta como borrado (objetivos-con-ahorro-kash design.md D5).
/// </summary>
public sealed record KashGoalsSyncResponse(string Status, IReadOnlyList<Guid> Missing);

public sealed class SyncAreaKashGoalsCommandHandler : ICommandHandler<SyncAreaKashGoalsCommand, KashGoalsSyncResponse>
{
    private readonly IGoalRepository _goals;
    private readonly IAreaReadRepository _areas;
    private readonly KashGoalsReader _kash;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public SyncAreaKashGoalsCommandHandler(
        IGoalRepository goals, IAreaReadRepository areas, KashGoalsReader kash, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _goals = goals;
        _areas = areas;
        _kash = kash;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<KashGoalsSyncResponse>> Handle(SyncAreaKashGoalsCommand request, CancellationToken cancellationToken)
    {
        var userId = _userContext.RequireUserId();
        if (await _areas.LineageAsync(userId, request.AreaId, cancellationToken) is null)
        {
            return Result.Failure<KashGoalsSyncResponse>(Area.NotFound);
        }

        // Primero Kash y después los objetivos: así lo que el usuario cambie mientras Kash contesta
        // (desvincular, por ejemplo) ya se ve y no se pisa.
        var result = await _kash.ReadAsync(userId, cancellationToken);
        if (result is not KashGoalsResult.Ok(var savings))
        {
            return Result.Success(new KashGoalsSyncResponse(result.Status, []));
        }

        var byId = savings.ToDictionary(s => s.Id);
        var now = DateTime.UtcNow;
        var missing = new List<Guid>();
        foreach (var goal in await _goals.ListKashLinkedAsync(request.AreaId, cancellationToken))
        {
            // Un importe que Synap no admite no sustituye al anterior: LinkKash no cambia nada si falla.
            if (byId.TryGetValue(goal.KashGoalId!.Value, out var saving))
            {
                goal.LinkKash(saving.Id, saving.ImporteAhorrado, saving.ImporteObjetivo, now);
            }
            else
            {
                missing.Add(goal.Id.Value);
            }
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(new KashGoalsSyncResponse(result.Status, missing));
    }
}
