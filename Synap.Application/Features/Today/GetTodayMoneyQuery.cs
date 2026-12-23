using Microsoft.Extensions.Options;
using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using Synap.Application.Features.Kash;
using Synap.Application.Features.Settings;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Today;

/// <summary>
/// La sección «Dinero» de «Hoy» (specs/vista-hoy). Va aparte de <see cref="GetTodayQuery"/> para que
/// Kash no pueda retrasar las tareas (conexion-y-avisos-kash design.md D4).
/// </summary>
public sealed record GetTodayMoneyQuery : IQuery<TodayMoneyResponse>;

/// <summary><paramref name="Status"/>: not_connected, needs_reconnect, unavailable u ok. Solo «ok» lleva avisos.</summary>
public sealed record TodayMoneyResponse(string Status, KashNotices? Notices = null, string? WebUrl = null);

public sealed class GetTodayMoneyQueryHandler : IQueryHandler<GetTodayMoneyQuery, TodayMoneyResponse>
{
    private readonly IUserWriteRepository _users;
    private readonly KashNoticesReader _kash;
    private readonly IUserContext _userContext;
    private readonly KashOptions _options;

    public GetTodayMoneyQueryHandler(
        IUserWriteRepository users, KashNoticesReader kash, IUserContext userContext, IOptions<KashOptions> options)
    {
        _users = users;
        _kash = kash;
        _userContext = userContext;
        _options = options.Value;
    }

    public async Task<Result<TodayMoneyResponse>> Handle(GetTodayMoneyQuery request, CancellationToken cancellationToken)
    {
        var user = await _users.GetByIdAsync(_userContext.RequireUserId(), cancellationToken);
        if (user is null)
        {
            return Result.Failure<TodayMoneyResponse>(SettingsErrors.UserNotFound);
        }

        var money = await _kash.ReadAsync(user.Id.Value, DateTime.UtcNow, user.Timezone, cancellationToken: cancellationToken);
        return Result.Success(money switch
        {
            KashMoney.Ok(var notices) => new TodayMoneyResponse(
                "ok", notices, string.IsNullOrWhiteSpace(_options.WebUrl) ? null : _options.WebUrl),
            KashMoney.NeedsReconnect => new TodayMoneyResponse("needs_reconnect"),
            KashMoney.Unavailable => new TodayMoneyResponse("unavailable"),
            _ => new TodayMoneyResponse("not_connected"),
        });
    }
}
