using System.Globalization;
using System.Text.Json;
using GeminiForWindows.Backend.Models;
using GeminiForWindows.Core.Sync;
using Microsoft.Data.Sqlite;

namespace GeminiForWindows.Backend.Storage;

/// <summary>
/// SQLite persistence for encrypted report envelopes, AgentLink inbox/replies, key revocations,
/// and metadata-only backend audit logs.
/// </summary>
public sealed class BackendSqliteStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _connectionString;

    public string DatabasePath { get; }

    public BackendSqliteStore(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Database path cannot be empty.", nameof(databasePath));
        }

        DatabasePath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        InitializeSchema();
    }

    public static string GetDefaultDatabasePath()
    {
        var envPath = Environment.GetEnvironmentVariable("BACKEND_DB_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return Path.GetFullPath(envPath.Trim());
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(localAppData, "GeminiForWindows", "backend.db");
        }

        return Path.Combine(Path.GetTempPath(), "geminiforwindows-backend.db");
    }

    public async Task<bool> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var conn = await OpenConnectionAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1;";
            var result = await cmd.ExecuteScalarAsync(cancellationToken);
            return result is not null;
        }
        catch
        {
            return false;
        }
    }

    public async Task<EncryptedReportMetadataDto> SaveEncryptedReportAsync(
        string deviceId,
        EncryptedReportEnvelope envelope,
        string canonicalEnvelopeJson,
        int payloadBytes,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO encrypted_reports (
                id, device_id, sequence, snapshot_id, format_version,
                captured_utc, received_utc, content_sha256, previous_chain_hash,
                chain_hash, envelope_json, payload_bytes)
            VALUES (
                $id, $deviceId, $sequence, $snapshotId, $formatVersion,
                $capturedUtc, $receivedUtc, $contentSha256, $previousChainHash,
                $chainHash, $envelopeJson, $payloadBytes);
            """;

        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$deviceId", deviceId);
        cmd.Parameters.AddWithValue("$sequence", envelope.Sequence);
        cmd.Parameters.AddWithValue("$snapshotId", envelope.SnapshotId);
        cmd.Parameters.AddWithValue("$formatVersion", envelope.FormatVersion);
        cmd.Parameters.AddWithValue("$capturedUtc", envelope.CapturedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$receivedUtc", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$contentSha256", envelope.ContentSha256);
        cmd.Parameters.AddWithValue("$previousChainHash", envelope.PreviousChainHash);
        cmd.Parameters.AddWithValue("$chainHash", envelope.ChainHash);
        cmd.Parameters.AddWithValue("$envelopeJson", canonicalEnvelopeJson);
        cmd.Parameters.AddWithValue("$payloadBytes", payloadBytes);

        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return new EncryptedReportMetadataDto(
            id,
            deviceId,
            envelope.Sequence,
            envelope.SnapshotId,
            envelope.FormatVersion,
            envelope.CapturedUtc.ToUniversalTime(),
            now,
            envelope.ContentSha256,
            envelope.PreviousChainHash,
            envelope.ChainHash,
            payloadBytes);
    }

    public async Task<IReadOnlyList<EncryptedReportMetadataDto>> ListEncryptedReportsAsync(
        string? deviceId,
        int limit,
        CancellationToken cancellationToken)
    {
        var clampedLimit = Math.Clamp(limit, 1, 100);
        var items = new List<EncryptedReportMetadataDto>();

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(deviceId)
            ? """
              SELECT id, device_id, sequence, snapshot_id, format_version,
                     captured_utc, received_utc, content_sha256, previous_chain_hash,
                     chain_hash, payload_bytes
              FROM encrypted_reports
              ORDER BY sequence DESC, received_utc DESC
              LIMIT $limit;
              """
            : """
              SELECT id, device_id, sequence, snapshot_id, format_version,
                     captured_utc, received_utc, content_sha256, previous_chain_hash,
                     chain_hash, payload_bytes
              FROM encrypted_reports
              WHERE device_id = $deviceId
              ORDER BY sequence DESC, received_utc DESC
              LIMIT $limit;
              """;

        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            cmd.Parameters.AddWithValue("$deviceId", deviceId.Trim());
        }

        cmd.Parameters.AddWithValue("$limit", clampedLimit);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new EncryptedReportMetadataDto(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetString(9),
                reader.GetInt32(10)));
        }

        return items;
    }

    public async Task<EncryptedReportRecordDto?> GetLatestEncryptedReportAsync(
        string? deviceId,
        CancellationToken cancellationToken)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(deviceId)
            ? """
              SELECT id, device_id, received_utc, envelope_json
              FROM encrypted_reports
              ORDER BY sequence DESC, received_utc DESC
              LIMIT 1;
              """
            : """
              SELECT id, device_id, received_utc, envelope_json
              FROM encrypted_reports
              WHERE device_id = $deviceId
              ORDER BY sequence DESC, received_utc DESC
              LIMIT 1;
              """;

        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            cmd.Parameters.AddWithValue("$deviceId", deviceId.Trim());
        }

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var envelope = JsonSerializer.Deserialize<EncryptedReportEnvelope>(reader.GetString(3), JsonOptions);
        if (envelope is null)
        {
            return null;
        }

        return new EncryptedReportRecordDto(
            reader.GetString(0),
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            envelope);
    }

    public async Task<EncryptedReportRecordDto?> GetEncryptedReportByIdAsync(
        string id,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, device_id, received_utc, envelope_json
            FROM encrypted_reports
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", id.Trim());

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var envelope = JsonSerializer.Deserialize<EncryptedReportEnvelope>(reader.GetString(3), JsonOptions);
        if (envelope is null)
        {
            return null;
        }

        return new EncryptedReportRecordDto(
            reader.GetString(0),
            reader.GetString(1),
            DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            envelope);
    }

    public async Task<AgentLinkInboxItemDto> CreateAgentLinkOutboxItemAsync(
        string itemType,
        string deviceId,
        string kind,
        string severity,
        string title,
        string body,
        int? reportSequence,
        string? chainHashPrefix,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agentlink_outbox (
                id, item_type, device_id, kind, severity, title, body,
                report_sequence, chain_hash_prefix, correlation_id, status, created_utc, read_utc)
            VALUES (
                $id, $itemType, $deviceId, $kind, $severity, $title, $body,
                $reportSequence, $chainHashPrefix, $correlationId, 'unread', $createdUtc, NULL);
            """;

        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$itemType", itemType);
        cmd.Parameters.AddWithValue("$deviceId", deviceId);
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$severity", severity);
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$body", body);
        cmd.Parameters.AddWithValue("$reportSequence", (object?)reportSequence ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$chainHashPrefix", (object?)chainHashPrefix ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$correlationId", (object?)correlationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$createdUtc", now.ToString("O", CultureInfo.InvariantCulture));

        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return new AgentLinkInboxItemDto(
            id, itemType, deviceId, kind, severity, title, body,
            reportSequence, chainHashPrefix, correlationId, "unread", now, null);
    }

    public async Task<IReadOnlyList<AgentLinkInboxItemDto>> GetAgentLinkInboxAsync(
        bool includeRead,
        int limit,
        CancellationToken cancellationToken)
    {
        var clampedLimit = Math.Clamp(limit, 1, 100);
        var items = new List<AgentLinkInboxItemDto>();

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = includeRead
            ? """
              SELECT id, item_type, device_id, kind, severity, title, body,
                     report_sequence, chain_hash_prefix, correlation_id, status, created_utc, read_utc
              FROM agentlink_outbox
              ORDER BY created_utc ASC
              LIMIT $limit;
              """
            : """
              SELECT id, item_type, device_id, kind, severity, title, body,
                     report_sequence, chain_hash_prefix, correlation_id, status, created_utc, read_utc
              FROM agentlink_outbox
              WHERE status = 'unread'
              ORDER BY created_utc ASC
              LIMIT $limit;
              """;

        cmd.Parameters.AddWithValue("$limit", clampedLimit);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new AgentLinkInboxItemDto(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetString(10),
                DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.IsDBNull(12) ? null : DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return items;
    }

    public async Task<bool> MarkAgentLinkInboxItemReadAsync(string id, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE agentlink_outbox
            SET status = 'read', read_utc = $readUtc
            WHERE id = $id;
            """;

        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$readUtc", now.ToString("O", CultureInfo.InvariantCulture));
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<AgentLinkReplyDto> CreateAgentLinkReplyAsync(
        string? inReplyToId,
        string targetDeviceId,
        string kind,
        string title,
        string instruction,
        bool requiresLocalConfirmation,
        DateTimeOffset expiresUtc,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        var normalizedExpires = expiresUtc.ToUniversalTime();

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agentlink_replies (
                id, in_reply_to_id, target_device_id, kind, title, instruction,
                requires_local_confirmation, status, outcome, created_utc, expires_utc, acknowledged_utc)
            VALUES (
                $id, $inReplyToId, $targetDeviceId, $kind, $title, $instruction,
                $requiresConfirmation, 'pending', NULL, $createdUtc, $expiresUtc, NULL);
            """;

        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$inReplyToId", (object?)inReplyToId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$targetDeviceId", targetDeviceId);
        cmd.Parameters.AddWithValue("$kind", kind);
        cmd.Parameters.AddWithValue("$title", title);
        cmd.Parameters.AddWithValue("$instruction", instruction);
        cmd.Parameters.AddWithValue("$requiresConfirmation", requiresLocalConfirmation ? 1 : 0);
        cmd.Parameters.AddWithValue("$createdUtc", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$expiresUtc", normalizedExpires.ToString("O", CultureInfo.InvariantCulture));

        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return new AgentLinkReplyDto(
            id, inReplyToId, targetDeviceId, kind, title, instruction,
            requiresLocalConfirmation, "pending", null, now, normalizedExpires, null);
    }

    public async Task<IReadOnlyList<AgentLinkReplyDto>> GetAgentLinkRepliesAsync(
        string? targetDeviceId,
        bool includeAcknowledged,
        bool includeExpired,
        int limit,
        CancellationToken cancellationToken)
    {
        var clampedLimit = Math.Clamp(limit, 1, 100);
        var now = DateTimeOffset.UtcNow;
        var items = new List<AgentLinkReplyDto>();

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        var conditions = new List<string>();
        if (!string.IsNullOrWhiteSpace(targetDeviceId))
        {
            conditions.Add("target_device_id = $deviceId");
            cmd.Parameters.AddWithValue("$deviceId", targetDeviceId.Trim());
        }

        if (!includeAcknowledged)
        {
            conditions.Add("status = 'pending'");
        }

        var whereClause = conditions.Count > 0 ? $"WHERE {string.Join(" AND ", conditions)}" : string.Empty;
        cmd.CommandText = $"""
            SELECT id, in_reply_to_id, target_device_id, kind, title, instruction,
                   requires_local_confirmation, status, outcome, created_utc, expires_utc, acknowledged_utc
            FROM agentlink_replies
            {whereClause}
            ORDER BY created_utc ASC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", clampedLimit);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var expires = DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            if (!includeExpired && expires <= now)
            {
                continue;
            }

            items.Add(new AgentLinkReplyDto(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt32(6) != 0,
                reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                expires,
                reader.IsDBNull(11) ? null : DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return items;
    }

    public async Task<bool> AcknowledgeAgentLinkReplyAsync(
        string id,
        string outcome,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE agentlink_replies
            SET status = 'acknowledged', outcome = $outcome, acknowledged_utc = $ackUtc
            WHERE id = $id;
            """;

        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$ackUtc", now.ToString("O", CultureInfo.InvariantCulture));
        return await cmd.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task RevokeKeyAsync(string keyId, string reason, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO revoked_api_keys (key_id, revoked_utc, reason)
            VALUES ($keyId, $revokedUtc, $reason);
            """;

        cmd.Parameters.AddWithValue("$keyId", keyId.Trim());
        cmd.Parameters.AddWithValue("$revokedUtc", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$reason", reason);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<bool> IsKeyRevokedAsync(string keyId, CancellationToken cancellationToken)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM revoked_api_keys WHERE key_id = $keyId COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$keyId", keyId.Trim());
        var result = await cmd.ExecuteScalarAsync(cancellationToken);
        return result is not null;
    }

    public async Task RecordAuditAsync(
        string method,
        string path,
        string keyId,
        string role,
        int statusCode,
        string outcome,
        string summary,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO backend_audit_log (
                timestamp_utc, method, path, key_id, role, status_code, outcome, summary)
            VALUES (
                $timestampUtc, $method, $path, $keyId, $role, $statusCode, $outcome, $summary);
            """;

        cmd.Parameters.AddWithValue("$timestampUtc", now.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$method", method);
        cmd.Parameters.AddWithValue("$path", path);
        cmd.Parameters.AddWithValue("$keyId", keyId);
        cmd.Parameters.AddWithValue("$role", role);
        cmd.Parameters.AddWithValue("$statusCode", statusCode);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$summary", summary.Length > 200 ? summary[..200] : summary);

        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<BackendAuditEntryDto>> GetRecentAuditEntriesAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        var clampedLimit = Math.Clamp(limit, 1, 200);
        var entries = new List<BackendAuditEntryDto>();

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, method, path, key_id, role, status_code, outcome, summary
            FROM backend_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", clampedLimit);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            entries.Add(new BackendAuditEntryDto(
                reader.GetInt64(0),
                DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt32(6),
                reader.GetString(7),
                reader.GetString(8)));
        }

        return entries;
    }

    private void InitializeSchema()
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode = WAL;
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS encrypted_reports (
                id TEXT PRIMARY KEY,
                device_id TEXT NOT NULL,
                sequence INTEGER NOT NULL,
                snapshot_id TEXT NOT NULL,
                format_version TEXT NOT NULL,
                captured_utc TEXT NOT NULL,
                received_utc TEXT NOT NULL,
                content_sha256 TEXT NOT NULL,
                previous_chain_hash TEXT NOT NULL,
                chain_hash TEXT NOT NULL,
                envelope_json TEXT NOT NULL,
                payload_bytes INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_encrypted_reports_device_seq
                ON encrypted_reports (device_id, sequence DESC);

            CREATE TABLE IF NOT EXISTS agentlink_outbox (
                id TEXT PRIMARY KEY,
                item_type TEXT NOT NULL,
                device_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                severity TEXT NOT NULL,
                title TEXT NOT NULL,
                body TEXT NOT NULL,
                report_sequence INTEGER NULL,
                chain_hash_prefix TEXT NULL,
                correlation_id TEXT NULL,
                status TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                read_utc TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_agentlink_outbox_status_created
                ON agentlink_outbox (status, created_utc ASC);

            CREATE TABLE IF NOT EXISTS agentlink_replies (
                id TEXT PRIMARY KEY,
                in_reply_to_id TEXT NULL,
                target_device_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                title TEXT NOT NULL,
                instruction TEXT NOT NULL,
                requires_local_confirmation INTEGER NOT NULL,
                status TEXT NOT NULL,
                outcome TEXT NULL,
                created_utc TEXT NOT NULL,
                expires_utc TEXT NOT NULL,
                acknowledged_utc TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_agentlink_replies_device_status
                ON agentlink_replies (target_device_id, status, created_utc ASC);

            CREATE TABLE IF NOT EXISTS revoked_api_keys (
                key_id TEXT PRIMARY KEY,
                revoked_utc TEXT NOT NULL,
                reason TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS backend_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                method TEXT NOT NULL,
                path TEXT NOT NULL,
                key_id TEXT NOT NULL,
                role TEXT NOT NULL,
                status_code INTEGER NOT NULL,
                outcome TEXT NOT NULL,
                summary TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);
        return conn;
    }
}

