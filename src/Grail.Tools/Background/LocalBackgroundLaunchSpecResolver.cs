using System.Globalization;
using Grail.Core.Background;

namespace Grail.Tools.Background;

/// <summary>
/// Resolves local, loopback-only, secret-free launch specifications for Grail.Backend and Grail.Dashboard.
/// </summary>
public sealed class LocalBackgroundLaunchSpecResolver : IBackgroundLaunchSpecResolver
{
    private readonly string _appBaseDirectory;
    private readonly Func<string, string?> _envReader;

    public LocalBackgroundLaunchSpecResolver(
        string? appBaseDirectory = null,
        Func<string, string?>? envReader = null)
    {
        _appBaseDirectory = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppContext.BaseDirectory
            : appBaseDirectory;
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
    }

    public ManagedProcessLaunchSpec? Resolve(
        BackgroundServiceKind kind,
        BackgroundServicesSettings settings,
        out string? errorReason)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.TryValidate(out string? validationError))
        {
            errorReason = validationError;
            return null;
        }

        return kind == BackgroundServiceKind.Backend
            ? ResolveBackend(settings, out errorReason)
            : ResolveFrontend(settings, out errorReason);
    }

    private ManagedProcessLaunchSpec? ResolveBackend(
        BackgroundServicesSettings settings,
        out string? errorReason)
    {
        string url = settings.GetBackendLocalUrl();
        string? repoRoot = FindRepoRoot(_appBaseDirectory);

        Dictionary<string, string> envOverrides = new(StringComparer.OrdinalIgnoreCase)
        {
            ["ASPNETCORE_URLS"] = url
        };

        // Only set loopback CORS default when user did not configure explicit origins.
        if (string.IsNullOrWhiteSpace(_envReader("GRAIL_BACKEND_CORS_ALLOWED_ORIGINS")))
        {
            envOverrides["GRAIL_BACKEND_CORS_ALLOWED_ORIGINS"] =
                $"http://127.0.0.1:{settings.FrontendPort},http://localhost:{settings.FrontendPort}";
        }

        // 1. User-configured directory or compiled binary next to app / in repo bin folders.
        List<string> candidateDirs = [];
        if (!string.IsNullOrWhiteSpace(settings.BackendWorkingDirectory))
        {
            candidateDirs.Add(settings.BackendWorkingDirectory);
        }

        candidateDirs.Add(_appBaseDirectory);
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            candidateDirs.Add(Path.Combine(repoRoot, "src", "Grail.Backend", "bin", "Release", "net10.0"));
            candidateDirs.Add(Path.Combine(repoRoot, "src", "Grail.Backend", "bin", "Debug", "net10.0"));
        }

        foreach (string dir in candidateDirs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            string exePath = Path.Combine(dir, "Grail.Backend.exe");
            if (File.Exists(exePath))
            {
                errorReason = null;
                return new ManagedProcessLaunchSpec(
                    FileName: exePath,
                    Arguments: ["--urls", url],
                    WorkingDirectory: dir,
                    EnvironmentOverrides: envOverrides);
            }

            string dllPath = Path.Combine(dir, "Grail.Backend.dll");
            if (File.Exists(dllPath))
            {
                string dotnetExe = ResolveDotnetExecutable();
                errorReason = null;
                return new ManagedProcessLaunchSpec(
                    FileName: dotnetExe,
                    Arguments: [dllPath, "--urls", url],
                    WorkingDirectory: dir,
                    EnvironmentOverrides: envOverrides);
            }
        }

        // 2. Fallback to dotnet run on project file in repo.
        string? backendProjDir = !string.IsNullOrWhiteSpace(settings.BackendWorkingDirectory)
            ? settings.BackendWorkingDirectory
            : repoRoot is not null ? Path.Combine(repoRoot, "src", "Grail.Backend") : null;

        if (!string.IsNullOrWhiteSpace(backendProjDir))
        {
            string csprojPath = Path.Combine(backendProjDir, "Grail.Backend.csproj");
            if (File.Exists(csprojPath))
            {
                string dotnetExe = ResolveDotnetExecutable();
                errorReason = null;
                return new ManagedProcessLaunchSpec(
                    FileName: dotnetExe,
                    Arguments: ["run", "--project", csprojPath, "--no-launch-profile", "--urls", url],
                    WorkingDirectory: backendProjDir,
                    EnvironmentOverrides: envOverrides);
            }
        }

        errorReason = "Grail.Backend non trovato. Compila la solution oppure imposta la cartella Backend.";
        return null;
    }

    private ManagedProcessLaunchSpec? ResolveFrontend(
        BackgroundServicesSettings settings,
        out string? errorReason)
    {
        string? repoRoot = FindRepoRoot(_appBaseDirectory);
        string? dashboardDir = !string.IsNullOrWhiteSpace(settings.FrontendWorkingDirectory)
            ? settings.FrontendWorkingDirectory
            : repoRoot is not null ? Path.Combine(repoRoot, "src", "Grail.Dashboard") : null;

        if (string.IsNullOrWhiteSpace(dashboardDir) || !File.Exists(Path.Combine(dashboardDir, "package.json")))
        {
            errorReason = "Cartella Grail.Dashboard non trovata (package.json assente).";
            return null;
        }

        string? nodeExe = ResolveNodeExecutable();
        if (string.IsNullOrWhiteSpace(nodeExe))
        {
            errorReason = "Node.js (node.exe) non trovato. Installa Node.js LTS per avviare il frontend.";
            return null;
        }

        string ngCliScript = Path.Combine(dashboardDir, "node_modules", "@angular", "cli", "bin", "ng.js");
        if (!File.Exists(ngCliScript))
        {
            errorReason = "Dipendenze dashboard mancanti: esegui 'npm install' in src\\Grail.Dashboard.";
            return null;
        }

        string portArg = settings.FrontendPort.ToString(CultureInfo.InvariantCulture);
        errorReason = null;
        return new ManagedProcessLaunchSpec(
            FileName: nodeExe,
            Arguments: [ngCliScript, "serve", "--host", "127.0.0.1", "--port", portArg],
            WorkingDirectory: dashboardDir);
    }

    internal static string? FindRepoRoot(string startDir)
    {
        if (string.IsNullOrWhiteSpace(startDir))
        {
            return null;
        }

        DirectoryInfo? current = new(startDir);
        for (int i = 0; i < 8 && current is not null; i++)
        {
            if (File.Exists(Path.Combine(current.FullName, "Grail.slnx")) ||
                Directory.Exists(Path.Combine(current.FullName, "src", "Grail.Backend")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return null;
    }

    private static string ResolveDotnetExecutable()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string standard = Path.Combine(programFiles, "dotnet", "dotnet.exe");
        return File.Exists(standard) ? standard : "dotnet";
    }

    private static string? ResolveNodeExecutable()
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            foreach (string segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                try
                {
                    string candidate = Path.Combine(segment, "node.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }

        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string[] knownLocations =
        [
            Path.Combine(programFiles, "nodejs", "node.exe"),
            Path.Combine(programFiles, "Microsoft Visual Studio", "18", "Community", "MSBuild", "Microsoft", "VisualStudio", "NodeJs", "node.exe"),
            Path.Combine(programFiles, "Microsoft Visual Studio", "2022", "Community", "MSBuild", "Microsoft", "VisualStudio", "NodeJs", "node.exe")
        ];

        foreach (string location in knownLocations)
        {
            if (File.Exists(location))
            {
                return location;
            }
        }

        return null;
    }
}

