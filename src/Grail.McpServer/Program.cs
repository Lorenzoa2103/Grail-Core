using System.Text;
using Grail.Core;
using Grail.Core.Config;
using Grail.Core.FileNavigation;
using Grail.Core.Policy;
using Grail.Core.Power;
using Grail.Core.Snapshot;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools;
using Grail.Tools.Actions;
using Grail.Tools.FileNavigation;
using Grail.Tools.Security;
using Grail.Tools.Snapshot;

namespace Grail.McpServer;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        // MCP reserves stdout exclusively for JSON-RPC 2.0 frames (UTF-8 without BOM); diagnostics go to stderr.
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        using var stdinReader = new StreamReader(Console.OpenStandardInput(), utf8NoBom, detectEncodingFromByteOrderMarks: true);
        using var stdoutWriter = new StreamWriter(Console.OpenStandardOutput(), utf8NoBom) { AutoFlush = true };

        bool readOnlyMode = false;
        foreach (string arg in args)
        {
            if (string.Equals(arg, "--read-only", StringComparison.OrdinalIgnoreCase))
            {
                readOnlyMode = true;
            }
            else if (string.Equals(arg, "--stdio", StringComparison.OrdinalIgnoreCase))
            {
                // Explicit no-op: stdio is the only supported local transport.
            }
            else if (string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase))
            {
                await Console.Error.WriteLineAsync(
                    $"{AppInfo.Name} MCP Server ({AppInfo.Version}) — local stdio JSON-RPC 2.0 only.\n" +
                    "Options:\n" +
                    "  --stdio      Use local stdio transport (default and only supported transport).\n" +
                    "  --read-only  Disable interactive confirmation dialogs (fail-closed for non-ReadOnly tools).")
                    .ConfigureAwait(false);
                return 0;
            }
            else
            {
                await Console.Error.WriteLineAsync(
                    $"Argomento non supportato '{arg}'. Questo server MCP supporta esclusivamente trasporto locale stdio.")
                    .ConfigureAwait(false);
                return 2;
            }
        }

        string? confirmEnv = Environment.GetEnvironmentVariable("GRAIL_MCP_CONFIRMATION_MODE");
        if (string.Equals(confirmEnv, "deny", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(confirmEnv, "readonly", StringComparison.OrdinalIgnoreCase))
        {
            readOnlyMode = true;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var chatStore = new SqliteChatStore();
        var snapshotService = new SystemSnapshotService(new WindowsSystemSnapshotCollector(), chatStore);
        using var killSwitch = new KillSwitch();
        var sharedKillSwitch = new SharedKillSwitchState();
        var keyStore = new GeminiApiKeyStore(new DpapiByteProtector());
        var fileNavigationService = new FileNavigationService(
            new FileNavigationConfigStore(),
            killSwitch,
            new WindowsExplorerLauncher(),
            chatStore,
            sharedKillSwitch,
            activeSecretProvider: () => keyStore.ResolveApiKey().ApiKey);
        SystemPowerService? powerService = readOnlyMode
            ? null
            : new SystemPowerService(new WindowsSystemPowerBackend(), killSwitch, chatStore, sharedKillSwitch);
        ToolRegistry toolRegistry = ToolsCatalog.CreateDefaultRegistry(
            snapshotService,
            fileNavigationService: fileNavigationService,
            powerService: powerService);

        IActionConfirmationHandler? confirmationHandler =
            !readOnlyMode && Environment.UserInteractive
                ? new Win32ConfirmationHandler()
                : null;

        var policyEngine = new PolicyEngine(killSwitch, confirmationHandler);

        var server = new McpToolServer(
            toolRegistry,
            policyEngine,
            chatStore,
            sharedKillSwitch,
            activeApiKeyProvider: () => keyStore.ResolveApiKey().ApiKey);

        await server.RunStdioLoopAsync(stdinReader, stdoutWriter, Console.Error, cts.Token).ConfigureAwait(false);
        return 0;
    }
}
