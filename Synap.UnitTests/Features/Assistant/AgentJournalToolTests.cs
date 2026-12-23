using Synap.Application.Features.Assistant.Agent;
using Synap.Domain;
using Synap.UnitTests.Features.Journal;
using Synap.UnitTests.Features.Memory;
using Synap.UnitTests.Features.Settings;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Synap.UnitTests.Features.Assistant;

/// <summary>diario 1.7: la herramienta <c>read_journal</c> (specs/ai-assistant «Consultar el diario desde la conversación global»).</summary>
public class AgentJournalToolTests
{
    private const string Madrid = "Europe/Madrid";
    private static readonly Guid Me = Guid.NewGuid();
    private static readonly DateOnly Today = DateOnly.FromDateTime(UserClock.ToLocal(DateTime.UtcNow, Madrid));

    private readonly FakeAiServiceClient _ai = new();
    private readonly FakeJournalRepository _journal = new();
    private readonly AssistantAgent _agent;

    public AgentJournalToolTests()
        => _agent = new AssistantAgent(
            _ai, new DispatchingSender(null!, null!, null!), new NotesView(new FakeNoteRepository()), new Briefing.FakeCalendarReader(), _journal, new FakeAreaNodes(), new FakePendingTasks(), new Kash.KashWorld().Finances(), new RecordingLogger<AssistantAgent>());

    private async Task<(AgentOutcome Outcome, JsonNode Result)> ReadAsync(object arguments)
    {
        _ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, null, [new AgentToolCall("c1", AgentTools.ReadJournal, JsonSerializer.SerializeToElement(arguments))]));
        _ai.Steps.Enqueue(new AgentStepResult(AgentStepStatus.Ok, "Respuesta.", []));
        var outcome = await _agent.RunAsync(Me, "¿qué hice?", [], [], "gsk_me", "capable/model", default, Madrid);
        return (outcome, JsonNode.Parse(_ai.StepCalls[1].Messages.Single(m => m.Role == "tool").Content!)!);
    }

    [Fact]
    public async Task Yesterday_reads_only_my_entry_of_that_day_and_shows_the_action_without_its_text()
    {
        _journal.Write(Me, Today.AddDays(-1), "Fui al dentista", JournalMood.Bad);
        _journal.Write(Me, Today.AddDays(-2), "Otro día");
        _journal.Write(Guid.NewGuid(), Today.AddDays(-1), "De otra persona");

        var (outcome, result) = await ReadAsync(new { range = "ayer" });

        var entry = Assert.Single(result["entries"]!.AsArray())!;
        Assert.Equal("Fui al dentista", (string?)entry["text"]);
        Assert.Equal("bad", (string?)entry["mood"]);
        Assert.False((bool)result["partial"]!);

        var action = Assert.Single(outcome.Answer!.Actions);
        Assert.Equal(AssistantActionType.JournalRead, action.Type);
        Assert.StartsWith("Diario consultado: ", action.Text);
        Assert.DoesNotContain("dentista", action.Text);
        Assert.Null(action.NoteId);
    }

    [Fact]
    public async Task Words_alone_look_through_the_whole_diary()
    {
        _journal.Write(Me, Today.AddYears(-3), "Fui al dentista");

        var (outcome, result) = await ReadAsync(new { query = "dentista" });

        Assert.Single(result["entries"]!.AsArray());
        Assert.Equal((Me, null, null, "dentista"), Assert.Single(_journal.Reads));
        Assert.Equal("Diario consultado: «dentista»", Assert.Single(outcome.Answer!.Actions).Text);
    }

    [Fact]
    public async Task A_period_not_understood_reads_nothing_without_words_and_everything_with_them()
    {
        var (outcome, result) = await ReadAsync(new { range = "cuando estuve en Roma" });

        Assert.Equal("unknown_range", (string?)result["error"]);
        Assert.Empty(_journal.Reads);
        Assert.Empty(outcome.Answer!.Actions);
    }

    [Fact]
    public async Task A_period_not_understood_with_words_says_so()
    {
        var (_, result) = await ReadAsync(new { range = "cuando estuve en Roma", query = "Coliseo" });

        Assert.Contains("todo el diario", (string?)result["say"]);
        Assert.Empty(result["entries"]!.AsArray());
    }

    [Fact]
    public async Task Too_many_entries_keep_the_most_recent_and_say_partial()
    {
        for (var i = 0; i < 40; i++) _journal.Write(Me, Today.AddDays(-i), $"Día {i}");

        var (_, result) = await ReadAsync(new { range = "últimos 40 días" });

        var entries = result["entries"]!.AsArray();
        Assert.Equal(AgentTools.MaxJournalEntries, entries.Count);
        Assert.Equal("Día 0", (string?)entries[0]!["text"]);
        Assert.True((bool)result["partial"]!);
    }

    [Fact]
    public async Task Too_much_text_is_cut_and_says_partial()
    {
        for (var i = 0; i < 3; i++) _journal.Write(Me, Today.AddDays(-i), new string('a', 8_000));

        var (_, result) = await ReadAsync(new { range = "últimos 3 días" });

        var texts = result["entries"]!.AsArray().Select(e => (string)e!["text"]!).ToList();
        Assert.Equal([8_000, 4_001], texts.Select(t => t.Length));
        Assert.True((bool)result["partial"]!);
    }

    [Fact]
    public void The_label_shows_the_year_only_when_it_is_not_the_current_one()
    {
        var today = new DateOnly(2026, 12, 22);

        Assert.Equal(
            "Diario consultado: del 14 al 20 de diciembre",
            AssistantAgent.JournalReadLabel(new JournalRange(new(2026, 12, 14), new(2026, 12, 20)), null, today));
        Assert.Equal(
            "Diario consultado: del 1 al 30 de noviembre de 2025 («dentista»)",
            AssistantAgent.JournalReadLabel(new JournalRange(new(2025, 11, 1), new(2025, 11, 30)), "dentista", today));
    }

    [Fact]
    public void The_prompt_says_the_diary_is_read_only_and_there_is_no_tool_to_write_it()
    {
        Assert.Contains("read_journal only when", AgentPrompt.Instructions);
        Assert.Contains("Diario page", AgentPrompt.Instructions);
        Assert.Single(AgentTools.All, t => t.Name.Contains("journal"));
    }
}
