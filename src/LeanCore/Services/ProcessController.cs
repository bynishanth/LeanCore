using System.Runtime.InteropServices;

namespace LeanCore.Services;

public enum ManagedPriority
{
    Normal,
    BelowNormal,
    Idle
}

public interface IProcessController
{
    bool ApplyEcoQoS(uint pid, ManagedPriority targetPriority);
    bool RestoreNormal(uint pid);
    bool TrimWorkingSet(uint pid);
    bool TerminateProcess(uint pid);
}

public sealed class Win32ProcessController : IProcessController
{
    public bool ApplyEcoQoS(uint pid, ManagedPriority targetPriority)
    {
        IntPtr hProcess = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            pid);

        if (hProcess == IntPtr.Zero) return false;

        try
        {
            var throttlingState = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
            {
                Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED
            };

            bool ecoOk = NativeMethods.SetProcessInformation(
                hProcess,
                NativeMethods.ProcessPowerThrottling,
                ref throttlingState,
                (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());

            uint priorityClass = targetPriority switch
            {
                ManagedPriority.Idle => NativeMethods.IDLE_PRIORITY_CLASS,
                ManagedPriority.BelowNormal => NativeMethods.BELOW_NORMAL_PRIORITY_CLASS,
                _ => NativeMethods.NORMAL_PRIORITY_CLASS
            };

            bool prioOk = NativeMethods.SetPriorityClass(hProcess, priorityClass);
            return ecoOk || prioOk;
        }
        finally
        {
            NativeMethods.CloseHandle(hProcess);
        }
    }

    public bool RestoreNormal(uint pid)
    {
        IntPtr hProcess = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            pid);

        if (hProcess == IntPtr.Zero) return false;

        try
        {
            var throttlingState = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
            {
                Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask = 0
            };

            bool ecoOk = NativeMethods.SetProcessInformation(
                hProcess,
                NativeMethods.ProcessPowerThrottling,
                ref throttlingState,
                (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());

            bool prioOk = NativeMethods.SetPriorityClass(hProcess, NativeMethods.NORMAL_PRIORITY_CLASS);
            return ecoOk || prioOk;
        }
        finally
        {
            NativeMethods.CloseHandle(hProcess);
        }
    }

    public bool TrimWorkingSet(uint pid)
    {
        IntPtr hProcess = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_SET_QUOTA | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            pid);

        if (hProcess == IntPtr.Zero) return false;

        try
        {
            if (NativeMethods.EmptyWorkingSet(hProcess))
            {
                return true;
            }

            return NativeMethods.SetProcessWorkingSetSizeEx(hProcess, new IntPtr(-1), new IntPtr(-1), 0);
        }
        finally
        {
            NativeMethods.CloseHandle(hProcess);
        }
    }

    public bool TerminateProcess(uint pid)
    {
        IntPtr hProcess = NativeMethods.OpenProcess(NativeMethods.PROCESS_TERMINATE, false, pid);
        if (hProcess == IntPtr.Zero) return false;

        try
        {
            return NativeMethods.TerminateProcess(hProcess, 1);
        }
        finally
        {
            NativeMethods.CloseHandle(hProcess);
        }
    }
}
