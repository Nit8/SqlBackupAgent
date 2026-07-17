using Microsoft.Extensions.Logging;
using Quartz;
using SqlBackupAgent.Core.Models;

namespace SqlBackupAgent.Core.Scheduler;

/// <summary>
/// Quartz job that executes a single backup job when its cron schedule fires.
/// </summary>
public sealed class QuartzBackupJob : IJob
{
    public const string JobDataKey_Name = "JobName";
    public const string JobDataKey_ConfigPath = "ConfigPath";

    private readonly BackupJobRunner _runner;
    private readonly ILogger<QuartzBackupJob> _logger;

    public QuartzBackupJob(BackupJobRunner runner, ILogger<QuartzBackupJob> logger)
    {
        _runner = runner;
        _logger = logger;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var data = context.MergedJobDataMap;
        var jobName = data.GetString(JobDataKey_Name) ?? "(unknown)";
        var configPath = data.GetString(JobDataKey_ConfigPath)
            ?? throw new JobExecutionException("ConfigPath not found in job data map.");

        _logger.LogInformation("Scheduled trigger fired for job {Job}", jobName);

        try
        {
            var result = await _runner.RunJobAsync(configPath, jobName, context.CancellationToken);
            if (!result.Success)
            {
                _logger.LogWarning("Scheduled job {Job} completed with errors: {Errors}",
                    jobName, string.Join("; ", result.Errors));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Scheduled job {Job} threw an exception.", jobName);
            throw new JobExecutionException(ex, refireImmediately: false);
        }
    }
}
