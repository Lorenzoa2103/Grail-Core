using System.Text;
using System.Text.Json;
using Grail.Core.UiAutomation;

namespace Grail.Core.Vision;

/// <summary>
/// Task 76: gli occhi leggono l'albero di accessibilita' Windows tramite
/// agent-desktop (Vercel Labs, Apache-2.0, repo 1000+ stelle), integrato come
/// binario nativo incluso nel pacchetto Grail e chiamato in locale in modo
/// invisibile. Nessuno screenshot degli occhi, nessun fallback immagine:
/// se l'albero non espone testo, Grail lo dichiara onestamente.
/// Questo file e' solo parsing/estrazione pura dell'envelope JSON documentata
/// da agent-desktop (snapshot/get/list-windows), testabile fuori Windows.
/// </summary>
public sealed record AgentDesktopNode(
    string Role,
    string? Name,
    string? Value,
    string? RefId,
    string? NativeId,
    IReadOnlyList<string> States,
    IReadOnlyList<AgentDesktopNode> Children,
    int? ChildrenCount,
    bool SubtreeTruncated,
    int Depth);

public sealed record AgentDesktopSnapshot(
    bool IsSuccess,
    string? App,
    string? SnapshotId,
    bool Complete,
    int RefCount,
    string? WindowId,
    string? WindowTitle,
    AgentDesktopNode? Root,
    string? ErrorCode,
    string? ErrorMessage,
    bool IdentityUnproven = false);

public sealed record AgentDesktopGetResult(
    bool IsSuccess,
    string? Text,
    string? ErrorCode,
    string? ErrorKind,
    long? ValueLength,
    long? ReadLimit,
    string? ErrorMessage);

public sealed record AgentDesktopWindow(
    string? Id,
    string? App,
    string? Title,
    bool IsFocused,
    bool IsMinimized,
    bool IsVisible);

public static class AgentDesktopEyes
{
    /// <summary>Limite documentato agent-desktop/Windows: get text/value oltre 2048 caratteri fallisce.</summary>
    public const int TextReadLimitChars = 2048;

    /// <summary>Timeout lungo per Electron/VS Code: a freddo l'albero si assesta in 10-25 s.</summary>
    public const int OnDemandTimeoutMs = 30_000;
    public const int BackgroundTimeoutMs = 3_000;

    public static AgentDesktopSnapshot ParseSnapshotEnvelope(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Failure("EMPTY_OUTPUT", "agent-desktop non ha restituito output.");
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json.Trim());
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Failure("INVALID_OUTPUT", "Output agent-desktop non valido (envelope mancante).");
            }

            if (!GetBool(root, "ok"))
            {
                (string? code, string? message) = ParseError(root);
                return Failure(code ?? "AGENT_DESKTOP_ERROR", message ?? "agent-desktop ha restituito un errore.");
            }

            if (!root.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Object)
            {
                return Failure("INVALID_OUTPUT", "Output agent-desktop senza dati snapshot.");
            }

            string? windowId = null;
            string? windowTitle = null;
            if (data.TryGetProperty("window", out JsonElement window) && window.ValueKind == JsonValueKind.Object)
            {
                windowId = GetString(window, "id") ?? GetString(window, "window_id");
                windowTitle = GetString(window, "title") ?? GetString(window, "name");
            }

            AgentDesktopNode? tree = data.TryGetProperty("tree", out JsonElement treeEl)
                ? ParseNode(treeEl, depth: 0)
                : null;

            return new AgentDesktopSnapshot(
                IsSuccess: true,
                App: GetString(data, "app"),
                SnapshotId: GetString(data, "snapshot_id"),
                Complete: !data.TryGetProperty("complete", out JsonElement complete) || complete.ValueKind != JsonValueKind.False,
                RefCount: GetInt(data, "ref_count") ?? 0,
                WindowId: windowId,
                WindowTitle: windowTitle ?? tree?.Name,
                Root: tree,
                ErrorCode: null,
                ErrorMessage: null,
                IdentityUnproven: GetBool(data, "identity_unproven"));
        }
        catch (JsonException)
        {
            return Failure("INVALID_OUTPUT", "Output agent-desktop non e' JSON valido.");
        }
    }

    public static AgentDesktopGetResult ParseGetEnvelope(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new AgentDesktopGetResult(false, null, "EMPTY_OUTPUT", null, null, null,
                "agent-desktop non ha restituito output.");
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json.Trim());
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new AgentDesktopGetResult(false, null, "INVALID_OUTPUT", null, null, null,
                    "Output agent-desktop non valido.");
            }

            if (!GetBool(root, "ok"))
            {
                (string? code, string? message) = ParseError(root);
                string? kind = null;
                long? valueLength = null;
                long? readLimit = null;
                if (root.TryGetProperty("error", out JsonElement error) &&
                    error.TryGetProperty("details", out JsonElement details) &&
                    details.ValueKind == JsonValueKind.Object)
                {
                    kind = GetString(details, "kind");
                    valueLength = GetLong(details, "value_length");
                    readLimit = GetLong(details, "read_limit");
                }

                return new AgentDesktopGetResult(false, null, code, kind, valueLength, readLimit, message);
            }

            string? text = null;
            if (root.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object)
            {
                text = GetString(data, "value") ?? GetString(data, "text") ?? GetString(data, "title");
            }

            return new AgentDesktopGetResult(true, text, null, null, null, null, null);
        }
        catch (JsonException)
        {
            return new AgentDesktopGetResult(false, null, "INVALID_OUTPUT", null, null, null,
                "Output agent-desktop non e' JSON valido.");
        }
    }

    public static IReadOnlyList<AgentDesktopWindow> ParseListWindowsEnvelope(string? json)
    {
        var windows = new List<AgentDesktopWindow>();
        if (string.IsNullOrWhiteSpace(json))
        {
            return windows;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json.Trim());
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !GetBool(root, "ok") ||
                !root.TryGetProperty("data", out JsonElement data))
            {
                return windows;
            }

            JsonElement list = default;
            bool found = false;
            if (data.ValueKind == JsonValueKind.Array)
            {
                list = data;
                found = true;
            }
            else if (data.ValueKind == JsonValueKind.Object)
            {
                foreach (string key in new[] { "windows", "items", "results" })
                {
                    if (data.TryGetProperty(key, out JsonElement candidate) &&
                        candidate.ValueKind == JsonValueKind.Array)
                    {
                        list = candidate;
                        found = true;
                        break;
                    }
                }
            }

            if (!found)
            {
                return windows;
            }

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                windows.Add(new AgentDesktopWindow(
                    Id: GetString(item, "id") ?? GetString(item, "window_id"),
                    App: GetString(item, "app_name") ?? GetString(item, "app") ?? GetString(item, "process"),
                    Title: GetString(item, "title") ?? GetString(item, "name"),
                    IsFocused: GetBool(item, "is_focused") || GetBool(item, "focused"),
                    IsMinimized: GetBool(item, "minimized") || GetBool(item, "is_minimized"),
                    IsVisible: !item.TryGetProperty("visible", out JsonElement visible) ||
                               visible.ValueKind != JsonValueKind.False));
            }
        }
        catch (JsonException)
        {
            return windows;
        }

        return windows;
    }

    /// <summary>App Grail stessa: non deve nascondere l'app sotto (widget/chat in primo piano).</summary>
    public static bool IsGrailApp(string? app, string? title)
    {
        string a = (app ?? string.Empty).Trim();
        if (a.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            a = a[..^4];
        }

        return a.Equals("Grail", StringComparison.OrdinalIgnoreCase) ||
               a.Equals("Grail.App", StringComparison.OrdinalIgnoreCase) ||
               (title ?? string.Empty).Trim().Equals("Grail", StringComparison.OrdinalIgnoreCase);
    }

    public static AgentDesktopWindow? SelectExternalWindow(IReadOnlyList<AgentDesktopWindow> windows) =>
        windows.FirstOrDefault(w =>
            !string.IsNullOrWhiteSpace(w.Id) &&
            w.IsVisible &&
            !w.IsMinimized &&
            !IsGrailApp(w.App, w.Title));

    public static IEnumerable<AgentDesktopNode> Flatten(AgentDesktopNode? root)
    {
        if (root is null)
        {
            yield break;
        }

        var stack = new Stack<AgentDesktopNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            AgentDesktopNode node = stack.Pop();
            yield return node;
            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(node.Children[i]);
            }
        }
    }

    /// <summary>Controlli principali per contesto occhi, dai ruoli agent-desktop.</summary>
    public static IReadOnlyList<UiControlNode> ExtractControls(AgentDesktopNode? root, int maxControls)
    {
        var controls = new List<UiControlNode>();
        foreach (AgentDesktopNode node in Flatten(root))
        {
            if (controls.Count >= Math.Max(1, maxControls))
            {
                break;
            }

            string? controlType = MapRole(node.Role);
            if (controlType is null)
            {
                continue;
            }

            bool isPassword = node.States.Any(s =>
                s.Equals("secure", StringComparison.OrdinalIgnoreCase));
            string name = (node.Name ?? string.Empty).Trim();
            if (name.Length == 0 && controlType is not ("Edit" or "Document"))
            {
                continue;
            }

            string? valuePreview = null;
            if (!isPassword && !string.IsNullOrWhiteSpace(node.Value))
            {
                string value = node.Value.Trim();
                valuePreview = value.Length > 200 ? value[..200] : value;
            }

            controls.Add(new UiControlNode(
                AutomationId: node.NativeId ?? string.Empty,
                Name: name.Length > 160 ? name[..160] : name,
                ControlType: controlType,
                ClassName: string.Empty,
                IsEnabled: !node.States.Any(s => s.Equals("disabled", StringComparison.OrdinalIgnoreCase)),
                IsOffscreen: node.States.Any(s => s.Equals("hidden", StringComparison.OrdinalIgnoreCase) ||
                                                   s.Equals("offscreen", StringComparison.OrdinalIgnoreCase)),
                IsPassword: isPassword,
                SupportedPatterns: [],
                ValuePreview: valuePreview,
                Depth: node.Depth,
                IndexInParent: controls.Count));
        }

        return controls;
    }

    public static RawFocusedControlProbe? ExtractFocusedControl(AgentDesktopNode? root)
    {
        AgentDesktopNode? focused = Flatten(root).FirstOrDefault(n =>
            n.States.Any(s => s.Equals("focused", StringComparison.OrdinalIgnoreCase)));
        if (focused is null)
        {
            return null;
        }

        bool isPassword = focused.States.Any(s => s.Equals("secure", StringComparison.OrdinalIgnoreCase));
        string? valuePreview = null;
        if (!isPassword && !string.IsNullOrWhiteSpace(focused.Value))
        {
            string value = focused.Value.Trim();
            valuePreview = value.Length > 64 ? value[..64] : value;
        }

        return new RawFocusedControlProbe(
            AutomationId: focused.NativeId ?? string.Empty,
            Name: focused.Name ?? string.Empty,
            ControlType: MapRole(focused.Role) ?? focused.Role,
            ClassName: string.Empty,
            IsPassword: isPassword,
            HelpText: null,
            ValuePreview: valuePreview);
    }

    /// <summary>
    /// Testo visibile dall'albero: documento/editor prima, poi campi e testi.
    /// I nodi secure/password non contribuiscono mai.
    /// </summary>
    public static string? ExtractVisibleText(AgentDesktopNode? root, int maxChars)
    {
        var candidates = new List<(int Priority, string Text)>();
        foreach (AgentDesktopNode node in Flatten(root))
        {
            if (node.States.Any(s => s.Equals("secure", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string role = node.Role.ToLowerInvariant();
            int priority = role switch
            {
                "document" => 0,
                "textfield" or "textarea" or "textbox" or "searchfield" => 1,
                "text" or "statictext" or "headeritem" or "cell" => 2,
                _ => -1
            };
            if (priority < 0)
            {
                continue;
            }

            string text = (!string.IsNullOrWhiteSpace(node.Value) ? node.Value : node.Name ?? string.Empty).Trim();
            if (text.Length < 2)
            {
                continue;
            }

            candidates.Add((priority, text));
        }

        return JoinUnique(candidates.OrderBy(c => c.Priority).Select(c => c.Text), maxChars);
    }

    public static string? JoinUnique(IEnumerable<string> texts, int maxChars)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (string raw in texts)
        {
            string text = (raw ?? string.Empty).Trim();
            if (text.Length == 0 || !seen.Add(text))
            {
                continue;
            }

            // Un testo gia' contenuto in uno piu' lungo (editor + righe) non si ripete.
            if (sb.Length > 0 && sb.ToString().Contains(text, StringComparison.Ordinal))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            int remaining = maxChars - sb.Length;
            if (remaining <= 0)
            {
                break;
            }

            sb.Append(text.Length <= remaining ? text : text[..remaining]);
            if (sb.Length >= maxChars)
            {
                break;
            }
        }

        return sb.Length > 0 ? sb.ToString().Trim() : null;
    }

    /// <summary>Ref da approfondire: regioni tagliate dallo skeleton o editor/documento.</summary>
    public static IReadOnlyList<string> FindDrillDownRefs(AgentDesktopNode? root, int maxRefs = 3)
    {
        var refs = new List<string>();
        foreach (AgentDesktopNode node in Flatten(root)
                     .OrderByDescending(n => DrillScore(n)))
        {
            if (refs.Count >= maxRefs)
            {
                break;
            }

            if (DrillScore(node) <= 0 || string.IsNullOrWhiteSpace(node.RefId))
            {
                continue;
            }

            if (!refs.Contains(node.RefId))
            {
                refs.Add(node.RefId);
            }
        }

        return refs;
    }

    /// <summary>Ref il cui testo vale una get --property text/value (editor/documento/campo).</summary>
    public static IReadOnlyList<string> FindTextRefs(AgentDesktopNode? root, int maxRefs = 4)
    {
        var refs = new List<string>();
        foreach (AgentDesktopNode node in Flatten(root)
                     .OrderBy(n => n.Role.ToLowerInvariant() switch
                     {
                         "document" => 0,
                         "textfield" or "textarea" or "textbox" => 1,
                         _ => 2
                     }))
        {
            if (refs.Count >= maxRefs)
            {
                break;
            }

            string role = node.Role.ToLowerInvariant();
            if (role is not ("document" or "textfield" or "textarea" or "textbox") ||
                string.IsNullOrWhiteSpace(node.RefId) ||
                node.States.Any(s => s.Equals("secure", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!refs.Contains(node.RefId))
            {
                refs.Add(node.RefId);
            }
        }

        return refs;
    }

    /// <summary>
    /// Albero scarso/incompleto: tipico Electron/VS Code a freddo, prima che
    /// il renderer costruisca l'albero di accessibilita' (assestamento 10-25 s).
    /// </summary>
    public static bool IsSparse(AgentDesktopSnapshot snapshot, string? visibleText) =>
        !snapshot.IsSuccess ||
        !snapshot.Complete ||
        snapshot.RefCount < 5 ||
        string.IsNullOrWhiteSpace(visibleText) ||
        visibleText.Trim().Length < 40;

    public static bool LooksLikeElectronApp(string? app)
    {
        string a = (app ?? string.Empty).ToLowerInvariant();
        return a.Contains("code") || a.Contains("slack") || a.Contains("discord") ||
               a.Contains("teams") || a.Contains("chrome") || a.Contains("edge") ||
               a.Contains("electron") || a.Contains("notion") || a.Contains("spotify");
    }

    private static int DrillScore(AgentDesktopNode node)
    {
        int score = 0;
        if (node.SubtreeTruncated || node.ChildrenCount is > 0)
        {
            score += 10;
        }

        string role = node.Role.ToLowerInvariant();
        if (role is "document" or "textfield" or "textarea")
        {
            score += 8;
        }

        string name = (node.Name ?? string.Empty).ToLowerInvariant();
        if (name.Contains("editor") || name.Contains("document"))
        {
            score += 6;
        }

        return score;
    }

    private static string? MapRole(string role) => role.Trim().ToLowerInvariant() switch
    {
        "button" or "menubutton" or "incrementor" => "Button",
        "link" => "Hyperlink",
        "tab" => "TabItem",
        "menuitem" => "MenuItem",
        "combobox" or "listbox" => "ComboBox",
        "checkbox" or "switch" => "CheckBox",
        "radiobutton" => "RadioButton",
        "treeitem" or "listitem" or "option" or "cell" => "ListItem",
        "textfield" or "textarea" or "textbox" or "searchfield" => "Edit",
        "document" => "Document",
        "text" or "statictext" => "Text",
        "toolbar" => "ToolBar",
        "headeritem" => "HeaderItem",
        _ => null
    };

    private static AgentDesktopSnapshot Failure(string code, string message) =>
        new(false, null, null, false, 0, null, null, null, code, message);

    private static AgentDesktopNode? ParseNode(JsonElement element, int depth)
    {
        if (element.ValueKind != JsonValueKind.Object || depth > 64)
        {
            return null;
        }

        var children = new List<AgentDesktopNode>();
        if (element.TryGetProperty("children", out JsonElement childrenEl) &&
            childrenEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in childrenEl.EnumerateArray())
            {
                AgentDesktopNode? parsed = ParseNode(child, depth + 1);
                if (parsed is not null)
                {
                    children.Add(parsed);
                }
            }
        }

        var states = new List<string>();
        if (element.TryGetProperty("states", out JsonElement statesEl) &&
            statesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement state in statesEl.EnumerateArray())
            {
                if (state.ValueKind == JsonValueKind.String &&
                    state.GetString() is { Length: > 0 } value)
                {
                    states.Add(value);
                }
            }
        }

        string? nativeId = GetString(element, "native_id");
        if (nativeId is null &&
            element.TryGetProperty("native_id", out JsonElement nativeEl) &&
            nativeEl.ValueKind == JsonValueKind.Object)
        {
            nativeId = GetString(nativeEl, "value");
        }

        return new AgentDesktopNode(
            Role: GetString(element, "role") ?? "unknown",
            Name: GetString(element, "name"),
            Value: GetString(element, "value"),
            RefId: GetString(element, "ref_id") ?? GetString(element, "ref"),
            NativeId: nativeId,
            States: states,
            Children: children,
            ChildrenCount: GetInt(element, "children_count"),
            SubtreeTruncated: GetBool(element, "subtree_truncated"),
            Depth: depth);
    }

    private static (string? Code, string? Message) ParseError(JsonElement root)
    {
        if (root.TryGetProperty("error", out JsonElement error) &&
            error.ValueKind == JsonValueKind.Object)
        {
            return (GetString(error, "code"), GetString(error, "message"));
        }

        return (null, null);
    }

    private static string? GetString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out JsonElement value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool GetBool(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out JsonElement value) &&
        value.ValueKind == JsonValueKind.True;

    private static int? GetInt(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out JsonElement value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out int parsed)
            ? parsed
            : null;

    private static long? GetLong(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object &&
        element.TryGetProperty(property, out JsonElement value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt64(out long parsed)
            ? parsed
            : null;
}

/// <summary>agent-desktop incluso non disponibile/bloccato: errore dichiarato, nessun ripiego.</summary>
public sealed class AgentDesktopUnavailableException(string message) : Exception(message);
