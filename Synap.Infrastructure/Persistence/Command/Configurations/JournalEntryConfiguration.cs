using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

/// <summary>diario design.md D1: una fila por usuario y día.</summary>
public sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> builder)
    {
        builder.ToTable("journal_entries");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => JournalEntryId.CreateFromDatabase(value));

        builder.Property(e => e.UserId)
            .HasColumnName("user_id")
            .IsRequired()
            .HasConversion(userId => userId.Value, value => UserId.CreateFromDatabase(value));

        builder.Property(e => e.Day).HasColumnName("day").IsRequired();
        builder.Property(e => e.Text).HasColumnName("text").HasMaxLength(JournalEntry.MaxTextLength).IsRequired();
        builder.Property(e => e.Mood).HasColumnName("mood");
        builder.Property(e => e.FechaCreacion).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at").IsRequired();

        // El diario se va con la fila del usuario (specs/diario «El diario nunca cruza usuarios»).
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => new { e.UserId, e.Day }).IsUnique().HasDatabaseName("ux_journal_entries_user_id_day");
    }
}
