using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Integrations;

namespace OpenVP.Core.Ops;

/// <summary>
/// Staged deploys (docs/safe-deploy.md): one program to slots on several targets, one room after the other. In each room: wait for a quiet moment, save a
/// snapshot, load, wait until it runs, run its room checks. Red or no start: go back and stop. Amber: pause for a person.
/// Every step is saved in <c>data/deploys/&lt;id&gt;/deploy.json</c> before it is taken. After a restart the target is asked what it has before anything is sent again.
/// </summary>
public sealed class DeployService : IDisposable
{
    public const int MaxOpen = 10, MaxKept = 20, MaxRooms = 100, MaxLoads = 3;
    private static readonly Regex IdRe = new("^[0-9a-f]{10}$", RegexOptions.Compiled);

    private readonly string _root;
    private readonly TargetStore _targets;
    private readonly IDeployRemote _remote;
    private readonly DeployTimes _times;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _gate = new();
    private readonly List<Deploy> _all = new();
    private readonly CancellationTokenSource _stop = new();

    public TimeZoneInfo Zone { get; }

    /// <summary>Something worth a line in the activity feed: the text, and who did it (null: OpenVP itself).</summary>
    public event Action<string, string?>? Happened;

    /// <summary>Why whoever a deploy runs for may not do that any more, or null. Asked before each room.</summary>
    public Func<Security.Author?, string?>? WhyNot { get; set; }
    /// <summary>A deploy was paused for that, with the reason.</summary>
    public event Action<Deploy, string>? LostAuthor;

    public DeployService(string dataDirectory, TargetStore targets, IDeployRemote remote, TimeZoneInfo? zone = null, DeployTimes? times = null, Func<DateTimeOffset>? clock = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _root = Path.Combine(dataDirectory, "deploys");
        (_targets, _remote, _times, Zone) = (targets, remote, times ?? new DeployTimes(), zone ?? TimeZoneInfo.Local);
        _now = clock ?? (() => DateTimeOffset.UtcNow);
        _delay = delay ?? Task.Delay;
        if (!Directory.Exists(_root)) return;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(_root))
            {
                if (!IdRe.IsMatch(Path.GetFileName(dir))) continue;
                var d = IntegrationFiles.Load<Deploy>(Path.Combine(dir, "deploy.json"));
                if (d.Id == Path.GetFileName(dir) && d.Rooms is { Count: > 0 } && d.Files is { Count: > 0 } && d.Rooms.All(r => r != null)) _all.Add(d);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        _all.Sort((a, b) => a.Created.CompareTo(b.Created));
    }

    /// <summary>Goes on with what was under way when OpenVP stopped.</summary>
    public void Start()
    {
        List<Deploy> open;
        lock (_gate) open = _all.Where(d => d.State is DeployState.Waiting or DeployState.Running).ToList();
        foreach (var d in open) Launch(d);
    }

    public void Dispose() { try { _stop.Cancel(); } catch (ObjectDisposedException) { } }

    // Copies, so a caller never sees one half changed.
    private static Deploy Copy(Deploy d) => JsonSerializer.Deserialize<Deploy>(JsonSerializer.Serialize(d, IntegrationFiles.Json), IntegrationFiles.Json)!;
    /// <summary>Every deploy kept, newest first.</summary>
    public IReadOnlyList<Deploy> List() { lock (_gate) return _all.AsEnumerable().Reverse().Select(Copy).ToList(); }
    public Deploy? Get(string? id) { lock (_gate) return _all.FirstOrDefault(d => d.Id == id) is { } d ? Copy(d) : null; }

    // ------------------------------------------------------------------ planning and starting

    /// <summary>The files as they will lie in the target's slot: an upload gives the one .sig that comes with an .lpz the program's name.</summary>
    public static List<(string Name, byte[] Data)> AsUploaded(IReadOnlyList<(string Name, byte[] Data)> files)
    {
        var main = Path.GetFileName(files[0].Name);
        bool Sig((string Name, byte[] Data) f) => f.Name.EndsWith(".sig", StringComparison.OrdinalIgnoreCase);
        var rename = main.EndsWith(".lpz", StringComparison.OrdinalIgnoreCase) && files.Skip(1).Count(Sig) == 1;
        return files.Select((f, i) => (i > 0 && rename && Sig(f) ? Path.ChangeExtension(main, ".sig") : Path.GetFileName(f.Name), f.Data)).ToList();
    }

    private List<PushTarget> Validate(DeployRequest r)
    {
        if (r.Files.Count == 0) throw new ArgumentException("There's no program to deploy.");
        if (r.Rooms.Count == 0) throw new ArgumentException("Choose at least one room: a target and a slot on it.");
        if (r.Rooms.Count > MaxRooms) throw new ArgumentException($"At most {MaxRooms} rooms in one deploy.");
        if (r.Rooms.Any(x => x.Slot is < 1 or > 99)) throw new ArgumentException("Choose the slot to load into on each target.");
        if (r.IdleMinutes is < 0 or > 720) throw new ArgumentException("The minutes a room must be empty are 0 to 720.");
        if (r.QuietFrom != null || r.QuietTo != null)
        {
            if (Clock(r.QuietFrom) is not { } from || Clock(r.QuietTo) is not { } to) throw new ArgumentException("Give the quiet time as two times of day, like 22:00 and 05:00.");
            if (from == to) throw new ArgumentException("The quiet time can't start and end at the same moment.");
        }
        var targets = r.Rooms.Select(x => _targets.Get(x.TargetId) ?? throw new ArgumentException("One of the targets doesn't exist any more.")).ToList();
        var twice = targets.Zip(r.Rooms, (t, x) => (t, x.Slot)).GroupBy(x => (x.t.Url.ToLowerInvariant(), x.Slot)).FirstOrDefault(g => g.Count() > 1);
        if (twice != null) throw new ArgumentException($"Slot {twice.Key.Slot} of {twice.First().t.Name} is in the list twice.");
        return targets;
    }

    private static TimeOnly? Clock(string? s) => TimeOnly.TryParseExact(s, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    /// <summary>Looks at every room without changing anything. Throws <see cref="ArgumentException"/> for a request that can't work.</summary>
    public async Task<DeployPlan> PlanAsync(DeployRequest r, CancellationToken ct = default)
    {
        var targets = Validate(r);
        var files = AsUploaded(r.Files);
        var version = ProgramVersions.HashOf(files)[..12];
        using var few = new SemaphoreSlim(8);
        var rooms = await Task.WhenAll(targets.Zip(r.Rooms, async (t, x) =>
        {
            await few.WaitAsync(ct);
            try { return await LookAsync(t, x.Slot, version, r, ct); } finally { few.Release(); }
        }));
        return new DeployPlan(files[0].Name, version, rooms);
    }

    private async Task<DeployRoomPlan> LookAsync(PushTarget t, int slot, string version, DeployRequest r, CancellationToken ct)
    {
        List<string> problems = [], warnings = [], names = [];
        RemoteSlot? s = null;
        var same = false;
        try
        {
            var perms = await _remote.PermsAsync(t, ct);
            foreach (var need in new[] { "LoadProgram", "Snapshot" })
                if (perms != null && !perms.Contains(need)) problems.Add($"The saved key may not do this there: it needs the {need} permission. Use a token with the programmer scope.");
            s = await _remote.SlotAsync(t, slot, ct);
            if (TestSlotProblem(r.ByAssistant, r.TestSlotsOnly, s, slot) is { } no) problems.Add(no);
            if (s.LockedBy != null) warnings.Add($"The slot is locked by {s.LockedBy}. The deploy waits until the lock ends.");
            same = await _remote.VersionAsync(t, slot, ct) == version && s.Running;
            if (same) warnings.Add("It already runs exactly this version: nothing is loaded, only its room checks are run.");
            else if (s.Program == null) warnings.Add("The slot is empty, so going back means unloading the program again.");
            try
            {
                var c = await _remote.ChecksAsync(t, slot, ct);
                names.AddRange(c.Enabled.Select(x => x.Name));
                if (c.Enabled.Count == 0) warnings.Add("It has no room check that is switched on, so nobody can tell whether the new program works. The deploy pauses after loading it.");
                if (perms != null && c.Enabled.SelectMany(x => x.Needs).Append("Signal").FirstOrDefault(p => !perms.Contains(p)) is { } missing && c.Enabled.Count > 0) warnings.Add($"The saved key may not run its room checks (they need the {missing} permission). The deploy pauses after loading the program.");
                foreach (var x in c.Enabled.Where(x => x.Warning != null)) warnings.Add($"“{x.Name}”: {x.Warning}");
            }
            catch (DeployRemoteException e) when (!e.NoAnswer) { (r.IdleMinutes > 0 ? problems : warnings).Add($"Its room checks can't be read ({e.Message}), so it can't be tested, and nobody can tell whether the room is empty."); }
        }
        catch (DeployRemoteException e) { problems.Add(e.Message); }
        return new DeployRoomPlan(t.Id, t.Name, slot, Clean(s?.Name), Clean(s?.Program), s?.State, same, names.Select(n => Clean(n)!).ToList(), problems.Select(p => Clean(p)!).ToList(), warnings.Select(w => Clean(w)!).ToList());
    }

    // Both machines' rules count for a deploy an assistant started: this one's and the target's own.
    private static string? TestSlotProblem(bool byAssistant, bool testSlotsOnly, RemoteSlot s, int slot) => byAssistant && !s.McpTesting && (testSlotsOnly || s.RequiresTestSlot)
        ? $"Slot {slot} there isn't marked “Allow AI testing (MCP)”, so an assistant may not change it. Someone has to tick that in the slot's settings on that machine, or start this deploy in the console." : null;

    /// <summary>Text from another machine: no control characters, not endless.</summary>
    private static string? Clean(string? s) => s == null ? null : new string(s.Select(c => char.IsControl(c) ? ' ' : c).Take(400).ToArray());

    /// <summary>Looks at every room and starts. Nothing starts when a room has a problem: the plan says which (the deploy is then null).</summary>
    public async Task<(Deploy? Deploy, DeployPlan Plan)> StartAsync(DeployRequest r, string who, CancellationToken ct = default, Security.Author? author = null)
    {
        var plan = await PlanAsync(r, ct);
        if (!plan.Ready) return (null, plan);
        var targets = Validate(r); // the list may have changed meanwhile
        var files = AsUploaded(r.Files);
        var now = _now();
        var d = new Deploy
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(), Program = plan.Program, Version = plan.Version, Files = files.Select(f => f.Name).ToList(), Who = who, Author = author, Created = now, WaitingSince = now,
            QuietFrom = r.QuietFrom, QuietTo = r.QuietTo, IdleMinutes = r.IdleMinutes, PauseAfterFirst = r.PauseAfterFirst && r.Rooms.Count > 1, ByAssistant = r.ByAssistant, TestSlotsOnly = r.TestSlotsOnly, Message = "Starting…",
            Rooms = targets.Zip(r.Rooms, (t, x) => new DeployRoom { TargetId = t.Id, TargetName = t.Name, Url = t.Url, Slot = x.Slot, RoomName = plan.Rooms.First(p => p.TargetId == t.Id && p.Slot == x.Slot).RoomName }).ToList()
        };
        lock (_gate)
        {
            var open = _all.Where(x => !DeployState.Over(x.State)).ToList();
            if (open.Count >= MaxOpen) throw new InvalidOperationException($"There are already {MaxOpen} deploys that aren't finished. Finish or cancel one first.");
            if (d.Rooms.FirstOrDefault(n => open.Any(o => o.Rooms.Any(x => x.Slot == n.Slot && x.Url.Equals(n.Url, StringComparison.OrdinalIgnoreCase)))) is { } busy)
                throw new InvalidOperationException($"Another deploy that isn't finished has slot {busy.Slot} of {busy.TargetName} in it. Finish or cancel it first.");
            var dir = Path.Combine(_root, d.Id);
            try
            {
                Directory.CreateDirectory(dir);
                for (var i = 0; i < files.Count; i++) File.WriteAllBytes(Path.Combine(dir, $"{i}.bin"), files[i].Data); // numbered: a name from outside is never a path
                Save(d);
            }
            catch { try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
            _all.Add(d);
            foreach (var old in _all.Where(x => DeployState.Over(x.State)).SkipLast(MaxKept - 1).ToList())
            {
                _all.Remove(old);
                try { Directory.Delete(Path.Combine(_root, old.Id), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        Say($"Started a staged deploy of {d.Program} to {d.Rooms.Count} room{(d.Rooms.Count == 1 ? "" : "s")}: {string.Join(", ", d.Rooms.Take(5).Select(Where))}{(d.Rooms.Count > 5 ? ", …" : "")}", who);
        Launch(d);
        return (Get(d.Id), plan);
    }

    // ------------------------------------------------------------------ what a person can do

    public const string Keep = "keep", Recheck = "recheck", Back = "back";

    private Deploy Find(string id) => _all.FirstOrDefault(d => d.Id == id) ?? throw new KeyNotFoundException("There's no such deploy.");

    /// <summary>Pauses before the next room. The room being worked on is finished first, so none is left half done.</summary>
    public Deploy Pause(string id, string who)
    {
        lock (_gate)
        {
            var d = Find(id);
            if (DeployState.Over(d.State)) throw new InvalidOperationException("This deploy is over.");
            if (d.State == DeployState.Paused || d.PauseRequested) return Copy(d);
            d.PauseRequested = true;
            d.Message = $"{who} paused it. It pauses when the room it is working on is finished.";
            Save(d);
            d.Wake.TrySetResult();
        }
        Say($"Paused the deploy of {Get(id)!.Program}", who);
        return Get(id)!;
    }

    /// <summary>Goes on. When a room waits for a person, <paramref name="decision"/> says what to do with it: <see cref="Keep"/>, <see cref="Recheck"/> or <see cref="Back"/>.</summary>
    public Deploy Resume(string id, string? decision, string who, Security.Author? author = null)
    {
        Deploy d; string said;
        lock (_gate)
        {
            d = Find(id);
            if (d.State != DeployState.Paused)
            {
                if (!d.PauseRequested || decision != null || DeployState.Over(d.State)) throw new InvalidOperationException("This deploy isn't paused.");
                d.PauseRequested = false; d.Author = author ?? d.Author; d.Message = "Going on."; // it hadn't come to the pause yet
                Save(d);
                return Copy(d);
            }
            var ask = d.Rooms.FirstOrDefault(r => r.State == DeployRoomState.Ask);
            if (ask == null)
            {
                if (decision != null) throw new ArgumentException("No room is waiting for a decision. Resume without one.");
                foreach (var r in d.Rooms.Where(r => r.State == DeployRoomState.Queued && r.Loads > 1)) r.Loads = 1; // a person asked, so it may try again
                said = $"Resumed the deploy of {d.Program}";
            }
            else
            {
                switch (decision)
                {
                    case Keep: Set(ask, DeployRoomState.Kept, $"{who} kept the new program without a passed check. ({ask.Message})"); said = $"Kept {d.Program} in {Where(ask)} without a passed check"; break;
                    case Recheck: ask.Baseline = null; Set(ask, DeployRoomState.Starting, "Testing it again."); said = $"Asked for another test of {d.Program} in {Where(ask)}"; break;
                    case Back:
                        if (!ask.CanGoBack) throw new InvalidOperationException("This deploy didn't load anything there, so there is nothing to go back to.");
                        (ask.BackByPerson, ask.BackSent, ask.BackTries) = (true, false, 0);
                        ask.BackReason = $"{who} chose to go back."; Set(ask, DeployRoomState.GoingBack, "Going back to what was there before."); said = $"Asked to go back in {Where(ask)}"; break;
                    default: throw new ArgumentException($"{Where(ask)} is waiting for a decision: keep (go on with the new program there), recheck (test it again) or back (go back and stop).");
                }
            }
            (d.PauseRequested, d.State, d.Message, d.WaitingSince, d.Author) = (false, DeployState.Running, "Going on.", _now(), author ?? d.Author); // it is theirs now
            Save(d);
        }
        Say(said, who);
        Launch(d);
        return Get(id)!;
    }

    /// <summary>Leaves the remaining rooms alone. The room being worked on is finished first: tested, and put back if it fails.</summary>
    public Deploy Cancel(string id, string who)
    {
        lock (_gate)
        {
            var d = Find(id);
            if (DeployState.Over(d.State)) throw new InvalidOperationException("This deploy is over.");
            d.CancelRequested = true;
            if (d.State == DeployState.Paused) End(d, DeployState.Cancelled, $"{who} cancelled it.");
            else { d.Message = $"{who} cancelled it. The room it is working on is finished first."; Save(d); d.Wake.TrySetResult(); }
        }
        Say($"Cancelled the deploy of {Get(id)?.Program}", who);
        return Get(id)!;
    }

    // ------------------------------------------------------------------ keeping and telling

    private void Save(Deploy d) => IntegrationFiles.Save(Path.Combine(_root, d.Id, "deploy.json"), d);
    private void Say(string text, string? who = null) { try { Happened?.Invoke(text, who); } catch { } }
    private static string Where(DeployRoom r) => $"{(r.RoomName is { Length: > 0 } n ? $"{n} ({r.TargetName}, slot {r.Slot})" : $"{r.TargetName}, slot {r.Slot}")}";

    private void Set(DeployRoom r, string state, string message) { (r.State, r.Message, r.Changed) = (state, Clean(message)!, _now()); }

    private void Update(Deploy d, Action change) { lock (_gate) { change(); Save(d); } }

    /// <summary>A line for the person watching; not worth a write to disk.</summary>
    private void Tell(Deploy d, string state, string message) { lock (_gate) { if (!d.PauseRequested && !d.CancelRequested) (d.State, d.Message) = (state, Clean(message)!); } }

    private bool Asked(Deploy d) { lock (_gate) return d.PauseRequested || d.CancelRequested; }

    private void End(Deploy d, string state, string message)
    {
        (d.State, d.Message, d.Finished) = (state, Clean(message)!, _now());
        Save(d);
        for (var i = 0; i < d.Files.Count; i++) try { File.Delete(Path.Combine(_root, d.Id, $"{i}.bin")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private List<(string, byte[])> ReadFiles(Deploy d) => d.Files.Select((n, i) => (n, File.ReadAllBytes(Path.Combine(_root, d.Id, $"{i}.bin")))).ToList();

    // ------------------------------------------------------------------ the work. Each deploy has one task; a step that returns false has paused or ended it.

    private void Launch(Deploy d)
    {
        using (ExecutionContext.IsFlowSuppressed() ? default : ExecutionContext.SuppressFlow()) // what it does later isn't done by whoever's request started it
            _ = Task.Run(() => RunAsync(d, _stop.Token));
    }

    private async Task RunAsync(Deploy d, CancellationToken stop)
    {
        DeployRoom? room = null;
        try
        {
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    room = d.Rooms.FirstOrDefault(r => DeployRoomState.Busy(r.State));
                    if (room == null)
                    {
                        room = d.Rooms.FirstOrDefault(r => r.State == DeployRoomState.Queued);
                        if (room != null && d.CancelRequested) { End(d, DeployState.Cancelled, "Cancelled. The rooms still queued weren't touched."); return; }
                        if (room != null && d.PauseRequested) { (d.State, d.PauseRequested, d.Message) = (DeployState.Paused, false, "Paused. No room is half done."); Save(d); return; }
                        if (room == null)
                        {
                            var back = d.Rooms.Any(r => r.State is DeployRoomState.WentBack or DeployRoomState.Failed); // a restart between a room's failure and the end of the deploy
                            var kept = d.Rooms.Count(r => r.State == DeployRoomState.Kept);
                            End(d, back ? DeployState.Stopped : DeployState.Done, back ? "Stopped." : $"Finished: {d.Rooms.Count} room{(d.Rooms.Count == 1 ? "" : "s")} on the new program{(kept > 0 ? $", {kept} of them without a passed check" : "")}.");
                        }
                    }
                    if (room != null && d.Rooms.Any(r => r.State is DeployRoomState.WentBack or DeployRoomState.Failed)) { End(d, DeployState.Stopped, "Stopped because a room failed. The rooms still queued weren't touched."); return; }
                }
                if (room == null) { Say($"The deploy of {d.Program} {(d.State == DeployState.Done ? "finished" : "stopped")}: {d.Message}"); return; }
                var on = room.State switch
                {
                    DeployRoomState.Queued => await PrepareAsync(d, room, stop),
                    DeployRoomState.Loading => await LoadAsync(d, room, stop),
                    DeployRoomState.Starting => await StartingAsync(d, room, stop),
                    DeployRoomState.Checking => await CheckAsync(d, room, stop),
                    _ => await GoBackAsync(d, room, stop)
                };
                if (!on) return;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { } // OpenVP is stopping: the file says where to go on
        catch (Exception e)
        {
            // Before anything was loaded the room simply waits; afterwards a person has to say what to do with it.
            var why = e is DeployRemoteException or InvalidOperationException ? e.Message : $"Something went wrong: {e.Message}";
            try
            {
                if (room != null && DeployRoomState.Busy(room.State)) AskPerson(d, room, e is DeployRemoteException { NoAnswer: true } ? $"The target stopped answering while this room was {room.State}: {why} Nobody can tell how the room is." : why);
                else PauseNow(d, room == null ? why : $"{Where(room)}: {why} Nothing was changed there.");
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Say($"The deploy of {d.Program} paused: its state can't be saved ({x.Message})."); } // the state in memory is set; only the write failed
        }
    }

    private bool PauseNow(Deploy d, string why)
    {
        bool cancelled;
        lock (_gate)
        {
            cancelled = d.CancelRequested;
            (d.State, d.PauseRequested, d.Message) = (DeployState.Paused, false, Clean(why)!);
            if (cancelled) End(d, DeployState.Cancelled, "Cancelled. " + why); else Save(d);
        }
        Say($"The deploy of {d.Program} {(cancelled ? "was cancelled" : "paused")}: {why}");
        return false;
    }

    private bool AskPerson(Deploy d, DeployRoom r, string why)
    {
        lock (_gate) Set(r, DeployRoomState.Ask, why);
        return PauseNow(d, $"{Where(r)} needs a person: {why}");
    }

    private bool Fail(Deploy d, DeployRoom r, string state, string message)
    {
        lock (_gate)
        {
            Set(r, state, message);
            var left = d.Rooms.Count(x => x.State == DeployRoomState.Queued);
            End(d, DeployState.Stopped, $"Stopped at {Where(r)}: {message}{(left > 0 ? $" {left} more room{(left == 1 ? " wasn't" : "s weren't")} touched." : "")}");
        }
        Say($"The deploy of {d.Program} stopped at {Where(r)}: {message}");
        return false;
    }

    private bool Passed(Deploy d, DeployRoom r, string message)
    {
        Update(d, () => Set(r, DeployRoomState.Ok, message));
        Say($"Deployed {d.Program} to {Where(r)}: {message}");
        return !d.PauseAfterFirst || r != d.Rooms[0] || d.CancelRequested || PauseNow(d, "The first room passed. Have a look at it, then resume for the rest.");
    }

    private bool GoingBack(Deploy d, DeployRoom r, string why)
    {
        if (!r.CanGoBack) return Fail(d, r, DeployRoomState.Failed, why + " It had this version before the deploy, so there is nothing to go back to.");
        Update(d, () => { (r.BackReason, r.BackSent, r.BackTries, r.BackByPerson) = (Clean(why), false, 0, false); Set(r, DeployRoomState.GoingBack, why + " Going back to what was there before."); });
        return true;
    }

    private PushTarget Target(DeployRoom r)
    {
        var t = _targets.Get(r.TargetId) ?? throw new InvalidOperationException($"The target “{r.TargetName}” was removed.");
        return t.Url.Equals(r.Url, StringComparison.OrdinalIgnoreCase) ? t : throw new InvalidOperationException($"The address of “{r.TargetName}” was changed since this deploy started.");
    }

    /// <summary>Asks the target, again and again while it doesn't answer, for at most <see cref="DeployTimes.Silent"/>.</summary>
    private async Task<T> Reach<T>(DeployRoom r, Func<PushTarget, Task<T>> ask, CancellationToken stop)
    {
        var until = _now() + _times.Silent;
        while (true)
        {
            try { return await ask(Target(r)); }
            catch (DeployRemoteException e) when (e.NoAnswer && _now() < until) { }
            await _delay(_times.Retry, stop);
        }
    }

    private async Task Wait(Deploy d, TimeSpan t, CancellationToken stop)
    {
        Task wake;
        lock (_gate) { if (d.Wake.Task.IsCompleted) d.Wake = new(TaskCreationOptions.RunContinuationsAsynchronously); wake = d.PauseRequested || d.CancelRequested ? Task.CompletedTask : d.Wake.Task; }
        await Task.WhenAny(_delay(t, stop), wake);
        stop.ThrowIfCancellationRequested();
    }

    public static bool InQuietTime(string? from, string? to, TimeOnly now) => Clock(from) is not { } f || Clock(to) is not { } t || (f < t ? now >= f && now < t : now >= f || now < t);

    // Waits for the right moment, then notes what is in the slot and saves a snapshot of it. Nothing here changes the room.
    private async Task<bool> PrepareAsync(Deploy d, DeployRoom r, CancellationToken stop)
    {
        DateTimeOffset? silentSince = null;
        while (true)
        {
            if (Asked(d)) return true;
            if (WhyNot?.Invoke(d.Author) is { } lost)
            {
                PauseNow(d, $"{lost} Resume it to take it over. Nothing was changed in {Where(r)}.");
                try { LostAuthor?.Invoke(Get(d.Id) ?? d, lost); } catch (Exception) { /* a listener can't stop it */ }
                return false;
            }
            if (_now() - d.WaitingSince > _times.Forgotten) return PauseNow(d, $"It has been waiting for {Where(r)} for {(int)_times.Forgotten.TotalDays} days. Resume it if this is still the right program.");
            if (!InQuietTime(d.QuietFrom, d.QuietTo, TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(_now(), Zone).DateTime)))
            {
                Tell(d, DeployState.Waiting, $"Waiting for the quiet time ({d.QuietFrom} to {d.QuietTo}) before {Where(r)}.");
                await Wait(d, _times.WaitPoll, stop);
                continue;
            }
            var t = Target(r);
            try
            {
                var s = await _remote.SlotAsync(t, r.Slot, stop);
                if (TestSlotProblem(d.ByAssistant, d.TestSlotsOnly, s, r.Slot) is { } no) return PauseNow(d, $"{Where(r)}: {no}");
                var wait = s.LockedBy != null ? $"the slot is locked by {s.LockedBy}" : null;
                if (wait == null && d.IdleMinutes > 0 && await _remote.ChecksAsync(t, r.Slot, stop) is var c && (c.Busy || c.IdleMinutes < d.IdleMinutes))
                    wait = c.Busy ? "a room check is running there" : $"someone used it less than {d.IdleMinutes} minutes ago";
                if (wait != null)
                {
                    silentSince = null;
                    Tell(d, DeployState.Waiting, $"Waiting for {Where(r)}: {wait}.");
                    await Wait(d, _times.WaitPoll, stop);
                    continue;
                }
                var now = await _remote.VersionAsync(t, r.Slot, stop);
                if (now == d.Version && r.Loads > 0) { Update(d, () => { d.State = DeployState.Running; Set(r, DeployRoomState.Starting, "The program is in. Waiting until it runs."); }); return true; } // an earlier load got through after all
                if (now == d.Version && s.Running)
                {
                    Update(d, () => { d.State = DeployState.Running; r.AlreadyThere = true; r.Baseline = null; Set(r, DeployRoomState.Checking, "It already runs this version. Running its room checks."); });
                    return true;
                }
                if (r.Loads >= MaxLoads) return PauseNow(d, $"{Where(r)}: the program didn't get there in {MaxLoads} tries. Nothing was changed there.");
                Tell(d, DeployState.Running, $"Saving a snapshot of {Where(r)}.");
                var had = s.Program != null || now != null;
                var snapshot = had ? await _remote.SnapshotAsync(t, r.Slot, stop) : null;
                // The snapshot waited for any load already under way there, so look again at what it holds.
                if (await _remote.VersionAsync(t, r.Slot, stop) != now) { await Wait(d, _times.Retry, stop); continue; }
                Update(d, () =>
                {
                    (r.PreviousProgram, r.PreviousVersion, r.Snapshot, r.HadProgram, r.WasRunning) = (Clean(s.Program), now, snapshot, had, s.Running);
                    (r.Loads, r.LoadSent, r.LoadError, r.Baseline, d.State) = (r.Loads + 1, false, null, null, DeployState.Running);
                    d.Message = $"Working on {Where(r)}.";
                    Set(r, DeployRoomState.Loading, "Loading the program.");
                });
                return true;
            }
            catch (DeployRemoteException e) when (e.NoAnswer)
            {
                silentSince ??= _now();
                if (_now() - silentSince >= _times.Silent) return PauseNow(d, $"{Where(r)}: {e.Message} Nothing was changed there.");
                Tell(d, DeployState.Waiting, $"{Where(r)} doesn't answer. Trying again.");
                await Wait(d, _times.Retry, stop);
            }
        }
    }

    private async Task<bool> LoadAsync(Deploy d, DeployRoom r, CancellationToken stop)
    {
        DeployRemoteException? error = null;
        var send = !r.LoadSent;
        if (send)
        {
            if (Asked(d)) { Update(d, () => { r.Loads--; Set(r, DeployRoomState.Queued, ""); }); return true; }
            var files = ReadFiles(d);
            var t = Target(r);
            Update(d, () => r.LoadSent = true); // on disk before anything is sent: from here on the target is asked, not sent it again
            try { await _remote.LoadAsync(t, r.Slot, files, stop); }
            catch (DeployRemoteException e) { error = e; }
        }
        if (!send || error is { NoAnswer: true }) await _delay(_times.Settle, stop);
        var until = _now() + TimeSpan.FromMinutes(1);
        while (true)
        {
            var now = await Reach(r, t => _remote.VersionAsync(t, r.Slot, stop), stop);
            if (now == r.PreviousVersion && error is { NoAnswer: false, Status: not 422 })
            {
                if (error.Status != 423) return Fail(d, r, DeployRoomState.Failed, $"The target refused the program: {error.Message} Nothing was changed there.");
                Update(d, () => { r.Loads--; Set(r, DeployRoomState.Queued, ""); }); // locked a moment ago: wait for the lock
                return true;
            }
            if (now == d.Version)
            {
                Update(d, () => { r.LoadError = Clean(error?.Message); Set(r, DeployRoomState.Starting, "The program is in. Waiting until it runs."); });
                return true;
            }
            if (send && error == null) return AskPerson(d, r, "The target took the program, but its slot now holds other files than expected.");
            if (now == r.PreviousVersion)
            {
                Update(d, () => Set(r, DeployRoomState.Queued, "The program didn't get there. Trying again.")); // surely not loaded, so it may be sent again
                return true;
            }
            if (_now() >= until) return AskPerson(d, r, "Another program than expected is in the slot. Someone may have loaded one there.");
            await _delay(_times.Retry, stop);
        }
    }

    private const string Swapped = "Someone loaded another program there during the deploy.";

    private async Task<bool> StartingAsync(Deploy d, DeployRoom r, CancellationToken stop)
    {
        if (await Reach(r, t => _remote.VersionAsync(t, r.Slot, stop), stop) != d.Version) return AskPerson(d, r, Swapped);
        var began = _now();
        DateTimeOffset? since = null;
        while (true)
        {
            var s = await Reach(r, t => _remote.SlotAsync(t, r.Slot, stop), stop);
            var now = _now();
            if (s.Running)
            {
                since ??= now;
                if (now - since >= _times.Hold) { Update(d, () => Set(r, DeployRoomState.Checking, "It runs. Running its room checks.")); return true; }
            }
            else
            {
                since = null;
                if (now - began >= _times.Hold && s.State is nameof(SlotState.Error) or nameof(SlotState.Empty) || now - began >= _times.StartLimit)
                    return GoingBack(d, r, $"The new program doesn't run{((s.Error ?? r.LoadError) is { Length: > 0 } e ? $": {e.TrimEnd('.')}" : "")}.");
            }
            if (now - began >= _times.StartLimit) return GoingBack(d, r, "The new program doesn't keep running.");
            await _delay(_times.Poll, stop);
        }
    }

    private async Task<bool> CheckAsync(Deploy d, DeployRoom r, CancellationToken stop)
    {
        if (await Reach(r, t => _remote.VersionAsync(t, r.Slot, stop), stop) != d.Version) return AskPerson(d, r, Swapped);
        DateTimeOffset? until = null;
        var starts = 0;
        List<RemoteCheck> checks, fresh;
        while (true)
        {
            RemoteChecks c;
            try { c = await Reach(r, t => _remote.ChecksAsync(t, r.Slot, stop), stop); }
            catch (DeployRemoteException e) when (!e.NoAnswer) { return AskPerson(d, r, $"It couldn't be tested: {e.Message}"); }
            checks = c.Enabled.ToList();
            if (checks.Count == 0) return AskPerson(d, r, "It couldn't be tested: the slot has no room check that is switched on.");
            until ??= _now() + TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(checks.Sum(x => x.TimeoutSeconds));
            fresh = r.Baseline is { } was ? checks.Where(x => x.LatestId != null && x.LatestId != was.GetValueOrDefault(x.Id)).ToList() : [];
            if (!c.Busy)
            {
                if (fresh.Count > 0 || starts >= 3) break;
                Update(d, () => r.Baseline = checks.Where(x => x.LatestId != null).ToDictionary(x => x.Id, x => x.LatestId!));
                try { await _remote.RunChecksAsync(Target(r), r.Slot, stop); starts++; }
                catch (DeployRemoteException e) when (e.NoAnswer || e.Status == 409) { } // 409: something else is running there just now
                catch (DeployRemoteException e) { return AskPerson(d, r, $"It couldn't be tested: {e.Message}"); }
            }
            if (_now() >= until) break;
            await _delay(_times.Poll, stop);
        }
        // The results count only for this program, still running.
        if (await Reach(r, t => _remote.VersionAsync(t, r.Slot, stop), stop) != d.Version) return AskPerson(d, r, Swapped);
        if (fresh.FirstOrDefault(x => x.Status == RoomHealth.Red) is { } red) return GoingBack(d, r, $"The room check “{red.Name}” failed: {red.Reason?.TrimEnd('.')}.");
        var s = await Reach(r, t => _remote.SlotAsync(t, r.Slot, stop), stop);
        if (!s.Running) return GoingBack(d, r, $"The new program stopped during its room check{(s.Error is { Length: > 0 } e2 ? $": {e2.TrimEnd('.')}" : "")}.");
        if (checks.FirstOrDefault(x => !fresh.Contains(x)) is { } missed) return AskPerson(d, r, $"The room check “{missed.Name}” didn't run.");
        if (fresh.FirstOrDefault(x => x.Status != RoomHealth.Green) is { } amber) return AskPerson(d, r, $"The room check “{amber.Name}” couldn't be done: {amber.Reason}");
        return Passed(d, r, checks.Count == 1 ? $"The room check “{checks[0].Name}” passed." : $"All {checks.Count} room checks passed.");
    }

    private async Task<bool> GoBackAsync(Deploy d, DeployRoom r, CancellationToken stop)
    {
        var why = r.BackReason ?? "";
        async Task<bool> IsBack()
        {
            if (!r.HadProgram) return (await Reach(r, t => _remote.SlotAsync(t, r.Slot, stop), stop)).State == nameof(SlotState.Empty);
            return r.PreviousVersion != null && r.PreviousVersion != d.Version && await Reach(r, t => _remote.VersionAsync(t, r.Slot, stop), stop) == r.PreviousVersion;
        }
        var recovering = r.BackSent;
        if (recovering) await _delay(_times.Settle, stop);
        if (!recovering || !await IsBack())
        {
            if ((await Reach(r, t => _remote.SlotAsync(t, r.Slot, stop), stop)).LockedBy is { } by) return AskPerson(d, r, $"{why} It didn't go back because {by} locked the slot.");
            if (!recovering && !r.BackByPerson && await Reach(r, t => _remote.VersionAsync(t, r.Slot, stop), stop) != d.Version) return AskPerson(d, r, $"{why} It didn't go back: {Swapped}");
            Update(d, () => { r.BackSent = true; r.BackTries++; });
            try
            {
                var t = Target(r);
                if (!r.HadProgram) await _remote.UnloadAsync(t, r.Slot, stop);
                else
                {
                    try { await _remote.RestoreAsync(t, r.Slot, r.Snapshot!, r.WasRunning, stop); }
                    catch (DeployRemoteException e) when (e.Status == 404 && r.PreviousVersion != null) { await _remote.LoadVersionAsync(t, r.Slot, r.PreviousVersion, r.WasRunning, stop); } // the snapshot is gone; the version is kept longer
                }
            }
            catch (DeployRemoteException e) when (e.NoAnswer && r.BackTries < MaxLoads) { return true; } // comes back here and asks the target first
            catch (DeployRemoteException e) { return Fail(d, r, DeployRoomState.Failed, $"{why} Going back failed too: {e.Message} Someone has to look at this room."); }
        }
        var until = _now() + _times.StartLimit;
        while (r.WasRunning)
        {
            var s = await Reach(r, t => _remote.SlotAsync(t, r.Slot, stop), stop);
            if (s.Running) break;
            if (_now() >= until || s.State == nameof(SlotState.Error)) return Fail(d, r, DeployRoomState.Failed, $"{why} It went back, but the earlier program doesn't run now. Someone has to look at this room.");
            await _delay(_times.Poll, stop);
        }
        return Fail(d, r, DeployRoomState.WentBack, $"{why} {(r.HadProgram ? $"It is back on {r.PreviousProgram ?? "the earlier program"}{(r.WasRunning ? "" : ", stopped as before")}." : "The slot is empty again.")}");
    }
}
