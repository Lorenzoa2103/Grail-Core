namespace GeminiForWindows.Core.Policy;

/// <summary>
/// Local cross-process kill switch marker stored outside the repository in %LOCALAPPDATA%\GeminiForWindows\.
/// Allows the desktop app and the local MCP server process to honor the same global kill switch without network sockets.
/// </summary>
public sealed class SharedKillSwitchState
{
    public string StateFilePath { get; }

    public SharedKillSwitchState(string? stateFilePath = null)
    {
        StateFilePath = string.IsNullOrWhiteSpace(stateFilePath)
            ? GetDefaultStateFilePath()
            : stateFilePath;
    }

    public bool IsEngaged() => File.Exists(StateFilePath);

    public void SetEngaged(bool engaged)
    {
        if (engaged)
        {
            string? directory = Path.GetDirectoryName(StateFilePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using FileStream stream = File.Open(StateFilePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
            stream.Flush();
            return;
        }

        try
        {
            if (File.Exists(StateFilePath))
            {
                File.Delete(StateFilePath);
            }
        }
        catch (IOException)
        {
            // Ignore transient race if another local process already removed the marker.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore transient race if another local process holds the marker.
        }
    }

    public static string GetDefaultStateFilePath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "GeminiForWindows", "kill_switch.engaged");
    }
}

