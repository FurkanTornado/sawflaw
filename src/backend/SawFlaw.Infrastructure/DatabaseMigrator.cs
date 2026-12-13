using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace SawFlaw.Infrastructure;

public sealed class DatabaseMigrator(NpgsqlDataSource dataSource)
{
    private const int MigrationLockKey = 730031;
    private readonly Assembly _assembly = typeof(DatabaseMigrator).Assembly;

    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using (var history = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version text PRIMARY KEY,
                checksum text NOT NULL,
                applied_at timestamptz NOT NULL DEFAULT now()
            );
            """, connection))
        {
            await history.ExecuteNonQueryAsync(cancellationToken);
        }

        foreach (var resourceName in _assembly.GetManifestResourceNames()
                     .Where(name => name.Contains(".Migrations.", StringComparison.Ordinal) && name.EndsWith(".sql", StringComparison.Ordinal))
                     .OrderBy(name => name, StringComparer.Ordinal))
        {
            await using var stream = _assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Migration resource not found: {resourceName}");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var sql = await reader.ReadToEndAsync(cancellationToken);
            var version = resourceName.Split(".Migrations.", StringSplitOptions.None)[1][..^4];
            var checksum = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sql))).ToLowerInvariant();

            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key)", connection, transaction))
            {
                lockCommand.Parameters.AddWithValue("key", MigrationLockKey);
                await lockCommand.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var check = new NpgsqlCommand("SELECT checksum FROM schema_migrations WHERE version = @version", connection, transaction))
            {
                check.Parameters.AddWithValue("version", version);
                var existing = await check.ExecuteScalarAsync(cancellationToken);
                if (existing is string appliedChecksum)
                {
                    if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(appliedChecksum), Encoding.ASCII.GetBytes(checksum)))
                    {
                        throw new InvalidOperationException($"Applied migration {version} has changed; add a new migration instead.");
                    }

                    await transaction.CommitAsync(cancellationToken);
                    continue;
                }
            }

            await using (var migration = new NpgsqlCommand(sql, connection, transaction))
            {
                await migration.ExecuteNonQueryAsync(cancellationToken);
            }

            await using (var record = new NpgsqlCommand(
                "INSERT INTO schema_migrations(version, checksum) VALUES (@version, @checksum)", connection, transaction))
            {
                record.Parameters.AddWithValue("version", version);
                record.Parameters.AddWithValue("checksum", checksum);
                await record.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
    }
}
