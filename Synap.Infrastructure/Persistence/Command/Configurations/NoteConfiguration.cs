using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

public sealed class NoteConfiguration : IEntityTypeConfiguration<Note>
{
    public void Configure(EntityTypeBuilder<Note> builder)
    {
        builder.ToTable("notes");
        builder.HasKey(n => n.Id);

        builder.Property(n => n.Id)
            .HasColumnName("id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => NoteId.CreateFromDatabase(value));

        builder.Property(n => n.UserId)
            .HasColumnName("user_id")
            .IsRequired()
            .HasConversion(userId => userId.Value, value => UserId.CreateFromDatabase(value));

        builder.Property(n => n.Type)
            .HasColumnName("note_type")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(n => n.Title).HasColumnName("title").HasMaxLength(200);

        // No column type conversion for Content: unlike Kash's varchar-length Value Objects,
        // notes/code snippets are unbounded free text - "text" stores the content exactly as
        // submitted (specs/knowledge-vault "preserving whitespace and indentation").
        builder.Property(n => n.Content).HasColumnName("content").HasColumnType("text").IsRequired();

        builder.Property(n => n.UpdatedAt).HasColumnName("updated_at").IsRequired();

        // Stored by name like note_type, and nullable: null means the note is material rather
        // than work, which is the default (note-status design.md Decision 1). No default value
        // and no backfill - nothing can infer the status of a note that already exists.
        builder.Property(n => n.Status)
            .HasColumnName("status")
            .HasConversion<string?>()
            .HasMaxLength(20);

        builder.Property(n => n.StatusChangedAt).HasColumnName("status_changed_at");

        // Borrar el elemento deja la nota sin elemento (specs/ambitos «Elemento vacío con notas»).
        builder.Property(n => n.AreaId)
            .HasColumnName("area_id")
            .HasConversion(areaId => areaId!.Value.Value, value => AreaId.CreateFromDatabase(value));

        builder.HasOne<Area>()
            .WithMany()
            .HasForeignKey(n => n.AreaId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(n => n.AreaId).HasDatabaseName("idx_notes_area_id").HasFilter("area_id IS NOT NULL");

        // Bandeja de entrada (bandeja-y-revision-semanal D1): por nombre, como note_type; null = fuera.
        builder.Property(n => n.InboxOrigin)
            .HasColumnName("inbox_origin")
            .HasConversion<string?>()
            .HasMaxLength(20);

        builder.HasIndex(n => n.UserId).HasDatabaseName("idx_notes_user_inbox").HasFilter("inbox_origin IS NOT NULL");

        builder.Property(n => n.LastViewedAt).HasColumnName("last_viewed_at");
        builder.Property(n => n.LastResurfacedAt).HasColumnName("last_resurfaced_at");

        builder.Property(n => n.FechaCreacion)
            .HasColumnName("created_at")
            .IsRequired()
            .ValueGeneratedOnAdd();

        builder.Property(n => n.FechaCreacion).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        builder.OwnsOne(n => n.Metadata, metadata =>
        {
            metadata.ToTable("notes"); // same table - owned type columns, not a separate one.
            metadata.Property(m => m.ExtractedTitle).HasColumnName("metadata_title").HasMaxLength(500);
            metadata.Property(m => m.ExtractedDescription).HasColumnName("metadata_description").HasMaxLength(1000);
            metadata.Property(m => m.ImageUrl).HasColumnName("metadata_image_url").HasMaxLength(2000);
        });

        builder.HasIndex(n => new { n.UserId, n.FechaCreacion }).HasDatabaseName("idx_notes_user_created");

        // The briefing's two status queries and the notes list's status filter both ask
        // "this user's notes with status in (...)", so the filter is where the index goes.
        builder.HasIndex(n => new { n.UserId, n.Status }).HasDatabaseName("idx_notes_user_status");

        builder.HasMany(n => n.Tags)
            .WithMany()
            .UsingEntity<Dictionary<string, object>>(
                "note_tags",
                join => join.HasOne<Tag>().WithMany().HasForeignKey("tag_id").OnDelete(DeleteBehavior.Cascade),
                join => join.HasOne<Note>().WithMany().HasForeignKey("note_id").OnDelete(DeleteBehavior.Cascade),
                join =>
                {
                    join.HasKey("note_id", "tag_id");
                    join.ToTable("note_tags");
                });
    }
}
