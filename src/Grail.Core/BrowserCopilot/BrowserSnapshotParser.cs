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
        var nodes = new List<SnapshotNode>();

        string[] lines = raw.Split('\n');
        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            string rawLine = lines[lineIndex].TrimEnd('\r');
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            int indent = rawLine.Length - rawLine.TrimStart().Length;

            // Nodi di solo testo (etichette visive senza nome accessibile,
            // tipiche delle tabelle RoboForm): "- text: First Name:".
            Match textMatch = SnapshotTextRegex().Match(line);
            if (textMatch.Success)
            {
                nodes.Add(new SnapshotNode(
                    lineIndex, indent, "text",
                    textMatch.Groups["label"].Value.Trim(),
                    string.Empty, string.Empty, line,
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)));
                continue;
            }

            // Opzioni di combobox/listbox: Playwright MCP spesso le espone
            // senza ref ("- option \"Italia\" [selected]"), ma servono per
            // validare il valore prima di scrivere.
            Match optionMatch = SnapshotOptionRegex().Match(line);
            if (optionMatch.Success)
            {
                nodes.Add(new SnapshotNode(
                    lineIndex, indent, "option",
                    optionMatch.Groups["label"].Value.Trim(),
                    string.Empty, string.Empty, line,
                    ParseBracketAttributes(line)));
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

            // Il trailing ": valore" di un contenitore è spesso il testo
            // visibile (es. "- cell [ref=e36]: First Name:"): tienilo come
            // possibile etichetta di contesto, non come valore del campo.
            if (rawLabel.Length == 0 && !IsInputRole(role) && trailingValue.Length > 0)
            {
                rawLabel = trailingValue;
                trailingValue = string.Empty;
            }

            nodes.Add(new SnapshotNode(
                lineIndex, indent, role, rawLabel, nodeRef, trailingValue, line,
                ParseBracketAttributes(line)));
        }

        for (int nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
        {
            SnapshotNode node = nodes[nodeIndex];
            if (string.IsNullOrWhiteSpace(node.Ref) || !seenRefs.Add(node.Ref))
            {
                continue;
            }

            string role = node.Role;
            string rawLabel = node.Label;
            string nodeRef = node.Ref;
            string trailingValue = node.TrailingValue;
            string line = node.Line;

            if (IsInputRole(role))
            {
                if (fields.Count >= BrowserCopilotDefaults.MaxFieldsPerPage)
                {
                    continue;
                }

                string? contextLabel = FindContextLabel(nodes, nodeIndex);
                string? groupLabel = FindGroupContextLabel(nodes, nodeIndex);
                IReadOnlyList<string> options = FindOptions(nodes, nodeIndex, extraSecrets);
                IReadOnlyList<string> matchHints = BuildMatchHints(node, contextLabel, groupLabel, extraSecrets);
                string safeLabel = ChooseDisplayLabel(node, contextLabel, matchHints, extraSecrets);

                // La sensibilità si valuta su tutti i segnali (contesto e
                // attributi inclusi): un campo carta senza nome accessibile
                // ma con testo vicino "Credit Card Number:" resta bloccato.
                string sensitivityText = string.Join(' ', matchHints);
                bool isSensitive = BrowserCopilotGuards.IsSensitiveField(sensitivityText, role, trailingValue, out string sensitiveReason)
                    || line.Contains("[type=password]", StringComparison.OrdinalIgnoreCase)
                    || (node.Attributes.TryGetValue("type", out string? typeAttr) &&
                        string.Equals(typeAttr, "password", StringComparison.OrdinalIgnoreCase));
                if (isSensitive && string.IsNullOrWhiteSpace(sensitiveReason))
                {
                    sensitiveReason = "campo password";
                }

                bool isRequired = line.Contains("[required]", StringComparison.OrdinalIgnoreCase)
                    || rawLabel.Contains('*', StringComparison.Ordinal)
                    || (contextLabel?.Contains('*', StringComparison.Ordinal) ?? false);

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
                    IsRequired: isRequired,
                    AccessibleName: string.IsNullOrWhiteSpace(rawLabel)
                        ? null
                        : BrowserCopilotGuards.RedactPageText(rawLabel, extraSecrets, 120),
                    ContextLabel: contextLabel is null
                        ? null
                        : BrowserCopilotGuards.RedactPageText(contextLabel, extraSecrets, 120),
                    MatchHints: matchHints,
                    GroupLabel: groupLabel is null
                        ? null
                        : BrowserCopilotGuards.RedactPageText(groupLabel, extraSecrets, 120),
                    Options: options,
                    NumericMin: ParseNumericAttribute(node, "aria-valuemin", "min"),
                    NumericMax: ParseNumericAttribute(node, "aria-valuemax", "max")));
            }
            else if (IsActionRole(role))
            {
                if (buttons.Count >= BrowserCopilotDefaults.MaxButtonsPerPage)
                {
                    continue;
                }

                string safeLabel = BrowserCopilotGuards.RedactPageText(rawLabel, extraSecrets, 120);
                if (string.IsNullOrWhiteSpace(safeLabel))
                {
                    safeLabel = $"{role} ({nodeRef})";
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

    private sealed record SnapshotNode(
        int LineIndex,
        int Indent,
        string Role,
        string Label,
        string Ref,
        string TrailingValue,
        string Line,
        IReadOnlyDictionary<string, string> Attributes);

    /// <summary>
    /// Testo visivo vicino al campo: l'etichetta che lo precede nello
    /// snapshot (cella di tabella, nodo text, paragrafo) senza attraversare
    /// un altro campo o pulsante. Per caselle di spunta e opzioni, dove
    /// l'etichetta segue spesso il controllo, guarda anche subito dopo.
    /// </summary>
    private static string? FindContextLabel(IReadOnlyList<SnapshotNode> nodes, int fieldIndex)
    {
        SnapshotNode field = nodes[fieldIndex];

        for (int i = fieldIndex - 1; i >= 0 && field.LineIndex - nodes[i].LineIndex <= 10; i--)
        {
            SnapshotNode candidate = nodes[i];
            if (IsInputRole(candidate.Role) || IsActionRole(candidate.Role))
            {
                break;
            }

            if (IsContextRole(candidate.Role) && IsPlausibleContextText(candidate.Label))
            {
                return candidate.Label.Trim().TrimEnd(':').Trim();
            }
        }

        if (field.Role is "checkbox" or "radio" or "switch" or "menuitemcheckbox" or "menuitemradio")
        {
            for (int i = fieldIndex + 1; i < nodes.Count && nodes[i].LineIndex - field.LineIndex <= 4; i++)
            {
                SnapshotNode candidate = nodes[i];
                if (IsInputRole(candidate.Role) || IsActionRole(candidate.Role))
                {
                    break;
                }

                if (IsContextRole(candidate.Role) && IsPlausibleContextText(candidate.Label))
                {
                    return candidate.Label.Trim().TrimEnd(':').Trim();
                }
            }
        }

        return null;
    }


    /// <summary>
    /// Etichetta del gruppo per radio/checkbox/combobox: in RoboForm la
    /// cella "Sex:" precede più opzioni Male/Female; il contesto immediato
    /// della seconda opzione sarebbe il testo della prima, quindi serve
    /// risalire oltre le opzioni sorelle fino all'etichetta con i due punti.
    /// </summary>
    private static string? FindGroupContextLabel(IReadOnlyList<SnapshotNode> nodes, int fieldIndex)
    {
        SnapshotNode field = nodes[fieldIndex];
        if (field.Role is not ("checkbox" or "radio" or "switch" or "menuitemcheckbox" or "menuitemradio" or "combobox" or "listbox" or "slider"))
        {
            return null;
        }

        for (int i = fieldIndex - 1; i >= 0 && field.LineIndex - nodes[i].LineIndex <= 40; i--)
        {
            SnapshotNode candidate = nodes[i];
            if (IsActionRole(candidate.Role) || candidate.Role == "heading")
            {
                break;
            }

            if (IsInputRole(candidate.Role) &&
                !string.Equals(NormalizeFieldRole(candidate.Role), NormalizeFieldRole(field.Role), StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (IsContextRole(candidate.Role) && IsPlausibleContextText(candidate.Label))
            {
                string label = candidate.Label.Trim();
                bool looksLikeGroupLabel =
                    label.EndsWith(':') ||
                    candidate.Role is "cell" or "rowheader" or "columnheader" or "label" or "strong";
                if (looksLikeGroupLabel)
                {
                    return label.TrimEnd(':').Trim();
                }
            }
        }

        return null;
    }

    private static IReadOnlyList<string> FindOptions(
        IReadOnlyList<SnapshotNode> nodes,
        int fieldIndex,
        IEnumerable<string?>? extraSecrets)
    {
        SnapshotNode field = nodes[fieldIndex];
        if (field.Role is not ("combobox" or "listbox"))
        {
            return [];
        }

        var options = new List<string>();
        for (int i = fieldIndex + 1; i < nodes.Count && nodes[i].LineIndex - field.LineIndex <= 120; i++)
        {
            SnapshotNode candidate = nodes[i];
            if (candidate.Indent <= field.Indent && candidate.Role != "option")
            {
                break;
            }

            if (candidate.Role == "option" && IsPlausibleContextText(candidate.Label))
            {
                string safe = BrowserCopilotGuards.RedactPageText(candidate.Label.Trim(), extraSecrets, 120);
                if (safe.Length > 0 && !options.Contains(safe, StringComparer.OrdinalIgnoreCase))
                {
                    options.Add(safe);
                }
            }
            else if (IsInputRole(candidate.Role) || IsActionRole(candidate.Role))
            {
                break;
            }
        }

        return options;
    }

    private static double? ParseNumericAttribute(SnapshotNode node, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (node.Attributes.TryGetValue(key, out string? value) &&
                double.TryParse(value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static bool IsContextRole(string role) =>
        role is "text" or "cell" or "rowheader" or "columnheader" or "paragraph"
            or "generic" or "label" or "strong" or "emphasis" or "listitem" or "row";

    private static bool IsPlausibleContextText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.Trim();
        if (trimmed.Length > 80)
        {
            return false;
        }

        int words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return words <= 8;
    }

    private static IReadOnlyDictionary<string, string> ParseBracketAttributes(string line)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in BracketAttributeRegex().Matches(line))
        {
            string key = match.Groups["key"].Value.Trim();
            if (string.Equals(key, "ref", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string value = match.Groups["value"].Success
                ? match.Groups["value"].Value.Trim().Trim('"', '\'')
                : "true";
            if (key.Length > 0 && value.Length > 0)
            {
                attributes[key] = value;
            }
        }

        return attributes;
    }

    private static IReadOnlyList<string> BuildMatchHints(
        SnapshotNode node,
        string? contextLabel,
        string? groupLabel,
        IEnumerable<string?>? extraSecrets)
    {
        var hints = new List<string>();

        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            string safe = BrowserCopilotGuards.RedactPageText(value.Trim(), extraSecrets, 120);
            if (safe.Length > 0 && !hints.Contains(safe, StringComparer.OrdinalIgnoreCase))
            {
                hints.Add(safe);
            }
        }

        Add(node.Label);
        Add(contextLabel);
        Add(groupLabel);

        foreach (string key in new[] { "aria-label", "placeholder", "title", "name", "id", "autocomplete", "type" })
        {
            if (node.Attributes.TryGetValue(key, out string? value))
            {
                Add(value);
                // "given-name" e "firstName" devono abbinarsi a "First Name".
                Add(BrowserFieldMatcher.NormalizeForMatch(value));
            }
        }

        return hints;
    }

    private static string ChooseDisplayLabel(
        SnapshotNode node,
        string? contextLabel,
        IReadOnlyList<string> matchHints,
        IEnumerable<string?>? extraSecrets)
    {
        string? preferred = !string.IsNullOrWhiteSpace(node.Label)
            ? node.Label
            : contextLabel;
        if (string.IsNullOrWhiteSpace(preferred))
        {
            foreach (string key in new[] { "aria-label", "placeholder", "name", "id", "autocomplete" })
            {
                if (node.Attributes.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
                {
                    preferred = BrowserFieldMatcher.NormalizeForMatch(value);
                    break;
                }
            }
        }

        string safe = BrowserCopilotGuards.RedactPageText(preferred ?? string.Empty, extraSecrets, 120);
        return string.IsNullOrWhiteSpace(safe) ? $"{node.Role} ({node.Ref})" : safe;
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

        var safeFields = fields.Where(f => !f.IsSensitive).Take(45).ToList();
        if (safeFields.Count > 0)
        {
            sb.AppendLine("Campi sicuri compilabili (etichetta, tipo, gruppo/opzioni note):");
            foreach (BrowserPageField field in safeFields)
            {
                string group = string.IsNullOrWhiteSpace(field.GroupLabel) ||
                               string.Equals(field.GroupLabel, field.Label, StringComparison.OrdinalIgnoreCase)
                    ? string.Empty
                    : $"; gruppo: {field.GroupLabel}";
                string options = field.EffectiveOptions.Count == 0
                    ? string.Empty
                    : $"; opzioni: {string.Join(", ", field.EffectiveOptions.Take(12))}";
                sb.AppendLine($"- {field.Label} ({field.Role}{group}{options})");
            }

            if (fields.Count(f => !f.IsSensitive) > safeFields.Count)
            {
                sb.AppendLine("- … altri campi sicuri non elencati nel riepilogo.");
            }
        }

        if (hasSensitiveFields)
        {
            sb.AppendLine("Pausa privacy attiva sui campi sensibili: Grail non legge e non compila mai password, carte o codici. Anche il solo tipo/brand carta resta bloccato.");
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
        role is "textbox" or "searchbox" or "combobox" or "checkbox" or "radio" or "spinbutton" or "slider" or "listbox"
            or "switch" or "menuitemcheckbox" or "menuitemradio";

    private static bool IsActionRole(string role) =>
        role is "button" or "link" or "menuitem" or "tab";

    private static string NormalizeFieldRole(string role) =>
        role switch
        {
            "searchbox" or "spinbutton" => "textbox",
            "listbox" => "combobox",
            "switch" or "menuitemcheckbox" => "checkbox",
            "menuitemradio" => "radio",
            _ => role
        };

    [GeneratedRegex(@"^-\s*(?<idx>\d+)\s*:\s*(?<current>\(current\)\s*)?\[(?<title>[^\]]*)\]\((?<url>[^)]+)\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TabLineRegex();

    [GeneratedRegex(@"(?im)^\s*-\s*Page\s+URL\s*:\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex PageUrlRegex();

    [GeneratedRegex(@"(?im)^\s*-\s*Page\s+Title\s*:\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex PageTitleRegex();

    [GeneratedRegex(@"^-\s*text\s*:\s*(?<label>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotTextRegex();

    [GeneratedRegex(@"\[(?<key>[a-zA-Z][a-zA-Z0-9_-]*)(?:=(?<value>""[^""]*""|'[^']*'|[^\]]+))?\]", RegexOptions.CultureInvariant)]
    private static partial Regex BracketAttributeRegex();

    [GeneratedRegex(@"^-\s*option\s+""(?<label>[^""]*)""(?:\s*\[[^\]]+\])*\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotOptionRegex();

    [GeneratedRegex(@"^-\s*(?<role>[a-zA-Z]+)(?:\s+""(?<label>[^""]*)"")?.*?\[ref=(?<ref>[a-zA-Z0-9_-]+)\](?:\s*\[[^\]]+\])*(?:\s*:\s*(?<val>.+))?$", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotNodeRegex();
}

