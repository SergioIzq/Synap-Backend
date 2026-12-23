using Microsoft.EntityFrameworkCore;
using Synap.Domain;
using Synap.Infrastructure.Persistence.Command;
using Synap.Infrastructure.Persistence.Data.Goals;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.UnitTests.Infrastructure;

/// <summary>objetivos-en-ambitos 1.3: el seguimiento de los enlaces de un objetivo ya guardado, sin base de datos.</summary>
public class GoalPersistenceTests
{
    private static SynapDbContext Context()
        => new(new DbContextOptionsBuilder<SynapDbContext>().UseNpgsql("Host=localhost;Database=no_connection").Options);

    [Fact]
    public void The_owned_tasks_query_is_translated_and_filters_by_owner()
    {
        using var context = Context();

        var sql = new GoalRepository(context).OwnedTasksQuery(Guid.NewGuid(), [Guid.NewGuid(), Guid.NewGuid()]).ToQueryString();

        Assert.Contains("INNER JOIN", sql);
        Assert.Contains("user_id = ", sql);
    }

    [Fact]
    public void The_kash_linked_query_leaves_out_achieved_and_unlinked_goals()
    {
        using var context = Context();

        var sql = new GoalRepository(context).KashLinkedQuery(Guid.NewGuid()).ToQueryString();

        Assert.Contains("kash_goal_id IS NOT NULL", sql);
        Assert.Contains("achieved_at IS NULL", sql);
    }

    [Fact]
    public void Replacing_the_tasks_of_a_saved_goal_only_inserts_and_deletes_the_links_that_change()
    {
        using var context = Context();
        var goal = Goal.Create(AreaId.CreateFromDatabase(Guid.NewGuid()), "tasks", "Lanzar", null, null, null, null, null).Value;
        var (stays, leaves, arrives) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        goal.SetTasks([stays, leaves]);
        context.Attach(goal);

        goal.SetTasks([stays, arrives]);
        context.ChangeTracker.DetectChanges();

        var states = context.ChangeTracker.Entries<GoalTask>().ToDictionary(e => e.Entity.TaskId.Value, e => e.State);
        Assert.Equal(EntityState.Unchanged, states[stays]);
        Assert.Equal(EntityState.Deleted, states[leaves]);
        Assert.Equal(EntityState.Added, states[arrives]);
        Assert.Equal(EntityState.Unchanged, context.Entry(goal).State);
    }
}
