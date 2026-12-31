namespace OpenVP.Core.Testing;

/// <summary>What <see cref="ThrowawayJobs{T}"/> has to know of a run.</summary>
public interface IThrowawayRun
{
    int Slot { get; }
    /// <summary>Null while it is going on.</summary>
    DateTimeOffset? Finished { get; }
}

/// <summary>
/// Long work in throwaway processors that somebody started: one at a time, stopped by a person or a time limit, and the last run of each slot kept in memory.
/// </summary>
public sealed class ThrowawayJobs<T> : IDisposable where T : class, IThrowawayRun
{
    /// <summary>One run. The work replaces <see cref="Run"/> as it goes on.</summary>
    public sealed class Job
    {
        private volatile T _run = null!;
        internal readonly CancellationTokenSource Cts = new();
        internal Task Task = Task.CompletedTask;
        private volatile string? _stoppedBy;

        public T Run { get => _run; set => _run = value; }
        public CancellationToken Cancel => Cts.Token;
        /// <summary>Who stopped it, or null: then it was the shutdown.</summary>
        public string? StoppedBy { get => _stoppedBy; internal set => _stoppedBy = value; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<int, Job> _jobs = new();
    private bool _disposed;

    /// <summary>A run ended, however it went. Raised on its own thread.</summary>
    public event Action<T>? Finished;

    /// <summary>What else is running in throwaway processors, in a sentence, so that a run doesn't start beside it; null when nothing is.</summary>
    public Func<string?>? Busy { get; set; }

    public T? Get(int slot) { lock (_gate) return _jobs.GetValueOrDefault(slot)?.Run; }
    public bool Running { get { lock (_gate) return _jobs.Values.Any(j => j.Run.Finished == null); } }

    /// <summary>Starts <paramref name="work"/>, which returns the run as it ended (<see cref="IThrowawayRun.Finished"/> set) and doesn't throw. Returns at once.</summary>
    /// <exception cref="InvalidOperationException">Something is running already.</exception>
    public T Start(T first, Func<Job, Task<T>> work)
    {
        var other = Busy?.Invoke();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_jobs.Values.Any(x => x.Run.Finished == null)) throw new InvalidOperationException("One of these is running on this OpenVP already. Try again when it is done.");
            if (other != null) throw new InvalidOperationException(other);
            var job = new Job { Run = first };
            _jobs[first.Slot] = job;
            job.Task = Task.Run(async () =>
            {
                job.Run = await work(job).ConfigureAwait(false);
                try { Finished?.Invoke(job.Run); } catch (Exception) { /* a listener's trouble */ }
            });
            return first;
        }
    }

    /// <summary>Stops the run in a slot at once. False when there is none.</summary>
    public bool Stop(int slot, string who)
    {
        lock (_gate)
        {
            if (_jobs.GetValueOrDefault(slot) is not { Run.Finished: null } j) return false;
            j.StoppedBy ??= who;
            _ = j.Cts.CancelAsync();
            return true;
        }
    }

    /// <summary>Waits for the run in a slot to end, for at most this long.</summary>
    public async Task WaitAsync(int slot, TimeSpan max, CancellationToken cancel = default)
    {
        Task? t;
        lock (_gate) t = _jobs.GetValueOrDefault(slot)?.Task;
        if (t != null) try { await t.WaitAsync(max, cancel).ConfigureAwait(false); } catch (TimeoutException) { }
    }

    public void Dispose()
    {
        List<Job> all;
        lock (_gate) { if (_disposed) return; _disposed = true; all = _jobs.Values.ToList(); }
        foreach (var j in all) j.Cts.Cancel();
        try { Task.WaitAll(all.Select(j => j.Task).ToArray(), TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
    }
}
