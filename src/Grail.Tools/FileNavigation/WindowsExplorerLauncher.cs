using System.Diagnostics;
using Grail.Core.FileNavigation;

namespace Grail.Tools.FileNavigation;

/// <summary>
/// Launches Windows Explorer (explorer.exe from %SystemRoot%) without shell execution
/// to open an already-validated authorized directory or select an already-validated file.
/// </summary>
public sealed class WindowsExplorerLauncher(Func<ProcessStartInfo, int?>? processStarter = null) : IExplorerLauncher
{
    private readonly Func<ProcessStartInfo, int?> _processStarter = processStarter ?? StartProcessDefault;

    public int? OpenFolder(string canonicalDirectoryPath)
    {
        ValidateSafeExplorerTarget(canonicalDirectoryPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = ResolveExplorerExecutablePath(),
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(canonicalDirectoryPath);
        return _processStarter(startInfo);
    }

    public int? SelectFile(string canonicalFilePath)
    {
        ValidateSafeExplorerTarget(canonicalFilePath);

        // explorer.exe expects /select,"<path>" directly as its command line; UseShellExecute=false avoids cmd.exe.
        var startInfo = new ProcessStartInfo
        {
            FileName = ResolveExplorerExecutablePath(),
            Arguments = $"/select,\"{canonicalFilePath}\"",
            UseShellExecute = false
        };
        return _processStarter(startInfo);
    }

    public static string ResolveExplorerExecutablePath()
    {
        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windowsDir))
        {
            string candidate = Path.Combine(windowsDir, "explorer.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return "explorer.exe";
    }

    private static void ValidateSafeExplorerTarget(string path)
    {
        if (string.IsNullOrWhiteSpace(path) ||
            !Path.IsPathFullyQualified(path) ||
            path.Contains('"', StringComparison.Ordinal) ||
            path.Any(char.IsControl))
        {
            throw new ArgumentException("Percorso non valido per Esplora file.", nameof(path));
        }
    }

    private static int? StartProcessDefault(ProcessStartInfo startInfo)
    {
        using Process? proc = Process.Start(startInfo);
        return proc?.Id;
    }
}

