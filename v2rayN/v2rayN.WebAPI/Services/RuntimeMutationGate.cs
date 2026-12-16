namespace v2rayN.WebAPI.Services;

/// <summary>
/// Serializes Web-owned mutations of ServiceLib's shared configuration and SQLite state.
/// Subscription downloads run outside this gate; only their configuration/database writes
/// are ordered with other Web mutations.
/// </summary>
public sealed class RuntimeMutationGate
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private long _version;
    private int _active;

    public long Version => Volatile.Read(ref _version);

    public bool IsActive => Volatile.Read(ref _active) != 0;

    public async Task RunAsync(Func<Task> mutation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        await _semaphore.WaitAsync(cancellationToken);
        Interlocked.Exchange(ref _active, 1);
        try
        {
            await mutation();
        }
        finally
        {
            Interlocked.Increment(ref _version);
            Interlocked.Exchange(ref _active, 0);
            _semaphore.Release();
        }
    }

    public async Task<T> RunAsync<T>(Func<Task<T>> mutation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mutation);
        await _semaphore.WaitAsync(cancellationToken);
        Interlocked.Exchange(ref _active, 1);
        try
        {
            return await mutation();
        }
        finally
        {
            Interlocked.Increment(ref _version);
            Interlocked.Exchange(ref _active, 0);
            _semaphore.Release();
        }
    }
}
