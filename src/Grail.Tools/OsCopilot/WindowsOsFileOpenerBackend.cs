using System.Runtime.InteropServices;
using Grail.Core.OsCopilot;

namespace Grail.Tools.OsCopilot;

/// <summary>
/// Opens an already-validated, strictly non-executable document file in its associated Windows application
/// using the official Win32 ShellExecuteExW API (verb "open", no cmd/powershell, defense-in-depth extension guard).
/// </summary>
public sealed class WindowsOsFileOpenerBackend(Func<string, OsFileOpenBackendResult>? openerOverride = null) : IOsFileOpenerBackend
{
    private readonly Func<string, OsFileOpenBackendResult>? _openerOverride = openerOverride;

    public OsFileOpenBackendResult OpenDocumentFile(string canonicalFilePath)
    {
        if (string.IsNullOrWhiteSpace(canonicalFilePath) ||
            !Path.IsPathFullyQualified(canonicalFilePath) ||
            canonicalFilePath.Any(char.IsControl) ||
            !File.Exists(canonicalFilePath))
        {
            return new OsFileOpenBackendResult(false, null, "win32_shellexecute", "Percorso file non valido o inesistente.");
        }

        string ext = Path.GetExtension(canonicalFilePath);
        if (string.IsNullOrWhiteSpace(ext) ||
            OsCopilotDefaults.BlockedExecutableExtensions.Contains(ext) ||
            !OsCopilotDefaults.SafeOpenDocumentExtensions.Contains(ext))
        {
            return new OsFileOpenBackendResult(false, null, "win32_shellexecute", $"Estensione '{ext}' bloccata per sicurezza.");
        }

        if (_openerOverride is not null)
        {
            return _openerOverride(canonicalFilePath);
        }

        var info = new SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<SHELLEXECUTEINFO>(),
            fMask = SEE_MASK_FLAG_NO_UI | SEE_MASK_NOCLOSEPROCESS,
            lpVerb = "open",
            lpFile = canonicalFilePath,
            lpDirectory = Path.GetDirectoryName(canonicalFilePath),
            nShow = SW_SHOWNORMAL
        };

        if (!ShellExecuteExW(ref info))
        {
            int err = Marshal.GetLastWin32Error();
            return new OsFileOpenBackendResult(false, null, "win32_shellexecute", $"Impossibile aprire il file (codice Windows {err}).");
        }

        int? pid = null;
        if (info.hProcess != IntPtr.Zero)
        {
            try
            {
                uint rawPid = GetProcessId(info.hProcess);
                if (rawPid > 0) pid = (int)rawPid;
            }
            finally
            {
                CloseHandle(info.hProcess);
            }
        }

        return new OsFileOpenBackendResult(true, pid, "win32_shellexecute", "File aperto con l'app predefinita di Windows.");
    }

    private const uint SEE_MASK_NOCLOSEPROCESS = 0x00000040;
    private const uint SEE_MASK_FLAG_NO_UI = 0x00000400;
    private const int SW_SHOWNORMAL = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHELLEXECUTEINFO
    {
        public int cbSize;
        public uint fMask;
        public IntPtr hwnd;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpVerb;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpParameters;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpDirectory;
        public int nShow;
        public IntPtr hInstApp;
        public IntPtr lpIDList;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpClass;
        public IntPtr hkeyClass;
        public uint dwHotKey;
        public IntPtr hIconOrMonitor;
        public IntPtr hProcess;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteExW(ref SHELLEXECUTEINFO lpExecInfo);

    [DllImport("kernel32.dll")]
    private static extern uint GetProcessId(IntPtr hProcess);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
