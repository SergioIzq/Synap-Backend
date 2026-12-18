using Synap.Application.Features.Notes.Commands.QuickCapture;
using Synap.Domain;
using Synap.UnitTests.Features.Assistant;
using Synap.UnitTests.Features.Settings;

namespace Synap.UnitTests.Features.Inbox;

/// <summary>bandeja-y-revision-semanal 1.4 - specs/knowledge-vault «Quick capture lands in the inbox».</summary>
public class QuickCaptureInboxTests
{
    [Fact]
    public async Task A_quick_capture_enters_the_inbox_from_the_shortcut()
    {
        var notes = new FakeNoteRepository();
        var handler = new QuickCaptureCommandHandler(notes, new FakeUnitOfWork(), new FakeUserContext(Guid.NewGuid()), new NoopJobQueue());

        var result = await handler.Handle(new QuickCaptureCommand("https://ejemplo.com", null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        var note = Assert.Single(notes.All);
        Assert.Equal(NoteType.Bookmark, note.Type);
        Assert.Equal(InboxOrigin.Atajo, note.InboxOrigin);
    }
}
