using Microsoft.Extensions.Logging;
using Quartz;
using Quartz.Impl.Matchers;
using SqlBackupAgent.Core.Configuration;

namespace SqlBackupAgent.Core.Scheduler;

/// <summary>
/// Reads jobs from config and registers each enabled job with a Quartz trigger based on its
/// cron expression. Called at service startup.
/// </summary>
public sealed class QuartzSchedulerInitializer
{
    private readonly IScheduler _scheduler;
    private readonly ConfigLoader _configLoader;
    private readonly ILogger<QuartzSchedulerInitializer> _logger;

    public QuartzSchedulerInitializer(
        IScheduler scheduler,
        ConfigLoader configLoader,
        ILogger<QuartzSchedulerInitializer> logger)
    {
        _scheduler = scheduler;
        _configLoader = configLoader;
        _logger = logger;
    }

    public async Task InitializeAsync(string configPath, CancellationToken ct = default)
    {
        var config = _configLoader.Load(configPath);

        int registered = 0, skipped = 0;
        foreach (var job in config.Jobs)
        {
            if (!job.Enabled)
            {
                _logger.LogInformation("Job {Job} is disabled - skipping schedule.", job.Name);
                skipped++;
                continue;
            }

            if (job.Schedule is null || string.IsNullOrWhiteSpace(job.Schedule.Cron))
            {
                _logger.LogInformation("Job {Job} has no schedule - manual run only.", job.Name);
                skipped++;
                continue;
            }

            try
            {
                var jobKey = new JobKey($"backup-{job.Name}", "sqlbackup");
                var triggerKey = new TriggerKey($"trigger-{job.Name}", "sqlbackup");

                var jobDetail = JobBuilder.Create<QuartzBackupJob>()
                    .WithIdentity(jobKey)
                    .UsingJobData(QuartzBackupJob.JobDataKey_Name, job.Name)
                    .UsingJobData(QuartzBackupJob.JobDataKey_ConfigPath, configPath)
                    .StoreDurably()
                    .Build();

                var triggerBuilder = TriggerBuilder.Create()
                    .WithIdentity(triggerKey)
                    .ForJob(jobKey)
                    .WithCronSchedule(job.Schedule.Cron, b =>
                    {
                        if (!string.IsNullOrWhiteSpace(job.Schedule.TimeZone))
                            b.InTimeZone(TimeZoneInfo.FindSystemTimeZoneById(job.Schedule.TimeZone));
                    });

                var trigger = triggerBuilder.Build();

                if (await _scheduler.CheckExists(jobKey, ct))
                    await _scheduler.DeleteJob(jobKey, ct);

                await _scheduler.ScheduleJob(jobDetail, trigger, ct);
                _logger.LogInformation("Scheduled job {Job} with cron '{Cron}'", job.Name, job.Schedule.Cron);
                registered++;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to schedule job {Job}", job.Name);
            }
        }

        _logger.LogInformation("Scheduler initialized: {Registered} scheduled, {Skipped} skipped/manual.", registered, skipped);
    }

    /// <summary>
    /// Returns the next fire time for every scheduled job, for logging at startup.
    /// </summary>
    public async Task<List<(string JobName, DateTime? NextFireLocal)>> GetNextFireTimesAsync(CancellationToken ct = default)
    {
        var result = new List<(string, DateTime?)>();
        var jobKeys = await _scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals("sqlbackup"), ct);
        foreach (var jobKey in jobKeys)
        {
            var triggers = await _scheduler.GetTriggersOfJob(jobKey, ct);
            var nextUtc = triggers.FirstOrDefault()?.GetNextFireTimeUtc();
            // Strip the "backup-" prefix to get back the original job name.
            var jobName = jobKey.Name.StartsWith("backup-") ? jobKey.Name[7..] : jobKey.Name;
            result.Add((jobName, nextUtc?.LocalDateTime));
        }
        return result;
    }
}
