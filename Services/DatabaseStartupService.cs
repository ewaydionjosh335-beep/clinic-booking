using ClinicBooking.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record MigrationStartupResult(IReadOnlyList<string> AppliedMigrations, string? BackupFilePath);

public static class DatabaseStartupService
{
    public static bool TryGetDatabaseFilePath(string connectionString, string contentRootPath, out string fullPath)
    {
        var csb = new SqliteConnectionStringBuilder(connectionString);
        var dataSource = csb.DataSource;

        if (string.IsNullOrWhiteSpace(dataSource) ||
            string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase) ||
            csb.Mode == SqliteOpenMode.Memory ||
            dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            fullPath = string.Empty;
            return false;
        }

        fullPath = Path.IsPathRooted(dataSource)
            ? Path.GetFullPath(dataSource)
            : Path.GetFullPath(Path.Combine(contentRootPath, dataSource));
        return true;
    }

    public static string ResolveConnectionString(string connectionString, string contentRootPath)
    {
        if (!TryGetDatabaseFilePath(connectionString, contentRootPath, out var fullPath))
        {
            return connectionString;
        }

        var csb = new SqliteConnectionStringBuilder(connectionString)
        {
            DataSource = fullPath
        };
        return csb.ToString();
    }

    public static async Task<string> BackupSqliteDatabaseAsync(
        string databaseFilePath,
        ClinicClock clock,
        string? backupDirectory = null,
        string label = "backup",
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(databaseFilePath))
        {
            throw new FileNotFoundException("Database file not found for backup.", databaseFilePath);
        }

        var parentDir = Path.GetDirectoryName(databaseFilePath)
            ?? throw new InvalidOperationException($"Could not determine directory for database path '{databaseFilePath}'.");
        var targetDir = string.IsNullOrWhiteSpace(backupDirectory)
            ? Path.Combine(parentDir, "backups")
            : backupDirectory;
        Directory.CreateDirectory(targetDir);

        var baseName = Path.GetFileNameWithoutExtension(databaseFilePath);
        var extension = Path.GetExtension(databaseFilePath);
        if (string.IsNullOrEmpty(extension))
        {
            extension = ".db";
        }

        var safeLabel = string.IsNullOrWhiteSpace(label) ? "backup" : label.Trim();
        var timestamp = clock.UtcNow.ToString("yyyyMMdd-HHmmssfff");
        var backupPath = Path.Combine(targetDir, $"{baseName}-{safeLabel}-{timestamp}Z{extension}");
        var suffix = 1;
        while (File.Exists(backupPath))
        {
            backupPath = Path.Combine(targetDir, $"{baseName}-{safeLabel}-{timestamp}Z-{suffix}{extension}");
            suffix++;
        }

        var sourceCsb = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        };

        var destCsb = new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        };

        await using var source = new SqliteConnection(sourceCsb.ToString());
        await source.OpenAsync(cancellationToken);

        await using var destination = new SqliteConnection(destCsb.ToString());
        await destination.OpenAsync(cancellationToken);

        source.BackupDatabase(destination);
        return backupPath;
    }

    public static async Task<MigrationStartupResult> MigrateWithBackupAsync(
        IServiceProvider services,
        string resolvedConnectionString,
        string contentRootPath,
        CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<ClinicClock>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseStartupService");

        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        if (pending.Count == 0)
        {
            return new MigrationStartupResult([], null);
        }

        string? backupPath = null;
        if (db.Database.IsSqlite() && TryGetDatabaseFilePath(resolvedConnectionString, contentRootPath, out var dbFilePath))
        {
            var dbDir = Path.GetDirectoryName(dbFilePath);
            if (!string.IsNullOrEmpty(dbDir))
            {
                Directory.CreateDirectory(dbDir);
            }

            if (File.Exists(dbFilePath))
            {
                backupPath = await BackupSqliteDatabaseAsync(dbFilePath, clock, cancellationToken: cancellationToken);
                logger.LogInformation(
                    "Created SQLite backup at {BackupPath} before applying {Count} pending migration(s): {Migrations}",
                    backupPath, pending.Count, string.Join(", ", pending));
            }
        }

        await db.Database.MigrateAsync(cancellationToken);
        logger.LogInformation("Applied {Count} pending migration(s): {Migrations}", pending.Count, string.Join(", ", pending));

        return new MigrationStartupResult(pending, backupPath);
    }
}
