using SqlBackupAgent.Core.Models;

namespace SqlBackupAgent.Core.BackupEngines;

/// <summary>
/// Contract for a backup engine. Each source type (MSSQL, Firebase) implements this.
/// The engine produces one or more backup files in a working directory; the destination
/// writer is responsible for moving them to their final location.
/// </summary>
public interface IBackupEngine
{
    /// <summary>Source type identifier (e.g. "mssql", "firebase"). Matches <see cref="JobSource.Type"/>.</summary>
    string SourceType { get; }

    /// <summary>
    /// Validate the source configuration. Throw <see cref="InvalidOperationException"/> with a
    /// human-readable message if invalid.
    /// </summary>
    Task ValidateAsync(JobSource source, CancellationToken ct = default);

    /// <summary>
    /// Run the backup. Returns a list of absolute file paths produced in the working directory.
    /// </summary>
    Task<IReadOnlyList<BackupFile>> BackupAsync(
        BackupJob job,
        string workingDirectory,
        IProgress<string>? progress = null,
        CancellationToken ct = default);
}
