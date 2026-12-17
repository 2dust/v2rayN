namespace ServiceLib.Common;

/// <summary>
/// Returns unused memory to the OS while the app is idle.
/// <para>
/// The UI framework leaves many short-lived native-backed objects (e.g. text glyph runs) to
/// finalizers instead of disposing them. On machines with plenty of RAM the GC rarely runs a
/// full collection, so that garbage piles up in gen2 for days and the process footprint keeps
/// growing. A periodic aggressive, compacting collection reclaims it and decommits the freed
/// pages so the footprint shrinks.
/// </para>
/// </summary>
public static class MemoryUtils
{
    private static readonly string _tag = "MemoryUtils";
    private static int _running;
    private static long _lastTrimTicks;

    /// <summary>
    /// Minimum interval between two trims, so bursts of show/hide events don't pile up GCs.
    /// </summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Schedule a trim on a background thread after <paramref name="delay"/>.
    /// </summary>
    public static void TrimInBackground(TimeSpan delay)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay).ConfigureAwait(false);
                }
                Trim();
            }
            catch (Exception ex)
            {
                Logging.SaveLog(_tag, ex);
            }
        });
    }

    /// <summary>
    /// Run a full blocking, compacting collection, let pending finalizers release their native
    /// resources, collect again, and decommit free memory. Must not be called on the UI thread.
    /// </summary>
    public static void Trim()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _lastTrimTicks) < (long)MinInterval.TotalMilliseconds)
        {
            return;
        }
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            // Aggressive mode compacts everything and decommits as much free memory as possible.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        finally
        {
            Interlocked.Exchange(ref _lastTrimTicks, Environment.TickCount64);
            Interlocked.Exchange(ref _running, 0);
        }
    }
}
