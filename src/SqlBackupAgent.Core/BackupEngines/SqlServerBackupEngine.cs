using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using SqlBackupAgent.Core.Models;

namespace SqlBackupAgent.Core.BackupEngines;

/// <summary>
/// Backs up Microsoft SQL Server databases using the T-SQL BACKUP DATABASE / BACKUP LOG
/// commands. No SMO dependency required - this keeps the deployment footprint small.
/// Supports full, differential, and transaction-log backups.
/// </summary>
public sealed class SqlServerBackupEngine : IBackupEngine
{
    private readonly ILogger<SqlServerBackupEngine> _logger;

    public SqlServerBackupEngine(ILogger<SqlServerBackupEngine> logger)
    {
        _logger = logger;
    }

    public string SourceType => "mssql";

    public Task ValidateAsync(JobSource source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionString))
            throw new InvalidOperationException("MSSQL source requires a ConnectionString.");

        var validBackupTypes = new[] { "full", "differential", "log" };
        if (!validBackupTypes.Contains(source.BackupType.ToLowerInvariant()))
            throw new InvalidOperationException(
                $"MSSQL source BackupType must be one of: {string.Join(", ", validBackupTypes)}. Got '{source.BackupType}'.");

        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<BackupFile>> BackupAsync(
        BackupJob job,
        string workingDirectory,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var source = job.Source;
        await ValidateAsync(source, ct);

        Directory.CreateDirectory(workingDirectory);

        var databases = await ListDatabasesAsync(source.ConnectionString!, ct);
        if (source.Databases is { Count: > 0 })
        {
            var requested = source.Databases.ToHashSet(StringComparer.OrdinalIgnoreCase);
            databases = databases.Where(d => requested.Contains(d)).ToList();
            if (databases.Count == 0)
                throw new InvalidOperationException(
                    $"None of the requested databases were found on the server. Requested: {string.Join(", ", source.Databases)}");
        }

        progress?.Report($"Found {databases.Count} database(s) to back up: {string.Join(", ", databases)}");

        var files = new List<BackupFile>();
        var backupType = source.BackupType.ToLowerInvariant();
        var stamp = DateTime.UtcNow;

        foreach (var db in databases)
        {
            ct.ThrowIfCancellationRequested();

            var ext = backupType switch
            {
                "log" => "trn",
                "differential" => "dif",
                _ => "bak"
            };
            var fileName = $"{job.Name}_{db}_{stamp:yyyyMMdd_HHmmss}.{ext}";
            var filePath = Path.Combine(workingDirectory, fileName);

            progress?.Report($"Backing up database '{db}' ({backupType}) -> {fileName}");

            // SQL Server BACKUP DATABASE needs the path to be accessible from the SERVER, not the
            // client. For local instances where the service account has filesystem access this is
            // fine. For remote servers, the user must configure a network share reachable from the
            // server. We build a DISK path accordingly.
            var diskPath = filePath.Replace('/', '\\');

            var sql = backupType switch
            {
                "log" => $"BACKUP LOG [{db}] TO DISK = N'{diskPath}' WITH FORMAT, INIT, SKIP, NAME = N'{job.Name}_{db}_log'",
                "differential" => $"BACKUP DATABASE [{db}] TO DISK = N'{diskPath}' WITH DIFFERENTIAL, FORMAT, INIT, SKIP, NAME = N'{job.Name}_{db}_diff'",
                _ => $"BACKUP DATABASE [{db}] TO DISK = N'{diskPath}' WITH FORMAT, INIT, SKIP, NAME = N'{job.Name}_{db}_full'"
            };

            var sw = Stopwatch.StartNew();
            await using (var conn = new SqlConnection(source.ConnectionString))
            {
                await conn.OpenAsync(ct);

                // Set the database context to master so BACKUP works even if the target DB is in use.
                await using (var useCmd = new SqlCommand("USE [master];", conn))
                    await useCmd.ExecuteNonQueryAsync(ct);

                await using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.CommandTimeout = 0; // unlimited - large backups can take hours
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }
            sw.Stop();

            if (!File.Exists(filePath))
                throw new InvalidOperationException(
                    $"BACKUP command completed but the expected file '{filePath}' was not found. " +
                    "This usually means the SQL Server service account wrote the file to a different location " +
                    "(e.g. when backing up a remote instance). For remote servers, configure a UNC share reachable " +
                    "from the server and set Destination.Path to it.");

            var info = new FileInfo(filePath);
            files.Add(new BackupFile
            {
                Path = filePath,
                Database = db,
                SizeBytes = info.Length,
                CreatedAtUtc = DateTime.UtcNow
            });

            progress?.Report($"  -> {db}: {info.Length / 1024.0 / 1024.0:F1} MB in {sw.Elapsed.TotalSeconds:F1}s");
        }

        return files;
    }

    /// <summary>
    /// Returns the list of user databases on the server (excludes system databases).
    /// </summary>
    private static async Task<List<string>> ListDatabasesAsync(string connectionString, CancellationToken ct)
    {
        var result = new List<string>();
        await using var conn = new SqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var cmd = new SqlCommand(
            "SELECT name FROM sys.databases " +
            "WHERE state = 0 " + // ONLINE
            "AND database_id > 4 " + // skip master, model, msdb, tempdb
            "AND source_database_id IS NULL " + // skip snapshots
            "ORDER BY name;", conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(reader.GetString(0));
        return result;
    }
}
