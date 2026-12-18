using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Grail.Core.OsCopilot;
using Microsoft.Win32;

namespace Grail.Tools.OsCopilot;

/// <summary>
/// Official Windows window & allowlisted app backend built on:
/// - Native Windows UI Automation (System.Windows.Automation.WindowPattern + TabItem/Modal inspection for unsaved data detection).
/// - Official Win32 Window APIs (EnumWindows, SetForegroundWindow, ShowWindow, MonitorFromWindow/GetMonitorInfoW, SetWindowPos, PostMessage WM_CLOSE).
/// - Process.Start with UseShellExecute = false (zero shell).
/// </summary>
public sealed class WindowsOsWindowBackend(Func<ProcessStartInfo, int?>? processStarter = null) : IOsWindowBackend
{
    private readonly Func<ProcessStartInfo, int?> _processStarter = processStarter ?? StartProcessDefault;
    private readonly ConcurrentDictionary<int, (TimeSpan TotalCpu, DateTime CapturedUtc)> _cpuSamples = new();

    public IReadOnlyList<OsWindowSnapshot> ListWindows(string? query, int maxWindows)
    {
        var results = new List<OsWindowSnapshot>();
        int limit = Math.Max(1, maxWindows);
        IntPtr foreground = NativeWin32.GetForegroundWindow();

        NativeWin32.EnumWindows((hwnd, _) =>
        {
            if (results.Count >= limit)
            {
                return false;
            }

            if (!NativeWin32.IsWindowVisible(hwnd))
            {
                return true;
            }

            OsWindowSnapshot? snap = TryReadWindow(hwnd, foreground);
            if (snap is null || string.IsNullOrWhiteSpace(snap.Title))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(query) &&
                !snap.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                !snap.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            results.Add(snap);
            return true;
        }, IntPtr.Zero);

        return results;
    }

    public OsWindowSnapshot? GetWindow(long windowHandle)
    {
        var hwnd = new IntPtr(windowHandle);
        if (hwnd == IntPtr.Zero || !NativeWin32.IsWindow(hwnd))
        {
            return null;
        }

        return TryReadWindow(hwnd, NativeWin32.GetForegroundWindow());
    }

    public OsAppLaunchBackendResult LaunchAllowlistedApp(OsAppEntry app)
    {
        if (OsCopilotDefaults.ForbiddenShellNames.Contains(app.ExecutableName))
        {
            return new OsAppLaunchBackendResult(false, null, "process_start", "Eseguibile shell bloccato.");
        }

        // Solo URI di protocollo presenti nella allowlist interna (Fotocamera Windows).
        bool isAllowlistedProtocol = app.LaunchUri is not null &&
            string.Equals(app.LaunchUri, "microsoft.windows.camera:", StringComparison.Ordinal);
        if (app.LaunchUri is not null && !isAllowlistedProtocol)
        {
            return new OsAppLaunchBackendResult(false, null, "windows_protocol", "Protocollo app non consentito.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = isAllowlistedProtocol ? app.LaunchUri! : ResolveSafeExecutablePath(app.ExecutableName),
            UseShellExecute = isAllowlistedProtocol
        };

        try
        {
            int? pid = _processStarter(startInfo);
            return new OsAppLaunchBackendResult(true, pid, isAllowlistedProtocol ? "windows_protocol" : "win32_process_start", $"Avvio {app.DisplayName} richiesto.");
        }
        catch (Exception ex)
        {
            return new OsAppLaunchBackendResult(false, null, "win32_process_start", $"Impossibile avviare {app.DisplayName}: {ex.Message}");
        }
    }

    public OsWindowBackendActionResult PerformWindowAction(long windowHandle, OsWindowAction action, long? secondaryWindowHandle = null)
    {
        var hwnd = new IntPtr(windowHandle);
        if (hwnd == IntPtr.Zero || !NativeWin32.IsWindow(hwnd))
        {
            return new OsWindowBackendActionResult(false, "win32_window_api", "Finestra non più disponibile.");
        }

        switch (action)
        {
            case OsWindowAction.Focus:
                if (NativeWin32.IsIconic(hwnd))
                {
                    NativeWin32.ShowWindow(hwnd, NativeWin32.SW_RESTORE);
                }

                NativeWin32.BringWindowToTop(hwnd);
                NativeWin32.SetForegroundWindow(hwnd);
                return new OsWindowBackendActionResult(true, "win32_window_api", "Finestra portata in primo piano.");

            case OsWindowAction.Maximize:
                if (TrySetVisualStateUia(hwnd, WindowVisualState.Maximized))
                {
                    return new OsWindowBackendActionResult(true, "uia_window_pattern", "Finestra massimizzata.");
                }

                NativeWin32.ShowWindow(hwnd, NativeWin32.SW_MAXIMIZE);
                return new OsWindowBackendActionResult(true, "win32_window_api", "Finestra massimizzata.");

            case OsWindowAction.Minimize:
                if (TrySetVisualStateUia(hwnd, WindowVisualState.Minimized))
                {
                    return new OsWindowBackendActionResult(true, "uia_window_pattern", "Finestra minimizzata.");
                }

                NativeWin32.ShowWindow(hwnd, NativeWin32.SW_MINIMIZE);
                return new OsWindowBackendActionResult(true, "win32_window_api", "Finestra minimizzata.");

            case OsWindowAction.Restore:
                if (TrySetVisualStateUia(hwnd, WindowVisualState.Normal))
                {
                    return new OsWindowBackendActionResult(true, "uia_window_pattern", "Finestra ripristinata.");
                }

                NativeWin32.ShowWindow(hwnd, NativeWin32.SW_RESTORE);
                return new OsWindowBackendActionResult(true, "win32_window_api", "Finestra ripristinata.");

            case OsWindowAction.SnapLeft:
                return SnapToHalfMonitor(hwnd, leftHalf: true)
                    ? new OsWindowBackendActionResult(true, "win32_monitor_window_api", "Finestra affiancata a sinistra.")
                    : new OsWindowBackendActionResult(false, "win32_monitor_window_api", "Impossibile affiancare la finestra a sinistra.");

            case OsWindowAction.SnapRight:
                return SnapToHalfMonitor(hwnd, leftHalf: false)
                    ? new OsWindowBackendActionResult(true, "win32_monitor_window_api", "Finestra affiancata a destra.")
                    : new OsWindowBackendActionResult(false, "win32_monitor_window_api", "Impossibile affiancare la finestra a destra.");

            case OsWindowAction.SnapSideBySide:
            {
                if (!secondaryWindowHandle.HasValue || secondaryWindowHandle.Value <= 0)
                {
                    return new OsWindowBackendActionResult(false, "win32_monitor_window_api", "Specifica la seconda finestra da affiancare.");
                }

                var secondHwnd = new IntPtr(secondaryWindowHandle.Value);
                if (!NativeWin32.IsWindow(secondHwnd))
                {
                    return new OsWindowBackendActionResult(false, "win32_monitor_window_api", "La seconda finestra non è più disponibile.");
                }

                bool leftOk = SnapToHalfMonitor(hwnd, leftHalf: true);
                bool rightOk = SnapToHalfMonitor(secondHwnd, leftHalf: false);
                return (leftOk && rightOk)
                    ? new OsWindowBackendActionResult(true, "win32_monitor_window_api", "Finestre affiancate una accanto all'altra (sinistra e destra).")
                    : new OsWindowBackendActionResult(false, "win32_monitor_window_api", "Impossibile affiancare entrambe le finestre.");
            }

            case OsWindowAction.Close:
                if (TryCloseViaUia(hwnd))
                {
                    return new OsWindowBackendActionResult(true, "uia_window_pattern", "Richiesta di chiusura inviata alla finestra.");
                }

                bool posted = NativeWin32.PostMessageW(hwnd, NativeWin32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return posted
                    ? new OsWindowBackendActionResult(true, "win32_wm_close", "Richiesta di chiusura inviata alla finestra.")
                    : new OsWindowBackendActionResult(false, "win32_wm_close", "Impossibile chiudere la finestra.");

            default:
                return new OsWindowBackendActionResult(false, "win32_window_api", "Azione finestra non supportata.");
        }
    }

    /// <summary>Task 64: enumerazione leggera (niente UIA) delle sole
    /// finestre Fotocamera, per stato dashboard e chiusura mirata.</summary>
    public IReadOnlyList<OsWindowSnapshot> FindCameraWindows()
    {
        var results = new List<OsWindowSnapshot>();
        IntPtr foreground = NativeWin32.GetForegroundWindow();
        NativeWin32.EnumWindows((hwnd, _) =>
        {
            if (!NativeWin32.IsWindowVisible(hwnd))
            {
                return true;
            }

            OsWindowSnapshot? snap = TryReadWindow(hwnd, foreground, includeUnsavedProbe: false);
            if (snap is not null && OsCameraWindowMatcher.IsCameraWindow(snap))
            {
                results.Add(snap);
            }

            return true;
        }, IntPtr.Zero);
        return results;
    }

    public bool IsProcessRunning(string processName)
    {
        try
        {
            Process[] processes = Process.GetProcessesByName(processName);
            foreach (Process proc in processes)
            {
                proc.Dispose();
            }

            return processes.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Chiusura pulita: WM_CLOSE alla finestra principale del solo
    /// processo richiesto (CloseMainWindow), mai Kill.</summary>
    public OsWindowBackendActionResult CloseProcessMainWindows(string processName)
    {
        try
        {
            Process[] processes = Process.GetProcessesByName(processName);
            if (processes.Length == 0)
            {
                return new OsWindowBackendActionResult(false, "process_main_window",
                    $"Processo {processName} non in esecuzione.");
            }

            bool any = false;
            foreach (Process proc in processes)
            {
                using (proc)
                {
                    try
                    {
                        any |= proc.CloseMainWindow();
                    }
                    catch
                    {
                        // Processo uscito o senza finestra principale.
                    }
                }
            }

            return any
                ? new OsWindowBackendActionResult(true, "process_main_window", "Richiesta di chiusura inviata alla Fotocamera.")
                : new OsWindowBackendActionResult(false, "process_main_window",
                    "La Fotocamera non ha una finestra principale chiudibile in modo pulito.");
        }
        catch (Exception ex)
        {
            return new OsWindowBackendActionResult(false, "process_main_window",
                $"Impossibile chiudere la Fotocamera in modo pulito ({ex.GetType().Name}).");
        }
    }

    public static bool DetectUnsavedChangesFromTitle(string title, out string? reason)
    {
        reason = null;
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        string trimmed = title.Trim();
        if (trimmed.StartsWith('*') ||
            trimmed.StartsWith('●') ||
            trimmed.StartsWith('•') ||
            trimmed.Contains(" ●", StringComparison.Ordinal) ||
            trimmed.Contains(" •", StringComparison.Ordinal) ||
            trimmed.Contains(" *", StringComparison.Ordinal))
        {
            reason = "Indicatore modifica nel titolo finestra";
            return true;
        }

        if (trimmed.Contains("unsaved", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("non salvat", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Contains("(modificat", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Titolo indica modifiche non salvate";
            return true;
        }

        return false;
    }

    private OsWindowSnapshot? TryReadWindow(IntPtr hwnd, IntPtr foreground, bool includeUnsavedProbe = true)
    {
        int len = NativeWin32.GetWindowTextLengthW(hwnd);
        if (len <= 0)
        {
            return null;
        }

        var sb = new StringBuilder(len + 1);
        _ = NativeWin32.GetWindowTextW(hwnd, sb, sb.Capacity);
        string title = sb.ToString();

        var classSb = new StringBuilder(256);
        _ = NativeWin32.GetClassNameW(hwnd, classSb, classSb.Capacity);

        _ = NativeWin32.GetWindowThreadProcessId(hwnd, out uint pid);
        string procName = "unknown";
        double? memoryMb = null;
        double? cpuPercent = null;
        if (pid > 0)
        {
            try
            {
                using Process proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
                try
                {
                    memoryMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
                }
                catch
                {
                    // Protected or exited process.
                }

                try
                {
                    cpuPercent = SampleCpuPercent((int)pid, proc.TotalProcessorTime);
                }
                catch
                {
                    // Protected or exited process.
                }
            }
            catch
            {
                procName = "unknown";
            }
        }

        _ = NativeWin32.GetWindowRect(hwnd, out NativeWin32.RECT rect);
        OsWindowState state = NativeWin32.IsIconic(hwnd)
            ? OsWindowState.Minimized
            : NativeWin32.IsZoomed(hwnd)
                ? OsWindowState.Maximized
                : OsWindowState.Normal;

        string? unsavedReason = null;
        bool unsaved = includeUnsavedProbe && DetectUnsavedChangesFromTitle(title, out unsavedReason);
        if (includeUnsavedProbe && !unsaved)
        {
            unsaved = TryDetectUnsavedViaUia(hwnd, out unsavedReason);
        }

        return new OsWindowSnapshot(
            WindowHandle: hwnd.ToInt64(),
            ProcessId: (int)pid,
            ProcessName: procName,
            Title: title,
            ClassName: classSb.ToString(),
            State: state,
            IsForeground: hwnd == foreground,
            HasUnsavedChanges: unsaved,
            UnsavedReason: unsavedReason,
            Left: rect.Left,
            Top: rect.Top,
            Width: Math.Max(0, rect.Right - rect.Left),
            Height: Math.Max(0, rect.Bottom - rect.Top),
            MemoryMb: memoryMb,
            CpuPercent: cpuPercent);
    }

    private double? SampleCpuPercent(int pid, TimeSpan currentTotalCpu)
    {
        DateTime now = DateTime.UtcNow;
        if (_cpuSamples.Count > 256)
        {
            _cpuSamples.Clear();
        }

        double? result = null;
        if (_cpuSamples.TryGetValue(pid, out var prev))
        {
            double elapsedMs = (now - prev.CapturedUtc).TotalMilliseconds;
            if (elapsedMs is >= 40 and <= 30_000)
            {
                double cpuMs = (currentTotalCpu - prev.TotalCpu).TotalMilliseconds;
                double pct = cpuMs / (elapsedMs * Math.Max(1, Environment.ProcessorCount)) * 100.0;
                result = Math.Round(Math.Clamp(pct, 0.0, 100.0), 1);
            }
        }

        _cpuSamples[pid] = (currentTotalCpu, now);
        return result;
    }

    private static bool TryDetectUnsavedViaUia(IntPtr hwnd, out string? reason)
    {
        reason = null;
        try
        {
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            if (root.TryGetCurrentPattern(WindowPattern.Pattern, out object? winObj) && winObj is WindowPattern wp)
            {
                if (wp.Current.WindowInteractionState == WindowInteractionState.BlockedByModalWindow)
                {
                    reason = "Finestra con dialogo modale aperto";
                    return true;
                }
            }

            // Inspect top-level tabs (catches Windows 11 Notepad / VS Code unsaved dot/asterisk indicators).
            AutomationElementCollection tabs = root.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            int checkedCount = 0;
            foreach (AutomationElement tab in tabs)
            {
                if (++checkedCount > 12) break;
                string? name = tab.Current.Name;
                if (!string.IsNullOrWhiteSpace(name) && DetectUnsavedChangesFromTitle(name, out string? tabReason))
                {
                    reason = $"Scheda con modifiche non salvate ({tabReason})";
                    return true;
                }
            }
        }
        catch
        {
            // Best-effort UIA probe; never break window enumeration.
        }

        return false;
    }

    private static bool TrySetVisualStateUia(IntPtr hwnd, WindowVisualState state)
    {
        try
        {
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            if (root.TryGetCurrentPattern(WindowPattern.Pattern, out object? obj) && obj is WindowPattern wp)
            {
                if ((state == WindowVisualState.Maximized && !wp.Current.CanMaximize) ||
                    (state == WindowVisualState.Minimized && !wp.Current.CanMinimize))
                {
                    return false;
                }

                wp.SetWindowVisualState(state);
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool TryCloseViaUia(IntPtr hwnd)
    {
        try
        {
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            if (root.TryGetCurrentPattern(WindowPattern.Pattern, out object? obj) && obj is WindowPattern wp)
            {
                wp.Close();
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool SnapToHalfMonitor(IntPtr hwnd, bool leftHalf)
    {
        if (NativeWin32.IsIconic(hwnd) || NativeWin32.IsZoomed(hwnd))
        {
            NativeWin32.ShowWindow(hwnd, NativeWin32.SW_RESTORE);
        }

        IntPtr monitor = NativeWin32.MonitorFromWindow(hwnd, NativeWin32.MONITOR_DEFAULTTONEAREST);
        var info = new NativeWin32.MONITORINFO { cbSize = Marshal.SizeOf<NativeWin32.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !NativeWin32.GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        int workW = info.rcWork.Right - info.rcWork.Left;
        int workH = info.rcWork.Bottom - info.rcWork.Top;
        int halfW = Math.Max(200, workW / 2);
        int x = leftHalf ? info.rcWork.Left : info.rcWork.Left + halfW;
        int y = info.rcWork.Top;

        bool moved = NativeWin32.SetWindowPos(hwnd, IntPtr.Zero, x, y, halfW, workH, NativeWin32.SWP_NOZORDER | NativeWin32.SWP_SHOWWINDOW);
        if (moved)
        {
            NativeWin32.SetForegroundWindow(hwnd);
        }

        return moved;
    }

    private static string ResolveSafeExecutablePath(string exeName)
    {
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        if (!string.IsNullOrWhiteSpace(sys32))
        {
            string sysCandidate = Path.Combine(sys32, exeName);
            if (File.Exists(sysCandidate)) return sysCandidate;
        }

        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(winDir))
        {
            string winCandidate = Path.Combine(winDir, exeName);
            if (File.Exists(winCandidate)) return winCandidate;
        }

        // Read-only lookup in standard Windows App Paths registry key (no shell).
        string? appPath = TryReadAppPathsRegistry(Registry.CurrentUser, exeName)
                          ?? TryReadAppPathsRegistry(Registry.LocalMachine, exeName);
        if (!string.IsNullOrWhiteSpace(appPath) && File.Exists(appPath))
        {
            return appPath;
        }

        // Known user-level install paths (Spotify, VS Code).
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            string[] knownLocal =
            [
                Path.Combine(localAppData, "Programs", "Microsoft VS Code", exeName),
                Path.Combine(localAppData, "Microsoft", "WindowsApps", exeName)
            ];
            foreach (string candidate in knownLocal)
            {
                if (File.Exists(candidate)) return candidate;
            }
        }

        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            string spotifyCandidate = Path.Combine(appData, "Spotify", exeName);
            if (File.Exists(spotifyCandidate)) return spotifyCandidate;
        }

        return exeName;
    }

    private static string? TryReadAppPathsRegistry(RegistryKey root, string exeName)
    {
        try
        {
            using RegistryKey? key = root.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}");
            string? val = key?.GetValue(null) as string;
            return string.IsNullOrWhiteSpace(val) ? null : val.Trim().Trim('"');
        }
        catch
        {
            return null;
        }
    }

    private static int? StartProcessDefault(ProcessStartInfo startInfo)
    {
        using Process? proc = Process.Start(startInfo);
        return proc?.Id;
    }

    private static class NativeWin32
    {
        public const int SW_MINIMIZE = 6;
        public const int SW_MAXIMIZE = 3;
        public const int SW_RESTORE = 9;
        public const uint WM_CLOSE = 0x0010;
        public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_SHOWWINDOW = 0x0040;

        public delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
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

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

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
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    }
}
