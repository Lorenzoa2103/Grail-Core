using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Windows.Automation;
using Grail.Core.UiAutomation;
using Grail.Core.Vision;

namespace Grail.Tools.Vision;

/// <summary>
/// Read-only Windows foreground screen probe using native UI Automation and Win32 APIs.
/// Zero external NuGet packages, zero shell execution, zero disk writes.
/// Collects visible text strictly on demand and skips password controls at the source.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCopilotScreenProbe(
    IUiAutomationBackend backend,
    int? currentProcessId = null) : ICopilotScreenProbe
{
    private const int MaxVisibleTextChars = 1800;
    private const int MaxVisibleTextNodes = 60;

    private readonly IUiAutomationBackend _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    private readonly int _currentProcessId = currentProcessId ?? Environment.ProcessId;

    public RawForegroundScreenSample? ProbeForeground(
        int maxControls,
        bool includeVisibleText,
        long? fallbackWindowHandle = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        nint hwnd = GetForegroundWindow();
        if (hwnd == 0 && fallbackWindowHandle is not > 0)
        {
            return null;
        }

        long targetHandle = hwnd != 0 ? hwnd.ToInt64() : fallbackWindowHandle!.Value;
        UiWindowInfo? info = _backend.GetWindowInfo(targetHandle);
        if (info is null)
        {
            return null;
        }

        if (info.ProcessId == _currentProcessId)
        {
            // Widget chat = finestra nascosta per gli Occhi: Grail in primo piano non deve
            // nascondere l'app sotto. Prima l'ultima finestra esterna nota, altrimenti la
            // prima finestra esterna visibile nell'ordine Z di Windows.
            UiWindowInfo? fallbackInfo = fallbackWindowHandle is > 0
                ? _backend.GetWindowInfo(fallbackWindowHandle.Value)
                : null;
            fallbackInfo ??= SelectExternalWindow(_backend.ListWindows(null, null, 24), _currentProcessId);
            if (fallbackInfo is not null && fallbackInfo.ProcessId != _currentProcessId)
            {
                info = fallbackInfo;
                targetHandle = fallbackInfo.WindowHandle;
            }
        }

        long idleMs = GetIdleTimeMs();

        // When Grail itself is foreground without a fallback external window, skip UI tree inspection completely.
        if (info.ProcessId == _currentProcessId)
        {
            return new RawForegroundScreenSample(
                WindowHandle: info.WindowHandle,
                ProcessId: info.ProcessId,
                ProcessName: info.ProcessName,
                RawTitle: info.Title,
                WindowClassName: info.ClassName,
                IsMinimized: info.IsMinimized,
                Controls: [],
                FocusedControl: null,
                IdleTimeMs: idleMs,
                VisibleTextOnDemand: null);
        }

        RawFocusedControlProbe? focused = TryReadFocusedControl();
        int treeNodeLimit = Math.Clamp(maxControls * 2, 20, 60);
        UiBackendTreeSnapshot tree = _backend.InspectWindowTree(targetHandle, maxDepth: 3, maxNodes: treeNodeLimit);

        string? visibleText = null;
        if (includeVisibleText && !(focused?.IsPassword ?? false))
        {
            visibleText = TryCollectVisibleTextOnDemand(targetHandle, cancellationToken);
        }

        return new RawForegroundScreenSample(
            WindowHandle: info.WindowHandle,
            ProcessId: info.ProcessId,
            ProcessName: info.ProcessName,
            RawTitle: info.Title,
            WindowClassName: info.ClassName,
            IsMinimized: info.IsMinimized,
            Controls: tree.Controls,
            FocusedControl: focused,
            IdleTimeMs: idleMs,
            VisibleTextOnDemand: visibleText);
    }

    public static UiWindowInfo? SelectExternalWindow(
        IReadOnlyList<UiWindowInfo> windows,
        int currentProcessId) =>
        windows.FirstOrDefault(w =>
            w.ProcessId != currentProcessId &&
            w.IsVisible &&
            !w.IsMinimized &&
            w.Bounds.Width > 0 &&
            w.Bounds.Height > 0);

    private static RawFocusedControlProbe? TryReadFocusedControl()
    {
        try
        {
            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is null)
            {
                return null;
            }

            bool isPassword = SafeGetBool(focused, AutomationElement.IsPasswordProperty);
            string automationId = SafeGetString(focused, AutomationElement.AutomationIdProperty);
            string name = SafeGetString(focused, AutomationElement.NameProperty);
            string className = SafeGetString(focused, AutomationElement.ClassNameProperty);
            string helpText = SafeGetString(focused, AutomationElement.HelpTextProperty);
            string controlType = GetControlTypeName(focused);

            string? valuePreview = null;
            if (!isPassword &&
                string.Equals(controlType, "Edit", StringComparison.OrdinalIgnoreCase) &&
                focused.TryGetCurrentPattern(ValuePattern.Pattern, out object? valObj) &&
                valObj is ValuePattern vp)
            {
                try
                {
                    string rawVal = vp.Current.Value ?? string.Empty;
                    if (!string.IsNullOrEmpty(rawVal))
                    {
                        valuePreview = rawVal.Length > 64 ? rawVal[..64] : rawVal;
                    }
                }
                catch
                {
                    valuePreview = null;
                }
            }

            return new RawFocusedControlProbe(
                AutomationId: automationId,
                Name: name,
                ControlType: controlType,
                ClassName: className,
                IsPassword: isPassword,
                HelpText: string.IsNullOrWhiteSpace(helpText) ? null : helpText,
                ValuePreview: valuePreview);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryCollectVisibleTextOnDemand(long windowHandle, CancellationToken cancellationToken)
    {
        try
        {
            var hwnd = new IntPtr(windowHandle);
            if (hwnd == IntPtr.Zero)
            {
                return null;
            }

            AutomationElement root = AutomationElement.FromHandle(hwnd);
            var sb = new StringBuilder();
            int collected = 0;
            CollectTextRecursive(root, depth: 0, maxDepth: 4, sb, ref collected, cancellationToken);
            return sb.Length > 0 ? sb.ToString().Trim() : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static void CollectTextRecursive(
        AutomationElement element,
        int depth,
        int maxDepth,
        StringBuilder sb,
        ref int collected,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > maxDepth || collected >= MaxVisibleTextNodes || sb.Length >= MaxVisibleTextChars)
        {
            return;
        }

        AutomationElement? child = SafeGetFirstChild(element);
        while (child is not null && collected < MaxVisibleTextNodes && sb.Length < MaxVisibleTextChars)
        {
            ct.ThrowIfCancellationRequested();
            if (!SafeGetBool(child, AutomationElement.IsOffscreenProperty) &&
                !SafeGetBool(child, AutomationElement.IsPasswordProperty))
            {
                string controlType = GetControlTypeName(child);
                if (string.Equals(controlType, "Text", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(controlType, "HeaderItem", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(controlType, "Document", StringComparison.OrdinalIgnoreCase))
                {
                    string text = SafeGetString(child, AutomationElement.NameProperty).Trim();
                    if (string.Equals(controlType, "Document", StringComparison.OrdinalIgnoreCase) &&
                        child.TryGetCurrentPattern(TextPattern.Pattern, out object? textObj) &&
                        textObj is TextPattern tp)
                    {
                        try
                        {
                            string docText = tp.DocumentRange.GetText(MaxVisibleTextChars);
                            if (!string.IsNullOrWhiteSpace(docText))
                            {
                                text = docText.Trim();
                            }
                        }
                        catch
                        {
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        if (sb.Length > 0)
                        {
                            sb.AppendLine();
                        }

                        int remaining = MaxVisibleTextChars - sb.Length;
                        sb.Append(text.Length <= remaining ? text : text[..remaining]);
                        collected++;
                    }
                }
            }

            if (depth + 1 < maxDepth)
            {
                CollectTextRecursive(child, depth + 1, maxDepth, sb, ref collected, ct);
            }

            child = SafeGetNextSibling(child);
        }
    }

    private static AutomationElement? SafeGetFirstChild(AutomationElement element)
    {
        try { return TreeWalker.ControlViewWalker.GetFirstChild(element); }
        catch { return null; }
    }

    private static AutomationElement? SafeGetNextSibling(AutomationElement element)
    {
        try { return TreeWalker.ControlViewWalker.GetNextSibling(element); }
        catch { return null; }
    }

    private static string SafeGetString(AutomationElement element, AutomationProperty prop)
    {
        try { return element.GetCurrentPropertyValue(prop, ignoreDefaultValue: false) as string ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static bool SafeGetBool(AutomationElement element, AutomationProperty prop)
    {
        try { return element.GetCurrentPropertyValue(prop, ignoreDefaultValue: false) is bool b && b; }
        catch { return false; }
    }

    private static string GetControlTypeName(AutomationElement element)
    {
        try
        {
            if (element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty, ignoreDefaultValue: false) is ControlType ct)
            {
                string prog = ct.ProgrammaticName ?? string.Empty;
                return prog.StartsWith("ControlType.", StringComparison.Ordinal)
                    ? prog["ControlType.".Length..]
                    : prog;
            }
        }
        catch
        {
        }

        return "Unknown";
    }

    private static long GetIdleTimeMs()
    {
        try
        {
            var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (!GetLastInputInfo(ref info))
            {
                return 0;
            }

            uint nowTick = unchecked((uint)Environment.TickCount);
            uint elapsed = unchecked(nowTick - info.dwTime);
            return elapsed;
        }
        catch
        {
            return 0;
        }
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo plii);
}

