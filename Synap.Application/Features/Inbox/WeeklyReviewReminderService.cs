using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SergioIzq.Domain.Kernel.Interfaces;
using Synap.Application.Features.Users;
using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Inbox;

/// <summary>
/// Un barrido del aviso semanal (specs/revision-semanal «Aviso semanal por Telegram»,
/// bandeja-y-revision-semanal D5). Lo llama el barrido del briefing en cada tick. La semana se da
/// por resuelta al enviar el aviso o al omitirlo porque la revisión ya está hecha; un envío fallido
/// o sin chat vinculado la deja abierta para el siguiente tick.
/// </summary>
public sealed class WeeklyReviewReminderService
{
    /// <summary>Tope por barrido, como el del briefing.</summary>
    public const int MaxPerSweep = 200;

    private readonly IUserWriteRepository _users;
    private readonly ReviewReader _reader;
    private readonly ITelegramSender _telegram;
    private readonly IUnitOfWork _unitOfWork;
    private readonly AppOptions _app;
    private readonly ILogger<WeeklyReviewReminderService> _logger;

    public WeeklyReviewReminderService(
        IUserWriteRepository users,
        ReviewReader reader,
        ITelegramSender telegram,
        IUnitOfWork unitOfWork,
        IOptions<AppOptions> app,
        ILogger<WeeklyReviewReminderService> logger)
    {
        _users = users;
        _reader = reader;
        _telegram = telegram;
        _unitOfWork = unitOfWork;
        _app = app.Value;
        _logger = logger;
    }

    /// <summary>Avisa a quien le toque en este instante; devuelve cuántos avisos salieron.</summary>
    public async Task<int> SweepAsync(DateTime nowUtc, CancellationToken cancellationToken = default)
    {
        if (!_telegram.IsEnabled)
        {
            return 0;
        }

        var candidates = await _users.ListWeeklyReviewReminderCandidatesAsync(MaxPerSweep, cancellationToken);
        var sent = 0;
        var changed = false;

        foreach (var user in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!user.IsWeeklyReviewReminderDue(nowUtc))
            {
                continue;
            }

            try
            {
                if (user.WeeklyReviewDoneThisWeek(nowUtc))
                {
                    user.MarkWeeklyReviewReminderResolved(nowUtc);
                    _users.Update(user);
                    changed = true;
                    continue;
                }

                // Sin chat no hay a quién enviar; la semana queda abierta por si lo vincula hoy.
                if (user.TelegramChatId is not { } chatId)
                {
                    continue;
                }

                var review = await _reader.BuildAsync(user, nowUtc, cancellationToken);
                if (!await _telegram.SendAsync(new TelegramMessage(chatId, Text(review, _app.PublicBaseUrl)), cancellationToken))
                {
                    _logger.LogWarning("No se pudo enviar el aviso semanal al usuario {UserId}; se reintentará", user.Id.Value);
                    continue;
                }

                user.MarkWeeklyReviewReminderResolved(nowUtc);
                _users.Update(user);
                changed = true;
                sent++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                // El fallo de uno no corta el aviso de los demás; su semana queda abierta.
                _logger.LogError(exception, "Falló el aviso semanal del usuario {UserId}", user.Id.Value);
            }
        }

        if (changed)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return sent;
    }

    /// <summary>El mensaje: los recuentos de cada paso y el enlace a la revisión. Sin texto del usuario.</summary>
    public static string Text(ReviewView review, string appBaseUrl)
        => $"""
            🗓️ <b>Hora de tu revisión semanal</b>

            📥 Bandeja: {review.Inbox.Total}
            ⏰ Tareas vencidas: {review.Overdue.Total}
            📅 Próximos 7 días: {review.Upcoming.Total}
            📝 Notas en curso o en pausa: {review.Notes.Total}

            <a href="{appBaseUrl.TrimEnd('/')}/app/revision">Empezar la revisión</a>
            """;
}
