using Microsoft.Extensions.Options;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Kash;
using Synap.Application.Features.Settings;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Inbox;

/// <summary>
/// El paso «Dinero» de la revisión (specs/revision-semanal). Va aparte de <see cref="GetReviewQuery"/>
/// para que Kash no pueda retrasar los otros pasos (dinero-en-revision-semanal design.md D1).
/// </summary>
public sealed record GetReviewMoneyQuery : IQuery<ReviewMoneyResponse>;

/// <summary><paramref name="Status"/>: not_connected, needs_reconnect, unavailable u ok. Solo «ok» lleva datos.</summary>
public sealed record ReviewMoneyResponse(string Status, KashWeek? Week = null, string? WebUrl = null);

public sealed class GetReviewMoneyQueryHandler : IQueryHandler<GetReviewMoneyQuery, ReviewMoneyResponse>
{
    private readonly IUserWriteRepository _users;
    private readonly KashWeekReader _kash;
    private readonly IUserContext _userContext;
    private readonly KashOptions _options;

    public GetReviewMoneyQueryHandler(
        IUserWriteRepository users, KashWeekReader kash, IUserContext userContext, IOptions<KashOptions> options)
    {
        _users = users;
        _kash = kash;
        _userContext = userContext;
        _options = options.Value;
    }

    public async Task<Result<ReviewMoneyResponse>> Handle(GetReviewMoneyQuery request, CancellationToken cancellationToken)
    {
        var user = await _users.GetByIdAsync(_userContext.RequireUserId(), cancellationToken);
        if (user is null)
        {
            return Result.Failure<ReviewMoneyResponse>(SettingsErrors.UserNotFound);
        }

        return Result.Success(await _kash.ReadAsync(user.Id.Value, DateTime.UtcNow, user.Timezone, cancellationToken) switch
        {
            KashWeekResult.Ok(var week) => new ReviewMoneyResponse(
                "ok", week, string.IsNullOrWhiteSpace(_options.WebUrl) ? null : _options.WebUrl),
            KashWeekResult.NeedsReconnect => new ReviewMoneyResponse("needs_reconnect"),
            KashWeekResult.Unavailable => new ReviewMoneyResponse("unavailable"),
            _ => new ReviewMoneyResponse("not_connected"),
        });
    }
}
