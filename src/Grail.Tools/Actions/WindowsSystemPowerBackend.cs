using System.Runtime.InteropServices;
using Grail.Core.Power;

namespace Grail.Tools.Actions;

/// <summary>
/// Native Win32 power backend (zero shell, zero NuGet).
/// Uses disableWakeEvent=false so scheduled wake and Wake-on-LAN remain enabled.
/// </summary>
public sealed class WindowsSystemPowerBackend : ISystemPowerBackend
{
    private const int ErrorNotSupported = 50;
    private const int ErrorCallNotImplemented = 120;

    public bool IsHibernateEnabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return IsPwrHibernateAllowed() != 0;
    }

    public PowerBackendResult Execute(PowerAction action)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new PowerBackendResult(false, false, null, "Le azioni di alimentazione sono supportate solo su Windows.");
        }

        bool ok = action switch
        {
            PowerAction.Lock => LockWorkStation(),
            PowerAction.Suspend => SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false),
            PowerAction.Hibernate => SetSuspendState(hibernate: true, forceCritical: false, disableWakeEvent: false),
            _ => false
        };

        if (ok)
        {
            return new PowerBackendResult(true);
        }

        int win32Error = Marshal.GetLastWin32Error();
        bool hibernateDisabled = action == PowerAction.Hibernate &&
            (win32Error is ErrorNotSupported or ErrorCallNotImplemented || !IsHibernateEnabled());

        string message = hibernateDisabled
            ? "L'ibernazione è disabilitata o non supportata su questo PC Windows."
            : $"Windows ha rifiutato l'azione '{SystemPowerService.ToActionName(action)}' (errore Win32 {win32Error}).";

        return new PowerBackendResult(false, hibernateDisabled, win32Error, message);
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.Bool)] bool hibernate,
        [MarshalAs(UnmanagedType.Bool)] bool forceCritical,
        [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

    [DllImport("powrprof.dll")]
    private static extern byte IsPwrHibernateAllowed();
}
