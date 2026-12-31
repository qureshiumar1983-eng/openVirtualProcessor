using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Troubleshooting;

namespace OpenVP.Core.Workarounds;

/// <summary>
/// "Route around it" (docs/route-around.md): the confirmed alternatives of each slot, in <c>devices/alternatives.json</c> in the slot's folder, the offer the
/// <see cref="Troubleshooter"/> makes when a device in use doesn't answer, switching to it and back. Nothing here switches by itself: each way takes a plan's id that a
/// person agreed to. While an alternative is used the <see cref="WorkaroundService"/> marks the room; that mark ending doesn't switch anything either.
/// What was switched is in <c>data/workarounds/routes.json</c>, so that it can be undone after a restart. Safe to use from several threads.
/// </summary>
/// <param name="settle">How long to wait for the room to show a change; null: 8 seconds, 30 for turning something on or moving it.</param>
public sealed class RouteAroundService(Processor processor, RoomModels rooms, WorkaroundService workarounds, PlaybookEngine playbooks, Func<DateTimeOffset>? clock = null, TimeSpan? settle = null)
{
    public const int MaxPerSlot = 40, MaxKept = 10;
    /// <summary>All waiting of one plan together.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(45), KeepAfter = TimeSpan.FromHours(24), GoneBack = TimeSpan.FromMinutes(10);

    private sealed class FileShape { public List<RouteAlternative?>? Alternatives { get; set; } }
    private sealed class DoneShape { public List<RouteDone?>? Done { get; set; } }

    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly string _file = Path.Combine(processor.DataDirectory, "workarounds", "routes.json");
    private readonly object _gate = new();
    private readonly HumanMarks _marks = HumanMarks.Open(processor.DataDirectory);
    private readonly HashSet<int> _switching = [];
    private readonly Dictionary<int, ((DateTime, long) Stamp, List<RouteAlternative> List, string? Error)> _read = [];
    private readonly Dictionary<(int Slot, string Id), DateTimeOffset> _left = [];
    private List<RouteDone>? _done;

    // ------------------------------------------------------------------ the alternatives

    private string FileOf(int slot) => Path.Combine(processor.Slot(slot).Io.Folder, "alternatives.json");

    /// <summary>The slot's alternatives, the first choice for a device first, and why some couldn't be read.</summary>
    public (IReadOnlyList<RouteAlternative> List, string? Error) Alternatives(int slot) { lock (_gate) return Read(slot); }

    /// <summary>Why the room can't use this alternative (any more), or null.</summary>
    public string? Problem(int slot, RouteAlternative a) => a.Problem(rooms.Get(slot));

    /// <summary>What an integrator could confirm, from devices of the same kind. Never offered to anybody as it is.</summary>
    public IReadOnlyList<RouteAlternative> Suggestions(int slot) => rooms.Get(slot) is { } m ? RouteAlternative.Suggest(m, Alternatives(slot).List) : [];

    // The room asks on every look, so the file is only read when it changed. Holds the lock.
    private (List<RouteAlternative> List, string? Error) Read(int slot)
    {
        var path = FileOf(slot);
        (DateTime, long) stamp = default;
        try { if (new FileInfo(path) is { Exists: true } f) stamp = (f.LastWriteTimeUtc, f.Length); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (_read.TryGetValue(slot, out var had) && had.Stamp == stamp) return (had.List, had.Error);
        var list = new List<RouteAlternative>();
        string? error = null;
        if (stamp != default)
            try
            {
                foreach (var a in JsonSerializer.Deserialize<FileShape>(_marks.Check(MarkedFile.Alternatives, slot, File.ReadAllText(path), out _), SecurityFiles.Json)?.Alternatives ?? [])
                {
                    if (a == null || list.Count >= MaxPerSlot) continue;
                    // One without a name under it was never confirmed.
                    if (string.IsNullOrWhiteSpace(a.ConfirmedBy) && a.Imported != true) { error = "A saved alternative that nobody confirmed was left out."; continue; }
                    try { if (!string.IsNullOrWhiteSpace(a.Id) && list.All(x => x.Id != a.Id)) list.Add(a.Checked()); }
                    catch (ArgumentException e) { error = $"A saved alternative was left out: {e.Message}"; }
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { error = "The file with the alternatives couldn't be read. Saving one keeps it as alternatives.json.bad."; }
        _read[slot] = (stamp, list, error);
        return (list, error);
    }

    /// <summary>
    /// Adds an alternative (no id) or replaces one, confirmed by the caller: only pass on what a person sent. Null when there's no such one. Throws <see cref="ArgumentException"/>, also
    /// when the confirmed part of the room model can't do it.
    /// </summary>
    public RouteAlternative? Save(int slot, RouteAlternative a, string by)
    {
        if (string.IsNullOrWhiteSpace(by)) throw new ArgumentException("Say who confirms it.");
        a = a.Checked() with { Imported = null };
        if (Problem(slot, a) is { } no) throw new ArgumentException(no);
        lock (_gate)
        {
            var (was, error) = Read(slot);
            var list = was.ToList();
            var at = string.IsNullOrEmpty(a.Id) ? -1 : list.FindIndex(x => x.Id == a.Id);
            if (at < 0 && !string.IsNullOrEmpty(a.Id)) return null;
            if (at < 0 && list.Count >= MaxPerSlot) throw new ArgumentException($"At most {MaxPerSlot} alternatives in one slot.");
            if (list.Any(x => x.Id != a.Id && x.Device == a.Device && x.Name.Equals(a.Name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("This device already has an alternative with that name.");
            a = a with { Id = at < 0 ? Guid.NewGuid().ToString("N")[..8] : a.Id, ConfirmedBy = by.Trim(), ConfirmedAt = _now() };
            if (at < 0) list.Add(a); else list[at] = a;
            Write(slot, list, error != null);
            return a;
        }
    }

    public bool Delete(int slot, string id)
    {
        lock (_gate)
        {
            var (was, error) = Read(slot);
            var list = was.Where(a => a.Id != id).ToList();
            if (list.Count == was.Count) return false;
            Write(slot, list, error != null);
            return true;
        }
    }

    private void Write(int slot, List<RouteAlternative> list, bool keepOld)
    {
        var f = FileOf(slot);
        try
        {
            if (keepOld && File.Exists(f)) File.Copy(f, f + ".bad", true);
            SecurityFiles.SaveText(f, _marks.Sign(MarkedFile.Alternatives, slot, JsonSerializer.Serialize(new FileShape { Alternatives = [.. list] }, SecurityFiles.Json)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The alternatives couldn't be saved: {e.Message}", e); }
        finally { _read.Remove(slot); }
    }

    // ------------------------------------------------------------------ what the troubleshooter asks

    private static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static string The(string name) => RoomStateReader.Lower(RoomStateReader.The(name));
    private static string Upper(string s) => char.ToUpperInvariant(s[0]) + s[1..];

    private static RoomStateItem? Item(RoomState state, string reference) => state.Room.Concat(state.Devices.SelectMany(d => d.Items)).FirstOrDefault(i => i.Ref == reference);
    /// <summary>What the room says about something now, or null when that isn't known.</summary>
    private static string? Now(RoomState state, string feedback) => Item(state, feedback) is { Known: true, Stale: false } i ? i.Value : null;

    private static bool InUse(RouteAlternative a, RoomState state)
    {
        if (Now(state, $"{RoomModel.RoomOwner}/{RoomMeaning.Power}-{RoomDirection.Feedback}") == "off") return false;
        return a.WhileSources!.Count == 0 || (Now(state, $"{RoomModel.RoomOwner}/{RoomMeaning.Source}-{RoomDirection.Feedback}") is { } now && a.WhileSources.Any(s => Key(s) == Key(now)));
    }

    /// <summary>The devices that carry the selected source, by their confirmed alternatives.</summary>
    public IReadOnlySet<string> Used(int slot, RoomState state) => Alternatives(slot).List.Where(a => a.Imported != true && a.WhileSources!.Count > 0 && InUse(a, state)).Select(a => a.Device).ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether a device answers: false when something says it doesn't, null when nothing says either.</summary>
    private bool? Answers(int slot, RoomDevice d, RoomState state)
    {
        var s = processor.Slot(slot);
        var online = state.Devices.FirstOrDefault(x => x.Id == d.Id)?.Items.FirstOrDefault(i => i.Meaning == RoomMeaning.Online && i.Known)?.Value;
        var watches = s.Io.DeviceWatches.All.Where(w => Troubleshooter.Same(s, d.Connection, w.Watch.Kind, w.Watch.Target)).ToList();
        if (online == "offline" || watches.Any(w => w.State == DeviceWatchState.NotAnswering)) return false;
        return online == "online" || watches.Any(w => w is { State: DeviceWatchState.Healthy, AnsweredBy: null }) ? true : null;
    }

    /// <summary>The first confirmed alternative for a device that doesn't answer, when the device is in use and the other one works as far as can be told; else null, with why in <paramref name="notes"/>.</summary>
    internal RouteOffer? Offer(int slot, string device, RoomState state, PlaybookActor by, List<string> notes)
    {
        var now = _now();
        var all = Alternatives(slot).List.Where(a => a.Device == device && a.Imported != true).ToList();
        if (all.Count == 0 || rooms.Get(slot) is not { } model || model.DeviceList.FirstOrDefault(d => d.Id == device) is not { Origin.Confirmed: true } broken) return null;
        if (Kept(slot).FirstOrDefault(r => r.Alternative.Device == device && workarounds.Get(slot, r.Id) != null) is { } on)
        {
            notes.Add($"{Upper(The(on.Alternative.Name))} is used instead since {DeviceWatches.Clock(on.At, now)}.");
            return null;
        }
        // One that somebody just went back from didn't help, so the others come first.
        lock (_gate) all = [.. all.OrderBy(a => _left.TryGetValue((slot, a.Id), out var t) && now - t < GoneBack ? 1 : 0)];
        foreach (var a in all.Where(a => InUse(a, state)))
        {
            var other = a.Uses == null ? null : model.DeviceList.FirstOrDefault(d => d.Id == a.Uses);
            var answers = other == null ? null : Answers(slot, other, state);
            if (answers == false) { notes.Add($"{Upper(The(a.Name))} could be used instead, but it isn't answering either."); continue; }
            var plans = a.Problem(model) != null ? null : a.Steps!.Select(s => (Step: s, Plan: rooms.Plan(slot, s.Request))).ToList();
            if (plans == null || plans.Any(p => !p.Plan.Ok || !Drives(slot, p.Plan))) { notes.Add($"{Upper(The(a.Name))} could be used instead, but the room can't switch to it now."); continue; }
            var todo = plans.Where(p => p.Plan.Steps.Count > 0 && !There(state, p.Step)).ToList();
            if (todo.Count == 0) { notes.Add($"The room is already set to {The(a.Name)}."); continue; }
            var steps = todo.Select(p => p.Plan.Text).ToList();
            var id = Hash(slot, plans[0].Plan, JsonSerializer.Serialize(a), string.Join('\n', todo.SelectMany(p => p.Plan.Steps).Select(Exact)));
            var note = (answers == true ? "" : $"OpenVP can't tell whether {The(a.Name)} works. ") + "Nothing switches back by itself: when it's over, choose Switch back here."
                + (a.Guidance is { } g ? $" {g.TrimEnd('.', ' ')}." : "");
            return new(slot, a, broken, new OfferedFix(id, $"Use {The(a.Name)} instead of {The(broken.Name)}?", $"Use {The(a.Name)} instead of {The(broken.Name)}. {string.Join(" ", steps)}", "medium",
                playbooks.WhyNotAct(slot, PlaybookAction.Press, by)) { Steps = steps, Note = note });
        }
        return null;
    }

    private static bool There(RoomState state, RouteStep s) => Now(state, s.Feedback) is { } v && Same(s.Meaning, v, s.Wanted);

    /// <summary>Whether two values say the same. A volume comes back rounded by the program or the device.</summary>
    private static bool Same(string meaning, string a, string b) => meaning == RoomMeaning.Volume && int.TryParse(a.TrimEnd('%'), out var x) && int.TryParse(b.TrimEnd('%'), out var y) ? Math.Abs(x - y) <= 1 : Key(a) == Key(b);
    private static string Exact(RoomStep s) { var a = PlaybookAction.For(s); return $"{a.Do} {a.Control} {a.Value}"; }

    /// <summary>The executor finds controls by more than the signal's name; it has to come out at exactly the planned signal.</summary>
    private bool Drives(int slot, RoomPlan plan)
    {
        try { return plan.Steps.All(s => PanelControls.Resolve(processor.Slot(slot), s.Signal).Drive == s.Signal); }
        catch (ControlNotFoundException) { return false; }
    }

    private static string Hash(int slot, RoomPlan? plan, params string[] more) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', [$"{slot} {plan?.Generation} {plan?.Revision}", .. more]))))[..24].ToLowerInvariant();

    // ------------------------------------------------------------------ switching

    private static PlaybookSessionException Refusal(WorkaroundException e) =>
        new(e.Reason switch { WorkaroundRefusal.Locked => PlaybookRefusal.Forbidden, WorkaroundRefusal.Busy => PlaybookRefusal.Busy, _ => PlaybookRefusal.Stale }, e.Message);

    private void Begin(int slot) { lock (_gate) if (!_switching.Add(slot)) throw new PlaybookSessionException(PlaybookRefusal.Busy, "Something else is being tried in this room right now. Try again in a moment."); }
    private void Finish(int slot) { lock (_gate) _switching.Remove(slot); }

    /// <summary>
    /// Switches to an alternative that was just offered and that a person agreed to: marks the room, then does one step after the other. Ends the mark again when not even the first
    /// step could be done. Throws <see cref="PlaybookSessionException"/> when it isn't allowed; then nothing was changed.
    /// </summary>
    internal async Task<(FixOutcome Outcome, string Text)> ApplyAsync(RouteOffer offer, PlaybookActor by)
    {
        var (slot, a, broken, fix) = offer;
        if (by.Caller == PlaybookCaller.Automatic) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, "A person has to agree to this.");
        if (fix.WhyNot is { } why) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, why);
        Begin(slot);
        try
        {
            var (kind, target) = Reach(broken.Connection);
            WorkaroundView mark;
            try
            {
                mark = workarounds.Start(slot, new WorkaroundPlan(broken.Name, Clip($"Using {The(a.Name)} instead of {The(broken.Name)}"), $"{Upper(The(broken.Name))} isn't answering", _now() + TimeSpan.FromHours(a.Hours), [])
                {
                    Source = RouteAlternative.Source, SourceId = a.Id, Guidance = a.Guidance, HiddenSources = a.WhileSources!, Switched = fix.Steps!, Kind = kind, Target = target
                }, by.Who, by.Name);
            }
            catch (WorkaroundException e) { throw Refusal(e); }
            catch (ArgumentException e) { throw new PlaybookSessionException(PlaybookRefusal.Invalid, e.Message); }

            var done = new RouteDone(mark.Id, slot, a, broken.Name, by.Name, _now(), mark.Until, []);
            var wait = new Patience(settle);
            string? failed = null;
            var dark = false;
            foreach (var step in a.Steps!)
            {
                // Planned again: a step before it may have changed what there is to do.
                var plan = rooms.Plan(slot, step.Request, true);
                var before = rooms.State(slot);
                if (plan.Ok && (plan.Steps.Count == 0 || There(before, step))) continue;
                if (!plan.Ok || !Drives(slot, plan)) { failed = "The room can't do the next step any more."; break; }
                // Written down first: what was done must stay undoable, also when OpenVP stops in the middle.
                var change = new RouteChange(step, plan.Text, Now(before, step.Feedback), false);
                done = done with { Changes = [.. done.Changes, change] };
                if (!Keep(done)) { done = done with { Changes = [.. done.Changes.SkipLast(1)] }; Keep(done); failed = "What was switched couldn't be written down, so OpenVP went no further."; break; }
                failed = await Run(slot, plan, "route-around", by).ConfigureAwait(false);
                if (failed != null) { done = done with { Changes = [.. done.Changes.SkipLast(1)] }; Keep(done); break; }
                if (plan.Now == null) { dark = true; continue; }
                if (await wait.For(step, () => There(rooms.State(slot), step)).ConfigureAwait(false)) { done = done with { Changes = [.. done.Changes.SkipLast(1), change with { Seen = true }] }; Keep(done); }
            }
            if (failed != null && done.Changes.Count == 0)
            {
                Forget(done.Id);
                try { workarounds.End(slot, mark.Id, by.Who, by.Name); } catch (WorkaroundException) { /* locked meanwhile: it ends at its time */ }
                return (FixOutcome.Failed, $"That couldn't be done, and nothing was switched. {failed}");
            }
            if (failed != null) return (FixOutcome.Failed, $"Only a part could be done: {string.Join(" ", done.Changes.Select(c => c.Text))} {failed} Choose Switch back to undo it.");
            if (done.Changes.All(c => c.Seen)) return (FixOutcome.Worked, $"Done. The room uses {The(a.Name)} now.");
            return (FixOutcome.NotSeen, dark ? $"OpenVP switched to {The(a.Name)}, but this room doesn't report all of it back. Look whether it works."
                : $"OpenVP switched to {The(a.Name)}, but the room doesn't show the whole change yet. Give it a moment.");
        }
        finally { Finish(slot); }
    }

    /// <summary>Does one planned change through the playbooks' executor, with its checks of permission and lock. Null when it was done, else why not, without signal names.</summary>
    private async Task<string?> Run(int slot, RoomPlan plan, string what, PlaybookActor by)
    {
        try
        {
            var r = await playbooks.RunOnceAsync(new PlaybookActRequest("", "troubleshooter", 1, what, slot, PlaybookAction.For(plan.Steps[0]), PlaybookRisk.Medium, by)).ConfigureAwait(false);
            if (r.Status == PlaybookActStatus.Done) return null;
            processor.Slot(slot).Log("Warning", $"{plan.Text} That couldn't be done: {r.Message}");
            return "The program didn't take it.";
        }
        catch (PlaybookSessionException e) { return e.Message; }
    }

    /// <summary>Waits for the room to show changes, a bounded time for each and for all together.</summary>
    private sealed class Patience(TimeSpan? each)
    {
        // Not the service's clock: a test's stands still.
        private readonly long _end = Environment.TickCount64 + (long)LongestWait.TotalMilliseconds;
        public async Task<bool> For(RouteStep step, Func<bool> there)
        {
            var end = Math.Min(_end, Environment.TickCount64 + (long)(each ?? TimeSpan.FromSeconds(step.Action is "on" or "up" or "down" ? 30 : 8)).TotalMilliseconds);
            while (!there())
            {
                if (Environment.TickCount64 >= end) return false;
                await Task.Delay(100).ConfigureAwait(false);
            }
            return true;
        }
    }

    /// <summary>How the program reaches the broken device, so that the workaround isn't started next to another one for it, nor when it answers.</summary>
    private static (string? Kind, string? Target) Reach(RoomConnection? c)
    {
        var (kind, target) = c?.ComPort is { } port ? (DeviceTarget.Com, port) : (DeviceTarget.Tcp, c?.Socket);
        if (target == null) return (null, null);
        try { return DeviceTarget.Check(kind, target); } catch (ArgumentException) { return (null, null); }
    }

    private static string Clip(string s) => s.Length <= WorkaroundPlan.MaxTitle ? s : s[..(WorkaroundPlan.MaxTitle - 1)] + "…";

    // ------------------------------------------------------------------ and back

    /// <summary>What can be switched back in a slot now, newest first. One whose mark is over and that has nothing left to put back isn't listed.</summary>
    public IReadOnlyList<RouteBack> Back(int slot, PlaybookActor by) =>
        Kept(slot).OrderByDescending(r => r.At).Select(r => Plan(r, by).Back).Where(b => b.On || b.Steps.Count > 0).ToList();

    private (RouteBack Back, List<(RouteStep Step, RoomPlan Plan)> Todo) Plan(RouteDone r, PlaybookActor by)
    {
        var state = rooms.State(r.Slot);
        var todo = new List<(RouteStep Step, RoomPlan Plan)>();
        var notes = new List<string>();
        var device = The(r.DeviceName);
        if (rooms.Get(r.Slot)?.DeviceList.FirstOrDefault(d => d.Id == r.Alternative.Device) is { } broken && Answers(r.Slot, broken, state) is { } answers)
            notes.Add(answers ? $"{Upper(device)} is answering again." : $"{Upper(device)} still isn't answering.");
        foreach (var c in r.Changes.Reverse())
        {
            var what = $"“{c.Text.TrimEnd('.')}” can't be undone";
            if (Reverse(c) is not { } back) { notes.Add($"{what}: OpenVP doesn't know how it was before."); continue; }
            if (Now(state, c.Step.Feedback) is not { } now) { notes.Add($"{what}: OpenVP can't tell how it is now."); continue; }
            // A change the room never showed may still be under way (a projector warming up), so it is taken back all the same.
            var before = Same(c.Step.Meaning, now, c.Before!);
            if (!There(state, c.Step) && (c.Seen || !before)) { if (!before) notes.Add($"{what}: somebody changed it since, so it stays as it is."); continue; }
            var plan = rooms.Plan(r.Slot, back.Request, true);
            if (!plan.Ok || !Drives(r.Slot, plan)) { notes.Add($"{what}: the room has no way to do it now."); continue; }
            if (plan.Steps.Count > 0) todo.Add((back, plan));
        }
        var on = workarounds.Get(r.Slot, r.Id) != null;
        var steps = todo.Select(t => t.Plan.Text).ToList();
        // The notes belong to what is agreed to: "still isn't answering" is a reason to say no.
        var id = Hash(r.Slot, todo.FirstOrDefault().Plan, r.Id, on.ToString(), string.Join('\n', todo.SelectMany(t => t.Plan.Steps).Select(Exact)), string.Join('\n', notes));
        return (new RouteBack(r.Id, id, $"The room uses {The(r.Alternative.Name)} instead of {device}.", steps.Count > 0 ? $"Go back to {device}?" : "There is nothing to switch back. Mark this as over?", steps, notes, on, r.By, r.At,
            playbooks.WhyNotAct(r.Slot, PlaybookAction.Press, by)), todo);
    }

    /// <summary>What puts a change back, or null when it isn't known.</summary>
    private static RouteStep? Reverse(RouteChange c) => (c.Step.Meaning, c.Before) switch
    {
        (_, null) => null,
        (RoomMeaning.Power, "on" or "off") or (RoomMeaning.Position, "up" or "down") => new(c.Before, c.Step.Owner),
        (RoomMeaning.Mute, "on" or "off") => new(c.Before == "on" ? "mute" : "unmute", c.Step.Owner),
        (RoomMeaning.Source or RoomMeaning.Input, not "none") => new("select", c.Step.Owner, c.Before),
        (RoomMeaning.Volume, _) => new("volume", c.Step.Owner, c.Before),
        _ => null
    };

    /// <summary>Switches back, for a person who agreed to exactly <paramref name="plan"/>, and ends the mark. Throws <see cref="PlaybookSessionException"/> when it isn't allowed or has changed.</summary>
    public async Task<(FixOutcome Outcome, string Text)> BackAsync(int slot, string id, string plan, PlaybookActor by)
    {
        if (by.Caller == PlaybookCaller.Automatic) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, "A person has to agree to this.");
        var r = Kept(slot).FirstOrDefault(r => r.Id == id) ?? throw new PlaybookSessionException(PlaybookRefusal.NotFound, "There is nothing like that to switch back.");
        Begin(slot);
        try
        {
            var (back, todo) = Plan(r, by);
            if (back.Plan != plan) throw new PlaybookSessionException(PlaybookRefusal.Stale, "The room has changed since this was shown, so nothing was done. Look again.");
            if (back.WhyNot is { } why) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, why);
            try { workarounds.MayChange(slot, by.Who); } catch (WorkaroundException e) { throw Refusal(e); }
            var wait = new Patience(settle);
            var seen = true;
            foreach (var (step, planned) in todo)
            {
                if (await Run(slot, planned, "switch-back", by).ConfigureAwait(false) is { } failed) return (FixOutcome.Failed, $"Not all of it could be switched back. {failed} Look again.");
                seen &= await wait.For(step, () => There(rooms.State(slot), step)).ConfigureAwait(false);
            }
            // Only when it is over for the engine too: a mark that can't be ended now must stay in reach here.
            if (back.On) try { workarounds.End(slot, r.Id, by.Who, by.Name); } catch (WorkaroundException e) { return (FixOutcome.Failed, $"It was switched back, but the room is still marked: {e.Message}"); }
            Forget(r.Id);
            lock (_gate)
            {
                foreach (var old in _left.Where(x => _now() - x.Value >= GoneBack).Select(x => x.Key).ToList()) _left.Remove(old);
                _left[(slot, r.Alternative.Id)] = _now();
            }
            return todo.Count == 0 ? (FixOutcome.Worked, "Marked as over. Nothing was switched.") : seen ? (FixOutcome.Worked, $"Done. The room is back to {The(r.DeviceName)}.")
                : (FixOutcome.NotSeen, "OpenVP switched back, but the room doesn't show the whole change yet. Give it a moment.");
        }
        finally { Finish(slot); }
    }

    // ------------------------------------------------------------------ what was switched

    /// <summary>What was switched in a slot and not undone: while its mark is on, and a day after its end.</summary>
    private List<RouteDone> Kept(int slot)
    {
        lock (_gate)
        {
            var now = _now();
            return Done().Where(r => r.Slot == slot && (r.Until + KeepAfter > now || workarounds.Get(slot, r.Id) != null)).ToList();
        }
    }

    // Holds the lock.
    private List<RouteDone> Done()
    {
        if (_done != null) return _done;
        try
        {
            return _done = (SecurityFiles.Load<DoneShape>(_file).Done ?? []).OfType<RouteDone>().Where(r => !string.IsNullOrEmpty(r.Id) && processor.IsValidSlot(r.Slot)).Select(Usable).OfType<RouteDone>().ToList();
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Console.WriteLine($"What was switched around broken devices couldn't be read, so it can't be undone from here: {e.Message}");
            try { if (File.Exists(_file)) File.Move(_file, _file + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return _done = [];
        }
    }

    private static RouteDone? Usable(RouteDone r)
    {
        try
        {
            return r is { Alternative: not null, DeviceName.Length: > 0, Changes.Count: > 0 } && r.Changes.All(c => c is { Step.Action.Length: > 0, Text.Length: > 0 } && (c.Step.Action is not ("select" or "volume") || c.Step.Value != null))
                ? r with { Alternative = r.Alternative.Checked(), By = r.By ?? "" } : null;
        }
        catch (ArgumentException) { return null; }
    }

    private bool Keep(RouteDone r)
    {
        lock (_gate)
        {
            var now = _now();
            var list = Done().Where(x => x.Id != r.Id && (x.Until + KeepAfter > now || workarounds.Get(x.Slot, x.Id) != null)).ToList();
            foreach (var old in list.Where(x => x.Slot == r.Slot).OrderByDescending(x => x.At).Skip(MaxKept - 1).ToList()) list.Remove(old);
            if (r.Changes.Count > 0) list.Add(r);
            _done = list;
            return Store();
        }
    }

    private void Forget(string id) { lock (_gate) if (Done().RemoveAll(r => r.Id == id) > 0) Store(); }

    private bool Store()
    {
        try { SecurityFiles.Save(_file, new DoneShape { Done = [.. _done!] }); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"What was switched around broken devices couldn't be saved: {e.Message}"); return false; }
    }
}
