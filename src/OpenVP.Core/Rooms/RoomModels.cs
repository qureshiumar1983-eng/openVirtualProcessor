using System.Text.Json;
using OpenVP.Core.Security;

namespace OpenVP.Core.Rooms;

/// <summary>Someone else saved the model since the caller read it.</summary>
public sealed class RoomModelConflictException(string message) : Exception(message);

/// <summary>
/// The room models of a processor's slots, each kept in <c>devices/room.json</c> in the slot's folder, so it travels with the slot's snapshots,
/// exports and Git sync. Reads the live state, plans actions, proposes models and checks a model again when its slot gets another program.
/// A slot without confirmed or suggested feedback isn't traced and pays nothing. Safe to use from several threads.
/// </summary>
public sealed class RoomModels : IDisposable
{
    public const int MaxFileBytes = 2 * 1024 * 1024;

    private sealed class Entry(ProgramSlot slot)
    {
        public readonly ProgramSlot Slot = slot;
        public readonly object Gate = new();
        public readonly RoomSignalMemory Memory = new(slot);
        public RoomModel? Model;
        public string? Error;
        public (DateTime Time, long Length)? Stamp;
        public Timer? Recheck;
        public volatile RoomCheck? LastCheck;
        public int Seen;
    }

    private static readonly IReadOnlySet<string> None = new HashSet<string>();
    private readonly Entry[] _slots;
    private readonly Func<DateTimeOffset> _now;
    private readonly HumanMarks _marks;
    private readonly TimeSpan _settle;
    private volatile bool _disposed;

    /// <param name="settle">How long a program may run before its model is checked against it (a SIMPL# program makes its devices as it starts). Default 3 s.</param>
    public RoomModels(Processor processor, TimeSpan? settle = null, Func<DateTimeOffset>? now = null)
    {
        Processor = processor;
        _settle = settle ?? TimeSpan.FromSeconds(3);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _marks = HumanMarks.Open(processor.DataDirectory);
        _slots = processor.Slots.Select(s => new Entry(s)).ToArray();
        foreach (var e in _slots)
        {
            lock (e.Gate) Refresh(e);
            e.Slot.StateChanged += OnState;
        }
    }

    public Processor Processor { get; }

    /// <summary>A slot's model was found not to fit its newly started program. Raised on a pool thread.</summary>
    public event Action<RoomCheck>? Drifted;

    /// <summary>The temporary workaround a slot is running with, or null (<see cref="Workarounds.WorkaroundService.Around"/>).</summary>
    public Func<int, RoomAround?>? Around { get; set; }

    private Entry For(int slot) => _slots[Processor.Slot(slot).Number - 1];
    private static string FileOf(Entry e) => Path.Combine(e.Slot.Io.Folder, "room.json");

    // ---------------------------------------------------------------- reading

    /// <summary>The slot's model, or null when it has none.</summary>
    public RoomModel? Get(int slot) { var e = For(slot); lock (e.Gate) { Refresh(e); return e.Model; } }

    /// <summary>Why the slot's model file couldn't be read, or null. Saving a new model keeps the unreadable file as <c>room.json.bad</c>.</summary>
    public string? LoadError(int slot) { var e = For(slot); lock (e.Gate) { Refresh(e); return e.Error; } }

    /// <summary>What the room is doing now. A slot with no model gives an empty state that says so.</summary>
    public RoomState State(int slot, bool includeUnconfirmed = false)
    {
        var e = For(slot);
        var model = Get(slot) ?? new RoomModel();
        var state = RoomStateReader.Read(e.Slot, model, RoomSignals.Read(e.Slot, e.Memory, RoomStateReader.SignalNames(model)), includeUnconfirmed);
        return Around?.Invoke(slot) is { } a ? state with { Text = state.Text + "\n" + a.Text, Workaround = a.Text, HiddenSources = a.HiddenSources } : state;
    }

    /// <summary>What can be asked for now: without the sources a temporary workaround leaves out.</summary>
    public IReadOnlyList<RoomAction> Actions(int slot)
    {
        if (Get(slot) is not { } m) return [];
        var all = RoomActions.Available(m);
        return Around?.Invoke(slot) is not { HiddenSources: { Count: > 0 } hidden } ? all
            : all.Select(a => a.Action != "select" ? a : a with { Values = a.Values.Where(v => !Hides(hidden, v)).ToList() }).Where(a => a.Action != "select" || a.Values.Count > 0).ToList();
    }

    private static bool Hides(IReadOnlyList<string> hidden, string? name)
    {
        static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return name != null && Key(name) is { Length: > 0 } k && hidden.Any(h => Key(h) == k);
    }

    /// <summary>The room's confirmed "in use" feedback says somebody is there. False when it says nobody is, when it can't be read and when the model has none.</summary>
    public bool InUse(int slot) => Get(slot) is { } m && m.RoleList.Any(r => r.Meaning == RoomMeaning.Occupied && r.Origin.Confirmed)
        && State(slot).Room.Any(i => i is { Meaning: RoomMeaning.Occupied, Known: true, Value: "occupied" });

    /// <summary>The exact signal changes a request comes down to; nothing is carried out.</summary>
    /// <param name="evenIfHidden">Also a source a temporary workaround leaves out: for putting back what was selected before it.</param>
    public RoomPlan Plan(int slot, RoomActionRequest request, bool evenIfHidden = false)
    {
        var e = For(slot);
        var model = Get(slot) ?? new RoomModel();
        var names = RoomStateReader.SignalNames(model);
        foreach (var r in model.AllRoles().Where(r => r.Role.IsCommand))
            foreach (var c in r.Role.Controls()) names.Add(RoomSignals.NameOf(c, true));
        var plan = RoomActions.Plan(e.Slot, model, RoomSignals.Read(e.Slot, e.Memory, names), request);
        if (!evenIfHidden && plan.Ok && plan.Ref is { } on && (on.EndsWith("/source-command", StringComparison.Ordinal) || on.EndsWith("/input-command", StringComparison.Ordinal))
            && Around?.Invoke(slot) is { } a && Hides(a.HiddenSources, request.Value))
            return plan with { Ok = false, Steps = [], Text = $"{request.Value!.Trim()} isn't available now. {a.Text}" };
        return plan;
    }

    /// <summary>Compare the model with the loaded program. Null when the slot has no model.</summary>
    public RoomCheck? Check(int slot)
    {
        var e = For(slot);
        return Get(slot) is { } m ? e.LastCheck = RoomModelCheck.Run(e.Slot, m, RoomSignals.Read(e.Slot, e.Memory)) : null;
    }

    /// <summary>The result of the latest check (made after the program started, or by <see cref="Check"/>), or null.</summary>
    public RoomCheck? LastCheck(int slot) => For(slot).LastCheck;

    /// <summary>A model suggested from the loaded program. Nothing is saved, and nothing in it is confirmed.</summary>
    public RoomModel Propose(int slot) => RoomModelProposer.Propose(For(slot).Slot);

    // ---------------------------------------------------------------- changing

    /// <summary>
    /// Save a model. Items that are new or changed become unconfirmed whatever the caller says: only <see cref="Confirm"/> confirms.
    /// Throws <see cref="ArgumentException"/> for a bad model and <see cref="RoomModelConflictException"/> when <paramref name="expectedRevision"/> is out of date.
    /// </summary>
    public RoomModel Save(int slot, RoomModel model, long? expectedRevision = null) => Change(slot, expectedRevision, old => KeepConfirmations(old, model.Validated()), None);

    /// <summary>
    /// A person says these are right. <paramref name="refs"/>: roles (<c>display-1/power-command</c>, <c>room/source-feedback</c>), or a device id for the device with
    /// all its roles; confirming a role confirms its device too. Callers must only pass this on from a person, never from an assistant.
    /// </summary>
    public RoomModel Confirm(int slot, IEnumerable<string> refs, string by, long? expectedRevision = null)
    {
        if (string.IsNullOrWhiteSpace(by)) throw new ArgumentException("Say who confirms it.");
        return SetConfirmed(slot, refs, o => o with { Confirmed = true, ConfirmedBy = by.Trim(), ConfirmedAt = _now(), Evidence = o.Evidence?.Where(e => e != HumanMarks.Look).ToList() is { Count: > 0 } why ? why : null }, true, expectedRevision);
    }

    /// <summary>Make roles or whole devices suggestions again.</summary>
    public RoomModel Unconfirm(int slot, IEnumerable<string> refs, long? expectedRevision = null) =>
        SetConfirmed(slot, refs, o => o with { Confirmed = false, ConfirmedBy = null, ConfirmedAt = null }, false, expectedRevision);

    /// <summary>Add what <see cref="Propose"/> suggests to the saved model, as unconfirmed items. What the model already says is left alone.</summary>
    public RoomModel AddProposal(int slot)
    {
        var p = Propose(slot);
        return Change(slot, null, old => old == null ? p : Merge(old, p), None);
    }

    /// <summary>
    /// Another unit of a device is in the room: change its maker and model only. The device stays confirmed when <paramref name="by"/>, a person, says so and it was
    /// before; null makes it a suggestion again, as every other change does. What its signals mean isn't touched. Null when the slot has no such device.
    /// </summary>
    public RoomModel? Relabel(int slot, string deviceId, string? maker, string? model, string? by)
    {
        if (Get(slot)?.DeviceList.Any(d => d.Id == deviceId) != true) return null;
        return Change(slot, null, old => (old ?? throw new ArgumentException("This slot has no room model.")) with
        {
            Devices = old.DeviceList.Select(d => d.Id != deviceId ? d : d with
            {
                Maker = maker, Model = model,
                Origin = !d.Origin.Confirmed ? d.Origin : by == null ? d.Origin with { Confirmed = false, ConfirmedBy = null, ConfirmedAt = null } : d.Origin with { ConfirmedBy = by, ConfirmedAt = _now() }
            }).ToList()
        }, None);
    }

    /// <summary>Remove the slot's model. Returns false if it had none.</summary>
    public bool Delete(int slot)
    {
        var e = For(slot);
        lock (e.Gate)
        {
            var f = FileOf(e);
            if (!File.Exists(f)) return false;
            File.Delete(f);
            Refresh(e);
            e.LastCheck = null;
            return true;
        }
    }

    private RoomModel SetConfirmed(int slot, IEnumerable<string> refs, Func<RoomOrigin, RoomOrigin> set, bool confirm, long? expected)
    {
        var want = refs.Select(r => (r ?? "").Trim()).Where(r => r.Length > 0).ToHashSet(StringComparer.Ordinal);
        if (want.Count == 0) throw new ArgumentException("Say which items.");
        return Change(slot, expected, old =>
        {
            if (old == null) throw new ArgumentException("This slot has no room model.");
            var known = old.AllRoles().Select(r => r.Ref).Concat(old.DeviceList.Select(d => d.Id)).ToHashSet(StringComparer.Ordinal);
            if (want.FirstOrDefault(r => !known.Contains(r)) is { } bad) throw new ArgumentException($"The room model has no item \"{bad}\".");
            return old with
            {
                Roles = old.RoleList.Select(r => want.Contains($"{RoomModel.RoomOwner}/{r.Id}") ? r with { Origin = set(r.Origin) } : r).ToList(),
                Devices = old.DeviceList.Select(d =>
                {
                    var whole = want.Contains(d.Id);
                    var roles = d.RoleList.Select(r => whole || want.Contains($"{d.Id}/{r.Id}") ? r with { Origin = set(r.Origin) } : r).ToList();
                    var self = whole || (confirm && !d.Origin.Confirmed && d.RoleList.Any(r => want.Contains($"{d.Id}/{r.Id}")));
                    return d with { Roles = roles, Origin = self ? set(d.Origin) : d.Origin };
                }).ToList()
            };
        }, confirm ? want : None);
    }

    /// <param name="settled">Roles and devices a person just confirmed: the signals they use now count as right for the loaded program.</param>
    private RoomModel Change(int slot, long? expected, Func<RoomModel?, RoomModel> change, IReadOnlySet<string> settled)
    {
        var e = For(slot);
        var signals = RoomSignals.Read(e.Slot, e.Memory);
        lock (e.Gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Refresh(e);
            if (expected is { } x && x != (e.Model?.Revision ?? 0)) throw new RoomModelConflictException("Someone else changed the room model meanwhile. Load it again and redo the change.");
            var next = change(e.Model) with { Revision = (e.Model?.Revision ?? 0) + 1 };
            next = (next with { Baseline = Rebase(e.Model?.Baseline, next, signals, settled) }).Validated();
            Write(e, next);
            e.LastCheck = null;
            return next;
        }
    }

    private static RoomBaseline? Rebase(RoomBaseline? old, RoomModel m, RoomSignals signals, IReadOnlySet<string> settled)
    {
        if (signals.Program == null && old == null) return null;
        var kinds = new SortedDictionary<string, SigKind>(StringComparer.Ordinal);
        foreach (var (r, d, role) in m.AllRoles())
        {
            var fresh = settled.Contains(r) || (d != null && settled.Contains(d.Id));
            foreach (var c in role.Controls())
            {
                var name = RoomSignals.NameOf(c, role.IsCommand);
                var now = signals.Find(c, role.IsCommand)?.Kind;
                var was = RoomModelCheck.BaselineKind(old, name);
                // An entry that no longer fits stays until a person confirms the role again, so saving something else doesn't hide it.
                if ((fresh ? now ?? was : was ?? now) is { } k) kinds[name] = k;
            }
        }
        return new RoomBaseline(signals.Program ?? old!.Program, kinds);
    }

    /// <summary>Items that say the same as before keep who confirmed them; the rest are unconfirmed.</summary>
    private static RoomModel KeepConfirmations(RoomModel? old, RoomModel next)
    {
        static string Says(object item) => JsonSerializer.Serialize(item, item.GetType(), RoomModel.Json);
        static RoomRole Role(RoomRole r, IReadOnlyList<RoomRole>? before)
        {
            var same = before?.FirstOrDefault(b => b.Id == r.Id && Says(b with { Origin = new() }) == Says(r with { Origin = new() }));
            return r with { Origin = Keep(r.Origin, same?.Origin) };
        }
        static RoomOrigin Keep(RoomOrigin now, RoomOrigin? was) =>
            was is { Confirmed: true } ? was : now with { Confirmed = false, ConfirmedBy = null, ConfirmedAt = null, Confidence = now.Confidence ?? was?.Confidence, Evidence = now.Evidence ?? was?.Evidence };
        return next with
        {
            Roles = next.RoleList.Select(r => Role(r, old?.RoleList)).ToList(),
            Devices = next.DeviceList.Select(d =>
            {
                var b = old?.DeviceList.FirstOrDefault(x => x.Id == d.Id);
                var same = b != null && Says(b with { Origin = new(), Roles = null }) == Says(d with { Origin = new(), Roles = null });
                return d with { Origin = Keep(d.Origin, same ? b!.Origin : null), Roles = d.RoleList.Select(r => Role(r, b?.RoleList)).ToList() };
            }).ToList()
        };
    }

    private static RoomModel Merge(RoomModel old, RoomModel p)
    {
        static List<RoomRole> Roles(IReadOnlyList<RoomRole> have, IReadOnlyList<RoomRole> more) => [.. have, .. more.Where(m => have.All(h => h.Id != m.Id))];
        var devices = old.DeviceList.ToList();
        foreach (var d in p.DeviceList)
        {
            var i = devices.FindIndex(x => x.Name.Equals(d.Name, StringComparison.OrdinalIgnoreCase)
                || (x.Connection?.IpId is { } ip && ip == d.Connection?.IpId));
            // Adding to a confirmed device leaves it confirmed; its new roles aren't.
            if (i >= 0) devices[i] = devices[i] with { Roles = Roles(devices[i].RoleList, d.RoleList) };
            else if (devices.Count < RoomModel.MaxDevices)
                devices.Add(d with { Id = RoomModel.UniqueId(d.Name, [RoomModel.RoomOwner, .. devices.Select(x => x.Id)]) });
        }
        return old with { Name = old.Name.Length > 0 ? old.Name : p.Name, Type = old.Type.Length > 0 ? old.Type : p.Type, Roles = Roles(old.RoleList, p.RoleList), Devices = devices };
    }

    // ---------------------------------------------------------------- the file

    /// <summary>Read the file if it isn't the one read last (a snapshot restore or a Git pull replaces it). Holds the entry's lock.</summary>
    private void Refresh(Entry e)
    {
        var path = FileOf(e);
        (DateTime, long)? stamp = null;
        try { var f = new FileInfo(path); if (f.Exists) stamp = (f.LastWriteTimeUtc, f.Length); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        if (stamp == e.Stamp) return;
        var before = e.Error;
        e.Stamp = stamp;
        e.Error = null;
        e.Model = null;
        if (stamp is { } s)
        {
            try
            {
                if (s.Item2 > MaxFileBytes) throw new ArgumentException($"it is bigger than {MaxFileBytes / 1024 / 1024} MB");
                // Read as signed: what a person here didn't confirm is a suggestion, whatever the file says.
                var dropped = 0;
                string text;
                try { text = _marks.Check(MarkedFile.RoomModel, e.Slot.Number, File.ReadAllText(path), out dropped); }
                catch (JsonException x) { throw new ArgumentException($"The room model isn't valid JSON: {x.Message}"); }
                e.Model = RoomModel.FromJson(text);
                if (dropped > 0) e.Slot.Log("Warning", $"Room model: {(dropped == 1 ? "1 confirmation" : $"{dropped} confirmations")} came with an import and {(dropped == 1 ? "doesn't" : "don't")} count here. Look at the room model and confirm what is right.");
            }
            catch (Exception x) when (x is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                var error = $"The room model couldn't be read: {x.Message}";
                if (x is not ArgumentException) e.Stamp = (DateTime.MinValue, -1); // the disk, not the content: try again next time
                e.Error = error;
                if (error != before) e.Slot.Log("Warning", error);
            }
        }
        Watch(e);
    }

    private void Write(Entry e, RoomModel model)
    {
        var path = FileOf(e);
        try
        {
            Directory.CreateDirectory(e.Slot.Io.Folder);
            if (e.Error != null && File.Exists(path)) File.Move(path, path + ".bad", true);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, _marks.Sign(MarkedFile.RoomModel, e.Slot.Number, model.ToJson()));
            File.Move(tmp, path, true);
            var f = new FileInfo(path);
            e.Stamp = (f.LastWriteTimeUtc, f.Length);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"Couldn't save the room model: {x.Message}", x); }
        e.Model = model;
        e.Error = null;
        Watch(e);
    }

    private void Watch(Entry e) => e.Memory.Want(_disposed || e.Model == null ? [] : RoomStateReader.SignalNames(e.Model));

    /// <summary>True while the slot is traced for its room model.</summary>
    internal bool Listening(int slot) => For(slot).Memory.Listening;

    // ---------------------------------------------------------------- the program changed

    private void OnState(ProgramSlot slot)
    {
        if (_disposed) return;
        var e = _slots[slot.Number - 1];
        switch (slot.State)
        {
            case SlotState.Loaded:
                // Before its first signal change, so nothing the program sets as it starts is missed.
                e.Memory.Forget();
                lock (e.Gate) Refresh(e);
                break;
            case SlotState.Running:
                lock (e.Gate)
                {
                    if (_disposed || e.Model == null || e.Seen == slot.Generation) return;
                    e.Seen = slot.Generation;
                    e.Recheck?.Dispose();
                    var generation = slot.Generation;
                    e.Recheck = new Timer(_ => AfterStart(e, generation), null, _settle, Timeout.InfiniteTimeSpan);
                }
                break;
            case SlotState.Stopped or SlotState.Empty:
                e.Memory.Forget();
                break;
        }
    }

    private void AfterStart(Entry e, int generation)
    {
        try
        {
            if (_disposed || e.Slot.Generation != generation || e.Slot.State != SlotState.Running) return;
            if (Check(e.Slot.Number) is not { } c || (c.Ok && c.Drifted == 0)) return;
            e.Slot.Log("Warning", $"Room model: {c.Text} {string.Join(" ", c.Findings.Where(f => f.Severity == "error" || f.Drift).Take(3).Select(f => f.Message))}");
            Drifted?.Invoke(c);
        }
        catch (Exception x) { e.Slot.Log("Warning", $"The room model couldn't be checked: {x.Message}"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var e in _slots)
        {
            e.Slot.StateChanged -= OnState;
            lock (e.Gate) { e.Recheck?.Dispose(); e.Recheck = null; }
            e.Memory.Dispose();
        }
    }
}
