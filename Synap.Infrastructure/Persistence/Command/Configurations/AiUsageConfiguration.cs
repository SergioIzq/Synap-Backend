using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

/// <summary>optimizar-asistente design.md D4: una fila por usuario, día suyo y modelo.</summary>
public sealed class AiUsageConfiguration : IEntityTypeConfiguration<AiUsage>
{
    public void Configure(EntityTypeBuilder<AiUsage> builder)
    {
        builder.ToTable("ai_usage");
        builder.HasKey(u => new { u.UserId, u.Day, u.Model });

        builder.Property(u => u.UserId)
            .HasColumnName("user_id")
            .HasConversion(userId => userId.Value, value => UserId.CreateFromDatabase(value));

        builder.Property(u => u.Day).HasColumnName("day");
        builder.Property(u => u.Model).HasColumnName("model").HasColumnType("text");
        builder.Property(u => u.Requests).HasColumnName("requests").IsRequired();
        builder.Property(u => u.InputTokens).HasColumnName("input_tokens").IsRequired();
        builder.Property(u => u.CachedTokens).HasColumnName("cached_tokens").IsRequired();
        builder.Property(u => u.OutputTokens).HasColumnName("output_tokens").IsRequired();
        builder.Property(u => u.LimitTotal).HasColumnName("limit_total");
        builder.Property(u => u.LimitRemaining).HasColumnName("limit_remaining");
        builder.Property(u => u.LimitSeenAt).HasColumnName("limit_seen_at");
        builder.Property(u => u.LimitResetsAt).HasColumnName("limit_resets_at");

        // El consumo se va con la fila del usuario.
        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(u => u.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
