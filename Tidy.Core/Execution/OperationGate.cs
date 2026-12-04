namespace Tidy.Core.Execution;

/// <summary>
/// One file operation batch (a cleanup or an undo) at a time, process-wide. The chat and
/// the tray live in one process, so this stops the tray's "Undo last cleanup" from
/// replaying a log the executor is still writing. In-memory on purpose: a marker on disk
/// could outlive a crash and block exactly the recovery the write-ahead log exists for.
/// </summary>
public static class OperationGate
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>True while a cleanup or an undo is running.</summary>
    public static bool IsBusy => Gate.CurrentCount == 0;

    internal static async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        return new Releaser();
    }

    private sealed class Releaser : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) Gate.Release();
        }
    }
}
