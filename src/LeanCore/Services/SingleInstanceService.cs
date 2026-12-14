namespace LeanCore.Services;

public sealed class SingleInstanceService : IDisposable
{
    private readonly Mutex _mutex;
    public bool IsPrimaryInstance { get; }

    public SingleInstanceService(string mutexName = @"Local\LeanCore_SingleInstance_Mutex")
    {
        _mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        IsPrimaryInstance = createdNew;
    }

    public void Dispose()
    {
        if (IsPrimaryInstance)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
    }
}
