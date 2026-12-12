using Microsoft.EntityFrameworkCore;
using Synap.Infrastructure.Persistence.Command;

namespace Synap.UnitTests.Infrastructure;

/// <summary>
/// Las migraciones se escriben a veces a mano. Si el snapshot no coincide con el modelo, EF se
/// niega a migrar al arrancar; esta comprobación no necesita base de datos.
/// </summary>
public class MigrationSnapshotTests
{
    // Como en Program.cs: sin él, todas las fechas saldrían como «timestamp with time zone».
    static MigrationSnapshotTests() => AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

    [Fact]
    public void The_model_has_no_changes_missing_from_the_migrations()
    {
        var options = new DbContextOptionsBuilder<SynapDbContext>()
            .UseNpgsql("Host=localhost;Database=snapshot_check")
            .Options;
        using var context = new SynapDbContext(options);

        Assert.False(context.Database.HasPendingModelChanges());
    }
}
