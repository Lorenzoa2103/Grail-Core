using System.Globalization;
using System.Text;
using System.Text.Json;
using GeminiForWindows.Core.Storage;

namespace GeminiForWindows.Core.Snapshot;

/// <summary>
/// Captures a read-only PC state snapshot, redacts sensitive data before persistence,
/// saves versioned JSON locally under %LOCALAPPDATA%, and records metadata-only audit in SQLite.
/// </summary>
public sealed class SystemSnapshotService
{
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly ISystemSnapshotCollector _collector;
    private readonly SqliteChatStore? _auditStore;
    private readonly Func<SnapshotRedactionContext> _redactionContextFactory;

    public string SnapshotsDirectory { get; }

    public SystemSnapshotService(
        ISystemSnapshotCollector collector,
        SqliteChatStore? auditStore = null,
        string? snapshotsDirectory = null,
        Func<SnapshotRedactionContext>? redactionContextFactory = null)
    {
        _collector = collector ?? throw new ArgumentNullException(nameof(collector));
        _auditStore = auditStore;
        SnapshotsDirectory = string.IsNullOrWhiteSpace(snapshotsDirectory)
            ? GetDefaultSnapshotsDirectory()
            : snapshotsDirectory;
        _redactionContextFactory = redactionContextFactory ?? (() => SnapshotRedactionContext.CreateFromEnvironment());
    }

    public static string GetDefaultSnapshotsDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "GeminiForWindows", "snapshots");
    }

    public async Task<SnapshotGenerationResult> CaptureAndSaveAsync(
        string triggerSource = "manual",
        CancellationToken cancellationToken = default)
    {
        string safeTrigger = string.IsNullOrWhiteSpace(triggerSource) ? "manual" : triggerSource.Trim();
        DateTimeOffset startedUtc = DateTimeOffset.UtcNow;

        try
        {
            SystemSnapshot raw = await _collector.CollectAsync(cancellationToken).ConfigureAwait(false);
            SnapshotRedactionContext redactionContext = _redactionContextFactory();
            SnapshotRedactionResult redactedResult = SnapshotRedactor.Redact(raw, redactionContext);
            SystemSnapshot snapshot = redactedResult.Snapshot;

            Directory.CreateDirectory(SnapshotsDirectory);
            string shortId = snapshot.SnapshotId.Length >= 8 ? snapshot.SnapshotId[..8] : snapshot.SnapshotId;
            string timestampSlug = snapshot.CapturedUtc.ToUniversalTime().ToString("yyyyMMdd-HHmmss'Z'", CultureInfo.InvariantCulture);
            string fileName = $"snapshot-{timestampSlug}-{shortId}.json";
            string targetPath = Path.Combine(SnapshotsDirectory, fileName);
            string tempPath = targetPath + ".tmp";

            string json = JsonSerializer.Serialize(snapshot, SerializerOptions);
            byte[] payloadBytes = Utf8NoBom.GetBytes(json);

            try
            {
                await File.WriteAllBytesAsync(tempPath, payloadBytes, cancellationToken).ConfigureAwait(false);
                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Ignore temp cleanup failures.
                }

                throw;
            }

            const string summary = "OK";
            _auditStore?.RecordSnapshotAudit(
                snapshotId: snapshot.SnapshotId,
                schemaVersion: snapshot.SchemaVersion,
                triggerSource: safeTrigger,
                isSuccess: true,
                fileName: fileName,
                fileSizeBytes: payloadBytes.LongLength,
                driversCount: snapshot.Drivers.Count,
                appsCount: snapshot.InstalledApps.Count,
                servicesCount: snapshot.Services.Count,
                networkInterfacesCount: snapshot.Network.Count,
                disksCount: snapshot.Disks.Count,
                recentErrorsCount: snapshot.RecentErrors.Count,
                redactionsApplied: redactedResult.RedactionsApplied,
                summary: summary);

            return new SnapshotGenerationResult(
                IsSuccess: true,
                SnapshotId: snapshot.SnapshotId,
                SchemaVersion: snapshot.SchemaVersion,
                CapturedUtc: snapshot.CapturedUtc,
                FilePath: targetPath,
                FileName: fileName,
                FileSizeBytes: payloadBytes.LongLength,
                DriversCount: snapshot.Drivers.Count,
                AppsCount: snapshot.InstalledApps.Count,
                ServicesCount: snapshot.Services.Count,
                NetworkInterfacesCount: snapshot.Network.Count,
                DisksCount: snapshot.Disks.Count,
                RecentErrorsCount: snapshot.RecentErrors.Count,
                RedactionsApplied: redactedResult.RedactionsApplied,
                Summary: summary);
        }
        catch (OperationCanceledException)
        {
            _auditStore?.RecordSnapshotAudit(
                snapshotId: string.Empty,
                schemaVersion: SystemSnapshotSchema.CurrentVersion,
                triggerSource: safeTrigger,
                isSuccess: false,
                fileName: string.Empty,
                fileSizeBytes: 0,
                driversCount: 0,
                appsCount: 0,
                servicesCount: 0,
                networkInterfacesCount: 0,
                disksCount: 0,
                recentErrorsCount: 0,
                redactionsApplied: 0,
                summary: "Cancelled");
            throw;
        }
        catch (Exception ex)
        {
            string safeCode = ex.GetType().Name;
            _auditStore?.RecordSnapshotAudit(
                snapshotId: string.Empty,
                schemaVersion: SystemSnapshotSchema.CurrentVersion,
                triggerSource: safeTrigger,
                isSuccess: false,
                fileName: string.Empty,
                fileSizeBytes: 0,
                driversCount: 0,
                appsCount: 0,
                servicesCount: 0,
                networkInterfacesCount: 0,
                disksCount: 0,
                recentErrorsCount: 0,
                redactionsApplied: 0,
                summary: $"Failed:{safeCode}");

            return new SnapshotGenerationResult(
                IsSuccess: false,
                SnapshotId: string.Empty,
                SchemaVersion: SystemSnapshotSchema.CurrentVersion,
                CapturedUtc: startedUtc,
                FilePath: null,
                FileName: null,
                FileSizeBytes: 0,
                DriversCount: 0,
                AppsCount: 0,
                ServicesCount: 0,
                NetworkInterfacesCount: 0,
                DisksCount: 0,
                RecentErrorsCount: 0,
                RedactionsApplied: 0,
                Summary: $"Failed:{safeCode}",
                ErrorMessage: $"Impossibile generare lo snapshot ({safeCode}).");
        }
    }
}

