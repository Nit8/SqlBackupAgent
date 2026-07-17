using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SqlBackupAgent.Core.Models;

namespace SqlBackupAgent.Core.Destinations;

/// <summary>
/// Writes backup files to a local folder or UNC network share. Applies the configured filename
/// pattern and retention policy. Handles the case where the engine wrote the file directly into
/// the destination folder (v4+ behavior) by renaming in place.
/// </summary>
public sealed class LocalNetworkDestination : IDestination
{
    private readonly ILogger<LocalNetworkDestination> _logger;

    public LocalNetworkDestination(ILogger<LocalNetworkDestination> logger)
    {
        _logger = logger;
    }

    public string DestinationType => "local";

    public Task ValidateAsync(JobDestination destination, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(destination.Path))
            throw new InvalidOperationException("Destination.Path is required.");
        if (!Directory.Exists(destination.Path))
        {
            try
            {
                Directory.CreateDirectory(destination.Path);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Destination path '{destination.Path}' does not exist and could not be created: {ex.Message}", ex);
            }
        }
        return Task.CompletedTask;
    }

    public async Task<string> StoreAsync(
        string sourceFilePath,
        string database,
        BackupJob job,
        CancellationToken ct = default)
    {
        await ValidateAsync(job.Destination, ct);

        var ext = Path.GetExtension(sourceFilePath).TrimStart('.');
        var finalName = ResolvePattern(job.Destination.FileNamePattern, job.Name, database, ext);
        var finalPath = Path.Combine(job.Destination.Path, finalName);

        // If the source file is already at the final path (same folder, same name), nothing to do.
        if (string.Equals(sourceFilePath, finalPath, StringComparison.OrdinalIgnoreCase))
        {
            // Already in place — just apply retention below.
        }
        // If source and destination are in the SAME folder (different names), just rename.
        else if (string.Equals(
            Path.GetDirectoryName(sourceFilePath),
            job.Destination.Path,
            StringComparison.OrdinalIgnoreCase))
        {
            File.Move(sourceFilePath, finalPath, overwrite: true);
        }
        // Same volume but different folders — fast File.Move.
        else if (Path.GetPathRoot(sourceFilePath) == Path.GetPathRoot(finalPath))
        {
            File.Move(sourceFilePath, finalPath, overwrite: true);
        }
        // Cross-volume or UNC — copy + delete.
        else
        {
            await CopyAsync(sourceFilePath, finalPath, ct);
            File.Delete(sourceFilePath);
        }

        // Apply retention if configured.
        if (job.Retention is { } retention)
        {
            ApplyRetention(job, database, ext, retention);
        }

        return finalPath;
    }

    private static string ResolvePattern(string pattern, string jobName, string database, string ext)
    {
        var now = DateTime.Now;
        var result = pattern
            .Replace("{job}", Sanitize(jobName))
            .Replace("{db}", Sanitize(database))
            .Replace("{date}", now.ToString("yyyyMMdd"))
            .Replace("{time}", now.ToString("HHmmss"))
            .Replace("{ext}", ext);
        return result;
    }

    private static string Sanitize(string s)
    {
        // Strip characters that are illegal in Windows file names.
        return Regex.Replace(s, @"[<>:""/\\|?*\x00-\x1F]", "_");
    }

    private void ApplyRetention(BackupJob job, string database, string ext, RetentionPolicy retention)
    {
        try
        {
            var dir = job.Destination.Path;
            // Match files that look like this job+database, ignoring exact timestamp.
            var prefix = $"{job.Name}_{database}_";
            var candidates = Directory.EnumerateFiles(dir, $"{prefix}*.{ext}")
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.CreationTimeUtc)
                .ToList();

            // KeepLast: delete anything beyond the first N files.
            if (retention.KeepLast > 0 && candidates.Count > retention.KeepLast)
            {
                foreach (var old in candidates.Skip(retention.KeepLast))
                {
                    try { old.Delete(); _logger.LogInformation("Retention deleted: {File}", old.FullName); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Could not delete {File}", old.FullName); }
                }
            }

            // KeepDays: also delete files older than N days.
            if (retention.KeepDays is { } days && days > 0)
            {
                var cutoff = DateTime.UtcNow.AddDays(-days);
                foreach (var old in candidates.Where(f => f.CreationTimeUtc < cutoff))
                {
                    try { old.Delete(); _logger.LogInformation("Retention (age) deleted: {File}", old.FullName); }
                    catch (Exception ex) { _logger.LogWarning(ex, "Could not delete {File}", old.FullName); }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Retention policy failed for job {Job} - continuing.", job.Name);
        }
    }

    private static async Task CopyAsync(string source, string dest, CancellationToken ct)
    {
        const int bufferSize = 81920; // 80 KB - good balance for SMB and local SSD
        await using var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize, useAsync: true);
        await using var dst = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize, useAsync: true);
        await src.CopyToAsync(dst, bufferSize, ct);
    }
}
