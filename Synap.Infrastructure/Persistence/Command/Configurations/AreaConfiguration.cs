using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.Text.Json;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

/// <summary>ambitos-y-tareas design.md D1 a D3.</summary>
public sealed class AreaConfiguration : IEntityTypeConfiguration<Area>
{
    /// <summary>Los nombres de nivel como jsonb (design.md D1); null es «sin niveles».</summary>
    internal static readonly ValueConverter<List<string>?, string?> LevelNamesConverter = new(
        levels => levels == null ? null : JsonSerializer.Serialize(levels, (JsonSerializerOptions?)null),
        json => json == null ? null : JsonSerializer.Deserialize<List<string>>(json, (JsonSerializerOptions?)null));

    private static readonly ValueComparer<List<string>?> LevelNamesComparer = new(
        (a, b) => a == null ? b == null : b != null && a.SequenceEqual(b),
        levels => levels == null ? 0 : levels.Aggregate(0, (hash, level) => HashCode.Combine(hash, level.GetHashCode())),
        levels => levels == null ? null : levels.ToList());

    public void Configure(EntityTypeBuilder<Area> builder)
    {
        builder.ToTable("areas");
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => AreaId.CreateFromDatabase(value));

        builder.Property(a => a.UserId)
            .HasColumnName("user_id")
            .IsRequired()
            .HasConversion(userId => userId.Value, value => UserId.CreateFromDatabase(value));

        builder.Property(a => a.ParentId)
            .HasColumnName("parent_id")
            .HasConversion(id => id!.Value.Value, value => AreaId.CreateFromDatabase(value));

        builder.Property(a => a.Name).HasColumnName("name").HasMaxLength(Area.MaxNameLength).IsRequired();
        builder.Property(a => a.NameKey).HasColumnName("name_key").HasMaxLength(Area.MaxNameLength).IsRequired();
        builder.Property(a => a.Kind).HasColumnName("kind").HasMaxLength(Area.MaxKindLength);
        builder.Property(a => a.Color).HasColumnName("color").HasMaxLength(20);
        builder.Property(a => a.Icon).HasColumnName("icon").HasMaxLength(40);
        builder.Property(a => a.ArchivedAt).HasColumnName("archived_at");
        builder.Property(a => a.Position).HasColumnName("position").IsRequired();

        builder.Ignore(a => a.LevelNames);
        builder.Property<List<string>?>("_levelNames")
            .HasField("_levelNames")
            .UsePropertyAccessMode(PropertyAccessMode.Field)
            .HasColumnName("level_names")
            .HasColumnType("jsonb")
            .HasConversion(LevelNamesConverter, LevelNamesComparer);

        builder.Property(a => a.FechaCreacion)
            .HasColumnName("created_at")
            .IsRequired()
            .ValueGeneratedOnAdd();

        builder.Property(a => a.FechaCreacion).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        // Los elementos se borran de forma explícita al borrar la cuenta (UserWriteRepository), antes
        // que la fila del usuario; la cascada cubre lo que quede.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(a => a.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // Sin cascada: borrar un elemento con hijos está prohibido por la regla de negocio
        // (specs/ambitos «Borrar un elemento vacío»). NO ACTION y no RESTRICT para que un único
        // DELETE de todos los elementos de un usuario pueda borrar padres e hijos a la vez: NO
        // ACTION se comprueba al final de la sentencia.
        builder.HasOne<Area>()
            .WithMany()
            .HasForeignKey(a => a.ParentId)
            .OnDelete(DeleteBehavior.NoAction);

        // Unicidad entre hermanos sin distinguir mayúsculas ni acentos; NULLS NOT DISTINCT para que
        // dos ámbitos (parent_id null) tampoco puedan llamarse igual (design.md D1).
        builder.HasIndex(a => new { a.UserId, a.ParentId, a.NameKey })
            .IsUnique()
            .AreNullsDistinct(false)
            .HasDatabaseName("ux_areas_user_parent_name");

        builder.HasIndex(a => new { a.UserId, a.ParentId }).HasDatabaseName("idx_areas_user_parent");
    }
}

/// <summary>ambitos-y-tareas design.md D4.</summary>
public sealed class WorkTaskConfiguration : IEntityTypeConfiguration<WorkTask>
{
    public void Configure(EntityTypeBuilder<WorkTask> builder)
    {
        builder.ToTable("tasks");
        builder.HasKey(t => t.Id);

        builder.Property(t => t.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => WorkTaskId.CreateFromDatabase(value));

        builder.Property(t => t.AreaId)
            .HasColumnName("area_id")
            .IsRequired()
            .HasConversion(id => id.Value, value => AreaId.CreateFromDatabase(value));

        builder.Property(t => t.Title).HasColumnName("title").HasMaxLength(WorkTask.MaxTitleLength).IsRequired();
        builder.Property(t => t.Description).HasColumnName("description").HasColumnType("text");
        builder.Property(t => t.Status).HasColumnName("status").HasConversion<short>().IsRequired();
        builder.Property(t => t.Priority).HasColumnName("priority").HasConversion<short>().IsRequired();
        builder.Property(t => t.DueDate).HasColumnName("due_date");

        builder.Property(t => t.Recurrence)
            .HasColumnName("recurrence")
            .HasMaxLength(Recurrence.MaxLength)
            .HasConversion(ReminderConfiguration.RecurrenceConverter);
        builder.Property(t => t.EstimatedMinutes).HasColumnName("estimated_minutes").HasConversion<short?>();
        builder.Property(t => t.CompletedAt).HasColumnName("completed_at");
        builder.Property(t => t.UpdatedAt).HasColumnName("updated_at").IsRequired();

        // Bandeja de entrada (bandeja-y-revision-semanal D1), por nombre como en notes; null = fuera.
        builder.Property(t => t.InboxOrigin)
            .HasColumnName("inbox_origin")
            .HasConversion<string?>()
            .HasMaxLength(20);

        builder.HasIndex(t => t.AreaId).HasDatabaseName("idx_tasks_area_inbox").HasFilter("inbox_origin IS NOT NULL");

        builder.Ignore(t => t.ChecklistDone);
        builder.Ignore(t => t.Checklist);

        builder.Property(t => t.FechaCreacion)
            .HasColumnName("created_at")
            .IsRequired()
            .ValueGeneratedOnAdd();

        builder.Property(t => t.FechaCreacion).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        builder.HasMany<ChecklistItem>("_items")
            .WithOne()
            .HasForeignKey(i => i.TaskId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation("_items").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Un elemento con tareas no se puede borrar (specs/ambitos); la regla de negocio lo
        // comprueba antes para dar el mensaje en español, y la base lo garantiza.
        builder.HasOne<Area>()
            .WithMany()
            .HasForeignKey(t => t.AreaId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(t => new { t.AreaId, t.Status }).HasDatabaseName("idx_tasks_area_status");

        // La vista Calendario pide las tareas por fecha límite (design.md D9).
        builder.HasIndex(t => t.DueDate)
            .HasDatabaseName("idx_tasks_due_date")
            .HasFilter("due_date IS NOT NULL");
    }
}

public sealed class ChecklistItemConfiguration : IEntityTypeConfiguration<ChecklistItem>
{
    public void Configure(EntityTypeBuilder<ChecklistItem> builder)
    {
        builder.ToTable("task_checklist_items");
        builder.HasKey(i => i.Id);

        builder.Property(i => i.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => ChecklistItemId.CreateFromDatabase(value));

        builder.Property(i => i.TaskId)
            .HasColumnName("task_id")
            .IsRequired()
            .HasConversion(id => id.Value, value => WorkTaskId.CreateFromDatabase(value));

        builder.Property(i => i.Text).HasColumnName("text").HasMaxLength(ChecklistItem.MaxTextLength).IsRequired();
        builder.Property(i => i.Done).HasColumnName("done").IsRequired();
        builder.Property(i => i.Position).HasColumnName("position").IsRequired();

        builder.Property(i => i.FechaCreacion)
            .HasColumnName("created_at")
            .IsRequired()
            .ValueGeneratedOnAdd();

        builder.Property(i => i.FechaCreacion).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        builder.HasIndex(i => new { i.TaskId, i.Position }).HasDatabaseName("idx_task_checklist_items_task_position");
    }
}
