using System.Collections.Concurrent;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Util;

public class ProcTests
{
    /// <summary>Like a UI thread: runs queued work one item at a time on a single thread.</summary>
    private sealed class SingleThreadContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback, object?)> _queue = new();
        private readonly Thread _thread;

        public SingleThreadContext()
        {
            _thread = new Thread(() =>
            {
                SetSynchronizationContext(this);
                foreach (var (cb, state) in _queue.GetConsumingEnumerable()) cb(state);
            }) { IsBackground = true };
            _thread.Start();
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
        public void Dispose() => _queue.CompleteAdding();
    }

    [Fact]
    public void The_blocking_wrapper_does_not_deadlock_on_a_ui_like_thread()
    {
        // The app calls Proc.Run from its UI thread. Before the fix its awaits tried to resume on that blocked thread.
        using var ui = new SingleThreadContext();
        var finished = new ManualResetEventSlim();
        ProcResult? result = null;
        ui.Post(_ => { result = Proc.Run("/bin/echo", ["hello"]); finished.Set(); }, null);

        Assert.True(finished.Wait(TimeSpan.FromSeconds(15)), "Proc.Run hung on a single-threaded context (deadlock)");
        Assert.Equal("hello", result!.Stdout.Trim());
    }

    [Fact]
    public void The_blocking_wrapper_with_input_does_not_deadlock_either()
    {
        using var ui = new SingleThreadContext();
        var finished = new ManualResetEventSlim();
        ProcResult? result = null;
        ui.Post(_ => { result = Proc.Run("/bin/cat", [], stdin: "from stdin"); finished.Set(); }, null);

        Assert.True(finished.Wait(TimeSpan.FromSeconds(15)), "Proc.Run with stdin hung on a single-threaded context (deadlock)");
        Assert.Equal("from stdin", result!.Stdout.Trim());
    }

    [Fact]
    public void The_real_drive_probe_works_on_a_ui_like_thread()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var ui = new SingleThreadContext();
        var finished = new ManualResetEventSlim();
        Gamey.Core.Storage.VolumeInfo? info = null;
        ui.Post(_ => { info = new Gamey.Core.Storage.DiskutilVolumeProbe().Probe(Path.GetTempPath()); finished.Set(); }, null);
        Assert.True(finished.Wait(TimeSpan.FromSeconds(15)), "the drive check hung on a single-threaded context (deadlock)");
        Assert.False(string.IsNullOrEmpty(info!.FileSystem));
    }
}
