using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

/// <summary>habitos design.md D1: el hábito y sus días marcados, que se borran con él.</summary>
public sealed class HabitConfiguration : IEntityTypeConfiguration<Habit>
{
    public void Configure(EntityTypeBuilder<Habit> builder)
    {
        builder.ToTable("habits");
        builder.HasKey(h => h.Id);

        builder.Property(h => h.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => HabitId.CreateFromDatabase(value));

        builder.Property(h => h.UserId)
            .HasColumnName("user_id")
            .IsRequired()
            .HasConversion(userId => userId.Value, value => UserId.CreateFromDatabase(value));

        builder.Property(h => h.Name).HasColumnName("name").HasMaxLength(Habit.MaxNameLength).IsRequired();
        builder.Property(h => h.Icon).HasColumnName("icon").HasMaxLength(40);
        builder.Property(h => h.Color).HasColumnName("color").HasMaxLength(20);
        builder.Property(h => h.DaysOfWeek).HasColumnName("days_of_week").IsRequired();
        builder.Property(h => h.StartTime).HasColumnName("start_time");
        builder.Property(h => h.DurationMinutes).HasColumnName("duration_minutes");
        builder.Property(h => h.CreatedOn).HasColumnName("created_on").IsRequired();
        builder.Property(h => h.ArchivedAt).HasColumnName("archived_at");

        builder.Property(h => h.FechaCreacion)
            .HasColumnName("created_at")
            .IsRequired()
            .ValueGeneratedOnAdd();
        builder.Property(h => h.FechaCreacion).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        builder.Ignore(h => h.Days);
        builder.Ignore(h => h.IsArchived);

        // Los hábitos se van con la fila del usuario, como los recordatorios (specs/identity «Delete account»).
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(h => h.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.OwnsMany(h => h.Checks, checks =>
        {
            checks.ToTable("habit_checks");
            checks.WithOwner().HasForeignKey("habit_id");
            checks.Property(c => c.Day).HasColumnName("day");
            checks.HasKey("habit_id", nameof(HabitCheck.Day));
        });
        builder.Navigation(h => h.Checks).HasField("_checks").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(h => h.UserId).HasDatabaseName("idx_habits_user_id");
    }
}
