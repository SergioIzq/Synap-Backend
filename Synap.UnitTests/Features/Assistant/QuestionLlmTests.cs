using Synap.Application.Features.Assistant.Agent;
using Synap.Domain;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Assistant;

/// <summary>optimizar-asistente 1.5 y 1.6: lo que gasta una pregunta y la espera ante el límite de uso.</summary>
public class QuestionLlmTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private readonly FakeAiServiceClient _ai = new();
    private readonly QuestionLlm _llm;

    public QuestionLlmTests() => _llm = new QuestionLlm(_ai, "gsk_me", null);

    private static AgentStepResult Ok(LlmCallInfo? call = null) => new(AgentStepStatus.Ok, "hola", []) { Call = call };

    private static AgentStepResult Limited(double? seconds)
        => AgentStepResult.Failed(AgentStepStatus.RateLimited) with
        {
            Call = new LlmCallInfo(RetryAfter: seconds is { } s ? TimeSpan.FromSeconds(s) : null),
        };

    private Task<AgentStepResult> StepAsync(CancellationToken cancellationToken = default)
        => _llm.StepAsync([AgentMessage.User("hola")], null, cancellationToken);

    private Task<AssistantAnswer> AskAsync()
        => _llm.AskAsync(Guid.NewGuid(), "¿qué?", null, [], [], ActionsUnavailableReason.Scope, default);

    [Fact]
    public async Task A_short_limit_is_waited_out_and_the_same_request_repeated()
    {
        _ai.Steps.Enqueue(Limited(0.05));
        _ai.Steps.Enqueue(Ok());

        var result = await StepAsync();

        Assert.Equal(AgentStepStatus.Ok, result.Status);
        Assert.Equal(2, _ai.StepCalls.Count);
        Assert.Equal(1, _llm.Spent!.Requests);
    }

    [Theory]
    [InlineData(10.5)]
    [InlineData(2400.0)]
    [InlineData(null)]
    public async Task A_long_or_unknown_limit_is_not_waited_out(double? seconds)
    {
        _ai.Steps.Enqueue(Limited(seconds));

        var result = await StepAsync().WaitAsync(TimeSpan.FromSeconds(3));

        Assert.Equal(AgentStepStatus.RateLimited, result.Status);
        Assert.Single(_ai.StepCalls);
        Assert.Null(_llm.Spent);
    }

    [Fact]
    public async Task Only_one_wait_per_question_across_its_requests()
    {
        _ai.Steps.Enqueue(Limited(0.02));
        _ai.Steps.Enqueue(Ok());
        _ai.Steps.Enqueue(Limited(0.02));
        _ai.Steps.Enqueue(Ok());

        await StepAsync();
        var second = await StepAsync();

        Assert.Equal(AgentStepStatus.RateLimited, second.Status);
        Assert.Equal(3, _ai.StepCalls.Count);
    }

    [Fact]
    public async Task A_scoped_question_waits_too_and_says_when_to_try_again()
    {
        _ai.Answers.Enqueue(AssistantAnswer.Failed("m", AssistantAnswerStatus.RateLimited) with { Call = new(RetryAfter: TimeSpan.FromMilliseconds(20)) });
        _ai.Answers.Enqueue(AssistantAnswer.Failed("m", AssistantAnswerStatus.RateLimited) with { Call = new(RetryAfter: TimeSpan.FromMinutes(39.2)) });

        var answer = await AskAsync();

        Assert.Equal(2, _ai.AskCalls.Count);
        Assert.Equal(AssistantAnswerStatus.RateLimited, answer.Status);
        Assert.Contains("unos 40 minutos", answer.Answer);
    }

    [Fact]
    public async Task Leaving_cancels_the_wait()
    {
        _ai.Steps.Enqueue(Limited(9));
        using var gone = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StepAsync(gone.Token).WaitAsync(TimeSpan.FromSeconds(3)));

        Assert.Single(_ai.StepCalls);
    }

    [Theory]
    [InlineData(1, "un segundo")]
    [InlineData(12.2, "unos 13 segundos")]
    [InlineData(59.5, "un minuto")]
    [InlineData(61, "unos 2 minutos")]
    [InlineData(2400, "unos 40 minutos")]
    [InlineData(3590, "una hora")]
    [InlineData(3700, "unas 2 horas")]
    public void The_message_says_when_to_try_again_rounded_up(double seconds, string expected)
        => Assert.EndsWith($"en {expected}.", QuestionLlm.RateLimitedMessage(new(RetryAfter: TimeSpan.FromSeconds(seconds))));

    [Fact]
    public void Without_a_moment_the_message_is_the_usual_one()
        => Assert.Equal(AssistantAnswer.RateLimitedMessage, QuestionLlm.RateLimitedMessage(new()));

    [Fact]
    public async Task Requests_tokens_and_the_last_limit_are_added_up()
    {
        var last = new LlmDailyLimit(1000, 987, Now, Now.AddMinutes(3));
        _ai.Steps.Enqueue(Ok(new(new LlmTokens(100, 20, 5), new LlmDailyLimit(1000, 988, Now, Now.AddMinutes(1)))));
        _ai.Steps.Enqueue(AgentStepResult.Failed(AgentStepStatus.ToolCallFailed));
        _ai.Answers.Enqueue(new AssistantAnswer("a", [], true, AssistantAnswerStatus.Ok) { Call = new(new LlmTokens(200, 0, 30), last) });

        await StepAsync();
        await StepAsync();
        await AskAsync();

        Assert.Equal(new AiUsageDelta(3, 300, 20, 35, last), _llm.Spent);
    }

    [Fact]
    public async Task What_never_reached_the_model_is_not_counted()
    {
        _ai.Steps.Enqueue(AgentStepResult.Failed(AgentStepStatus.ToolsUnsupported));
        _ai.Steps.Enqueue(AgentStepResult.Failed(AgentStepStatus.Unavailable));
        _ai.Answers.Enqueue(AssistantAnswer.Failed("nada", AssistantAnswerStatus.NoRelevantNotes));

        await StepAsync();
        await StepAsync();
        await AskAsync();

        Assert.Null(_llm.Spent);
    }
}
