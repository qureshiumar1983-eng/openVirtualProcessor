using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Security;

namespace OpenVP.Tests;

/// <summary>Fix playbooks (OpenVP.Core.Playbooks): the format and its checks, the store, matching, sessions with their limits, and the real executor on a slot.</summary>
public static class PlaybookTests
{
    // ------------------------------------------------------------------ helpers

    /// <summary>A playbook around some steps.</summary>
    private static string Doc(string steps, string id = "test-book", string extra = "\"appliesTo\": { \"symptoms\": [\"no-picture\"] }", int version = 1) =>
        $$"""{ "id": "{{id}}", "title": "Test book", "version": {{version}}, {{extra}}, "steps": [ {{steps}} ] }""";

    private const string Ends = """
        { "id": "ok", "kind": "end", "result": "fixed", "text": "Works again." },
        { "id": "nok", "kind": "end", "result": "escalate", "text": "Call someone." }
        """;

    private static string Act(string approved, string more = "", string risk = "low", string what = "\"do\": \"press\", \"control\": \"Power\"") =>
        $$"""{ "id": "go", "kind": "act", "text": "Press it.", {{what}}, "risk": "{{risk}}", "approvedFor": {{approved}}, "onPass": "ok", "onFail": "nok" {{more}} }""";

    private static List<string> ProblemsOf(string json) => Assert.Throws<PlaybookFormatException>(() => Playbook.Parse(json)).Problems.Select(p => p.ToString()).ToList();

    private static void HasProblem(string json, string part, string what)
    {
        var p = ProblemsOf(json);
        Assert.True(p.Any(x => x.Contains(part, StringComparison.Ordinal)), $"{what}: expected \"{part}\" in: {string.Join(" | ", p)}");
    }

    private sealed class FakeRoom : IPlaybookRoom
    {
        public readonly Dictionary<string, object> Values = new();
        public bool Running = true;
        public PlaybookReading Read(PlaybookSituation where, IReadOnlyCollection<string> names) => new(
            names.Where(Values.ContainsKey).ToDictionary(n => n, n => Values[n]), names.Where(n => n.StartsWith('@') && !Values.ContainsKey(n)).ToList(), Running);
        public string? Control(PlaybookSituation where, string name) => name == "@none" ? null : name.TrimStart('@');
    }

    private sealed class FakeExecutor : IPlaybookExecutor
    {
        public readonly List<PlaybookActRequest> Ran = new();
        public Func<PlaybookActRequest, CancellationToken, Task<PlaybookActOutcome>> Run = (_, _) => Task.FromResult(new PlaybookActOutcome(PlaybookActStatus.Done, "Pressed Power."));
        public Task<PlaybookActOutcome> RunAsync(PlaybookActRequest request, CancellationToken cancel) { lock (Ran) Ran.Add(request); return Run(request, cancel); }
    }

    private sealed class Rig : IDisposable
    {
        public readonly string Dir = Paths.TempData();
        public DateTimeOffset Now = new(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
        public readonly PlaybookStore Store;
        public readonly FakeRoom Room = new();
        public readonly FakeExecutor Exec = new();
        public readonly SlotLocks Locks;
        public readonly PlaybookEngine Engine;
        public readonly List<PlaybookSessionView> Finished = new();
        public readonly List<PlaybookHistoryEntry> Acted = new();
        public Rig(PlaybookEngineOptions? o = null)
        {
            Store = new PlaybookStore(Dir);
            Locks = new SlotLocks(null, () => Now);
            Engine = new PlaybookEngine(Store, Room, Exec, Locks, o, () => Now, autoTick: false);
            Engine.Finished += Finished.Add;
            Engine.Acted += (_, e) => Acted.Add(e);
        }
        public PlaybookSessionView Start(string steps, PlaybookActor? by = null, int slot = 1)
        {
            Store.Save(Doc(steps));
            return Engine.Start("test-book", new PlaybookSituation { Slot = slot }, by ?? PlaybookActor.InTheRoom);
        }
        public void Pass(double seconds) { Now = Now.AddSeconds(seconds); Engine.Tick(); }
        public void Dispose() { Engine.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
    }

    private static readonly PlaybookActor User = PlaybookActor.InTheRoom, Tech = new(PlaybookCaller.Technician, "Sam"), Auto = PlaybookActor.Automatic;
    private static void Refused(PlaybookRefusal reason, Action a, string what) => Assert.Equal(reason, Assert.Throws<PlaybookSessionException>(a).Reason, what);

    // ------------------------------------------------------------------ format and checks

    [Test]
    public static void Built_in_playbooks_are_valid_safe_and_survive_a_round_trip()
    {
        Assert.Equal(8, BuiltInPlaybooks.All.Count, "built-in playbooks");
        foreach (var pb in BuiltInPlaybooks.All)
        {
            Assert.Equal(pb.ToJson(), Playbook.Parse(pb.ToJson()).ToJson(), pb.Id + " round trip");
            Assert.True(pb.Steps.OfType<EndStep>().Any(e => e.Result == PlaybookResult.Fixed) && pb.Steps.OfType<EndStep>().Any(e => e.Result == PlaybookResult.Escalate), pb.Id + " can fix and escalate");
            Assert.True(!PlaybookValidator.CanRunAutomatically(pb), pb.Id + " never acts by itself");
            Assert.True(pb.AppliesTo.Maker == null && pb.AppliesTo.Model == null, pb.Id + " names no maker or model");
            foreach (var a in pb.Steps.OfType<ActStep>().Where(a => a.Action.Do == "restart")) Assert.Equal(PlaybookApproval.Technician, a.ApprovedFor, pb.Id + " restarts for a technician only");
            foreach (var s in pb.Steps.Where(s => s is SayStep { Audience: PlaybookAudience.User } or AskStep { Audience: PlaybookAudience.User }))
                foreach (var bad in new[] { "ladder", "unscrew", "unplug", "breaker", "fuse", "remove the cover", "outlet", "behind the rack" })
                    Assert.True(!s.Text.Contains(bad, StringComparison.OrdinalIgnoreCase), $"{pb.Id}/{s.Id} asks the person in the room for \"{bad}\"");
            // Every named signal is one the documentation lists.
            var names = pb.Steps.OfType<CheckStep>().SelectMany(c => c.Condition.Signals).Concat(pb.Steps.OfType<ActStep>().Select(a => a.Action.Control).OfType<string>());
            foreach (var n in names) Assert.True(n[0] == '@' && PlaybookNames.All.Any(x => "@" + x.Name == n), $"{pb.Id} uses {n}");
        }
        foreach (var s in PlaybookSymptoms.All) Assert.True(BuiltInPlaybooks.All.Any(p => p.AppliesTo.Symptoms.Contains(s.Id)), "a playbook for " + s.Id);
    }

    /// <summary>Whatever anyone answers, and whatever the room does, a built-in playbook comes to an end: walks each one many ways.</summary>
    [Test]
    public static void Built_in_playbooks_always_end_for_every_caller()
    {
        var rnd = new Random(7);
        foreach (var by in new[] { User, Tech, new PlaybookActor(PlaybookCaller.Programmer, "Pat"), Auto })
            foreach (var pb in BuiltInPlaybooks.All)
                for (var round = 0; round < 12; round++)
                {
                    using var r = new Rig();
                    foreach (var n in PlaybookNames.All) if (rnd.Next(3) > 0) r.Room.Values["@" + n.Name] = rnd.Next(2) == 0;
                    var v = r.Engine.Start(pb.Id, new PlaybookSituation { Slot = 1 }, by);
                    for (var i = 0; i < 400 && v.Phase != PlaybookPhase.Over; i++)
                    {
                        if (v.Phase == PlaybookPhase.Check) { r.Pass(30); v = r.Engine.Get(v.Id)!; continue; }
                        v = v.Phase == PlaybookPhase.Answer ? r.Engine.Answer(v.Id, v.Seq, v.Step!.Answers[rnd.Next(v.Step.Answers.Count)].Id, by) : r.Engine.Continue(v.Id, v.Seq, by);
                    }
                    Assert.Equal(PlaybookPhase.Over, v.Phase, $"{pb.Id} for {by.Caller}");
                    if (by.Caller is PlaybookCaller.User or PlaybookCaller.Automatic) Assert.True(r.Exec.Ran.All(x => x.Action.Do != "restart"), $"{pb.Id} restarted for {by.Caller}");
                    if (by == Auto) Assert.Equal(0, r.Exec.Ran.Count, pb.Id + " did something by itself");
                }
    }

    [Test]
    public static void The_example_in_the_documentation_works()
    {
        var doc = File.ReadAllText(Path.Combine(Paths.RepoRoot, "docs", "playbooks.md"));
        var from = doc.IndexOf("```jsonc", StringComparison.Ordinal) + 8;
        Assert.Equal("projector-lamp", Playbook.Parse(doc[from..doc.IndexOf("```", from, StringComparison.Ordinal)]).Id, "the example");
        foreach (var pb in BuiltInPlaybooks.All) Assert.True(doc.Contains($"| `{pb.Id}` |"), pb.Id + " is listed");
    }

    [Test]
    public static void Steps_that_cant_be_followed_are_reported()
    {
        const string say = """{ "id": "a", "kind": "say", "text": "Look.", "next": "b" }""";
        HasProblem(Doc(say + "," + Ends), "\"b\", which isn't a step", "an unknown target");
        HasProblem(Doc("""{ "id": "a", "kind": "say", "text": "Look.", "next": "ok" },""" + Ends), "nok: Nothing leads to this step", "an unreachable step");
        HasProblem(Doc("""{ "id": "a", "kind": "say", "text": "1", "next": "b" }, { "id": "b", "kind": "say", "text": "2", "next": "a" }, { "id": "ok", "kind": "end", "result": "fixed", "text": "x" }"""), "a, b only lead back to each other", "a loop without an exit");
        HasProblem(Doc("""{ "id": "a", "kind": "ask", "text": "?", "answers": [ {"id":"y","text":"Y","next":"ok"}, {"id":"n","text":"N","next":"b"} ] }, { "id": "b", "kind": "say", "text": "2", "next": "b" }, { "id": "ok", "kind": "end", "result": "fixed", "text": "x" }"""), "no way to an end from here: b", "a step that only leads to itself, beside a good path");
        HasProblem(Doc("""{ "id": "a", "kind": "say", "text": "1", "next": "a" }"""), "never ends", "no end at all");
        HasProblem(Doc("""{ "id": "a", "kind": "say", "text": "1" }"""), "last step needs \"next\"", "falling off the end");
        HasProblem(Doc("""{ "id": "ok", "kind": "say", "text": "1" },""" + Ends), "Two steps have this id", "a double id");
        HasProblem(Doc(""), "no steps", "no steps");

        // A loop with a way out is what "try again" looks like; leaving out next means the following step.
        var pb = Playbook.Parse(Doc("""{ "id": "a", "kind": "say", "text": "Try." }, { "id": "b", "kind": "ask", "text": "Better?", "answers": [ {"id":"y","text":"Y","next":"ok"}, {"id":"n","text":"N","next":"a"} , {"id":"x","text":"Give up","next":"nok"} ] },""" + Ends));
        Assert.Equal("b", ((SayStep)pb.Steps[0]).Next, "next is the following step");
    }

    [Test]
    public static void Mistakes_in_the_file_are_reported_plainly()
    {
        HasProblem("{ nope", "isn't valid JSON", "bad JSON");
        HasProblem("[]", "JSON object", "not an object");
        HasProblem(Doc(Act("[\"user\"]") + "," + Ends).Replace("\"approvedFor\": [\"user\"],", ""), "go: \"approvedFor\" is missing", "no approval");
        HasProblem(Doc(Act("[\"everyone\"]") + "," + Ends), "can't have \"everyone\"", "an unknown approval");
        HasProblem(Doc(Act("[]") + "," + Ends), "\"approvedFor\" is empty", "an empty approval");
        HasProblem(Doc(Act("[\"user\"]").Replace("\"risk\": \"low\",", "") + "," + Ends), "\"risk\" is missing", "no risk");
        HasProblem(Doc(Act("[\"technician\"]", what: "\"do\": \"restart\"") + "," + Ends), "risk is medium or high", "a harmless restart");
        HasProblem(Doc(Act("[\"technician\",\"automatic\"]", risk: "high") + "," + Ends), "only be approved for a technician", "high risk by itself");
        HasProblem(Doc(Act("[\"user\"]", what: "\"do\": \"set\", \"control\": \"Vol\"") + "," + Ends), "\"set\" needs a \"value\"", "set without value");
        HasProblem(Doc(Act("[\"user\"]", ", \"retry\": 1") + "," + Ends), "Unknown property \"retry\"", "an unknown property");
        HasProblem(Doc("""{ "id": "a", "kind": "say", "text": "x", "photo": "../secret.png", "next": "ok" },""" + Ends), "not a file or an address", "a photo path");
        HasProblem(Doc("""{ "id": "a", "kind": "check", "text": "x", "condition": "A=1 and (", "withinSeconds": 1, "onPass": "ok", "onFail": "nok" },""" + Ends), "\"condition\" can't be read", "a bad condition");
        HasProblem(Doc("""{ "id": "a", "kind": "check", "text": "x", "condition": "A=1 for 10s", "withinSeconds": 5, "onPass": "ok", "onFail": "nok" },""" + Ends), "can never pass", "a hold longer than the wait");
        HasProblem(Doc("""{ "id": "a", "kind": "check", "text": "x", "condition": "1=1", "withinSeconds": 5, "onPass": "ok", "onFail": "nok" },""" + Ends), "reads no signal", "a constant condition");
        HasProblem(Doc("""{ "id": "a", "kind": "check", "text": "x", "condition": "A=1", "withinSeconds": 5 },""" + Ends), "onPass", "a check that doesn't branch");
        HasProblem(Doc("""{ "id": "a", "kind": "ask", "text": "x", "answers": [ {"id":"y","text":"Y","next":"ok"} ] },""" + Ends), "2 to 12 answers", "one answer");
        HasProblem(Doc(Act("[\"user\"]") + "," + Ends, extra: "\"appliesTo\": {}"), "Say what the playbook is for", "for nothing");
        HasProblem(Doc(Act("[\"user\"]") + "," + Ends, extra: "\"appliesTo\": { \"alertKinds\": [\"bogus\"], \"model\": \"*\" }"), "no alert kind \"bogus\"", "an unknown alert kind");
        foreach (var id in new[] { "../evil", "a/b", "Con", "con", "nul", "com1", "", "x.json", "-a", "a\n", new string('a', 65) }) Assert.True(!Playbook.IsValidId(id), $"id \"{id}\"");
        Assert.True(Playbook.IsValidId("no-picture-2"), "a good id");
        HasProblem("{\"id\":\"" + new string('a', Playbook.MaxBytes) + "\"}", "too large", "a huge file");
    }

    // ------------------------------------------------------------------ store

    [Test]
    public static void Store_saves_overrides_and_brings_built_in_ones_back()
    {
        var dir = Paths.TempData();
        try
        {
            var store = new PlaybookStore(dir);
            var changed = new List<string>();
            store.Changed += changed.Add;
            Assert.True(!Directory.Exists(store.Folder), "nothing is written until something is saved");

            var mine = Doc(Act("[\"user\"]") + "," + Ends);
            Assert.Equal(1, store.Save(mine, 0).Playbook.Version, "a new one keeps its version");
            Assert.Equal(1, store.Save(mine).Playbook.Version, "the same again changes nothing");
            Assert.Equal(1, changed.Count, "one change");
            Assert.Equal(2, store.Save(mine.Replace("Test book", "Better book"), 1).Playbook.Version, "a change raises the version");
            Assert.True(Assert.Throws<PlaybookConflictException>(() => store.Save(mine, 1)).Message.Contains("version 2"), "someone else was first");
            Assert.Throws<PlaybookConflictException>(() => store.Save(mine, 0));

            var builtIn = store.Get("no-sound")!;
            Assert.Equal(PlaybookSource.BuiltIn, builtIn.Source, "ships with OpenVP");
            var edited = store.Save((builtIn.Playbook with { Enabled = false }).ToJson(), 1);
            Assert.Equal(PlaybookSource.Changed, edited.Source, "a changed built-in");
            var again = new PlaybookStore(dir);
            Assert.True(again.Get("no-sound") is { Source: PlaybookSource.Changed, Playbook: { Enabled: false, Version: 2 } }, "read back from disk");
            Assert.Equal("Better book", again.Get("test-book")!.Playbook.Title, "read back from disk");
            Assert.Equal(9, again.List().Count, "8 built-in and one more");
            Assert.True(again.Delete("no-sound") && again.Get("no-sound") is { Source: PlaybookSource.BuiltIn, Playbook.Enabled: true }, "deleting brings the built-in one back");
            Assert.True(!again.Delete("no-sound") && !again.Delete("../../etc/passwd") && again.Get("../x") == null, "nothing else to delete");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public static void Store_survives_damaged_and_misplaced_files()
    {
        var dir = Paths.TempData();
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(dir, "playbooks")).FullName;
            File.WriteAllText(Path.Combine(folder, "no-picture.json"), "{ half a fi");
            File.WriteAllText(Path.Combine(folder, "other-name.json"), Doc(Act("[\"user\"]") + "," + Ends));
            File.WriteAllText(Path.Combine(folder, "huge.json"), new string(' ', Playbook.MaxBytes + 1));
            var store = new PlaybookStore(dir);
            Assert.Equal(3, store.Problems.Count, "problems");
            Assert.True(store.Problems.Any(p => p.File == "other-name.json" && p.Message.Contains("test-book.json")), "says what the file has to be called");
            Assert.Equal(PlaybookSource.BuiltIn, store.Get("no-picture")!.Source, "the built-in one is used instead of the damaged file");
            store.Save((store.Get("no-picture")!.Playbook with { Title = "Ours" }).ToJson());
            Assert.True(File.Exists(Path.Combine(folder, "no-picture.json.bad")), "the damaged file is kept");
            Assert.Equal(2, store.Problems.Count, "and is no problem any more");
            File.Delete(Path.Combine(folder, "no-picture.json"));
            store.Reload();
            Assert.Equal(PlaybookSource.BuiltIn, store.Get("no-picture")!.Source, "reload reads the folder again");
        }
        finally { Directory.Delete(dir, true); }
    }

    // ------------------------------------------------------------------ matching

    private static StoredPlaybook Book(string id, string scope, string? when = null) =>
        new(Playbook.Parse(Doc(Act("[\"user\"]") + "," + Ends, id, $"\"appliesTo\": {{ {scope} }}" + (when == null ? "" : $", \"when\": \"{when}\""))), PlaybookSource.Own);

    [Test]
    public static void Matcher_ranks_and_explains()
    {
        var books = new[]
        {
            Book("general", "\"symptoms\": [\"no-picture\"]"),
            Book("model", "\"symptoms\": [\"no-picture\"], \"deviceKinds\": [\"display\"], \"maker\": \"acme\", \"model\": \"VX-4*\""),
            Book("other-model", "\"symptoms\": [\"no-picture\"], \"model\": \"ZZ*\""),
            Book("sound", "\"symptoms\": [\"no-sound\"]"),
            Book("alert", "\"alertKinds\": [\"device.offline\"], \"deviceKinds\": [\"display\"]"),
            Book("tests", "\"failedTests\": [\"*picture*\"], \"roomTypes\": [\"boardroom\"]"),
        };
        var m = PlaybookMatcher.Match(books, new PlaybookSituation
        {
            Slot = 1, Symptoms = ["no-picture"], DeviceKind = "Display", Maker = "ACME", Model = "vx-4100", AlertKind = AlertKinds.DeviceOffline, FailedTest = "Shows a Picture"
        });
        Assert.Equal("model,alert,general,tests", string.Join(",", m.Select(x => x.Id)), "order");
        Assert.True(m[0].Reasons[0].Contains("There's no picture") && m[0].Reasons.Any(r => r.Contains("vx-4100")) && m[0].Reasons.Any(r => r.Contains("ACME")), "says why: " + string.Join(" | ", m[0].Reasons));
        Assert.True(m[^1].Notes.Any(n => n.Contains("boardroom") && n.Contains("isn't known")), "says what isn't known: " + string.Join(" | ", m[^1].Notes));

        Assert.Equal(0, PlaybookMatcher.Match(books, new PlaybookSituation { Slot = 1 }).Count, "nothing known, nothing offered");
        Assert.Equal("alert,model", string.Join(",", PlaybookMatcher.Match(books, new PlaybookSituation { DeviceKind = "display" }).Select(x => x.Id).Order()), "browsing by device");
        Assert.True(PlaybookMatcher.Match(new[] { books[0] with { Playbook = books[0].Playbook with { Enabled = false } } }, new PlaybookSituation { Symptoms = ["no-picture"] }).Count == 0, "one that is off isn't offered");
        Assert.Equal("no-picture", PlaybookMatcher.Match(BuiltInPlaybooks.All.Select(p => new StoredPlaybook(p, PlaybookSource.BuiltIn)), new PlaybookSituation { Symptoms = ["no-picture"] }).Single().Id, "built-in");
    }

    [Test]
    public static void Matcher_uses_the_condition_only_when_it_can_be_told()
    {
        var room = new FakeRoom();
        var where = new PlaybookSituation { Slot = 1, Symptoms = ["no-picture"] };
        var off = Book("off", "\"symptoms\": [\"no-picture\"]", "not Disp_Online");
        var only = Book("only", "", "not Disp_Online");
        Assert.True(PlaybookMatcher.Match(off, where, room) is { Score: PlaybookMatcher.SymptomPoints, Notes.Count: 1 }, "an unknown signal doesn't make \"not\" true");
        Assert.True(PlaybookMatcher.Match(only, where, room) == null, "with nothing else to go by it isn't offered");
        room.Values["Disp_Online"] = false;
        Assert.True(PlaybookMatcher.Match(off, where, room) is { } hit && hit.Score > PlaybookMatcher.SymptomPoints && hit.Reasons.Any(r => r.Contains("not Disp_Online")), "true now counts and is named");
        Assert.True(PlaybookMatcher.Match(only, where, room) != null, "a condition alone is enough");
        room.Values["Disp_Online"] = true;
        Assert.True(PlaybookMatcher.Match(off, where, room) == null, "false now rules it out");
    }

    // ------------------------------------------------------------------ sessions

    private const string AskThenPress = """
        { "id": "see", "kind": "say", "text": "Look at the screen." , "photo": "screen-front" },
        { "id": "q", "kind": "ask", "text": "Is it dark?", "answers": [ {"id":"yes","text":"Yes","next":"go"}, {"id":"no","text":"No","next":"nok"} ] },
        { "id": "go", "kind": "act", "text": "Turn it on.", "do": "press", "control": "Power", "risk": "low", "approvedFor": "user", "onPass": "c", "onFail": "nok" },
        { "id": "c", "kind": "check", "text": "Waiting for it", "condition": "Disp_On=1 for 2s", "withinSeconds": 30, "onPass": "ok", "onFail": "nok" },
        """ + Ends;

    [Test]
    public static void A_session_goes_through_every_kind_of_step()
    {
        using var r = new Rig();
        r.Room.Values["Disp_On"] = false;
        var v = r.Start(AskThenPress);
        Assert.True(v.Phase == PlaybookPhase.Read && v.Step is { Id: "see", Photo: "screen-front" }, "starts with the instruction");
        var first = v.Seq;
        v = r.Engine.Continue(v.Id, v.Seq, User);
        Refused(PlaybookRefusal.Stale, () => r.Engine.Continue(v.Id, first, User), "a double click");
        Refused(PlaybookRefusal.Invalid, () => r.Engine.Continue(v.Id, v.Seq, User), "a question needs an answer");
        Refused(PlaybookRefusal.Invalid, () => r.Engine.Answer(v.Id, v.Seq, "maybe", User), "an answer it doesn't have");
        v = r.Engine.Answer(v.Id, v.Seq, "yes", User);
        Assert.True(v.Phase == PlaybookPhase.Agree && v.Step!.Risk == "low" && r.Exec.Ran.Count == 0, "an action waits for a yes");
        v = r.Engine.Continue(v.Id, v.Seq, User);
        Assert.True(r.Exec.Ran is [{ Action.Control: "Power", Slot: 1, PlaybookId: "test-book", StepId: "go" }], "ran once");
        Assert.True(v.Phase == PlaybookPhase.Check && v.Step!.SecondsLeft == 30, "waits for the check");
        r.Pass(5); r.Room.Values["Disp_On"] = true; r.Pass(1); r.Pass(1);
        Assert.Equal(PlaybookPhase.Check, r.Engine.Get(v.Id)!.Phase, "true for 1 s isn't enough");
        r.Room.Values["Disp_On"] = false; r.Pass(1); r.Room.Values["Disp_On"] = true; r.Pass(1); r.Pass(1);
        Assert.Equal(PlaybookPhase.Check, r.Engine.Get(v.Id)!.Phase, "the time starts again after it went false");
        r.Pass(1);
        v = r.Engine.Get(v.Id)!;
        Assert.True(v is { Phase: PlaybookPhase.Over, Result: PlaybookResult.Fixed, Message: "Works again." }, "fixed");
        Assert.Equal("done,answered,done,passed", string.Join(",", v.History.Select(h => h.Outcome)), "history");
        Assert.True(r.Finished.Count == 1 && r.Acted is [{ Detail: "Pressed Power.", By: "the person in the room" }], "events");
        Refused(PlaybookRefusal.Stale, () => r.Engine.Continue(v.Id, v.Seq, User), "it is over");
        Refused(PlaybookRefusal.NotFound, () => r.Engine.Continue("nope", 1, User), "no such session");
        Refused(PlaybookRefusal.NotFound, () => r.Engine.Start("nope", new PlaybookSituation { Slot = 1 }, User), "no such playbook");
    }

    [Test]
    public static void An_escalation_says_what_was_tried()
    {
        using var r = new Rig();
        r.Room.Values["Disp_On"] = false;
        r.Exec.Run = (_, _) => throw new InvalidOperationException("the port is closed");
        var v = r.Start(AskThenPress);
        v = r.Engine.Continue(v.Id, v.Seq, User);
        v = r.Engine.Answer(v.Id, v.Seq, "yes", User);
        r.Now = r.Now.AddMinutes(4);
        v = r.Engine.Continue(v.Id, v.Seq, User);
        Assert.Equal(PlaybookResult.Escalate, v.Result, "a failed action goes to onFail, also when the executor throws");
        foreach (var part in new[] { "Test book: needs someone", "Slot 1", "took 4 minutes", "Is it dark? → Yes", "Turn it on. → didn't work: the port is closed", "In the end: Call someone." })
            Assert.True(v.Summary!.Contains(part), $"\"{part}\" in:\n{v.Summary}");
    }

    [Test]
    public static void Checks_fail_in_time_and_tell_unavailable_from_false()
    {
        const string check = """{ "id": "c", "kind": "check", "text": "x", "condition": "COND", "withinSeconds": 20, "onPass": "ok", "onFail": "nok", "onUnavailable": "un" }, { "id": "un", "kind": "end", "result": "not-fixed", "text": "Can't tell." },""" + Ends;
        using var r = new Rig();
        r.Room.Values["A"] = false;
        var v = r.Start(check.Replace("COND", "A=1"));
        r.Pass(19); Assert.Equal(PlaybookPhase.Check, r.Engine.Get(v.Id)!.Phase, "still time");
        r.Pass(1); Assert.Equal("Call someone.", r.Engine.Get(v.Id)!.Message, "time is up");

        Assert.Equal("Can't tell.", r.Start(check.Replace("COND", "not @display.fault")).Message, "a name this room doesn't have can't be told, and \"not\" doesn't pass because of it");
        v = r.Start(check.Replace("COND", "not B"));
        r.Pass(5); Assert.Equal(PlaybookPhase.Check, r.Engine.Get(v.Id)!.Phase, "a signal may still come");
        r.Pass(5); Assert.Equal("Can't tell.", r.Engine.Get(v.Id)!.Message, "it didn't");
        r.Room.Running = false;
        v = r.Start(check.Replace("COND", "C=1"));
        r.Pass(15); Assert.Equal(PlaybookPhase.Check, r.Engine.Get(v.Id)!.Phase, "a program that is starting gets all the time");
        r.Room.Running = true; r.Room.Values["C"] = true;
        r.Pass(1); Assert.Equal(PlaybookResult.Fixed, r.Engine.Get(v.Id)!.Result, "and then it is there");
    }

    [Test]
    public static void Actions_run_only_for_whom_they_are_approved()
    {
        using var r = new Rig();
        PlaybookSessionView Try(string approved, PlaybookActor by, string risk = "low")
        {
            var v = r.Start(Act(approved, risk: risk) + "," + Ends, by);
            return v.Phase == PlaybookPhase.Agree ? r.Engine.Continue(v.Id, v.Seq, by) : v;
        }
        var refused = Try("[\"technician\"]", User);
        Assert.True(refused.Result == PlaybookResult.Escalate && r.Exec.Ran.Count == 0, "not for the person in the room");
        Assert.True(refused.History is [{ Outcome: "refused" } h] && h.Detail!.Contains("isn't approved for a user") && refused.Summary!.Contains("not done"), "recorded");
        Assert.Equal(1, r.Acted.Count, "a refusal is an event too");
        Assert.Equal(PlaybookResult.Fixed, Try("[\"technician\"]", Tech, "high").Result, "for a technician");
        Assert.Equal(PlaybookResult.Fixed, Try("[\"user\"]", Tech).Result, "a technician may do what a user may");
        Assert.Equal(PlaybookResult.Escalate, Try("[\"automatic\"]", Tech).Result, "approved for automatic only isn't approved for people");
        r.Exec.Ran.Clear();
        Assert.Equal(PlaybookResult.Escalate, Try("[\"user\", \"technician\"]", Auto).Result, "people's approval doesn't cover automatic");
        Assert.Equal(0, r.Exec.Ran.Count, "nothing ran");
        Assert.Equal(PlaybookResult.Fixed, Try("[\"automatic\"]", Auto).Result, "automatic runs at once, nobody has to agree");

        // A signed-in caller needs the permission and the slot as well.
        var viewer = PlaybookActor.For(Principal.ForRole(Role.Viewer, "Vi", "::1"));
        Assert.Equal(PlaybookCaller.User, viewer.Caller, "a viewer is a user");
        Assert.True(Try("[\"user\"]", viewer).History[0].Detail!.Contains("permission"), "a viewer can't press");
        var tech = PlaybookActor.For(Principal.ForRole(Role.Technician, "Tim", "::1", slots: [2]));
        Assert.Equal(PlaybookCaller.Technician, tech.Caller, "a technician");
        Refused(PlaybookRefusal.Forbidden, () => Try("[\"user\"]", tech), "another slot");
        Assert.Equal(PlaybookCaller.Programmer, PlaybookActor.For(Principal.ForRole(Role.Programmer, "Pam", "::1")).Caller, "a programmer");

        // Nor can someone lower step into a technician's session, or a person into an automatic one.
        var open = r.Start(Act("[\"technician\"]") + "," + Ends, Tech);
        Refused(PlaybookRefusal.Forbidden, () => r.Engine.Continue(open.Id, open.Seq, User), "the person in the room can't agree for the technician");
        Refused(PlaybookRefusal.Forbidden, () => r.Engine.Stop(open.Id, User), "nor stop it");
        Assert.True(r.Engine.Decline(open.Id, open.Seq, Tech) is { Result: PlaybookResult.Escalate, History: [{ Outcome: "declined" }] }, "a no goes on without doing it");
    }

    [Test]
    public static void Actions_honour_slot_locks_at_the_moment_they_run()
    {
        using var r = new Rig();
        var sam = PlaybookActor.For(Principal.ForRole(Role.Technician, "Sam", "::1"));
        var tim = PlaybookActor.For(Principal.ForRole(Role.Technician, "Tim", "::1"));
        const string stepsApproved = "[\"user\",\"technician\",\"automatic\"]";
        var early = r.Start(Act(stepsApproved) + "," + Ends, tim);
        Assert.Equal(PlaybookPhase.Agree, early.Phase, "offered while the slot is free");
        r.Locks.Lock(1, sam.Who!, "Live event", r.Now.AddHours(1));
        var v = r.Engine.Continue(early.Id, early.Seq, tim);
        Assert.True(r.Exec.Ran.Count == 0 && v.History[0] is { Outcome: "refused" } h && h.Detail!.Contains("locked by Sam: Live event"), "locked meanwhile");
        foreach (var by in new[] { User, Tech, Auto }) Assert.Equal("refused", r.Start(Act(stepsApproved) + "," + Ends, by).History[0].Outcome, $"{by.Name} is stopped");
        v = r.Start(Act(stepsApproved) + "," + Ends, sam);
        Assert.Equal(PlaybookResult.Fixed, r.Engine.Continue(v.Id, v.Seq, sam).Result, "the one who locked it may");
        r.Now = r.Now.AddHours(2);
        Assert.Equal(PlaybookResult.Fixed, r.Start(Act(stepsApproved) + "," + Ends, Auto).Result, "the lock has expired");
    }

    [Test]
    public static void Steps_for_someone_else_are_passed_over_or_handed_over()
    {
        const string steps = """
            { "id": "t", "kind": "say", "audience": "technician", "text": "Meter it.", "next": "ok", "ifNotAudience": "p" },
            { "id": "p", "kind": "ask", "audience": "programmer", "text": "Trace?", "answers": [ {"id":"y","text":"Y","next":"ok"}, {"id":"n","text":"N","next":"nok"} ] },
            """ + Ends;
        using var r = new Rig();
        var v = r.Start(steps);
        Assert.True(v is { Result: PlaybookResult.Escalate, Message: "The next step needs a programmer." } && v.History.Count == 2, "skips to the way round, then hands over");
        Assert.True(v.Summary!.Contains("Nothing was tried"), "what was skipped wasn't tried");
        Assert.Equal(PlaybookPhase.Read, r.Start(steps, Tech).Phase, "a technician reads it");
        Assert.Equal(PlaybookPhase.Read, r.Start(steps, new(PlaybookCaller.Programmer, "Pam")).Phase, "and so does a programmer");

        // With nobody there, only checks and approved actions are left.
        const string auto = """
            { "id": "s", "kind": "say", "text": "Hello.", "ifNotAudience": "go", "next": "go" },
            """;
        Assert.True(PlaybookValidator.CanRunAutomatically(Playbook.Parse(Doc(auto + Act("[\"automatic\"]") + "," + Ends))), "can");
        Assert.True(!PlaybookValidator.CanRunAutomatically(Playbook.Parse(Doc(auto + Act("[\"user\"]") + "," + Ends))), "can't");
        Assert.True(!PlaybookValidator.CanRunAutomatically(Playbook.Parse(Doc("""{ "id": "c", "kind": "check", "text": "x", "condition": "A=1", "withinSeconds": 5, "onPass": "ok", "onFail": "nok" },""" + Ends))), "only waiting doesn't fix anything");
        Assert.Equal(PlaybookResult.Fixed, r.Start(auto + Act("[\"automatic\"]") + "," + Ends, Auto).Result, "and does");
    }

    [Test]
    public static void Loops_and_repeated_actions_are_cut_off()
    {
        using var r = new Rig();
        // Act, check, act again, for ever: the only way out never comes.
        r.Room.Values["A"] = false;
        var v = r.Start("""
            { "id": "go", "kind": "act", "text": "Again.", "do": "press", "control": "P", "risk": "low", "approvedFor": "automatic", "onPass": "c", "onFail": "c" },
            { "id": "c", "kind": "check", "text": "x", "condition": "A=1", "withinSeconds": 0, "onPass": "ok", "onFail": "go" },
            { "id": "ok", "kind": "end", "result": "fixed", "text": "x" }
            """, Auto);
        for (var i = 0; i < 20 && v.Phase != PlaybookPhase.Over; i++) { r.Pass(1); v = r.Engine.Get(v.Id)!; }
        Assert.Equal(3, r.Exec.Ran.Count, "the same action at most three times");
        Assert.True(v is { Result: PlaybookResult.Escalate } && v.Message!.Contains("going round") && v.History.Count <= 200, "then it gives up: " + v.Message);
        Assert.True(v.Summary!.Length < 12_000, "a bounded summary");
    }

    [Test]
    public static void Questions_time_out_and_left_sessions_end()
    {
        using var r = new Rig(new PlaybookEngineOptions { MaxActivePerSlot = 2, MaxFinished = 3 });
        var v = r.Start("""{ "id": "q", "kind": "ask", "text": "?", "timeoutSeconds": 60, "onTimeout": "nok", "answers": [ {"id":"y","text":"Y","next":"ok"}, {"id":"n","text":"N","next":"nok"} ] },""" + Ends);
        r.Pass(59); Assert.Equal(PlaybookPhase.Answer, r.Engine.Get(v.Id)!.Phase, "still time");
        r.Pass(1); Assert.True(r.Engine.Get(v.Id) is { Result: PlaybookResult.Escalate, History: [{ Outcome: "timed-out" }] }, "nobody answered");

        var a = r.Start(AskThenPress); r.Pass(10);
        var b = r.Start(AskThenPress);
        Refused(PlaybookRefusal.Busy, () => r.Start(AskThenPress), "the slot is full");
        Assert.Equal(PlaybookPhase.Read, r.Start(AskThenPress, slot: 2).Phase, "another slot isn't");
        r.Pass(115);
        r.Start(AskThenPress);
        Assert.True(r.Engine.Get(a.Id) is { Result: PlaybookResult.NotFixed } && r.Engine.Get(b.Id)!.Phase == PlaybookPhase.Read, "the one left alone longest makes way");
        r.Pass(31 * 60);
        Assert.True(r.Engine.List(activeOnly: true).Count == 0, "all the others were left for half an hour");
        Assert.Equal(3, r.Engine.List().Count, "only the last few are kept");
        Assert.True(r.Engine.Get(v.Id) == null, "the oldest is gone");
    }

    [Test]
    public static void One_action_at_a_time_and_stopping_cancels_it()
    {
        using var r = new Rig();
        var gate = new TaskCompletionSource<PlaybookActOutcome>();
        CancellationToken token = default;
        r.Exec.Run = (_, c) => { token = c; return gate.Task; };
        var a = r.Start(Act("[\"user\"]") + "," + Ends);
        var b = r.Start(Act("[\"user\"]") + "," + Ends);
        a = r.Engine.Continue(a.Id, a.Seq, User);
        Assert.Equal(PlaybookPhase.Act, a.Phase, "busy with it");
        Refused(PlaybookRefusal.Invalid, () => r.Engine.Continue(a.Id, a.Seq, User), "not twice");
        Refused(PlaybookRefusal.Busy, () => r.Engine.Continue(b.Id, b.Seq, User), "not two in one slot");
        a = r.Engine.Stop(a.Id, User);
        Assert.True(a is { Phase: PlaybookPhase.Over, Result: PlaybookResult.NotFixed } && token.IsCancellationRequested, "stopped, and the action told to");
        Assert.Eventually(() => r.Engine.Get(a.Id)!.History is [{ Outcome: "failed", Detail: "It was stopped." }], "what became of the action is still recorded");
        Refused(PlaybookRefusal.Busy, () => r.Engine.Continue(b.Id, b.Seq, User), "the slot stays taken until the action is really over");
        gate.SetResult(new(PlaybookActStatus.Done, "Late."));
        r.Exec.Run = (_, _) => Task.FromResult(new PlaybookActOutcome(PlaybookActStatus.Done, "ok"));
        Assert.Equal(PlaybookResult.Fixed, r.Engine.Continue(b.Id, b.Seq, User).Result, "then the other can");
        Assert.Equal(1, r.Finished.Count(f => f.Id == a.Id), "ended once");
    }

    [Test]
    public static void An_action_that_hangs_counts_as_failed()
    {
        using var r = new Rig(new PlaybookEngineOptions { ActTimeout = TimeSpan.FromMilliseconds(60) });
        r.Exec.Run = (_, _) => new TaskCompletionSource<PlaybookActOutcome>().Task; // ignores the cancellation too
        var v = r.Start(Act("[\"user\"]") + "," + Ends);
        r.Engine.Continue(v.Id, v.Seq, User);
        Assert.Eventually(() => r.Engine.Get(v.Id)!.Result == PlaybookResult.Escalate, "goes on");
        Assert.True(r.Engine.Get(v.Id)!.History[0].Detail!.Contains("didn't finish"), "says so");
    }

    [Test]
    public static void The_engines_own_timer_moves_checks_on()
    {
        var dir = Paths.TempData();
        try
        {
            var room = new FakeRoom();
            room.Values["A"] = false;
            var store = new PlaybookStore(dir);
            store.Save(Doc("""{ "id": "c", "kind": "check", "text": "x", "condition": "A=1", "withinSeconds": 30, "onPass": "ok", "onFail": "nok" },""" + Ends));
            using var e = new PlaybookEngine(store, room, new FakeExecutor(), null, new PlaybookEngineOptions { TickEvery = TimeSpan.FromMilliseconds(20) });
            for (var i = 0; i < 2; i++) // the timer stops when nothing is open, and starts again
            {
                room.Values["A"] = false;
                var v = e.Start("test-book", new PlaybookSituation { Slot = 1 }, User);
                Thread.Sleep(60);
                room.Values["A"] = true;
                Assert.Eventually(() => e.Get(v.Id)!.Result == PlaybookResult.Fixed, "the timer looks again");
                Thread.Sleep(60);
            }
            var open = e.Start("no-sound", new PlaybookSituation { Slot = 1 }, User);
            e.Dispose();
            Assert.Equal("OpenVP was stopped.", e.Get(open.Id)!.Message, "closing ends what is open");
            Assert.Throws<ObjectDisposedException>(() => e.Start("no-sound", new PlaybookSituation { Slot = 1 }, User));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ------------------------------------------------------------------ on a real slot

    private sealed class RoomRuntime : IProgramRuntime
    {
        public readonly List<(string, object)> Sets = new();
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, SignalInfo> Sigs = new(new[]
        {
            KeyValuePair.Create("Pwr_On", new SignalInfo("Pwr_On", SigKind.Digital, false)),
            KeyValuePair.Create("Pwr_Fb", new SignalInfo("Pwr_Fb", SigKind.Digital, false)),
            KeyValuePair.Create("Vol", new SignalInfo("Vol", SigKind.Analog, (ushort)0)),
        });
        public string Kind => "fake";
        public string ProgramName => "Room";
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public IReadOnlyList<SignalInfo> GetSignals() => Sigs.Values.OrderBy(s => s.Name).ToList();
        public bool TrySetSignal(string name, object value)
        {
            if (!Sigs.TryGetValue(name, out var s)) return false;
            lock (Sets) Sets.Add((name, value));
            Sigs[name] = s with { Value = value };
            if (name == "Pwr_On" && value is true) Sigs["Pwr_Fb"] = Sigs["Pwr_Fb"] with { Value = true };
            return true;
        }
    }

    private sealed class Loader : IProgramLoader
    {
        public readonly List<RoomRuntime> Loaded = new();
        public bool Broken;
        public bool CanLoad(string path) => path.EndsWith(".fake");
        public IProgramRuntime Load(string path, ProgramSlot slot)
        {
            if (Broken) throw new InvalidDataException("damaged program");
            var r = new RoomRuntime(); Loaded.Add(r); return r;
        }
    }

    private sealed class Names : IPlaybookNames
    {
        public string? Find(PlaybookSituation where, string name) => name switch
        {
            PlaybookNames.DisplayOn => "Pwr_Fb", PlaybookNames.DisplayPowerOn => "Pwr_On", "gone" => "Not_There", "bad" => throw new InvalidOperationException("lookup"), _ => null
        };
    }

    [Test]
    public static void A_built_in_playbook_works_a_real_slot_through_named_signals()
    {
        var dir = Paths.TempData();
        using var p = new Processor(dir, 2);
        var loader = new Loader();
        p.AddLoader(loader);
        p.LoadProgram(1, Path.Combine(dir, "room.fake"));
        var now = DateTimeOffset.UtcNow;
        using var e = new PlaybookEngine(new PlaybookStore(dir), new SlotPlaybookRoom(p, new Names()), new SlotPlaybookExecutor(p), null, clock: () => now, autoTick: false);
        var v = e.Start("no-picture", new PlaybookSituation { Slot = 1 }, User);
        now = now.AddSeconds(3); e.Tick(); v = e.Get(v.Id)!;
        Assert.True(v is { Phase: PlaybookPhase.Agree, Step.Id: "turn-on" }, "the display is off, so it offers to turn it on");
        e.Continue(v.Id, v.Seq, User);
        Assert.Eventually(() => e.Get(v.Id)!.Step!.Id == "ask-fixed-early", "pressed, and the display came on");
        v = e.Get(v.Id)!;
        Assert.True(loader.Loaded[0].Sets is [("Pwr_On", true), ("Pwr_On", false)], "a press and a release");
        Assert.Equal(PlaybookResult.Fixed, e.Answer(v.Id, v.Seq, "yes", User).Result, "fixed");
    }

    [Test]
    public static void Slot_room_reads_names_signals_and_what_openvp_knows_itself()
    {
        var dir = Paths.TempData();
        using var p = new Processor(dir, 2);
        p.AddLoader(new Loader());
        p.LoadProgram(1, Path.Combine(dir, "room.fake"));
        var room = new SlotPlaybookRoom(p, new Names());
        var where = new PlaybookSituation { Slot = 1, DeviceId = "03" };
        var r = room.Read(where, ["@display.on", "Pwr_Fb", "@audio.muted", "@program.running", "@device.online", "Nope", "@bad", "@gone"]);
        Assert.True(r.Running && r.Values["@display.on"] is false && r.Values["Pwr_Fb"] is false && r.Values["@program.running"] is true, "values");
        Assert.Equal("@audio.muted,@bad", string.Join(",", r.Missing), "only names nothing answers to are missing for good");
        Assert.True(!r.Values.ContainsKey("@device.online") && !r.Values.ContainsKey("Nope"), "not there now");
        var dev = p.Slot(1).RegisterDevice(3, "Panel", "test");
        Assert.True(room.Read(where, ["@device.online"]).Values["@device.online"] is false, "registered, offline");
        Assert.Equal("@device.online", room.Read(where with { DeviceId = "display-1" }, ["@device.online"]).Missing.Single(), "not an IP ID");
        Assert.True(room.Read(where with { Slot = 2 }, ["@program.running"]).Values["@program.running"] is false, "an empty slot isn't running");
        Assert.True(!room.Read(where with { Slot = 99 }, ["A"]).Running, "no such slot");
        Assert.True(room.Control(where, "@display.power-on") == "Pwr_On" && room.Control(where, "@nope") == null && room.Control(where, "Vol") == "Vol", "controls");
    }

    [Test]
    public static void Slot_executor_sets_restarts_and_reports_failures()
    {
        var dir = Paths.TempData();
        using var p = new Processor(dir, 2);
        var loader = new Loader();
        p.AddLoader(loader);
        p.LoadProgram(1, Path.Combine(dir, "room.fake"));
        var x = new SlotPlaybookExecutor(p);
        PlaybookActOutcome Run(PlaybookAction a, int slot = 1, CancellationToken c = default) => x.RunAsync(new("s", "book", 1, "go", slot, a, PlaybookRisk.Low, Tech), c).GetAwaiter().GetResult();

        Assert.Equal(PlaybookActStatus.Done, Run(new() { Do = "set", Control = "Vol", Value = "50%" }).Status, "set");
        Assert.True(loader.Loaded[0].Sigs["Vol"].Value is (ushort)32768, "to half");
        Assert.Equal(PlaybookActStatus.Failed, Run(new() { Do = "set", Control = "Vol", Value = "loud" }).Status, "a value it can't take");
        Assert.Equal(PlaybookActStatus.Failed, Run(new() { Control = "Vol" }).Status, "a volume can't be pressed");
        Assert.Equal(PlaybookActStatus.Unavailable, Run(new() { Control = "Nope" }).Status, "no such control");
        Assert.Equal(PlaybookActStatus.Unavailable, Run(new() { Do = "restart" }, 2).Status, "nothing to restart");
        Assert.Equal(PlaybookActStatus.Unavailable, Run(new() { Control = "Pwr_On" }, 99).Status, "no such slot");

        using (var c = new CancellationTokenSource(40)) Assert.Throws<OperationCanceledException>(() => Run(new() { Control = "Pwr_On", HoldMs = 10_000 }, 1, c.Token));
        Assert.True(loader.Loaded[0].Sigs["Pwr_On"].Value is false, "a cancelled press is let go");

        Assert.Equal(PlaybookActStatus.Done, Run(new() { Do = "restart" }).Status, "restart");
        Assert.True(loader.Loaded.Count == 2 && p.Slot(1).State == SlotState.Running, "loaded again");
        p.Slot(1).Stop();
        Assert.True(Run(new() { Control = "Pwr_On" }) is { Status: PlaybookActStatus.Failed } o && o.Message.Contains("isn't running"), "a stopped program");
        loader.Broken = true;
        Assert.True(Run(new() { Do = "restart" }) is { Status: PlaybookActStatus.Failed } f && f.Message.Contains("damaged program"), "a restart that fails says why");
    }
}
