using SergioIzq.Application.Kernel.Interfaces;
using SergioIzq.Application.Kernel.Messaging;
using SergioIzq.Domain.Kernel.Abstractions.Results;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Domain;
using Synap.Shared.Application;

namespace Synap.Application.Features.Settings.Commands;

/// <summary>
/// Activa o apaga el aviso de la revisión semanal del usuario que lo pide, con su día (0 domingo a
/// 6 sábado) y su hora local (specs/revision-semanal). Apagarlo conserva el día y la hora.
/// </summary>
public sealed record SetWeeklyReviewReminderCommand(bool Enabled, int? Day, int? Hour) : ICommand<WeeklyReviewSettingsResponse>;

public sealed class SetWeeklyReviewReminderCommandHandler : ICommandHandler<SetWeeklyReviewReminderCommand, WeeklyReviewSettingsResponse>
{
    private readonly IUserWriteRepository _userWriteRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserContext _userContext;

    public SetWeeklyReviewReminderCommandHandler(IUserWriteRepository userWriteRepository, IUnitOfWork unitOfWork, IUserContext userContext)
    {
        _userWriteRepository = userWriteRepository;
        _unitOfWork = unitOfWork;
        _userContext = userContext;
    }

    public async Task<Result<WeeklyReviewSettingsResponse>> Handle(SetWeeklyReviewReminderCommand request, CancellationToken cancellationToken)
    {
        var user = await _userWriteRepository.GetByIdAsync(_userContext.RequireUserId(), cancellationToken);
        if (user is null)
        {
            return Result.Failure<WeeklyReviewSettingsResponse>(SettingsErrors.UserNotFound);
        }

        var day = request.Day is { } d and >= 0 and <= 6 ? (DayOfWeek?)d : null;
        if ((request.Day is not null && day is null) || !user.SetWeeklyReviewReminder(request.Enabled, day, request.Hour))
        {
            return Result.Failure<WeeklyReviewSettingsResponse>(SettingsErrors.WeeklyReviewReminderInvalid);
        }

        _userWriteRepository.Update(user);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(WeeklyReviewSettingsResponse.From(user));
    }
}
