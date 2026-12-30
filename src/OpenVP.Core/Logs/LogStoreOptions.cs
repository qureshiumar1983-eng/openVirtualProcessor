namespace OpenVP.Core.Logs;

/// <summary>How much of the log is kept on disk, and how much may wait in memory on its way there.</summary>
public sealed record LogStoreOptions
{
    public const long MinFileBytes = 64 * 1024, MinTotalBytes = 1024 * 1024, MaxTotalBytesAllowed = 100L * 1024 * 1024 * 1024;

    /// <summary>A day's file is closed and the next one started at this size. Never more than a quarter of <see cref="MaxTotalBytes"/>, so trimming doesn't throw away most of the log at once.</summary>
    public long MaxFileBytes { get; init; } = 10L * 1024 * 1024;
    /// <summary>The oldest files go when all of them together pass this size.</summary>
    public long MaxTotalBytes { get; init; } = 200L * 1024 * 1024;
    /// <summary>Files older than this many days go, whatever their size.</summary>
    public int RetentionDays { get; init; } = 30;
    /// <summary>How many lines may wait to be written. Lines that arrive while this many wait are dropped and counted.</summary>
    public int QueueLimit { get; init; } = 10_000;
    /// <summary>How long a line may wait so that several go to disk in one write. Errors are written at once.</summary>
    public TimeSpan WriteDelay { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>How long to wait before trying again when the disk refuses a write.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(5);

    internal long FileLimit => Math.Min(MaxFileBytes, MaxTotalBytes / 4);

    /// <summary>These options, or an <see cref="ArgumentException"/> that says which one is out of range.</summary>
    public LogStoreOptions Validate()
    {
        if (MaxFileBytes < MinFileBytes) throw new ArgumentException("The size of one log file must be at least 64 KB.");
        if (MaxTotalBytes is < MinTotalBytes or > MaxTotalBytesAllowed) throw new ArgumentException("The size of all log files together must be 1 MB to 100 GB.");
        if (RetentionDays is < 1 or > 3650) throw new ArgumentException("Log files can be kept for 1 to 3650 days.");
        if (QueueLimit is < 10 or > 200_000) throw new ArgumentException("The log queue can hold 10 to 200000 lines.");
        if (WriteDelay < TimeSpan.Zero || WriteDelay > TimeSpan.FromSeconds(60)) throw new ArgumentException("The log write delay must be 0 to 60 seconds.");
        if (RetryDelay < TimeSpan.FromMilliseconds(10) || RetryDelay > TimeSpan.FromMinutes(10)) throw new ArgumentException("The log retry delay must be 10 ms to 10 minutes.");
        return this;
    }
}

/// <summary>What the log store is doing, for a status page.</summary>
/// <param name="Queued">Lines that wait to be written.</param>
/// <param name="Written">Lines written since the store was opened.</param>
/// <param name="Dropped">Lines lost since the store was opened, because the queue was full or the disk refused them to the end.</param>
/// <param name="LastError">Why the last write failed; null when it worked.</param>
public sealed record LogStoreStatus(string Folder, int Files, long Bytes, DateOnly? OldestDay, int Queued, long Written, long Dropped, string? LastError, LogStoreOptions Options);
