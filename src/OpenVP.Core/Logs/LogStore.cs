namespace OpenVP.Core.Logs;

/// <summary>
/// Keeps the log on disk: every line as JSON in <c>data/logs/log-YYYYMMDD-N.jsonl</c>, a file per UTC day and more when a day passes
/// <see cref="LogStoreOptions.MaxFileBytes"/>. Whoever logs only puts the line in a bounded queue; a thread of the store's own writes it, so
/// a slow or full disk never holds up a slot. When the queue is full, new lines are dropped, counted, and mentioned in the log itself.
/// <see cref="Search"/> and <see cref="Summarize"/> also see the lines that still wait. Safe to use from any thread; never throws while logging.
/// The text is stored as it was logged, so the files are readable by their owner only (Linux, macOS).
/// </summary>
public sealed partial class LogStore : IDisposable
{
    private const long MaxQueuedChars = 16L * 1024 * 1024;
    private const int MaxFiles = 5000, FlushBytes = 256 * 1024;
    private static readonly TimeSpan HousekeepingEvery = TimeSpan.FromHours(1);

    private readonly string _dir;
    private readonly Func<DateTimeOffset> _now;
    private readonly Thread _writer;
    private readonly object _gate = new();
    private readonly object _attachGate = new();
    private Processor? _processor;

    // All of these are guarded by _gate.
    private readonly List<LogFile> _files = new();         // oldest first
    private List<StoredLogEntry> _queue = new();
    private readonly List<StoredLogEntry> _writing = new(); // taken by the writer, not yet on disk; only the writer changes it
    private LogStoreOptions _options;
    private long _nextSeq = 1, _queuedChars, _writingChars, _written, _dropped, _droppedUnreported;
    private DateTimeOffset _firstDrop;
    private long _dueAt, _notBefore, _housekeepingAt;      // Environment.TickCount64
    private bool _stop;
    private string? _lastError;

    // Only the writer thread touches the open file.
    private FileStream? _stream;
    private bool _newFile;   // the newest file can't be carried on
    private readonly MemoryStream _buffer = new();

    /// <param name="dataDirectory">The data folder; the files go in its <c>logs</c> folder. An unusable folder doesn't throw: it shows in <see cref="Status"/> and is tried again.</param>
    public LogStore(string dataDirectory, LogStoreOptions? options = null, Func<DateTimeOffset>? clock = null)
    {
        _options = (options ?? new LogStoreOptions()).Validate();
        _dir = Path.Combine(Path.GetFullPath(dataDirectory), "logs");
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        FindFiles();
        _writer = new Thread(Run) { IsBackground = true, Name = "OpenVP log writer" };
        _writer.Start();
    }

    public string Folder => _dir;

    public LogStoreStatus Status
    {
        get
        {
            lock (_gate)
                return new(_dir, _files.Count, _files.Sum(f => f.Length), _files.Count == 0 ? null : _files.Min(f => f.Day), _queue.Count + _writing.Count, _written, _dropped, _lastError, _options);
        }
    }

    /// <summary>Changes the options now. Files that no longer fit go soon after.</summary>
    public void Configure(LogStoreOptions options)
    {
        options.Validate();
        lock (_gate) { _options = options; _housekeepingAt = 0; Monitor.PulseAll(_gate); }
    }

    /// <summary>Stores every line the processor logs from now on, until <see cref="Detach"/> or <see cref="Dispose"/>.</summary>
    public void Attach(Processor processor)
    {
        lock (_attachGate)
        {
            if (_processor != null) throw new InvalidOperationException("The log store already follows a processor.");
            _processor = processor;
            processor.LogWritten += OnLogWritten;
        }
    }

    public void Detach()
    {
        lock (_attachGate)
        {
            if (_processor != null) _processor.LogWritten -= OnLogWritten;
            _processor = null;
        }
    }

    private void OnLogWritten(LogEntry e) => Add(e);

    /// <summary>Queues a line. Never waits for the disk and never throws. False when the line was dropped.</summary>
    public bool Add(LogEntry entry)
    {
        var message = LogLines.Cut(entry.Message, LogLines.MaxMessage) ?? "";
        var detail = LogLines.Cut(entry.Detail, LogLines.MaxDetail);
        var level = LogLines.Cut(entry.Level, 32) ?? "Info";
        lock (_gate)
        {
            if (_stop) return false;
            if (_queue.Count + _writing.Count >= _options.QueueLimit || _queuedChars + _writingChars + message.Length + (detail?.Length ?? 0) > MaxQueuedChars)
            {
                if (_droppedUnreported++ == 0) _firstDrop = entry.Time;
                _dropped++;
                return false;
            }
            ReportDrops();
            Enqueue(entry.Time, entry.Slot, level, message, detail, entry.FromProgram);
            return true;
        }
    }

    // Called with the lock held, when there is room again. One line more than the limit is fine.
    private void ReportDrops()
    {
        if (_droppedUnreported == 0) return;
        var text = $"{_droppedUnreported} log line{(_droppedUnreported == 1 ? "" : "s")} since {_firstDrop:yyyy-MM-dd HH:mm:ss} couldn't be kept on disk: they came faster than the disk took them.";
        _droppedUnreported = 0;
        Enqueue(_now(), 0, "Warning", text, null, false);
    }

    // Called with the lock held.
    private void Enqueue(DateTimeOffset time, int slot, string level, string message, string? detail, bool fromProgram)
    {
        _queue.Add(new StoredLogEntry(_nextSeq++, time, slot, level, message, detail, fromProgram));
        _queuedChars += message.Length + (detail?.Length ?? 0);
        // Wake the writer only when that changes when it has to write.
        var due = Environment.TickCount64;
        if (_queue.Count < _options.QueueLimit / 2 && Rank(level) < 3) due += (long)_options.WriteDelay.TotalMilliseconds;
        if (_queue.Count == 1 || due < _dueAt) { _dueAt = due; Monitor.PulseAll(_gate); }
    }

    /// <summary>Waits until everything logged so far is on disk. False if that took longer than <paramref name="timeout"/>.</summary>
    public bool Flush(TimeSpan timeout)
    {
        var end = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        lock (_gate)
        {
            var last = _nextSeq - 1;
            while ((_writing.Count > 0 && _writing[0].Seq <= last) || (_queue.Count > 0 && _queue[0].Seq <= last))
            {
                var left = end - Environment.TickCount64;
                if (left <= 0 || !_writer.IsAlive) return false;
                if (_queue.Count > 0 && _dueAt > Environment.TickCount64) { _dueAt = 0; Monitor.PulseAll(_gate); }
                Monitor.Wait(_gate, (int)Math.Min(left, 1000));
            }
            return true;
        }
    }

    /// <summary>Stops following the processor and writes what still waits (for at most 5 seconds). What was stored can still be searched.</summary>
    public void Dispose()
    {
        Detach();
        lock (_gate) { _stop = true; Monitor.PulseAll(_gate); }
        if (Thread.CurrentThread != _writer) _writer.Join(TimeSpan.FromSeconds(5));
    }

    // ------------------------------------------------------------------ the writer thread

    private void Run()
    {
        while (true)
        {
            bool stopping, housekeeping;
            lock (_gate)
            {
                while (true)
                {
                    var now = Environment.TickCount64;
                    var waiting = _writing.Count > 0 || _queue.Count > 0;
                    var wait = _housekeepingAt - now;
                    if (waiting) wait = Math.Min(wait, Math.Max(_writing.Count > 0 ? now : _dueAt, _notBefore) - now);
                    if (_stop || wait <= 0) break;
                    Monitor.Wait(_gate, (int)Math.Min(wait, int.MaxValue));
                }
                stopping = _stop;
                housekeeping = Environment.TickCount64 >= _housekeepingAt;
                if (housekeeping) _housekeepingAt = Environment.TickCount64 + (long)HousekeepingEvery.TotalMilliseconds;
                // After a failed write the same lines are tried again first.
                if (_writing.Count == 0 && _queue.Count > 0)
                {
                    _writing.AddRange(_queue); _writingChars = _queuedChars;
                    _queue = new(); _queuedChars = 0;
                }
            }
            var ok = true;
            try
            {
                if (housekeeping) Trim();
                if (_writing.Count > 0 && (stopping || Environment.TickCount64 >= Interlocked.Read(ref _notBefore))) WriteAll();
            }
            catch (Exception e)   // whatever is wrong with the disk, OpenVP keeps running
            {
                ok = false;
                CloseFile();
                lock (_gate) { _lastError = e.Message; _notBefore = Environment.TickCount64 + (long)_options.RetryDelay.TotalMilliseconds; }
            }
            lock (_gate)
            {
                if (ok && _writing.Count == 0)
                {
                    if (_queue.Count < _options.QueueLimit) ReportDrops();
                    if (_stop && _queue.Count == 0) break;
                }
                else if (!ok && stopping)
                {
                    // The last try failed too.
                    _dropped += _writing.Count + _queue.Count;
                    _writing.Clear(); _queue.Clear(); _writingChars = _queuedChars = 0;
                    break;
                }
            }
        }
        CloseFile();
        lock (_gate) Monitor.PulseAll(_gate);
    }

    private void WriteAll()
    {
        // Someone deleted the file or its folder: start another one instead of writing where nobody can see it.
        if (_stream != null && !File.Exists(_stream.Name)) { CloseFile(); _newFile = true; lock (_gate) _files.RemoveAll(f => !File.Exists(f.Path)); }
        _buffer.SetLength(0);
        var buffered = 0;
        while (buffered < _writing.Count)
        {
            var e = _writing[buffered];
            LogFile? file; long limit;
            lock (_gate) { file = _files.Count == 0 ? null : _files[^1]; limit = _options.FileLimit; }
            var before = _buffer.Length;
            LogLines.Write(_buffer, e);
            if (_newFile || file == null || !file.Takes(e.Time) || (file.Length + _buffer.Length > limit && file.Length + before > 0))
            {
                _buffer.SetLength(before);
                buffered = Commit(buffered);
                StartFile(LogFileDay(e.Time), e.Seq);
                continue;
            }
            if (_stream == null)
            {
                OpenFile(file);
                _buffer.SetLength(before);
                continue;   // the file's length may have changed
            }
            buffered++;
            if (_buffer.Length >= FlushBytes) buffered = Commit(buffered);
        }
        Commit(buffered);
        if (OverTotal()) Trim();
    }

    private static DateOnly LogFileDay(DateTimeOffset time) => DateOnly.FromDateTime(time.UtcDateTime);

    /// <summary>Puts the first <paramref name="count"/> lines, now in the buffer, in the file and takes them off the list. Returns how many are left in the buffer: none.</summary>
    private int Commit(int count)
    {
        if (count == 0) return 0;
        _stream!.Write(_buffer.GetBuffer(), 0, (int)_buffer.Length);
        _stream.Flush();
        lock (_gate)
        {
            _files[^1] = _files[^1] with { Length = _files[^1].Length + _buffer.Length };
            for (var i = 0; i < count; i++) _writingChars -= _writing[i].Message.Length + (_writing[i].Detail?.Length ?? 0);
            _writing.RemoveRange(0, count);
            _written += count;
            _lastError = null;
            Monitor.PulseAll(_gate);
        }
        _buffer.SetLength(0);
        return 0;
    }

    private void StartFile(DateOnly day, long first)
    {
        CloseFile();
        MakeFolder();
        var path = Path.Combine(_dir, LogFile.NameFor(day, first));
        // Only this store's own failed try can have left a file for a line that isn't written yet.
        _stream = new FileStream(path, OwnerOnly(FileMode.Create));
        _newFile = false;
        lock (_gate) _files.Add(new LogFile(path, day, first, 0));
        if (OverTotal()) Trim();
    }

    /// <summary>Carries on with the newest file, after a restart or a failed write.</summary>
    private void OpenFile(LogFile file)
    {
        MakeFolder();
        if (!File.Exists(file.Path)) { _newFile = true; lock (_gate) _files.Remove(file); return; }
        var s = new FileStream(file.Path, OwnerOnly(FileMode.Open));
        try
        {
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(s.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            // Longer than what was committed: half a write that failed, and those lines are written again.
            if (s.Length > file.Length) s.SetLength(file.Length);
            var length = s.Length;
            if (length > 0)
            {
                s.Position = length - 1;
                if (s.ReadByte() != '\n') { s.WriteByte((byte)'\n'); s.Flush(); length++; }   // the last run was cut off in the middle of a line
            }
            lock (_gate) _files[^1] = file with { Length = length };
            _stream = s;
        }
        catch { s.Dispose(); throw; }
    }

    private static FileStreamOptions OwnerOnly(FileMode mode)
    {
        var o = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = FileShare.Read | FileShare.Delete, BufferSize = 0 };
        if (mode == FileMode.Create && !OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return o;
    }

    private void MakeFolder()
    {
        if (Directory.Exists(_dir)) return;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_dir);
        else Directory.CreateDirectory(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private void CloseFile()
    {
        try { _stream?.Dispose(); } catch { }
        _stream = null;
    }

    private bool OverTotal()
    {
        lock (_gate)
        {
            if (_files.Count == 0) return false;
            var newest = _files[^1].Length;
            return _files.Count > MaxFiles || _files.Sum(f => f.Length) - newest > _options.MaxTotalBytes - Math.Max(_options.FileLimit, newest);
        }
    }

    /// <summary>
    /// Deletes files that are too old, then the oldest until the rest fits with room for one full file, so the total never passes its limit.
    /// The newest file always stays.
    /// </summary>
    private void Trim()
    {
        List<LogFile> files; LogStoreOptions o;
        lock (_gate) { files = _files.ToList(); o = _options; }
        var oldest = LogFileDay(_now()).DayNumber - o.RetentionDays;
        // The newest file is closed only when the next line needs another one, so it counts at its full size.
        var total = files.Take(files.Count - 1).Sum(f => f.Length);
        var room = o.MaxTotalBytes - Math.Max(o.FileLimit, files.Count == 0 ? 0 : files[^1].Length);
        var count = files.Count;
        for (var i = 0; i < files.Count - 1; i++)
        {
            var f = files[i];
            if (f.Day.DayNumber >= oldest && total <= room && count <= MaxFiles) continue;
            try { File.Delete(f.Path); }
            catch (DirectoryNotFoundException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }   // in use: the next round gets it
            total -= f.Length; count--;
            lock (_gate) _files.Remove(f);
        }
    }

    // ------------------------------------------------------------------ start-up

    /// <summary>Finds the files of earlier runs and the number to carry on from.</summary>
    private void FindFiles()
    {
        try
        {
            if (!Directory.Exists(_dir)) return;
            _files.AddRange(new DirectoryInfo(_dir).EnumerateFiles("log-*.jsonl").Select(LogFile.Find).OfType<LogFile>().OrderBy(f => f.First));
            if (_files.Count == 0) return;
            var last = _files[^1];
            _nextSeq = last.First;
            using var s = LogLines.Open(last.Path);
            long damaged = 0;
            foreach (var line in LogLines.Backward(s, last.Length))
            {
                if (line is { } l && LogLines.Read(l.Span, last) is { } e) { _nextSeq = e.Seq + 1; break; }
                damaged++;
            }
            _nextSeq += damaged;   // the damaged lines had numbers too
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Can't tell which numbers were used: carry on from one that certainly wasn't.
            _nextSeq = Math.Max(_nextSeq, _now().ToUnixTimeMilliseconds() * 1000);
            _newFile = true;
            _lastError = e.Message;
        }
    }

    /// <summary>Info 0, Notice 1, Warning 2, Error 3; anything else a program made up is 0.</summary>
    public static int Rank(string? level) => (level ?? "").Trim().ToLowerInvariant() switch { "error" => 3, "warning" or "warn" => 2, "notice" => 1, _ => 0 };
}
