using System.Threading.Channels;

namespace AGY.PC.Core;

/// <summary>
/// Decouples background execution (state persistence, file/SCP transfers, hybrid builds, and network I/O)
/// from the WinUI UI thread so slow I/O, DPAPI encryption, or builds can never deadlock or freeze the UI.
/// </summary>
public sealed class ExecutionEngine : IDisposable {
    private readonly Channel<Func<Task>> persistenceChannel = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions {
        SingleReader = true,
        SingleWriter = false
    });
    private readonly SemaphoreSlim transferGate = new(3, 3);
    private readonly CancellationTokenSource shutdownCts = new();
    private readonly Task persistenceWorker;
    private int disposed;

    public ExecutionEngine() {
        persistenceWorker = Task.Run(DrainPersistenceAsync);
    }

    public void EnqueuePersistence(Action writeAction) {
        if (Volatile.Read(ref disposed) != 0) return;
        persistenceChannel.Writer.TryWrite(() => {
            writeAction();
            return Task.CompletedTask;
        });
    }

    public Task FlushPersistenceAsync(Action finalWrite, TimeSpan? timeout = null) {
        if (Volatile.Read(ref disposed) != 0) {
            finalWrite();
            return Task.CompletedTask;
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        persistenceChannel.Writer.TryWrite(() => {
            try {
                finalWrite();
                tcs.TrySetResult();
            } catch (Exception ex) {
                tcs.TrySetException(ex);
            }
            return Task.CompletedTask;
        });
        return timeout is { } limit ? tcs.Task.WaitAsync(limit) : tcs.Task;
    }

    public Task RunOffUiAsync(Func<Task> work, CancellationToken ct = default) =>
        Task.Run(work, ct);

    public Task<T> RunOffUiAsync<T>(Func<Task<T>> work, CancellationToken ct = default) =>
        Task.Run(work, ct);

    public async Task RunTransferAsync(Func<CancellationToken, Task> transfer, CancellationToken ct = default) {
        await transferGate.WaitAsync(ct).ConfigureAwait(false);
        try {
            await Task.Run(() => transfer(ct), ct).ConfigureAwait(false);
        } finally {
            transferGate.Release();
        }
    }

    public async Task<T> RunTransferAsync<T>(Func<CancellationToken, Task<T>> transfer, CancellationToken ct = default) {
        await transferGate.WaitAsync(ct).ConfigureAwait(false);
        try {
            return await Task.Run(() => transfer(ct), ct).ConfigureAwait(false);
        } finally {
            transferGate.Release();
        }
    }

    private async Task DrainPersistenceAsync() {
        var reader = persistenceChannel.Reader;
        try {
            while (await reader.WaitToReadAsync(shutdownCts.Token).ConfigureAwait(false)) {
                Func<Task>? latest = null;
                while (reader.TryRead(out var item)) {
                    latest = item;
                }
                if (latest is not null) {
                    try { await latest().ConfigureAwait(false); } catch { }
                }
            }
        } catch (OperationCanceledException) { }
    }

    public void Dispose() {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        persistenceChannel.Writer.TryComplete();
        try { persistenceWorker.Wait(TimeSpan.FromSeconds(2)); } catch { }
        shutdownCts.Cancel();
        shutdownCts.Dispose();
        transferGate.Dispose();
    }
}
