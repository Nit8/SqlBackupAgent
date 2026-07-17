using System.Text.Json;
using Microsoft.Extensions.Logging;
using SqlBackupAgent.Core.BackupEngines;
using SqlBackupAgent.Core.Destinations;
using SqlBackupAgent.Core.Models;

namespace SqlBackupAgent.Core.Configuration;

/// <summary>
/// Loads and validates backup job definitions from a JSON file.
/// Schema matches the <see cref="BackupConfig"/> model.
/// </summary>
public sealed class ConfigLoader
{
    private readonly ILogger<ConfigLoader> _logger;
    private readonly IEnumerable<IBackupEngine> _engines;
    private readonly IEnumerable<IDestination> _destinations;

    public ConfigLoader(
        ILogger<ConfigLoader> logger,
        IEnumerable<IBackupEngine> engines,
        IEnumerable<IDestination> destinations)
    {
        _logger = logger;
        _engines = engines;
        _destinations = destinations;
    }

    public BackupConfig Load(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Configuration file not found: {path}");

        var json = File.ReadAllText(path);
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        var config = JsonSerializer.Deserialize<BackupConfig>(json, options)
            ?? throw new InvalidOperationException("Configuration file is empty or invalid.");

        if (config.Jobs is null || config.Jobs.Count == 0)
            throw new InvalidOperationException("No backup jobs defined in configuration.");

        return config;
    }

    /// <summary>
    /// Validates each job against its engine + destination. Returns a list of issues found.
    /// Empty list = everything is valid.
    /// </summary>
    public async Task<List<string>> ValidateAsync(BackupConfig config, CancellationToken ct = default)
    {
        var issues = new List<string>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var job in config.Jobs!)
        {
            if (string.IsNullOrWhiteSpace(job.Name))
            {
                issues.Add("Job is missing a Name.");
                continue;
            }
            if (!seenNames.Add(job.Name))
            {
                issues.Add($"Duplicate job name: {job.Name}");
            }

            if (job.Source == null)
            {
                issues.Add($"Job '{job.Name}' is missing Source.");
                continue;
            }
            if (job.Destination == null)
            {
                issues.Add($"Job '{job.Name}' is missing Destination.");
                continue;
            }

            var engine = _engines.FirstOrDefault(e =>
                e.SourceType.Equals(job.Source.Type, StringComparison.OrdinalIgnoreCase));
            if (engine == null)
            {
                issues.Add($"Job '{job.Name}': unknown source type '{job.Source.Type}'. Available: {string.Join(", ", _engines.Select(e => e.SourceType))}");
            }
            else
            {
                try { await engine.ValidateAsync(job.Source, ct); }
                catch (Exception ex) { issues.Add($"Job '{job.Name}' source validation: {ex.Message}"); }
            }

            var dest = _destinations.FirstOrDefault(d =>
                d.DestinationType.Equals(job.Destination.Type, StringComparison.OrdinalIgnoreCase));
            if (dest == null)
            {
                issues.Add($"Job '{job.Name}': unknown destination type '{job.Destination.Type}'. Available: {string.Join(", ", _destinations.Select(d => d.DestinationType))}");
            }
            else
            {
                try { await dest.ValidateAsync(job.Destination, ct); }
                catch (Exception ex) { issues.Add($"Job '{job.Name}' destination validation: {ex.Message}"); }
            }

            if (job.Schedule is { } sched && !string.IsNullOrWhiteSpace(sched.Cron))
            {
                try
                {
                    Quartz.CronExpression.ValidateExpression(sched.Cron);
                }
                catch (Exception ex)
                {
                    issues.Add($"Job '{job.Name}' cron expression '{sched.Cron}' is invalid: {ex.Message}");
                }
            }
        }

        return issues;
    }
}
