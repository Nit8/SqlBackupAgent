using Microsoft.Extensions.Logging;
using SqlBackupAgent.Core.BackupEngines;
using SqlBackupAgent.Core.Configuration;
using SqlBackupAgent.Core.Destinations;
using SqlBackupAgent.Core.Models;

namespace SqlBackupAgent.Core.Scheduler;

/// <summary>
/// Orchestrates the full backup workflow for a single job:
/// 1. Engine produces backup file(s) in the working directory
/// 2. Destination stores each file in its final location (applying retention)
/// 3. Returns a <see cref="BackupResult"/> summarizing the outcome
/// </summary>
public sealed class BackupJobRunner
{
    private readonly ILogger<BackupJobRunner> _logger;
    private readonly ConfigLoader _configLoader;
    private readonly IEnumerable<IBackupEngine> _engines;
    private readonly IEnumerable<IDestination> _destinations;

    public BackupJobRunner(
        ILogger<BackupJobRunner> logger,
        ConfigLoader configLoader,
        IEnumerable<IBackupEngine> engines,
        IEnumerable<IDestination> destinations)
    {
        _logger = logger;
        _configLoader = configLoader;
        _engines = engines;
        _destinations = destinations;
    }

    /// <summary>
    /// Run a single job by name. Loads config, finds the job, runs it.
    /// </summary>
    public async Task<BackupResult> RunJobAsync(string configPath, string jobName, CancellationToken ct = default)
    {
        var config = _configLoader.Load(configPath);
        var job = config.Jobs.FirstOrDefault(j =>
            j.Name.Equals(jobName, StringComparison.OrdinalIgnoreCase));
        if (job == null)
            throw new InvalidOperationException($"Job '{jobName}' not found in {configPath}.");

        return await RunJobAsync(job, config.WorkingDirectory, ct);
    }

    /// <summary>
    /// Run all enabled jobs in sequence.
    /// </summary>
    public async Task<List<BackupResult>> RunAllAsync(string configPath, CancellationToken ct = default)
    {
        var config = _configLoader.Load(configPath);
        var results = new List<BackupResult>();
        foreach (var job in config.Jobs.Where(j => j.Enabled))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var r = await RunJobAsync(job, config.WorkingDirectory, ct);
                results.Add(r);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {Job} failed.", job.Name);
                results.Add(new BackupResult
                {
                    JobName = job.Name,
                    Success = false,
                    StartedAtUtc = DateTime.UtcNow,
                    FinishedAtUtc = DateTime.UtcNow,
                    Errors = { ex.Message }
                });
            }
        }
        return results;
    }

    public async Task<BackupResult> RunJobAsync(BackupJob job, string? workingDirectoryOverride, CancellationToken ct = default)
    {
        var result = new BackupResult
        {
            JobName = job.Name,
            StartedAtUtc = DateTime.UtcNow
        };

        var progress = new Progress<string>(msg => _logger.LogInformation("[{Job}] {Msg}", job.Name, msg));

        try
        {
            var engine = _engines.FirstOrDefault(e =>
                e.SourceType.Equals(job.Source.Type, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"No engine registered for source type '{job.Source.Type}'.");

            var dest = _destinations.FirstOrDefault(d =>
                d.DestinationType.Equals(job.Destination.Type, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"No destination registered for type '{job.Destination.Type}'.");

            // Determine the working directory where the engine will produce backup files.
            //
            // IMPORTANT for MSSQL: SQL Server's BACKUP DATABASE command writes the .bak file
            // from the SQL Server service account, NOT from this app's account. So the working
            // directory must be writable by the SQL Server service account.
            //
            // By default we use the DESTINATION folder as the working directory. This means:
            //   1. Only ONE folder needs write permissions (not two: temp + destination)
            //   2. The .bak file is written directly where it needs to end up
            //   3. The destination's StoreAsync just renames it in-place (fast File.Move)
            //
            // If workingDirectoryOverride is set in jobs.json, we use that instead (useful for
            // shared temp folders on fast storage).
            var useOverride = !string.IsNullOrWhiteSpace(workingDirectoryOverride);
            var workingDir = useOverride
                ? Path.Combine(workingDirectoryOverride!, job.Name)
                : job.Destination.Path;
            Directory.CreateDirectory(workingDir);

            _logger.LogInformation("=== Starting job {Job} (source: {Src}, dest: {Dst}) ===",
                job.Name, job.Source.Type, job.Destination.Type);

            // 1. Engine produces the files
            var produced = await engine.BackupAsync(job, workingDir, progress, ct);

            // 2. Destination stores each file (rename in-place if working dir == destination)
            foreach (var f in produced)
            {
                var finalPath = await dest.StoreAsync(f.Path, f.Database, job, ct);
                var info = new FileInfo(finalPath);
                result.Files.Add(new BackupFile
                {
                    Path = finalPath,
                    Database = f.Database,
                    SizeBytes = info.Length,
                    CreatedAtUtc = DateTime.UtcNow
                });
                _logger.LogInformation("[{Job}] Stored: {Path} ({Size} MB)",
                    job.Name, finalPath, info.Length / 1024.0 / 1024.0);
            }

            // 3. Cleanup the per-job working directory — ONLY if we used an override directory.
            //    If workingDir == destination, we must NOT delete it (it contains the backups!).
            if (useOverride)
            {
                try { Directory.Delete(workingDir, recursive: true); }
                catch { /* non-fatal */ }
            }

            result.Success = true;
            _logger.LogInformation("=== Job {Job} completed successfully in {Duration} ===",
                job.Name, result.Duration);
        }
        catch (Exception ex)
        {
            result.Success = false;
            result.Errors.Add(ex.Message);
            _logger.LogError(ex, "=== Job {Job} FAILED ===", job.Name);
        }
        finally
        {
            result.FinishedAtUtc = DateTime.UtcNow;
        }

        return result;
    }
}
