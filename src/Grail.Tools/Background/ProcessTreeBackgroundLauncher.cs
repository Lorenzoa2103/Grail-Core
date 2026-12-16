using System.Diagnostics;
using System.Runtime.InteropServices;
using Grail.Core.Background;

namespace Grail.Tools.Background;

/// <summary>
/// Launches local background services without a shell (UseShellExecute = false, typed ArgumentList),
/// drains and discards stdout/stderr so no raw output/secrets are ever logged, assigns child processes
/// to a Windows Job Object (KILL_ON_JOB_CLOSE) for crash safety, and terminates entire process trees cleanly.
/// </summary>
public sealed class ProcessTreeBackgroundLauncher : IBackgroundProcessLauncher, IDisposable
{
    private readonly WindowsChildProcessJob? _jobObject;
    private bool _disposed;

    public ProcessTreeBackgroundLauncher()
    {
        if (OperatingSystem.IsWindows())
        {
            _jobObject = WindowsChildProcessJob.TryCreate();
        }
    }

    public IManagedProcessHandle Start(ManagedProcessLaunchSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ObjectDisposedException.ThrowIf(_disposed, this);

        spec.ValidateNoSecretsInLaunchSpec();

        var startInfo = new ProcessStartInfo
        {
            FileName = spec.FileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(spec.WorkingDirectory)
                ? Environment.CurrentDirectory
                : spec.WorkingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (string arg in spec.Arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        if (spec.EnvironmentOverrides is not null)
        {
            foreach (KeyValuePair<string, string> pair in spec.EnvironmentOverrides)
            {
                startInfo.Environment[pair.Key] = pair.Value;
            }
        }

        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        if (!process.Start())
        {
            process.Dispose();
            throw new InvalidOperationException("Impossibile avviare il processo del servizio.");
        }

        try
        {
            process.StandardInput.Close();
        }
        catch
        {
            // Ignore stdin close race.
        }

        // Drain stdout/stderr without storing or logging raw contents (metadata-only logging rule).
        process.OutputDataReceived += static (_, _) => { };
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        _jobObject?.TryAssign(process);

        return new ManagedProcessHandle(process);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _jobObject?.Dispose();
    }

    private sealed class ManagedProcessHandle : IManagedProcessHandle
    {
        private readonly Process _process;
        private readonly int _processId;
        private bool _disposed;

        public ManagedProcessHandle(Process process)
        {
            _process = process;
            _processId = process.Id;
            _process.Exited += OnProcessExited;
        }

        public int ProcessId => _processId;

        public bool HasExited
        {
            get
            {
                if (_disposed)
                {
                    return true;
                }

                try
                {
                    return _process.HasExited;
                }
                catch
                {
                    return true;
                }
            }
        }

        public int? ExitCode
        {
            get
            {
                if (_disposed)
                {
                    return null;
                }

                try
                {
                    return _process.HasExited ? _process.ExitCode : null;
                }
                catch
                {
                    return null;
                }
            }
        }

        public event EventHandler? Exited;

        public async Task TerminateTreeAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
                    await _process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Best-effort process tree termination.
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _process.Exited -= OnProcessExited;
            _process.Dispose();
        }

        private void OnProcessExited(object? sender, EventArgs e)
        {
            Exited?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Minimal Windows Job Object with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE so child processes
    /// cannot survive an abnormal crash of Grail.App. Zero NuGet dependencies.
    /// </summary>
    private sealed class WindowsChildProcessJob : IDisposable
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;

        private nint _handle;

        private WindowsChildProcessJob(nint handle)
        {
            _handle = handle;
        }

        public static WindowsChildProcessJob? TryCreate()
        {
            if (!OperatingSystem.IsWindows())
            {
                return null;
            }

            nint job = CreateJobObjectW(0, null);
            if (job == 0)
            {
                return null;
            }

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                {
                    LimitFlags = JobObjectLimitKillOnJobClose
                }
            };

            int length = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
            nint ptr = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, ptr, fDeleteOld: false);
                if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)length))
                {
                    CloseHandle(job);
                    return null;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }

            return new WindowsChildProcessJob(job);
        }

        public void TryAssign(Process process)
        {
            if (_handle == 0)
            {
                return;
            }

            try
            {
                AssignProcessToJobObject(_handle, process.Handle);
            }
            catch
            {
                // Best-effort: process may already be in a nested job on older Windows configurations.
            }
        }

        public void Dispose()
        {
            if (_handle != 0)
            {
                CloseHandle(_handle);
                _handle = 0;
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern nint CreateJobObjectW(nint lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(
            nint hJob,
            int jobObjectInfoClass,
            nint lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(nint hJob, nint hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(nint hObject);

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }
    }
}

