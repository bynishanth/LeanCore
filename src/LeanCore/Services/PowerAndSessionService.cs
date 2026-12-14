using Microsoft.Win32;

namespace LeanCore.Services;

public sealed class PowerAndSessionService : IDisposable
{
    private bool _disposed;

    public event Action<bool>? SessionLockChanged;
    public bool IsSessionLocked { get; private set; }

    public PowerAndSessionService()
    {
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    public bool IsOnBattery()
    {
        if (NativeMethods.GetSystemPowerStatus(out var status))
        {
            return status.ACLineStatus == 0;
        }
        return false;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            IsSessionLocked = true;
            SessionLockChanged?.Invoke(true);
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            IsSessionLocked = false;
            SessionLockChanged?.Invoke(false);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
    }
}
