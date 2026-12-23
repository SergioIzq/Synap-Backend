using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

/// <summary>objetivos-en-ambitos design.md D1: el objetivo y sus enlaces con tareas, sin tocar la tabla de tareas.</summary>
public sealed class GoalConfiguration : IEntityTypeConfiguration<Goal>
{
    public void Configure(EntityTypeBuilder<Goal> builder)
    {
        builder.ToTable("goals");
        builder.HasKey(g => g.Id);

        builder.Property(g => g.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => GoalId.CreateFromDatabase(value));

        builder.Property(g => g.AreaId)
            .HasColumnName("area_id")
            .IsRequired()
            .HasConversion(id => id.Value, value => AreaId.CreateFromDatabase(value));

        builder.Property(g => g.Title).HasColumnName("title").HasMaxLength(Goal.MaxTitleLength).IsRequired();
        builder.Property(g => g.Description).HasColumnName("description").HasMaxLength(Goal.MaxDescriptionLength);
        builder.Property(g => g.TargetDate).HasColumnName("target_date");
        builder.Property(g => g.Measure)
            .HasColumnName("measure")
            .HasMaxLength(10)
            .IsRequired()
            .HasConversion(m => GoalWire.ToWire(m), value => GoalWire.ParseMeasure(value)!.Value);
        builder.Property(g => g.StartValue).HasColumnName("start_value").HasPrecision(11, 2);
        builder.Property(g => g.CurrentValue).HasColumnName("current_value").HasPrecision(11, 2);
        builder.Property(g => g.TargetValue).HasColumnName("target_value").HasPrecision(11, 2);
        builder.Property(g => g.Unit).HasColumnName("unit").HasMaxLength(Goal.MaxUnitLength);
        builder.Property(g => g.AchievedAt).HasColumnName("achieved_at");
        builder.Property(g => g.KashGoalId).HasColumnName("kash_goal_id");
        builder.Property(g => g.KashSyncedAt).HasColumnName("kash_synced_at");

        builder.Property(g => g.FechaCreacion)
            .HasColumnName("created_at")
            .IsRequired()
            .ValueGeneratedOnAdd();
        builder.Property(g => g.FechaCreacion).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        // Un elemento con objetivos no se borra a mano (specs/ambitos); la cascada es para el borrado de la cuenta.
        builder.HasOne<Area>()
            .WithMany()
            .HasForeignKey(g => g.AreaId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.OwnsMany(g => g.Tasks, tasks =>
        {
            tasks.ToTable("goal_tasks");
            tasks.WithOwner().HasForeignKey("goal_id");
            tasks.Property(t => t.TaskId)
                .HasColumnName("task_id")
                .ValueGeneratedNever()
                .HasConversion(id => id.Value, value => WorkTaskId.CreateFromDatabase(value));
            tasks.HasKey("goal_id", nameof(GoalTask.TaskId));

            // Borrar la tarea la quita del objetivo (specs/objetivos «Tarea borrada»).
            tasks.HasOne<WorkTask>()
                .WithMany()
                .HasForeignKey(t => t.TaskId)
                .OnDelete(DeleteBehavior.Cascade);
            tasks.HasIndex(t => t.TaskId).HasDatabaseName("idx_goal_tasks_task_id");
        });
        builder.Navigation(g => g.Tasks).HasField("_tasks").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(g => g.AreaId).HasDatabaseName("idx_goals_area_id");
    }
}
