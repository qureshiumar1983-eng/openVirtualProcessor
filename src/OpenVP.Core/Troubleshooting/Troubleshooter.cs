using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenVP.Core.Alerts;
using OpenVP.Core.ErrorCodes;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Troubleshooting;

/// <summary>
/// Says why a room has "no picture" or "no sound" from what OpenVP already knows: the room model's state, the watched devices, the faults devices report and
/// which touch panels are connected. Fixed rules in a fixed order, no guessing: what isn't known is listed as not known, and when no rule fits it says so and
/// leaves it to the playbooks. Looking changes nothing. <see cref="FixAsync"/> does the one thing that was offered, through the playbooks' executor,
/// and only for a person who agreed to exactly that. Keeps nothing on disk; an idle one costs nothing. Safe to use from several threads.
/// </summary>
/// <param name="faults">The faults devices report, or null when nothing decodes them.</param>
/// <param name="clock">For tests.</param>
/// <param name="settle">How long to wait for the room to say a fix worked; null: 8 seconds, 30 for turning something on.</param>
public sealed class Troubleshooter(Processor processor, RoomModels rooms, PlaybookEngine playbooks, DeviceFaultEngine? faults = null, Func<DateTimeOffset>? clock = null, TimeSpan? settle = null)
{
    /// <summary>After a fix was done and the room didn't show it, the same one isn't offered again for this long: a projector needs time, and a second press of a toggle would undo the first.</summary>
    public static readonly TimeSpan GiveItTime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Remember = TimeSpan.FromMinutes(10);
    /// <summary>The volume that is offered when it is turned right down: heard, but not loud.</summary>
    public const int OfferedVolume = 25;
    private const int SilentAt = 2, QuietAt = 10, MaxLines = 12;

    private static readonly string[] Displays = [RoomKinds.Display, RoomKinds.Projector];
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.Now);
    private readonly RoomPlaybookNames _names = new(rooms);
    private readonly object _gate = new();
    private readonly HashSet<int> _fixing = new();
    private readonly Dictionary<(int Slot, string Cause, string? Value), DateTimeOffset> _tried = new();

    /// <summary>What a recent network check said about a device (<see cref="Reach.NetCheckService.Hint"/>): slot, kind and target. Looking never starts one.</summary>
    public Func<int, string, string, Reach.NetHint?>? Network { get; set; }

    /// <summary>Other devices and sources to use instead of a broken one (docs/route-around.md). Null: never offered.</summary>
    public Workarounds.RouteAroundService? Routes { get; set; }

    /// <summary>A cause while it is being weighed.</summary>
    /// <param name="Reads">The state item that shows whether <paramref name="Do"/> worked.</param>
    private sealed record Found(int Points, string Id, string Text, List<string> Evidence, string Advice, RoomActionRequest? Do = null, string? Reads = null, bool Medium = false, bool Slow = false,
        string? Playbook = null);

    private sealed record Offer(Found Cause, RoomPlan Plan, PlaybookAction Action, OfferedFix Fix);
    /// <summary>What was offered: a fix of the cause itself, or (with <paramref name="Route"/>) something else to use meanwhile.</summary>
    private sealed record Offered(OfferedFix Fix, Offer? Own, Workarounds.RouteOffer? Route);

    /// <summary>Looks at the room. Throws <see cref="PlaybookSessionException"/> for a symptom, device or choice it doesn't know.</summary>
    /// <param name="by">Who asks, to say whether they may have the fix done.</param>
    public Diagnosis Diagnose(TroubleRequest q, PlaybookActor by) => Look(q, by).Diagnosis;

    /// <summary>
    /// Does the fix that was offered as <paramref name="fixId"/>, waits for the room to say it worked, and looks again. Refused when the room has changed
    /// since it was offered, when the caller may not, and while another fix is being tried in the slot.
    /// </summary>
    public async Task<FixResult> FixAsync(TroubleRequest q, string fixId, PlaybookActor by, CancellationToken cancel = default)
    {
        Offer offer;
        PlaybookActOutcome done;
        lock (_gate) if (!_fixing.Add(q.Slot)) throw new PlaybookSessionException(PlaybookRefusal.Busy, "Something else is being tried in this room right now. Try again in a moment.");
        try
        {
            var offered = Look(q, by).Offer is { } o && o.Fix.Id == fixId ? o : throw new PlaybookSessionException(PlaybookRefusal.Stale, "The room has changed since this was offered, so nothing was done. Look again.");
            if (offered.Fix.WhyNot is { } why) throw new PlaybookSessionException(PlaybookRefusal.Forbidden, why);
            if (offered.Route is { } route)
            {
                var (outcome, said) = await Routes!.ApplyAsync(route, by).ConfigureAwait(false);
                return new(outcome, said, Diagnose(q, by));
            }
            offer = offered.Own!;
            processor.Slot(q.Slot).Log("Notice", $"Fix a problem: {offer.Plan.Text} ({by.Name})");
            var risk = offer.Cause.Medium ? PlaybookRisk.Medium : PlaybookRisk.Low;
            done = await playbooks.RunOnceAsync(new PlaybookActRequest("", "troubleshooter", 1, offer.Cause.Id, q.Slot, offer.Action, risk, by)).ConfigureAwait(false);
            if (done.Status == PlaybookActStatus.Done)
                lock (_gate)
                {
                    var now = _now();
                    foreach (var old in _tried.Where(t => now - t.Value > Remember).Select(t => t.Key).ToList()) _tried.Remove(old);
                    _tried[(q.Slot, offer.Cause.Id, offer.Cause.Do!.Value)] = now;
                }
        }
        finally { lock (_gate) _fixing.Remove(q.Slot); }
        if (done.Status != PlaybookActStatus.Done) return new(FixOutcome.Failed, "That couldn't be done. Try the steps below.", Diagnose(q, by));

        // Not _now: a test's clock stands still.
        var end = Environment.TickCount64 + (long)(settle ?? TimeSpan.FromSeconds(offer.Cause.Slow ? 30 : 8)).TotalMilliseconds;
        while (true)
        {
            var (after, _, causes) = Look(q, by);
            if (causes.All(c => c.Id != offer.Cause.Id) && Item(rooms.State(q.Slot), offer.Cause.Reads) is { Known: true, Stale: false } says)
            {
                // It is over: if the same thing goes wrong again, that is a new problem.
                lock (_gate) _tried.Remove((q.Slot, offer.Cause.Id, offer.Cause.Do!.Value));
                return new(FixOutcome.Worked, $"Done. {says.Text}", after);
            }
            if (Environment.TickCount64 >= end) return new(FixOutcome.NotSeen, "OpenVP did it, but the room doesn't show the change yet. Give it a moment, then check again.", after);
            await Task.Delay(200, cancel).ConfigureAwait(false);
        }
    }

    private static RoomStateItem? Item(RoomState state, string? reference) => state.Room.Concat(state.Devices.SelectMany(d => d.Items)).FirstOrDefault(i => i.Ref == reference);

    // ------------------------------------------------------------------ looking

    private (Diagnosis Diagnosis, Offered? Offer, IReadOnlyList<Found> Causes) Look(TroubleRequest q, PlaybookActor by)
    {
        static PlaybookSessionException Bad(string why) => new(PlaybookRefusal.Invalid, why);
        if (!processor.IsValidSlot(q.Slot)) throw Bad("Say which slot the room is in.");
        var (symptom, label) = PlaybookSymptoms.All.FirstOrDefault(s => s.Id == q.Symptom);
        if (symptom == null) throw Bad($"Say what is wrong: {string.Join(", ", PlaybookSymptoms.All.Select(s => s.Id))}.");
        if (q.Device?.Length > 200 || q.Want?.Length > 200) throw Bad("That is longer than 200 characters.");

        var slot = processor.Slot(q.Slot);
        var model = rooms.Get(q.Slot);
        var state = rooms.State(q.Slot);
        var where = new PlaybookSituation { Slot = q.Slot, Symptoms = [symptom], DeviceId = string.IsNullOrWhiteSpace(q.Device) ? null : q.Device.Trim() };
        var look = new Round(slot, model ?? new RoomModel(), state, faults, _now(), symptom, model == null ? null : RoomPlaybookNames.About(model, where)?.Id, string.IsNullOrWhiteSpace(q.Want) ? null : q.Want.Trim(), Network)
            { Used = Routes?.Used(q.Slot, state) ?? new HashSet<string>() };
        look.Run();

        var causes = look.Causes.OrderByDescending(c => c.Points).ToList(); // stable: equal ones stay in the order the rules found them
        if (causes.Count > 0 && causes[0].Points >= 60) look.Question = null; // clear enough without asking
        var notes = new List<string>();
        if (state.Running && (model == null || state.Devices.Count + state.Room.Count == 0))
            notes.Add("OpenVP hasn't been told what is in this room, so it can say very little. Someone has to set up and confirm the room model.");
        else if (state.Unconfirmed > 0) notes.Add("Part of the room model hasn't been confirmed by a person, so it wasn't used.");

        Offered? offer = null;
        if (causes.Count > 0 && Prepare(q, slot, causes[0], by, notes) is { } own) offer = new(own.Fix, own, null);
        // Which display it is about comes first: the other one may be what they are looking at.
        else if (causes.Count > 0 && causes[0].Id.EndsWith("/offline", StringComparison.Ordinal) && look.Question?.Id != "device" && Routes?.Offer(q.Slot, causes[0].Id.Split('/')[0], state, by, notes) is { } route)
            offer = new(route.Fix, null, route);
        var text = causes.Count > 0 ? (Sure(causes[0]) == Certainty.Possible ? $"It could be this: {causes[0].Text}" : causes[0].Text)
            : look.Question != null ? "OpenVP needs to know one thing."
            : "OpenVP can't tell what is wrong. " + (look.Checked.Count > 0 ? "What it can see looks fine." : "It can't see enough of this room.");
        if (causes.FirstOrDefault()?.Playbook is { } more && more != symptom) where = where with { Symptoms = [symptom, more] };
        return (new Diagnosis(q.Slot, symptom, label, _now(), causes.Count > 0, text, causes.Take(6).Select(c => new LikelyCause(c.Id, Sure(c), c.Text, c.Evidence, c.Advice)).ToList(), offer?.Fix,
            look.Question, look.Checked.Distinct().Take(MaxLines).ToList(), look.Unknown.Distinct().Take(MaxLines).ToList(), notes, playbooks.Match(_names.Complete(where), 5)), offer, causes);
    }

    private static Certainty Sure(Found c) => c.Points >= 100 ? Certainty.Certain : c.Points >= 60 ? Certainty.Likely : Certainty.Possible;

    /// <summary>The fix for a cause: a plan of the room model, which only uses roles a person confirmed. Null when there is no way to do it.</summary>
    private Offer? Prepare(TroubleRequest q, ProgramSlot slot, Found cause, PlaybookActor by, List<string> notes)
    {
        if (cause.Do == null) return null;
        var now = _now();
        DateTimeOffset? tried;
        lock (_gate) tried = _tried.TryGetValue((q.Slot, cause.Id, cause.Do.Value), out var t) && now - t <= Remember && now >= t ? t : null;
        if (tried is { } at)
        {
            if (now - at < GiveItTime) { notes.Add("OpenVP did something about this less than a minute ago. Give it a moment, then check again."); return null; }
            notes.Add($"This was already tried at {DeviceWatches.Clock(at, now)}, and the room still says the same.");
        }
        if (rooms.Plan(q.Slot, cause.Do) is not { Ok: true, Steps: [var step] } plan) return null;
        // The executor finds controls by more than the signal's name; it has to come out at exactly the planned signal.
        try { if (PanelControls.Resolve(slot, step.Signal).Drive != step.Signal) return null; }
        catch (ControlNotFoundException) { return null; }
        var action = PlaybookAction.For(step);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', q.Slot, plan.Generation, plan.Revision, cause.Id, action.Do, action.Control, action.Value))))[..24].ToLowerInvariant();
        return new(cause, plan, action, new OfferedFix(id, plan.Text.TrimEnd('.') + "?", plan.Text, cause.Medium ? "medium" : "low", playbooks.WhyNotAct(q.Slot, action.Do, by)));
    }

    /// <summary>Whether a watch or error table is on the connection the room model gives a device.</summary>
    internal static bool Same(ProgramSlot slot, RoomConnection? c, string kind, string target)
    {
        if (c == null || target.Length == 0) return false;
        if (kind != "com") return c.Socket is { } s && (s.Equals(target, StringComparison.OrdinalIgnoreCase) || s.StartsWith(target + ":", StringComparison.OrdinalIgnoreCase));
        if (c.ComPort is not { } port) return false;
        return port.Equals(target, StringComparison.OrdinalIgnoreCase) || (slot.Io.Ports.Find(port) is { } p && p == slot.Io.Ports.Find(target));
    }

    // ------------------------------------------------------------------ the rules

    /// <summary>One look at a room. Each rule adds a cause, or says what is fine or not known.</summary>
    private sealed class Round(ProgramSlot slot, RoomModel model, RoomState state, DeviceFaultEngine? faults, DateTimeOffset now, string symptom, string? about, string? want, Func<int, string, string, Reach.NetHint?>? network)
    {
        public readonly List<Found> Causes = new();
        public readonly List<string> Checked = new(), Unknown = new();
        public DiagnosisQuestion? Question;
        /// <summary>Devices that carry what is selected now, such as the receiver of the wireless presentation.</summary>
        public IReadOnlySet<string> Used { get; init; } = new HashSet<string>();

        private readonly HashSet<string> _silent = new(StringComparer.Ordinal);
        private bool _roomOff;

        private bool Is(params string[] symptoms) => symptoms.Contains(symptom);
        private static string The(string name) => RoomStateReader.The(name);
        private static string Lower(string s) => RoomStateReader.Lower(s);

        public void Run()
        {
            if (!Program()) return;
            if (Is(PlaybookSymptoms.ProgramStopped)) return;
            if (!Is(PlaybookSymptoms.PanelOffline, PlaybookSymptoms.DeviceNotAnswering, PlaybookSymptoms.NoControl)) RoomPower();
            if (Is(PlaybookSymptoms.PanelOffline, PlaybookSymptoms.NoControl, PlaybookSymptoms.WontTurnOn)) Panels();
            if (Is(PlaybookSymptoms.PanelOffline)) return;
            Contact();
            if (Is(PlaybookSymptoms.DeviceNotAnswering, PlaybookSymptoms.NoControl)) return;
            // With the room off, a dark display or a chosen source says nothing.
            if (_roomOff) return;
            if (Is(PlaybookSymptoms.NoPicture, PlaybookSymptoms.CantShare)) Picture();
            else if (Is(PlaybookSymptoms.WontTurnOn)) foreach (var d in state.Devices.Where(d => Displays.Contains(d.Kind))) Power(d);
            else if (Is(PlaybookSymptoms.NoSound)) Sound();
            else if (Is(PlaybookSymptoms.CantBeHeard)) Microphones();
        }

        private bool Program()
        {
            if (slot.State == SlotState.Running && slot.Runtime != null) { Checked.Add("The room's program is running."); return true; }
            var none = slot.Runtime == null && slot.ProgramPath == null;
            Causes.Add(new(100, "program", none ? "No program is loaded for this room, so nothing in it can be controlled." : "The room's program isn't running, so nothing in the room reacts.",
                [slot.State == SlotState.Error ? "The program stopped with a fault." : none ? "The slot is empty." : "The program is stopped."], "Someone who may restart the program has to start it again.", Playbook: PlaybookSymptoms.ProgramStopped));
            return false;
        }

        /// <summary>The state of a role, when it can be used: known, and not just the last thing an offline device said. Otherwise notes that it isn't known.</summary>
        private RoomStateItem? Know(IReadOnlyList<RoomStateItem> items, string meaning, string? missing)
        {
            var i = items.FirstOrDefault(x => x.Meaning == meaning);
            if (i == null) { if (missing != null) Unknown.Add(missing); return null; }
            if (i.Stale) return null; // the device being offline is said already
            if (i.Known) return i;
            // The reason names signals; that is for the room model page.
            var cut = i.Text.IndexOf(" is unknown:", StringComparison.Ordinal);
            Unknown.Add(cut < 0 ? i.Text : i.Text[..cut] + " isn't known.");
            return null;
        }

        private void RoomPower()
        {
            if (Know(state.Room, RoomMeaning.Power, null) is not { } p) return;
            if (p.Value == "on") { Checked.Add(p.Text); return; }
            _roomOff = p.Value == "off";
            if (Is(PlaybookSymptoms.WontTurnOn))
                Causes.Add(new(p.Value == "off" ? 60 : 62, _roomOff ? "room/off" : "room/busy", _roomOff ? "The room is still off." : p.Text, ["The room itself says so."],
                    _roomOff ? "Press On on the touch panel once and wait a minute." : "Wait until it has finished, then try again.",
                    _roomOff ? new("on", RoomModel.RoomOwner) : null, p.Ref, Slow: true));
            else
                Causes.Add(new(90, _roomOff ? "room/off" : "room/busy", p.Text, ["The room itself says so."], _roomOff ? "Turn the room on on the touch panel." : "Wait until it has finished.",
                    _roomOff ? new("on", RoomModel.RoomOwner) : null, p.Ref, Slow: true));
        }

        // ---- touch panels

        private void Panels()
        {
            var seen = new HashSet<uint>();
            var any = false;
            foreach (var d in state.Devices.Where(d => d.Kind == RoomKinds.TouchPanel))
            {
                var device = model.DeviceList.First(x => x.Id == d.Id);
                JoinDevice? link = null;
                if (device.Connection?.IpId is { } ip) { var n = Convert.ToUInt32(ip, 16); seen.Add(n); link = slot.FindDevice(n); }
                if (about != null && about != d.Id) continue;
                any = true;
                if (Know(d.Items, RoomMeaning.Online, $"Whether {Lower(The(d.Name))} is connected isn't known.") is not { } on) continue;
                if (on.Value == "online") { Checked.Add($"{The(d.Name)} is connected."); continue; }
                _silent.Add(d.Id);
                Causes.Add(Offline(d.Id, The(d.Name), 80, link?.LastOffline));
            }
            if (about != null) return;
            // Panels of the program the room model doesn't have. Many programs have some nobody uses, so one that never connected proves nothing.
            var others = slot.Devices.Where(d => !seen.Contains(d.IpId) && DeviceKinds.Classify(d.Type) == DeviceClass.Panel).OrderBy(d => d.IpId).ToList();
            foreach (var d in others)
            {
                any = true;
                var name = others.Count == 1 && seen.Count == 0 ? "The touch panel" : $"The touch panel at IP ID {d.IpId:X2}";
                if (d.Online) Checked.Add($"{name} is connected.");
                else if (d.LastOffline is { } at) Causes.Add(Offline($"panel-{d.IpId:x2}", name, 55, at));
                else if (Is(PlaybookSymptoms.PanelOffline)) Causes.Add(Offline($"panel-{d.IpId:x2}", name, 25, null));
                else Unknown.Add($"{name} hasn't connected since the program started. It may not be in use.");
            }
            if (!any) Unknown.Add("OpenVP doesn't know of a touch panel in this room.");
        }

        private Found Offline(string id, string name, int points, DateTimeOffset? since) => new(points, id + "/offline", $"{name} isn't connected to the room's control system.",
            [since is { } t ? $"It lost its connection at {DeviceWatches.Clock(t, now)}." : "It hasn't connected since the program started."],
            "Check that it has power and that its network cable is in. If it stays blank or offline, a technician has to look at it.", Playbook: PlaybookSymptoms.PanelOffline);

        // ---- devices that don't answer or report a fault

        private string[] Matter => symptom switch
        {
            PlaybookSymptoms.NoPicture or PlaybookSymptoms.CantShare => [.. Displays, RoomKinds.Switcher],
            PlaybookSymptoms.NoSound => [RoomKinds.Dsp, RoomKinds.Switcher, RoomKinds.Display],
            PlaybookSymptoms.CantBeHeard => [RoomKinds.Microphone, RoomKinds.Dsp, RoomKinds.Codec],
            _ => [.. RoomKinds.All.Where(k => k != RoomKinds.TouchPanel)]
        };

        /// <summary>Whether a device can have to do with it. When the fault is about one display, the other displays don't.</summary>
        private bool Counts(RoomDeviceState d) => (Used.Contains(d.Id) && Is(PlaybookSymptoms.NoPicture, PlaybookSymptoms.CantShare, PlaybookSymptoms.NoSound)) || Matter.Contains(d.Kind)
            && !(Is(PlaybookSymptoms.NoSound) && d.Kind == RoomKinds.Display && !HasSound(d))
            && (about == null || about == d.Id || !(Is(PlaybookSymptoms.DeviceNotAnswering) || (Displays.Contains(d.Kind) && Displays.Contains(KindOf(about)))));
        private static bool HasSound(RoomDeviceState d) => d.Items.Any(i => i.Meaning is RoomMeaning.Mute or RoomMeaning.Volume);
        private string? KindOf(string id) => model.DeviceList.FirstOrDefault(d => d.Id == id)?.Kind;

        private void Contact()
        {
            var watches = slot.Io.DeviceWatches.All.Where(w => w.State is not (DeviceWatchState.Off or DeviceWatchState.Stopped)).ToList();
            var reports = faults?.Devices(slot.Number) ?? [];
            var own = state.Devices.Select(d => (State: d, Connection: model.DeviceList.First(x => x.Id == d.Id).Connection)).ToList();
            foreach (var (d, link) in own.Where(x => Counts(x.State)))
            {
                var name = The(d.Name);
                var evidence = new List<string>();
                var online = d.Items.FirstOrDefault(i => i.Meaning == RoomMeaning.Online);
                if (online is { Known: true, Value: "offline" }) evidence.Add("The room reports it as offline.");
                var mine = watches.Where(w => Same(link, w.Watch.Kind, w.Watch.Target)).ToList();
                foreach (var w in mine.Where(w => w.State == DeviceWatchState.NotAnswering)) evidence.Add(Silence(w));
                if (evidence.Count > 0)
                {
                    _silent.Add(d.Id);
                    Causes.Add(new(80, d.Id + "/offline", $"{name} isn't answering the room's control system.", evidence,
                        NetworkSays(evidence, mine, link?.Socket) ?? "Check that it has power. If it does, a technician has to look at its control or network connection.", Playbook: PlaybookSymptoms.DeviceNotAnswering));
                }
                else if (online is { Known: true } || mine.Any(w => w.State == DeviceWatchState.Healthy && w.AnsweredBy == null)) Checked.Add($"{name} is answering.");
                else if (Is(PlaybookSymptoms.DeviceNotAnswering)) Unknown.Add($"Whether {Lower(name)} is answering isn't known.");

                foreach (var r in reports.Where(r => Same(link, r.Link.Kind, r.Link.Target))) Reported(d.Id, name, r, 0);
                if (Know(d.Items, RoomMeaning.Error, null) is { } err)
                {
                    if (err.Value == "none") Checked.Add(err.Text);
                    else Causes.Add(new(60, d.Id + "/error", err.Text, ["The device says so itself."], "A technician has to look at it."));
                }
            }
            if (about != null) return;
            // Watched devices that aren't in the room model: they are wrong, but nothing says what they have to do with it.
            var less = Is(PlaybookSymptoms.DeviceNotAnswering) ? 0 : 45;
            foreach (var w in watches.Where(w => w.State == DeviceWatchState.NotAnswering && !own.Any(o => Same(o.Connection, w.Watch.Kind, w.Watch.Target))))
            {
                var evidence = new List<string> { Silence(w) };
                Causes.Add(new(75 - less, $"watch-{w.Watch.Id}/offline", $"{The(w.Watch.Name)} isn't answering the room's control system.", evidence,
                    NetworkSays(evidence, [w], null) ?? "Check that it has power. If it does, a technician has to look at its control or network connection.", Playbook: PlaybookSymptoms.DeviceNotAnswering));
            }
            foreach (var r in reports.Where(r => !own.Any(o => Same(o.Connection, r.Link.Kind, r.Link.Target)))) Reported("table-" + r.Link.Id, The(r.Link.Name), r, less);
        }

        /// <summary>Adds what a recent network check saw to the evidence, and gives its advice; null when there was none.</summary>
        private string? NetworkSays(List<string> evidence, IReadOnlyList<DeviceWatchView> watched, string? socket)
        {
            if (network == null) return null;
            var hint = watched.Where(w => w.Watch.Kind != "com").Select(w => network(slot.Number, w.Watch.Kind, w.Watch.Target)).FirstOrDefault(h => h != null) ?? (socket == null ? null : network(slot.Number, "tcp", socket));
            if (hint == null) return null;
            evidence.Add($"A network check at {DeviceWatches.Clock(hint.Time, now)} says: {hint.Text}");
            return hint.Advice;
        }

        private string Silence(DeviceWatchView w) => (w.Reason == "closed" ? "There is no connection to it" : "It doesn't answer what it is sent")
            + (w.LastReply is { } t ? $"; it was last heard at {DeviceWatches.Clock(t, now)}." : ", and nothing has been heard from it.");

        private void Reported(string id, string name, FaultDeviceView view, int less)
        {
            foreach (var f in view.Active.Take(5))
            {
                var evidence = new List<string> { $"It has reported this since {DeviceWatches.Clock(f.FirstTime, now)}." };
                if (f.FromSimulator) evidence.Add("A simulator says this, not the real device.");
                if (f.Meaning.Length > 0) evidence.Add(DeviceFault.Dot(f.Meaning));
                var what = f.Action.Length > 0 ? DeviceFault.Dot(f.Action) : "Look it up in the device's manual.";
                Causes.Add(new((f.Severity switch { AlertSeverity.Critical => 76, AlertSeverity.Warning => 58, _ => 20 }) - Math.Min(less, 15), $"{id}/fault/{f.Code}", $"{name} reports: {DeviceFault.Dot(f.Title)}", evidence,
                    f.Audience == FaultAudience.User ? what : "For a technician: " + what));
            }
        }

        private bool Same(RoomConnection? c, string kind, string target) => Troubleshooter.Same(slot, c, kind, target);

        // ---- picture

        private void Picture()
        {
            var displays = state.Devices.Where(d => Displays.Contains(d.Kind)).ToList();
            if (displays.Count == 0) Unknown.Add("OpenVP doesn't know of a display in this room.");
            if (displays.Any(d => d.Id == about)) displays = displays.Where(d => d.Id == about).ToList();
            else if (displays.Count > 1)
                Question = new("device", "Which display is it about?", displays.Take(20).Select(d => new DiagnosisChoice(d.Id, d.Name)).ToList());

            foreach (var d in displays) Power(d);
            if (Question != null) // which one isn't known, so what is wrong with one of them is only a possibility
                for (var i = 0; i < Causes.Count; i++)
                    if (displays.Any(d => Causes[i].Id.StartsWith(d.Id + "/", StringComparison.Ordinal))) Causes[i] = Causes[i] with { Points = Math.Max(1, Causes[i].Points - 25) };
            // A screen that is up only matters when something is projected on it.
            if (displays.Any(d => d.Kind == RoomKinds.Projector))
                foreach (var s in state.Devices.Where(d => d.Kind == RoomKinds.Screen))
                    if (Know(s.Items, RoomMeaning.Position, null) is { } pos)
                    {
                        if (pos.Value == "up") Causes.Add(new(62, s.Id + "/up", pos.Text, ["The room says so, and this room has a projector."], "Lower the screen from the touch panel.", new("down", s.Id), pos.Ref, Slow: true));
                        else Checked.Add(pos.Text);
                    }
            Source(displays);
        }

        private void Power(RoomDeviceState d)
        {
            if (_silent.Contains(d.Id)) return;
            if (Know(d.Items, RoomMeaning.Power, $"Whether {Lower(The(d.Name))} is on isn't known.") is not { } p) return;
            if (p.Value == "on") { Checked.Add(p.Text); return; }
            var off = p.Value == "off";
            Causes.Add(new(off ? 70 : 72, d.Id + (off ? "/off" : "/busy"), p.Text, ["The display itself says so."],
                off ? "Turn it on from the touch panel." : "Wait a minute or two until it has finished.", off ? new("on", d.Id) : null, p.Ref, Slow: true));
        }

        // ---- what is selected

        private static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        private static readonly HashSet<string> Connectors = new(StringComparer.Ordinal) { "hdmi", "dp", "displayport", "display", "port", "vga", "dvi", "sdi", "usb", "usbc", "c", "input", "in", "source", "av", "the" };
        private static List<string> Words(string s) => new string(s.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

        /// <summary>
        /// The display's input that carries a source, only when its name says so: "Laptop" is on "Laptop (HDMI 1)". A connector's name alone proves nothing,
        /// since HDMI 1 of a switcher isn't HDMI 1 of the display.
        /// </summary>
        private static string? InputFor(string source, IEnumerable<string> inputs)
        {
            var words = Words(source);
            if (words.All(w => Connectors.Contains(w) || w.All(char.IsDigit))) return null;
            var hits = inputs.Where(i => words.All(Words(i).Contains)).ToList();
            return hits.Count == 1 ? hits[0] : null;
        }

        private static List<string> Choices(IEnumerable<RoomRole> roles, string meaning) =>
            roles.FirstOrDefault(r => r.IsCommand && r.Meaning == meaning && r.Origin.Confirmed)?.ValueList.Select(v => v.Name).Where(n => Key(n) is not ("off" or "none" or "")).ToList() ?? [];

        private void Source(List<RoomDeviceState> displays)
        {
            var sources = Choices(model.RoleList, RoomMeaning.Source);
            var source = Know(state.Room, RoomMeaning.Source, sources.Count > 0 ? "The room doesn't say which source is selected." : null);
            if (source != null && source.Value != "none") Checked.Add(source.Text);
            var one = displays.Count == 1 && !_silent.Contains(displays[0].Id) ? displays[0] : null;
            var inputs = one == null ? [] : Choices(model.DeviceList.First(d => d.Id == one.Id).RoleList, RoomMeaning.Input);
            var input = one == null ? null : Know(one.Items, RoomMeaning.Input, inputs.Count > 0 ? $"{The(one.Name)}'s input isn't known." : null);

            // Ask in the room's own words if it has sources, else by the display's inputs.
            var bySource = sources.Count > 0;
            var choices = bySource ? sources : inputs;
            var picked = want == null ? null : choices.FirstOrDefault(c => Key(c) == Key(want));
            if (want != null && picked == null && choices.Count > 0) throw new PlaybookSessionException(PlaybookRefusal.Invalid, $"\"{want}\" isn't one of the choices: {string.Join(", ", choices)}.");
            var shown = bySource ? source : input;

            if (shown is { Value: "none" } && picked == null && choices.Count < 2)
                Causes.Add(new(66, bySource ? "room/source" : one!.Id + "/input", shown.Text, ["The room itself says so."], "Choose what you want to show on the touch panel.",
                    choices.Count == 1 ? new("select", bySource ? RoomModel.RoomOwner : one!.Id, choices[0]) : null, shown.Ref, true));
            else if (picked == null && choices.Count > 1 && shown != null)
                Question ??= new("want", symptom switch
                {
                    PlaybookSymptoms.CantShare => "Which of these is your laptop on?",
                    PlaybookSymptoms.NoSound => "Where should the sound come from?",
                    _ => "What should be on the display?"
                }, choices.Select(c => new DiagnosisChoice(c, c)).ToList());

            if (bySource)
            {
                if (picked != null && source != null && Key(source.Value) != Key(picked))
                    Causes.Add(new(68, "room/source", source.Value == "none" ? $"No source is selected, and you want {picked}." : $"The room is set to {source.Value}, but you want {picked}.",
                        [source.Text, $"You said {picked}."], $"Choose {picked} on the touch panel.", new("select", RoomModel.RoomOwner, picked), source.Ref, true));
                // The source is right: does the display look at it?
                else if (source is { Value: not "none" } && input != null && InputFor(source.Value, inputs) is { } right)
                {
                    if (Key(input.Value) == Key(right)) Checked.Add(input.Text);
                    else Causes.Add(new(picked != null ? 66 : 61, one!.Id + "/input", input.Value == "none" ? $"The source is {source.Value}, but {Lower(input.Text)}" : $"{input.Text.TrimEnd('.')}, but the source is {source.Value}.", [input.Text, source.Text],
                        $"Switch the display to {right}, or choose {source.Value} again on the touch panel.", new("select", one.Id, right), input.Ref, true));
                }
                else if (input is { Value: "none" })
                    Causes.Add(new(61, one!.Id + "/no-input", input.Text, ["The display itself says so."], "Choose what you want to show again on the touch panel."));
                else if (input != null) Checked.Add(input.Text);
            }
            else if (input != null)
            {
                if (picked != null && Key(input.Value) != Key(picked))
                    Causes.Add(new(68, one!.Id + "/input", input.Value == "none" ? $"{input.Text.TrimEnd('.')}, and you want {picked}." : $"{input.Text.TrimEnd('.')}, but you want {picked}.", [input.Text, $"You said {picked}."],
                        $"Choose {picked} on the touch panel.", new("select", one.Id, picked), input.Ref, true));
                else if (input.Value != "none") Checked.Add(input.Text);
            }
        }

        // ---- sound

        private void Sound()
        {
            var heard = Mute(state.Room, null, RoomMeaning.Mute, 80) | Volume(state.Room, null);
            foreach (var d in state.Devices.Where(d => d.Kind is RoomKinds.Dsp or RoomKinds.Display && !_silent.Contains(d.Id)))
            {
                // A display that is off has no sound, but only one that says something about its sound is known to make any.
                if (d.Kind == RoomKinds.Display && HasSound(d)) Power(d);
                heard |= Mute(d.Items, d, RoomMeaning.Mute, 74) | Volume(d.Items, d);
            }
            if (!heard) Unknown.Add("Whether the sound is muted or turned down isn't known.");
            Source([]);
        }

        /// <summary>True when the room says anything about it.</summary>
        private bool Mute(IReadOnlyList<RoomStateItem> items, RoomDeviceState? d, string meaning, int points)
        {
            if (items.All(i => i.Meaning != meaning)) return false;
            if (Know(items, meaning, null) is not { } m) return true;
            if (m.Value != "on") { Checked.Add(m.Text); return true; }
            Causes.Add(new(points, (d?.Id ?? RoomModel.RoomOwner) + "/muted", m.Text, ["The room itself says so."], "Unmute it on the touch panel.", new("unmute", d?.Id ?? RoomModel.RoomOwner), m.Ref));
            return true;
        }

        private bool Volume(IReadOnlyList<RoomStateItem> items, RoomDeviceState? d)
        {
            if (items.All(i => i.Meaning != RoomMeaning.Volume)) return false;
            if (Know(items, RoomMeaning.Volume, null) is not { Percent: { } pct } v) return true;
            if (pct > QuietAt) { Checked.Add(v.Text); return true; }
            var silent = pct <= SilentAt;
            Causes.Add(new(silent ? 72 : 45, (d?.Id ?? RoomModel.RoomOwner) + "/quiet", silent ? $"The volume{(d == null ? "" : " of " + Lower(The(d.Name)))} is turned all the way down." : $"The volume{(d == null ? "" : " of " + Lower(The(d.Name)))} is very low.", [v.Text],
                "Turn the volume up slowly on the touch panel.", new("volume", d?.Id ?? RoomModel.RoomOwner, OfferedVolume.ToString(CultureInfo.InvariantCulture)), v.Ref));
            return true;
        }

        private void Microphones()
        {
            var heard = false;
            foreach (var d in state.Devices.Where(d => d.Kind == RoomKinds.Microphone && (about == null || about == d.Id || KindOf(about) != RoomKinds.Microphone)))
            {
                if (_silent.Contains(d.Id)) { heard = true; continue; }
                var before = Causes.Count;
                heard |= Mute(d.Items, d, RoomMeaning.Mute, 80);
                // Others can hear the room from then on.
                if (Causes.Count > before) Causes[^1] = Causes[^1] with { Medium = true, Advice = "Unmute it on the touch panel or on the microphone. The other side then hears the room." };
            }
            if (!heard) Unknown.Add("Whether the microphones are muted isn't known.");
            Unknown.Add("OpenVP can't see whether you are muted in the call itself.");
        }
    }
}
