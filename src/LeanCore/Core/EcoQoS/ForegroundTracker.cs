using System.Runtime.InteropServices;
using LeanCore.Services;

namespace LeanCore.Core.EcoQoS;

public sealed record ForegroundChangedEventArgs(uint Pid, IntPtr Hwnd, bool IsFullscreen);

public sealed class ForegroundTracker : IDisposable
{
    private readonly NativeMethods.WinEventDelegate _hookProc;
    private IntPtr _hookHandle;
    private bool _disposed;

    public uint CurrentForegroundPid { get; private set; }
    public bool IsCurrentFullscreen { get; private set; }

    public event Action<ForegroundChangedEventArgs>? ForegroundChanged;

    public ForegroundTracker()
    {
        _hookProc = OnWinEvent;
    }

    public void Start()
    {
        if (_hookHandle != IntPtr.Zero) return;

        _hookHandle = NativeMethods.SetWinEventHook(
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            _hookProc,
            0,
            0,
            NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);

        IntPtr initialHwnd = NativeMethods.GetForegroundWindow();
        if (initialHwnd != IntPtr.Zero)
        {
            ProcessForegroundWindow(initialHwnd, raiseEvent: false);
        }
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (eventType != NativeMethods.EVENT_SYSTEM_FOREGROUND || hwnd == IntPtr.Zero)
        {
            return;
        }

        ProcessForegroundWindow(hwnd, raiseEvent: true);
    }

    private void ProcessForegroundWindow(IntPtr hwnd, bool raiseEvent)
    {
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return;

        bool isFullscreen = DetectFullscreenWindow(hwnd);
        CurrentForegroundPid = pid;
        IsCurrentFullscreen = isFullscreen;

        if (raiseEvent)
        {
            ForegroundChanged?.Invoke(new ForegroundChangedEventArgs(pid, hwnd, isFullscreen));
        }
    }

    private static bool DetectFullscreenWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        if (hwnd == NativeMethods.GetShellWindow() || hwnd == NativeMethods.GetDesktopWindow()) return false;
        if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return false;

        if (!NativeMethods.GetWindowRect(hwnd, out var winRect)) return false;

        IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return false;

        var monInfo = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (!NativeMethods.GetMonitorInfoW(monitor, ref monInfo)) return false;

        var mon = monInfo.rcMonitor;
        return winRect.Left <= mon.Left &&
               winRect.Top <= mon.Top &&
               winRect.Right >= mon.Right &&
               winRect.Bottom >= mon.Bottom;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_hookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }
}
