using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Synap.Infrastructure.Persistence.Command;
using Xunit;

namespace Synap.IntegrationTests;

/// <summary>
/// vista-hoy tarea 1.1: el paso de datos de la migración que cambia la clasificación
/// Personal/Trabajo por un ámbito (design.md D6). Se migra una base propia hasta la migración
/// anterior, se siembra con SQL contra ese esquema y se aplica la nueva.
/// </summary>
[Collection(PostgresCollection.Name)]
public class CalendarAreaMigrationTests
{
    private const string BeforeAreas = "20261204110501_AddTelegramCaptures";

    private readonly PostgresFixture _fixture;

    public CalendarAreaMigrationTests(PostgresFixture fixture) => _fixture = fixture;

    [Fact]
    public async Task Work_calendars_link_to_a_root_area_called_trabajo_and_the_rest_stay_without_one()
    {
        var connectionString = await FreshDatabaseAsync();
        await using var context = new SynapDbContext(
            new DbContextOptionsBuilder<SynapDbContext>().UseNpgsql(connectionString).Options);
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync(BeforeAreas);

        var user = Guid.NewGuid();
        var trabajo = Guid.NewGuid();
        var archivedPersonal = Guid.NewGuid();
        var work = Guid.NewGuid();
        var personal = Guid.NewGuid();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var seed = new NpgsqlCommand(
                """
                INSERT INTO users (id, email, password_hash, security_stamp, created_at)
                VALUES (@user, 'migracion@example.test', 'x', 'x', now());

                INSERT INTO calendar_connections (user_id, provider, account_label, calendar_ref, credentials_encrypted, connected_at, created_at)
                VALUES (@user, 'caldav', 'cuenta', 'https://dav.example.test/', 'x', now(), now());

                -- «Trabajo» con tilde y mayúsculas distintas sigue casando por name_key; el «Personal»
                -- archivado no cuenta, así que el calendario personal se queda sin ámbito.
                INSERT INTO areas (id, user_id, parent_id, name, name_key, position, created_at)
                VALUES (@trabajo, @user, NULL, 'Trabajo', 'trabajo', 0, now());
                INSERT INTO areas (id, user_id, parent_id, name, name_key, position, archived_at, created_at)
                VALUES (@archived, @user, NULL, 'Personal', 'personal', 1, now(), now());

                INSERT INTO calendars (id, user_id, href, display_name, scope, enabled, created_at)
                VALUES (@work, @user, 'https://dav.example.test/work/', 'Oficina', 'work', true, now()),
                       (@personal, @user, 'https://dav.example.test/home/', 'Casa', 'personal', true, now());
                """,
                connection);
            seed.Parameters.AddWithValue("user", user);
            seed.Parameters.AddWithValue("trabajo", trabajo);
            seed.Parameters.AddWithValue("archived", archivedPersonal);
            seed.Parameters.AddWithValue("work", work);
            seed.Parameters.AddWithValue("personal", personal);
            await seed.ExecuteNonQueryAsync();
        }

        await migrator.MigrateAsync();

        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync();
            await using var read = new NpgsqlCommand("SELECT id, area_id FROM calendars", connection);
            var linked = new Dictionary<Guid, Guid?>();
            await using (var reader = await read.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                {
                    linked[reader.GetGuid(0)] = reader.IsDBNull(1) ? null : reader.GetGuid(1);
                }
            }

            Assert.Equal(trabajo, linked[work]);
            Assert.Null(linked[personal]);

            await using var column = new NpgsqlCommand(
                "SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'calendars' AND column_name = 'scope'",
                connection);
            Assert.Equal(0L, (long)(await column.ExecuteScalarAsync())!);
        }
    }

    /// <summary>Una base vacía en el mismo contenedor, para no tocar la que comparten los demás tests.</summary>
    private async Task<string> FreshDatabaseAsync()
    {
        var name = "synap_migration_" + Guid.NewGuid().ToString("N")[..12];
        await using (var admin = new NpgsqlConnection(_fixture.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await create.ExecuteNonQueryAsync();
        }

        return new NpgsqlConnectionStringBuilder(_fixture.ConnectionString) { Database = name }.ConnectionString;
    }
}
