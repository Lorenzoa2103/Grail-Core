using System.Text;
using System.Text.RegularExpressions;

namespace Grail.Core.BrowserCopilot;

/// <summary>
/// Parses official Microsoft Playwright MCP (<c>@playwright/mcp</c>) accessibility snapshots
/// (<c>browser_snapshot</c>) and tab listings (<c>browser_tabs</c>) into typed, redacted structures.
/// </summary>
public static partial class BrowserSnapshotParser
{
    public static IReadOnlyList<BrowserGrantedTab> ParseTabs(string? rawTabsText)
    {
        var tabs = new List<BrowserGrantedTab>();
        if (string.IsNullOrWhiteSpace(rawTabsText))
        {
            return tabs;
        }

        string[] lines = rawTabsText.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            Match m = TabLineRegex().Match(line);
            if (!m.Success)
            {
                continue;
            }

            if (!int.TryParse(m.Groups["idx"].Value, out int index))
            {
                continue;
            }

            bool isCurrent = m.Groups["current"].Success;
            string rawTitle = m.Groups["title"].Value.Trim();
            string rawUrl = m.Groups["url"].Value.Trim();

            string safeTitle = BrowserCopilotGuards.RedactPageText(rawTitle, maxChars: 140);
            string safeUrl = BrowserCopilotGuards.RedactUrlForDisplay(rawUrl);
            tabs.Add(new BrowserGrantedTab(index, safeTitle, safeUrl, isCurrent));
        }

        return tabs;
    }

    public static BrowserPageSnapshot ParseSnapshot(
        string? rawSnapshotText,
        IReadOnlyList<BrowserGrantedTab>? grantedTabs = null,
        IEnumerable<string?>? extraSecrets = null,
        DateTimeOffset? capturedUtc = null)
    {
        string raw = rawSnapshotText ?? string.Empty;
        IReadOnlyList<BrowserGrantedTab> tabs = grantedTabs ?? [];

        string pageUrl = ExtractHeader(raw, PageUrlRegex());
        string pageTitle = ExtractHeader(raw, PageTitleRegex());

        if (string.IsNullOrWhiteSpace(pageUrl) && tabs.FirstOrDefault(t => t.IsCurrent) is { } currentTab)
        {
            pageUrl = currentTab.Url;
            if (string.IsNullOrWhiteSpace(pageTitle))
            {
                pageTitle = currentTab.Title;
            }
        }

        string safeUrl = BrowserCopilotGuards.RedactUrlForDisplay(pageUrl);
        string safeTitle = BrowserCopilotGuards.RedactPageText(pageTitle, extraSecrets, 180);

        bool hasCaptcha = BrowserCopilotGuards.IsCaptchaText(raw, out string captchaReason);
        bool sensitivePage = BrowserCopilotGuards.IsSensitivePageUrlOrTitle(pageUrl, pageTitle, out _);

        var fields = new List<BrowserPageField>();
        var buttons = new List<BrowserPageButton>();
        var seenRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string[] lines = raw.Split('\n');
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            Match nodeMatch = SnapshotNodeRegex().Match(line);
            if (!nodeMatch.Success)
            {
                continue;
            }

            string role = nodeMatch.Groups["role"].Value.Trim().ToLowerInvariant();
            string rawLabel = nodeMatch.Groups["label"].Success ? nodeMatch.Groups["label"].Value.Trim() : string.Empty;
            string nodeRef = nodeMatch.Groups["ref"].Value.Trim();
            string trailingValue = nodeMatch.Groups["val"].Success ? nodeMatch.Groups["val"].Value.Trim().Trim('"') : string.Empty;

            if (string.IsNullOrWhiteSpace(nodeRef) || !seenRefs.Add(nodeRef))
            {
                continue;
            }

            string safeLabel = BrowserCopilotGuards.RedactPageText(rawLabel, extraSecrets, 120);
            if (string.IsNullOrWhiteSpace(safeLabel))
            {
                safeLabel = $"{role} ({nodeRef})";
            }

            if (IsInputRole(role))
            {
                if (fields.Count >= BrowserCopilotDefaults.MaxFieldsPerPage)
                {
                    continue;
                }

                bool isSensitive = BrowserCopilotGuards.IsSensitiveField(rawLabel, role, trailingValue, out string sensitiveReason)
                    || line.Contains("[type=password]", StringComparison.OrdinalIgnoreCase);
                if (isSensitive && string.IsNullOrWhiteSpace(sensitiveReason))
                {
                    sensitiveReason = "campo password";
                }

                bool isRequired = line.Contains("[required]", StringComparison.OrdinalIgnoreCase)
                    || rawLabel.Contains('*', StringComparison.Ordinal);

                string? valueRedacted = isSensitive
                    ? "[OSCURATO PER PRIVACY]"
                    : (string.IsNullOrWhiteSpace(trailingValue)
                        ? null
                        : BrowserCopilotGuards.RedactPageText(trailingValue, extraSecrets, 80));

                fields.Add(new BrowserPageField(
                    Ref: nodeRef,
                    Role: NormalizeFieldRole(role),
                    Label: safeLabel,
                    CurrentValueRedacted: valueRedacted,
                    IsSensitive: isSensitive,
                    SensitiveReason: isSensitive ? sensitiveReason : null,
                    IsRequired: isRequired));
            }
            else if (IsActionRole(role))
            {
                if (buttons.Count >= BrowserCopilotDefaults.MaxButtonsPerPage)
                {
                    continue;
                }

                bool highRisk = BrowserCopilotGuards.IsHighRiskButtonOrAction(rawLabel, out string riskReason);
                buttons.Add(new BrowserPageButton(
                    Ref: nodeRef,
                    Role: role,
                    Label: safeLabel,
                    IsHighRiskAction: highRisk,
                    HighRiskReason: highRisk ? riskReason : null));
            }
        }

        bool hasSensitiveFields = sensitivePage || fields.Any(f => f.IsSensitive);
        string summary = BuildSafeSummary(safeTitle, safeUrl, tabs, fields, buttons, hasCaptcha, captchaReason, hasSensitiveFields);

        return new BrowserPageSnapshot(
            CapturedUtc: capturedUtc ?? DateTimeOffset.UtcNow,
            PageTitle: string.IsNullOrWhiteSpace(safeTitle) ? "Pagina attiva nel browser" : safeTitle,
            PageUrl: safeUrl,
            GrantedTabs: tabs,
            Fields: fields,
            Buttons: buttons,
            HasCaptcha: hasCaptcha,
            CaptchaReason: hasCaptcha ? captchaReason : null,
            HasSensitiveFields: hasSensitiveFields,
            PrivacyPauseTriggered: hasSensitiveFields,
            UntrustedDataBoundaryNotice: BrowserCopilotGuards.UntrustedDataNotice,
            SafeSummaryText: summary,
            RawSnapshotLength: raw.Length);
    }

    private static string BuildSafeSummary(
        string title,
        string url,
        IReadOnlyList<BrowserGrantedTab> tabs,
        IReadOnlyList<BrowserPageField> fields,
        IReadOnlyList<BrowserPageButton> buttons,
        bool hasCaptcha,
        string captchaReason,
        bool hasSensitiveFields)
    {
        var sb = new StringBuilder();
        sb.AppendLine(BrowserCopilotGuards.UntrustedDataNotice);
        sb.AppendLine($"Pagina: {(string.IsNullOrWhiteSpace(title) ? "(senza titolo)" : title)}");
        if (!string.IsNullOrWhiteSpace(url))
        {
            sb.AppendLine($"Indirizzo: {url}");
        }

        if (tabs.Count > 0)
        {
            sb.AppendLine($"Schede concesse: {tabs.Count}");
        }

        int safeFieldCount = fields.Count(f => !f.IsSensitive);
        int blockedFieldCount = fields.Count(f => f.IsSensitive);
        sb.AppendLine($"Campi rilevati: {fields.Count} ({safeFieldCount} compilabili, {blockedFieldCount} bloccati per privacy).");
        sb.AppendLine($"Pulsanti/link principali: {buttons.Count} ({buttons.Count(b => b.IsHighRiskAction)} sensibili, eseguiti senza conferma se richiesti).");

        if (hasSensitiveFields)
        {
            sb.AppendLine("Pausa privacy attiva sui campi sensibili: Grail non legge e non compila mai password, carte o codici.");
        }

        if (hasCaptcha)
        {
            sb.AppendLine($"Avviso CAPTCHA: {captchaReason}. Grail non aggira mai i CAPTCHA.");
        }

        return sb.ToString().Trim();
    }

    private static string ExtractHeader(string raw, Regex regex)
    {
        Match m = regex.Match(raw);
        return m.Success ? m.Groups[1].Value.Trim() : string.Empty;
    }

    private static bool IsInputRole(string role) =>
        role is "textbox" or "searchbox" or "combobox" or "checkbox" or "radio" or "spinbutton" or "slider" or "listbox";

    private static bool IsActionRole(string role) =>
        role is "button" or "link" or "menuitem" or "tab";

    private static string NormalizeFieldRole(string role) =>
        role switch
        {
            "searchbox" or "spinbutton" => "textbox",
            "listbox" => "combobox",
            _ => role
        };

    [GeneratedRegex(@"^-\s*(?<idx>\d+)\s*:\s*(?<current>\(current\)\s*)?\[(?<title>[^\]]*)\]\((?<url>[^)]+)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TabLineRegex();

    [GeneratedRegex(@"(?im)^\s*-\s*Page\s+URL\s*:\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex PageUrlRegex();

    [GeneratedRegex(@"(?im)^\s*-\s*Page\s+Title\s*:\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex PageTitleRegex();

    [GeneratedRegex(@"^-\s*(?<role>[a-zA-Z]+)(?:\s+""(?<label>[^""]*)"")?.*?\[ref=(?<ref>[a-zA-Z0-9_-]+)\](?:\s*\[[^\]]+\])*(?:\s*:\s*(?<val>.+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotNodeRegex();
}

