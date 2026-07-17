using System.ComponentModel.DataAnnotations;

namespace SqlBackupAgent.Core.Models;

/// <summary>
/// Represents a single backup job definition loaded from jobs.json.
/// </summary>
public sealed class BackupJob
{
    [Required]
    public string Name { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public string? Description { get; set; }

    [Required]
    public JobSource Source { get; set; } = new();

    [Required]
    public JobDestination Destination { get; set; } = new();

    public JobSchedule? Schedule { get; set; }

    public RetentionPolicy? Retention { get; set; }

    public NotificationSettings? Notifications { get; set; }
}

public sealed class JobSource
{
    /// <summary>"mssql" or "firebase".</summary>
    [Required]
    public string Type { get; set; } = "mssql";

    // ---- MSSQL ----
    public string? ConnectionString { get; set; }

    /// <summary>"full" | "differential" | "log". Defaults to "full".</summary>
    public string BackupType { get; set; } = "full";

    /// <summary>Optional list of databases to back up. If null/empty, all user databases are backed up.</summary>
    public List<string>? Databases { get; set; }

    // ---- Firebase ----
    /// <summary>Path to the Firebase service-account JSON file.</summary>
    public string? CredentialsPath { get; set; }

    public string? ProjectId { get; set; }

    /// <summary>Optional list of Firestore collection IDs to export. If empty, all collections are exported.</summary>
    public List<string>? Collections { get; set; }

    /// <summary>"firestore" | "rtdb". Defaults to "firestore".</summary>
    public string FirebaseService { get; set; } = "firestore";

    /// <summary>For RTDB - the database URL.</summary>
    public string? DatabaseUrl { get; set; }
}

public sealed class JobDestination
{
    /// <summary>"local" or "network". Both are file-system writes; network uses UNC paths.</summary>
    [Required]
    public string Type { get; set; } = "local";

    [Required]
    public string Path { get; set; } = string.Empty;

    /// <summary>
    /// Pattern with placeholders: {job}, {date}, {time}, {db}, {ext}.
    /// Default: "{job}_{date}_{time}.{ext}"
    /// </summary>
    public string FileNamePattern { get; set; } = "{job}_{db}_{date}_{time}.{ext}";
}

public sealed class JobSchedule
{
    /// <summary>
    /// Quartz cron expression. Examples:
    ///   "0 0 2 * * ?"      - daily at 02:00
    ///   "0 0 2 ? * MON"    - every Monday at 02:00
    ///   "0 0/30 * * * ?"   - every 30 minutes
    /// </summary>
    [Required]
    public string Cron { get; set; } = "0 0 2 * * ?";

    /// <summary>Time zone ID (Windows or IANA). Defaults to local machine time zone.</summary>
    public string? TimeZone { get; set; }
}

public sealed class RetentionPolicy
{
    /// <summary>Keep the most recent N backups. Older backups are deleted after a successful run.</summary>
    public int KeepLast { get; set; } = 7;

    /// <summary>Optional: also delete backups older than N days.</summary>
    public int? KeepDays { get; set; }
}

public sealed class NotificationSettings
{
    public bool NotifyOnSuccess { get; set; } = false;
    public bool NotifyOnFailure { get; set; } = true;
}
