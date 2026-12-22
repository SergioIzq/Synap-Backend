using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Synap.Application.Features.Settings;
using Synap.Domain;

namespace Synap.Application.Features.Assistant.Agent;

/// <summary>Guarda lo que ha gastado una pregunta en el día del usuario (optimizar-asistente design.md D4).</summary>
public sealed class AiUsageRecorder(IAiUsageRepository usage, IOptions<AiOptions> options, ILogger<AiUsageRecorder> logger)
{
    public async Task RecordAsync(Guid userId, string? timezone, string? groqModel, QuestionLlm llm)
    {
        if (llm.Spent is not { } spent)
        {
            return;
        }

        try
        {
            var today = DateOnly.FromDateTime(UserClock.ToLocal(DateTime.UtcNow, timezone));
            // Sin el token de la petición: si el usuario se ha ido, lo gastado ya está gastado.
            await usage.AddAsync(userId, today, groqModel ?? options.Value.DefaultGroqModel, spent, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // El consumo es información para el usuario: perderlo no puede costarle la respuesta.
            logger.LogWarning(ex, "No se ha podido guardar el consumo del asistente del usuario {UserId}", userId);
        }
    }
}
