using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Gamey.App.Services;

/// <summary>One long piece of work (a game being prepared, the engine being built) with its progress.</summary>
public sealed partial class Job(string key, string title, Func<Job, CancellationToken, Task> work) : ObservableObject
{
    public string Key { get; } = key;
    public string Title { get; } = title;
    internal Func<Job, CancellationToken, Task> Work { get; } = work;
    internal CancellationTokenSource Cancel { get; } = new();

    [ObservableProperty] public partial double Fraction { get; private set; }
    /// <summary>There are no steps to count right now: the bar only shows that something happens.</summary>
    [ObservableProperty] public partial bool Uncounted { get; private set; } = true;
    [ObservableProperty] public partial string Step { get; private set; } = "";
    [ObservableProperty] public partial bool Running { get; internal set; }

    public string Percent => Uncounted ? "" : $"{(int)(Fraction * 100)}%";

    /// <summary>From any thread. Without a fraction the bar stops counting.</summary>
    public void Report(string step, double? fraction = null) => Dispatcher.UIThread.Post(() =>
    {
        Step = step; Uncounted = fraction is null; Fraction = fraction ?? 0;
        OnPropertyChanged(nameof(Percent));
    });
}

/// <summary>Does long work one after another, so two games never build at the same time. Used from the UI thread.</summary>
public sealed class WorkQueue
{
    private readonly List<Job> _jobs = new();
    private bool _busy;

    public IReadOnlyList<Job> Jobs => _jobs;
    public Job? Current => _jobs.FirstOrDefault(j => j.Running);
    public Job? Find(string key) => _jobs.FirstOrDefault(j => j.Key == key);

    /// <summary>A job was added, began or ended.</summary>
    public event Action? Changed;
    /// <summary>A job ended: with its error, or null when it is done or was stopped (the flag says which).</summary>
    public event Action<Job, Exception?, bool>? Ended;

    /// <summary>Adds the work unless the same is already waiting.</summary>
    public Job Add(Job job)
    {
        if (Find(job.Key) is { } known) return known;
        _jobs.Add(job);
        Changed?.Invoke();
        _ = RunAsync();
        return job;
    }

    public void Stop(string key)
    {
        if (Find(key) is not { } job) return;
        job.Cancel.Cancel();
        if (job.Running) return;   // it ends by itself
        _jobs.Remove(job);
        Ended?.Invoke(job, null, true);
        Changed?.Invoke();
    }

    public void StopAll() { foreach (var j in _jobs.ToList()) Stop(j.Key); }

    private async Task RunAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            while (_jobs.FirstOrDefault() is { } job)
            {
                job.Running = true;
                Changed?.Invoke();
                Exception? error = null;
                var stopped = false;
                try { await Task.Run(() => job.Work(job, job.Cancel.Token)); }
                catch (OperationCanceledException) { stopped = true; }
                catch (Exception ex) { error = ex; stopped = job.Cancel.IsCancellationRequested; }
                job.Running = false;
                _jobs.Remove(job);
                Ended?.Invoke(job, stopped ? null : error, stopped);
                Changed?.Invoke();
            }
        }
        finally { _busy = false; }
    }
}
