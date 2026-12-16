using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GeminiForWindows.Core.UiAutomation;

namespace GeminiForWindows.Tools.UiAutomation;

/// <summary>
/// Native Windows UI Automation (System.Windows.Automation) + Win32 GDI/SendInput fallback backend.
/// Zero external NuGet packages required.
/// </summary>
public sealed class WindowsUiAutomationBackend : IUiAutomationBackend
{
    private const int DefaultSearchMaxDepth = 6;
    private const int DefaultSearchMaxNodes = 300;

    public IReadOnlyList<UiWindowInfo> ListWindows(string? titleFilter, string? processFilter, int maxWindows)
    {
        var results = new List<UiWindowInfo>();
        int limit = Math.Max(1, maxWindows);

        NativeUiWin32.EnumWindows((hwnd, _) =>
        {
            if (results.Count >= limit)
            {
                return false;
            }

            if (!NativeUiWin32.IsWindowVisible(hwnd))
            {
                return true;
            }

            UiWindowInfo? info = TryReadWindowInfo(hwnd);
            if (info is null || string.IsNullOrWhiteSpace(info.Title))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(titleFilter) &&
                !info.Title.Contains(titleFilter, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(processFilter) &&
                !info.ProcessName.Contains(processFilter, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            results.Add(info);
            return true;
        }, IntPtr.Zero);

        return results;
    }

    public UiWindowInfo? GetWindowInfo(long windowHandle)
    {
        var hwnd = new IntPtr(windowHandle);
        if (hwnd == IntPtr.Zero || !NativeUiWin32.IsWindow(hwnd))
        {
            return null;
        }

        return TryReadWindowInfo(hwnd);
    }

    public UiBackendTreeSnapshot InspectWindowTree(long windowHandle, int maxDepth, int maxNodes)
    {
        UiWindowInfo? windowInfo = GetWindowInfo(windowHandle);
        if (windowInfo is null)
        {
            return new UiBackendTreeSnapshot(null, [], false);
        }

        AutomationElement root = AutomationElement.FromHandle(new IntPtr(windowHandle));
        var nodes = new List<UiControlNode>();
        bool truncated = false;

        Traverse(root, depth: 0, maxDepth, maxNodes, nodes, ref truncated);
        return new UiBackendTreeSnapshot(windowInfo, nodes, truncated);
    }

    public UiBackendActionResult ClickControl(long windowHandle, UiControlSelector selector)
    {
        AutomationElement? root = TryGetRoot(windowHandle);
        if (root is null)
        {
            return new UiBackendActionResult(false, UiAutomationOutcome.BlockedWindowNotFound, null,
                "Finestra di destinazione non disponibile.");
        }

        List<AutomationElement> matches = FindMatchingElements(root, selector, DefaultSearchMaxDepth, DefaultSearchMaxNodes);
        if (!TrySelectUnique(matches, selector, out AutomationElement? target, out UiBackendActionResult? selectionError))
        {
            return selectionError!;
        }

        string controlType = GetControlTypeName(target!);
        if (!SafeGetBool(target!, AutomationElement.IsEnabledProperty, defaultValue: false))
        {
            return new UiBackendActionResult(false, UiAutomationOutcome.FailedBackendError, controlType,
                "Il controllo selezionato è disabilitato.");
        }

        if (target!.TryGetCurrentPattern(InvokePattern.Pattern, out object? invokeObj) && invokeObj is InvokePattern invoke)
        {
            invoke.Invoke();
            return new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, controlType,
                $"Controllo '{controlType}' attivato tramite InvokePattern.");
        }

        if (target.TryGetCurrentPattern(TogglePattern.Pattern, out object? toggleObj) && toggleObj is TogglePattern toggle)
        {
            toggle.Toggle();
            return new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, controlType,
                $"Controllo '{controlType}' commutato tramite TogglePattern.");
        }

        if (target.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object? selectObj) && selectObj is SelectionItemPattern select)
        {
            select.Select();
            return new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, controlType,
                $"Controllo '{controlType}' selezionato tramite SelectionItemPattern.");
        }

        return new UiBackendActionResult(false, UiAutomationOutcome.FailedBackendError, controlType,
            $"Il controllo '{controlType}' non supporta Invoke/Toggle/SelectionItem (nessun click cieco eseguito).");
    }

    public UiBackendActionResult SetControlText(long windowHandle, UiControlSelector selector, string text)
    {
        AutomationElement? root = TryGetRoot(windowHandle);
        if (root is null)
        {
            return new UiBackendActionResult(false, UiAutomationOutcome.BlockedWindowNotFound, null,
                "Finestra di destinazione non disponibile.");
        }

        List<AutomationElement> matches = FindMatchingElements(root, selector, DefaultSearchMaxDepth, DefaultSearchMaxNodes);
        if (!TrySelectUnique(matches, selector, out AutomationElement? target, out UiBackendActionResult? selectionError))
        {
            return selectionError!;
        }

        string controlType = GetControlTypeName(target!);
        if (SafeGetBool(target!, AutomationElement.IsPasswordProperty, defaultValue: false))
        {
            return new UiBackendActionResult(false, UiAutomationOutcome.BlockedPasswordControl, controlType,
                "Inserimento testo bloccato: il controllo è un campo password.");
        }

        if (!SafeGetBool(target!, AutomationElement.IsEnabledProperty, defaultValue: false))
        {
            return new UiBackendActionResult(false, UiAutomationOutcome.FailedBackendError, controlType,
                "Il controllo selezionato è disabilitato.");
        }

        if (target!.TryGetCurrentPattern(ValuePattern.Pattern, out object? valueObj) && valueObj is ValuePattern valuePattern)
        {
            if (valuePattern.Current.IsReadOnly)
            {
                return new UiBackendActionResult(false, UiAutomationOutcome.FailedBackendError, controlType,
                    "Il controllo è di sola lettura.");
            }

            valuePattern.SetValue(text);
            return new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, controlType,
                $"Testo impostato sul controllo '{controlType}' tramite ValuePattern.");
        }

        return new UiBackendActionResult(false, UiAutomationOutcome.FailedBackendError, controlType,
            $"Il controllo '{controlType}' non supporta ValuePattern (nessun invio tastiera cieco eseguito).");
    }

    public UiBackendScreenshotData CaptureScreenshot(long? windowHandle, int maxWidth, int maxHeight)
    {
        int srcX;
        int srcY;
        int srcW;
        int srcH;
        string? processName = null;
        IntPtr targetHwnd = IntPtr.Zero;

        if (windowHandle.HasValue)
        {
            UiWindowInfo? info = GetWindowInfo(windowHandle.Value);
            if (info is null)
            {
                return new UiBackendScreenshotData(false, UiAutomationOutcome.BlockedWindowNotFound, null, 0, 0, null,
                    "Finestra richiesta non trovata.");
            }

            if (info.Bounds.Width <= 0 || info.Bounds.Height <= 0)
            {
                return new UiBackendScreenshotData(false, UiAutomationOutcome.FailedBackendError, null, 0, 0, info.ProcessName,
                    "La finestra è ridotta a icona o ha dimensioni nulle.");
            }

            targetHwnd = new IntPtr(windowHandle.Value);
            srcX = info.Bounds.Left;
            srcY = info.Bounds.Top;
            srcW = info.Bounds.Width;
            srcH = info.Bounds.Height;
            processName = info.ProcessName;
        }
        else
        {
            srcX = 0;
            srcY = 0;
            srcW = NativeUiWin32.GetSystemMetrics(NativeUiWin32.SM_CXSCREEN);
            srcH = NativeUiWin32.GetSystemMetrics(NativeUiWin32.SM_CYSCREEN);
            processName = "desktop";
        }

        if (srcW <= 0 || srcH <= 0)
        {
            return new UiBackendScreenshotData(false, UiAutomationOutcome.FailedBackendError, null, 0, 0, processName,
                "Area di cattura non valida.");
        }

        IntPtr screenDc = NativeUiWin32.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
        {
            return new UiBackendScreenshotData(false, UiAutomationOutcome.FailedBackendError, null, 0, 0, processName,
                "Impossibile accedere al contesto grafico.");
        }

        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldObj = IntPtr.Zero;

        try
        {
            memDc = NativeUiWin32.CreateCompatibleDC(screenDc);
            hBitmap = NativeUiWin32.CreateCompatibleBitmap(screenDc, srcW, srcH);
            oldObj = NativeUiWin32.SelectObject(memDc, hBitmap);

            bool captured = false;
            if (targetHwnd != IntPtr.Zero)
            {
                captured = NativeUiWin32.PrintWindow(targetHwnd, memDc, NativeUiWin32.PW_RENDERFULLCONTENT);
            }

            if (!captured)
            {
                captured = NativeUiWin32.BitBlt(memDc, 0, 0, srcW, srcH, screenDc, srcX, srcY, NativeUiWin32.SRCCOPY);
            }

            if (!captured)
            {
                return new UiBackendScreenshotData(false, UiAutomationOutcome.FailedBackendError, null, 0, 0, processName,
                    "Cattura bitmap fallita.");
            }

            BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(
                hBitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());

            BitmapSource finalImage = source;
            if (source.PixelWidth > maxWidth || source.PixelHeight > maxHeight)
            {
                double scale = Math.Min((double)maxWidth / source.PixelWidth, (double)maxHeight / source.PixelHeight);
                finalImage = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            }

            finalImage.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(finalImage));

            using var ms = new MemoryStream();
            encoder.Save(ms);
            return new UiBackendScreenshotData(
                IsSuccess: true,
                Outcome: UiAutomationOutcome.Succeeded,
                PngBytes: ms.ToArray(),
                Width: finalImage.PixelWidth,
                Height: finalImage.PixelHeight,
                TargetProcessName: processName,
                Message: "OK");
        }
        finally
        {
            if (memDc != IntPtr.Zero && oldObj != IntPtr.Zero)
            {
                NativeUiWin32.SelectObject(memDc, oldObj);
            }

            if (hBitmap != IntPtr.Zero)
            {
                NativeUiWin32.DeleteObject(hBitmap);
            }

            if (memDc != IntPtr.Zero)
            {
                NativeUiWin32.DeleteDC(memDc);
            }

            NativeUiWin32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public UiBackendActionResult ExecuteFallbackAction(
        long windowHandle,
        UiFallbackActionKind action,
        int? x,
        int? y,
        string? text)
    {
        UiWindowInfo? info = GetWindowInfo(windowHandle);
        if (info is null)
        {
            return new UiBackendActionResult(false, UiAutomationOutcome.BlockedWindowNotFound, null,
                "Finestra di destinazione non trovata.");
        }

        var hwnd = new IntPtr(windowHandle);
        if (info.IsMinimized)
        {
            NativeUiWin32.ShowWindow(hwnd, NativeUiWin32.SW_RESTORE);
        }

        NativeUiWin32.SetForegroundWindow(hwnd);

        if (action == UiFallbackActionKind.ClickAt)
        {
            if (info.Bounds.Width <= 0 || info.Bounds.Height <= 0)
            {
                return new UiBackendActionResult(false, UiAutomationOutcome.FailedBackendError, null,
                    "Dimensioni finestra non valide per click_at.");
            }

            int relX = x!.Value;
            int relY = y!.Value;
            if (relX < 0 || relX >= info.Bounds.Width || relY < 0 || relY >= info.Bounds.Height)
            {
                return new UiBackendActionResult(false, UiAutomationOutcome.BlockedInvalidParameters, null,
                    $"Coordinate ({relX}, {relY}) fuori dai limiti della finestra ({info.Bounds.Width}x{info.Bounds.Height}).");
            }

            int screenX = info.Bounds.Left + relX;
            int screenY = info.Bounds.Top + relY;
            NativeUiWin32.SetCursorPos(screenX, screenY);

            var inputs = new NativeUiWin32.INPUT[2];
            inputs[0] = new NativeUiWin32.INPUT
            {
                type = NativeUiWin32.INPUT_MOUSE,
                U = new NativeUiWin32.InputUnion
                {
                    mi = new NativeUiWin32.MOUSEINPUT { dwFlags = NativeUiWin32.MOUSEEVENTF_LEFTDOWN }
                }
            };
            inputs[1] = new NativeUiWin32.INPUT
            {
                type = NativeUiWin32.INPUT_MOUSE,
                U = new NativeUiWin32.InputUnion
                {
                    mi = new NativeUiWin32.MOUSEINPUT { dwFlags = NativeUiWin32.MOUSEEVENTF_LEFTUP }
                }
            };

            uint sent = NativeUiWin32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<NativeUiWin32.INPUT>());
            return sent == inputs.Length
                ? new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, "FallbackCoordinates",
                    $"Click fallback eseguito alle coordinate relative ({relX}, {relY}).")
                : new UiBackendActionResult(false, UiAutomationOutcome.FailedBackendError, "FallbackCoordinates",
                    "SendInput non ha completato il click fallback.");
        }

        if (action == UiFallbackActionKind.TypeText && !string.IsNullOrEmpty(text))
        {
            var inputs = new List<NativeUiWin32.INPUT>(text.Length * 2);
            foreach (char ch in text)
            {
                inputs.Add(new NativeUiWin32.INPUT
                {
                    type = NativeUiWin32.INPUT_KEYBOARD,
                    U = new NativeUiWin32.InputUnion
                    {
                        ki = new NativeUiWin32.KEYBDINPUT
                        {
                            wScan = ch,
                            dwFlags = NativeUiWin32.KEYEVENTF_UNICODE
                        }
                    }
                });
                inputs.Add(new NativeUiWin32.INPUT
                {
                    type = NativeUiWin32.INPUT_KEYBOARD,
                    U = new NativeUiWin32.InputUnion
                    {
                        ki = new NativeUiWin32.KEYBDINPUT
                        {
                            wScan = ch,
                            dwFlags = NativeUiWin32.KEYEVENTF_UNICODE | NativeUiWin32.KEYEVENTF_KEYUP
                        }
                    }
                });
            }

            NativeUiWin32.INPUT[] arr = inputs.ToArray();
            uint sent = NativeUiWin32.SendInput((uint)arr.Length, arr, Marshal.SizeOf<NativeUiWin32.INPUT>());
            return sent == arr.Length
                ? new UiBackendActionResult(true, UiAutomationOutcome.Succeeded, "FallbackKeyboard",
                    $"Inseriti {text.Length} caratteri via fallback Computer Use.")
                : new UiBackendActionResult(false, UiAutomationOutcome.FailedBackendError, "FallbackKeyboard",
                    "SendInput non ha completato la digitazione fallback.");
        }

        return new UiBackendActionResult(false, UiAutomationOutcome.BlockedInvalidParameters, null,
            "Azione fallback non supportata.");
    }

    private static AutomationElement? TryGetRoot(long windowHandle)
    {
        var hwnd = new IntPtr(windowHandle);
        if (hwnd == IntPtr.Zero || !NativeUiWin32.IsWindow(hwnd))
        {
            return null;
        }

        try
        {
            return AutomationElement.FromHandle(hwnd);
        }
        catch
        {
            return null;
        }
    }

    private static void Traverse(
        AutomationElement element,
        int depth,
        int maxDepth,
        int maxNodes,
        List<UiControlNode> nodes,
        ref bool truncated)
    {
        if (depth > maxDepth)
        {
            truncated = true;
            return;
        }

        int childIndex = 0;
        AutomationElement? child = SafeGetFirstChild(element);
        while (child is not null)
        {
            if (nodes.Count >= maxNodes)
            {
                truncated = true;
                return;
            }

            UiControlNode? node = TryReadControlNode(child, depth + 1, childIndex);
            if (node is not null)
            {
                nodes.Add(node);
            }

            if (depth + 1 < maxDepth)
            {
                Traverse(child, depth + 1, maxDepth, maxNodes, nodes, ref truncated);
                if (nodes.Count >= maxNodes)
                {
                    truncated = true;
                    return;
                }
            }
            else if (SafeGetFirstChild(child) is not null)
            {
                truncated = true;
            }

            childIndex++;
            child = SafeGetNextSibling(child);
        }
    }

    private static List<AutomationElement> FindMatchingElements(
        AutomationElement root,
        UiControlSelector selector,
        int maxDepth,
        int maxNodes)
    {
        var matches = new List<AutomationElement>();
        int visited = 0;
        SearchRecursive(root, selector, depth: 0, maxDepth, maxNodes, ref visited, matches);
        return matches;
    }

    private static void SearchRecursive(
        AutomationElement element,
        UiControlSelector selector,
        int depth,
        int maxDepth,
        int maxNodes,
        ref int visited,
        List<AutomationElement> matches)
    {
        if (depth > maxDepth || visited >= maxNodes)
        {
            return;
        }

        AutomationElement? child = SafeGetFirstChild(element);
        while (child is not null && visited < maxNodes)
        {
            visited++;
            if (MatchesSelector(child, selector))
            {
                matches.Add(child);
            }

            if (depth + 1 < maxDepth)
            {
                SearchRecursive(child, selector, depth + 1, maxDepth, maxNodes, ref visited, matches);
            }

            child = SafeGetNextSibling(child);
        }
    }

    private static bool MatchesSelector(AutomationElement element, UiControlSelector selector)
    {
        try
        {
            if (!string.IsNullOrEmpty(selector.AutomationId))
            {
                string actualId = SafeGetString(element, AutomationElement.AutomationIdProperty);
                if (!string.Equals(actualId, selector.AutomationId, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(selector.ControlType))
            {
                string actualType = GetControlTypeName(element);
                if (!string.Equals(actualType, selector.ControlType, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(selector.Name))
            {
                string actualName = SafeGetString(element, AutomationElement.NameProperty);
                if (!string.Equals(actualName, selector.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            if (!string.IsNullOrEmpty(selector.ClassName))
            {
                string actualClass = SafeGetString(element, AutomationElement.ClassNameProperty);
                if (!string.Equals(actualClass, selector.ClassName, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
    }

    private static bool TrySelectUnique(
        List<AutomationElement> matches,
        UiControlSelector selector,
        out AutomationElement? target,
        out UiBackendActionResult? error)
    {
        target = null;
        error = null;

        if (matches.Count == 0)
        {
            error = new UiBackendActionResult(false, UiAutomationOutcome.BlockedControlNotFound, selector.ControlType,
                "Nessun controllo trovato con il selettore specificato.");
            return false;
        }

        if (matches.Count > 1)
        {
            if (selector.MatchIndex is not int idx)
            {
                error = new UiBackendActionResult(false, UiAutomationOutcome.BlockedAmbiguousControl, selector.ControlType,
                    $"Selettore ambiguo: trovati {matches.Count} controlli corrispondenti. Specifica automation_id univoco, class_name o match_index.");
                return false;
            }

            if (idx < 0 || idx >= matches.Count)
            {
                error = new UiBackendActionResult(false, UiAutomationOutcome.BlockedControlNotFound, selector.ControlType,
                    $"match_index {idx} fuori intervallo (trovati {matches.Count} controlli).");
                return false;
            }

            target = matches[idx];
            return true;
        }

        if (selector.MatchIndex is int singleIdx && singleIdx != 0)
        {
            error = new UiBackendActionResult(false, UiAutomationOutcome.BlockedControlNotFound, selector.ControlType,
                $"match_index {singleIdx} fuori intervallo (trovato 1 controllo).");
            return false;
        }

        target = matches[0];
        return true;
    }

    private static UiControlNode? TryReadControlNode(AutomationElement element, int depth, int indexInParent)
    {
        try
        {
            bool isPassword = SafeGetBool(element, AutomationElement.IsPasswordProperty, defaultValue: false);
            var patterns = new List<string>(4);
            string? valuePreview = null;

            if (element.TryGetCurrentPattern(InvokePattern.Pattern, out _))
            {
                patterns.Add("Invoke");
            }

            if (element.TryGetCurrentPattern(TogglePattern.Pattern, out _))
            {
                patterns.Add("Toggle");
            }

            if (element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out _))
            {
                patterns.Add("SelectionItem");
            }

            if (element.TryGetCurrentPattern(ValuePattern.Pattern, out object? valObj) && valObj is ValuePattern vp)
            {
                patterns.Add("Value");
                if (!isPassword)
                {
                    try
                    {
                        valuePreview = vp.Current.Value;
                    }
                    catch
                    {
                        valuePreview = null;
                    }
                }
            }

            return new UiControlNode(
                AutomationId: SafeGetString(element, AutomationElement.AutomationIdProperty),
                Name: SafeGetString(element, AutomationElement.NameProperty),
                ControlType: GetControlTypeName(element),
                ClassName: SafeGetString(element, AutomationElement.ClassNameProperty),
                IsEnabled: SafeGetBool(element, AutomationElement.IsEnabledProperty, defaultValue: false),
                IsOffscreen: SafeGetBool(element, AutomationElement.IsOffscreenProperty, defaultValue: false),
                IsPassword: isPassword,
                SupportedPatterns: patterns,
                ValuePreview: isPassword ? UiAutomationService.PasswordPlaceholder : valuePreview,
                Depth: depth,
                IndexInParent: indexInParent);
        }
        catch (ElementNotAvailableException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static AutomationElement? SafeGetFirstChild(AutomationElement element)
    {
        try
        {
            return TreeWalker.ControlViewWalker.GetFirstChild(element);
        }
        catch
        {
            return null;
        }
    }

    private static AutomationElement? SafeGetNextSibling(AutomationElement element)
    {
        try
        {
            return TreeWalker.ControlViewWalker.GetNextSibling(element);
        }
        catch
        {
            return null;
        }
    }

    private static string SafeGetString(AutomationElement element, AutomationProperty property)
    {
        try
        {
            return element.GetCurrentPropertyValue(property, ignoreDefaultValue: false) as string ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool SafeGetBool(AutomationElement element, AutomationProperty property, bool defaultValue)
    {
        try
        {
            return element.GetCurrentPropertyValue(property, ignoreDefaultValue: false) is bool b ? b : defaultValue;
        }
        catch
        {
            return defaultValue;
        }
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

    private static UiWindowInfo? TryReadWindowInfo(IntPtr hwnd)
    {
        int titleLen = NativeUiWin32.GetWindowTextLengthW(hwnd);
        string title = string.Empty;
        if (titleLen > 0)
        {
            var sb = new StringBuilder(titleLen + 1);
            _ = NativeUiWin32.GetWindowTextW(hwnd, sb, sb.Capacity);
            title = sb.ToString();
        }

        var classSb = new StringBuilder(256);
        _ = NativeUiWin32.GetClassNameW(hwnd, classSb, classSb.Capacity);

        _ = NativeUiWin32.GetWindowThreadProcessId(hwnd, out uint pid);
        string processName = "unknown";
        if (pid > 0)
        {
            try
            {
                using Process proc = Process.GetProcessById((int)pid);
                processName = proc.ProcessName;
            }
            catch
            {
                processName = "unknown";
            }
        }

        var rect = default(NativeUiWin32.RECT);
        _ = NativeUiWin32.GetWindowRect(hwnd, out rect);
        int width = Math.Max(0, rect.Right - rect.Left);
        int height = Math.Max(0, rect.Bottom - rect.Top);

        return new UiWindowInfo(
            WindowHandle: hwnd.ToInt64(),
            ProcessId: (int)pid,
            ProcessName: processName,
            Title: title,
            ClassName: classSb.ToString(),
            IsVisible: NativeUiWin32.IsWindowVisible(hwnd),
            IsMinimized: NativeUiWin32.IsIconic(hwnd),
            Bounds: new UiBoundingBox(rect.Left, rect.Top, width, height));
    }

    private static class NativeUiWin32
    {
        public const int SM_CXSCREEN = 0;
        public const int SM_CYSCREEN = 1;
        public const int SW_RESTORE = 9;
        public const uint PW_RENDERFULLCONTENT = 0x00000002;
        public const int SRCCOPY = 0x00CC0020;

        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_UNICODE = 0x0004;

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public nint dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public nint dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BitBlt(IntPtr hdcDest, int xDest, int yDest, int wDest, int hDest, IntPtr hdcSrc, int xSrc, int ySrc, int rop);
    }
}

