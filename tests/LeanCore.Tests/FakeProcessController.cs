using LeanCore.Services;

namespace LeanCore.Tests;

internal sealed class FakeProcessController : IProcessController
{
    public List<(uint Pid, ManagedPriority Priority)> EcoApplied { get; } = new();
    public List<uint> Restored { get; } = new();
    public List<uint> Trimmed { get; } = new();
    public List<uint> Terminated { get; } = new();

    public bool ApplyEcoQoS(uint pid, ManagedPriority targetPriority)
    {
        EcoApplied.Add((pid, targetPriority));
        return true;
    }

    public bool RestoreNormal(uint pid)
    {
        Restored.Add(pid);
        return true;
    }

    public bool TrimWorkingSet(uint pid)
    {
        Trimmed.Add(pid);
        return true;
    }

    public bool TerminateProcess(uint pid)
    {
        Terminated.Add(pid);
        return true;
    }
}
