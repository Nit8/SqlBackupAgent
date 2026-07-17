namespace SqlBackupAgent.Core.Configuration;

public sealed class BackupConfig
{
    public List<Models.BackupJob> Jobs { get; set; } = new();

    /// <summary>
    /// Optional: working directory used by backup engines to produce intermediate files.
    /// Defaults to the destination folder if not set (v4+ behavior — uses destination as working dir).
    /// </summary>
    public string? WorkingDirectory { get; set; }
}
