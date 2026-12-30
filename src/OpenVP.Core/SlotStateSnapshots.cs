using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenVP.Core;

/// <summary>One input join a device holds: what a panel (or the other end of an EISC) last sent the program.</summary>
public sealed record StateInput(string IpId, uint SmartObject, string Kind, uint Join, string Value);

/// <summary>One named signal of the program and its value when the snapshot was taken.</summary>
public sealed record StateSignal(string Name, string Kind, string Value);

/// <summary>One file from the slot's NVRAM or User folder (or the runtime's <c>nvram.json</c>), path relative to the slot folder with '/'.</summary>
public sealed record StateFile(string Path, string Base64);

/// <summary>A device simulator's state values.</summary>
public sealed record StateSimulator(string Id, string Name, Dictionary<string, string> State);

/// <summary>
/// The running state of a slot under a name: device inputs, named signal values, the NVRAM and User files (plus the runtime's
/// <c>nvram.json</c>, where SIMPL Windows keeps Make String Permanent and similar values) and simulator state. Unlike
/// <see cref="SlotSnapshots"/> (program files, for roll back) this is what the program has and remembers while it runs, for putting
/// a test back to a known point.
/// </summary>
public sealed record SlotStateSnapshot(
    string Name, int Slot, DateTimeOffset Time, string? Program, string? ProgramFile, string? Kind,
    List<StateInput> Inputs, List<StateSignal> Signals, List<StateFile> Files, List<StateSimulator> Simulators, List<string> SkippedFiles)
{
    public long FileBytes => Files.Sum(f => (long)f.Base64.Length * 3 / 4);
}

/// <summary>A snapshot as listed: no contents.</summary>
public sealed record StateSnapshotInfo(string Name, DateTimeOffset Time, string? Program, int Inputs, int Signals, int Files, long FileBytes, int Simulators, bool Saved);

/// <summary>What a restore did and didn't put back.</summary>
public sealed class StateRestoreReport
{
    public string Mode { get; set; } = "live";
    public bool ProgramMatches { get; set; } = true;
    public string? ProgramNote { get; set; }
    public int InputsRestored { get; set; }
    public List<string> InputsMissingDevice { get; } = new();
    public int SignalsForced { get; set; }
    public List<string> SignalsRefused { get; } = new();
    public int FilesWritten { get; set; }
    public List<string> FilesRemoved { get; } = new();
    public List<string> FilesFailed { get; } = new();
    public bool FilesSkipped { get; set; }
    public int SimulatorsRestored { get; set; }
    public List<string> SimulatorsMissing { get; } = new();
    public bool SimulatorsSkipped { get; set; }
    /// <summary>Signals whose value after the restore still differs from the snapshot: (name, expected, actual).</summary>
    public List<StateDifference> Differences { get; } = new();
    public int DifferencesTotal { get; set; }
    public List<string> NotRestored { get; } = new();
}

public sealed record StateDifference(string Signal, string Expected, string? Actual);

/// <summary>
/// Named runtime-state snapshots per slot, kept in memory, optionally saved to <c>data/programNN/state/&lt;name&gt;.json</c>
/// (saved ones are found again after a restart). Thread-safe.
/// </summary>
public sealed class SlotStateStore
{
    public const long MaxFileBytes = 32L * 1024 * 1024;   // all files of one snapshot
    public const int MaxPerSlot = 50;
    private static readonly Regex NamePattern = new(@"^[A-Za-z0-9][A-Za-z0-9_.\-]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex JoinSignal = new(@"^IPID[0-9A-Fa-f]+\.", RegexOptions.Compiled);
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private readonly string _dataDirectory;
    private readonly object _gate = new();
    private readonly Dictionary<(int Slot, string Name), SlotStateSnapshot> _memory = new();

    public SlotStateStore(string dataDirectory) => _dataDirectory = dataDirectory;

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Processor, SlotStateStore> PerProcessor = new();

    /// <summary>The processor's one store, shared by the MCP tools and test-suite steps, so a suite can restore a snapshot taken with snapshot_state.</summary>
    public static SlotStateStore For(Processor processor) => PerProcessor.GetValue(processor, p => new SlotStateStore(p.DataDirectory));

    public static bool IsValidName(string? name) => name != null && NamePattern.IsMatch(name) && !name.Contains("..");

    /// <summary>True for a signal name that is a device join (IPID03.out.d1): restored through the device's inputs, not forced.</summary>
    public static bool IsJoinSignal(string name) => JoinSignal.IsMatch(name);

    private string Folder(int slot) => Path.Combine(_dataDirectory, $"program{slot:00}", "state");
    private string FileOf(int slot, string name) => Path.Combine(Folder(slot), name + ".json");

    // ------------------------------------------------------------------ take

    /// <summary>Capture the slot's running state under <paramref name="name"/> (replacing one of that name). Throws ArgumentException for a bad name.</summary>
    public SlotStateSnapshot Take(ProgramSlot slot, string name, bool save)
    {
        if (!IsValidName(name)) throw new ArgumentException("A snapshot name is 1-64 letters, digits, '_', '-' or '.', starting with a letter or digit.");
        var rt = slot.Runtime;
        var inputs = new List<StateInput>();
        foreach (var d in slot.Devices.OrderBy(d => d.IpId))
            foreach (var (k, v) in d.InputSnapshot().OrderBy(kv => kv.Key.SmartObject).ThenBy(kv => kv.Key.Kind).ThenBy(kv => kv.Key.Join))
                inputs.Add(new StateInput($"{d.IpId:X2}", k.SmartObject, JoinKey.KindLetter(k.Kind).ToString(), k.Join, Text(v)));
        var signals = (rt?.GetSignals() ?? Array.Empty<SignalInfo>())
            .Select(s => new StateSignal(s.Name, JoinKey.KindLetter(s.Kind).ToString(), Text(s.Value))).ToList();
        var (files, skipped) = ReadFiles(slot.Directory);
        var sims = slot.Io.Simulators.All.Select(h => new StateSimulator(h.Def.Id, h.Def.Name, h.Engine.State.ToDictionary(kv => kv.Key, kv => kv.Value))).ToList();
        var snap = new SlotStateSnapshot(name, slot.Number, DateTimeOffset.Now, rt?.ProgramName,
            slot.ProgramPath is null ? null : Path.GetFileName(slot.ProgramPath), rt?.Kind, inputs, signals, files, sims, skipped);
        lock (_gate)
        {
            if (!_memory.ContainsKey((slot.Number, name)) && _memory.Keys.Count(k => k.Slot == slot.Number) >= MaxPerSlot)
                throw new ArgumentException($"A slot keeps at most {MaxPerSlot} state snapshots. Delete some first.");
            _memory[(slot.Number, name)] = snap;
        }
        if (save) Save(snap);
        return snap;
    }

    internal static (List<StateFile>, List<string>) ReadFiles(string slotDir)
    {
        var files = new List<StateFile>();
        var skipped = new List<string>();
        long total = 0;
        IEnumerable<string> Candidates()
        {
            foreach (var root in SlotFiles.BrowsableRoots)
            {
                var dir = Path.Combine(slotDir, root);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal)) yield return f;
            }
            var store = Path.Combine(slotDir, "nvram.json");
            if (File.Exists(store)) yield return store;
        }
        foreach (var f in Candidates())
        {
            var rel = Path.GetRelativePath(slotDir, f).Replace('\\', '/');
            try
            {
                var len = new FileInfo(f).Length;
                if (total + len > MaxFileBytes) { skipped.Add($"{rel} (the snapshot's files would pass {MaxFileBytes / (1024 * 1024)} MB)"); continue; }
                var bytes = File.ReadAllBytes(f);
                total += bytes.Length;
                files.Add(new StateFile(rel, Convert.ToBase64String(bytes)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped.Add($"{rel} ({e.Message})"); }
        }
        return (files, skipped);
    }

    internal static string Text(object? v) => v switch
    {
        bool b => b ? "1" : "0",
        null => "",
        _ => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? ""
    };

    internal static object Value(string kind, string text) => kind switch
    {
        "d" => text == "1" ? SigValue.True : SigValue.False,
        "a" => ushort.TryParse(text, out var u) ? u : (ushort)0,
        _ => text
    };

    private static SigKind KindOf(string k) => k switch { "d" => SigKind.Digital, "a" => SigKind.Analog, _ => SigKind.Serial };

    // ------------------------------------------------------------------ store

    public void Save(SlotStateSnapshot snap)
    {
        try
        {
            Directory.CreateDirectory(Folder(snap.Slot));
            var path = FileOf(snap.Slot, snap.Name);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snap, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"Couldn't save the state snapshot: {e.Message}", e);
        }
    }

    /// <summary>The snapshot by name: from memory, else from its saved file. Null if there is none.</summary>
    public SlotStateSnapshot? Get(int slot, string name)
    {
        if (!IsValidName(name)) return null;
        lock (_gate) if (_memory.TryGetValue((slot, name), out var s)) return s;
        var path = FileOf(slot, name);
        if (!File.Exists(path)) return null;
        try
        {
            var s = JsonSerializer.Deserialize<SlotStateSnapshot>(File.ReadAllText(path), Json);
            if (s == null) return null;
            s = s with { Slot = slot, Name = name };
            lock (_gate) _memory[(slot, name)] = s;
            return s;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    public bool IsSaved(int slot, string name) => IsValidName(name) && File.Exists(FileOf(slot, name));

    public IReadOnlyList<StateSnapshotInfo> List(int slot)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        lock (_gate) foreach (var k in _memory.Keys) if (k.Slot == slot) names.Add(k.Name);
        if (Directory.Exists(Folder(slot)))
            foreach (var f in Directory.EnumerateFiles(Folder(slot), "*.json"))
                if (IsValidName(Path.GetFileNameWithoutExtension(f))) names.Add(Path.GetFileNameWithoutExtension(f));
        return names.Select(n => Get(slot, n)).Where(s => s != null)
            .Select(s => new StateSnapshotInfo(s!.Name, s.Time, s.Program, s.Inputs.Count, s.Signals.Count, s.Files.Count, s.FileBytes, s.Simulators.Count, IsSaved(slot, s.Name)))
            .OrderByDescending(i => i.Time).ToList();
    }

    /// <summary>Forget a snapshot, in memory and on disk. False if there was none.</summary>
    public bool Delete(int slot, string name)
    {
        if (!IsValidName(name)) return false;
        bool had;
        lock (_gate) had = _memory.Remove((slot, name));
        var path = FileOf(slot, name);
        if (File.Exists(path)) { try { File.Delete(path); had = true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"Couldn't delete {name}: {e.Message}", e); } }
        return had;
    }

    // ------------------------------------------------------------------ restore parts

    /// <summary>
    /// Put the slot's NVRAM and User folders back exactly as in the snapshot (files written, files added since removed).
    /// <c>nvram.json</c> only when <paramref name="includeRuntimeStore"/>: a running SIMPL Windows program holds it in memory and
    /// would write over it, so it is restored only while no program runs (a reload).
    /// </summary>
    public static void RestoreFiles(ProgramSlot slot, SlotStateSnapshot snap, bool includeRuntimeStore, StateRestoreReport report)
    {
        var dir = Path.GetFullPath(slot.Directory);
        var wanted = new HashSet<string>(snap.Files.Select(f => f.Path), StringComparer.Ordinal);
        foreach (var f in snap.Files)
        {
            if (f.Path == "nvram.json" && !includeRuntimeStore) continue;
            try
            {
                var target = Path.GetFullPath(Path.Combine(dir, f.Path));
                if (!target.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.Ordinal)) { report.FilesFailed.Add($"{f.Path} (outside the slot folder)"); continue; }
                var bytes = Convert.FromBase64String(f.Base64);
                if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, bytes);
                report.FilesWritten++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { report.FilesFailed.Add($"{f.Path} ({e.Message})"); }
        }
        foreach (var root in SlotFiles.BrowsableRoots)
        {
            var rootDir = Path.Combine(dir, root);
            if (!Directory.Exists(rootDir)) continue;
            foreach (var f in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories).ToList())
            {
                var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
                if (wanted.Contains(rel) || snap.SkippedFiles.Any(s => s.StartsWith(rel + " ", StringComparison.Ordinal))) continue;
                try { File.Delete(f); report.FilesRemoved.Add(rel); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { report.FilesFailed.Add($"{rel} (couldn't remove: {e.Message})"); }
            }
        }
        if (includeRuntimeStore && !wanted.Contains("nvram.json") && File.Exists(Path.Combine(dir, "nvram.json")))
        {
            try { File.Delete(Path.Combine(dir, "nvram.json")); report.FilesRemoved.Add("nvram.json"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { report.FilesFailed.Add($"nvram.json (couldn't remove: {e.Message})"); }
        }
    }

    /// <summary>Set each simulator's state back (by id, else by name): reset to its definition, then the snapshot's values.</summary>
    public static void RestoreSimulators(ProgramSlot slot, SlotStateSnapshot snap, StateRestoreReport report)
    {
        foreach (var s in snap.Simulators)
        {
            var h = slot.Io.Simulators.Find(s.Id) ?? slot.Io.Simulators.Find(s.Name);
            if (h == null) { report.SimulatorsMissing.Add(s.Name); continue; }
            var now = h.Engine.State;
            if (now.Count == s.State.Count && s.State.All(kv => now.TryGetValue(kv.Key, out var v) && v == kv.Value)) { report.SimulatorsRestored++; continue; }
            h.Engine.ResetState();
            foreach (var kv in s.State) h.Engine.SetState(kv.Key, kv.Value);
            report.SimulatorsRestored++;
        }
    }

    /// <summary>
    /// Drive every device input back to its snapshot value, as a panel would (only joins whose value differs, so nothing that is
    /// already right is pressed again). Inputs that are set now but weren't in the snapshot go back to their default.
    /// </summary>
    public static void RestoreInputs(ProgramSlot slot, SlotStateSnapshot snap, StateRestoreReport report)
    {
        var byDevice = snap.Inputs.GroupBy(i => i.IpId).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var d in slot.Devices.OrderBy(d => d.IpId))
        {
            var want = new Dictionary<JoinKey, object>();
            if (byDevice.TryGetValue($"{d.IpId:X2}", out var list))
                foreach (var i in list) want[new JoinKey(KindOf(i.Kind), i.Join, i.SmartObject)] = Value(i.Kind, i.Value);
            foreach (var (k, v) in d.InputSnapshot())
                if (!want.ContainsKey(k) && !SigValue.AreEqual(v, SigValue.Default(k.Kind))) want[k] = SigValue.Default(k.Kind);
            foreach (var (k, v) in want)
            {
                if (SigValue.AreEqual(d.GetInput(k), v)) continue;
                d.ReceiveInput(k, v);
                report.InputsRestored++;
            }
        }
        foreach (var id in byDevice.Keys)
            if (!slot.Devices.Any(d => $"{d.IpId:X2}".Equals(id, StringComparison.OrdinalIgnoreCase)))
                report.InputsMissingDevice.Add(id);
    }

    /// <summary>
    /// Force the program's named signals (not device joins) that differ from the snapshot. A runtime drives a forced signal like the
    /// debugger does: the logic downstream reacts, but a symbol's own memory (a toggle, an interlock, a counter) isn't changed by it.
    /// </summary>
    public static void RestoreSignals(ProgramSlot slot, SlotStateSnapshot snap, StateRestoreReport report)
    {
        var rt = slot.Runtime;
        if (rt == null) return;
        var now = rt.GetSignals().ToDictionary(s => s.Name, s => s, StringComparer.Ordinal);
        foreach (var s in snap.Signals)
        {
            if (IsJoinSignal(s.Name)) continue;
            if (!now.TryGetValue(s.Name, out var cur)) { report.SignalsRefused.Add(s.Name + " (not in this program)"); continue; }
            var want = Value(s.Kind, s.Value);
            if (SigValue.AreEqual(SigValue.Coerce(cur.Kind, cur.Value), SigValue.Coerce(cur.Kind, want))) continue;
            if (slot.ForceSignal(s.Name, want)) report.SignalsForced++;
            else report.SignalsRefused.Add(s.Name);
        }
    }

    /// <summary>Compare the program's signals now with the snapshot and list what still differs (at most <paramref name="max"/>).</summary>
    public static void Compare(ProgramSlot slot, SlotStateSnapshot snap, StateRestoreReport report, int max = 50)
    {
        var now = (slot.Runtime?.GetSignals() ?? Array.Empty<SignalInfo>()).ToDictionary(s => s.Name, s => s, StringComparer.Ordinal);
        foreach (var s in snap.Signals)
        {
            if (!now.TryGetValue(s.Name, out var cur)) continue;
            var want = Value(s.Kind, s.Value);
            if (SigValue.AreEqual(SigValue.Coerce(cur.Kind, cur.Value), SigValue.Coerce(cur.Kind, want))) continue;
            report.DifferencesTotal++;
            if (report.Differences.Count < max) report.Differences.Add(new StateDifference(s.Name, s.Value, Text(cur.Value)));
        }
    }

    /// <summary>Wait until the slot thread has run everything queued so far (the inputs and forces just sent), then <paramref name="settleMs"/> more.</summary>
    public static void Settle(ProgramSlot slot, int settleMs)
    {
        for (int i = 0; i < 2; i++)
        {
            try { slot.Dispatcher.Invoke(static () => { }); }
            catch (Exception e) when (e is ObjectDisposedException or TimeoutException) { break; }
            if (i == 0 && settleMs > 0) Thread.Sleep(settleMs);
        }
    }

    /// <summary>
    /// Unload the slot's program, run <paramref name="between"/> (restore files while nothing runs), and load it again from its file and
    /// start it. Holds the slot's lifecycle lock throughout. Throws InvalidOperationException when the slot has no program.
    /// </summary>
    public static void Reload(Processor processor, int slotNumber, Action between)
    {
        processor.WithSlotLocked(slotNumber, s =>
        {
            var path = s.ProgramPath ?? throw new InvalidOperationException($"Slot {slotNumber} has no program to reload.");
            s.Unload();
            between();
            processor.LoadProgram(slotNumber, path, true);
            return 0;
        });
    }
}
