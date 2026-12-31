using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Hub;

/// <summary>What to do at many sites.</summary>
/// <param name="What"><see cref="FleetRuns.Health"/> (reads), <see cref="FleetRuns.Check"/> (a saved room check, by its name) or <see cref="FleetRuns.Suite"/> (a test suite's JSON).</param>
/// <param name="Sites">Sites ("torys") and rooms ("torys:2"). Null or empty: every site, only for a health read.</param>
/// <param name="AtOnce">How many sites at the same time. Rooms of one site take turns.</param>
/// <param name="TimeoutSeconds">The longest one site may take, all its rooms together.</param>
public sealed record FleetRunRequest(string? What = null, IReadOnlyList<string>? Sites = null, string? Check = null, string? Suite = null, int? AtOnce = null, int? TimeoutSeconds = null);

/// <summary>One room's line in the table. Only a room that answered can be red, amber or green.</summary>
/// <param name="Status">red, unknown, amber or green.</param>
/// <param name="Outcome">answered, offline, refused (the site said no, or the call failed there), skipped (nothing was run), timeout, cancelled or noAnswer (it may have been done).</param>
/// <param name="Reason">In words; from the site, so data.</param>
/// <param name="RunId">The room check's result at the site, for get_health_run.</param>
public sealed record FleetRunRow(string Site, string SiteName, int? Slot, string? Room, string? Program, string Status, string Outcome, string Reason, string? LastChecked = null, int? Passed = null, int? Failed = null, string? RunId = null)
{
    public const string Answered = "answered", Offline = "offline", Refused = "refused", Skipped = "skipped", TimedOut = "timeout", Cancelled = "cancelled", NoAnswer = "noAnswer";
}

public sealed record FleetRunSummary(int Rooms, int Red, int Unknown, int Amber, int Green);

/// <param name="State">running, done or cancelled.</param>
/// <param name="Rows">Worst first, at most as many as asked for; <paramref name="Summary"/> counts all.</param>
/// <param name="Drift">What isn't the same in rooms with the same program (docs/fleet-runs.md); <paramref name="Differences"/> counts all.</param>
public sealed record FleetRunView(string Id, string What, string? Name, string By, string State, DateTimeOffset Started, DateTimeOffset? Finished, int Sites, int SitesDone, int AtOnce, int TimeoutSeconds,
    FleetRunSummary Summary, IReadOnlyList<FleetRunRow>? Rows = null, int Differences = 0, IReadOnlyList<FleetDifference>? Drift = null);

/// <summary>
/// Fleet runs (docs/fleet-runs.md): one request that reads the health, or runs a room check or a test suite, at many sites through their links. It only calls tools the sites already
/// have, as the person who asked, so each site's access limit, shared slots, "Allow AI testing", locks and live blocks decide there as for a single call. Nothing is retried.
/// Runs are kept in memory only.
/// </summary>
public sealed class FleetRuns(HubStore store, Func<string, HubSiteReport?> online, Func<HubSite, HubPerson, string, JsonElement, TimeSpan, CancellationToken, Task<HubReply>> call,
    AuditLog audit, FleetStore? fleet = null, Func<DateTimeOffset>? clock = null) : IDisposable
{
    public const string Health = "health", Check = "check", Suite = "suite";
    public const int MaxTargets = 1000, MaxAtOnce = 20, DefaultAtOnce = 5, MaxTimeout = 1800, MaxRunning = 5, MaxRunningEach = 2, Keep = 20, MaxRows = 500, MaxSuiteChars = 512 * 1024;

    /// <summary>How long one call waits for a room check before it is asked after, and how often. A site waits at most 240 s.</summary>
    public int CheckWaitSeconds { get; set; } = 240;
    public TimeSpan Poll { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The hub's admin, who isn't one of its people. Operator is enough for a check; what a site allows still counts.</summary>
    public static readonly HubPerson Admin = new() { Id = "", Name = "Hub admin", Scope = "operator" };

    private sealed record Target(HubSite Site, IReadOnlyList<int>? Slots);

    private sealed class Run
    {
        public required string Id, What; public string? Name, CheckName, SuiteText; public required HubPerson By; public string Ip = "";
        public required IReadOnlyList<Target> Targets; public int AtOnce, Timeout;
        public DateTimeOffset Started; public DateTimeOffset? Finished; public bool CancelAsked; public int SitesDone;
        public readonly List<FleetRunRow> Rows = new(); public readonly List<FleetFact> Facts = new();
        public readonly CancellationTokenSource Cts = new(); public Task Task = Task.CompletedTask;
    }

    /// <summary>Why a room has no result.</summary>
    private sealed class Stop(string outcome, string message) : Exception(message) { public string Outcome => outcome; }

    private readonly object _gate = new();
    private readonly List<Run> _runs = new();
    private bool _disposed;
    private DateTimeOffset Now => (clock ?? (() => DateTimeOffset.UtcNow))();

    // ------------------------------------------------------------------ starting, looking, stopping

    /// <summary>Starts a run and returns at once. Throws <see cref="ArgumentException"/> when it can't be started; then nothing was sent anywhere.</summary>
    public FleetRunView Start(HubPerson who, string ip, FleetRunRequest q)
    {
        var what = string.IsNullOrWhiteSpace(q.What) ? Health : q.What.Trim().ToLowerInvariant();
        if (what is not (Health or Check or Suite)) throw new ArgumentException("“what” is health, check or suite.");
        if (what != Health && who.Level == Scope.ReadOnly)
        {
            audit.Add("hub.denied", $"Fleet run ({what}): {who.Name} is read-only", who.Name, ip);
            throw new ArgumentException("Your access on this hub is read-only, so you can only read the rooms' health. The hub's admin can change that. Nothing was sent.");
        }
        var atOnce = q.AtOnce ?? DefaultAtOnce; var timeout = q.TimeoutSeconds ?? (what == Health ? 60 : 600);
        if (atOnce is < 1 or > MaxAtOnce) throw new ArgumentException($"1 to {MaxAtOnce} sites can be done at once.");
        if (timeout is < 1 or > MaxTimeout) throw new ArgumentException($"The time limit for a site is 1 to {MaxTimeout} seconds.");
        var targets = Targets(who, what, q.Sites);
        string? name = null, suite = null;
        if (what == Check)
        {
            name = FleetReport.Text(q.Check, FleetReport.MaxName);
            if (name == null) throw new ArgumentException("Say which room check with its name, as list_room_checks shows it at the sites. Nothing was sent.");
        }
        else if (what == Suite) (name, suite) = ReadSuite(q.Suite);

        var run = new Run
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant(), What = what, Name = name, CheckName = what == Check ? q.Check!.Trim() : null, SuiteText = suite, By = who, Ip = ip,
            Targets = targets, AtOnce = atOnce, Timeout = timeout, Started = Now
        };
        lock (_gate)
        {
            if (_disposed) throw new ArgumentException("The hub is stopping.");
            var going = _runs.Where(r => r.Finished == null).ToList();
            if (going.Count >= MaxRunning || going.Count(r => r.By.Id == who.Id) >= MaxRunningEach) throw new ArgumentException("Too many fleet runs are going. Wait for one to end, or cancel it. Nothing was sent.");
            while (_runs.Count >= Keep && _runs.FirstOrDefault(r => r.Finished != null) is { } old) _runs.Remove(old);
            _runs.Add(run);
        }
        audit.Add("hub.fleet", $"Fleet run {run.Id}: {Title(run)} at {targets.Count} {(targets.Count == 1 ? "site" : "sites")}", who.Name, ip);
        run.Task = Task.Run(() => GoAsync(run));
        return View(run, 0);
    }

    private static string Title(Run r) => r.What switch { Check => $"room check “{r.Name}”", Suite => $"test suite “{r.Name}”", _ => "health read" };

    private static (string Name, string Json) ReadSuite(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new ArgumentException("Give the test suite as JSON. Nothing was sent.");
        if (json.Length > MaxSuiteChars) throw new ArgumentException($"The suite is too large ({MaxSuiteChars / 1024} KB at most). Nothing was sent.");
        TestSuite s;
        try { s = TestSuite.Parse(json); } catch (TestSuiteFormatException e) { throw new ArgumentException(e.Message + " Nothing was sent."); }
        if (s.Environment == SuiteEnvironments.SimName) throw new ArgumentException(SuiteEnvironments.NotInARoom + " Nothing was sent.");
        var v = TestSuiteValidator.Validate(s, null);
        if (!v.Valid) throw new ArgumentException("The suite has problems (validate_test_suite lists them). Nothing was sent.");
        if (s.Panels.Count > 0) throw new ArgumentException("A suite that loads panel projects (\"panels\") can't run through the hub. Nothing was sent.");
        if (s.Live == null && QuietCheck.WhyNotQuiet(s) != null)
            throw new ArgumentException("This suite does things in the rooms and has no \"live\" block, so nothing would keep it out of a room in use or limit the volume. Add one to run it at many sites. Nothing was sent.");
        return (FleetReport.Text(s.Name, FleetReport.MaxName) ?? "Test suite", json);
    }

    /// <summary>The sites asked for, each once with its rooms. One wrong name refuses everything: a run on "almost" the right buildings is worse than none.</summary>
    private List<Target> Targets(HubPerson who, string what, IReadOnlyList<string>? asked)
    {
        if (asked is not { Count: > 0 })
        {
            if (what != Health) throw new ArgumentException("Name the sites: a run that does something needs each site or room by its id. Nothing was sent.");
            var all = store.Sites().Where(s => who.CanUse(s.Id)).Select(s => new Target(s, null)).ToList();
            return all.Count > 0 ? all : throw new ArgumentException("There are no sites you may use.");
        }
        if (asked.Count > MaxTargets) throw new ArgumentException($"At most {MaxTargets} sites and rooms fit in one run. Nothing was sent.");
        var found = new Dictionary<string, (HubSite Site, SortedSet<int>? Slots)>(StringComparer.Ordinal);
        foreach (var a in asked)
        {
            var text = a?.Trim() ?? ""; int? slot = null;
            var site = store.FindSite(text);
            if (site == null && text.LastIndexOf(':') is > 0 and var i && int.TryParse(text[(i + 1)..], System.Globalization.NumberStyles.None, null, out var n) && n is >= 1 and <= 1000) (site, slot) = (store.FindSite(text[..i]), n);
            if (site == null || !who.CanUse(site.Id)) throw new ArgumentException($"There's no site “{FleetReport.Text(text, 80)}” that you may use. Take the ids from list_sites. Nothing was sent.");
            if (slot == null && what == Suite) throw new ArgumentException($"Say which room of {site.Name} with its slot, like {site.Id}:1. A suite fits one program, so it isn't run in every room. Nothing was sent.");
            var had = found.TryGetValue(site.Id, out var f);
            if (slot == null) found[site.Id] = (site, null);
            else if (!had) found[site.Id] = (site, [slot.Value]);
            else f.Slots?.Add(slot.Value);
        }
        return found.Values.Select(f => new Target(f.Site, f.Slots?.ToList())).ToList();
    }

    /// <summary>The run, if it is this person's; <paramref name="who"/> null is the hub's admin, who sees all.</summary>
    private Run? Find(HubPerson? who, string? id) { lock (_gate) return _runs.FirstOrDefault(r => r.Id == id?.Trim() && (who == null || r.By.Id == who.Id)); }

    public FleetRunView? Get(HubPerson? who, string? id, int limit = 200) => Find(who, id) is { } r ? View(r, limit) : null;

    /// <summary>The runs, newest first, without their tables.</summary>
    public IReadOnlyList<FleetRunView> List(HubPerson? who)
    {
        List<Run> all;
        lock (_gate) all = _runs.Where(r => who == null || r.By.Id == who.Id).Reverse().ToList();
        return all.Select(r => View(r, 0)).ToList();
    }

    /// <summary>Waits for the run to end, at most this long, and returns how it stands.</summary>
    public async Task<FleetRunView?> WaitAsync(HubPerson? who, string id, TimeSpan time, int limit, CancellationToken ct)
    {
        if (Find(who, id) is not { } r) return null;
        try { await r.Task.WaitAsync(time, ct); } catch (TimeoutException) { }
        return View(r, limit);
    }

    /// <summary>Stops a run: sites not yet called aren't, and a check that is running is stopped by its site, which then runs its clean-up steps.</summary>
    public FleetRunView? Cancel(HubPerson? who, string? id, string by, string ip)
    {
        if (Find(who, id) is not { } r) return null;
        lock (_gate)
        {
            if (r.Finished != null || r.CancelAsked) return View(r, 0);
            r.CancelAsked = true;
        }
        audit.Add("hub.fleet", $"Fleet run {r.Id} was cancelled", by, ip);
        r.Cts.Cancel();
        return View(r, 0);
    }

    public void Dispose()
    {
        List<Run> going;
        lock (_gate) { _disposed = true; going = _runs.Where(r => r.Finished == null).ToList(); foreach (var r in going) r.CancelAsked = true; }
        foreach (var r in going) r.Cts.Cancel();
    }

    private static int Rank(string status) => status switch { RoomHealth.Red => 0, FleetBoard.Unknown => 1, RoomHealth.Amber => 2, _ => 3 };

    /// <param name="limit">Rows and differences to include; 0 leaves the tables out.</param>
    private FleetRunView View(Run r, int limit)
    {
        lock (_gate)
        {
            int N(string s) => r.Rows.Count(x => x.Status == s);
            limit = Math.Clamp(limit, 0, MaxRows);
            // While sites are still answering, "most rooms" can change with every answer.
            var drift = r.Finished == null ? [] : FleetDrift.Find(r.Facts);
            return new FleetRunView(r.Id, r.What, r.Name, r.By.Name, r.Finished == null ? "running" : r.CancelAsked ? "cancelled" : "done", r.Started, r.Finished, r.Targets.Count, r.SitesDone, r.AtOnce, r.Timeout,
                new FleetRunSummary(r.Rows.Count, N(RoomHealth.Red), N(FleetBoard.Unknown), N(RoomHealth.Amber), N(RoomHealth.Green)),
                limit == 0 ? null : r.Rows.OrderBy(x => Rank(x.Status)).ThenBy(x => x.SiteName, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Slot ?? 0).Take(limit).ToList(), drift.Count, limit == 0 ? null : drift.Take(limit).ToList());
        }
    }

    // ------------------------------------------------------------------ the work

    private async Task GoAsync(Run run)
    {
        try
        {
            await Parallel.ForEachAsync(run.Targets, new ParallelOptions { MaxDegreeOfParallelism = run.AtOnce }, async (t, _) =>
            {
                using var at = new AtSite(this, run, t);
                try { await at.GoAsync(); }
                catch (Exception e) { at.Fail(e is Stop s ? s : new Stop(FleetRunRow.NoAnswer, "The hub couldn't read what the site answered.")); }
                lock (_gate) { run.Rows.AddRange(at.Rows); run.Facts.AddRange(at.Facts); run.SitesDone++; }
                if (at.Calls > 0) audit.Add("hub.call", $"Fleet run {run.Id} at {t.Site.Name}: {at.Calls} calls", run.By.Name, run.Ip);
            });
        }
        finally { lock (_gate) { run.Finished = Now; run.SuiteText = null; } }
        var s = View(run, 0).Summary;
        audit.Add("hub.fleet", $"Fleet run {run.Id} ended: {s.Green} good, {s.Red} failed, {s.Amber} not tested, {s.Unknown} unknown", run.By.Name, run.Ip);
    }

    /// <summary>One site's part of a run, a room at a time.</summary>
    private sealed class AtSite : IDisposable
    {
        private readonly FleetRuns _o; private readonly Run _run; private readonly Target _t; private readonly CancellationTokenSource _cts;
        private readonly HubSiteReport? _on; private readonly Stopwatch _time = Stopwatch.StartNew();
        private Stop? _dead;   // the link was lost during a call: the rest of this site isn't tried
        public readonly List<FleetRunRow> Rows = new(); public readonly List<FleetFact> Facts = new();
        public int Calls { get; private set; }

        public AtSite(FleetRuns o, Run run, Target t)
        {
            (_o, _run, _t) = (o, run, t);
            _cts = CancellationTokenSource.CreateLinkedTokenSource(run.Cts.Token); _cts.CancelAfter(TimeSpan.FromSeconds(run.Timeout));
            _on = o.OnlineNow(t.Site.Id);
        }
        public void Dispose() => _cts.Dispose();

        private Stop Ended(bool sent) => _run.Cts.IsCancellationRequested
            ? new Stop(FleetRunRow.Cancelled, sent ? "The run was cancelled while this was going, so the site was told to stop. It may have been done partly: look at the room before you repeat it." : "The run was cancelled before this. Nothing was sent.")
            : new Stop(FleetRunRow.TimedOut, sent ? $"The site didn't finish within {_run.Timeout} s, so it was told to stop. It may have been done partly: look at the room before you repeat it." : $"The site's {_run.Timeout} s were used up before this. Nothing was sent.");

        private static Stop Offline(HubSite site) =>
            new(FleetRunRow.Offline, site.LastSeen is { } seen ? $"The site is offline. Last seen {seen.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Nothing was sent." : "The site has never connected. Nothing was sent.");

        /// <summary>Calls one tool and returns its answer, or throws <see cref="Stop"/>. The person's access is looked up every time, so taking it away works during a run too.</summary>
        /// <param name="acts">It does something in the room. Reads are sent with read-only access.</param>
        private async Task<JsonElement> Call(string tool, object args, bool acts = false, CancellationToken? token = null)
        {
            var ct = token ?? _cts.Token;
            if (_dead != null) throw new Stop(FleetRunRow.NoAnswer, "The connection was lost at an earlier room of this site. Nothing was sent.");
            if (ct.IsCancellationRequested) throw Ended(false);
            var who = _run.By.Id.Length == 0 ? _run.By : _o.PersonNow(_run.By.Id);
            if (_o.SiteNow(_t.Site.Id) is not { } site || who == null || !who.CanUse(site.Id) || acts && who.Level == Scope.ReadOnly) throw new Stop(FleetRunRow.Refused, "The access to this site was taken away. Nothing was sent.");
            if (_o.OnlineNow(site.Id) == null) throw Offline(site);
            Calls++;
            HubReply r;
            // The site's own time limit ends the call, so this one only has to be longer.
            try { r = await _o.Send(site, acts ? who : who with { Scope = "read-only" }, tool, JsonSerializer.SerializeToElement(args, HubLink.Json), TimeSpan.FromSeconds(MaxTimeout + 60), ct); }
            catch (OperationCanceledException)
            {
                if (acts) _o.Log(_run, site, tool, args, "stopped");
                throw Ended(true);
            }
            var (body, error) = Read(r);
            if (acts) _o.Log(_run, site, tool, args, error == null ? "ok" : r.Body == null ? error : "refused or failed at the site");
            if (error == null) return body;
            var stop = new Stop(r.Body == null ? FleetRunRow.NoAnswer : FleetRunRow.Refused, error);
            if (r.Body == null) _dead = stop;
            throw stop;
        }

        private static (JsonElement Body, string? Error) Read(HubReply r)
        {
            if (r.Body is not { ValueKind: JsonValueKind.Object } b) return (default, FleetReport.Text(r.Error, 500) ?? "The site sent no answer.");
            var text = b.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array ? string.Concat(c.EnumerateArray().Select(x => Str(x, "text"))) : "";
            // The MCP library's own words in front of the site's reason.
            if (text.StartsWith("An error occurred invoking '", StringComparison.Ordinal) && text.IndexOf("': ", StringComparison.Ordinal) is > 0 and var i) text = text[(i + 3)..];
            if (b.TryGetProperty("isError", out var e) && e.ValueKind == JsonValueKind.True) return (default, FleetReport.Text(text, 500) ?? "The site refused.");
            try { using var d = JsonDocument.Parse(text); return (d.RootElement.Clone(), null); }
            catch (JsonException) { return (default, "The site sent an answer this hub can't read."); }
        }

        private (string? Name, string? Program) Known(int slot) => _on?.Programs.FirstOrDefault(p => p.Slot == slot) is { } p ? (Clean(p.Name), Clean(p.Program))
            : _o.Heard(_t.Site.Id)?.Report?.Rooms?.FirstOrDefault(r => r.Slot == slot) is { } h ? (h.Name, h.Program) : (null, null);
        private static string? Clean(string? s) => FleetReport.Text(s, FleetReport.MaxName);

        private FleetRunRow Row(int? slot, string status, string outcome, string reason)
        {
            var (name, program) = slot is { } n ? Known(n) : (null, null);
            return new FleetRunRow(_t.Site.Id, _t.Site.Name, slot, name, program, status, outcome, FleetReport.Text(reason, 500) ?? "");
        }
        private void NoResult(int? slot, Stop s) => Rows.Add(Row(slot, FleetBoard.Unknown, s.Outcome, s.Message));

        /// <summary>Puts down why, for every room that was asked for and has no line yet, or for the site as a whole.</summary>
        public void Fail(Stop s)
        {
            if (_t.Slots is { } l) foreach (var n in l.Where(n => Rows.All(r => r.Slot != n)).ToList()) NoResult(n, s);
            else if (Rows.Count == 0) NoResult(null, s);
        }

        public async Task GoAsync()
        {
            if (_run.Cts.IsCancellationRequested) throw Ended(false);
            if (_on == null) throw Offline(_o.SiteNow(_t.Site.Id) ?? _t.Site);
            if (_run.What == Health) await ReadHealth();
            else if (_run.What == Check) await RunChecks();
            else foreach (var n in _t.Slots!) await Room(n, () => RunSuite(n));
        }

        private async Task Room(int slot, Func<Task<FleetRunRow>> work)
        {
            FleetRunRow row;
            try { row = await work(); }
            catch (Stop s) { NoResult(slot, s); return; }
            // The settings, for the comparison. The result counts without them.
            JsonElement? now = null;
            if (row.Outcome == FleetRunRow.Answered) try { now = await Call("get_slot", new { slot }); } catch (Stop) { }
            Rows.Add(row);
            if (now is { } s2) Compare(row, s2);
        }

        // -------------------------------------------------------------- reading

        private async Task ReadHealth()
        {
            var a = await Call("get_room_health", new { });
            var rooms = Items(a, "slots").Where(r => Int(r, "slot") != null).DistinctBy(r => Int(r, "slot")).Take(FleetReport.MaxRooms).ToDictionary(r => Int(r, "slot")!.Value);
            if (_t.Slots == null && rooms.Count == 0) { Rows.Add(Row(null, RoomHealth.Amber, FleetRunRow.Answered, "No program is loaded in the slots this site shares.")); SiteFacts(); return; }
            foreach (var n in _t.Slots ?? rooms.Keys.Order().ToList())
            {
                if (!rooms.TryGetValue(n, out var r)) { NoResult(n, new Stop(FleetRunRow.Skipped, "The site shows no room in this slot: it is empty or not shared with the hub.")); continue; }
                JsonElement s;
                // A room is only called good when its program was seen running too.
                try { s = await Call("get_slot", new { slot = n }); } catch (Stop x) { NoResult(n, x); continue; }
                var st = Str(r, "status") is RoomHealth.Green or RoomHealth.Red ? Str(r, "status")! : RoomHealth.Amber;
                var why = Str(r, "reason") ?? ""; var state = Str(s, "state");
                var silent = FreshRoom(n)?.Devices?.Where(d => d.State == FleetDevice.NotAnswering).Select(d => $"“{d.Name}”").Take(3).ToList() ?? [];
                if (state == nameof(SlotState.Error)) (st, why) = (RoomHealth.Red, "The program stopped with an error." + (st == RoomHealth.Red ? " " + why : ""));
                else if (silent.Count > 0) (st, why) = (RoomHealth.Red, $"Not answering: {string.Join(", ", silent)}." + (st == RoomHealth.Red ? " " + why : ""));
                else if (state != nameof(SlotState.Running) && st != RoomHealth.Red) (st, why) = (RoomHealth.Amber, state is nameof(SlotState.Empty) ? "No program is loaded." : "The program isn't running.");
                var row = Row(n, st, FleetRunRow.Answered, why) with { LastChecked = Clean(Str(r, "lastTested")) };
                row = row with { Room = row.Room ?? Clean(Str(r, "slotName")), Program = Clean(Str(s, "program")) ?? row.Program };
                Rows.Add(row); Compare(row, s);
            }
        }

        /// <summary>The room as the site last reported it over the present link, or null when that is too old to count.</summary>
        private FleetRoom? FreshRoom(int slot) => _on != null && _o.Heard(_t.Site.Id) is { Newer: false, Report.Rooms: { } rooms } h && h.Received >= _on.Since && _o.Now - h.Received <= FleetBoard.OldAfter ? rooms.FirstOrDefault(r => r.Slot == slot) : null;

        // -------------------------------------------------------------- running

        private async Task RunChecks()
        {
            var any = false; Stop? failed = null;
            foreach (var n in _t.Slots ?? _on?.Programs.Where(p => p.Program != null).Select(p => p.Slot).Distinct().Order().ToList() ?? [])
            {
                List<JsonElement> named;
                try { named = Items(await Call("list_room_checks", new { slot = n }), "checks").Where(c => string.Equals(Str(c, "name")?.Trim(), _run.CheckName, StringComparison.OrdinalIgnoreCase)).ToList(); }
                catch (Stop s) { if (_t.Slots != null) NoResult(n, s); else failed = s; continue; }
                if (named.Count == 0 && _t.Slots == null) continue;
                any = true;
                var c = named.FirstOrDefault();
                var why = named.Count == 0 ? $"This room has no check called “{_run.Name}”." : named.Count > 1 ? $"This room has {named.Count} checks called “{_run.Name}”." : Str(c, "id") == null ? "The site's list of checks can't be read."
                    : !True(c, "enabled") ? "The check is switched off here."
                    : !(c.TryGetProperty("presses", out var p) && p.ValueKind == JsonValueKind.False) && !(c.TryGetProperty("live", out var l) && l.ValueKind == JsonValueKind.Object)
                        ? "The check does things in the room and has no \"live\" block, so nothing would keep it out of a room in use. It isn't run from here." : null;
                if (why != null) { NoResult(n, new Stop(FleetRunRow.Skipped, why + " Nothing was run.")); continue; }
                await Room(n, () => RunCheck(n, Str(c, "id")!));
            }
            if (failed != null) NoResult(null, failed);   // some rooms couldn't even be asked for their checks
            else if (!any && _t.Slots == null) NoResult(null, new Stop(FleetRunRow.Skipped, $"No room at this site has a check called “{_run.Name}”. Nothing was run."));
        }

        private async Task<FleetRunRow> RunCheck(int slot, string checkId)
        {
            var r = await Call("run_room_check", new { slot, checkId, waitSeconds = _o.CheckWaitSeconds }, acts: true);
            if (True(r, "running")) r = await Follow(slot, checkId);
            var st = Str(r, "status");
            return Row(slot, st is RoomHealth.Green or RoomHealth.Red ? st : RoomHealth.Amber, FleetRunRow.Answered, Str(r, "reason") ?? "")
                with { LastChecked = Clean(Str(r, "finished")), Passed = Int(r, "passed"), Failed = Int(r, "failed"), RunId = Clean(Str(r, "id")) };
        }

        /// <summary>A long check goes on at the site after its call has answered. Asks until it is done; when the time is up or the run is cancelled, stops it, but only if it is still this one.</summary>
        private async Task<JsonElement> Follow(int slot, string checkId)
        {
            string? started = null;
            JsonElement? Going(JsonElement h) => Items(h, "slots").FirstOrDefault() is { ValueKind: JsonValueKind.Object } s && s.TryGetProperty("running", out var g) && g.ValueKind == JsonValueKind.Object && Str(g, "checkId") == checkId ? g : null;
            try
            {
                while (true)
                {
                    if (Going(await Call("get_room_health", new { slot })) is not { } g || started != null && Str(g, "started") != started) break;
                    started ??= Str(g, "started");
                    try { await Task.Delay(_o.Poll, _cts.Token); } catch (OperationCanceledException) { throw Ended(true); }
                }
                var runs = Items(await Call("get_health_run", new { slot, checkId, limit = 5 }), "runs");
                return runs.FirstOrDefault(x => Str(x, "trigger") == RoomCheckRequest.Mcp) is { ValueKind: JsonValueKind.Object } done ? done : throw new Stop(FleetRunRow.NoAnswer, "The check ended, but its result couldn't be found at the site.");
            }
            catch (Stop s) when (s.Outcome is FleetRunRow.TimedOut or FleetRunRow.Cancelled)
            {
                using var brief = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    if (Going(await Call("get_room_health", new { slot }, token: brief.Token)) is { } g && (started == null || Str(g, "started") == started)) await Call("cancel_room_check", new { slot }, acts: true, token: brief.Token);
                }
                catch (Stop) { throw new Stop(s.Outcome, "The time was up or the run was cancelled, but the site couldn't be told to stop. The check may still be running there: look at the room."); }
                throw Ended(true);
            }
        }

        private async Task<FleetRunRow> RunSuite(int slot)
        {
            var left = Math.Max(1, _run.Timeout - (int)_time.Elapsed.TotalSeconds);
            var a = await Call("run_test_suite", new { slot, suite = _run.SuiteText, timeoutSeconds = left }, acts: true);
            var r = a.TryGetProperty("result", out var x) && x.ValueKind == JsonValueKind.Object ? x : default;
            var tests = Items(r, "tests").ToList();
            var bad = tests.Where(t => Str(t, "status") is TestStatus.Fail or TestStatus.Error).Select(t => $"“{Clean(Str(t, "name"))}”").ToList();
            var left2 = Items(r, "teardownFailures").Any() ? " Clean-up steps failed too: the room may not be back to normal." : "";
            var (st, why) = Str(a, "outcome") switch
            {
                "PASSED" when Str(r, "workaround") is { } around => (RoomHealth.Amber, $"The tests passed, but the room is running with a workaround: {around}. That says nothing about what it replaces."),
                "PASSED" => (RoomHealth.Green, tests.Count == 1 ? "The test passed." : $"All {tests.Count} tests passed."),
                "FAILED" => (RoomHealth.Red, (bad.Count > 0 ? $"{bad.Count} of {tests.Count} tests failed: {string.Join(", ", bad.Take(3))}{(bad.Count > 3 ? ", …" : "")}." : "The run failed.") + left2),
                "ABORTED" => (RoomHealth.Amber, "It couldn't be tested: " + (Str(r, "aborted") ?? "the room was in use.")),
                _ => (RoomHealth.Amber, "It couldn't be tested: " + (Str(r, "error") ?? "the suite didn't run."))
            };
            return Row(slot, st, FleetRunRow.Answered, why) with { LastChecked = _o.Now.ToString("o"), Passed = Int(r, "passedCount"), Failed = Int(r, "failed") is { } f ? f + (Int(r, "errors") ?? 0) : null };
        }

        // -------------------------------------------------------------- what to compare

        private void Fact(FleetRunRow r, string what, string? value) { if (value != null && r.Program != null) Facts.Add(new FleetFact(r.Site, r.SiteName, r.Slot, r.Room, r.Program, what, value)); }

        private void SiteFacts()
        {
            if (Clean(_on?.Version) is { } v && Facts.All(f => f.Slot != null)) Facts.Add(new FleetFact(_t.Site.Id, _t.Site.Name, null, null, "", "OpenVP version", v));
        }

        /// <summary>Notes what can differ from the same program elsewhere. A setting the site doesn't send (an older OpenVP) isn't compared.</summary>
        private void Compare(FleetRunRow r, JsonElement s)
        {
            SiteFacts();
            string? Yes(JsonElement o, string k) => o.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? True(o, k) ? "yes" : "no" : null;
            if (FreshRoom(r.Slot!.Value) is { ProgramId: { } id } h && h.Program == r.Program) Fact(r, "Program version", id.Length > 7 ? id[..7] : id);
            Fact(r, "Starts by itself", Yes(s, "autostart"));
            Fact(r, "Start delay", Int(s, "startDelaySeconds") is { } d ? $"{d} s" : null);
            Fact(r, "Program's web pages open without sign-in", Yes(s, "cwsPublic"));
            Fact(r, "AI testing allowed", Yes(s, "mcpTesting"));
            if (!s.TryGetProperty("crash", out var c) || c.ValueKind != JsonValueKind.Object) return;
            Fact(r, "After a crash", Str(c, "mode") switch
            {
                CrashPolicy.Stop => "stays stopped", CrashPolicy.Restart => "restarts",
                CrashPolicy.Limited => $"restarts up to {Int(c, "maxRestarts")} times in {Int(c, "windowMinutes")} minutes" + (True(c, "fallBackToKnownGood") ? ", then goes back to the known-good version" : ""),
                _ => null
            });
            Fact(r, "Counts as crashed when stuck", Int(c, "stuckSeconds") is { } k ? k == 0 ? "never" : $"after {k} s" : null);
            Fact(r, "An unhandled error counts as a crash", Yes(c, "faultOnUnhandled"));
        }

        private static string? Str(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        private static int? Int(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
        private static bool True(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        private static IEnumerable<JsonElement> Items(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];
    }

    private HubSiteReport? OnlineNow(string id) => online(id);
    private FleetHeard? Heard(string id) => fleet?.Get(id);
    private HubPerson? PersonNow(string id) => store.Person(id);
    private HubSite? SiteNow(string id) => store.Site(id);
    private Task<HubReply> Send(HubSite s, HubPerson who, string tool, JsonElement args, TimeSpan timeout, CancellationToken ct) => call(s, who, tool, args, timeout, ct);
    private void Log(Run run, HubSite site, string tool, object args, string detail) =>
        audit.Add("hub.call", $"{tool} at {site.Name} (fleet run {run.Id})", run.By.Name, run.Ip, args.GetType().GetProperty("slot")?.GetValue(args) as int?, detail);
}
