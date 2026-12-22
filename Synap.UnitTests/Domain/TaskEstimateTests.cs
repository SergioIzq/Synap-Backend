using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.UnitTests.Domain;

/// <summary>planificar-mi-dia 1.1: la duración estimada de una tarea.</summary>
public class TaskEstimateTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Monday14 = new(2026, 12, 14);
    private static readonly AreaId Area = AreaId.Create(Guid.NewGuid()).Value;

    [Theory]
    [InlineData(null)]
    [InlineData(15)]
    [InlineData(90)]
    [InlineData(720)]
    public void A_valid_estimate_is_kept(int? minutes)
        => Assert.Equal(minutes, WorkTask.Create(Area, "Demo", null, null, null, null, estimatedMinutes: minutes).Value.EstimatedMinutes);

    [Theory]
    [InlineData(-15)]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(735)]
    [InlineData(780)]
    public void An_invalid_estimate_is_rejected_and_changes_nothing(int minutes)
    {
        Assert.Equal(WorkTask.InvalidEstimate, WorkTask.Create(Area, "Demo", null, null, null, null, estimatedMinutes: minutes).Error);

        var task = WorkTask.Create(Area, "Demo", null, null, null, null, estimatedMinutes: 45).Value;
        var edited = task.Edit("Otro", null, null, null, null, null, Now, Monday14, minutes);

        Assert.Equal(WorkTask.InvalidEstimate, edited.Error);
        Assert.Equal(("Demo", 45), (task.Title, task.EstimatedMinutes));
    }

    [Fact]
    public void Editing_changes_and_removes_it()
    {
        var task = WorkTask.Create(Area, "Demo", null, null, null, null, estimatedMinutes: 45).Value;

        task.Edit("Demo", null, null, null, null, null, Now, Monday14, 60);
        Assert.Equal(60, task.EstimatedMinutes);

        task.Edit("Demo", null, null, null, null, null, Now, Monday14);
        Assert.Null(task.EstimatedMinutes);
    }

    [Fact]
    public void Changing_the_status_keeps_it_and_the_next_occurrence_has_it_too()
    {
        var task = WorkTask.Create(Area, "Informe", null, null, null, Monday14, recurrence: "weekly:0", estimatedMinutes: 45).Value;

        var next = task.ChangeStatus("done", Now, Monday14).Value.Next!;

        Assert.Equal(45, task.EstimatedMinutes);
        Assert.Equal(45, next.EstimatedMinutes);
    }
}
