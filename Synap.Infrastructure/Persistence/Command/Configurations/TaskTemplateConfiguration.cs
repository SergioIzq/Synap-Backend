using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;
using System.Text.Json;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

/// <summary>plantillas-de-tareas design.md D1: las tareas de la plantilla van en un jsonb.</summary>
public sealed class TaskTemplateConfiguration : IEntityTypeConfiguration<TaskTemplate>
{
    internal static readonly ValueConverter<IReadOnlyList<TaskTemplateItem>, string> TasksConverter = new(
        tasks => Write(tasks), json => Read(json));

    // Los registros comparan su checklist por referencia: se compara lo que se guardaría.
    private static readonly ValueComparer<IReadOnlyList<TaskTemplateItem>> TasksComparer = new(
        (a, b) => Write(a) == Write(b), tasks => Write(tasks).GetHashCode(), tasks => tasks);

    private static string Write(IReadOnlyList<TaskTemplateItem>? tasks)
        => JsonSerializer.Serialize(tasks ?? [], JsonSerializerOptions.Web);

    private static IReadOnlyList<TaskTemplateItem> Read(string json)
        => JsonSerializer.Deserialize<List<TaskTemplateItem>>(json, JsonSerializerOptions.Web) ?? [];

    public void Configure(EntityTypeBuilder<TaskTemplate> builder)
    {
        builder.ToTable("task_templates");
        builder.HasKey(t => t.Id);

        builder.Property(t => t.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => TaskTemplateId.CreateFromDatabase(value));

        builder.Property(t => t.UserId)
            .HasColumnName("user_id")
            .IsRequired()
            .HasConversion(userId => userId.Value, value => UserId.CreateFromDatabase(value));

        builder.Property(t => t.Name).HasColumnName("name").HasMaxLength(TaskTemplate.MaxNameLength).IsRequired();
        builder.Property(t => t.Tasks)
            .HasColumnName("tasks")
            .HasColumnType("jsonb")
            .HasConversion(TasksConverter, TasksComparer)
            .IsRequired();
        builder.Property(t => t.FechaCreacion).HasColumnName("created_at").IsRequired();
        builder.Property(t => t.UpdatedAt).HasColumnName("updated_at").IsRequired();

        // Las plantillas se van con la fila del usuario (specs/plantillas-tareas).
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(t => t.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(t => t.UserId).HasDatabaseName("idx_task_templates_user_id");
    }
}
