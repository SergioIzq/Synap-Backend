using Synap.Domain;
using Synap.Shared.Application.Interfaces;

namespace Synap.Application.Features.Assistant.Agent;

/// <summary>
/// Las peticiones de generación de una pregunta (optimizar-asistente design.md D4 y D5): suma lo que
/// gastan y, si el proveedor rechaza una por límite de uso y se libera enseguida, espera y la repite
/// una sola vez por pregunta. Todos los caminos de una pregunta comparten la misma instancia.
/// </summary>
public sealed class QuestionLlm(IAiServiceClient aiServiceClient, string groqApiKey, string? groqModel)
{
    /// <summary>La espera más larga que merece la pena hacer con el usuario delante.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(10);

    private bool _waited;
    private int _requests;
    private long _input;
    private long _cached;
    private long _output;
    private LlmDailyLimit? _limit;

    /// <summary>Null si no hay nada que guardar.</summary>
    public AiUsageDelta? Spent
        => _requests == 0 && _limit is null ? null : new AiUsageDelta(_requests, _input, _cached, _output, _limit);

    public async Task<AgentStepResult> StepAsync(
        IReadOnlyList<AgentMessage> messages, IReadOnlyList<AgentTool>? tools, CancellationToken cancellationToken)
    {
        var result = await SendAsync();
        if (result.Status == AgentStepStatus.RateLimited && await WaitAsync(result.Call, cancellationToken))
        {
            result = await SendAsync();
        }

        return result;

        async Task<AgentStepResult> SendAsync()
        {
            var sent = await aiServiceClient.StepAsync(messages, tools, groqApiKey, groqModel, cancellationToken);
            // Una llamada a una herramienta mal formada también la ha generado el modelo.
            Count(sent.Call, sent.Status is AgentStepStatus.Ok or AgentStepStatus.ToolCallFailed);
            return sent;
        }
    }

    public async Task<AssistantAnswer> AskAsync(
        Guid userId,
        string question,
        AssistantScope? scope,
        IReadOnlyList<AssistantTurn> history,
        IReadOnlyList<string> memory,
        ActionsUnavailableReason actionsUnavailable,
        CancellationToken cancellationToken)
    {
        var answer = await SendAsync();
        if (answer.Status == AssistantAnswerStatus.RateLimited && await WaitAsync(answer.Call, cancellationToken))
        {
            answer = await SendAsync();
        }

        return answer.Status == AssistantAnswerStatus.RateLimited
            ? answer with { Answer = RateLimitedMessage(answer.Call) }
            : answer;

        async Task<AssistantAnswer> SendAsync()
        {
            var sent = await aiServiceClient.AskAsync(
                userId, question, groqApiKey, groqModel, scope, history, memory, actionsUnavailable, cancellationToken);
            Count(sent.Call, sent.Status == AssistantAnswerStatus.Ok);
            return sent;
        }
    }

    /// <summary>«…cuota de Groq. Podrás volver a intentarlo en unos 40 minutos.», redondeado hacia arriba.</summary>
    public static string RateLimitedMessage(LlmCallInfo? call)
    {
        if (call?.RetryAfter is not { } wait || wait <= TimeSpan.Zero)
        {
            return AssistantAnswer.RateLimitedMessage;
        }

        var when = wait.TotalSeconds <= 59
            ? Count(Math.Ceiling(wait.TotalSeconds), "segundo")
            : wait.TotalMinutes <= 59
                ? Count(Math.Ceiling(wait.TotalMinutes), "minuto")
                : Count(Math.Ceiling(wait.TotalHours), "hora");
        return $"Has alcanzado el límite de tu cuota de Groq. Podrás volver a intentarlo en {when}.";

        static string Count(double amount, string unit)
            => amount == 1 ? (unit == "hora" ? "una hora" : $"un {unit}") : $"{(unit == "hora" ? "unas" : "unos")} {amount:0} {unit}s";
    }

    private void Count(LlmCallInfo? call, bool generated)
    {
        // Una petición rechazada no ha generado nada, pero sus cabeceras dicen cuánto queda.
        if (generated)
        {
            _requests++;
        }

        if (call?.Usage is { } tokens)
        {
            _input += tokens.Input;
            _cached += tokens.Cached;
            _output += tokens.Output;
        }

        _limit = call?.Limits ?? _limit;
    }

    private async Task<bool> WaitAsync(LlmCallInfo? call, CancellationToken cancellationToken)
    {
        if (_waited || call?.RetryAfter is not { } wait || wait < TimeSpan.Zero || wait > MaxWait)
        {
            return false;
        }

        _waited = true;
        await Task.Delay(wait, cancellationToken);
        return true;
    }
}
