using System.Globalization;
using System.Text.Json;
using Grail.Backend.Models;
using Grail.Core.Sync;
using Microsoft.Data.Sqlite;

namespace Grail.Backend.Storage;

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
        var envPath = Environment.GetEnvironmentVariable("GRAIL_BACKEND_DB_PATH");
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            return Path.GetFullPath(envPath.Trim());
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(localAppData, "Grail", "backend.db");
        }

        return Path.Combine(Path.GetTempPath(), "grail-backend.db");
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
        var now = DateTimeOffset.UtcNow;
        var nowIso = now.ToString("O", CultureInfo.InvariantCulture);

        await using var conn = await OpenConnectionAsync(cancellationToken);

        await using (var existingCmd = conn.CreateCommand())
        {
            existingCmd.CommandText = """
                SELECT id, device_id, sequence, snapshot_id, format_version,
                       captured_utc, content_sha256, previous_chain_hash,
                       chain_hash, payload_bytes
                FROM encrypted_reports
                WHERE device_id = $deviceId AND chain_hash = $chainHash
                LIMIT 1;
                """;
            existingCmd.Parameters.AddWithValue("$deviceId", deviceId);
            existingCmd.Parameters.AddWithValue("$chainHash", envelope.ChainHash);

            await using var reader = await existingCmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                string existingId = reader.GetString(0);
                var existingDto = new EncryptedReportMetadataDto(
                    existingId,
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    now,
                    reader.GetString(6),
                    reader.GetString(7),
                    reader.GetString(8),
                    reader.GetInt32(9));
                await reader.CloseAsync();

                await using var updateCmd = conn.CreateCommand();
                updateCmd.CommandText = """
                    UPDATE encrypted_reports
                    SET received_utc = $receivedUtc
                    WHERE id = $id;
                    """;
                updateCmd.Parameters.AddWithValue("$receivedUtc", nowIso);
                updateCmd.Parameters.AddWithValue("$id", existingId);
                await updateCmd.ExecuteNonQueryAsync(cancellationToken);

                return existingDto;
            }
        }

        var id = Guid.NewGuid().ToString("N");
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
        cmd.Parameters.AddWithValue("$receivedUtc", nowIso);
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

    public async Task TouchDeviceContactAsync(
        string deviceId,
        DateTimeOffset timestampUtc,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        string ts = timestampUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO device_status (device_id, state, last_contact_utc)
            VALUES ($deviceId, 'online', $ts)
            ON CONFLICT(device_id) DO UPDATE SET last_contact_utc = $ts;
            """;
        cmd.Parameters.AddWithValue("$deviceId", deviceId.Trim());
        cmd.Parameters.AddWithValue("$ts", ts);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RecordDevicePowerStateAsync(
        string deviceId,
        string state,
        string title,
        string source,
        DateTimeOffset timestampUtc,
        CancellationToken cancellationToken)
    {
        string normalizedDevice = deviceId.Trim();
        string ts = timestampUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        string safeTitle = title.Length > 200 ? title[..200] : title;
        string safeSource = source.Length > 64 ? source[..64] : source;

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO device_status (
                device_id, state, last_contact_utc, last_power_event_utc, last_power_event_title, last_power_event_source)
            VALUES (
                $deviceId, $state, $ts, $ts, $title, $source)
            ON CONFLICT(device_id) DO UPDATE SET
                state = $state,
                last_contact_utc = $ts,
                last_power_event_utc = $ts,
                last_power_event_title = $title,
                last_power_event_source = $source;
            """;
        cmd.Parameters.AddWithValue("$deviceId", normalizedDevice);
        cmd.Parameters.AddWithValue("$state", state);
        cmd.Parameters.AddWithValue("$ts", ts);
        cmd.Parameters.AddWithValue("$title", safeTitle);
        cmd.Parameters.AddWithValue("$source", safeSource);
        await cmd.ExecuteNonQueryAsync(cancellationToken);

        if (string.Equals(state, "online", StringComparison.OrdinalIgnoreCase))
        {
            await using var verifyCmd = conn.CreateCommand();
            verifyCmd.CommandText = """
                UPDATE wake_requests
                SET status = 'verified_online', updated_utc = $ts, verified_online_utc = $ts
                WHERE id = (
                    SELECT id FROM wake_requests
                    WHERE device_id = $deviceId AND status IN ('manual_required', 'pending_relay', 'sent')
                    ORDER BY requested_utc DESC
                    LIMIT 1
                );
                """;
            verifyCmd.Parameters.AddWithValue("$deviceId", normalizedDevice);
            verifyCmd.Parameters.AddWithValue("$ts", ts);
            await verifyCmd.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task<AgentLinkWakeRecordDto> CreateWakeRequestAsync(
        string deviceId,
        string channel,
        string deliveryMode,
        bool magicPacketSent,
        string status,
        string message,
        string? reason,
        CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        var ts = now.ToString("O", CultureInfo.InvariantCulture);

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO wake_requests (
                id, device_id, channel, delivery_mode, magic_packet_sent,
                status, message, reason, outcome_note, requested_utc, updated_utc, verified_online_utc)
            VALUES (
                $id, $deviceId, $channel, $deliveryMode, $magicPacketSent,
                $status, $message, $reason, NULL, $ts, $ts, NULL);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$deviceId", deviceId);
        cmd.Parameters.AddWithValue("$channel", channel);
        cmd.Parameters.AddWithValue("$deliveryMode", deliveryMode);
        cmd.Parameters.AddWithValue("$magicPacketSent", magicPacketSent ? 1 : 0);
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$message", message);
        cmd.Parameters.AddWithValue("$reason", (object?)reason ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ts", ts);
        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return new AgentLinkWakeRecordDto(
            id, deviceId, channel, deliveryMode, magicPacketSent,
            status, message, reason, null, now, now, null);
    }

    public async Task<IReadOnlyList<AgentLinkWakeRecordDto>> ListWakeRequestsAsync(
        string? deviceId,
        bool pendingOnly,
        int limit,
        CancellationToken cancellationToken)
    {
        var clampedLimit = Math.Clamp(limit, 1, 50);
        var items = new List<AgentLinkWakeRecordDto>();

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        var conditions = new List<string>();
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            conditions.Add("device_id = $deviceId");
            cmd.Parameters.AddWithValue("$deviceId", deviceId.Trim());
        }

        if (pendingOnly)
        {
            conditions.Add("status = 'pending_relay'");
        }

        var whereClause = conditions.Count > 0 ? $"WHERE {string.Join(" AND ", conditions)}" : string.Empty;
        cmd.CommandText = $"""
            SELECT id, device_id, channel, delivery_mode, magic_packet_sent,
                   status, message, reason, outcome_note, requested_utc, updated_utc, verified_online_utc
            FROM wake_requests
            {whereClause}
            ORDER BY requested_utc DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", clampedLimit);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadWakeRecord(reader));
        }

        return items;
    }

    public async Task<AgentLinkWakeRecordDto?> UpdateWakeRequestOutcomeAsync(
        string id,
        string status,
        string? note,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var ts = now.ToString("O", CultureInfo.InvariantCulture);
        bool isVerified = string.Equals(status, "verified_online", StringComparison.OrdinalIgnoreCase);

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = isVerified
            ? """
              UPDATE wake_requests
              SET status = $status, outcome_note = COALESCE($note, outcome_note), updated_utc = $ts, verified_online_utc = $ts
              WHERE id = $id;
              """
            : """
              UPDATE wake_requests
              SET status = $status, outcome_note = COALESCE($note, outcome_note), updated_utc = $ts
              WHERE id = $id;
              """;
        cmd.Parameters.AddWithValue("$id", id.Trim());
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ts", ts);
        if (await cmd.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            return null;
        }

        await using var getCmd = conn.CreateCommand();
        getCmd.CommandText = """
            SELECT id, device_id, channel, delivery_mode, magic_packet_sent,
                   status, message, reason, outcome_note, requested_utc, updated_utc, verified_online_utc
            FROM wake_requests
            WHERE id = $id
            LIMIT 1;
            """;
        getCmd.Parameters.AddWithValue("$id", id.Trim());
        await using var reader = await getCmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadWakeRecord(reader) : null;
    }

    public async Task<DevicePowerStatusDto?> GetDeviceStatusAsync(
        string? deviceId,
        CancellationToken cancellationToken)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(deviceId)
            ? """
              SELECT device_id, state, last_contact_utc, last_power_event_utc, last_power_event_title, last_power_event_source
              FROM device_status
              ORDER BY last_contact_utc DESC
              LIMIT 1;
              """
            : """
              SELECT device_id, state, last_contact_utc, last_power_event_utc, last_power_event_title, last_power_event_source
              FROM device_status
              WHERE device_id = $deviceId
              LIMIT 1;
              """;
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            cmd.Parameters.AddWithValue("$deviceId", deviceId.Trim());
        }

        string? resolvedDeviceId = null;
        string state = "unknown";
        DateTimeOffset lastContact = DateTimeOffset.MinValue;
        DateTimeOffset? lastPowerEventUtc = null;
        string? lastPowerEventTitle = null;
        string? lastPowerEventSource = null;

        await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
            {
                resolvedDeviceId = reader.GetString(0);
                state = reader.GetString(1);
                lastContact = DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                lastPowerEventUtc = reader.IsDBNull(3) ? null : DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                lastPowerEventTitle = reader.IsDBNull(4) ? null : reader.GetString(4);
                lastPowerEventSource = reader.IsDBNull(5) ? null : reader.GetString(5);
            }
        }

        if (resolvedDeviceId is null)
        {
            return null;
        }

        AgentLinkWakeRecordDto? lastWake = null;
        await using (var wakeCmd = conn.CreateCommand())
        {
            wakeCmd.CommandText = """
                SELECT id, device_id, channel, delivery_mode, magic_packet_sent,
                       status, message, reason, outcome_note, requested_utc, updated_utc, verified_online_utc
                FROM wake_requests
                WHERE device_id = $deviceId
                ORDER BY requested_utc DESC
                LIMIT 1;
                """;
            wakeCmd.Parameters.AddWithValue("$deviceId", resolvedDeviceId);
            await using var wakeReader = await wakeCmd.ExecuteReaderAsync(cancellationToken);
            if (await wakeReader.ReadAsync(cancellationToken))
            {
                lastWake = ReadWakeRecord(wakeReader);
            }
        }

        return new DevicePowerStatusDto(
            resolvedDeviceId,
            state,
            lastContact,
            lastPowerEventUtc,
            lastPowerEventTitle,
            lastPowerEventSource,
            lastWake);
    }

    public async Task<RemoteCommandRecordDto> CreateRemoteCommandAsync(
        string id,
        string deviceId,
        string toolName,
        string argumentsJson,
        string argumentsSha256,
        string nonce,
        string signature,
        bool whatsAppConfirmed,
        string? whatsAppConfirmationRef,
        string requestedByKeyId,
        DateTimeOffset createdUtc,
        DateTimeOffset expiresUtc,
        CancellationToken cancellationToken)
    {
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agentlink_commands (
                id, device_id, tool_name, arguments_json, arguments_sha256,
                nonce, signature, whatsapp_confirmed, whatsapp_confirmation_ref,
                requested_by, status, confirmation_tier, policy_decision,
                whatsapp_summary, dashboard_detail, error_code, duration_ms,
                created_utc, expires_utc, dispatched_utc, completed_utc)
            VALUES (
                $id, $deviceId, $toolName, $argumentsJson, $argumentsSha256,
                $nonce, $signature, $waConfirmed, $waRef,
                $requestedBy, 'pending', NULL, NULL,
                NULL, NULL, NULL, NULL,
                $createdUtc, $expiresUtc, NULL, NULL);
            """;

        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$deviceId", deviceId);
        cmd.Parameters.AddWithValue("$toolName", toolName);
        cmd.Parameters.AddWithValue("$argumentsJson", argumentsJson);
        cmd.Parameters.AddWithValue("$argumentsSha256", argumentsSha256);
        cmd.Parameters.AddWithValue("$nonce", nonce);
        cmd.Parameters.AddWithValue("$signature", signature);
        cmd.Parameters.AddWithValue("$waConfirmed", whatsAppConfirmed ? 1 : 0);
        cmd.Parameters.AddWithValue("$waRef", (object?)whatsAppConfirmationRef ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$requestedBy", requestedByKeyId);
        cmd.Parameters.AddWithValue("$createdUtc", createdUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$expiresUtc", expiresUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));

        await cmd.ExecuteNonQueryAsync(cancellationToken);

        return new RemoteCommandRecordDto(
            id, deviceId, toolName, "pending", whatsAppConfirmed,
            null, null, null, null, null, null,
            createdUtc.ToUniversalTime(), expiresUtc.ToUniversalTime(), null, null);
    }

    public async Task<(IReadOnlyList<RemoteCommandEnvelopeDto> Commands, bool HasMore)> DequeuePendingRemoteCommandsAsync(
        string deviceId,
        int limit,
        CancellationToken cancellationToken)
    {
        int clampedLimit = Math.Clamp(limit, 1, 20);
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        string nowIso = nowUtc.ToString("O", CultureInfo.InvariantCulture);

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

        // Expire any overdue pending commands first.
        await using (var expireCmd = conn.CreateCommand())
        {
            expireCmd.Transaction = tx;
            expireCmd.CommandText = """
                UPDATE agentlink_commands
                SET status = 'expired', error_code = 'CommandExpired'
                WHERE device_id = $deviceId AND status = 'pending' AND expires_utc <= $nowIso;
                """;
            expireCmd.Parameters.AddWithValue("$deviceId", deviceId.Trim());
            expireCmd.Parameters.AddWithValue("$nowIso", nowIso);
            await expireCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        var items = new List<RemoteCommandEnvelopeDto>();
        bool hasMore = false;

        await using (var selectCmd = conn.CreateCommand())
        {
            selectCmd.Transaction = tx;
            selectCmd.CommandText = """
                SELECT id, device_id, tool_name, arguments_json, arguments_sha256,
                       nonce, signature, whatsapp_confirmed, whatsapp_confirmation_ref,
                       created_utc, expires_utc
                FROM agentlink_commands
                WHERE device_id = $deviceId AND status = 'pending' AND expires_utc > $nowIso
                ORDER BY created_utc ASC
                LIMIT $limitPlusOne;
                """;
            selectCmd.Parameters.AddWithValue("$deviceId", deviceId.Trim());
            selectCmd.Parameters.AddWithValue("$nowIso", nowIso);
            selectCmd.Parameters.AddWithValue("$limitPlusOne", clampedLimit + 1);

            await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (items.Count >= clampedLimit)
                {
                    hasMore = true;
                    break;
                }

                items.Add(new RemoteCommandEnvelopeDto(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetInt32(7) != 0,
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }
        }

        foreach (RemoteCommandEnvelopeDto item in items)
        {
            await using var updCmd = conn.CreateCommand();
            updCmd.Transaction = tx;
            updCmd.CommandText = """
                UPDATE agentlink_commands
                SET status = 'dispatched', dispatched_utc = $nowIso
                WHERE id = $id AND status = 'pending';
                """;
            updCmd.Parameters.AddWithValue("$id", item.Id);
            updCmd.Parameters.AddWithValue("$nowIso", nowIso);
            await updCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return (items, hasMore);
    }

    public async Task<RemoteCommandRecordDto?> CompleteRemoteCommandAsync(
        string commandId,
        string status,
        string? confirmationTier,
        string? policyDecision,
        string? whatsAppSummary,
        string? dashboardDetail,
        string? errorCode,
        long? durationMs,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return null;
        }

        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using (var updCmd = conn.CreateCommand())
        {
            updCmd.CommandText = """
                UPDATE agentlink_commands
                SET status = $status,
                    confirmation_tier = $tier,
                    policy_decision = $policyDecision,
                    whatsapp_summary = $waSummary,
                    dashboard_detail = $dashDetail,
                    error_code = $errorCode,
                    duration_ms = $durationMs,
                    completed_utc = $completedUtc
                WHERE id = $id;
                """;
            updCmd.Parameters.AddWithValue("$id", commandId.Trim());
            updCmd.Parameters.AddWithValue("$status", status);
            updCmd.Parameters.AddWithValue("$tier", (object?)confirmationTier ?? DBNull.Value);
            updCmd.Parameters.AddWithValue("$policyDecision", (object?)policyDecision ?? DBNull.Value);
            updCmd.Parameters.AddWithValue("$waSummary", (object?)whatsAppSummary ?? DBNull.Value);
            updCmd.Parameters.AddWithValue("$dashDetail", (object?)dashboardDetail ?? DBNull.Value);
            updCmd.Parameters.AddWithValue("$errorCode", (object?)errorCode ?? DBNull.Value);
            updCmd.Parameters.AddWithValue("$durationMs", (object?)durationMs ?? DBNull.Value);
            updCmd.Parameters.AddWithValue("$completedUtc", nowIso);

            int affected = await updCmd.ExecuteNonQueryAsync(cancellationToken);
            if (affected == 0)
            {
                return null;
            }
        }

        return await GetRemoteCommandByIdAsync(commandId, cancellationToken);
    }

    public async Task<RemoteCommandRecordDto?> GetRemoteCommandByIdAsync(
        string commandId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(commandId))
        {
            return null;
        }

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, device_id, tool_name, status, whatsapp_confirmed,
                   confirmation_tier, policy_decision, whatsapp_summary, dashboard_detail,
                   error_code, duration_ms, created_utc, expires_utc, dispatched_utc, completed_utc
            FROM agentlink_commands
            WHERE id = $id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", commandId.Trim());

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRemoteCommandRecord(reader) : null;
    }

    public async Task<IReadOnlyList<RemoteCommandRecordDto>> ListRecentRemoteCommandsAsync(
        string? deviceId,
        int limit,
        CancellationToken cancellationToken)
    {
        int clampedLimit = Math.Clamp(limit, 1, 100);
        var items = new List<RemoteCommandRecordDto>();

        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(deviceId)
            ? """
              SELECT id, device_id, tool_name, status, whatsapp_confirmed,
                     confirmation_tier, policy_decision, whatsapp_summary, dashboard_detail,
                     error_code, duration_ms, created_utc, expires_utc, dispatched_utc, completed_utc
              FROM agentlink_commands
              ORDER BY created_utc DESC
              LIMIT $limit;
              """
            : """
              SELECT id, device_id, tool_name, status, whatsapp_confirmed,
                     confirmation_tier, policy_decision, whatsapp_summary, dashboard_detail,
                     error_code, duration_ms, created_utc, expires_utc, dispatched_utc, completed_utc
              FROM agentlink_commands
              WHERE device_id = $deviceId
              ORDER BY created_utc DESC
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
            items.Add(ReadRemoteCommandRecord(reader));
        }

        return items;
    }

    public async Task<int> CountPendingRemoteCommandsAsync(string deviceId, CancellationToken cancellationToken)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        await using var conn = await OpenConnectionAsync(cancellationToken);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(1)
            FROM agentlink_commands
            WHERE device_id = $deviceId AND status = 'pending' AND expires_utc > $nowIso;
            """;
        cmd.Parameters.AddWithValue("$deviceId", deviceId.Trim());
        cmd.Parameters.AddWithValue("$nowIso", nowIso);

        object? scalar = await cmd.ExecuteScalarAsync(cancellationToken);
        return scalar is null ? 0 : Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
    }

    private static RemoteCommandRecordDto ReadRemoteCommandRecord(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4) != 0,
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetInt64(10),
            DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            DateTimeOffset.Parse(reader.GetString(12), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            reader.IsDBNull(13) ? null : DateTimeOffset.Parse(reader.GetString(13), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            reader.IsDBNull(14) ? null : DateTimeOffset.Parse(reader.GetString(14), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    private static AgentLinkWakeRecordDto ReadWakeRecord(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt32(4) != 0,
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            DateTimeOffset.Parse(reader.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            reader.IsDBNull(11) ? null : DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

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

            CREATE TABLE IF NOT EXISTS device_status (
                device_id TEXT PRIMARY KEY,
                state TEXT NOT NULL,
                last_contact_utc TEXT NOT NULL,
                last_power_event_utc TEXT NULL,
                last_power_event_title TEXT NULL,
                last_power_event_source TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS wake_requests (
                id TEXT PRIMARY KEY,
                device_id TEXT NOT NULL,
                channel TEXT NOT NULL,
                delivery_mode TEXT NOT NULL,
                magic_packet_sent INTEGER NOT NULL,
                status TEXT NOT NULL,
                message TEXT NOT NULL,
                reason TEXT NULL,
                outcome_note TEXT NULL,
                requested_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL,
                verified_online_utc TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_wake_requests_device_requested
                ON wake_requests (device_id, requested_utc DESC);

            CREATE TABLE IF NOT EXISTS agentlink_commands (
                id TEXT PRIMARY KEY,
                device_id TEXT NOT NULL,
                tool_name TEXT NOT NULL,
                arguments_json TEXT NOT NULL,
                arguments_sha256 TEXT NOT NULL,
                nonce TEXT NOT NULL UNIQUE,
                signature TEXT NOT NULL,
                whatsapp_confirmed INTEGER NOT NULL,
                whatsapp_confirmation_ref TEXT NULL,
                requested_by TEXT NOT NULL,
                status TEXT NOT NULL,
                confirmation_tier TEXT NULL,
                policy_decision TEXT NULL,
                whatsapp_summary TEXT NULL,
                dashboard_detail TEXT NULL,
                error_code TEXT NULL,
                duration_ms INTEGER NULL,
                created_utc TEXT NOT NULL,
                expires_utc TEXT NOT NULL,
                dispatched_utc TEXT NULL,
                completed_utc TEXT NULL
            );

            CREATE INDEX IF NOT EXISTS ix_agentlink_commands_device_status
                ON agentlink_commands (device_id, status, created_utc ASC);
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

