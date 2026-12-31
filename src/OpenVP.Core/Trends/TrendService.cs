using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Reports;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Trends;

/// <summary>
/// Early warnings (docs/early-warnings.md): notices that a device answers slower, drops out more often, or that a program or OpenVP itself runs heavier than it usually does at
/// this time of day. It only sums up what is measured anyway: <see cref="DeviceWatches.ReplyTimes"/>, the metrics history, the log, and the room's history
/// (<see cref="RoomWearService"/>). One value an hour is kept for 35 days in <c>history/trends</c>. Never touches a room, never runs on a slot's thread.
/// </summary>
public sealed class TrendService : IDisposable
{
    /// <summary>In place of a slot number: what belongs to OpenVP as a whole.</summary>
    public const int Whole = 0;
    public const int KeepDays = 35, BaselineDays = 28, HoursInARow = 3;
    private const int MinReplies = 10, MinSends = 20, MinMinutes = 30, MaxSamples = 2000, MaxKeys = 300;
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(20), MaxStep = TimeSpan.FromSeconds(90), Quiet = TimeSpan.FromDays(2);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private const long MaxBytes = 32 * 1024 * 1024;

    /// <summary>One watched device in the hour that is going on.</summary>
    private sealed class Watched
    {
        public string Target = "", Name = "";
        public long Answered, Missed;             // the watch's counters when last looked at
        public long HourAnswered, HourMissed;
        public readonly List<double> Ms = new();
        public int Stride = 1, Skip;
        public bool Seen;
        public void Add(double ms)
        {
            if (Skip-- > 0) return;
            Skip = Stride - 1;
            Ms.Add(ms);
            if (Ms.Count < MaxSamples) return;
            // Every second one goes, and from now on only every second one is taken: the middle stays the middle.
            for (var i = 0; i < Ms.Count / 2; i++) Ms[i] = Ms[i * 2];
            Ms.RemoveRange(Ms.Count / 2, Ms.Count - Ms.Count / 2);
            Stride *= 2;
        }
        public void NewHour() { HourAnswered = HourMissed = 0; Ms.Clear(); Stride = 1; Skip = 0; }
    }

    private sealed class Room
    {
        public TrendFile File = new();
        public string? Problem;
        public readonly Dictionary<string, Watched> Watches = new();
        public TimeSpan Ran;
        public int Errors, ErrorsBefore;   // Errors: written on any thread
    }

    private readonly Processor _processor;
    private readonly RoomWearService? _wear;
    private readonly RoomModels? _rooms;
    private readonly AlertEngine? _alerts;
    private readonly Func<DateTimeOffset, DateTimeOffset, IReadOnlyList<HistoryPoint>>? _metrics;
    private readonly Func<int, string> _name;
    private readonly Func<int, string?>? _busy;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;
    private readonly object _gate = new();
    private readonly Room[] _all;   // 0 is OpenVP as a whole
    private readonly Timer? _timer;
    private DateTime _hour;
    private DateTimeOffset _hourStart, _last;
    private int _busyTick;
    private volatile bool _disposed;

    /// <param name="metrics">The metrics history's minutes between two times, or null when it isn't kept.</param>
    /// <param name="busy">Says "replaying" while a recording is played into the slot: that isn't the room.</param>
    public TrendService(Processor processor, RoomWearService? wear = null, RoomModels? rooms = null, AlertEngine? alerts = null, Func<DateTimeOffset, DateTimeOffset, IReadOnlyList<HistoryPoint>>? metrics = null,
        Func<int, string>? nameOf = null, Func<int, string?>? busy = null, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null, bool autoStart = true)
    {
        (_processor, _wear, _rooms, _alerts, _metrics, _busy) = (processor, wear, rooms, alerts, metrics, busy);
        _name = nameOf ?? (n => $"Slot {n}"); _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _all = Enumerable.Range(0, processor.Slots.Count + 1).Select(_ => new Room()).ToArray();
        Reload();
        processor.LogWritten += OnLog;
        if (autoStart) _timer = new Timer(_ => Tick(), null, Every, Every);
    }

    private void OnLog(LogEntry e) { if (e.Level == "Error" && e.Slot > 0 && e.Slot < _all.Length) Interlocked.Increment(ref _all[e.Slot].Errors); }

    private DateTime Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _zone).DateTime;
    private static DateTime Floor(DateTime t) => new(t.Year, t.Month, t.Day, t.Hour, 0, 0);
    private DateTimeOffset Utc(DateTime local) { while (_zone.IsInvalidTime(local)) local = local.AddMinutes(30); return new DateTimeOffset(local, _zone.GetUtcOffset(local)); }
    private Room Of(int slot) => slot >= 0 && slot < _all.Length ? _all[slot] : throw new KeyNotFoundException($"Slot {slot} doesn't exist.");
    private static string AlertKey(int slot, string key) => $"{AlertKinds.EarlyWarning}:{slot}:{key}";

    // ------------------------------------------------------------------ measuring

    /// <summary>Takes what was measured since the last time, and judges the hour when it is over. The timer calls it every 20 seconds.</summary>
    public void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _busyTick, 1) == 1) return;
        List<Action> tell = [];
        try
        {
            var now = _clock();
            lock (_gate)
            {
                if (_disposed) return;
                var hour = Floor(Local(now));
                if (_hour == default) (_hour, _hourStart) = (hour, now);
                var step = now - _last;
                foreach (var slot in _processor.Slots)
                    try { Measure(slot, _all[slot.Number], step > TimeSpan.Zero && step <= MaxStep ? step : TimeSpan.Zero); } catch (Exception e) { Trouble(slot.Number, e.Message); }
                _last = now;
                if (hour != _hour)
                {
                    // Two hours can have the same name when the clocks go back; the later one then counts.
                    var points = Points(now);
                    for (var n = 0; n < _all.Length; n++) try { Close(n, points, now, tell); } catch (Exception e) { Trouble(n, e.Message); }
                    (_hour, _hourStart) = (hour, now);
                }
                // Told before OpenVP restarted: it still goes on.
                if (_alerts != null)
                    for (var n = 0; n < _all.Length; n++)
                        foreach (var (key, s) in _all[n].File.States)
                            if (s.Warning != null && !tell.Any() && !_alerts.IsActive(AlertKey(n, key))) { var c = Alert(n, key, s); tell.Add(() => _alerts.Restore(c)); }
            }
            foreach (var t in tell) t();
        }
        finally { Volatile.Write(ref _busyTick, 0); }
    }

    private void Trouble(int slot, string why)
    {
        var text = $"The early warnings couldn't be worked out: {why}";
        var r = _all[slot];
        if (r.Problem == text) return;
        r.Problem = text;
        if (slot > 0) _processor.Slot(slot).Log("Warning", text);
    }

    private void Measure(ProgramSlot slot, Room r, TimeSpan step)
    {
        // A test clock, a stop in the debugger or a recording isn't how the room usually is.
        var real = slot.State == SlotState.Running && slot.Clock.IsPlain && !slot.Stepper.IsPaused && _busy?.Invoke(slot.Number) != "replaying";
        if (real) r.Ran += step;
        foreach (var w in r.Watches.Values) w.Seen = false;
        var watches = slot.Io.DeviceWatches;
        if (watches.Active)
            foreach (var v in watches.All.Where(v => v.Watch.Enabled))
            {
                var target = $"{v.Watch.Kind}|{v.Watch.Target}";
                if (!r.Watches.TryGetValue(v.Watch.Id, out var w) || w.Target != target) r.Watches[v.Watch.Id] = w = new Watched { Target = target, Answered = v.Answered, Missed = v.Missed };
                (w.Seen, w.Name) = (true, v.Watch.Name);
                if (v.Answered < w.Answered || v.Missed < w.Missed) (w.Answered, w.Missed) = (0, 0);   // the watch started again
                // While it doesn't answer at all there is an alert of its own.
                if (real && v.AnsweredBy == null && v.State != DeviceWatchState.NotAnswering)
                {
                    foreach (var t in watches.ReplyTimes(v.Watch.Id, w.Answered)) if (t.Time >= _hourStart) w.Add(t.Ms);
                    w.HourAnswered += v.Answered - w.Answered;
                    w.HourMissed += v.Missed - w.Missed;
                }
                (w.Answered, w.Missed) = (v.Answered, v.Missed);
            }
        foreach (var gone in r.Watches.Where(p => !p.Value.Seen).Select(p => p.Key).ToList()) r.Watches.Remove(gone);
    }

    private IReadOnlyList<HistoryPoint> Points(DateTimeOffset now) => _metrics?.Invoke(_hourStart, now) ?? [];

    // ------------------------------------------------------------------ judging

    /// <summary>The hour is over: keeps a value for everything that had enough to go by, and compares it with the days before. Call with the lock held.</summary>
    private void Close(int n, IReadOnlyList<HistoryPoint> points, DateTimeOffset now, List<Action> tell)
    {
        var r = _all[n];
        var tags = new Dictionary<string, (string Tag, string Name)>();   // what can be measured now
        var had = r.File.Days.Count + r.File.States.Count;
        var changed = false;
        void Value(TrendKind kind, string? id, string tag, string name, double? value)
        {
            var key = id == null ? kind.Id : $"{kind.Id}:{id}";
            tags[key] = (tag, name);
            if (value is not { } v || !double.IsFinite(v)) return;
            changed = true;
            Judge(n, r, kind, key, tag, name, Math.Round(v, 2), now, tell);
        }

        if (n == Whole)
        {
            if (points.Count >= MinMinutes)
                Value(TrendKind.Memory, null, string.Join(",", _processor.Slots.Select(s => ProgramHash.Of(s.Runtime == null ? null : s.ProgramPath)?[..8] ?? "-")), "OpenVP", TrendMath.Median(points.Select(p => p.Mem)));
        }
        else
        {
            var slot = _processor.Slot(n);
            foreach (var (id, w) in r.Watches)
            {
                Value(TrendKind.Reply, id, w.Target, w.Name, w.Ms.Count >= MinReplies ? TrendMath.Median(w.Ms) : null);
                var sends = w.HourAnswered + w.HourMissed;
                Value(TrendKind.Unanswered, id, w.Target, w.Name, sends >= MinSends ? 100.0 * w.HourMissed / sends : null);
                w.NewHour();
            }
            var errors = Volatile.Read(ref r.Errors);
            if (slot.Runtime != null && ProgramHash.Of(slot.ProgramPath) is { } program)
            {
                var queue = points.SelectMany(p => p.Slots).Where(s => s.Slot == n).Select(s => s.Queue).ToList();
                var whole = r.Ran >= TimeSpan.FromMinutes(MinMinutes * 1.5);
                Value(TrendKind.Backlog, null, program[..16], "The program", whole && queue.Count >= MinMinutes ? TrendMath.Median(queue) : null);
                Value(TrendKind.Errors, null, program[..16], "The program", whole ? errors - r.ErrorsBefore : null);
            }
            r.ErrorsBefore = errors;
            r.Ran = TimeSpan.Zero;
            foreach (var d in Daily(n))
            {
                tags[d.Key] = ("", d.Name);
                var s = r.File.States.GetValueOrDefault(d.Key);
                if (d.Odd is { } odd && s?.Warning == null)
                {
                    if (s == null) r.File.States[d.Key] = s = new TrendState();
                    s.Name = d.Name;
                    Warn(n, d.Key, s, d.Kind, d.Base!.Usual, odd, now, tell);
                }
                else if (d.Odd is { } still && s!.Warning is { } on) { s.Name = d.Name; s.Warning = on with { Value = still, Text = Words(d.Kind, d.Name, on.Usual, still) }; }
                else if (s?.Warning != null) End(n, d.Key, s, d.Base == null ? "There is nothing to compare with any more." : $"{d.Name} is back to what is usual.", tell);
                if (s != null) { s.Last = _hour; changed = true; }
            }
        }

        // What isn't there any more can't get better either.
        foreach (var (key, s) in r.File.States.Where(p => p.Value.Warning != null).ToList())
            if (tags.TryGetValue(key, out var t) ? TrendKind.Of(key) is { Daily: false } && t.Tag != s.Tag : Gone(n, key)) End(n, key, s, Left(key, s), tell);
            else if (_hour - s.Last > Quiet) End(n, key, s, "Nothing has been measured for two days, so nobody knows.", tell);

        var oldest = DateOnly.FromDateTime(_hour).AddDays(-KeepDays);
        r.File.Days.RemoveAll(d => d.Date < oldest);
        foreach (var old in r.File.States.Where(p => DateOnly.FromDateTime(p.Value.Last) < oldest && p.Value.Warning == null).Select(p => p.Key).ToList()) r.File.States.Remove(old);
        if (changed || tell.Count > 0 || had != r.File.Days.Count + r.File.States.Count) Save(n);
    }

    /// <summary>Whether a warning's subject is gone, and not only quiet for now.</summary>
    private bool Gone(int slot, string key) => slot != Whole && key.Split(':', 2) is [var kind, var id] && (kind is "reply" or "unanswered" ? _processor.Slot(slot).Io.DeviceWatches.Find(id) is not { Watch.Enabled: true }
        : id != RoomModel.RoomOwner && _rooms?.Get(slot)?.DeviceList.Any(d => d.Id == id) != true);

    private static string Left(string key, TrendState s) => TrendKind.Of(key) is var k && (k == TrendKind.Reply || k == TrendKind.Unanswered) ? $"{s.Name} is no longer watched there."
        : k?.Daily == true ? $"{s.Name} is no longer in the room model." : "Another program is loaded now.";

    private static bool Counts(TrendState? s, DateOnly day, int hour) => s?.From is not { } from || day.ToDateTime(new TimeOnly(hour, 0)) >= from;

    /// <summary>The same time of day, an hour more or less, on the days before.</summary>
    private static TrendBaseline? Baseline(Room r, TrendKind kind, string key, string tag, DateTime hour)
    {
        var today = DateOnly.FromDateTime(hour);
        var s = r.File.States.GetValueOrDefault(key);
        return TrendMath.Baseline(kind, r.File.Days.Where(d => d.Key == key && d.Tag == tag && d.Date < today && d.Date >= today.AddDays(-BaselineDays))
            .SelectMany(d => d.Hours.Where(h => Math.Abs(h.Key - hour.Hour) <= 1 && !d.Odd.Contains(h.Key) && Counts(s, d.Date, h.Key)).Select(h => (d.Date, h.Value))).ToList());
    }

    /// <summary>The middle of each of the last seven full days, or none when one is missing.</summary>
    private static List<double> Week(Room r, string key, string tag, DateTime hour)
    {
        var today = DateOnly.FromDateTime(hour);
        var s = r.File.States.GetValueOrDefault(key);
        var days = r.File.Days.Where(d => d.Key == key && d.Tag == tag && d.Date < today && d.Date >= today.AddDays(-TrendMath.MinDays) && d.Hours.Count > 0 && Counts(s, d.Date, 0)).OrderBy(d => d.Date).Select(d => d.Median).ToList();
        return days.Count == TrendMath.MinDays ? days : [];
    }

    private void Judge(int n, Room r, TrendKind kind, string key, string tag, string name, double value, DateTimeOffset now, List<Action> tell)
    {
        if (!r.File.States.TryGetValue(key, out var s))
        {
            if (r.File.States.Count >= MaxKeys) return;
            r.File.States[key] = s = new TrendState { Tag = tag };
        }
        if (s.Tag != tag)
        {
            if (s.Warning != null) End(n, key, s, Left(key, s), tell);
            (s.Tag, s.Odd, s.Calm) = (tag, 0, 0);
        }
        (s.Name, s.Last, s.Value) = (name, _hour, value);
        var date = DateOnly.FromDateTime(_hour);
        var day = r.File.Days.FindLast(d => d.Date == date && d.Key == key && d.Tag == tag);
        if (day == null) r.File.Days.Add(day = new TrendDay { Date = date, Key = key, Tag = tag });
        day.Hours[_hour.Hour] = value;
        day.Odd.Remove(_hour.Hour);

        var b = Baseline(r, kind, key, tag, _hour);
        var week = kind == TrendKind.Memory ? Week(r, key, tag, _hour) : [];
        var climbs = TrendMath.Climbs(week, kind.Rise) && value >= week[^1] * 0.9;   // not when a restart has just given it back
        if (b == null && !climbs)
        {
            if (s.Warning == null || now - s.Warning.Since < TimeSpan.FromDays(BaselineDays / 2)) return;   // or just an hour of the day in which nothing is usually measured
            // Everything there was to compare with is a month old: this is how it is now.
            foreach (var d in r.File.Days.Where(d => d.Key == key && d.Tag == tag)) d.Odd.Clear();
            End(n, key, s, "It has been like this for weeks, so from now on this counts as usual.", tell);
            return;
        }
        if (climbs || value > b!.Limit)
        {
            if (value > b?.Limit) day.Odd.Add(_hour.Hour);
            (s.Odd, s.Calm) = (s.Odd + 1, 0);
            var usual = s.Warning?.Usual ?? (value > b?.Limit ? b!.Usual : week[0]);
            if (s.Warning is { } on) s.Warning = on with { Value = value, Text = Words(kind, name, usual, value) };
            else if (s.Odd >= HoursInARow) Warn(n, key, s, kind, usual, value, now, tell);
        }
        else
        {
            (s.Odd, s.Calm) = (0, s.Calm + 1);
            if (s.Warning != null && s.Calm >= HoursInARow) End(n, key, s, Back(kind, name, value), tell);
        }
    }

    /// <param name="Odd">Today's count, or yesterday's, when it is out of the ordinary.</param>
    private sealed record DailyCount(string Key, TrendKind Kind, string Name, TrendBaseline? Base, int Learned, double? Today, double? Odd, IReadOnlyList<TrendPoint> Days);

    /// <summary>How often each device dropped out or reported an error, by day, from the room's history.</summary>
    private List<DailyCount> Daily(int slot)
    {
        var res = new List<DailyCount>();
        if (_wear == null || !_wear.Has(slot)) return res;
        var today = DateOnly.FromDateTime(Local(_clock()));
        var days = _wear.Days(slot, today.AddDays(-BaselineDays), today);
        if (days.Count == 0) return res;
        var model = _rooms?.Get(slot);
        foreach (var (kind, count) in new (TrendKind, Func<WearTally, long>)[] { (TrendKind.Drops, t => t.WentOffline + t.StoppedAnswering), (TrendKind.Faults, t => t.Errors) })
            foreach (var id in days.SelectMany(d => d.Devices.Where(p => count(p.Value) > 0).Select(p => p.Key)).Distinct())
            {
                if (id != RoomModel.RoomOwner && model?.DeviceList.Any(d => d.Id == id) != true) continue;
                var key = $"{kind.Id}:{id}";
                var from = _all[slot].File.States.GetValueOrDefault(key)?.From;
                var all = days.Where(d => from is not { } f || d.Date >= DateOnly.FromDateTime(f)).Select(d => (d.Date, Enough: d.WatchedSeconds >= 6 * 3600, Value: d.Devices.TryGetValue(id, out var t) ? (double)count(t) : 0)).ToList();
                TrendBaseline? Before(DateOnly day) => TrendMath.Baseline(kind, all.Where(d => d.Enough && d.Date < day).Select(d => (d.Date, d.Value)).ToList());
                double? odd = null; TrendBaseline? b = null;
                foreach (var day in new[] { today.AddDays(-1), today })   // a count only goes up, so a day needn't be over to be a bad one
                    if (Before(day) is { } x) { b ??= x; if (all.Where(d => d.Date == day).Select(d => (double?)d.Value).FirstOrDefault() is { } v && v > x.Limit) (odd, b) = (v, x); }
                res.Add(new(key, kind, id == RoomModel.RoomOwner ? "The room" : model!.DeviceList.First(d => d.Id == id).Name, b, all.Count(d => d.Enough && d.Date < today), all.Where(d => d.Date == today).Select(d => (double?)d.Value).FirstOrDefault(), odd,
                    days.Select(d => new TrendPoint(d.Date, d.Devices.TryGetValue(id, out var t) ? count(t) : 0)).ToList()));
            }
        return res;
    }

    // ------------------------------------------------------------------ words and alerts

    internal static string Words(TrendKind kind, string name, double usual, double value)
    {
        var (was, now) = (kind.Say(usual), kind.Say(value));
        return kind.Id switch
        {
            "reply" => $"{name}: replies slowed from {was} to {now}.",
            "unanswered" => $"{name}: {now} of what was sent to it got no answer in time, usually {was}.",
            "backlog" => $"The program is falling behind: {now} events wait in line, usually {was}.",
            "errors" => $"The program logged {now} errors in an hour, usually {was}.",
            "memory" => $"OpenVP's memory grew from {was} to {now}.",
            "drops" => $"{name} dropped out {now} times in a day, usually {was}.",
            _ => $"{name} reported {now} errors in a day, usually {was}."
        };
    }

    private static string Back(TrendKind kind, string name, double value) => $"{(kind == TrendKind.Memory ? "OpenVP's memory" : name)} is back to what is usual at this time of day ({kind.Say(value)}).";

    private static string Advice(TrendKind kind) => kind.Id switch
    {
        "reply" or "unanswered" => "It still answers. Look at its cable, its network and what else talks to it before it stops.",
        "drops" => "It came back each time. Look at its power, its cable and its network.",
        "faults" => "Look at what it reports under History and wear, and at the device itself.",
        "memory" => "If it goes on like this, OpenVP runs out of memory. Restart it at a quiet time, and look at which program was changed last.",
        "backlog" => "Buttons react late when this goes on. Look at Metrics to see what keeps the program busy.",
        _ => "Look in the slot's log at what fails."
    };

    private AlertCandidate Alert(int slot, string key, TrendState s)
    {
        var kind = TrendKind.Of(key)!; var w = s.Warning!;
        return new AlertCandidate(AlertKinds.EarlyWarning, AlertKey(slot, key), AlertSeverity.Warning, $"{(slot == Whole ? "" : _name(slot) + ": ")}{w.Text.TrimEnd('.')}",
            $"{w.Text} {Advice(kind)} If this is how it should be now, say so under Room health, Early warnings.", slot == Whole ? null : slot, false,
            [new("Usual", kind.Say(w.Usual)), new("Now", kind.Say(w.Value)), new("Compared with", kind.Daily ? "the days before" : "the same time of day on the days before")]);
    }

    private void Warn(int n, string key, TrendState s, TrendKind kind, double usual, double value, DateTimeOffset now, List<Action> tell)
    {
        s.Warning = new TrendWarning(now, usual, value, Words(kind, s.Name, usual, value));
        var c = Alert(n, key, s);
        tell.Add(() => _alerts?.Raise(c));
    }

    private void End(int n, string key, TrendState s, string why, List<Action> tell)
    {
        (s.Warning, s.Odd, s.Calm) = (null, 0, 0);
        tell.Add(() => _alerts?.Resolve(AlertKey(n, key), why));
    }

    /// <summary>
    /// A person says that this is how it is now, for instance after a device was replaced: the warning ends, and what is usual is learned again from this hour on. Returns the
    /// measurement's name, or null when there is none with that key. Throws <see cref="IOException"/> when it can't be saved.
    /// </summary>
    public string? Accept(int slot, string? key)
    {
        List<Action> tell = [];
        string name;
        lock (_gate)
        {
            var r = Of(slot);
            if (key == null || TrendKind.Of(key) is not { } kind || !r.File.States.TryGetValue(key, out var s)) return null;
            var was = (s.From, s.Warning, s.Odd, s.Calm);
            s.From = kind.Daily ? Local(_clock()).Date.AddDays(1) : Floor(Local(_clock()));
            End(slot, key, s, "Somebody said that this is how it is now.", tell);
            Save(slot);
            if (r.Problem != null) { (s.From, s.Warning, s.Odd, s.Calm) = was; throw new IOException(r.Problem); }
            name = $"{(slot == Whole ? "" : s.Name + ": ")}{kind.Label}";
        }
        foreach (var t in tell) t();
        return name;
    }

    // ------------------------------------------------------------------ reading

    /// <summary>What was wrong with the files, or null.</summary>
    public string? Problem(int slot) { lock (_gate) return Of(slot).Problem; }

    /// <summary>Everything that is measured for a slot, or for OpenVP as a whole (<see cref="Whole"/>): warnings first.</summary>
    public IReadOnlyList<TrendView> Get(int slot)
    {
        var res = new List<TrendView>();
        lock (_gate)
        {
            var r = Of(slot);
            foreach (var (key, s) in r.File.States)
            {
                if (TrendKind.Of(key) is not { Daily: false } kind || (Gone(slot, key) && s.Warning == null)) continue;
                var b = Baseline(r, kind, key, s.Tag, s.Last);
                var learned = b?.Days ?? r.File.Days.Count(d => d.Key == key && d.Tag == s.Tag && d.Date < DateOnly.FromDateTime(s.Last) && d.Hours.Keys.Any(h => Math.Abs(h - s.Last.Hour) <= 1 && !d.Odd.Contains(h) && Counts(s, d.Date, h)));
                res.Add(View(kind, key, s.Name, s.Warning, b, learned, s.Value, Utc(s.Last).AddHours(1), r.File.Days.Where(d => d.Key == key && d.Tag == s.Tag && d.Hours.Count > 0).OrderBy(d => d.Date).Select(d => new TrendPoint(d.Date, Math.Round(d.Median, 2))).ToList()));
            }
            if (slot != Whole)
                foreach (var d in Daily(slot)) res.Add(View(d.Kind, d.Key, d.Name, r.File.States.GetValueOrDefault(d.Key)?.Warning, d.Base, d.Learned, d.Today, null, d.Days));
        }
        return res.OrderBy(v => v.State switch { "warning" => 0, "usual" => 1, _ => 2 }).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ThenBy(v => v.Kind).ToList();
    }

    private static TrendView View(TrendKind kind, string key, string name, TrendWarning? w, TrendBaseline? b, int learned, double? value, DateTimeOffset? at, IReadOnlyList<TrendPoint> days)
    {
        var state = w != null ? "warning" : b == null ? "learning" : "usual";
        var text = w?.Text ?? (b == null ? $"Learning what is usual: {Math.Min(learned, TrendMath.MinDays)} of {TrendMath.MinDays} days." : $"Usually {kind.Say(b.Usual)}. A warning comes above {kind.Say(b.Limit)}.");
        return new(key, kind.Id, kind.Label, name, kind.Unit, state, text, value, at, w?.Usual ?? (b == null ? null : Math.Round(b.Usual, 2)), b == null ? null : Math.Round(b.Limit, 2), Math.Min(learned, TrendMath.MinDays), w?.Since, days);
    }

    // ------------------------------------------------------------------ files

    private string FileOf(int slot) => Path.Combine(_processor.DataDirectory, "history", "trends", slot == Whole ? "openvp.json" : $"slot{slot:00}.json");

    /// <summary>Reads everything from disk again (after an import).</summary>
    public void Reload() { lock (_gate) for (var n = 0; n < _all.Length; n++) (_all[n].File, _all[n].Problem) = Load(n); }

    private (TrendFile, string?) Load(int slot)
    {
        var path = FileOf(slot);
        try
        {
            if (!File.Exists(path)) return (new(), null);
            if (new FileInfo(path).Length > MaxBytes) throw new JsonException("it is too big");
            var f = JsonSerializer.Deserialize<TrendFile>(File.ReadAllText(path), Json) ?? throw new JsonException("it is empty");
            f.States = (f.States ?? new()).Where(p => p.Value is { Tag: not null, Name: not null } && TrendKind.Of(p.Key) != null && p.Value.Warning is null or { Text: not null }).Take(MaxKeys).ToDictionary(p => p.Key, p => p.Value);
            f.Days = (f.Days ?? new()).Where(d => d is { Key: not null, Tag: not null, Hours: not null, Odd: not null } && f.States.ContainsKey(d.Key)).TakeLast(MaxKeys * KeepDays).ToList();
            foreach (var d in f.Days) foreach (var bad in d.Hours.Where(h => h.Key is < 0 or > 23 || !double.IsFinite(h.Value) || h.Value < 0).Select(h => h.Key).ToList()) d.Hours.Remove(bad);
            return (f, null);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Copy(path, path + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return (new(), $"What was usual couldn't be read, so it is learned again. The old file is kept as {Path.GetFileName(path)}.bad.");
        }
    }

    private void Save(int slot)
    {
        var path = FileOf(slot);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(_all[slot].File, Json));
            File.Move(path + ".tmp", path, true);
            _all[slot].Problem = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trouble(slot, $"they couldn't be saved ({e.Message})"); }
    }

    public void Dispose() { _timer?.Dispose(); _processor.LogWritten -= OnLog; lock (_gate) _disposed = true; }
}
