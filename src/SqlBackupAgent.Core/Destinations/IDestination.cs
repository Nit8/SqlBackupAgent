using SqlBackupAgent.Core.Models;

namespace SqlBackupAgent.Core.Destinations;

/// <summary>
/// Writes a produced backup file to its final destination. Implementations handle a specific
/// destination type (local/network, FTP, cloud) and apply any post-write cleanup (retention).
/// </summary>
public interface IDestination
{
    string DestinationType { get; }

    Task ValidateAsync(JobDestination destination, CancellationToken ct = default);

    /// <summary>
    /// Move/copy the source file into the destination, applying the configured filename pattern,
    /// then enforce retention policy if set. Returns the final absolute path of the stored file.
    /// </summary>
    Task<string> StoreAsync(
        string sourceFilePath,
        string database,
        BackupJob job,
        CancellationToken ct = default);
}
