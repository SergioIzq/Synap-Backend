using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Synap.Domain;
using Synap.Domain.Capture;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

/// <summary>captura-por-telegram design.md D3.</summary>
public sealed class TelegramCaptureConfiguration : IEntityTypeConfiguration<TelegramCapture>
{
    public void Configure(EntityTypeBuilder<TelegramCapture> builder)
    {
        builder.ToTable("capturas_telegram");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Id).HasColumnName("id").UseIdentityByDefaultColumn();

        builder.Property(c => c.UserId)
            .HasColumnName("user_id")
            .IsRequired()
            .HasConversion(userId => userId.Value, value => UserId.CreateFromDatabase(value));

        builder.Property(c => c.ChatId).HasColumnName("chat_id").HasMaxLength(64).IsRequired();
        builder.Property(c => c.UpdateMessageId).HasColumnName("update_message_id").IsRequired();
        builder.Property(c => c.Kind).HasColumnName("kind").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(c => c.TargetId).HasColumnName("target_id").IsRequired();
        builder.Property(c => c.ReminderId).HasColumnName("reminder_id");
        builder.Property(c => c.Undone).HasColumnName("undone").IsRequired();
        builder.Property(c => c.CreatedAt).HasColumnName("created_at").IsRequired();

        // Las capturas se van con la cuenta (specs/identity «Delete account»).
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(c => c.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // El reintento de Telegram trae el mismo mensaje del mismo chat: nunca dos capturas (D3).
        builder.HasIndex(c => new { c.ChatId, c.UpdateMessageId })
            .IsUnique()
            .HasDatabaseName("ux_capturas_telegram_chat_message");
    }
}
