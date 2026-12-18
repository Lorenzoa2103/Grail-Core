using System.Globalization;
using Grail.Core.Agent;
using Grail.Core.AgentLink;
using Grail.Core.Antigravity;
using Grail.Core.Autonomy;
using Grail.Core.BrowserCopilot;
using Grail.Core.DelegatedWorker;
using Grail.Core.Elevated;
using Grail.Core.FileNavigation;
using Grail.Core.Memory;
using Grail.Core.Observer;
using Grail.Core.OsCopilot;
using Grail.Core.Perception;
using Grail.Core.Power;
using Grail.Core.Gemini;
using Grail.Core.Security;
using Grail.Core.Settings;
using Grail.Core.Tools;
using Grail.Core.UiAutomation;
using Grail.Core.Voice;
using Grail.Core.Vision;
using Microsoft.Data.Sqlite;

namespace Grail.Core.Storage;

public sealed record ChatConversation(
    string Id,
    string Title,
    string? LastInteractionId,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    string? LastMessagePreview = null,
    int MessageCount = 0);

public sealed record ChatMessage(
    long Id,
    string ConversationId,
    string Role,
    string Content,
    string? Model,
    DateTimeOffset CreatedUtc,
    string? FallbackReason = null);

public sealed record ChatRoutingAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string? ConversationId,
    string Intent,
    int EstimatedTokens,
    int ToolsCount,
    int HistoryCount,
    bool WasEscalated,
    bool HadFallback,
    string ModelUsed,
    bool IsSuccess,
    string Summary);

public sealed record ApiAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string Model,
    bool IsSuccess,
    int? HttpStatusCode,
    string ErrorKind,
    string Summary);

public sealed record ToolAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string? ConversationId,
    string ToolName,
    string RiskLevel,
    bool IsSuccess,
    bool WasTruncated,
    int OutputLength,
    string Summary);

public sealed record PolicyAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string? ConversationId,
    string ToolName,
    string RiskLevel,
    string Decision,
    string ReasonCode);

public sealed record VoiceSessionAuditEntry(
    long Id,
    string SessionId,
    DateTimeOffset StartedUtc,
    DateTimeOffset? EndedUtc,
    string Model,
    string EndReason,
    int AudioChunksSent,
    int AudioChunksReceived,
    int ToolCallsCount);

public sealed record ProviderTokenUsageSummary(
    string Provider,
    long TodayInputTokens,
    long TodayOutputTokens,
    int TodayCalls,
    long TotalInputTokens,
    long TotalOutputTokens,
    int TotalCalls)
{
    public long TodayTotalTokens => TodayInputTokens + TodayOutputTokens;
    public long AllTimeTotalTokens => TotalInputTokens + TotalOutputTokens;
}

public sealed record SnapshotAuditEntry(
    long Id,
    string SnapshotId,
    DateTimeOffset TimestampUtc,
    string SchemaVersion,
    string TriggerSource,
    bool IsSuccess,
    string FileName,
    long FileSizeBytes,
    int DriversCount,
    int AppsCount,
    int ServicesCount,
    int NetworkInterfacesCount,
    int DisksCount,
    int RecentErrorsCount,
    int RedactionsApplied,
    string Summary);

public sealed record SnapshotChainAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string TriggerSource,
    bool IsSuccess,
    int EntriesCount,
    int IssuesCount,
    int ChangesCount,
    string? FromSnapshotId,
    string? ToSnapshotId,
    string? ChainHashPrefix,
    string Summary);

public sealed record ReportSyncAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string TriggerSource,
    bool IsSuccess,
    int? HttpStatusCode,
    int? Sequence,
    string? ChainHashPrefix,
    int PendingCount,
    string Summary);

public sealed record McpAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string SessionId,
    string Method,
    string? ToolName,
    string? RiskLevel,
    string? PolicyDecision,
    bool IsSuccess,
    bool WasTruncated,
    int OutputLength,
    string Summary);

public sealed record MemoryAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string Layer,
    bool IsSuccess,
    int ItemCount,
    string Summary);

/// <summary>
/// Local SQLite store (outside the repository) for chat history and non-sensitive API call audit logs.
/// </summary>
public sealed class SqliteChatStore : IFileNavigationAuditSink, IPowerAuditSink, IObserverAuditSink, IMemoryAuditSink, IAgentAuditSink, IPerceptionAuditSink, IAutonomyAuditSink, IVoiceReadyAuditSink, ICopilotEyesAuditSink, IBrowserCopilotAuditSink, IOsCopilotAuditSink, IDelegatedWorkerAuditSink
{
    private readonly string _connectionString;

    public string DatabasePath { get; }

    public SqliteChatStore(string? databasePath = null)
    {
        DatabasePath = string.IsNullOrWhiteSpace(databasePath)
            ? GetDefaultDatabasePath()
            : databasePath;

        string? directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false
        }.ToString();

        InitializeSchema();
    }

    public ChatConversation CreateConversation(string? title = null)
    {
        string id = Guid.NewGuid().ToString("N");
        string effectiveTitle = string.IsNullOrWhiteSpace(title) ? "Nuova chat" : title.Trim();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string nowIso = now.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO conversations (id, title, last_interaction_id, created_utc, updated_utc)
            VALUES ($id, $title, NULL, $created, $updated);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$title", effectiveTitle);
        cmd.Parameters.AddWithValue("$created", nowIso);
        cmd.Parameters.AddWithValue("$updated", nowIso);
        cmd.ExecuteNonQuery();

        return new ChatConversation(id, effectiveTitle, null, now, now);
    }

    public ChatConversation? GetLatestConversation()
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, last_interaction_id, created_utc, updated_utc
            FROM conversations
            ORDER BY updated_utc DESC, rowid DESC
            LIMIT 1;
            """;

        using SqliteDataReader reader = cmd.ExecuteReader();
        return reader.Read() ? ReadConversation(reader) : null;
    }

    public ChatConversation? GetConversation(string conversationId)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, last_interaction_id, created_utc, updated_utc
            FROM conversations
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", conversationId);

        using SqliteDataReader reader = cmd.ExecuteReader();
        return reader.Read() ? ReadConversation(reader) : null;
    }

    public IReadOnlyList<ChatConversation> GetConversations(int limit = 50)
    {
        int effectiveLimit = Math.Clamp(limit, 1, 200);
        var conversations = new List<ChatConversation>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT c.id, c.title, c.last_interaction_id, c.created_utc, c.updated_utc,
                   (SELECT m.content FROM chat_messages m WHERE m.conversation_id = c.id ORDER BY m.id DESC LIMIT 1) AS last_preview,
                   (SELECT COUNT(*) FROM chat_messages m WHERE m.conversation_id = c.id) AS msg_count
            FROM conversations c
            ORDER BY c.updated_utc DESC, c.rowid DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", effectiveLimit);

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            conversations.Add(new ChatConversation(
                Id: reader.GetString(0),
                Title: reader.GetString(1),
                LastInteractionId: reader.IsDBNull(2) ? null : reader.GetString(2),
                CreatedUtc: DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                UpdatedUtc: DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                LastMessagePreview: reader.IsDBNull(5) ? null : reader.GetString(5),
                MessageCount: reader.GetInt32(6)));
        }

        return conversations;
    }

    public bool UpdateConversationTitle(string conversationId, string title)
    {
        if (string.IsNullOrWhiteSpace(conversationId) || string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        string cleanTitle = title.Trim();
        if (cleanTitle.Length > 80)
        {
            cleanTitle = cleanTitle[..80].TrimEnd();
        }

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE conversations
            SET title = $title
            WHERE id = $convId;
            """;
        cmd.Parameters.AddWithValue("$title", cleanTitle);
        cmd.Parameters.AddWithValue("$convId", conversationId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool DeleteConversation(string conversationId)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            return false;
        }

        using SqliteConnection connection = OpenConnection();
        using SqliteTransaction tx = connection.BeginTransaction();

        using (SqliteCommand deleteMsgs = connection.CreateCommand())
        {
            deleteMsgs.Transaction = tx;
            deleteMsgs.CommandText = "DELETE FROM chat_messages WHERE conversation_id = $convId;";
            deleteMsgs.Parameters.AddWithValue("$convId", conversationId);
            deleteMsgs.ExecuteNonQuery();
        }

        int deleted;
        using (SqliteCommand deleteConv = connection.CreateCommand())
        {
            deleteConv.Transaction = tx;
            deleteConv.CommandText = "DELETE FROM conversations WHERE id = $convId;";
            deleteConv.Parameters.AddWithValue("$convId", conversationId);
            deleted = deleteConv.ExecuteNonQuery();
        }

        tx.Commit();
        return deleted > 0;
    }

    public ChatMessage AddMessage(
        string conversationId,
        string role,
        string content,
        string? model = null,
        string? fallbackReason = null)
    {
        if (string.IsNullOrWhiteSpace(conversationId))
        {
            throw new ArgumentException("Conversation ID obbligatorio.", nameof(conversationId));
        }

        if (role is not ("user" or "model"))
        {
            throw new ArgumentException("Ruolo non valido: usare 'user' o 'model'.", nameof(role));
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new ArgumentException("Contenuto messaggio obbligatorio.", nameof(content));
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        string nowIso = now.ToString("O", CultureInfo.InvariantCulture);
        string cleanContent = content.Trim();

        using SqliteConnection connection = OpenConnection();
        using SqliteTransaction tx = connection.BeginTransaction();

        long id;
        using (SqliteCommand insert = connection.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO chat_messages (conversation_id, role, content, model, created_utc, fallback_reason)
                VALUES ($convId, $role, $content, $model, $created, $fallbackReason);
                SELECT last_insert_rowid();
                """;
            insert.Parameters.AddWithValue("$convId", conversationId);
            insert.Parameters.AddWithValue("$role", role);
            insert.Parameters.AddWithValue("$content", cleanContent);
            insert.Parameters.AddWithValue("$model", (object?)model ?? DBNull.Value);
            insert.Parameters.AddWithValue("$created", nowIso);
            insert.Parameters.AddWithValue("$fallbackReason", string.IsNullOrWhiteSpace(fallbackReason) ? DBNull.Value : fallbackReason.Trim());
            id = (long)(insert.ExecuteScalar() ?? 0L);
        }

        using (SqliteCommand update = connection.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText = """
                UPDATE conversations
                SET updated_utc = $updated
                WHERE id = $convId;
                """;
            update.Parameters.AddWithValue("$updated", nowIso);
            update.Parameters.AddWithValue("$convId", conversationId);
            update.ExecuteNonQuery();
        }

        tx.Commit();
        string? cleanFallback = string.IsNullOrWhiteSpace(fallbackReason) ? null : fallbackReason.Trim();
        return new ChatMessage(id, conversationId, role, cleanContent, model, now, cleanFallback);
    }

    public void UpdateLastInteractionId(string conversationId, string? interactionId)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE conversations
            SET last_interaction_id = $interactionId, updated_utc = $updated
            WHERE id = $convId;
            """;
        cmd.Parameters.AddWithValue("$interactionId", (object?)interactionId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$updated", nowIso);
        cmd.Parameters.AddWithValue("$convId", conversationId);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ChatMessage> GetMessages(string conversationId)
    {
        var messages = new List<ChatMessage>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, conversation_id, role, content, model, created_utc, fallback_reason
            FROM chat_messages
            WHERE conversation_id = $convId
            ORDER BY id ASC;
            """;
        cmd.Parameters.AddWithValue("$convId", conversationId);

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            messages.Add(new ChatMessage(
                Id: reader.GetInt64(0),
                ConversationId: reader.GetString(1),
                Role: reader.GetString(2),
                Content: reader.GetString(3),
                Model: reader.IsDBNull(4) ? null : reader.GetString(4),
                CreatedUtc: DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                FallbackReason: reader.IsDBNull(6) ? null : reader.GetString(6)));
        }

        return messages;
    }

    public void AppendChatRoutingAuditEntry(
        string? conversationId,
        string intent,
        int estimatedTokens,
        int toolsCount,
        int historyCount,
        bool wasEscalated,
        bool hadFallback,
        string modelUsed,
        bool isSuccess,
        string summary,
        int outputTokens = 0)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO chat_routing_audit_log (
                timestamp_utc, conversation_id, intent, estimated_tokens, output_tokens, tools_count,
                history_count, was_escalated, had_fallback, model_used, is_success, summary)
            VALUES (
                $ts, $convId, $intent, $tokens, $outTokens, $tools,
                $history, $escalated, $fallback, $model, $ok, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$convId", (object?)conversationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$intent", intent);
        cmd.Parameters.AddWithValue("$tokens", Math.Max(0, estimatedTokens));
        cmd.Parameters.AddWithValue("$outTokens", Math.Max(0, outputTokens));
        cmd.Parameters.AddWithValue("$tools", Math.Max(0, toolsCount));
        cmd.Parameters.AddWithValue("$history", Math.Max(0, historyCount));
        cmd.Parameters.AddWithValue("$escalated", wasEscalated ? 1 : 0);
        cmd.Parameters.AddWithValue("$fallback", hadFallback ? 1 : 0);
        cmd.Parameters.AddWithValue("$model", modelUsed);
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ProviderTokenUsageSummary> GetTokenUsageByProvider(DateTimeOffset? nowUtc = null)
    {
        DateTimeOffset now = nowUtc ?? DateTimeOffset.UtcNow;
        DateTimeOffset startOfDayUtc = new(now.UtcDateTime.Date, TimeSpan.Zero);
        var buckets = new Dictionary<string, (long tIn, long tOut, int tCalls, long aIn, long aOut, int aCalls)>(StringComparer.Ordinal);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT timestamp_utc, model_used, estimated_tokens, output_tokens
            FROM chat_routing_audit_log
            WHERE is_success = 1;
            """;

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            string tsRaw = reader.GetString(0);
            string model = reader.GetString(1);
            long inTok = Math.Max(0, reader.GetInt64(2));
            long outTok = reader.IsDBNull(3) ? 0 : Math.Max(0, reader.GetInt64(3));
            string provider = ClassifyProviderLabel(model);
            bool isToday = DateTimeOffset.TryParse(tsRaw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset ts)
                && ts >= startOfDayUtc;

            buckets.TryGetValue(provider, out var cur);
            cur.aIn += inTok;
            cur.aOut += outTok;
            cur.aCalls++;
            if (isToday)
            {
                cur.tIn += inTok;
                cur.tOut += outTok;
                cur.tCalls++;
            }
            buckets[provider] = cur;
        }

        return buckets
            .Select(kv => new ProviderTokenUsageSummary(kv.Key, kv.Value.tIn, kv.Value.tOut, kv.Value.tCalls, kv.Value.aIn, kv.Value.aOut, kv.Value.aCalls))
            .OrderByDescending(x => x.AllTimeTotalTokens)
            .ToList();
    }

    public static string ClassifyProviderLabel(string? modelUsed)
    {
        if (string.IsNullOrWhiteSpace(modelUsed)) return "Altro";
        string m = modelUsed.Trim();
        if (m.StartsWith("Groq", StringComparison.OrdinalIgnoreCase) || m.Contains("groq", StringComparison.OrdinalIgnoreCase)) return "Groq";
        if (m.StartsWith("OpenRouter", StringComparison.OrdinalIgnoreCase) || m.Contains("openrouter", StringComparison.OrdinalIgnoreCase) || m.Contains(":free", StringComparison.OrdinalIgnoreCase)) return "OpenRouter";
        if (m.StartsWith("Ollama", StringComparison.OrdinalIgnoreCase) || m.Contains("ollama", StringComparison.OrdinalIgnoreCase)) return "Ollama (locale)";
        if (m.Contains("gemini", StringComparison.OrdinalIgnoreCase)) return "Gemini";
        return "Custom / Altro";
    }

    public IReadOnlyList<ChatRoutingAuditEntry> GetRecentChatRoutingAuditEntries(int limit = 20)
    {
        var entries = new List<ChatRoutingAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, conversation_id, intent, estimated_tokens, tools_count,
                   history_count, was_escalated, had_fallback, model_used, is_success, summary
            FROM chat_routing_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new ChatRoutingAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                ConversationId: reader.IsDBNull(2) ? null : reader.GetString(2),
                Intent: reader.GetString(3),
                EstimatedTokens: reader.GetInt32(4),
                ToolsCount: reader.GetInt32(5),
                HistoryCount: reader.GetInt32(6),
                WasEscalated: reader.GetInt32(7) == 1,
                HadFallback: reader.GetInt32(8) == 1,
                ModelUsed: reader.GetString(9),
                IsSuccess: reader.GetInt32(10) == 1,
                Summary: reader.GetString(11)));
        }

        return entries;
    }

    public void AppendAuditEntry(
        string operation,
        string model,
        bool isSuccess,
        int? httpStatusCode,
        GeminiConnectionErrorKind errorKind)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        string safeSummary = FormatSafeAuditSummary(isSuccess, errorKind, httpStatusCode);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO api_audit_log (timestamp_utc, operation, model, is_success, http_status_code, error_kind, summary)
            VALUES ($ts, $op, $model, $ok, $status, $errKind, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$model", model);
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$status", (object?)httpStatusCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$errKind", errorKind.ToString());
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ApiAuditEntry> GetRecentAuditEntries(int limit = 20)
    {
        var entries = new List<ApiAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, model, is_success, http_status_code, error_kind, summary
            FROM api_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new ApiAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                Model: reader.GetString(3),
                IsSuccess: reader.GetInt32(4) == 1,
                HttpStatusCode: reader.IsDBNull(5) ? null : reader.GetInt32(5),
                ErrorKind: reader.GetString(6),
                Summary: reader.GetString(7)));
        }

        return entries;
    }

    public void AppendToolAuditEntry(
        string? conversationId,
        string toolName,
        ToolRiskLevel riskLevel,
        bool isSuccess,
        bool wasTruncated,
        int outputLength,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO tool_audit_log (timestamp_utc, conversation_id, tool_name, risk_level, is_success, was_truncated, output_length, summary)
            VALUES ($ts, $convId, $tool, $risk, $ok, $trunc, $len, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$convId", (object?)conversationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tool", toolName);
        cmd.Parameters.AddWithValue("$risk", riskLevel.ToString());
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$trunc", wasTruncated ? 1 : 0);
        cmd.Parameters.AddWithValue("$len", Math.Max(0, outputLength));
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ToolAuditEntry> GetRecentToolAuditEntries(int limit = 20)
    {
        var entries = new List<ToolAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, conversation_id, tool_name, risk_level, is_success, was_truncated, output_length, summary
            FROM tool_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new ToolAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                ConversationId: reader.IsDBNull(2) ? null : reader.GetString(2),
                ToolName: reader.GetString(3),
                RiskLevel: reader.GetString(4),
                IsSuccess: reader.GetInt32(5) == 1,
                WasTruncated: reader.GetInt32(6) == 1,
                OutputLength: reader.GetInt32(7),
                Summary: reader.GetString(8)));
        }

        return entries;
    }

    public void AppendPolicyAuditEntry(
        string? conversationId,
        string toolName,
        ToolRiskLevel riskLevel,
        string decision,
        string reasonCode)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO policy_audit_log (timestamp_utc, conversation_id, tool_name, risk_level, decision, reason_code)
            VALUES ($ts, $convId, $tool, $risk, $decision, $reason);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$convId", (object?)conversationId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$tool", toolName);
        cmd.Parameters.AddWithValue("$risk", riskLevel.ToString());
        cmd.Parameters.AddWithValue("$decision", decision);
        cmd.Parameters.AddWithValue("$reason", reasonCode);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<PolicyAuditEntry> GetRecentPolicyAuditEntries(int limit = 20)
    {
        var entries = new List<PolicyAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, conversation_id, tool_name, risk_level, decision, reason_code
            FROM policy_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new PolicyAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                ConversationId: reader.IsDBNull(2) ? null : reader.GetString(2),
                ToolName: reader.GetString(3),
                RiskLevel: reader.GetString(4),
                Decision: reader.GetString(5),
                ReasonCode: reader.GetString(6)));
        }

        return entries;
    }

    public void AppendVoiceReadyAudit(
        string eventKind,
        string engineName,
        string stateAfter,
        double sensitivity,
        double? confidence,
        int? durationMs,
        bool hadTranscript,
        bool voiceChatMode,
        string reasonCode)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO voice_ready_audit_log (
                timestamp_utc, event_kind, engine_name, state_after,
                sensitivity, confidence, duration_ms, had_transcript, voice_chat_mode, reason_code)
            VALUES ($ts, $kind, $engine, $state, $sens, $conf, $dur, $had, $vcm, $reason);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$kind", eventKind);
        cmd.Parameters.AddWithValue("$engine", engineName);
        cmd.Parameters.AddWithValue("$state", stateAfter);
        cmd.Parameters.AddWithValue("$sens", sensitivity);
        cmd.Parameters.AddWithValue("$conf", confidence.HasValue ? confidence.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$dur", durationMs.HasValue ? Math.Max(0, durationMs.Value) : DBNull.Value);
        cmd.Parameters.AddWithValue("$had", hadTranscript ? 1 : 0);
        cmd.Parameters.AddWithValue("$vcm", voiceChatMode ? 1 : 0);
        cmd.Parameters.AddWithValue("$reason", reasonCode);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<VoiceReadyAuditEntry> GetRecentVoiceReadyAuditEntries(int limit = 20)
    {
        var entries = new List<VoiceReadyAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, event_kind, engine_name, state_after,
                   sensitivity, confidence, duration_ms, had_transcript, voice_chat_mode, reason_code
            FROM voice_ready_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new VoiceReadyAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                EventKind: reader.GetString(2),
                EngineName: reader.GetString(3),
                StateAfter: reader.GetString(4),
                Sensitivity: reader.GetDouble(5),
                Confidence: reader.IsDBNull(6) ? null : reader.GetDouble(6),
                DurationMs: reader.IsDBNull(7) ? null : reader.GetInt32(7),
                HadTranscript: reader.GetInt32(8) != 0,
                VoiceChatMode: reader.GetInt32(9) != 0,
                ReasonCode: reader.GetString(10)));
        }

        return entries;
    }

    /// <summary>
    /// Metadata-only audit for Copilot Eyes (never stores window titles, control text, visible screen text, screenshots, or secrets).
    /// </summary>
    public void AppendCopilotEyesAuditEntry(
        string eventKind,
        string stateAfter,
        string? processName,
        string? privacyReason,
        int controlsCount,
        bool sentScreenshotToVision,
        double cpuPercent,
        string reasonCode)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO copilot_eyes_audit_log (
                timestamp_utc, event_kind, state_after, process_name,
                privacy_reason, controls_count, sent_screenshot_to_vision, cpu_percent, reason_code)
            VALUES ($ts, $kind, $state, $proc, $priv, $ctrls, $vision, $cpu, $reason);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$kind", eventKind);
        cmd.Parameters.AddWithValue("$state", stateAfter);
        cmd.Parameters.AddWithValue("$proc", processName is null ? DBNull.Value : processName);
        cmd.Parameters.AddWithValue("$priv", privacyReason is null ? DBNull.Value : privacyReason);
        cmd.Parameters.AddWithValue("$ctrls", Math.Max(0, controlsCount));
        cmd.Parameters.AddWithValue("$vision", sentScreenshotToVision ? 1 : 0);
        cmd.Parameters.AddWithValue("$cpu", Math.Max(0.0, cpuPercent));
        cmd.Parameters.AddWithValue("$reason", reasonCode);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<CopilotEyesAuditEntry> GetRecentCopilotEyesAuditEntries(int limit = 20)
    {
        var entries = new List<CopilotEyesAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, event_kind, state_after, process_name,
                   privacy_reason, controls_count, sent_screenshot_to_vision, cpu_percent, reason_code
            FROM copilot_eyes_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new CopilotEyesAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                EventKind: reader.GetString(2),
                StateAfter: reader.GetString(3),
                ProcessName: reader.IsDBNull(4) ? null : reader.GetString(4),
                PrivacyReason: reader.IsDBNull(5) ? null : reader.GetString(5),
                ControlsCount: reader.GetInt32(6),
                SentScreenshotToVision: reader.GetInt32(7) != 0,
                CpuPercent: reader.GetDouble(8),
                ReasonCode: reader.GetString(9)));
        }

        return entries;
    }

    /// <summary>
    /// Metadata-only audit for Browser Co-pilot (Playwright MCP --extension).
    /// Never stores page contents, form values, query strings, cookies, passwords, cards, or secrets.
    /// </summary>
    public void RecordBrowserCopilotAudit(
        string operation,
        string outcome,
        int tabCount,
        int fieldCount,
        string riskLevel,
        bool privacyPaused,
        string reasonCode,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO browser_copilot_audit_log (
                timestamp_utc, operation, outcome, tab_count, field_count,
                risk_level, privacy_paused, reason_code, summary)
            VALUES ($ts, $op, $outcome, $tabs, $fields, $risk, $priv, $reason, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$tabs", Math.Max(0, tabCount));
        cmd.Parameters.AddWithValue("$fields", Math.Max(0, fieldCount));
        cmd.Parameters.AddWithValue("$risk", riskLevel);
        cmd.Parameters.AddWithValue("$priv", privacyPaused ? 1 : 0);
        cmd.Parameters.AddWithValue("$reason", reasonCode);
        cmd.Parameters.AddWithValue("$summary", SecretRedactor.Redact(summary, null));
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Metadata-only audit for the Delegated Worker (n8n local / Zapier cloud).
    /// Never stores payload bodies, response bodies, Zapier webhook URLs, or shared secrets.
    /// </summary>
    public void RecordDelegatedWorkerAudit(
        string operation,
        string engine,
        string? workflowIdHash,
        string outcome,
        int? httpStatusCode,
        int durationMs,
        int payloadBytes,
        int responseBytes,
        string riskLevel,
        string reasonCode,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO delegated_worker_audit_log (
                timestamp_utc, operation, engine, workflow_id_hash, outcome,
                http_status_code, duration_ms, payload_bytes, response_bytes,
                risk_level, reason_code, summary)
            VALUES ($ts, $op, $engine, $hash, $outcome, $status, $dur, $pbytes, $rbytes, $risk, $reason, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$engine", engine);
        cmd.Parameters.AddWithValue("$hash", (object?)workflowIdHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$status", (object?)httpStatusCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dur", Math.Max(0, durationMs));
        cmd.Parameters.AddWithValue("$pbytes", Math.Max(0, payloadBytes));
        cmd.Parameters.AddWithValue("$rbytes", Math.Max(0, responseBytes));
        cmd.Parameters.AddWithValue("$risk", riskLevel);
        cmd.Parameters.AddWithValue("$reason", reasonCode);
        cmd.Parameters.AddWithValue("$summary", SecretRedactor.Redact(summary, null));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<DelegatedWorkerAuditEntry> GetRecentDelegatedWorkerAuditEntries(int limit = 30)
    {
        int clamped = Math.Clamp(limit, 1, 200);
        var entries = new List<DelegatedWorkerAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, engine, workflow_id_hash, outcome,
                   http_status_code, duration_ms, payload_bytes, response_bytes,
                   risk_level, reason_code, summary
            FROM delegated_worker_audit_log
            ORDER BY timestamp_utc DESC, id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", clamped);

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new DelegatedWorkerAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                Engine: reader.GetString(3),
                WorkflowIdHash: reader.IsDBNull(4) ? null : reader.GetString(4),
                Outcome: reader.GetString(5),
                HttpStatusCode: reader.IsDBNull(6) ? null : reader.GetInt32(6),
                DurationMs: reader.GetInt32(7),
                PayloadBytes: reader.GetInt32(8),
                ResponseBytes: reader.GetInt32(9),
                RiskLevel: reader.GetString(10),
                ReasonCode: reader.GetString(11),
                Summary: reader.GetString(12)));
        }

        return entries;
    }

    public IReadOnlyList<BrowserCopilotAuditEntry> GetRecentBrowserCopilotAuditEntries(int limit = 20)
    {
        var entries = new List<BrowserCopilotAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, outcome, tab_count, field_count,
                   risk_level, privacy_paused, reason_code, summary
            FROM browser_copilot_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new BrowserCopilotAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                Outcome: reader.GetString(3),
                TabCount: reader.GetInt32(4),
                FieldCount: reader.GetInt32(5),
                RiskLevel: reader.GetString(6),
                PrivacyPaused: reader.GetInt32(7) != 0,
                ReasonCode: reader.GetString(8),
                Summary: reader.GetString(9)));
        }

        return entries;
    }

    public void StartVoiceSessionAudit(string sessionId, string model)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new ArgumentException("Session ID obbligatorio.", nameof(sessionId));
        }

        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO voice_session_audit_log (
                session_id, started_utc, ended_utc, model, end_reason,
                audio_chunks_sent, audio_chunks_received, tool_calls_count)
            VALUES ($sid, $started, NULL, $model, 'Active', 0, 0, 0);
            """;
        cmd.Parameters.AddWithValue("$sid", sessionId);
        cmd.Parameters.AddWithValue("$started", nowIso);
        cmd.Parameters.AddWithValue("$model", model);
        cmd.ExecuteNonQuery();
    }

    public void CompleteVoiceSessionAudit(
        string sessionId,
        string endReason,
        int audioChunksSent,
        int audioChunksReceived,
        int toolCallsCount)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE voice_session_audit_log
            SET ended_utc = $ended,
                end_reason = $reason,
                audio_chunks_sent = $sent,
                audio_chunks_received = $recv,
                tool_calls_count = $tools
            WHERE session_id = $sid;
            """;
        cmd.Parameters.AddWithValue("$ended", nowIso);
        cmd.Parameters.AddWithValue("$reason", endReason);
        cmd.Parameters.AddWithValue("$sent", Math.Max(0, audioChunksSent));
        cmd.Parameters.AddWithValue("$recv", Math.Max(0, audioChunksReceived));
        cmd.Parameters.AddWithValue("$tools", Math.Max(0, toolCallsCount));
        cmd.Parameters.AddWithValue("$sid", sessionId);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<VoiceSessionAuditEntry> GetRecentVoiceSessionAuditEntries(int limit = 20)
    {
        var entries = new List<VoiceSessionAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, session_id, started_utc, ended_utc, model, end_reason,
                   audio_chunks_sent, audio_chunks_received, tool_calls_count
            FROM voice_session_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new VoiceSessionAuditEntry(
                Id: reader.GetInt64(0),
                SessionId: reader.GetString(1),
                StartedUtc: DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                EndedUtc: reader.IsDBNull(3)
                    ? null
                    : DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Model: reader.GetString(4),
                EndReason: reader.GetString(5),
                AudioChunksSent: reader.GetInt32(6),
                AudioChunksReceived: reader.GetInt32(7),
                ToolCallsCount: reader.GetInt32(8)));
        }

        return entries;
    }

    /// <summary>
    /// Records a metadata-only audit entry for a PC state snapshot generation.
    /// Never stores full paths containing usernames, snapshot contents, or secrets.
    /// </summary>
    public void RecordSnapshotAudit(
        string snapshotId,
        string schemaVersion,
        string triggerSource,
        bool isSuccess,
        string fileName,
        long fileSizeBytes,
        int driversCount,
        int appsCount,
        int servicesCount,
        int networkInterfacesCount,
        int disksCount,
        int recentErrorsCount,
        int redactionsApplied,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        string safeFileName = string.IsNullOrWhiteSpace(fileName) ? string.Empty : Path.GetFileName(fileName);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO snapshot_audit_log (
                snapshot_id, timestamp_utc, schema_version, trigger_source, is_success,
                file_name, file_size_bytes, drivers_count, apps_count, services_count,
                network_interfaces_count, disks_count, recent_errors_count, redactions_applied, summary)
            VALUES (
                $sid, $ts, $ver, $trigger, $ok,
                $fname, $size, $drivers, $apps, $services,
                $net, $disks, $errors, $redactions, $summary);
            """;
        cmd.Parameters.AddWithValue("$sid", snapshotId);
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$ver", schemaVersion);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$fname", safeFileName);
        cmd.Parameters.AddWithValue("$size", Math.Max(0, fileSizeBytes));
        cmd.Parameters.AddWithValue("$drivers", Math.Max(0, driversCount));
        cmd.Parameters.AddWithValue("$apps", Math.Max(0, appsCount));
        cmd.Parameters.AddWithValue("$services", Math.Max(0, servicesCount));
        cmd.Parameters.AddWithValue("$net", Math.Max(0, networkInterfacesCount));
        cmd.Parameters.AddWithValue("$disks", Math.Max(0, disksCount));
        cmd.Parameters.AddWithValue("$errors", Math.Max(0, recentErrorsCount));
        cmd.Parameters.AddWithValue("$redactions", Math.Max(0, redactionsApplied));
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<SnapshotAuditEntry> GetRecentSnapshotAuditEntries(int limit = 20)
    {
        var entries = new List<SnapshotAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, snapshot_id, timestamp_utc, schema_version, trigger_source, is_success,
                   file_name, file_size_bytes, drivers_count, apps_count, services_count,
                   network_interfaces_count, disks_count, recent_errors_count, redactions_applied, summary
            FROM snapshot_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new SnapshotAuditEntry(
                Id: reader.GetInt64(0),
                SnapshotId: reader.GetString(1),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                SchemaVersion: reader.GetString(3),
                TriggerSource: reader.GetString(4),
                IsSuccess: reader.GetInt64(5) == 1,
                FileName: reader.GetString(6),
                FileSizeBytes: reader.GetInt64(7),
                DriversCount: reader.GetInt32(8),
                AppsCount: reader.GetInt32(9),
                ServicesCount: reader.GetInt32(10),
                NetworkInterfacesCount: reader.GetInt32(11),
                DisksCount: reader.GetInt32(12),
                RecentErrorsCount: reader.GetInt32(13),
                RedactionsApplied: reader.GetInt32(14),
                Summary: reader.GetString(15)));
        }

        return entries;
    }

    /// <summary>
    /// Records a metadata-only audit entry for snapshot hash chain operations (append, verify) and snapshot diffs.
    /// Never stores local file paths, raw snapshot/diff contents, or sensitive data.
    /// </summary>
    public void RecordSnapshotChainAudit(
        string operation,
        string triggerSource,
        bool isSuccess,
        int entriesCount,
        int issuesCount,
        int changesCount,
        string? fromSnapshotId,
        string? toSnapshotId,
        string? chainHash,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        string? hashPrefix = string.IsNullOrWhiteSpace(chainHash)
            ? null
            : (chainHash.Length > 16 ? chainHash[..16] : chainHash);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO snapshot_chain_audit_log (
                timestamp_utc, operation, trigger_source, is_success,
                entries_count, issues_count, changes_count,
                from_snapshot_id, to_snapshot_id, chain_hash_prefix, summary)
            VALUES (
                $ts, $op, $trigger, $ok,
                $entries, $issues, $changes,
                $fromId, $toId, $hashPrefix, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$entries", Math.Max(0, entriesCount));
        cmd.Parameters.AddWithValue("$issues", Math.Max(0, issuesCount));
        cmd.Parameters.AddWithValue("$changes", Math.Max(0, changesCount));
        cmd.Parameters.AddWithValue("$fromId", (object?)fromSnapshotId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$toId", (object?)toSnapshotId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hashPrefix", (object?)hashPrefix ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<SnapshotChainAuditEntry> GetRecentSnapshotChainAuditEntries(int limit = 20)
    {
        var entries = new List<SnapshotChainAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, trigger_source, is_success,
                   entries_count, issues_count, changes_count,
                   from_snapshot_id, to_snapshot_id, chain_hash_prefix, summary
            FROM snapshot_chain_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new SnapshotChainAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                TriggerSource: reader.GetString(3),
                IsSuccess: reader.GetInt64(4) == 1,
                EntriesCount: reader.GetInt32(5),
                IssuesCount: reader.GetInt32(6),
                ChangesCount: reader.GetInt32(7),
                FromSnapshotId: reader.IsDBNull(8) ? null : reader.GetString(8),
                ToSnapshotId: reader.IsDBNull(9) ? null : reader.GetString(9),
                ChainHashPrefix: reader.IsDBNull(10) ? null : reader.GetString(10),
                Summary: reader.GetString(11)));
        }

        return entries;
    }

    /// <summary>
    /// Records a metadata-only audit entry for encrypted report sync and restore operations.
    /// Never stores tokens, passphrases, repo contents, or local paths.
    /// </summary>
    public void RecordReportSyncAudit(
        string operation,
        string triggerSource,
        bool isSuccess,
        int? httpStatusCode,
        int? sequence,
        string? chainHash,
        int pendingCount,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        string? hashPrefix = string.IsNullOrWhiteSpace(chainHash)
            ? null
            : (chainHash.Length > 16 ? chainHash[..16] : chainHash);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO report_sync_audit_log (
                timestamp_utc, operation, trigger_source, is_success,
                http_status_code, sequence, chain_hash_prefix, pending_count, summary)
            VALUES (
                $ts, $op, $trigger, $ok,
                $status, $seq, $hashPrefix, $pending, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$status", (object?)httpStatusCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$seq", (object?)sequence ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hashPrefix", (object?)hashPrefix ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$pending", Math.Max(0, pendingCount));
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ReportSyncAuditEntry> GetRecentReportSyncAuditEntries(int limit = 20)
    {
        var entries = new List<ReportSyncAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, trigger_source, is_success,
                   http_status_code, sequence, chain_hash_prefix, pending_count, summary
            FROM report_sync_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new ReportSyncAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                TriggerSource: reader.GetString(3),
                IsSuccess: reader.GetInt64(4) == 1,
                HttpStatusCode: reader.IsDBNull(5) ? null : reader.GetInt32(5),
                Sequence: reader.IsDBNull(6) ? null : reader.GetInt32(6),
                ChainHashPrefix: reader.IsDBNull(7) ? null : reader.GetString(7),
                PendingCount: reader.GetInt32(8),
                Summary: reader.GetString(9)));
        }

        return entries;
    }

    /// <summary>
    /// Records a metadata-only audit entry for a local MCP JSON-RPC request.
    /// Never stores raw JSON-RPC payloads, tool arguments, tool outputs, or secrets.
    /// </summary>
    public void AppendMcpAuditEntry(
        string sessionId,
        string method,
        string? toolName,
        ToolRiskLevel? riskLevel,
        string? policyDecision,
        bool isSuccess,
        bool wasTruncated,
        int outputLength,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO mcp_audit_log (
                timestamp_utc, session_id, method, tool_name, risk_level,
                policy_decision, is_success, was_truncated, output_length, summary)
            VALUES (
                $ts, $sid, $method, $tool, $risk,
                $decision, $ok, $trunc, $len, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$sid", sessionId);
        cmd.Parameters.AddWithValue("$method", method);
        cmd.Parameters.AddWithValue("$tool", (object?)toolName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$risk", riskLevel.HasValue ? riskLevel.Value.ToString() : DBNull.Value);
        cmd.Parameters.AddWithValue("$decision", (object?)policyDecision ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$trunc", wasTruncated ? 1 : 0);
        cmd.Parameters.AddWithValue("$len", Math.Max(0, outputLength));
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<McpAuditEntry> GetRecentMcpAuditEntries(int limit = 20)
    {
        var entries = new List<McpAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, session_id, method, tool_name, risk_level,
                   policy_decision, is_success, was_truncated, output_length, summary
            FROM mcp_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new McpAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                SessionId: reader.GetString(2),
                Method: reader.GetString(3),
                ToolName: reader.IsDBNull(4) ? null : reader.GetString(4),
                RiskLevel: reader.IsDBNull(5) ? null : reader.GetString(5),
                PolicyDecision: reader.IsDBNull(6) ? null : reader.GetString(6),
                IsSuccess: reader.GetInt64(7) == 1,
                WasTruncated: reader.GetInt64(8) == 1,
                OutputLength: reader.GetInt32(9),
                Summary: reader.GetString(10)));
        }

        return entries;
    }

    /// <summary>
    /// Records a metadata-only audit entry for AgentLink bridge operations.
    /// Never stores API keys, report plaintext, message bodies, or inbound instruction contents.
    /// </summary>
    public void RecordAgentLinkAudit(
        string operation,
        string triggerSource,
        bool isSuccess,
        int? httpStatusCode,
        string? messageId,
        string? outcome,
        int itemsCount,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        string safeSummary = string.IsNullOrWhiteSpace(summary)
            ? (isSuccess ? "OK" : "Error")
            : (summary.Length > 160 ? summary[..160] : summary);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agentlink_audit_log (
                timestamp_utc, operation, trigger_source, is_success,
                http_status_code, message_id, outcome, items_count, summary)
            VALUES (
                $ts, $op, $trigger, $ok,
                $status, $msgId, $outcome, $count, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$status", (object?)httpStatusCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$msgId", (object?)messageId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$outcome", (object?)outcome ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$count", Math.Max(0, itemsCount));
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AgentLinkAuditEntry> GetRecentAgentLinkAuditEntries(int limit = 20)
    {
        var entries = new List<AgentLinkAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, trigger_source, is_success,
                   http_status_code, message_id, outcome, items_count, summary
            FROM agentlink_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new AgentLinkAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                TriggerSource: reader.GetString(3),
                IsSuccess: reader.GetInt64(4) == 1,
                HttpStatusCode: reader.IsDBNull(5) ? null : reader.GetInt32(5),
                MessageId: reader.IsDBNull(6) ? null : reader.GetString(6),
                Outcome: reader.IsDBNull(7) ? null : reader.GetString(7),
                ItemsCount: reader.GetInt32(8),
                Summary: reader.GetString(9)));
        }

        return entries;
    }

    /// <summary>
    /// Atomically records a remote command nonce/id for anti-replay protection across app restarts.
    /// Returns false if the nonce or command_id was already consumed.
    /// </summary>
    public bool TryConsumeRemoteCommandNonce(
        string nonce,
        string commandId,
        DateTimeOffset expiresUtc,
        DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(nonce) || string.IsNullOrWhiteSpace(commandId))
        {
            return false;
        }

        string normNonce = nonce.Trim();
        string normId = commandId.Trim();
        string nowIso = nowUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        string expIso = expiresUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteTransaction tx = connection.BeginTransaction();

        // Prune expired nonces (keep 5 min grace buffer) to bound table size.
        string pruneBeforeIso = nowUtc.ToUniversalTime().AddMinutes(-5).ToString("O", CultureInfo.InvariantCulture);
        using (SqliteCommand pruneCmd = connection.CreateCommand())
        {
            pruneCmd.Transaction = tx;
            pruneCmd.CommandText = "DELETE FROM remote_command_nonces WHERE expires_utc < $pruneBefore;";
            pruneCmd.Parameters.AddWithValue("$pruneBefore", pruneBeforeIso);
            pruneCmd.ExecuteNonQuery();
        }

        using (SqliteCommand checkCmd = connection.CreateCommand())
        {
            checkCmd.Transaction = tx;
            checkCmd.CommandText = "SELECT 1 FROM remote_command_nonces WHERE nonce = $nonce OR command_id = $commandId LIMIT 1;";
            checkCmd.Parameters.AddWithValue("$nonce", normNonce);
            checkCmd.Parameters.AddWithValue("$commandId", normId);
            if (checkCmd.ExecuteScalar() is not null)
            {
                tx.Rollback();
                return false;
            }
        }

        using (SqliteCommand insertCmd = connection.CreateCommand())
        {
            insertCmd.Transaction = tx;
            insertCmd.CommandText = """
                INSERT INTO remote_command_nonces (nonce, command_id, consumed_utc, expires_utc)
                VALUES ($nonce, $commandId, $consumedUtc, $expiresUtc);
                """;
            insertCmd.Parameters.AddWithValue("$nonce", normNonce);
            insertCmd.Parameters.AddWithValue("$commandId", normId);
            insertCmd.Parameters.AddWithValue("$consumedUtc", nowIso);
            insertCmd.Parameters.AddWithValue("$expiresUtc", expIso);
            insertCmd.ExecuteNonQuery();
        }

        tx.Commit();
        return true;
    }

    /// <summary>
    /// Records a metadata-only audit entry for an Antigravity CLI (agy) invocation or block.
    /// Never stores prompt text, stdout/stderr contents, full user paths, or secrets.
    /// </summary>
    public void AppendAntigravityCliAuditEntry(
        string triggerSource,
        string mode,
        string workspaceName,
        string executableName,
        string outcome,
        int? exitCode,
        long durationMs,
        bool wasTruncated,
        int outputLength,
        string summary)
    {
        string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO antigravity_cli_audit_log (
                timestamp_utc, trigger_source, mode, workspace_name, executable_name,
                outcome, exit_code, duration_ms, was_truncated, output_length, summary)
            VALUES (
                $ts, $trigger, $mode, $ws, $exe,
                $outcome, $exit, $dur, $trunc, $len, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", nowIso);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$mode", mode);
        cmd.Parameters.AddWithValue("$ws", workspaceName);
        cmd.Parameters.AddWithValue("$exe", executableName);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$exit", exitCode.HasValue ? exitCode.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$dur", Math.Max(0, durationMs));
        cmd.Parameters.AddWithValue("$trunc", wasTruncated ? 1 : 0);
        cmd.Parameters.AddWithValue("$len", Math.Max(0, outputLength));
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AntigravityCliAuditEntry> GetRecentAntigravityCliAuditEntries(int limit = 20)
    {
        var entries = new List<AntigravityCliAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, trigger_source, mode, workspace_name, executable_name,
                   outcome, exit_code, duration_ms, was_truncated, output_length, summary
            FROM antigravity_cli_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new AntigravityCliAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                TriggerSource: reader.GetString(2),
                Mode: reader.GetString(3),
                WorkspaceName: reader.GetString(4),
                ExecutableName: reader.GetString(5),
                Outcome: reader.GetString(6),
                ExitCode: reader.IsDBNull(7) ? null : reader.GetInt32(7),
                DurationMs: reader.GetInt64(8),
                WasTruncated: reader.GetInt64(9) == 1,
                OutputLength: reader.GetInt32(10),
                Summary: reader.GetString(11)));
        }

        return entries;
    }

    /// <summary>
    /// Inserts a settings change journal row (written BEFORE the registry is modified, holds the previous value for undo).
    /// </summary>
    public void InsertSettingsChange(SettingsChangeRecord change)
    {
        ArgumentNullException.ThrowIfNull(change);

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings_change_journal (
                change_id, setting_id, previous_existed, previous_value, new_value,
                status, trigger_source, created_utc, undone_utc)
            VALUES ($id, $setting, $prevExisted, $prev, $new, $status, $trigger, $created, $undone);
            """;
        cmd.Parameters.AddWithValue("$id", change.ChangeId);
        cmd.Parameters.AddWithValue("$setting", change.SettingId);
        cmd.Parameters.AddWithValue("$prevExisted", change.PreviousExisted ? 1 : 0);
        cmd.Parameters.AddWithValue("$prev", change.PreviousValue.HasValue ? change.PreviousValue.Value : DBNull.Value);
        cmd.Parameters.AddWithValue("$new", change.NewValue);
        cmd.Parameters.AddWithValue("$status", change.Status.ToString());
        cmd.Parameters.AddWithValue("$trigger", change.TriggerSource);
        cmd.Parameters.AddWithValue("$created", change.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$undone", change.UndoneUtc.HasValue
            ? change.UndoneUtc.Value.ToString("O", CultureInfo.InvariantCulture)
            : DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public void UpdateSettingsChangeStatus(string changeId, SettingsChangeStatus status, DateTimeOffset? undoneUtc)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            UPDATE settings_change_journal
            SET status = $status, undone_utc = $undone
            WHERE change_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", changeId);
        cmd.Parameters.AddWithValue("$status", status.ToString());
        cmd.Parameters.AddWithValue("$undone", undoneUtc.HasValue
            ? undoneUtc.Value.ToString("O", CultureInfo.InvariantCulture)
            : DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public SettingsChangeRecord? GetSettingsChange(string changeId) =>
        QuerySettingsChanges("WHERE change_id = $id", 1, ("$id", changeId)).FirstOrDefault();

    public SettingsChangeRecord? GetLatestUndoableSettingsChange() =>
        QuerySettingsChanges("WHERE status IN ('Applied', 'Pending')", 1).FirstOrDefault();

    public IReadOnlyList<SettingsChangeRecord> GetRecentSettingsChanges(int limit = 20) =>
        QuerySettingsChanges(string.Empty, limit);

    private List<SettingsChangeRecord> QuerySettingsChanges(string whereClause, int limit, params (string Name, object Value)[] parameters)
    {
        var entries = new List<SettingsChangeRecord>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT change_id, setting_id, previous_existed, previous_value, new_value,
                   status, trigger_source, created_utc, undone_utc
            FROM settings_change_journal
            {whereClause}
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        foreach ((string name, object value) in parameters)
        {
            cmd.Parameters.AddWithValue(name, value);
        }

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new SettingsChangeRecord(
                ChangeId: reader.GetString(0),
                SettingId: reader.GetString(1),
                PreviousExisted: reader.GetInt64(2) == 1,
                PreviousValue: reader.IsDBNull(3) ? null : reader.GetInt32(3),
                NewValue: reader.GetInt32(4),
                Status: Enum.Parse<SettingsChangeStatus>(reader.GetString(5)),
                TriggerSource: reader.GetString(6),
                CreatedUtc: DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                UndoneUtc: reader.IsDBNull(8)
                    ? null
                    : DateTimeOffset.Parse(reader.GetString(8), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        return entries;
    }

    /// <summary>
    /// Metadata-only audit for reversible settings operations (no registry values, no paths).
    /// </summary>
    public void AppendSettingsAuditEntry(
        string operation,
        string triggerSource,
        string settingId,
        string? changeId,
        string outcome,
        string summary)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO settings_audit_log (
                timestamp_utc, operation, trigger_source, setting_id, change_id, outcome, summary)
            VALUES ($ts, $op, $trigger, $setting, $change, $outcome, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$setting", settingId);
        cmd.Parameters.AddWithValue("$change", changeId is null ? DBNull.Value : changeId);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<SettingsAuditEntry> GetRecentSettingsAuditEntries(int limit = 20)
    {
        var entries = new List<SettingsAuditEntry>();

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, trigger_source, setting_id, change_id, outcome, summary
            FROM settings_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new SettingsAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                TriggerSource: reader.GetString(3),
                SettingId: reader.GetString(4),
                ChangeId: reader.IsDBNull(5) ? null : reader.GetString(5),
                Outcome: reader.GetString(6),
                Summary: reader.GetString(7)));
        }

        return entries;
    }

    /// <summary>Metadata-only audit for elevated helper operations (no payloads, no secrets).</summary>
    public void AppendElevatedAuditEntry(string operation, string triggerSource, string? serviceId, string outcome, string summary)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO elevated_audit_log (timestamp_utc, operation, trigger_source, service_id, outcome, summary)
            VALUES ($ts, $op, $trigger, $service, $outcome, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$service", (object?)serviceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ElevatedAuditEntry> GetRecentElevatedAuditEntries(int limit = 20)
    {
        var entries = new List<ElevatedAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, trigger_source, service_id, outcome, summary
            FROM elevated_audit_log ORDER BY id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new ElevatedAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                TriggerSource: reader.GetString(3),
                ServiceId: reader.IsDBNull(4) ? null : reader.GetString(4),
                Outcome: reader.GetString(5),
                Summary: reader.GetString(6)));
        }
        return entries;
    }

    /// <summary>
    /// Metadata-only audit for UI Automation and Computer Use fallback operations.
    /// Never stores window titles, control names, typed text, screenshots, or secrets.
    /// </summary>
    public void AppendUiAutomationAuditEntry(
        string operation,
        string triggerSource,
        string riskLevel,
        string? targetProcessName,
        string? controlType,
        string selectorKind,
        bool isFallback,
        string outcome,
        bool wasTruncated,
        int outputLength,
        string summary)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ui_automation_audit_log (
                timestamp_utc, operation, trigger_source, risk_level, target_process_name,
                control_type, selector_kind, is_fallback, outcome, was_truncated, output_length, summary)
            VALUES (
                $ts, $op, $trigger, $risk, $proc,
                $ctrlType, $selKind, $fallback, $outcome, $trunc, $len, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$risk", riskLevel);
        cmd.Parameters.AddWithValue("$proc", (object?)targetProcessName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$ctrlType", (object?)controlType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$selKind", selectorKind);
        cmd.Parameters.AddWithValue("$fallback", isFallback ? 1 : 0);
        cmd.Parameters.AddWithValue("$outcome", outcome);
        cmd.Parameters.AddWithValue("$trunc", wasTruncated ? 1 : 0);
        cmd.Parameters.AddWithValue("$len", Math.Max(0, outputLength));
        cmd.Parameters.AddWithValue("$summary", summary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<UiAutomationAuditEntry> GetRecentUiAutomationAuditEntries(int limit = 20)
    {
        var entries = new List<UiAutomationAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, trigger_source, risk_level, target_process_name,
                   control_type, selector_kind, is_fallback, outcome, was_truncated, output_length, summary
            FROM ui_automation_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new UiAutomationAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                TriggerSource: reader.GetString(3),
                RiskLevel: reader.GetString(4),
                TargetProcessName: reader.IsDBNull(5) ? null : reader.GetString(5),
                ControlType: reader.IsDBNull(6) ? null : reader.GetString(6),
                SelectorKind: reader.GetString(7),
                IsFallback: reader.GetInt64(8) == 1,
                Outcome: reader.GetString(9),
                WasTruncated: reader.GetInt64(10) == 1,
                OutputLength: reader.GetInt32(11),
                Summary: reader.GetString(12)));
        }

        return entries;
    }

    public void AppendFileNavigationAuditEntry(
        string operation,
        FileNavigationOutcome outcome,
        int entryCount,
        bool wasTruncated,
        bool isDirectory,
        string summary)
    {
        string safeSummary = ToolOutputSanitizer.Sanitize(summary, activeApiKey: null, maxChars: 160).Text;
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO file_navigation_audit_log (
                timestamp_utc, operation, outcome, entry_count, was_truncated, is_directory, summary)
            VALUES ($ts, $op, $outcome, $count, $trunc, $isDir, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$outcome", outcome.ToString());
        cmd.Parameters.AddWithValue("$count", Math.Max(0, entryCount));
        cmd.Parameters.AddWithValue("$trunc", wasTruncated ? 1 : 0);
        cmd.Parameters.AddWithValue("$isDir", isDirectory ? 1 : 0);
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<FileNavigationAuditEntry> GetRecentFileNavigationAuditEntries(int limit = 20)
    {
        var entries = new List<FileNavigationAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, outcome, entry_count, was_truncated, is_directory, summary
            FROM file_navigation_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            FileNavigationOutcome parsedOutcome = Enum.TryParse<FileNavigationOutcome>(reader.GetString(3), out var o)
                ? o
                : FileNavigationOutcome.Error;
            entries.Add(new FileNavigationAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                Outcome: parsedOutcome,
                EntryCount: reader.GetInt32(4),
                WasTruncated: reader.GetInt64(5) == 1,
                IsDirectory: reader.GetInt64(6) == 1,
                Summary: reader.GetString(7)));
        }

        return entries;
    }

    public void RecordPowerAudit(
        string action,
        string triggerSource,
        PowerActionOutcome outcome,
        bool snapshotSaved,
        bool reportSynced,
        bool backendNotified,
        string summary)
    {
        string safeSummary = ToolOutputSanitizer.Sanitize(summary, activeApiKey: null, maxChars: 160).Text;
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO power_audit_log (
                timestamp_utc, action, trigger_source, outcome, snapshot_saved, report_synced, backend_notified, summary)
            VALUES ($ts, $action, $trigger, $outcome, $snap, $sync, $notify, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$action", action);
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$outcome", outcome.ToString());
        cmd.Parameters.AddWithValue("$snap", snapshotSaved ? 1 : 0);
        cmd.Parameters.AddWithValue("$sync", reportSynced ? 1 : 0);
        cmd.Parameters.AddWithValue("$notify", backendNotified ? 1 : 0);
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<PowerAuditEntry> GetRecentPowerAuditEntries(int limit = 20)
    {
        var entries = new List<PowerAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, action, trigger_source, outcome, snapshot_saved, report_synced, backend_notified, summary
            FROM power_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            PowerActionOutcome parsedOutcome = Enum.TryParse<PowerActionOutcome>(reader.GetString(4), out var o)
                ? o
                : PowerActionOutcome.Failed;
            entries.Add(new PowerAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Action: reader.GetString(2),
                TriggerSource: reader.GetString(3),
                Outcome: parsedOutcome,
                SnapshotSaved: reader.GetInt64(5) == 1,
                ReportSynced: reader.GetInt64(6) == 1,
                BackendNotified: reader.GetInt64(7) == 1,
                Summary: reader.GetString(8)));
        }

        return entries;
    }

    public void RecordObserverAudit(
        string triggerSource,
        ObserverRunOutcome outcome,
        int findingsCount,
        int notifiedCount,
        int suppressedCount,
        bool windowsNotified,
        bool agentLinkNotified,
        string summary)
    {
        string safeSummary = ToolOutputSanitizer.Sanitize(summary, activeApiKey: null, maxChars: 160).Text;
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO observer_audit_log (
                timestamp_utc, trigger_source, outcome, findings_count, notified_count, suppressed_count,
                windows_notified, agentlink_notified, summary)
            VALUES ($ts, $trigger, $outcome, $findings, $notified, $suppressed, $win, $al, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$trigger", triggerSource);
        cmd.Parameters.AddWithValue("$outcome", outcome.ToString());
        cmd.Parameters.AddWithValue("$findings", findingsCount);
        cmd.Parameters.AddWithValue("$notified", notifiedCount);
        cmd.Parameters.AddWithValue("$suppressed", suppressedCount);
        cmd.Parameters.AddWithValue("$win", windowsNotified ? 1 : 0);
        cmd.Parameters.AddWithValue("$al", agentLinkNotified ? 1 : 0);
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ObserverAuditEntry> GetRecentObserverAuditEntries(int limit = 20)
    {
        var entries = new List<ObserverAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, trigger_source, outcome, findings_count, notified_count, suppressed_count,
                   windows_notified, agentlink_notified, summary
            FROM observer_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ObserverRunOutcome parsedOutcome = Enum.TryParse<ObserverRunOutcome>(reader.GetString(3), out var o)
                ? o
                : ObserverRunOutcome.Failed;
            entries.Add(new ObserverAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                TriggerSource: reader.GetString(2),
                Outcome: parsedOutcome,
                FindingsCount: reader.GetInt32(4),
                NotifiedCount: reader.GetInt32(5),
                SuppressedCount: reader.GetInt32(6),
                WindowsNotified: reader.GetInt64(7) == 1,
                AgentLinkNotified: reader.GetInt64(8) == 1,
                Summary: reader.GetString(9)));
        }

        return entries;
    }

    public void RecordMemoryAudit(string operation, string layer, bool isSuccess, int itemCount, string summary)
    {
        string safeSummary = ToolOutputSanitizer.Sanitize(summary, activeApiKey: null, maxChars: 160).Text;
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO memory_audit_log (timestamp_utc, operation, layer, is_success, item_count, summary)
            VALUES ($ts, $op, $layer, $ok, $count, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$op", operation);
        cmd.Parameters.AddWithValue("$layer", layer);
        cmd.Parameters.AddWithValue("$ok", isSuccess ? 1 : 0);
        cmd.Parameters.AddWithValue("$count", Math.Max(0, itemCount));
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<MemoryAuditEntry> GetRecentMemoryAuditEntries(int limit = 20)
    {
        var entries = new List<MemoryAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, layer, is_success, item_count, summary
            FROM memory_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new MemoryAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                Layer: reader.GetString(3),
                IsSuccess: reader.GetInt64(4) == 1,
                ItemCount: reader.GetInt32(5),
                Summary: reader.GetString(6)));
        }

        return entries;
    }

    public void RecordAutonomyAudit(
        string category,
        string operation,
        string outcome,
        string? targetHash,
        string summary)
    {
        string safeSummary = ToolOutputSanitizer.Sanitize(summary, activeApiKey: null, maxChars: 180).Text;
        string? safeHash = string.IsNullOrWhiteSpace(targetHash) ? null : targetHash.Trim();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO autonomy_audit_log (timestamp_utc, category, operation, outcome, target_hash, summary)
            VALUES ($ts, $cat, $op, $out, $hash, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$cat", string.IsNullOrWhiteSpace(category) ? "general" : category.Trim());
        cmd.Parameters.AddWithValue("$op", string.IsNullOrWhiteSpace(operation) ? "event" : operation.Trim());
        cmd.Parameters.AddWithValue("$out", string.IsNullOrWhiteSpace(outcome) ? "unknown" : outcome.Trim());
        cmd.Parameters.AddWithValue("$hash", (object?)safeHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AutonomyAuditEntry> GetRecentAutonomyAuditEntries(int limit = 20)
    {
        var entries = new List<AutonomyAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, category, operation, outcome, target_hash, summary
            FROM autonomy_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new AutonomyAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Category: reader.GetString(2),
                Operation: reader.GetString(3),
                Outcome: reader.GetString(4),
                TargetHash: reader.IsDBNull(5) ? null : reader.GetString(5),
                Summary: reader.GetString(6)));
        }

        return entries;
    }

    public void RecordPerceptionAudit(
        string operation,
        string source,
        string decision,
        int itemCount,
        bool windowsNotified,
        bool agentLinkNotified,
        string summary)
    {
        string safeSummary = ToolOutputSanitizer.Sanitize(summary, activeApiKey: null, maxChars: 180).Text;
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO perception_audit_log (timestamp_utc, operation, source, decision, item_count, windows_notified, agentlink_notified, summary)
            VALUES ($ts, $op, $src, $dec, $cnt, $win, $al, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$op", string.IsNullOrWhiteSpace(operation) ? "event" : operation.Trim());
        cmd.Parameters.AddWithValue("$src", string.IsNullOrWhiteSpace(source) ? "unknown" : source.Trim());
        cmd.Parameters.AddWithValue("$dec", string.IsNullOrWhiteSpace(decision) ? "unknown" : decision.Trim());
        cmd.Parameters.AddWithValue("$cnt", Math.Max(0, itemCount));
        cmd.Parameters.AddWithValue("$win", windowsNotified ? 1 : 0);
        cmd.Parameters.AddWithValue("$al", agentLinkNotified ? 1 : 0);
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<PerceptionAuditEntry> GetRecentPerceptionAuditEntries(int limit = 20)
    {
        var entries = new List<PerceptionAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, operation, source, decision, item_count, windows_notified, agentlink_notified, summary
            FROM perception_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new PerceptionAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Operation: reader.GetString(2),
                Source: reader.GetString(3),
                Decision: reader.GetString(4),
                ItemCount: reader.GetInt32(5),
                WindowsNotified: reader.GetInt32(6) != 0,
                AgentLinkNotified: reader.GetInt32(7) != 0,
                Summary: reader.GetString(8)));
        }

        return entries;
    }

    public void RecordOsCopilotAudit(
        string category,
        string operation,
        string triggerSource,
        string riskLevel,
        string outcome,
        string? targetHash,
        bool hadUnsavedWarning,
        bool usedUndoSnapshot,
        string officialApi,
        string summary)
    {
        string safeSummary = ToolOutputSanitizer.Sanitize(summary, activeApiKey: null, maxChars: 160).Text;
        string? safeHash = string.IsNullOrWhiteSpace(targetHash)
            ? null
            : (targetHash.Trim().Length > 32 ? targetHash.Trim()[..32] : targetHash.Trim());

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO os_copilot_audit_log (
                timestamp_utc, category, operation, trigger_source, risk_level, outcome,
                target_hash, had_unsaved_warning, used_undo_snapshot, official_api, summary)
            VALUES ($ts, $cat, $op, $trigger, $risk, $outcome, $hash, $unsaved, $undo, $api, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$cat", string.IsNullOrWhiteSpace(category) ? "os" : category.Trim());
        cmd.Parameters.AddWithValue("$op", string.IsNullOrWhiteSpace(operation) ? "action" : operation.Trim());
        cmd.Parameters.AddWithValue("$trigger", string.IsNullOrWhiteSpace(triggerSource) ? "chat" : triggerSource.Trim());
        cmd.Parameters.AddWithValue("$risk", string.IsNullOrWhiteSpace(riskLevel) ? "ReversibleWrite" : riskLevel.Trim());
        cmd.Parameters.AddWithValue("$outcome", string.IsNullOrWhiteSpace(outcome) ? "Unknown" : outcome.Trim());
        cmd.Parameters.AddWithValue("$hash", (object?)safeHash ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$unsaved", hadUnsavedWarning ? 1 : 0);
        cmd.Parameters.AddWithValue("$undo", usedUndoSnapshot ? 1 : 0);
        cmd.Parameters.AddWithValue("$api", string.IsNullOrWhiteSpace(officialApi) ? "none" : officialApi.Trim());
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<OsCopilotAuditEntry> GetRecentOsCopilotAuditEntries(int limit = 20)
    {
        var entries = new List<OsCopilotAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, category, operation, trigger_source, risk_level, outcome,
                   target_hash, had_unsaved_warning, used_undo_snapshot, official_api, summary
            FROM os_copilot_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new OsCopilotAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                Category: reader.GetString(2),
                Operation: reader.GetString(3),
                TriggerSource: reader.GetString(4),
                RiskLevel: reader.GetString(5),
                Outcome: reader.GetString(6),
                TargetHash: reader.IsDBNull(7) ? null : reader.GetString(7),
                HadUnsavedWarning: reader.GetInt32(8) != 0,
                UsedUndoSnapshot: reader.GetInt32(9) != 0,
                OfficialApi: reader.GetString(10),
                Summary: reader.GetString(11)));
        }

        return entries;
    }

    public void RecordAgentAudit(string runId, string eventType, string status, int stepCount, long durationMs, string summary)
    {
        string safeRunId = string.IsNullOrWhiteSpace(runId) ? "none" : runId.Trim();
        if (safeRunId.Length > 40) safeRunId = safeRunId[..40];
        string safeSummary = ToolOutputSanitizer.Sanitize(summary, activeApiKey: null, maxChars: 180).Text;
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO agent_audit_log (timestamp_utc, run_id, event_type, status, step_count, duration_ms, summary)
            VALUES ($ts, $runId, $evt, $status, $steps, $dur, $summary);
            """;
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$runId", safeRunId);
        cmd.Parameters.AddWithValue("$evt", string.IsNullOrWhiteSpace(eventType) ? "event" : eventType.Trim());
        cmd.Parameters.AddWithValue("$status", string.IsNullOrWhiteSpace(status) ? "Unknown" : status.Trim());
        cmd.Parameters.AddWithValue("$steps", Math.Max(0, stepCount));
        cmd.Parameters.AddWithValue("$dur", Math.Max(0, durationMs));
        cmd.Parameters.AddWithValue("$summary", safeSummary);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AgentAuditEntry> GetRecentAgentAuditEntries(int limit = 20)
    {
        var entries = new List<AgentAuditEntry>();
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, timestamp_utc, run_id, event_type, status, step_count, duration_ms, summary
            FROM agent_audit_log
            ORDER BY id DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", Math.Max(1, limit));

        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new AgentAuditEntry(
                Id: reader.GetInt64(0),
                TimestampUtc: DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                RunId: reader.GetString(2),
                EventType: reader.GetString(3),
                Status: reader.GetString(4),
                StepCount: reader.GetInt32(5),
                DurationMs: reader.GetInt64(6),
                Summary: reader.GetString(7)));
        }

        return entries;
    }

    private void InitializeSchema()
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA foreign_keys=ON;

            CREATE TABLE IF NOT EXISTS conversations (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                last_interaction_id TEXT NULL,
                created_utc TEXT NOT NULL,
                updated_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS chat_messages (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                conversation_id TEXT NOT NULL,
                role TEXT NOT NULL,
                content TEXT NOT NULL,
                model TEXT NULL,
                created_utc TEXT NOT NULL,
                fallback_reason TEXT NULL,
                FOREIGN KEY (conversation_id) REFERENCES conversations(id)
            );

            CREATE INDEX IF NOT EXISTS idx_chat_messages_conv
                ON chat_messages(conversation_id, id);

            CREATE TABLE IF NOT EXISTS api_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                model TEXT NOT NULL,
                is_success INTEGER NOT NULL,
                http_status_code INTEGER NULL,
                error_kind TEXT NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_api_audit_log_ts
                ON api_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS tool_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                conversation_id TEXT NULL,
                tool_name TEXT NOT NULL,
                risk_level TEXT NOT NULL,
                is_success INTEGER NOT NULL,
                was_truncated INTEGER NOT NULL,
                output_length INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_tool_audit_log_ts
                ON tool_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS policy_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                conversation_id TEXT NULL,
                tool_name TEXT NOT NULL,
                risk_level TEXT NOT NULL,
                decision TEXT NOT NULL,
                reason_code TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_policy_audit_log_ts
                ON policy_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS voice_session_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                session_id TEXT NOT NULL,
                started_utc TEXT NOT NULL,
                ended_utc TEXT NULL,
                model TEXT NOT NULL,
                end_reason TEXT NOT NULL,
                audio_chunks_sent INTEGER NOT NULL,
                audio_chunks_received INTEGER NOT NULL,
                tool_calls_count INTEGER NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_voice_session_audit_log_ts
                ON voice_session_audit_log(started_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS voice_ready_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                event_kind TEXT NOT NULL,
                engine_name TEXT NOT NULL,
                state_after TEXT NOT NULL,
                sensitivity REAL NOT NULL,
                confidence REAL NULL,
                duration_ms INTEGER NULL,
                had_transcript INTEGER NOT NULL,
                voice_chat_mode INTEGER NOT NULL,
                reason_code TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_voice_ready_audit_log_ts
                ON voice_ready_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS copilot_eyes_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                event_kind TEXT NOT NULL,
                state_after TEXT NOT NULL,
                process_name TEXT NULL,
                privacy_reason TEXT NULL,
                controls_count INTEGER NOT NULL,
                sent_screenshot_to_vision INTEGER NOT NULL,
                cpu_percent REAL NOT NULL,
                reason_code TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_copilot_eyes_audit_log_ts
                ON copilot_eyes_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS browser_copilot_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                outcome TEXT NOT NULL,
                tab_count INTEGER NOT NULL,
                field_count INTEGER NOT NULL,
                risk_level TEXT NOT NULL,
                privacy_paused INTEGER NOT NULL,
                reason_code TEXT NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_browser_copilot_audit_log_ts
                ON browser_copilot_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS snapshot_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                snapshot_id TEXT NOT NULL,
                timestamp_utc TEXT NOT NULL,
                schema_version TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                is_success INTEGER NOT NULL,
                file_name TEXT NOT NULL,
                file_size_bytes INTEGER NOT NULL,
                drivers_count INTEGER NOT NULL,
                apps_count INTEGER NOT NULL,
                services_count INTEGER NOT NULL,
                network_interfaces_count INTEGER NOT NULL,
                disks_count INTEGER NOT NULL,
                recent_errors_count INTEGER NOT NULL,
                redactions_applied INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_snapshot_audit_log_ts
                ON snapshot_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS snapshot_chain_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                is_success INTEGER NOT NULL,
                entries_count INTEGER NOT NULL,
                issues_count INTEGER NOT NULL,
                changes_count INTEGER NOT NULL,
                from_snapshot_id TEXT NULL,
                to_snapshot_id TEXT NULL,
                chain_hash_prefix TEXT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_snapshot_chain_audit_log_ts
                ON snapshot_chain_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS report_sync_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                is_success INTEGER NOT NULL,
                http_status_code INTEGER NULL,
                sequence INTEGER NULL,
                chain_hash_prefix TEXT NULL,
                pending_count INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_report_sync_audit_log_ts
                ON report_sync_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS mcp_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                session_id TEXT NOT NULL,
                method TEXT NOT NULL,
                tool_name TEXT NULL,
                risk_level TEXT NULL,
                policy_decision TEXT NULL,
                is_success INTEGER NOT NULL,
                was_truncated INTEGER NOT NULL,
                output_length INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_mcp_audit_log_ts
                ON mcp_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS agentlink_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                is_success INTEGER NOT NULL,
                http_status_code INTEGER NULL,
                message_id TEXT NULL,
                outcome TEXT NULL,
                items_count INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_agentlink_audit_log_ts
                ON agentlink_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS antigravity_cli_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                mode TEXT NOT NULL,
                workspace_name TEXT NOT NULL,
                executable_name TEXT NOT NULL,
                outcome TEXT NOT NULL,
                exit_code INTEGER NULL,
                duration_ms INTEGER NOT NULL,
                was_truncated INTEGER NOT NULL,
                output_length INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_antigravity_cli_audit_log_ts
                ON antigravity_cli_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS settings_change_journal (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                change_id TEXT NOT NULL UNIQUE,
                setting_id TEXT NOT NULL,
                previous_existed INTEGER NOT NULL,
                previous_value INTEGER NULL,
                new_value INTEGER NOT NULL,
                status TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                undone_utc TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS settings_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                setting_id TEXT NOT NULL,
                change_id TEXT NULL,
                outcome TEXT NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_settings_audit_log_ts
                ON settings_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS elevated_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                service_id TEXT NULL,
                outcome TEXT NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_elevated_audit_log_ts
                ON elevated_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS ui_automation_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                risk_level TEXT NOT NULL,
                target_process_name TEXT NULL,
                control_type TEXT NULL,
                selector_kind TEXT NOT NULL,
                is_fallback INTEGER NOT NULL,
                outcome TEXT NOT NULL,
                was_truncated INTEGER NOT NULL,
                output_length INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_ui_automation_audit_log_ts
                ON ui_automation_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS file_navigation_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                outcome TEXT NOT NULL,
                entry_count INTEGER NOT NULL,
                was_truncated INTEGER NOT NULL,
                is_directory INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_file_navigation_audit_log_ts
                ON file_navigation_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS power_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                action TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                outcome TEXT NOT NULL,
                snapshot_saved INTEGER NOT NULL,
                report_synced INTEGER NOT NULL,
                backend_notified INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_power_audit_log_ts
                ON power_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS chat_routing_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                conversation_id TEXT NULL,
                intent TEXT NOT NULL,
                estimated_tokens INTEGER NOT NULL,
                output_tokens INTEGER NOT NULL DEFAULT 0,
                tools_count INTEGER NOT NULL,
                history_count INTEGER NOT NULL,
                was_escalated INTEGER NOT NULL,
                had_fallback INTEGER NOT NULL,
                model_used TEXT NOT NULL,
                is_success INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_chat_routing_audit_log_ts
                ON chat_routing_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS observer_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                outcome TEXT NOT NULL,
                findings_count INTEGER NOT NULL,
                notified_count INTEGER NOT NULL,
                suppressed_count INTEGER NOT NULL,
                windows_notified INTEGER NOT NULL,
                agentlink_notified INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_observer_audit_log_ts
                ON observer_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS memory_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                layer TEXT NOT NULL,
                is_success INTEGER NOT NULL,
                item_count INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_memory_audit_log_ts
                ON memory_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS agent_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                run_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                status TEXT NOT NULL,
                step_count INTEGER NOT NULL,
                duration_ms INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_agent_audit_log_ts
                ON agent_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS perception_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                source TEXT NOT NULL,
                decision TEXT NOT NULL,
                item_count INTEGER NOT NULL,
                windows_notified INTEGER NOT NULL,
                agentlink_notified INTEGER NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_perception_audit_log_ts
                ON perception_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS autonomy_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                category TEXT NOT NULL,
                operation TEXT NOT NULL,
                outcome TEXT NOT NULL,
                target_hash TEXT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_autonomy_audit_log_ts
                ON autonomy_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS os_copilot_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                category TEXT NOT NULL,
                operation TEXT NOT NULL,
                trigger_source TEXT NOT NULL,
                risk_level TEXT NOT NULL,
                outcome TEXT NOT NULL,
                target_hash TEXT NULL,
                had_unsaved_warning INTEGER NOT NULL,
                used_undo_snapshot INTEGER NOT NULL,
                official_api TEXT NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_os_copilot_audit_log_ts
                ON os_copilot_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS delegated_worker_audit_log (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                timestamp_utc TEXT NOT NULL,
                operation TEXT NOT NULL,
                engine TEXT NOT NULL,
                workflow_id_hash TEXT NULL,
                outcome TEXT NOT NULL,
                http_status_code INTEGER NULL,
                duration_ms INTEGER NOT NULL,
                payload_bytes INTEGER NOT NULL,
                response_bytes INTEGER NOT NULL,
                risk_level TEXT NOT NULL,
                reason_code TEXT NOT NULL,
                summary TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_delegated_worker_audit_log_ts
                ON delegated_worker_audit_log(timestamp_utc DESC, id DESC);

            CREATE TABLE IF NOT EXISTS remote_command_nonces (
                nonce TEXT PRIMARY KEY,
                command_id TEXT NOT NULL UNIQUE,
                consumed_utc TEXT NOT NULL,
                expires_utc TEXT NOT NULL
            );

            CREATE INDEX IF NOT EXISTS idx_remote_command_nonces_exp
                ON remote_command_nonces(expires_utc ASC);
            """;
        cmd.ExecuteNonQuery();

        EnsureColumnExists(connection, "chat_messages", "fallback_reason", "TEXT NULL");
        EnsureColumnExists(connection, "chat_routing_audit_log", "output_tokens", "INTEGER NOT NULL DEFAULT 0");
    }

    private static void EnsureColumnExists(SqliteConnection connection, string tableName, string columnName, string columnDefinition)
    {
        using SqliteCommand pragma = connection.CreateCommand();
        pragma.CommandText = $"PRAGMA table_info({tableName});";
        using SqliteDataReader reader = pragma.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        using SqliteCommand alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition};";
        alter.ExecuteNonQuery();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static ChatConversation ReadConversation(SqliteDataReader reader) =>
        new(
            Id: reader.GetString(0),
            Title: reader.GetString(1),
            LastInteractionId: reader.IsDBNull(2) ? null : reader.GetString(2),
            CreatedUtc: DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            UpdatedUtc: DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    private static string FormatSafeAuditSummary(
        bool isSuccess,
        GeminiConnectionErrorKind errorKind,
        int? httpStatusCode)
    {
        if (isSuccess)
        {
            return httpStatusCode is int okCode ? $"OK (HTTP {okCode})" : "OK";
        }

        return httpStatusCode is int code
            ? $"{errorKind} (HTTP {code})"
            : errorKind.ToString();
    }

    private static string GetDefaultDatabasePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Grail", "grail.db");
    }
}
