using System;
using System.Threading;
using System.Threading.Tasks;

namespace MoChiTodo;

internal sealed class LanChangeFeed
{
    private readonly object gate = new();
    private string version = Guid.NewGuid().ToString("N");
    private TaskCompletionSource<string> next = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Current { get { lock (gate) return version; } }

    public void Advance()
    {
        lock (gate)
        {
            version = Guid.NewGuid().ToString("N");
            next.TrySetResult(version);
            next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public async Task<string> WaitAsync(string previous, CancellationToken stop)
    {
        Task<string> signal;
        lock (gate)
        {
            if (version != previous) return version;
            signal = next.Task;
        }
        try { return await signal.WaitAsync(TimeSpan.FromSeconds(22), stop); }
        catch (TimeoutException) { return Current; }
    }
}
