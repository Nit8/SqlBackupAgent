using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Quartz;
using Quartz.Impl.Matchers;
using SqlBackupAgent.Core.Configuration;
using SqlBackupAgent.Core.Scheduler;

namespace SqlBackupAgent.App;

/// <summary>
/// Hosted service that initializes the Quartz scheduler with jobs from jobs.json at startup.
/// Non-blocking: a failure to load or schedule any job is logged but does NOT prevent the
/// service from starting (avoid SCM error 1053 — "service did not respond in a timely fashion").
/// </summary>
public sealed class BackupHostedService : IHostedService
{
    private readonly IScheduler _scheduler;
    private readonly QuartzSchedulerInitializer _initializer;
    private readonly ConfigLoader _configLoader;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILogger<BackupHostedService> _logger;

    public BackupHostedService(
        IScheduler scheduler,
        QuartzSchedulerInitializer initializer,
        ConfigLoader configLoader,
        IHostApplicationLifetime lifetime,
        ILogger<BackupHostedService> logger)
    {
        _scheduler = scheduler;
        _initializer = initializer;
        _configLoader = configLoader;
        _lifetime = lifetime;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("SqlBackupAgent service starting...");

        var jobsPath = Path.Combine(AppContext.BaseDirectory, "jobs.json");
        if (!File.Exists(jobsPath))
        {
            _logger.LogWarning("jobs.json not found at {Path}. Service will start but no jobs are scheduled.", jobsPath);
            return;
        }

        // Load config but DO NOT validate connectivity (that blocks startup and may time out
        // the SCM 30-second start window). Config validation is for the `validate-config` CLI
        // command only. We just schedule jobs here.
        BackupConfig config;
        try
        {
            config = _configLoader.Load(jobsPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load jobs.json. Service will start without any scheduled jobs.");
            return;
        }

        try
        {
            await _initializer.InitializeAsync(jobsPath, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize scheduler.");
            // Do NOT rethrow - we don't want the SCM to mark the service as failed to start.
            // The service will run but no jobs will fire. Check logs to diagnose.
        }

        _logger.LogInformation("SqlBackupAgent service started. Active triggers:");
        try
        {
            // List ALL triggers across all jobs (not just one hardcoded job name).
            var jobKeys = await _scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals("sqlbackup"), cancellationToken);
            foreach (var jobKey in jobKeys)
            {
                var triggers = await _scheduler.GetTriggersOfJob(jobKey, cancellationToken);
                foreach (var trigger in triggers)
                {
                    _logger.LogInformation("  - Job '{Job}': next fire {Next}",
                        jobKey.Name, trigger.GetNextFireTimeUtc()?.ToLocalTime());
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not enumerate triggers (non-fatal).");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("SqlBackupAgent service stopping - waiting for in-progress jobs...");
        // Quartz hosted service handles the actual shutdown wait; we just log.
        await Task.CompletedTask;
    }
}
