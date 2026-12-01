using DotNet.Testcontainers.Containers;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Erp.IntegrationTests;

internal static class IntegrationContainers
{
    public static Task<PostgreSqlContainer> StartPostgresAsync(string database) => StartAsync(
        new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase(database)
            .WithUsername("erp")
            .WithPassword("integration_only_password")
            .WithEnvironment("POSTGRES_INITDB_ARGS", "--auth-host=scram-sha-256")
            .Build());

    public static Task<PostgreSqlContainer> StartPostgresAsync(string database, bool withPgTrgm)
    {
        var builder = new PostgreSqlBuilder("postgres:18-alpine")
            .WithDatabase(database)
            .WithUsername("erp")
            .WithPassword("integration_only_password")
            .WithEnvironment("POSTGRES_INITDB_ARGS", "--auth-host=scram-sha-256");

        // Note: withPgTrgm parameter is kept for API compatibility but the extension
        // is created explicitly in tests that need it (via EnsurePgTrgmAsync after startup)
        // because Testcontainers 4.x doesn't support WithInitScript on PostgreSqlBuilder.

        return StartAsync(builder.Build());
    }

    public static async Task<TContainer> StartAsync<TContainer>(TContainer container) where TContainer : IContainer
    {
        // An unavailable Docker engine must fail the integration suite, never produce a passing no-op.
        // Each test owns a fresh disposable database; application connection strings are never used.
        using var startupTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await container.StartAsync(startupTimeout.Token);
            return container;
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Ensures the pg_trgm extension is created in the specified database.
    /// Call this after container startup and before running migrations that require trigram indexes.
    /// </summary>
    public static async Task EnsurePgTrgmAsync(PostgreSqlContainer container)
    {
        var connString = container.GetConnectionString();
        await using var conn = new NpgsqlConnection(connString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS pg_trgm;", conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
