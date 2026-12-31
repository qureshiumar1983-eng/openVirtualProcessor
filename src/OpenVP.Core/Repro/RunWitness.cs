using System.Diagnostics;
using System.Text.Json;
using OpenVP.Core.Learning;
using OpenVP.Core.Ops;
using OpenVP.Core.Reports;
using OpenVP.Core.Rigs;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Repro;

/// <summary>
/// Looks on while a room check runs: writes down the room as it is when the check begins, then what goes over the slot's ports and connections and what people press.
/// Only a check that fails is kept (<see cref="Finish"/>). It changes nothing in the slot, reads files on the check's own thread and holds a limited amount.
/// </summary>
public sealed class RunWitness : IDisposable
{
    private const int MaxLines = 20_000, MaxInputs = 5_000, MaxSignals = 20_000;
    private const long MaxCharacters = 8 * 1024 * 1024;

    private readonly ProgramSlot _slot;
    private readonly DateTimeOffset _started = DateTimeOffset.Now;
    private readonly long _t0 = Stopwatch.GetTimestamp();
    private readonly object _gate = new();
    private readonly List<FlightEvent> _traffic = [];
    private readonly List<ReproInput> _inputs = [];
    private readonly List<string> _notes = [];
    private readonly HashSet<string> _secrets = new(StringComparer.Ordinal);
    private readonly TestRig _rig;
    private readonly string? _version;
    private readonly IReadOnlyList<TrafficLog> _before;
    private readonly IReadOnlyList<string> _connected;
    private readonly DeviceTap _tap;
    private long _characters;
    private bool _full, _done;

    /// <summary>Begins to look on. Not on a slot's thread: it reads the slot's files.</summary>
    public RunWitness(ProgramSlot slot)
    {
        _slot = slot;
        var export = new RigBuilder(slot.Processor).Export(slot.Number, "The room when the check began", withState: true).Rig;
        _version = export.Program?.Version;
        foreach (var s in export.State?.Inputs ?? []) if (s.Kind == "s" && SecretWords.IsName(slot.FindDevice(Convert.ToUInt32(s.IpId, 16))?.Description)) SecretWords.Add(_secrets, s.Value);
        var signals = (slot.Runtime?.GetSignals() ?? []).Where(s => !SlotStateStore.IsJoinSignal(s.Name) && s.Name.Length > 0).Take(MaxSignals).ToList();
        foreach (var s in signals) if (s.Value is string text && SecretWords.IsName(s.Name)) SecretWords.Add(_secrets, text);
        var online = slot.Devices.Where(d => d.Online && d.Type != "EISC").Select(d => $"{slot.PublicIpId(d.IpId):X2}").ToHashSet(StringComparer.Ordinal);
        _rig = export with
        {
            Program = null, RoomId = null, Watches = null, DeviceWatches = null, IpTable = export.IpTable?.Where(e => e.AnswersAt != null).Select(e => e with { Description = null }).ToList() is { Count: > 0 } moved ? moved : null,
            Panels = export.Panels!.Select(p => p.IpId).Concat(online).Distinct().Select(ip => new RigPanel { IpId = ip, Name = export.Panels!.FirstOrDefault(p => p.IpId == ip)?.Name, Online = online.Contains(ip) }).ToList(),
            State = new RigState { Files = export.State!.Files, Inputs = export.State.Inputs, Signals = signals.Select(s => new StateSignal(s.Name, JoinKey.KindLetter(s.Kind).ToString(), SlotStateStore.Text(s.Value))).ToList() }
        };
        _before = TrafficLog.Live(slot.Io);
        _connected = slot.Io.Sockets.All.Where(s => s is { Role: "client", Protocol: "tcp", Closed: null, State: "connected", Remote.Length: > 0 }).Select(s => s.Remote).Distinct().Take(50).ToList();
        slot.Io.Ports.TrafficSeen += OnTraffic;
        slot.Io.Sockets.TrafficSeen += OnTraffic;
        _tap = new DeviceTap(slot, OnInput, null);
    }

    private double Now => Stopwatch.GetElapsedTime(_t0).TotalMilliseconds;

    private void OnTraffic(string port, TrafficDir dir, string text, string origin)
    {
        lock (_gate)
        {
            if (_done || _full) return;
            if (_traffic.Count >= MaxLines || (_characters += text.Length) > MaxCharacters) { _full = true; _notes.Add($"There was so much device traffic that only the first {Now / 1000:0} seconds of it were kept."); return; }
            _traffic.Add(new FlightEvent { T = Now, Kind = dir == TrafficDir.Tx ? FlightKinds.Tx : FlightKinds.Rx, Name = port, Value = text, Source = origin });
        }
    }

    // What the suite itself sends isn't somebody else's input, nor is a signal forced by hand.
    private void OnInput(JoinDevice d, JoinKey key, object value, InputSource source)
    {
        if (source == InputSource.Device || source == InputSource.Panel && (SuiteInput.Current != null || ForceScope.Active)) return;
        lock (_gate)
            if (!_done && _inputs.Count < MaxInputs) _inputs.Add(new ReproInput(Now, $"{d.IpId:X2}", key.SmartObject, JoinKey.KindLetter(key.Kind).ToString(), key.Join, SlotStateStore.Text(value), source == InputSource.Eisc));
    }

    /// <summary>The failed check as a file, without the program: that is added when somebody asks for it. Passwords are out of it already.</summary>
    public ReproFile Finish(RoomCheckRun run, RoomCheck check, SuiteResult seen)
    {
        List<TrafficLog> during;
        List<ReproInput> inputs;
        lock (_gate) { _done = true; during = TrafficLog.FromEvents(_traffic).ToList(); inputs = _inputs.ToList(); }
        Dispose();
        var suite = RoomCheckStore.SuiteOf(check);
        foreach (var s in seen.Secrets) SecretWords.Add(_secrets, s);
        foreach (var step in suite.StepsToRun(null)) foreach (var kind in new[] { "set", "setPanel", "expect", "expectPanel" }) SecretWords.AddFrom(_secrets, kind, step.Json);

        // Before the check in milliseconds of the clock, during it from its start.
        var zero = _started.ToUnixTimeMilliseconds();
        var logs = _before.Select(b => b with { Lines = b.Lines.Select(l => l with { T = l.T - zero }).Where(l => l.T < 0).ToList() }).Concat(during).GroupBy(l => (l.Kind, l.Target))
            .Select(g => new TrafficLog(g.Key.Kind, g.Key.Target, g.SelectMany(l => l.Lines).OrderBy(l => l.T).ToList(), true, [])).Where(l => l.Lines.Count > 0).ToList();
        var traffic = ReproTraffics.Clean(logs, _secrets);
        var mask = new SecretMask(_secrets);

        if (suite.StepsToRun(null).Any(s => s.Json.TryGetProperty("replay", out _))) _notes.Add("The suite replays a recording, which isn't in this file. That step can't be played again.");

        var files = new List<StateFile>();
        var masked = 0;
        foreach (var f in _rig.State!.Files ?? [])
        {
            var name = Path.GetFileName(f.Path);
            if (Path.GetExtension(name).ToLowerInvariant() is ".pfx" or ".pem" or ".key" or ".p12") { _notes.Add($"The file {f.Path} was left out: it looks like a key."); continue; }
            var clean = mask.File(name, Convert.FromBase64String(f.Base64));
            if (clean != null) masked++;
            files.Add(clean == null ? f : f with { Base64 = Convert.ToBase64String(clean) });
        }
        if (masked > 0) _notes.Add($"A known password was replaced in {masked} NVRAM or User {(masked == 1 ? "file" : "files")}.");
        var rig = _rig with
        {
            State = new RigState
            {
                Files = files, Inputs = _rig.State.Inputs?.Select(i => i.Kind == "s" ? i with { Value = mask.Text(i.Value) } : i).ToList(),
                Signals = _rig.State.Signals?.Select(s => s.Kind == "s" ? s with { Value = mask.Text(s.Value) } : s).ToList()
            },
            Simulators = _rig.Simulators?.Select(s => JsonSerializer.Deserialize<SimDef>(mask.Json(JsonSerializer.Serialize(s)))!).ToList()
        };
        return new ReproFile
        {
            Format = ReproFile.CurrentFormat, Id = run.Id, Slot = run.Slot, Name = run.Name, Reason = mask.Text(run.Reason), Started = _started, Finished = run.Finished,
            OpenVpVersion = typeof(RunWitness).Assembly.GetName().Version?.ToString(3), Program = new(run.Program, run.ProgramFile, run.ProgramSha256, _version, []),
            Suite = mask.Json(check.Suite), Tags = check.Tags, ExcludeTags = check.ExcludeTags, TimeoutSeconds = check.TimeoutSeconds,
            Failures = ReproFailure.Of(seen).Select(f => f with { Message = mask.Text(f.Message), Expected = f.Expected == null ? null : mask.Text(f.Expected), Actual = f.Actual == null ? null : mask.Text(f.Actual) }).ToList(),
            Rig = JsonSerializer.Deserialize<JsonElement>(rig.ToJson()), Panels = Panels(suite), Traffic = traffic, Connected = _connected,
            Inputs = inputs.Select(i => i.Kind == "s" ? i with { Value = mask.Text(i.Value) } : i).ToList(), Hidden = _secrets.Count, Notes = _notes.ToList()
        };
    }

    /// <summary>The slot's panel projects, when the suite looks at a panel.</summary>
    private List<ReproBlob> Panels(TestSuite suite)
    {
        var list = new List<ReproBlob>();
        var folder = Path.Combine(_slot.Processor.DataDirectory, "panels", $"slot{_slot.Number:00}");
        if (!Directory.Exists(folder) || !suite.StepsToRun(null).Any(s => s.KindIn(TestStepRegistry.Default).Name.Contains("Panel", StringComparison.Ordinal))) return list;
        var files = new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).ToList();
        if (files.Sum(f => f.Length) > ReproFile.MaxPanelBytes) { _notes.Add("The panel projects are too big and were left out, so the steps on the panel can't be played again."); return list; }
        foreach (var f in files) list.Add(new(Path.GetRelativePath(folder, f.FullName).Replace('\\', '/'), Convert.ToBase64String(File.ReadAllBytes(f.FullName))));
        return list;
    }

    public void Dispose()
    {
        lock (_gate) _done = true;
        _slot.Io.Ports.TrafficSeen -= OnTraffic;
        _slot.Io.Sockets.TrafficSeen -= OnTraffic;
        _tap.Dispose();
    }
}

internal static class ReproTraffics
{
    /// <summary>The logs as whole messages, with every password marked. What was found is added to <paramref name="secrets"/>.</summary>
    public static List<ReproTraffic> Clean(IReadOnlyList<TrafficLog> logs, HashSet<string> secrets)
    {
        // Twice: a password seen on one port may have gone over another before.
        foreach (var l in logs) { var s = new TrafficSecrets(secrets); s.Clean(Conversation.Whole(l).ToList()); secrets.UnionWith(s.Values); }
        return logs.Select(l => new ReproTraffic(l.Kind, l.Target, new TrafficSecrets(secrets).Clean(Conversation.Whole(l).ToList())
            .Select(x => new ReproLine(Math.Round(x.T, 1), x.Dir == TrafficDir.Tx ? "tx" : "rx", x.Text, x.Connection.Length == 0 ? null : x.Connection, x.Origin.Length == 0 ? null : x.Origin)).ToList())).ToList();
    }
}

/// <summary>
/// The last failed checks of each slot, ready to be played again: <c>data/repro/slotNN/&lt;run&gt;.json</c>, readable by the account OpenVP runs as only, because device traffic and
/// NVRAM can hold passwords nobody recognised. Not in exports, backups or git.
/// </summary>
public sealed class ReproStore(string dataDirectory)
{
    public const long MaxBytesPerSlot = 200L * 1024 * 1024;
    private static readonly System.Text.RegularExpressions.Regex Id = new(@"^[0-9a-f]{12}\z");
    private readonly string _root = Path.Combine(dataDirectory, "repro");
    private readonly object _gate = new();

    private string Dir(int slot) => Path.Combine(_root, $"slot{slot:00}");
    private string? PathOf(int slot, string? id) => id != null && Id.IsMatch(id) ? Path.Combine(Dir(slot), id + ".json") : null;
    private List<FileInfo> Files(int slot) => !Directory.Exists(Dir(slot)) ? [] : new DirectoryInfo(Dir(slot)).EnumerateFiles("*.json").Where(f => Id.IsMatch(Path.GetFileNameWithoutExtension(f.Name))).OrderByDescending(f => f.LastWriteTimeUtc).ToList();

    /// <summary>Saves one and deletes the slot's oldest until at most <paramref name="keep"/> are left. Throws IOException or UnauthorizedAccessException.</summary>
    public void Save(ReproFile f, int keep)
    {
        var path = PathOf(f.Slot, f.Id) ?? throw new ArgumentException("That isn't the id of a run.");
        var data = f.ToBytes();
        lock (_gate)
        {
            FlightStore.MakePrivate(_root);
            FlightStore.MakePrivate(Dir(f.Slot));
            foreach (var old in Directory.EnumerateFiles(Dir(f.Slot), "*.tmp").ToList()) File.Delete(old);
            var how = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var s = new FileStream(path + ".tmp", how)) s.Write(data);
            File.Move(path + ".tmp", path, true);
            long bytes = 0;
            var kept = 0;
            foreach (var x in Files(f.Slot).OrderByDescending(x => x.FullName == path))
                if (++kept > Math.Max(1, keep) || (bytes += x.Length) > MaxBytesPerSlot && kept > 1) try { x.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The ids of the runs that can be played again, newest first.</summary>
    public IReadOnlyList<string> List(int slot)
    {
        lock (_gate) try { return Files(slot).Select(f => Path.GetFileNameWithoutExtension(f.Name)).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>One, or null when it isn't there or is damaged.</summary>
    public ReproFile? Get(int slot, string? id)
    {
        if (PathOf(slot, id) is not { } path) return null;
        lock (_gate) try { return File.Exists(path) ? ReproFile.Parse(File.ReadAllBytes(path)) : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ReproException) { return null; }
    }
}
