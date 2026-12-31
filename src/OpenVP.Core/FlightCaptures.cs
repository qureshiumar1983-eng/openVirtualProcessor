using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenVP.Core;

/// <summary>What an event on a flight recorder timeline is.</summary>
public static class FlightKinds
{
    /// <summary>A signal changed.</summary>
    public const string Signal = "signal";
    /// <summary>A panel pressed or sent something (or the debugger forced a panel join; then the source is <c>debugger</c>).</summary>
    public const string Touch = "touch";
    /// <summary>A value arrived from the other end of an EISC.</summary>
    public const string Eisc = "eisc";
    /// <summary>The program sent text out of a COM port or socket.</summary>
    public const string Tx = "tx";
    /// <summary>The program received text on a COM port or socket.</summary>
    public const string Rx = "rx";
    public const string Log = "log";
    public const string Exception = "exception";
    /// <summary>The slot went from one state to another.</summary>
    public const string State = "state";
    /// <summary>Something asked for a capture.</summary>
    public const string Trigger = "trigger";

    public static readonly IReadOnlyList<string> All = [Signal, Touch, Eisc, Tx, Rx, Log, Exception, State, Trigger];
}

/// <summary>Why a capture was made.</summary>
public static class FlightTriggers
{
    /// <summary>The program faulted, or failed to load or start.</summary>
    public const string Fault = "fault";
    /// <summary>The program threw an exception nothing caught.</summary>
    public const string Exception = "exception";
    /// <summary>A watch came true.</summary>
    public const string Watch = "watch";
    /// <summary>A person or a tool asked for it.</summary>
    public const string Manual = "manual";
    /// <summary>Somebody reported a problem with the room: anyone with the code on its wall can.</summary>
    public const string Report = "report";
}

/// <summary>Captures that something open points to, so they stay longer than others.</summary>
public sealed record FlightNeeded(IReadOnlySet<string> Tickets, IReadOnlySet<string> Reports)
{
    public static readonly FlightNeeded Nothing = new(new HashSet<string>(), new HashSet<string>());
}

/// <summary>One line of a capture's timeline.</summary>
public sealed record FlightEvent
{
    /// <summary>Milliseconds from the trigger: negative before it, positive after.</summary>
    public double T { get; init; }
    public DateTimeOffset Time { get; init; }
    /// <summary>One of <see cref="FlightKinds"/>.</summary>
    public string Kind { get; init; } = "";
    /// <summary>The signal, the port or socket, the log level, or the exception's type.</summary>
    public string? Name { get; init; }
    /// <summary>For a signal or a touch: <c>digital</c>, <c>analog</c> or <c>serial</c>.</summary>
    public string? Type { get; init; }
    /// <summary>The value (<c>1</c> and <c>0</c> for a digital), the text that was sent or logged, or the message.</summary>
    public string? Value { get; init; }
    /// <summary>What caused it, as the runtime or the port names it.</summary>
    public string? Source { get; init; }
    public string? Symbol { get; init; }
    public string? Cause { get; init; }
    public int? Depth { get; init; }
    public long? Chain { get; init; }
    /// <summary>More text: an exception's stack trace.</summary>
    public string? Detail { get; init; }
    /// <summary>How long the value really was, when it was cut.</summary>
    public int? Length { get; init; }
}

/// <summary>Another trigger that hit while a capture was still collecting its last seconds.</summary>
public sealed record FlightAlso(string Trigger, string Reason, DateTimeOffset Time, string? By = null);

/// <summary>A device of the slot at the moment of the trigger.</summary>
public sealed record FlightDevice(string IpId, string Type, string Description, bool Online, int Connections);

/// <summary>What the slot was doing at the moment of the trigger, and how it was when the capture was saved.</summary>
public sealed record FlightSlotState
{
    public string State { get; init; } = "";
    /// <summary>The state when the capture was saved, a few seconds later (a crash policy may have restarted the program by then).</summary>
    public string? StateWhenSaved { get; init; }
    public string? LastError { get; init; }
    /// <summary>What the slot's thread was running, and for how long, or null if it was idle.</summary>
    public string? Running { get; init; }
    public double RunningSeconds { get; init; }
    /// <summary>Events waiting for the slot's thread.</summary>
    public int Queued { get; init; }
    public IReadOnlyList<FlightDevice> Devices { get; init; } = [];
}

/// <summary>The list entry for a capture: everything but the timeline.</summary>
public record FlightCaptureInfo
{
    public string Id { get; init; } = "";
    public int Slot { get; init; }
    /// <summary>One of <see cref="FlightTriggers"/>.</summary>
    public string Trigger { get; init; } = "";
    public string Reason { get; init; } = "";
    /// <summary>Who asked, for a manual capture.</summary>
    public string? By { get; init; }
    public DateTimeOffset TriggeredAt { get; init; }
    public DateTimeOffset SavedAt { get; init; }
    /// <summary>When recording was switched on (or OpenVP started): nothing before it could be seen.</summary>
    public DateTimeOffset RecordingSince { get; init; }
    public string? Program { get; init; }
    public string? ProgramKind { get; init; }
    public string? ProgramFile { get; init; }
    public long? ProgramFileBytes { get; init; }
    public DateTimeOffset? ProgramFileTime { get; init; }
    /// <summary>The version OpenVP keeps this program as, when it is known.</summary>
    public string? ProgramVersion { get; init; }
    public string? OpenVpVersion { get; init; }
    public IReadOnlyList<FlightAlso> Also { get; init; } = [];
    /// <summary>Automatic triggers that were not saved since the capture before this one, because of the rate limits.</summary>
    public int SkippedBefore { get; init; }
    /// <summary>How many events of each kind the timeline has.</summary>
    public IReadOnlyDictionary<string, int> Counts { get; init; } = new Dictionary<string, int>();
    /// <summary>What a reader should know about gaps in the timeline.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>A copy that is only a list entry, whatever <paramref name="i"/> is.</summary>
    protected static FlightCaptureInfo InfoOf(FlightCaptureInfo i) => new(i);
}

/// <summary>A saved flight recorder capture: what happened in a slot before, and just after, something went wrong.</summary>
public sealed record FlightCapture : FlightCaptureInfo
{
    [JsonConstructor] public FlightCapture() { }
    public FlightCapture(FlightCaptureInfo info) : base(info) { }

    public FlightSlotState SlotState { get; init; } = new();
    /// <summary>The timeline, oldest first.</summary>
    public IReadOnlyList<FlightEvent> Events { get; init; } = [];

    /// <summary>A copy without the timeline, for lists.</summary>
    public FlightCaptureInfo ToInfo() => InfoOf(this);
}

/// <summary>
/// Captures on disk: <c>data/flight/slotNN/&lt;id&gt;.json</c>, readable by the account OpenVP runs as only, because serial text can hold
/// passwords. IDs are generated by <see cref="RecordingIds"/>; anything else is refused, so a request can't reach outside the folder.
/// </summary>
public sealed class FlightStore
{
    /// <summary>All of one slot's captures together stay under this.</summary>
    public const long MaxBytesPerSlot = 100L * 1024 * 1024;
    /// <summary>Of those, what captures from reported problems may take, so that they can't push out the others however many there are.</summary>
    public const long MaxReportBytes = 25L * 1024 * 1024;
    /// <summary>Captures from reported problems kept: this many, and at most <see cref="MaxNeededReports"/> with those that an open report points to.</summary>
    public const int MaxReports = 5, MaxNeededReports = 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private readonly string _root;
    private readonly object _gate = new();
    // Listing reads each file once; its size and time say whether it has to be read again.
    private readonly Dictionary<string, (long Size, DateTime Time, FlightCaptureInfo? Info)> _known = new(StringComparer.Ordinal);

    public FlightStore(string dataDirectory) => _root = Path.Combine(dataDirectory, "flight");

    private string SlotDir(int slot) => Path.Combine(_root, $"slot{slot:00}");
    private string? FilePath(int slot, string? id) => RecordingIds.IsValidId(id) ? Path.Combine(SlotDir(slot), id + ".json") : null;

    /// <summary>Saves a capture, then deletes older ones of the slot until at most <paramref name="keep"/> are left, see <see cref="Prune"/>. Throws IOException or UnauthorizedAccessException.</summary>
    public void Save(FlightCapture capture, int keep, FlightNeeded? needed = null)
    {
        var path = FilePath(capture.Slot, capture.Id) ?? throw new ArgumentException("That isn't a capture ID.");
        lock (_gate)
        {
            MakePrivate(_root);
            MakePrivate(SlotDir(capture.Slot));
            foreach (var old in Directory.EnumerateFiles(SlotDir(capture.Slot), "*.tmp").ToList()) File.Delete(old); // left by a power cut
            var tmp = path + ".tmp";
            var how = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite; // never readable by others, not even while it is written
            try
            {
                using (var f = new FileStream(tmp, how)) JsonSerializer.Serialize(f, capture, Json);
                File.Move(tmp, path, true);
            }
            catch
            {
                try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw;
            }
            _known[path] = (new FileInfo(path).Length, new FileInfo(path).LastWriteTimeUtc, capture.ToInfo());
            Prune(capture.Slot, keep, path, needed ?? FlightNeeded.Nothing);
        }
    }

    internal static void MakePrivate(string dir)
    {
        if (OperatingSystem.IsWindows()) { Directory.CreateDirectory(dir); return; }
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(dir, owner);
        File.SetUnixFileMode(dir, owner);
    }

    private sealed record Kept(string File, long Size, string Kind, bool Fixed, bool Needed);

    /// <summary>
    /// Makes room. Captures from reported problems have a share of their own, because anyone in the room can cause them; what an open report points to goes last, but goes too when
    /// there are too many. Of the others the kind with the most gives up its oldest. The one just saved always stays (even if the clock was set back and its ID sorts first), and so
    /// do the newest one of a fault and that of an open ticket: those are few, so the disk can't fill.
    /// </summary>
    private void Prune(int slot, int keep, string saved, FlightNeeded needed)
    {
        // Newest first. One that a fault joined shows that fault, whatever began it.
        var infos = Files(slot).Select(f => (File: f, Info: InfoOf(slot, f), Size: new FileInfo(f).Length)).ToList();
        string KindOf(FlightCaptureInfo? i) => i == null ? "" : i.Also.Any(a => a.Trigger == FlightTriggers.Fault) ? FlightTriggers.Fault : i.Trigger;
        var fault = infos.FirstOrDefault(x => KindOf(x.Info) == FlightTriggers.Fault).File;
        var all = infos.Select(x =>
        {
            var id = Path.GetFileNameWithoutExtension(x.File);
            return new Kept(x.File, x.Size, KindOf(x.Info), x.File == saved || x.File == fault || needed.Tickets.Contains(id), needed.Reports.Contains(id));
        }).ToList();
        void Drop(Kept k)
        {
            all.Remove(k);
            try { File.Delete(k.File); _known.Remove(k.File); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        List<Kept> Reports() => all.Where(k => k.Kind == FlightTriggers.Report).ToList();
        foreach (var k in Reports().Where(k => !k.Needed).Skip(Math.Min(MaxReports, Math.Max(1, keep))).Where(k => !k.Fixed).Reverse()) Drop(k);
        while (Reports() is var r && (r.Count > MaxNeededReports || r.Sum(k => k.Size) > MaxReportBytes) && (r.LastOrDefault(k => !k.Fixed && !k.Needed) ?? r.LastOrDefault(k => !k.Fixed)) is { } old) Drop(old);

        List<Kept> Others() => all.Where(k => k.Kind != FlightTriggers.Report).ToList();
        while (Others() is var o && (o.Count > keep || o.Sum(k => k.Size) > MaxBytesPerSlot - MaxReportBytes))
        {
            var free = o.Where(k => !k.Fixed && !k.Needed).GroupBy(k => k.Kind).OrderByDescending(g => g.Count()).ThenBy(g => g.Last().File, StringComparer.Ordinal).FirstOrDefault()?.Last();
            if ((free ?? o.LastOrDefault(k => !k.Fixed)) is not { } old) break;
            Drop(old);
        }
    }

    private FlightCaptureInfo? InfoOf(int slot, string f)
    {
        var file = new FileInfo(f);
        if (!_known.TryGetValue(f, out var k) || k.Size != file.Length || k.Time != file.LastWriteTimeUtc)
            _known[f] = k = (file.Length, file.LastWriteTimeUtc, Read(slot, f)?.ToInfo());
        return k.Info;
    }

    // Newest first: an ID starts with its time.
    private List<string> Files(int slot) => !Directory.Exists(SlotDir(slot)) ? [] :
        Directory.EnumerateFiles(SlotDir(slot), "*.json").Where(f => RecordingIds.IsValidId(Path.GetFileNameWithoutExtension(f))).OrderByDescending(f => f, StringComparer.Ordinal).ToList();

    /// <summary>The slot's captures, newest first. A file that can't be read is left out.</summary>
    public IReadOnlyList<FlightCaptureInfo> List(int slot)
    {
        var list = new List<FlightCaptureInfo>();
        lock (_gate)
        {
            try
            {
                foreach (var f in Files(slot))
                    if (InfoOf(slot, f) is { } i) list.Add(i);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>The whole capture, or null for an invalid or unknown ID or a file that can't be read.</summary>
    public FlightCapture? Get(int slot, string? id)
    {
        if (FilePath(slot, id) is not { } path) return null;
        lock (_gate) return File.Exists(path) ? Read(slot, path) : null;
    }

    /// <summary>The file's bytes as saved (for Download), or null.</summary>
    public byte[]? ReadFile(int slot, string? id)
    {
        if (FilePath(slot, id) is not { } path) return null;
        lock (_gate)
        {
            try { return File.Exists(path) ? File.ReadAllBytes(path) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>Deletes a capture for good (it isn't kept in the trash, because of what it can contain). False if there's no such capture or it can't be deleted.</summary>
    public bool Delete(int slot, string? id)
    {
        if (FilePath(slot, id) is not { } path) return false;
        lock (_gate)
        {
            if (!File.Exists(path)) return false;
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            _known.Remove(path);
            return true;
        }
    }

    private static FlightCapture? Read(int slot, string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var c = JsonSerializer.Deserialize<FlightCapture>(f, Json);
            if (c == null) return null;
            // An edited file may say null where a list belongs.
            return c with
            {
                Id = Path.GetFileNameWithoutExtension(path), Slot = slot,
                Trigger = c.Trigger ?? "", Reason = c.Reason ?? "",
                Also = c.Also?.Where(a => a != null).ToList() ?? [], Notes = c.Notes?.Where(n => n != null).ToList() ?? [],
                Counts = c.Counts ?? new Dictionary<string, int>(),
                Events = c.Events?.Where(e => e != null).ToList() ?? [],
                SlotState = c.SlotState is { } s ? s with { Devices = s.Devices?.Where(d => d != null).ToList() ?? [] } : new FlightSlotState()
            };
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>A capture as plain text, for a person or an AI assistant to read.</summary>
public static class FlightText
{
    public const int DefaultMaxEvents = 1000;

    /// <param name="maxEvents">Show at most this many events: those nearest the trigger, with half the room kept for everything that isn't a signal change.</param>
    /// <param name="kinds">Only these <see cref="FlightKinds"/>; null or empty shows all.</param>
    /// <param name="fromSeconds">Only events from this time on, in seconds from the trigger (negative is before it).</param>
    /// <param name="toSeconds">Only events up to this time, in seconds from the trigger.</param>
    /// <param name="maxCharacters">About the longest text wanted: fewer events are shown until it fits.</param>
    public static string Render(FlightCapture c, int maxEvents = DefaultMaxEvents, IReadOnlyCollection<string>? kinds = null, double? fromSeconds = null, double? toSeconds = null, int? maxCharacters = null)
    {
        var text = RenderAll(c, maxEvents, kinds, fromSeconds, toSeconds, out var shown);
        if (maxCharacters is not { } max) return text;
        max = Math.Max(200, max);
        while (text.Length > max && shown > 1)
            text = RenderAll(c, Math.Min(shown - 1, (int)((long)shown * max / text.Length)), kinds, fromSeconds, toSeconds, out shown);
        return text.Length <= max ? text : text[..max] + "\n(cut here: the text was too long)\n";
    }

    private static string RenderAll(FlightCapture c, int maxEvents, IReadOnlyCollection<string>? kinds, double? fromSeconds, double? toSeconds, out int count)
    {
        maxEvents = Math.Max(1, maxEvents);
        var sb = new StringBuilder();
        void Line(string label, string? value) { if (!string.IsNullOrEmpty(value)) sb.Append($"{label,-14}{Clean(value)}\n"); }

        sb.Append($"Flight recorder capture {c.Id}, slot {c.Slot}\n");
        Line("Reason", $"{c.Reason} ({c.Trigger}{(c.By is null ? "" : ", asked for by " + c.By)})");
        Line("Triggered", Stamp(c.TriggeredAt));
        Line("Program", c.Program == null ? "(none loaded)" : $"{c.Program}{(c.ProgramKind is null ? "" : $" ({c.ProgramKind})")}");
        Line("File", c.ProgramFile == null ? null : c.ProgramFile + (c.ProgramFileBytes is { } b ? $", {b.ToString(CultureInfo.InvariantCulture)} bytes" : "") + (c.ProgramFileTime is { } ft ? $", changed {Stamp(ft)}" : ""));
        Line("Version", c.ProgramVersion);
        Line("OpenVP", c.OpenVpVersion);
        Line("Recording", "since " + Stamp(c.RecordingSince));
        var st = c.SlotState;
        Line("Slot state", st.State + (st.StateWhenSaved is { } after && after != st.State ? $", then {after} when this was saved" : ""));
        Line("Slot thread", st.Running == null ? $"idle, {st.Queued} waiting" : string.Create(CultureInfo.InvariantCulture, $"running {st.Running} for {st.RunningSeconds:0.0} s, {st.Queued} waiting"));
        Line("Last error", FirstLine(st.LastError));
        foreach (var d in st.Devices)
            Line("Device", $"IPID {d.IpId} {d.Type} {(d.Online ? $"online ({d.Connections})" : "OFFLINE")} {d.Description}");
        foreach (var a in c.Also) Line("Also", $"{Stamp(a.Time)} {a.Reason} ({a.Trigger}{(a.By is null ? "" : ", " + a.By)})");
        if (c.SkippedBefore > 0) Line("Not saved", $"{c.SkippedBefore} earlier automatic trigger{(c.SkippedBefore == 1 ? "" : "s")}, because of the rate limits");
        foreach (var n in c.Notes) Line("Note", n);

        var wanted = kinds is { Count: > 0 } ? c.Events.Where(e => kinds.Contains(e.Kind, StringComparer.OrdinalIgnoreCase)).ToList() : c.Events;
        var ofKind = wanted.Count;
        if (fromSeconds != null || toSeconds != null)
            wanted = wanted.Where(e => e.T >= (fromSeconds ?? double.MinValue) * 1000 && e.T <= (toSeconds ?? double.MaxValue) * 1000).ToList();
        var shown = Nearest(wanted, maxEvents);
        count = shown.Count;
        sb.Append($"\nTimeline ({(shown.Count == wanted.Count ? $"{shown.Count}" : $"{shown.Count} of {wanted.Count}")} events; seconds are from the trigger");
        if (ofKind < c.Events.Count) sb.Append($"; {c.Events.Count - ofKind} of other kinds not shown");
        if (wanted.Count < ofKind) sb.Append($"; {ofKind - wanted.Count} outside the chosen time not shown");
        if (shown.Count < wanted.Count) sb.Append("; the ones nearest the trigger are shown, so there are gaps");
        sb.Append(")\n");
        foreach (var e in shown)
        {
            sb.Append(string.Create(CultureInfo.InvariantCulture, $"{e.T / 1000,10:+0.000;-0.000;0.000}  {e.Time:HH:mm:ss.fff}  {e.Kind,-9}  "));
            sb.Append(Describe(e)).Append('\n');
            if (!string.IsNullOrEmpty(e.Detail))
                foreach (var l in e.Detail.Split('\n')) if (l.Trim().Length > 0) sb.Append(' ', 37).Append(Clean(l.TrimEnd())).Append('\n');
        }
        return sb.ToString();
    }

    private static IReadOnlyList<FlightEvent> Nearest(IReadOnlyList<FlightEvent> all, int max)
    {
        if (all.Count <= max) return all;
        var byDistance = Enumerable.Range(0, all.Count).OrderBy(i => Math.Abs(all[i].T)).ToList();
        var others = byDistance.Where(i => all[i].Kind != FlightKinds.Signal).ToList();
        var signals = byDistance.Where(i => all[i].Kind == FlightKinds.Signal).ToList();
        var forOthers = Math.Min(others.Count, Math.Max((max + 1) / 2, max - signals.Count));
        return others.Take(forOthers).Concat(signals.Take(max - forOthers)).Order().Select(i => all[i]).ToList();
    }

    private static string Describe(FlightEvent e)
    {
        var cut = e.Length is { } n ? $" (cut; {n} characters)" : "";
        switch (e.Kind)
        {
            case FlightKinds.Signal or FlightKinds.Touch or FlightKinds.Eisc:
                var from = new List<string>();
                if (!string.IsNullOrEmpty(e.Source)) from.Add(e.Source);
                if (!string.IsNullOrEmpty(e.Symbol) && e.Symbol != e.Source) from.Add(e.Symbol);
                if (!string.IsNullOrEmpty(e.Cause)) from.Add("because of " + e.Cause);
                return Clean($"{e.Name} = ") + (e.Type == "serial" ? $"\"{Clean(e.Value)}\"" : Clean(e.Value)) + cut + (from.Count == 0 ? "" : Clean($"   [{string.Join(", ", from)}]"));
            case FlightKinds.Tx or FlightKinds.Rx:
                return $"{Clean(e.Name)} {(e.Kind == FlightKinds.Tx ? "sent" : "received")} \"{SimText.Escape(e.Value ?? "")}\"{cut}{(e.Source is null or "program" or "remote" ? "" : Clean($"   [{e.Source}]"))}";
            case FlightKinds.Exception:
                return Clean($"{e.Name} in {e.Source}: {e.Value}") + cut;
            case FlightKinds.Log:
                return Clean($"{e.Name}: {e.Value}") + cut;
            default:
                return Clean(e.Name is null ? e.Value : $"{e.Name}: {e.Value}") + cut;
        }
    }

    internal static string? FirstLine(string? s) => s?.Split('\n')[0].TrimEnd('\r');
    private static string Stamp(DateTimeOffset t) => t.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);

    // Control characters as escapes, so text from a device can't start a line of its own.
    private static string Clean(string? s)
    {
        if (string.IsNullOrEmpty(s) || !s.Any(char.IsControl)) return s ?? "";
        var sb = new StringBuilder(s.Length + 8);
        foreach (var ch in s) sb.Append(char.IsControl(ch) ? SimText.Escape(ch.ToString()) : ch.ToString());
        return sb.ToString();
    }
}
