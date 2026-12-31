using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Ops;
using OpenVP.Core.Photos;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Problems;
using OpenVP.Core.Rooms;
using OpenVP.Core.Troubleshooting;

namespace OpenVP.Core.RoomHelp;

/// <summary>How the room is: what the last checks found, and what it is doing now as far as a person confirmed it in the room model.</summary>
public sealed class RoomHelpStatus(RoomStatusService status, RoomModels rooms) : IRoomHelpSection
{
    private const int MaxLines = 12;
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(2);
    private readonly object _gate = new();
    private readonly Dictionary<int, (long At, object Data)> _last = new();

    public string Id => "status";
    public int Order => 10;
    public IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; } = new Dictionary<string, RoomHelpLimit>();
    public object Do(RoomHelpVisit visit, string action, JsonElement body) => throw RoomHelpRefused.Bad();

    /// <summary>Everybody who looks within two seconds gets the same answer, so many phones cost no more than one.</summary>
    public object? Read(RoomHelpVisit visit)
    {
        lock (_gate)
        {
            if (_last.TryGetValue(visit.Slot, out var l) && Environment.TickCount64 - l.At < Fresh.TotalMilliseconds) return l.Data;
            var data = Make(visit.Slot);
            _last[visit.Slot] = (Environment.TickCount64, data);
            return data;
        }
    }

    /// <summary>A known issue for someone who may not know the room.</summary>
    internal static object Issue(KnownIssues.KnownIssueShown i) => new { title = RoomHelpService.Plain(i.Title), workaround = RoomHelpService.Plain(i.Workaround), expected = i.Expected };

    private object Make(int slot)
    {
        var row = status.Build(n => n == slot).Rooms.FirstOrDefault();
        var word = row?.Status switch { RoomHealth.Green => "ok", RoomHealth.Red => "problem", _ => "unknown" };
        var state = rooms.State(slot);
        return new
        {
            status = word,
            headline = word switch
            {
                "ok" => "The last check of this room found no problem.",
                "problem" => "This room has a problem.",
                _ => "This room wasn't checked lately, so nobody knows for sure that everything works."
            },
            // What a person wrote down for strangers, and only that.
            issues = row?.Issues.Where(i => i.HelpPage).Select(Issue).ToList() ?? [],
            // Why a room wasn't checked is for whoever looks after it.
            lines = word == "problem" ? row!.Text.Select(t => RoomHelpService.Plain(RoomStatusService.Sentence(t))).ToList() : [],
            now = state.Problem != null ? [] : state.Room.Concat(state.Devices.SelectMany(d => d.Items)).Where(i => i is { Known: true, Confirmed: true, Stale: false }).Take(MaxLines).Select(i => RoomHelpService.Plain(i.Text)).ToList()
        };
    }
}

/// <summary>
/// "What is wrong?": the troubleshooter's likely causes, then a playbook step by step, as the person in the room. The troubleshooter's own fix isn't offered here: the only
/// things that can be done are playbook steps approved for users, and only when that is turned on for the room. A slot lock stops them, as it does for anyone without a name.
/// </summary>
public sealed class RoomHelpTrouble : IRoomHelpSection, IRoomHelpPictures
{
    /// <summary>How many fixes the page may have open in a room, so that strangers can't use up the room's five.</summary>
    public const int MaxOpen = 2;
    /// <summary>Things done in the room, for all phones together.</summary>
    public static readonly RoomHelpLimit Acts = new(5, TimeSpan.FromMinutes(10));
    public const string Who = "someone with the room's QR code";

    public PhotoLibrary? Photos { get; init; }

    private readonly Troubleshooter _shooter;
    private readonly PlaybookEngine _books;
    private readonly RoomPlaybookNames _names;
    private readonly object _gate = new();
    private readonly List<(string Link, string Session)> _mine = new(); // oldest first

    public RoomHelpTrouble(Troubleshooter shooter, PlaybookEngine books, RoomModels rooms, RoomHelpLinks links)
    {
        _shooter = shooter; _books = books; _names = new RoomPlaybookNames(rooms);
        links.Ended += StopAll;
    }

    public string Id => "trouble";
    public int Order => 20;
    public IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; } = new Dictionary<string, RoomHelpLimit>
    {
        ["look"] = new(30, TimeSpan.FromMinutes(1)), ["start"] = new(10, TimeSpan.FromMinutes(10)), ["at"] = new(300, TimeSpan.FromMinutes(1)), ["step"] = new(60, TimeSpan.FromMinutes(1))
    };

    public object? Read(RoomHelpVisit visit) => new { choices = Choices };
    internal static object Choices { get; } = PlaybookSymptoms.ForPeople.Select(s => new { id = s.Id, text = s.Label }).ToList();

    /// <summary>One of the offered symptoms, or a refusal.</summary>
    internal static string Symptom(string? s) => PlaybookSymptoms.ForPeople.FirstOrDefault(x => x.Id == s).Id ?? throw RoomHelpRefused.Bad("Choose what is wrong from the list.");

    private static PlaybookActor Actor(RoomHelpVisit v) => new(PlaybookCaller.User, Who) { ReadOnly = !v.Link.Actions };

    public object Do(RoomHelpVisit visit, string action, JsonElement body)
    {
        try
        {
            return action switch
            {
                "look" => Shown(Look(visit, body)),
                "start" => Shown(visit, Start(visit, body)),
                "at" => Shown(visit, Mine(visit, body)),
                _ => Shown(visit, Step(visit, body))
            };
        }
        // The reasons may name people (who locked the room) or permissions.
        catch (PlaybookSessionException e)
        {
            throw e.Reason switch
            {
                PlaybookRefusal.NotFound => Over(),
                PlaybookRefusal.Stale => new RoomHelpRefused(409, "That step was already done."),
                PlaybookRefusal.Busy => new RoomHelpRefused(429, "Someone else is trying to fix this room right now. Try again in a minute.", TimeSpan.FromMinutes(1)),
                PlaybookRefusal.Forbidden => new RoomHelpRefused(403, "That can't be done from here."),
                _ => RoomHelpRefused.Bad()
            };
        }
    }

    private static RoomHelpRefused Over() => new(404, "This isn't open any more. Start again.");

    private Diagnosis Look(RoomHelpVisit v, JsonElement body) =>
        _shooter.Diagnose(new TroubleRequest(v.Slot, Symptom(RoomHelpService.Text(body, "symptom")), RoomHelpService.Text(body, "device"), RoomHelpService.Text(body, "want")), Actor(v));

    private PlaybookSessionView Start(RoomHelpVisit v, JsonElement body)
    {
        var id = RoomHelpService.Text(body, "playbook");
        // Only what was offered for this fault: the processor's other playbooks may be for other people or rooms.
        if (Look(v, body).Playbooks.All(p => p.Id != id)) throw new RoomHelpRefused(404, "That help isn't for this problem. Look again.");
        var where = _names.Complete(new PlaybookSituation { Slot = v.Slot, Symptoms = [Symptom(RoomHelpService.Text(body, "symptom"))], DeviceId = RoomHelpService.Text(body, "device") });
        lock (_gate)
        {
            _mine.RemoveAll(m => _books.Get(m.Session) == null);
            // Whoever left theirs open makes way.
            foreach (var old in _mine.Where(m => m.Link == v.Link.Id && _books.Get(m.Session) is { Phase: not PlaybookPhase.Over }).Reverse().Skip(MaxOpen - 1).ToList()) Stop(old.Session);
            var s = _books.Start(id!, where, Actor(v));
            _mine.Add((v.Link.Id, s.Id));
            // Taken back while it was being started.
            if (v.StillOpen) return s;
            Stop(s.Id);
            throw new RoomHelpRefused(410, RoomHelpService.Gone);
        }
    }

    /// <summary>A session that this link started; one that somebody else has open can't be told from none.</summary>
    private PlaybookSessionView Mine(RoomHelpVisit v, JsonElement body)
    {
        var id = RoomHelpService.Text(body, "session");
        lock (_gate) if (id == null || !_mine.Contains((v.Link.Id, id))) throw Over();
        return _books.Get(id) ?? throw Over();
    }

    /// <summary>Only the photo of the step that one of this link's own fixes is at.</summary>
    public bool Shows(RoomHelpVisit visit, string id)
    {
        List<string> mine;
        lock (_gate) mine = _mine.Where(m => m.Link == visit.Link.Id).Select(m => m.Session).ToList();
        return mine.Any(s => _books.Get(s) is { Phase: not PlaybookPhase.Over } v && v.Step?.Photo == id);
    }

    private PlaybookSessionView Step(RoomHelpVisit v, JsonElement body)
    {
        var s = Mine(v, body);
        var what = RoomHelpService.Text(body, "do");
        if (what == "stop") return _books.Stop(s.Id, Actor(v));
        if (!body.TryGetProperty("seq", out var q) || q.ValueKind != JsonValueKind.Number || !q.TryGetInt32(out var seq)) throw RoomHelpRefused.Bad();
        switch (what)
        {
            case "continue":
                if (s.Phase == PlaybookPhase.Agree && s.Seq == seq) v.Count("act", Acts);
                return _books.Continue(s.Id, seq, Actor(v));
            case "answer": return _books.Answer(s.Id, seq, RoomHelpService.Text(body, "answer") ?? "", Actor(v));
            case "decline": return _books.Decline(s.Id, seq, Actor(v));
            default: throw RoomHelpRefused.Bad();
        }
    }

    private void Stop(string session)
    {
        try { _books.Stop(session, new PlaybookActor(PlaybookCaller.User, Who)); } catch (PlaybookSessionException) { /* it is gone already */ }
    }

    private void StopAll(string link)
    {
        lock (_gate)
        {
            foreach (var m in _mine.Where(m => m.Link == link)) Stop(m.Session);
            _mine.RemoveAll(m => m.Link == link);
        }
    }

    // What it goes by, what was fine and why a playbook fits stay out: that is for whoever looks after the room.
    private static object Shown(Diagnosis d) => new
    {
        known = d.Known, text = RoomHelpService.Plain(d.Text),
        causes = d.Causes.Take(3).Select(c => new { text = RoomHelpService.Plain(c.Text), advice = RoomHelpService.Advice(c.Advice), maybe = c.Certainty == Certainty.Possible }).ToList(),
        question = d.Question == null ? null : new { id = d.Question.Id, text = d.Question.Text, choices = d.Question.Choices.Select(c => new { id = c.Id, text = c.Text }).ToList() },
        help = d.Playbooks.Select(p => new { id = p.Id, title = p.Title }).ToList()
    };

    /// <summary>The step, without the history: its details name conditions and controls.</summary>
    private object Shown(RoomHelpVisit v, PlaybookSessionView s) => new
    {
        session = s.Id, title = s.Title, seq = s.Seq, phase = s.Phase.ToString().ToLowerInvariant(),
        step = s.Phase == PlaybookPhase.Over || s.Step is not { } x ? null : new { text = x.Text, answers = x.Answers.Select(a => new { id = a.Id, text = a.Text }).ToList(), secondsLeft = x.SecondsLeft, photo = Photos?.Find(v.Slot, x.Photo) is { } p ? new { id = p.Id, caption = p.Caption, width = p.Width, height = p.Height } : null },
        result = s.Result switch { null => null, PlaybookResult.Fixed => "fixed", PlaybookResult.NotFixed => "not-fixed", _ => "escalate" }, message = s.Message?.StartsWith("Stopped by ", StringComparison.Ordinal) == true ? "Stopped." : s.Message
    };
}

/// <summary>"Report a problem" for someone without an account. Fewer an hour than the room takes, so that people who sign in can still report when the code is misused.</summary>
public sealed class RoomHelpReport(ProblemReportService problems, Func<DateTimeOffset>? clock = null) : IRoomHelpSection
{
    public const int MaxPerHour = 4, MaxPerDay = 10;
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public string Id => "report";
    public int Order => 90;
    public IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; } = new Dictionary<string, RoomHelpLimit> { ["send"] = new(10, TimeSpan.FromMinutes(1)) };
    public object? Read(RoomHelpVisit visit) => new { choices = RoomHelpTrouble.Choices, max = ProblemReportService.MaxText };

    /// <summary>Whether people who don't sign in made as many reports as they may, with the report or with a thumbs down.</summary>
    internal static bool TooMany(ProblemReportStore store, int slot, DateTimeOffset now)
    {
        var ages = store.List(slot).Where(r => r.Source is ProblemReport.FromHelpPage or ProblemReport.FromRating && r.Time <= now).Select(r => now - r.Time).ToList();
        return ages.Count(a => a < TimeSpan.FromHours(1)) >= MaxPerHour || ages.Count(a => a < TimeSpan.FromDays(1)) >= MaxPerDay;
    }

    public object Do(RoomHelpVisit visit, string action, JsonElement body)
    {
        var what = RoomHelpService.Text(body, "what");
        what = string.IsNullOrEmpty(what) ? null : RoomHelpTrouble.Symptom(what);
        var text = RoomHelpService.Text(body, "text", ProblemReportService.MaxText);
        var now = _clock();
        if (TooMany(problems.Store, visit.Slot, now))
            throw new RoomHelpRefused(429, "Several problems were already reported from this page. Somebody will look at them. If it can't wait, call the person who looks after the room.");
        ProblemResult r;
        try { r = problems.Report(new ProblemRequest(visit.Slot, what, text, RoomHelpTrouble.Who, ProblemReport.FromHelpPage)); }
        catch (ArgumentException) { throw RoomHelpRefused.Bad(); }
        catch (InvalidOperationException) { throw new RoomHelpRefused(500, "The report couldn't be saved. Please tell the person who looks after the room."); }
        if (r.Report == null) throw new RoomHelpRefused(429, r.Message, r.RetryAt - now);
        if (r.Report.Issue != null) return new { message = "Thank you. This problem is known already, and your report was added to it." };
        return new { message = "Thank you. The problem was reported to the people who look after this room." };
    }
}
