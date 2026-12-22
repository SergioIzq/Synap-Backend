using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Settings.Queries;

/// <summary>El consumo del asistente hoy (specs/user-settings «Consultar el consumo del asistente»).</summary>
public sealed record GetAiUsageQuery : IQuery<AiUsageResponse>;

public sealed record AiUsageResponse(
    DateOnly Day, int Requests, long InputTokens, long CachedTokens, long OutputTokens, IReadOnlyList<AiModelUsageResponse> Models);

/// <summary><paramref name="Limit"/> es null si Groq no ha comunicado ninguno o ya se ha renovado.</summary>
public sealed record AiModelUsageResponse(
    string Model, int Requests, long InputTokens, long CachedTokens, long OutputTokens, AiLimitResponse? Limit);

public sealed record AiLimitResponse(int Total, int Remaining, DateTime ResetsAt);

public sealed class GetAiUsageQueryHandler(IUserWriteRepository users, IUserContext userContext, IAiUsageRepository usage)
    : IQueryHandler<GetAiUsageQuery, AiUsageResponse>
{
    public async Task<Result<AiUsageResponse>> Handle(GetAiUsageQuery request, CancellationToken cancellationToken)
    {
        var user = await users.GetByIdAsync(userContext.RequireUserId(), cancellationToken);
        if (user is null)
        {
            return Result.Failure<AiUsageResponse>(SettingsErrors.UserNotFound);
        }

        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(UserClock.ToLocal(now, user.Timezone));
        var models = await usage.ListAsync(user.Id.Value, today, now, cancellationToken);

        return Result.Success(new AiUsageResponse(
            today,
            models.Sum(m => m.Requests),
            models.Sum(m => m.InputTokens),
            models.Sum(m => m.CachedTokens),
            models.Sum(m => m.OutputTokens),
            [.. models.Select(m => new AiModelUsageResponse(
                m.Model, m.Requests, m.InputTokens, m.CachedTokens, m.OutputTokens,
                m.Limit is null ? null : new AiLimitResponse(m.Limit.Total, m.Limit.Remaining, m.Limit.ResetsAt)))]));
    }
}
