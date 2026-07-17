namespace SqlBackupAgent.Core.Models;

/// <summary>
/// Outcome of a single backup job run.
/// </summary>
public sealed class BackupResult
{
    public required string JobName { get; set; }
    public bool Success { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime FinishedAtUtc { get; set; }
    public TimeSpan Duration => FinishedAtUtc - StartedAtUtc;

    public List<BackupFile> Files { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    public long TotalBytes => Files.Sum(f => f.SizeBytes);
}

public sealed class BackupFile
{
    public required string Path { get; set; }
    public required string Database { get; set; }
    public long SizeBytes { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}
