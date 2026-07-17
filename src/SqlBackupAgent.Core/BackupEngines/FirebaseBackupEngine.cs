using System.Collections;
using System.Diagnostics;
using System.Text.Json;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.Firestore;
using Microsoft.Extensions.Logging;
using SqlBackupAgent.Core.Models;

namespace SqlBackupAgent.Core.BackupEngines;

/// <summary>
/// Exports Firestore collections to a JSON file using the Google.Cloud.Firestore client.
/// Each top-level collection is enumerated and all its documents are dumped.
/// Subcollections are NOT recursively exported by default - this keeps memory bounded.
/// </summary>
public sealed class FirebaseBackupEngine : IBackupEngine
{
    private readonly ILogger<FirebaseBackupEngine> _logger;

    public FirebaseBackupEngine(ILogger<FirebaseBackupEngine> logger)
    {
        _logger = logger;
    }

    public string SourceType => "firebase";

    public Task ValidateAsync(JobSource source, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(source.CredentialsPath))
            throw new InvalidOperationException("Firebase source requires a CredentialsPath (service-account JSON).");
        if (!File.Exists(source.CredentialsPath))
            throw new InvalidOperationException($"Firebase credentials file not found: {source.CredentialsPath}");

        var validServices = new[] { "firestore", "rtdb" };
        if (!validServices.Contains(source.FirebaseService.ToLowerInvariant()))
            throw new InvalidOperationException(
                $"FirebaseService must be one of: {string.Join(", ", validServices)}. Got '{source.FirebaseService}'.");

        if (source.FirebaseService.Equals("firestore", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(source.ProjectId))
            throw new InvalidOperationException("Firebase Firestore source requires a ProjectId.");

        if (source.FirebaseService.Equals("rtdb", StringComparison.OrdinalIgnoreCase))
            throw new NotImplementedException(
                "Firebase RTDB export is not yet implemented in v1. Use the Firestore engine, " +
                "or run `gcloud firestore export` / the Firebase CLI for RTDB exports.");

        return Task.CompletedTask;
    }

    public async Task<IReadOnlyList<BackupFile>> BackupAsync(
        BackupJob job,
        string workingDirectory,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        await ValidateAsync(job.Source, ct);
        Directory.CreateDirectory(workingDirectory);

        var stamp = DateTime.UtcNow;
        return await ExportFirestoreAsync(job, workingDirectory, stamp, progress, ct);
    }

    private async Task<IReadOnlyList<BackupFile>> ExportFirestoreAsync(
        BackupJob job,
        string workingDirectory,
        DateTime stamp,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var credential = GoogleCredential.FromFile(job.Source.CredentialsPath);
        var db = new FirestoreDbBuilder
        {
            ProjectId = job.Source.ProjectId,
            Credential = credential
        }.Build();

        var collections = job.Source.Collections is { Count: > 0 }
            ? job.Source.Collections
            : await ListAllTopLevelCollectionsAsync(db, ct);

        progress?.Report($"Exporting {collections.Count} Firestore collection(s): {string.Join(", ", collections)}");

        var files = new List<BackupFile>();
        var options = new JsonSerializerOptions
        {
            WriteIndented = true
        };

        foreach (var collName in collections)
        {
            ct.ThrowIfCancellationRequested();

            var fileName = $"{job.Name}_{collName}_{stamp:yyyyMMdd_HHmmss}.json";
            var filePath = Path.Combine(workingDirectory, fileName);

            progress?.Report($"  Collection '{collName}' -> {fileName}");

            var sw = Stopwatch.StartNew();
            var documents = new List<Dictionary<string, object?>>();

            await foreach (var snapshot in db.Collection(collName).StreamAsync(cancellationToken: ct))
            {
                var doc = new Dictionary<string, object?>();
                foreach (var kv in snapshot.ToDictionary())
                {
                    doc[kv.Key] = NormalizeFirestoreValue(kv.Value);
                }
                doc["__id"] = snapshot.Id;
                doc["__createTime"] = snapshot.CreateTime?.ToDateTime();
                doc["__updateTime"] = snapshot.UpdateTime?.ToDateTime();
                documents.Add(doc);
            }
            sw.Stop();

            await using (var fs = File.Create(filePath))
            {
                await JsonSerializer.SerializeAsync(fs, documents, options, ct);
            }

            var info = new FileInfo(filePath);
            files.Add(new BackupFile
            {
                Path = filePath,
                Database = collName,
                SizeBytes = info.Length,
                CreatedAtUtc = DateTime.UtcNow
            });

            progress?.Report($"    -> {documents.Count} docs, {info.Length / 1024.0:F1} KB in {sw.Elapsed.TotalSeconds:F1}s");
        }

        return files;
    }

    private static async Task<List<string>> ListAllTopLevelCollectionsAsync(FirestoreDb db, CancellationToken ct)
    {
        var result = new List<string>();
        await foreach (var c in db.ListRootCollectionsAsync().WithCancellation(ct))
            result.Add(c.Id);
        return result;
    }

    /// <summary>
    /// Converts Firestore value types (Timestamp, GeoPoint, DocumentReference, Blob) into
    /// JSON-serializable representations.
    /// </summary>
    private static object? NormalizeFirestoreValue(object? value)
    {
        return value switch
        {
            null => null,
            Timestamp ts => new { __type = "timestamp", iso = ts.ToDateTime().ToString("O") },
            GeoPoint gp => new { __type = "geopoint", lat = gp.Latitude, lng = gp.Longitude },
            DocumentReference dr => new { __type = "docref", path = dr.Path },
            Blob b => new { __type = "blob", base64 = Convert.ToBase64String(b.ByteString.ToByteArray()) },
            DateTime dt => new { __type = "timestamp", iso = dt.ToUniversalTime().ToString("O") },
            DateTimeOffset dto => new { __type = "timestamp", iso = dto.ToUniversalTime().ToString("O") },
            IDictionary<string, object?> dict => dict.ToDictionary(kv => kv.Key, kv => NormalizeFirestoreValue(kv.Value)),
            IList list => list.Cast<object?>().Select(NormalizeFirestoreValue).ToList(),
            _ => value
        };
    }
}
