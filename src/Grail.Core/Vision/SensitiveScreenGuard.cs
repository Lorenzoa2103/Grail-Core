using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Grail.Core.Security;
using Grail.Core.UiAutomation;

namespace Grail.Core.Vision;

/// <summary>
/// Deterministic fail-closed privacy guard for Copilot Eyes.
/// Detects passwords, masked controls, payment cards, OTP/verification codes, password managers,
/// and sensitive window titles BEFORE any control/text from the accessibility tree is used.
/// Also redacts secrets from titles, control names, and optional visible text excerpts.
/// </summary>
public static partial class SensitiveScreenGuard
{
    private static readonly HashSet<string> SensitiveProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "keepass",
        "keepassxc",
        "1password",
        "bitwarden",
        "dashlane",
        "lastpass",
        "enpass",
        "nordpass",
        "protonpass",
        "credentialuibroker",
        "consent",
        "keychain"
    };

    private static readonly HashSet<string> PrimaryControlTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Button",
        "Hyperlink",
        "TabItem",
        "MenuItem",
        "ComboBox",
        "CheckBox",
        "RadioButton",
        "ListItem",
        "Edit",
        "ToolBar",
        "HeaderItem"
    };

    public static SensitiveScreenDetection Evaluate(RawForegroundScreenSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);

        string proc = (sample.ProcessName ?? string.Empty).Trim();
        if (proc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            proc = proc[..^4];
        }

        if (!string.IsNullOrEmpty(proc) && SensitiveProcesses.Contains(proc))
        {
            return new SensitiveScreenDetection(
                true,
                SensitiveReasonKind.SensitiveProcess,
                "gestore password o finestra credenziali di sistema");
        }

        if (sample.FocusedControl is { } focused)
        {
            if (focused.IsPassword)
            {
                return new SensitiveScreenDetection(
                    true,
                    SensitiveReasonKind.PasswordField,
                    "campo password attivo");
            }

            if (IsMaskedText(focused.ValuePreview))
            {
                return new SensitiveScreenDetection(
                    true,
                    SensitiveReasonKind.MaskedControl,
                    "campo con testo mascherato");
            }

            string focusedMeta = $"{focused.Name} {focused.AutomationId} {focused.HelpText}";
            if (PasswordKeywordRegex().IsMatch(focusedMeta))
            {
                return new SensitiveScreenDetection(
                    true,
                    SensitiveReasonKind.PasswordField,
                    "campo password o PIN attivo");
            }

            if (PaymentCardKeywordRegex().IsMatch(focusedMeta) ||
                (!string.IsNullOrWhiteSpace(focused.ValuePreview) && CardDigitsRegex().IsMatch(focused.ValuePreview)))
            {
                return new SensitiveScreenDetection(
                    true,
                    SensitiveReasonKind.PaymentCardField,
                    "campo carta di pagamento o IBAN");
            }

            if (OtpKeywordRegex().IsMatch(focusedMeta))
            {
                return new SensitiveScreenDetection(
                    true,
                    SensitiveReasonKind.OtpOrSecretCodeField,
                    "campo codice di verifica o OTP");
            }
        }

        if (sample.Controls is { Count: > 0 })
        {
            foreach (UiControlNode node in sample.Controls)
            {
                if (node.IsOffscreen)
                {
                    continue;
                }

                if (node.IsPassword)
                {
                    return new SensitiveScreenDetection(
                        true,
                        SensitiveReasonKind.PasswordField,
                        "campo password visibile nella finestra");
                }

                if (string.Equals(node.ControlType, "Edit", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(node.ControlType, "Document", StringComparison.OrdinalIgnoreCase))
                {
                    string nodeMeta = $"{node.Name} {node.AutomationId}";
                    if (PaymentCardKeywordRegex().IsMatch(nodeMeta))
                    {
                        return new SensitiveScreenDetection(
                            true,
                            SensitiveReasonKind.PaymentCardField,
                            "campo carta o codice pagamento nella finestra");
                    }

                    if (OtpKeywordRegex().IsMatch(nodeMeta))
                    {
                        return new SensitiveScreenDetection(
                            true,
                            SensitiveReasonKind.OtpOrSecretCodeField,
                            "campo codice OTP/verifica nella finestra");
                    }
                }
            }
        }

        string title = sample.RawTitle ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(title))
        {
            if (PaymentCardKeywordRegex().IsMatch(title))
            {
                return new SensitiveScreenDetection(
                    true,
                    SensitiveReasonKind.PaymentCardField,
                    "pagina o finestra di pagamento");
            }

            if (OtpKeywordRegex().IsMatch(title))
            {
                return new SensitiveScreenDetection(
                    true,
                    SensitiveReasonKind.OtpOrSecretCodeField,
                    "verifica codice monouso / due fattori");
            }

            if (SensitiveWindowTitleRegex().IsMatch(title))
            {
                return new SensitiveScreenDetection(
                    true,
                    SensitiveReasonKind.SensitiveWindowTitle,
                    "finestra di accesso, banca o navigazione privata");
            }
        }

        return SensitiveScreenDetection.None;
    }

    public static string RedactScreenText(
        string? text,
        IEnumerable<string?>? extraSecrets = null,
        int maxLength = 140,
        bool collapseLines = true)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        string result = extraSecrets is null
            ? SecretRedactor.Redact(text, null)
            : SecretRedactor.RedactMultiple(text, extraSecrets.ToArray());

        result = JwtTokenRegex().Replace(result, SecretRedactor.Placeholder);
        result = CardDigitsRegex().Replace(result, "[CARD_REDACTED]");
        result = IbanRegex().Replace(result, "[IBAN_REDACTED]");
        result = InlineSecretAssignmentRegex().Replace(result, m => $"{m.Groups[1].Value}={SecretRedactor.Placeholder}");
        result = UrlSecretParamRegex().Replace(result, m => $"{m.Groups[1].Value}{SecretRedactor.Placeholder}");

        if (collapseLines)
        {
            result = result.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            while (result.Contains("  ", StringComparison.Ordinal))
            {
                result = result.Replace("  ", " ", StringComparison.Ordinal);
            }
        }

        result = result.Trim();
        if (maxLength > 0 && result.Length > maxLength)
        {
            result = maxLength <= 3
                ? result[..maxLength]
                : result[..(maxLength - 3)].TrimEnd() + "...";
        }

        return result;
    }

    public static IReadOnlyList<CopilotControlSummary> FilterPrimaryControls(
        IReadOnlyList<UiControlNode>? nodes,
        int maxControls,
        IEnumerable<string?>? extraSecrets = null)
    {
        if (nodes is null || nodes.Count == 0 || maxControls <= 0)
        {
            return [];
        }

        string?[] secrets = extraSecrets?.Where(s => !string.IsNullOrWhiteSpace(s)).ToArray() ?? [];
        var list = new List<CopilotControlSummary>(Math.Min(maxControls, nodes.Count));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Pass 1: primary interactive/navigation controls.
        foreach (UiControlNode node in nodes)
        {
            if (list.Count >= maxControls)
            {
                break;
            }

            if (!IsSafeCandidate(node, out string cleanName, out string? cleanId, secrets))
            {
                continue;
            }

            if (!PrimaryControlTypes.Contains(node.ControlType))
            {
                continue;
            }

            string dedupKey = $"{node.ControlType}|{cleanName}";
            if (!seen.Add(dedupKey))
            {
                continue;
            }

            bool supportsInvoke = node.SupportedPatterns.Any(p =>
                string.Equals(p, "Invoke", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p, "Toggle", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p, "SelectionItem", StringComparison.OrdinalIgnoreCase));

            list.Add(new CopilotControlSummary(node.ControlType, cleanName, cleanId, node.IsEnabled, supportsInvoke));
        }

        // Pass 2: short visible Text headings if slots remain.
        if (list.Count < maxControls)
        {
            foreach (UiControlNode node in nodes)
            {
                if (list.Count >= maxControls)
                {
                    break;
                }

                if (!string.Equals(node.ControlType, "Text", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!IsSafeCandidate(node, out string cleanName, out string? cleanId, secrets) || cleanName.Length < 2)
                {
                    continue;
                }

                string dedupKey = $"Text|{cleanName}";
                if (!seen.Add(dedupKey))
                {
                    continue;
                }

                list.Add(new CopilotControlSummary("Text", cleanName, cleanId, node.IsEnabled, false));
            }
        }

        return list;
    }

    public static string ComputeFingerprint(
        RawForegroundScreenSample sample,
        IReadOnlyList<CopilotControlSummary> controls)
    {
        var sb = new StringBuilder();
        sb.Append(sample.ProcessId).Append('|')
          .Append(sample.WindowHandle).Append('|')
          .Append(sample.RawTitle ?? string.Empty).Append('|')
          .Append(controls.Count).Append('|');

        foreach (CopilotControlSummary c in controls)
        {
            sb.Append(c.ControlType).Append(':').Append(c.Name).Append(';');
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexStringLower(hash)[..12];
    }

    private static bool IsSafeCandidate(
        UiControlNode node,
        out string cleanName,
        out string? cleanAutomationId,
        string?[] secrets)
    {
        cleanName = string.Empty;
        cleanAutomationId = null;

        if (node.IsOffscreen || node.IsPassword)
        {
            return false;
        }

        string combinedMeta = $"{node.Name} {node.AutomationId}";
        if (PasswordKeywordRegex().IsMatch(combinedMeta) ||
            PaymentCardKeywordRegex().IsMatch(combinedMeta) ||
            OtpKeywordRegex().IsMatch(combinedMeta))
        {
            return false;
        }

        cleanName = RedactScreenText(node.Name, secrets, maxLength: 80);
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            return false;
        }

        string redactedId = RedactScreenText(node.AutomationId, secrets, maxLength: 60);
        cleanAutomationId = string.IsNullOrWhiteSpace(redactedId) ? null : redactedId;
        return true;
    }

    internal static bool IsMaskedText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        string trimmed = value.Trim();
        if (trimmed.Length < 2)
        {
            return false;
        }

        foreach (char ch in trimmed)
        {
            if (ch is not ('•' or '*' or '●' or '▪' or '◦'))
            {
                return false;
            }
        }

        return true;
    }

    [GeneratedRegex(
        @"\b(password|passwd|passphrase|pwd|pin|parola\s+d['’]ordine|master\s+password|api[\s_\-]*key|secret[\s_\-]*key|recovery[\s_\-]*key|seed\s+phrase|frase\s+segreta)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PasswordKeywordRegex();

    [GeneratedRegex(
        @"\b(card\s*number|numero\s*(di\s*)?carta|credit\s*card|debit\s*card|carta\s*di\s*(credito|debito)|cvv|cvc|csc|security\s*code|codice\s*(di\s*)?sicurezza|iban|scadenza\s*carta|expiry\s*date|pan\s*carta)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PaymentCardKeywordRegex();

    [GeneratedRegex(
        @"\b(otp|2fa|totp|authenticator|verification\s*code|codice\s*(di\s*)?verifica|codice\s*otp|codice\s*monouso|one[\s\-]?time|codice\s*sms|two[\s\-]?factor|verifica\s+in\s+due\s+passaggi|codice\s*(d['’]\s*)?accesso)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtpKeywordRegex();

    [GeneratedRegex(
        @"\b(password\s*manager|cassaforte|sign[\s\-]*in|log[\s\-]*in|login|accedi|checkout|pagamento|home\s*banking|internet\s*banking|windows\s*security|sicurezza\s+di\s+windows|credential\s*manager|gestione\s+credenziali|inprivate|incognito|navigazione\s+in\s+incognito)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveWindowTitleRegex();

    [GeneratedRegex(@"\b(?:\d[ \-]?){13,19}\b")]
    private static partial Regex CardDigitsRegex();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}[A-Z0-9]{11,30}\b", RegexOptions.IgnoreCase)]
    private static partial Regex IbanRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{8,}\b")]
    private static partial Regex JwtTokenRegex();

    [GeneratedRegex(@"(?i)\b(password|passwd|pwd|token|secret|pin|cvv|cvc|otp|api_key|apikey|passphrase)\s*[:=]\s*[^\s,;]{3,}")]
    private static partial Regex InlineSecretAssignmentRegex();

    [GeneratedRegex(@"(?i)([?&](?:token|access_token|api_key|apikey|secret|code|password|pwd)=)[^&\s]+")]
    private static partial Regex UrlSecretParamRegex();
}

