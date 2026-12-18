using System.Text.Json;
using Grail.Core.Integrations;
using Grail.Core.Tools;

namespace Grail.Tools.Integrations;

public sealed class EmailListRecentTool(EmailCalendarService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "email_list_recent",
        Description: "Legge in sola lettura le ultime email IMAP configurate in Grail (mittente, oggetto, data, non letta). Non invia, non elimina e non chiede credenziali in chat.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: Parse("""{"type":"object","properties":{"limit":{"type":"integer","minimum":1,"maximum":50}}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        int limit = arguments.ValueKind == JsonValueKind.Object &&
                    arguments.TryGetProperty("limit", out JsonElement el) && el.TryGetInt32(out int v) ? v : 10;
        var result = await service.ListRecentEmailAsync(limit, cancellationToken).ConfigureAwait(false);
        if (!result.IsAvailable || result.Data is null)
            return new ToolExecutionResult(false, string.Empty, result.Message);
        return new ToolExecutionResult(true, JsonSerializer.Serialize(new
        {
            message = result.Message,
            emails = result.Data.Select(m => new
            {
                id = m.Id, sender = m.SenderDisplay, subject = m.Subject,
                received_utc = m.ReceivedUtc, unread = m.IsUnread
            })
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    internal static JsonElement Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

public sealed class CalendarListUpcomingTool(EmailCalendarService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "calendar_list_upcoming",
        Description: "Legge in sola lettura i prossimi eventi del calendario ICS privato configurato in Grail, ricorrenze incluse.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: EmailListRecentTool.Parse("""{"type":"object","properties":{"days":{"type":"integer","minimum":1,"maximum":31}}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        int days = arguments.ValueKind == JsonValueKind.Object &&
                   arguments.TryGetProperty("days", out JsonElement el) && el.TryGetInt32(out int v)
            ? Math.Clamp(v, 1, 31) : 7;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var result = await service.ListUpcomingCalendarAsync(now, now.AddDays(days), cancellationToken)
            .ConfigureAwait(false);
        if (!result.IsAvailable || result.Data is null)
            return new ToolExecutionResult(false, string.Empty, result.Message);
        return new ToolExecutionResult(true, JsonSerializer.Serialize(new
        {
            message = result.Message,
            events = result.Data.Select(e => new
            {
                id = e.Id, title = e.Title, start_utc = e.StartUtc, end_utc = e.EndUtc, location = e.Location
            })
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}

public sealed class DailyBriefingDataTool(EmailCalendarService service) : IAgentTool
{
    public ToolDefinition Definition { get; } = new(
        Name: "daily_briefing_data",
        Description: "Prepara le sezioni email e calendario del briefing mattutino dai provider reali configurati in Grail, con stato onesto se non configurati.",
        RiskLevel: ToolRiskLevel.ReadOnly,
        ParametersSchema: EmailListRecentTool.Parse("""{"type":"object","properties":{}}"""));

    public async Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> sections = await service.BuildBriefingSectionsAsync(cancellationToken)
            .ConfigureAwait(false);
        return new ToolExecutionResult(true, string.Join(Environment.NewLine, sections.Select(s => "• " + s)));
    }
}
