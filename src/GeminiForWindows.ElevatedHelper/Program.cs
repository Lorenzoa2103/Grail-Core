using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using GeminiForWindows.Core.Elevated;
using Microsoft.Win32.SafeHandles;

namespace GeminiForWindows.ElevatedHelper;

/// <summary>
/// Separate elevated helper (Task 18). Runs as admin only for itself, serves exactly one
/// closed-list request over an ACL-restricted named pipe (current user only), validates the
/// request as untrusted input, writes a metadata-only audit line, then exits.
/// No shell, no arbitrary paths, no free parameters.
/// </summary>
public static class Program
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(25);

    public static async Task<int> Main(string[] args)
    {
        string? pipeName = null;
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (args[i] == "--pipe")
            {
                pipeName = args[i + 1];
            }
        }

        if (string.IsNullOrWhiteSpace(pipeName) ||
            !pipeName.StartsWith(ElevatedHelperProtocol.PipeNamePrefix, StringComparison.Ordinal) ||
            !ElevatedHelperProtocol.IsValidRequestId(pipeName[ElevatedHelperProtocol.PipeNamePrefix.Length..]))
        {
            return 2;
        }

        if (!IsElevated())
        {
            Audit("startup", null, "NotElevated");
            return 3;
        }

        using var timeoutCts = new CancellationTokenSource(ConnectTimeout + ServiceTimeout);
        try
        {
            using NamedPipeServerStream pipe = CreateRestrictedPipe(pipeName);
            await pipe.WaitForConnectionAsync(timeoutCts.Token).ConfigureAwait(false);

            string? line = await ReadLineWithCapAsync(pipe, timeoutCts.Token).ConfigureAwait(false);
            ElevatedHelperResponse response = Handle(line);
            byte[] payload = ElevatedHelperProtocol.SerializeResponse(response);
            await pipe.WriteAsync(payload, timeoutCts.Token).ConfigureAwait(false);
            await pipe.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            pipe.WaitForPipeDrain();
            return response.IsSuccess ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            Audit("timeout", null, "Timeout");
            return 4;
        }
        catch (Exception ex)
        {
            Audit("error", null, ex.GetType().Name);
            return 5;
        }
    }

    private static ElevatedHelperResponse Handle(string? line)
    {
        if (!ElevatedHelperProtocol.TryParseRequest(line, out ElevatedHelperRequest? request, out string error) ||
            request is null)
        {
            Audit("invalid_request", null, "BlockedInvalidRequest");
            return new ElevatedHelperResponse("invalid", false, "BlockedInvalidRequest", null, error);
        }

        ElevatedHelperCatalog.TryParseOperation(request.Operation, out ElevatedOperation operation);
        ElevatedHelperCatalog.TryGetService(request.ServiceId, out ElevatedServiceDefinition? service);
        try
        {
            (bool ok, string? status, string message) = operation switch
            {
                ElevatedOperation.GetServiceStatus => GetServiceStatus(service!),
                ElevatedOperation.RestartService => RestartService(service!),
                ElevatedOperation.FlushDnsCache => FlushDnsCache(),
                _ => (false, null, "Operazione non consentita.")
            };
            Audit(request.Operation, service?.Id, ok ? "Succeeded" : "Failed");
            return new ElevatedHelperResponse(request.RequestId, ok, ok ? "Succeeded" : "Failed", status, message);
        }
        catch (Exception ex)
        {
            Audit(request.Operation, service?.Id, ex.GetType().Name);
            return new ElevatedHelperResponse(request.RequestId, false, "Failed", null,
                $"Operazione fallita ({ex.GetType().Name}).");
        }
    }

    private static (bool, string?, string) GetServiceStatus(ElevatedServiceDefinition service)
    {
        using var controller = new ServiceController(service.ServiceName);
        string status = controller.Status.ToString();
        return (true, status, $"Servizio '{service.DisplayName}': {status}.");
    }

    private static (bool, string?, string) RestartService(ElevatedServiceDefinition service)
    {
        using var controller = new ServiceController(service.ServiceName);
        if (controller.Status != ServiceControllerStatus.Stopped &&
            controller.Status != ServiceControllerStatus.StopPending)
        {
            if (!controller.CanStop)
            {
                return (false, controller.Status.ToString(),
                    $"Servizio '{service.DisplayName}' non arrestabile in questo momento.");
            }

            controller.Stop();
            controller.WaitForStatus(ServiceControllerStatus.Stopped, ServiceTimeout);
        }

        controller.Refresh();
        controller.Start();
        controller.WaitForStatus(ServiceControllerStatus.Running, ServiceTimeout);
        return (true, ServiceControllerStatus.Running.ToString(),
            $"Servizio '{service.DisplayName}' riavviato.");
    }

    private static (bool, string?, string) FlushDnsCache()
    {
        bool ok = DnsFlushResolverCache();
        return (ok, null, ok ? "Cache DNS svuotata." : "Svuotamento cache DNS fallito.");
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache", SetLastError = true)]
    private static extern bool DnsFlushResolverCache();

    private static bool IsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Metadata-only audit: timestamp, operation, service id, outcome. Never payloads or secrets.</summary>
    private static void Audit(string operation, string? serviceId, string outcome)
    {
        try
        {
            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GeminiForWindows");
            Directory.CreateDirectory(directory);
            string line = $"{DateTimeOffset.UtcNow:O}\t{operation}\t{serviceId ?? "-"}\t{outcome}\n";
            File.AppendAllText(Path.Combine(directory, "elevated_helper_audit.log"), line, Encoding.UTF8);
        }
        catch
        {
            // Audit must never crash the helper.
        }
    }

    private static async Task<string?> ReadLineWithCapAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        var buffer = new byte[ElevatedHelperProtocol.MaxMessageBytes];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await pipe.ReadAsync(buffer.AsMemory(total, 1), cancellationToken).ConfigureAwait(false);
            if (read == 0 || buffer[total] == (byte)'\n')
            {
                break;
            }

            total++;
        }

        return total == 0 ? null : Encoding.UTF8.GetString(buffer, 0, total).TrimEnd('\r');
    }

    /// <summary>
    /// Creates the pipe with a DACL granting access only to the current user SID
    /// (SDDL D:P(A;;GA;;;SID)), via CreateNamedPipe so no extra NuGet package is needed.
    /// </summary>
    private static NamedPipeServerStream CreateRestrictedPipe(string pipeName)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("SID utente non disponibile.");
        string sddl = $"D:P(A;;GA;;;{sid})";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(
                sddl, 1, out IntPtr securityDescriptor, out _))
        {
            throw new InvalidOperationException("Creazione ACL pipe fallita.");
        }

        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(),
                SecurityDescriptor = securityDescriptor,
                InheritHandle = false
            };
            const uint pipeAccessDuplex = 0x00000003;
            const uint fileFlagOverlapped = 0x40000000;
            const uint pipeTypeByte = 0x00000000;
            const uint pipeReadmodeByte = 0x00000000;
            const uint pipeWait = 0x00000000;
            const uint pipeRejectRemoteClients = 0x00000008;
            SafePipeHandle handle = CreateNamedPipe(
                @"\\.\pipe\" + pipeName,
                pipeAccessDuplex | fileFlagOverlapped,
                pipeTypeByte | pipeReadmodeByte | pipeWait | pipeRejectRemoteClients,
                1,
                ElevatedHelperProtocol.MaxMessageBytes,
                ElevatedHelperProtocol.MaxMessageBytes,
                0,
                ref attributes);
            if (handle.IsInvalid)
            {
                throw new InvalidOperationException($"CreateNamedPipe fallita (Win32 {Marshal.GetLastWin32Error()}).");
            }

            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            LocalFree(securityDescriptor);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public bool InheritHandle;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipe(
        string name, uint openMode, uint pipeMode, uint maxInstances,
        uint outBufferSize, uint inBufferSize, uint defaultTimeout,
        ref SecurityAttributes securityAttributes);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(
        string stringSecurityDescriptor, uint stringSDRevision,
        out IntPtr securityDescriptor, out uint securityDescriptorSize);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
