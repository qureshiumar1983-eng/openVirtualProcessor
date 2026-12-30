using System.Collections.Concurrent;
using System.Text.Json;
using OpenVP.Core.Ops;

namespace OpenVP.Core.Rigs;

/// <summary>What setting a rig up would do (<see cref="RigBuilder.Plan"/>). It can be set up when there are no <see cref="Problems"/>.</summary>
/// <param name="Changes">What changes in the slot, one sentence each, in plain words.</param>
/// <param name="Warnings">What to know first: it can be set up anyway.</param>
public sealed record RigPlan(int Slot, string Name, IReadOnlyList<string> Changes, IReadOnlyList<string> Problems, IReadOnlyList<string> Warnings)
{
    public bool CanBuild => Problems.Count == 0;
}

/// <summary>The rig that is up in a slot.</summary>
/// <param name="Warnings">What didn't fit when it was set up, such as an IP ID the program doesn't have.</param>
/// <param name="Restarted">OpenVP was restarted since: the clock, the faults and the virtual panels are gone; the rest is still there.</param>
public sealed record RigUp(int Slot, string Name, string? Description, DateTimeOffset Since, string Who, IReadOnlyList<string> Changes, IReadOnlyList<string> Warnings, string? Before, bool Restarted);

/// <summary>What taking a rig down did. <see cref="Warnings"/> says what couldn't be put back exactly.</summary>
public sealed record RigTakenDown(int Slot, string Name, string? Program, IReadOnlyList<string> Warnings);

/// <summary>A slot written down as a rig, and what the file can't hold.</summary>
public sealed record RigExport(TestRig Rig, IReadOnlyList<string> Notes);

public sealed record RigBuildOptions
{
    /// <summary>Where the files it names come from.</summary>
    public IRigFiles Files { get; init; } = NoRigFiles.Instance;
    public string Who { get; init; } = "";
    /// <summary>Take the place of a rig that is up. What was there before the first one is still what comes back.</summary>
    public bool Replace { get; init; }
    /// <summary>The slots whose kept program versions may be used (a slot-limited account). Null: all.</summary>
    public Func<int, bool>? CanSee { get; init; }
    /// <summary>How long the program gets to settle before and after the saved inputs and signals are set.</summary>
    public int SettleMs { get; init; } = 300;
}

/// <summary>What else has to happen around a rig, for whoever owns the processor. All run with the slot's lifecycle lock held and must not wait for another slot.</summary>
public sealed record RigHooks
{
    /// <summary>The slot's program is about to be replaced: stop reloading it from disk, forget its crashes.</summary>
    public Action<int>? Changing { get; init; }
    /// <summary>The slot's folders were put back: read what else is kept in them again.</summary>
    public Action<int>? FilesPutBack { get; init; }
    /// <summary>What was there before is back; the argument is what the slot remembers of its program.</summary>
    public Action<int, ProgramMemory?>? PutBack { get; init; }
}

/// <summary>
/// Sets up a <see cref="TestRig"/> in a slot and takes it down again (docs/test-rigs.md). Before anything changes, the slot's program, NVRAM and User files, devices,
/// panel projects, watches, Room ID and clock are copied to <c>data/rigs/slotNN</c>, apart from the snapshots people see so those can't push it out; <see cref="TakeDown"/>
/// puts them back and starts the program that was there. A rig that can't be set up completely is taken down again. The copy survives a restart of OpenVP.
/// Thread-safe. The server holds the slot's upload lock around <see cref="Build"/> and <see cref="TakeDown"/>.
/// </summary>
public sealed class RigBuilder
{
    public const string RealDevices = "The program starts for real: addresses with no redirect and COM ports with no simulator still reach real devices.";

    private sealed record Saved
    {
        public string Name { get; init; } = "";
        public string? Description { get; init; }
        public DateTimeOffset Since { get; init; }
        public string Who { get; init; } = "";
        public string Boot { get; init; } = "";
        public List<string> Changes { get; init; } = [];
        public List<string> Warnings { get; init; } = [];
        /// <summary>The files the rig's program was loaded from, to tell whether someone loaded another one since.</summary>
        public string? RigFiles { get; init; }

        // What was there before.
        public string? Snapshot { get; init; }
        public string? Program { get; init; }
        public string? ProgramPath { get; init; }
        public bool Running { get; init; }
        public ProgramMemory? Memory { get; init; }
        public string RoomId { get; init; } = "";
        public List<WatchDef> Watches { get; init; } = [];
        public double ClockSpeed { get; init; } = 1;
        public double ClockOffsetMs { get; init; }
        public List<StateSimulator> Simulators { get; init; } = [];
        public List<SavedFault> Faults { get; init; } = [];
        public bool PanelsSaved { get; init; }
    }

    private sealed record SavedFault(string Simulator, SimFault Fault);

    /// <summary>A rig with its files read and compared with the slot.</summary>
    private sealed record Prepared(TestRig Rig, RigPlan Plan, IReadOnlyList<(string Name, byte[] Data)>? Program, IReadOnlyDictionary<string, (string Name, byte[] Data)> Panels, SlotStateSnapshot? State);

    /// <summary>What lives only as long as the processor, whichever builder made it.</summary>
    private sealed class Live
    {
        public readonly string Boot = Guid.NewGuid().ToString("N");
        public readonly ConcurrentDictionary<int, List<(JoinDevice Device, DeviceConnection Panel)>> Panels = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Processor, Live> PerProcessor = new();
    private readonly Live _live;
    private readonly Processor _processor;
    private readonly ProgramVersions _versions;
    private readonly RigHooks _hooks;
    private readonly SlotSnapshots _copies;
    private readonly string _root;

    public RigBuilder(Processor processor, ProgramVersions? versions = null, RigHooks? hooks = null)
    {
        _processor = processor;
        _live = PerProcessor.GetOrCreateValue(processor);
        _versions = versions ?? new ProgramVersions(processor.DataDirectory);
        _hooks = hooks ?? new RigHooks();
        _root = Path.Combine(processor.DataDirectory, "rigs");
        _copies = new SlotSnapshots(processor.DataDirectory, 1, _root);
    }

    private string Folder(int slot) => Path.Combine(_root, $"slot{slot:00}");
    private string SavedFile(int slot) => Path.Combine(Folder(slot), "before.json");
    private string PanelsOf(int slot) => Path.Combine(_processor.DataDirectory, "panels", $"slot{slot:00}");
    private static string RuntimeStore(ProgramSlot slot) => Path.Combine(slot.Directory, "nvram.json");
    private string Uploads(int slot) => DataLayout.Uploads(_processor.DataDirectory, slot);

    // ------------------------------------------------------------------ what is up

    /// <summary>The rig that is up in the slot, or null. Throws <see cref="RigException"/> when there is one but its file is damaged; <see cref="Forget"/> gets out of that.</summary>
    public RigUp? Current(int slot) => Read(slot) is { } s
        ? new RigUp(slot, s.Name, s.Description, s.Since, s.Who, s.Changes, s.Warnings, s.Program ?? (s.ProgramPath == null ? null : Path.GetFileName(s.ProgramPath)), s.Boot != _live.Boot) : null;

    private Saved? Read(int slot)
    {
        if (!File.Exists(SavedFile(slot))) return null;
        try { if (JsonSerializer.Deserialize<Saved>(File.ReadAllText(SavedFile(slot)), Integrations.IntegrationFiles.Json) is { } s) return s; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        throw new RigException($"A test rig is up in slot {slot}, but the file that says what was there before can't be read ({SavedFile(slot)}). Keep the slot as it is to be able to go on.");
    }

    private void Write(int slot, Saved s) => Integrations.IntegrationFiles.Save(SavedFile(slot), s);

    // ------------------------------------------------------------------ planning

    /// <summary>What setting the rig up would do. Changes nothing.</summary>
    public RigPlan Plan(int slot, TestRig rig, RigBuildOptions? options = null) => Prepare(slot, rig.Checked(), options ?? new()).Plan;

    private Prepared Prepare(int n, TestRig rig, RigBuildOptions o)
    {
        var slot = _processor.Slot(n);
        List<string> changes = [], problems = [], warnings = [];
        Saved? before = null; // with a rig up already, the slot goes back to what was there before it first
        void Try(Action read) { try { read(); } catch (RigException e) { problems.AddRange(e.Problems); } }
        static string Names(IEnumerable<string> names) { var l = names.ToList(); return string.Join(", ", l.Take(6)) + (l.Count > 6 ? $" and {l.Count - 6} more" : ""); }
        static string Count(int c, string one, string many) => c == 1 ? $"1 {one}" : $"{c} {many}";
        string Section(string one, string many, IReadOnlyList<string> now, IReadOnlyList<string> then) =>
            (then.Count == 0 ? $"No {many}" : $"{Count(then.Count, one, many)}: {Names(then)}") + (now.Count == 0 || before != null ? "" : $" (instead of {Names(now)})");

        Try(() => before = Read(n));
        if (before != null)
        {
            if (!o.Replace) problems.Add($"The rig “{before.Name}” is up in slot {n}. Take it down first, or replace it.");
            else changes.Add($"Takes down the rig “{before.Name}”; what was there before it is still what comes back afterwards");
        }

        var programPath = before == null ? slot.ProgramPath : before.ProgramPath;
        var was = before == null ? slot.Runtime?.ProgramName ?? (programPath == null ? null : Path.GetFileName(programPath)) : before.Program;
        IReadOnlyList<(string Name, byte[] Data)>? program = null;
        var start = rig.Program?.Start ?? true;
        var then = start ? "" : " and leaves it stopped";
        if (rig.Program is { Version: null, File: null } or null)
        {
            if (programPath == null) { if (rig.Program != null) problems.Add($"Slot {n} has no program. Give the rig's program a \"version\" or a \"file\"."); else warnings.Add($"Slot {n} has no program and the rig brings none."); }
            else if (!File.Exists(programPath)) problems.Add($"The file of the slot's program is gone ({programPath}).");
            else changes.Add($"Loads {was} again{then}, so it starts with this setup");
        }
        else
        {
            Try(() =>
            {
                string what;
                if (rig.Program.Version is { } id)
                {
                    var at = _processor.Slots.Select(s => s.Number).OrderBy(s => s == n ? 0 : 1).FirstOrDefault(s => (s == n || o.CanSee?.Invoke(s) != false) && _versions.FolderOf(s, id) != null);
                    program = at == 0 ? null : _versions.ReadFiles(at, id);
                    if (program is not { Count: > 0 }) throw new RigException($"There's no kept program version {id} here{(rig.Program.Name is { Length: > 0 } name ? $" ({name})" : "")}. Load the program once, or give its \"file\".");
                    what = $"{program[0].Name} (version {id})";
                }
                else what = (program = o.Files.Program(rig.Program.File!))[0].Name;
                if (!_processor.CanLoad(program[0].Name)) throw new RigException($"{program[0].Name} isn't a program OpenVP can load.");
                changes.Add($"Loads {what}{(was == null ? "" : $" in place of {was}")}{then}");
            });
        }

        if (rig.RoomId is { } room && !string.Equals(room, slot.RoomId, StringComparison.Ordinal))
        {
            if (_processor.FindSlotByRoomId(room) is { } other && other != slot) problems.Add($"The Room ID {room} is already used by another slot.");
            else changes.Add($"Room ID {room} (instead of {slot.RoomId}): panels that ask for the old one don't find the room");
        }
        if (rig.IpTable is { } ips)
        {
            var moved = ips.Where(e => e.AnswersAt != null).Select(e => $"{e.IpId} at {e.AnswersAt}").ToList();
            var now = slot.Io.Remap.Entries.Select(e => $"{e.Program:X2} at {e.Public:X2}").ToList();
            if (moved.Count + now.Count > 0) changes.Add(Section("IP ID that answers at another number", "IP IDs that answer at another number", now, moved));
        }
        var panels = new Dictionary<string, (string, byte[])>();
        if (rig.Panels is { } wanted)
        {
            var now = PanelUi.ForSlot(_processor, n);
            foreach (var p in wanted)
            {
                if (p.File is { } file)
                    Try(() =>
                    {
                        var f = panels[p.IpId] = o.Files.Panel(file);
                        if (f.Item2.LongLength > Ch5Panels.MaxArchiveBytes) throw new RigException($"The panel project {f.Item1} is too big.");
                        changes.Add($"Panel project {f.Item1} at IP ID {p.IpId}");
                    });
                else if (p.Name != null && !now.Any(x => $"{x.IpId:X2}" == p.IpId)) warnings.Add($"No panel project is loaded at IP ID {p.IpId} (the rig says “{p.Name}”). Give its \"file\".");
                if (p.Online) changes.Add($"The program sees a panel connected at IP ID {p.IpId}");
            }
            var gone = now.Where(x => wanted.All(p => p.IpId != $"{x.IpId:X2}")).Select(x => $"{x.Name} ({x.IpId:X2})").ToList();
            if (gone.Count > 0) changes.Add($"Without the panel projects {Names(gone)}");
        }

        var sims = rig.Simulators ?? before?.Simulators.Select(s => new SimDef { Id = s.Id, Name = s.Name, Kind = "" }).ToList() ?? slot.Io.Simulators.All.Select(h => h.Def).ToList();
        SimDef? Sim(string name) => sims.FirstOrDefault(s => s.Id == name && rig.Simulators == null) ?? sims.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (rig.Simulators != null)
        {
            changes.Add(Section("simulator", "simulators", slot.Io.Simulators.All.Select(h => h.Def.Name).ToList(), sims.Select(s => s.Name).ToList()));
            foreach (var s in sims.Where(s => s is { Enabled: true, Kind: not "com", Port: > 0 }))
                if (_processor.Slots.Any(x => x != slot && x.Io.Simulators.All.Any(h => h.ListenPort == s.Port && h.Def.Kind == s.Kind)))
                    problems.Add($"The simulator {s.Name} needs {s.Kind.ToUpperInvariant()} port {s.Port}, which another simulator on this computer uses. Port 0 picks a free one.");
        }
        if (rig.Redirects is { } reds)
        {
            changes.Add(Section("redirect", "redirects", slot.Io.Redirects.List.Select(r => r.From).ToList(), reds.Select(r => $"{r.From} to {r.To}").ToList()));
            foreach (var r in reds.Where(r => r.Enabled && r.To.StartsWith("sim:", StringComparison.OrdinalIgnoreCase)))
                if (Sim(r.To[4..].Trim()) is not { } s) problems.Add($"The redirect of {r.From} goes to the simulator “{r.To[4..].Trim()}”, which isn't there.");
                else if (s.Kind == "com" || !s.Enabled) problems.Add($"The redirect of {r.From} goes to the simulator “{s.Name}”, which {(s.Enabled ? "answers a COM port and not the network" : "is off")}.");
        }
        if (rig.Clock is { } clock && (clock.Speed ?? 1) is var speed)
            changes.Add($"The program's clock: {(TestRig.When(clock) is { } t ? t.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) : "today's date and time")}{(speed == 1 ? "" : FormattableString.Invariant($", {speed} times as fast"))}");

        SlotStateSnapshot? state = null;
        if (rig.State is { } st)
        {
            if (st.Snapshot != null)
            {
                state = SlotStateStore.For(_processor).Get(n, st.Snapshot);
                if (state == null) problems.Add($"Slot {n} has no state snapshot “{st.Snapshot}”.");
            }
            else state = new SlotStateSnapshot("rig", n, DateTimeOffset.Now, null, null, null, st.Inputs ?? [], st.Signals ?? [], st.Files ?? [], [], []);
            if (state != null && (st.Snapshot != null || st.Files != null))
                changes.Add(state.Files.Count == 0 ? "Empty NVRAM and User folders" : $"{Count(state.Files.Count, "file", "files")} in NVRAM and User, and nothing else there");
            if (state != null && state.Inputs.Count + state.Signals.Count > 0)
            {
                changes.Add($"Sets {Count(state.Inputs.Count, "panel input", "panel inputs")} and {Count(state.Signals.Count, "signal", "signals")} once the program runs");
                if (!start) problems.Add("The rig sets inputs or signals but doesn't start the program.");
            }
            if (state is { SkippedFiles.Count: > 0 }) warnings.Add($"The state snapshot lacks {Names(state.SkippedFiles)}.");
        }
        if (rig.Faults is { } faults)
        {
            var now = slot.Io.Simulators.All.SelectMany(h => h.Faults.Active.Select(f => $"{h.Def.Name} {f.Describe()}")).ToList();
            if (faults.Count + now.Count > 0) changes.Add(Section("fault", "faults", now, faults.Select(f => $"{f.Simulator} {SimFaultSet.Validate(f.ToFault()).Describe()}").ToList()));
            foreach (var f in faults) if (Sim(f.Simulator) == null) problems.Add($"There's a fault for the simulator “{f.Simulator}”, which isn't there.");
        }
        if (rig.Watches is { } watches)
        {
            slot.Monitor.WatchStatus();
            changes.Add(Section("signal watch", "signal watches", slot.Monitor.Watches.Definitions.Select(w => w.Name ?? w.Expression).ToList(), watches.Select(w => w.Name ?? w.Expression).ToList()));
        }
        if (rig.DeviceWatches is { } devices)
            changes.Add(Section("watched device", "watched devices", slot.Io.DeviceWatches.All.Select(w => w.Watch.Name).ToList(), devices.Select(d => d.Name.Length > 0 ? d.Name : d.Target).ToList()));

        if (slot.Devices.Count(d => d.Online) is > 0 and var online) warnings.Add($"{Count(online, "panel or other device is", "panels or other devices are")} connected to this slot now. The program stops for them and starts again.");
        if (slot.Touches.Last is { } touch && slot.Touches.IdleFor < TimeSpan.FromMinutes(10)) warnings.Add($"Someone touched a panel of this room at {touch.Time:HH:mm}.");
        if (slot.ActiveRecorder != null) warnings.Add("A recording is running in this slot.");
        if (start && (program != null || programPath != null)) warnings.Add(RealDevices);
        return new Prepared(rig, new RigPlan(n, rig.Name, changes, problems, warnings), program, panels, state);
    }

    // ------------------------------------------------------------------ setting up

    /// <summary>
    /// Sets the rig up: copies what is there, puts the rig's parts in place and starts the program. If any of it fails the slot is put back and a
    /// <see cref="RigException"/> says why. What only doesn't fit, such as an input for a panel the program doesn't have, is a warning in the result.
    /// </summary>
    public RigUp Build(int slot, TestRig rig, RigBuildOptions? options = null)
    {
        var o = options ?? new();
        rig = rig.Checked();
        var p = Prepare(slot, rig, o);
        if (!p.Plan.CanBuild) throw new RigException(p.Plan.Problems.ToArray());
        List<string> warnings = [];
        var saved = _processor.WithSlotLocked(slot, s =>
        {
            var before = Read(slot);
            if (before != null && !o.Replace) throw new RigException($"The rig “{before.Name}” is up in slot {slot}. Take it down first, or replace it.");
            _hooks.Changing?.Invoke(slot);
            var replaces = before != null;
            before ??= Save(s);
            try
            {
                if (replaces) { s.Unload(); PutFilesBack(s, before, []); }
                before = before with
                {
                    Name = rig.Name, Description = rig.Description, Since = DateTimeOffset.Now, Who = o.Who, Boot = _live.Boot, Changes = p.Plan.Changes.Where(c => !c.StartsWith("Takes down", StringComparison.Ordinal)).ToList(), Warnings = []
                };
                Write(slot, before);
                before = Apply(s, p, before);
                Write(slot, before);
                return before;
            }
            catch (Exception e)
            {
                var why = e is RigException r ? r.Message : Readiness.Explain(e);
                string after;
                try
                {
                    var w = PutBack(s, before);
                    after = "The slot was put back as it was." + (w.Count == 0 ? "" : " " + string.Join(" ", w));
                }
                catch (Exception x) when (x is RigException or IOException or UnauthorizedAccessException) { after = $"The slot couldn't be put back: {x.Message} Take the rig down to try again."; }
                s.Log("Error", $"The test rig “{rig.Name}” couldn't be set up: {why} {after}");
                throw new RigException($"The rig couldn't be set up: {why}", after);
            }
        });

        var now = _processor.Slot(slot);
        if (rig.IpTable is { } ips && now.State == SlotState.Running)
        {
            var missing = ips.Where(e => now.FindDevice(Convert.ToUInt32(e.IpId, 16)) == null).Select(e => e.IpId).ToList();
            if (missing.Count > 0) warnings.Add($"The program has no IP ID {string.Join(", ", missing)}.");
            foreach (var e in ips.Where(e => e.AnswersAt != null))
                if (Convert.ToUInt32(e.AnswersAt, 16) is var at && now.FindDevice(at) != null && !now.Io.Remap.IsRemapped(at)) warnings.Add($"The program has an IP ID {e.AnswersAt} of its own; panels that connect there reach {e.IpId} instead.");
        }
        if (now.State == SlotState.Running) ConnectPanels(now, rig, warnings);
        if (p.State is { } st && (st.Inputs.Count + st.Signals.Count > 0 || rig.State?.Inputs != null))
        {
            var report = new StateRestoreReport();
            SlotStateStore.Settle(now, o.SettleMs);
            SlotStateStore.RestoreInputs(now, st, report);
            SlotStateStore.Settle(now, o.SettleMs);
            SlotStateStore.RestoreSignals(now, st, report);
            SlotStateStore.Settle(now, 0);
            if (report.InputsMissingDevice.Count > 0) warnings.Add($"There are inputs for IP ID {string.Join(", ", report.InputsMissingDevice)}, which the program doesn't have.");
            if (report.SignalsRefused.Count > 0) warnings.Add($"{report.SignalsRefused.Count} signals couldn't be set, such as {report.SignalsRefused[0]}.");
        }
        if (now.State == SlotState.Error) warnings.Add("The program stopped with an error just after it started.");
        if (warnings.Count > 0) try { Write(slot, saved with { Warnings = warnings }); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        now.Log("Notice", $"The test rig “{rig.Name}” is up.{(warnings.Count == 0 ? "" : " " + string.Join(" ", warnings))}");
        return new RigUp(slot, saved.Name, saved.Description, saved.Since, saved.Who, saved.Changes, warnings, saved.Program, false);
    }

    /// <summary>Unloads the program and copies everything a rig may change. If that fails the program is loaded again and nothing has changed.</summary>
    private Saved Save(ProgramSlot s)
    {
        var n = s.Number;
        s.Monitor.WatchStatus(); // reads the saved ones if nobody has yet
        var saved = new Saved
        {
            Program = s.Runtime?.ProgramName, ProgramPath = s.ProgramPath, Running = s.State == SlotState.Running, Memory = s.Settings.Program, RoomId = s.RoomId, Boot = _live.Boot,
            Watches = s.Monitor.Watches.Definitions.ToList(), ClockSpeed = s.Clock.Scale, ClockOffsetMs = s.Clock.IsPlain ? 0 : (s.Clock.Now - DateTime.Now).TotalMilliseconds,
            Simulators = s.Io.Simulators.All.Select(h => new StateSimulator(h.Def.Id, h.Def.Name, h.Engine.State.ToDictionary(k => k.Key, k => k.Value))).ToList(),
            Faults = s.Io.Simulators.All.SelectMany(h => h.Faults.Active.Select(f => new SavedFault(h.Def.Id, f))).ToList()
        };
        s.Unload(); // first, so what the program writes as it stops is in the copy
        try
        {
            if (Directory.Exists(Folder(n))) Directory.Delete(Folder(n), true); // left over from one that never got this far
            var copy = _copies.Take(n, saved.Program, saved.ProgramPath == null ? null : Path.GetFileName(saved.ProgramPath), "before a test rig");
            if (copy?.Skipped is { Length: > 0 } skipped) throw new IOException($"these files couldn't be copied: {string.Join("; ", skipped.Take(3))}");
            Directory.CreateDirectory(Folder(n));
            if (File.Exists(RuntimeStore(s))) File.Copy(RuntimeStore(s), Path.Combine(Folder(n), "nvram.json"), true);
            saved = saved with { Snapshot = copy?.Id };
            Write(n, saved);
            return saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var again = "";
            try { Discard(n); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            try { if (saved.ProgramPath != null) _processor.LoadProgram(n, saved.ProgramPath, saved.Running); }
            catch (Exception x) { again = $" The program didn't start again: {Readiness.Explain(x)}"; }
            _hooks.PutBack?.Invoke(n, saved.Memory);
            throw new RigException($"Couldn't copy what is in slot {n}, so nothing was changed: {e.Message}{again}");
        }
    }

    private Saved Apply(ProgramSlot s, Prepared p, Saved before)
    {
        var (n, rig) = (s.Number, p.Rig);
        var path = before.ProgramPath;
        var start = rig.Program?.Start ?? true;
        if (p.Program is { } files)
        {
            var dir = Uploads(n);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            foreach (var (name, data) in files) File.WriteAllBytes(Path.Combine(dir, Path.GetFileName(name)), data);
            path = Path.Combine(dir, Path.GetFileName(files[0].Name));
            s.RememberProgram(new ProgramMemory { Source = ProgramMemory.Upload, File = Path.GetFileName(path), Running = start });
            before = before with { RigFiles = ProgramVersions.HashOfFolder(dir) };
        }
        else s.RememberRunning(start);

        if (p.State is { } state && (rig.State!.Snapshot != null || rig.State.Files != null))
        {
            Directory.CreateDirectory(s.Directory);
            SlotFiles.EnsureRoots(s.Directory);
            var report = new StateRestoreReport();
            SlotStateStore.RestoreFiles(s, state, includeRuntimeStore: true, report);
            if (report.FilesFailed.Count > 0) throw new RigException($"The NVRAM and User files couldn't be put in place: {string.Join("; ", report.FilesFailed.Take(3))}.");
        }
        if (rig.Panels is { } panels) before = InstallPanels(n, panels, p.Panels, before);

        if (rig.Simulators is { } sims)
        {
            foreach (var h in s.Io.Simulators.All) s.Io.Simulators.Remove(h.Def.Id);
            foreach (var d in sims)
                if (s.Io.Simulators.Add(d.Clone()) is { Error: { } error } h) throw new RigException($"The simulator {h.Def.Name} doesn't work: {error}");
        }
        if (rig.Redirects is { } redirects)
        {
            foreach (var r in s.Io.Redirects.List) s.Io.Redirects.Remove(r.Id);
            foreach (var r in redirects) s.Io.Redirects.Add(new RedirectEntry { From = r.From, To = r.To, Proto = r.Proto, Enabled = r.Enabled, Note = r.Note });
        }
        if (rig.IpTable is { } ips)
        {
            s.Io.Remap.Clear();
            foreach (var e in ips.Where(e => e.AnswersAt != null)) s.Io.Remap.Set(Convert.ToUInt32(e.IpId, 16), Convert.ToUInt32(e.AnswersAt, 16));
        }
        if (rig.DeviceWatches is { } devices)
        {
            foreach (var w in s.Io.DeviceWatches.All) s.Io.DeviceWatches.Remove(w.Watch.Id);
            foreach (var d in devices) s.Io.DeviceWatches.Add(d);
        }
        if (rig.Watches is { } watches) s.Monitor.SetWatches(watches.Select(w => new WatchDef("", w.Expression, w.PauseStep, w.Enabled, w.Name)));
        if (rig.RoomId is { } room) s.SetRoomId(room);
        if (rig.Clock is { } clock) SetClock(s, clock.Speed ?? 1, TestRig.When(clock));
        if (rig.Faults is { } faults)
        {
            foreach (var h in s.Io.Simulators.All) h.Faults.Clear();
            foreach (var f in faults) (s.Io.Simulators.Find(f.Simulator) ?? throw new RigException($"There's no simulator “{f.Simulator}”.")).Faults.Inject(f.ToFault(), f.DurationMs);
        }
        if (path != null)
        {
            _processor.LoadProgram(n, path, start);
            if (start && s.State != SlotState.Running) throw new RigException($"The program didn't start{(s.LastError is { } e ? ": " + e.Split('\n')[0].Trim() : "")}.");
        }
        return before;
    }

    private static void SetClock(ProgramSlot s, double speed, DateTime? when)
    {
        s.Clock.Reset();
        if (when is { } t) s.Clock.SetDateTime(t);
        if (speed != 1) s.Clock.SetScale(speed);
    }

    private Saved InstallPanels(int n, List<RigPanel> panels, IReadOnlyDictionary<string, (string Name, byte[] Data)> files, Saved before)
    {
        var copy = Path.Combine(Folder(n), "panels");
        if (!before.PanelsSaved)
        {
            if (Directory.Exists(copy)) Directory.Delete(copy, true);
            if (Directory.Exists(PanelsOf(n))) CopyFolder(PanelsOf(n), copy);
            Write(n, before = before with { PanelsSaved = true });
        }
        var (sg, ch5) = (new SmartGraphicsStore(_processor.DataDirectory), new Ch5Panels(_processor.DataDirectory));
        foreach (var x in PanelUi.ForSlot(_processor, n))
            if (panels.FirstOrDefault(p => p.IpId == $"{x.IpId:X2}") is not { File: null }) { sg.Remove(n, x.IpId); ch5.Remove(n, x.IpId); }
        foreach (var (ipId, (name, data)) in files)
        {
            var ip = Convert.ToUInt32(ipId, 16);
            try
            {
                using var ms = new MemoryStream(data, writable: false);
                if (Path.GetExtension(name).ToLowerInvariant() is ".ch5z" or ".zip") ch5.Install(n, ip, ms, Path.GetFileNameWithoutExtension(name));
                else sg.Install(n, ip, ms, name);
            }
            catch (Exception e) when (e is Ch5Exception or InvalidDataException or ArgumentException or JsonException) { throw new RigException($"The panel project {name} can't be loaded: {e.Message}"); }
        }
        return before;
    }

    private void ConnectPanels(ProgramSlot s, TestRig rig, List<string> warnings)
    {
        var up = new List<(JoinDevice, DeviceConnection)>();
        foreach (var p in rig.Panels?.Where(p => p.Online) ?? [])
        {
            if (s.FindPanelDevice(Convert.ToUInt32(p.IpId, 16)) is not { } d) { warnings.Add($"The program has no panel at IP ID {p.IpId} to connect."); continue; }
            var c = new DeviceConnection("Test rig") { ClientKind = "Virtual panel" };
            d.AttachConnection(c);
            up.Add((d, c));
        }
        if (up.Count > 0) _live.Panels[s.Number] = up;
    }

    private void DisconnectPanels(int slot)
    {
        if (_live.Panels.TryRemove(slot, out var up)) foreach (var (d, c) in up) d.DetachConnection(c);
    }

    // ------------------------------------------------------------------ taking down

    /// <summary>
    /// Takes the rig down: the slot gets back what was there before, and the program that ran starts again. Null when no rig is up. If the files can't be put back a
    /// <see cref="RigException"/> says why and the copy is kept, to try again.
    /// </summary>
    /// <param name="keepOther">Called with the slot locked when another program was loaded since the rig was set up, which would be lost: save it.</param>
    public RigTakenDown? TakeDown(int slot, Action<ProgramSlot>? keepOther = null) => _processor.WithSlotLocked(slot, s =>
    {
        if (Read(slot) is not { } before) return null;
        if (keepOther != null && s.Runtime != null && ProgramVersions.HashOfFolder(Uploads(slot)) is { } now && now != before.RigFiles && now != OriginalFiles(slot, before)) keepOther(s);
        _hooks.Changing?.Invoke(slot);
        List<string> warnings;
        try { warnings = PutBack(s, before); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new RigException($"Couldn't put back what was in slot {slot}: {e.Message}", "The copy of it is kept: try again."); }
        s.Log("Notice", $"The test rig “{before.Name}” was taken down.{(warnings.Count == 0 ? "" : " " + string.Join(" ", warnings))}");
        return new RigTakenDown(slot, before.Name, s.Runtime?.ProgramName, warnings);
    });

    private string? OriginalFiles(int slot, Saved before) =>
        _copies.PathOf(slot, before.Snapshot) is { } dir && Directory.Exists(Path.Combine(dir, "program")) ? ProgramVersions.HashOfFolder(Path.Combine(dir, "program")) : null;

    /// <summary>Keeps the slot as it is now and forgets what was there before. False when no rig is up.</summary>
    public bool Forget(int slot) => _processor.WithSlotLocked(slot, _ =>
    {
        if (!File.Exists(SavedFile(slot))) return false;
        Discard(slot);
        return true;
    });

    // before.json goes first: without it the folder is only left-overs.
    private void Discard(int slot)
    {
        File.Delete(SavedFile(slot));
        if (Directory.Exists(Folder(slot))) Directory.Delete(Folder(slot), true);
    }

    private List<string> PutBack(ProgramSlot s, Saved before)
    {
        var n = s.Number;
        var warnings = new List<string>();
        DisconnectPanels(n);
        s.Unload();
        PutFilesBack(s, before, warnings);
        s.RememberProgram(before.Memory);
        if (before.ProgramPath is { } path)
        {
            if (!File.Exists(path)) warnings.Add($"The program {Path.GetFileName(path)} isn't there any more, so the slot is empty.");
            else
                try { _processor.LoadProgram(n, path, before.Running); }
                catch (Exception e) { warnings.Add($"The program that was there before didn't start: {Readiness.Explain(e)}"); }
        }
        try { Discard(n); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { warnings.Add($"The copy in {Folder(n)} couldn't be deleted: {e.Message}"); }
        _hooks.PutBack?.Invoke(n, before.Memory);
        return warnings;
    }

    /// <summary>Everything but the program: with nothing loaded, the slot is as it was. The copy stays, so this can be done again.</summary>
    private void PutFilesBack(ProgramSlot s, Saved before, List<string> warnings)
    {
        var n = s.Number;
        DisconnectPanels(n);
        if (before.Snapshot != null) { if (_copies.Restore(n, before.Snapshot) == null) throw new IOException("the copy of its files is gone"); }
        else
            foreach (var dir in new[] { Uploads(n), Path.Combine(s.Directory, "nvram"), Path.Combine(s.Directory, "user"), s.Io.Folder })
                if (Directory.Exists(dir)) { Directory.Delete(dir, true); Directory.CreateDirectory(dir); }
        var store = Path.Combine(Folder(n), "nvram.json");
        if (File.Exists(store)) File.Copy(store, RuntimeStore(s), true); else File.Delete(RuntimeStore(s));
        if (before.PanelsSaved)
        {
            if (Directory.Exists(PanelsOf(n))) Directory.Delete(PanelsOf(n), true);
            if (Directory.Exists(Path.Combine(Folder(n), "panels"))) CopyFolder(Path.Combine(Folder(n), "panels"), PanelsOf(n));
        }
        s.Io.Reload();
        _hooks.FilesPutBack?.Invoke(n);
        foreach (var h in s.Io.Simulators.All.Where(h => h.Error != null)) warnings.Add($"The simulator {h.Def.Name} doesn't work: {h.Error}");
        try
        {
            s.Monitor.SetWatches(before.Watches);
            s.SetRoomId(before.RoomId);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { warnings.Add(e.Message); }

        // What is only in memory: after a restart of OpenVP it would have been gone anyway.
        s.Clock.Reset();
        if (before.Boot != _live.Boot) return;
        SlotStateStore.RestoreSimulators(s, new SlotStateSnapshot("rig", n, default, null, null, null, [], [], [], before.Simulators, []), new StateRestoreReport());
        foreach (var f in before.Faults)
        {
            var left = f.Fault.Until is { } until ? (int?)Math.Ceiling((until - DateTimeOffset.Now).TotalMilliseconds) : null;
            if (left is null or > 0) s.Io.Simulators.Find(f.Simulator)?.Faults.Inject(f.Fault, left);
        }
        if (before.ClockSpeed != 1 || Math.Abs(before.ClockOffsetMs) > 1) SetClock(s, before.ClockSpeed, DateTime.Now.AddMilliseconds(before.ClockOffsetMs));
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.EnumerateFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.EnumerateDirectories(from)) CopyFolder(d, Path.Combine(to, Path.GetFileName(d)));
    }

    // ------------------------------------------------------------------ writing one down

    /// <summary>The slot as it is now, as a rig that sets it up again. Changes nothing.</summary>
    /// <param name="withState">Also what the program remembers and what its panels last sent: the NVRAM and User files, the inputs and the simulators' values. Files can hold passwords.</param>
    public RigExport Export(int n, string? name = null, bool withState = false)
    {
        var s = _processor.Slot(n);
        var notes = new List<string>();
        RigProgram? program = null;
        if (s.ProgramPath is { } path)
        {
            var label = s.Runtime?.ProgramName ?? Path.GetFileName(path);
            var hash = Path.GetDirectoryName(Path.GetFullPath(path)) == Path.GetFullPath(Uploads(n)) ? ProgramVersions.HashOfFolder(Uploads(n)) : null;
            var kept = hash == null ? null : _processor.Slots.Select(x => _versions.Get(x.Number, hash[..12])).FirstOrDefault(v => v?.Hash == hash);
            program = kept != null ? new RigProgram { Version = kept.Id, Name = label } : new RigProgram { File = Path.GetFileName(path), Name = label };
            notes.Add(kept != null
                ? $"The program is named by its version {kept.Id}, which only this OpenVP has. For another one, write \"file\": \"{Path.GetFileName(path)}\" instead and keep that file with the rig."
                : $"Keep the program file {Path.GetFileName(path)} with the rig.");
        }

        var sims = s.Io.Simulators.All;
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // id -> a name no other simulator has
        foreach (var h in sims)
        {
            var (unique, i) = (h.Def.Name, 2);
            while (names.Values.Contains(unique, StringComparer.OrdinalIgnoreCase)) unique = $"{h.Def.Name} {i++}";
            names[h.Def.Id] = unique;
        }
        var simulators = sims.Select(h =>
        {
            var d = h.Def.Clone();
            (d.Id, d.Name) = ("", names[h.Def.Id]);
            if (withState) d.State = new(h.Engine.State);
            return d;
        }).ToList();
        var redirects = s.Io.Redirects.List.Select(r =>
        {
            if (r.To.StartsWith("sim:", StringComparison.OrdinalIgnoreCase) && s.Io.Simulators.Find(r.To[4..].Trim()) is { } h) r.To = "sim:" + names[h.Def.Id];
            r.Id = "";
            return r;
        }).ToList();
        foreach (var r in redirects.Where(r => r.Enabled && r.To.StartsWith("sim:", StringComparison.OrdinalIgnoreCase) && !names.Values.Contains(r.To[4..].Trim(), StringComparer.OrdinalIgnoreCase)))
        {
            r.Enabled = false;
            notes.Add($"The redirect of {r.From} goes to a simulator that isn't there, so it is switched off in the rig.");
        }
        var panels = PanelUi.ForSlot(_processor, n).Select(p => new RigPanel { IpId = $"{p.IpId:X2}", Name = p.Name }).ToList();
        if (panels.Count > 0) notes.Add("Panel projects aren't in the file: the rig uses the ones that are loaded. For another OpenVP, give each panel its \"file\".");

        RigState? state = null;
        if (withState)
        {
            // Not through SlotStateStore.Take: that would leave a snapshot behind.
            var (files, skipped) = SlotStateStore.ReadFiles(s.Directory);
            var inputs = s.Devices.OrderBy(d => d.IpId).SelectMany(d => d.InputSnapshot().Where(k => !SigValue.AreEqual(k.Value, SigValue.Default(k.Key.Kind)))
                .OrderBy(k => k.Key.SmartObject).ThenBy(k => k.Key.Kind).ThenBy(k => k.Key.Join)
                .Select(k => new StateInput($"{d.IpId:X2}", k.Key.SmartObject, JoinKey.KindLetter(k.Key.Kind).ToString(), k.Key.Join, SlotStateStore.Text(k.Value)))).ToList();
            state = new RigState { Files = files, Inputs = inputs.Count == 0 ? null : inputs };
            if (skipped.Count > 0) notes.Add($"Left out: {string.Join("; ", skipped.Take(5))}.");
            if (files.Count > 0) notes.Add("The NVRAM and User files are in it as they are. They can hold passwords: look before you share the file.");
            notes.Add("What a program keeps only in memory, such as a toggle's state, isn't in a rig.");
        }
        s.Monitor.WatchStatus();
        var title = string.IsNullOrWhiteSpace(name) ? $"{s.Name ?? s.Runtime?.ProgramName ?? $"Slot {n}"} rig" : name.Trim();
        var rig = new TestRig
        {
            Format = TestRig.CurrentFormat, Name = title.Length > TestRig.MaxNameLength ? title[..TestRig.MaxNameLength] : title, Program = program,
            RoomId = string.Equals(s.RoomId, s.DefaultRoomId, StringComparison.OrdinalIgnoreCase) ? null : s.RoomId,
            IpTable = s.Devices.OrderBy(d => d.IpId).Select(d => new RigIpEntry
            {
                IpId = $"{d.IpId:X2}", AnswersAt = s.Io.Remap.IsRemapped(d.IpId) ? $"{s.Io.Remap.PublicOf(d.IpId):X2}" : null, Type = d.Type, Description = string.IsNullOrEmpty(d.Description) ? null : d.Description
            }).ToList(),
            Panels = panels, Simulators = simulators, Redirects = redirects, State = state,
            Clock = s.Clock.Scale == 1 && Math.Abs((s.Clock.Now - DateTime.Now).TotalSeconds) < 1 ? new RigClock { Speed = 1 } : new RigClock { Speed = s.Clock.Scale, DateTime = s.Clock.Now.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) },
            Faults = sims.SelectMany(h => h.Faults.Active.Select(f => new RigFault
            {
                Simulator = names[h.Def.Id], Kind = f.Kind, DelayMs = f.DelayMs, JitterMs = f.JitterMs, Percent = f.Percent, Seed = f.Seed, Mode = f.Mode is { Length: > 0 } ? f.Mode : null, Text = f.Text is { Length: > 0 } ? f.Text : null,
                DurationMs = f.Until is { } u ? Math.Max(1, (int)(u - DateTimeOffset.Now).TotalMilliseconds) : null
            })).ToList(),
            Watches = s.Monitor.Watches.Definitions.Select(w => new RigWatch { Expression = w.Expression, Name = w.Name, PauseStep = w.PauseStep, Enabled = w.Enabled }).ToList(),
            DeviceWatches = s.Io.DeviceWatches.All.Select(w => w.Watch with { Id = "" }).ToList()
        };
        return new RigExport(rig, notes);
    }
}
