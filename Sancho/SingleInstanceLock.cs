namespace Sancho;

internal sealed class SingleInstanceLock : IDisposable
{
    private readonly Mutex _mutex;

    private SingleInstanceLock(Mutex mutex)
    {
        _mutex = mutex;
    }

    public static SingleInstanceLock? TryAcquire(string name)
    {
        var mutex = new Mutex(initiallyOwned: true, name, out var createdNew);

        // Decide by createdNew, not WaitOne: a mutex is re-entrant, so WaitOne would let the owning thread take it twice.
        if (createdNew)
        {
            return new SingleInstanceLock(mutex);
        }

        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        // ReleaseMutex must run on the owning thread; closing the handle frees the name the same way.
        _mutex.Dispose();
    }
}
