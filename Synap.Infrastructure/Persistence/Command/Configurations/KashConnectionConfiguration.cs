using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Synap.Domain;
using Synap.Shared.Domain.ValueObjects.Ids;

namespace Synap.Infrastructure.Persistence.Command.Configurations;

public sealed class KashConnectionConfiguration : IEntityTypeConfiguration<KashConnection>
{
    public void Configure(EntityTypeBuilder<KashConnection> builder)
    {
        builder.ToTable("kash_connections");

        // La clave es el id del usuario: una conexión como mucho por usuario.
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id)
            .HasColumnName("user_id")
            .ValueGeneratedNever()
            .HasConversion(id => id.Value, value => UserId.CreateFromDatabase(value));

        builder.Property(c => c.TokenEncrypted).HasColumnName("token_encrypted").IsRequired();
        builder.Property(c => c.TokenLast4).HasColumnName("token_last4").HasMaxLength(4).IsRequired();
        builder.Property(c => c.ConnectedAt).HasColumnName("connected_at").IsRequired();
        builder.Property(c => c.NeedsReconnectSince).HasColumnName("needs_reconnect_since");
        builder.Property(c => c.InBriefing).HasColumnName("in_briefing").IsRequired();
        builder.Property(c => c.InAssistant).HasColumnName("in_assistant").IsRequired();

        builder.Property(c => c.FechaCreacion).HasColumnName("created_at").IsRequired().ValueGeneratedOnAdd();
        builder.Property(c => c.FechaCreacion).Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);

        // Borrar el usuario borra su conexión.
        builder.HasOne<User>()
            .WithOne()
            .HasForeignKey<KashConnection>(c => c.Id)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
