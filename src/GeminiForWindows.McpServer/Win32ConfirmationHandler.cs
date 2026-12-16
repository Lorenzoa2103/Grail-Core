using System.Runtime.InteropServices;
using GeminiForWindows.Core.Policy;

namespace GeminiForWindows.McpServer;

/// <summary>
/// Interactive Windows confirmation dialog (default = No) for risky MCP tool calls.
/// Ensures MCP clients have zero shortcuts around user confirmation.
/// </summary>
public sealed class Win32ConfirmationHandler : IActionConfirmationHandler
{
    private const uint MbYesNo = 0x00000004;
    private const uint MbIconWarning = 0x00000030;
    private const uint MbDefButton2 = 0x00000100;
    private const uint MbSetForeground = 0x00010000;
    private const uint MbTopMost = 0x00040000;
    private const int IdYes = 6;

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, SetLastError = false)]
    private static extern int MessageBoxW(nint hWnd, string text, string caption, uint type);

    public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string prompt =
            "Un client MCP locale (es. Antigravity) richiede un'azione rischiosa.\n\n" +
            $"Strumento: {request.ToolName}\n" +
            $"Livello di rischio: {request.RiskLevel}\n" +
            $"Descrizione: {request.Description}\n" +
            $"Parametri (redatti): {request.ArgumentsPreview}\n\n" +
            "Vuoi approvare l'esecuzione?";

        return Task.Run(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return false;
            }

            int result = MessageBoxW(
                nint.Zero,
                prompt,
                "GeminiForWindows MCP — Conferma azione rischiosa",
                MbYesNo | MbIconWarning | MbDefButton2 | MbSetForeground | MbTopMost);

            return result == IdYes;
        }, cancellationToken);
    }
}

