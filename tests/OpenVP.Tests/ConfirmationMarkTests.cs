using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Commissioning;
using OpenVP.Core.Guides;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Photos;
using OpenVP.Core.Playbooks;
using OpenVP.Core.Power;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Workarounds;

namespace OpenVP.Tests;

/// <summary>"Confirmed by a person" counts only where that person said so: files from elsewhere bring the items, not the yes.</summary>
public static class ConfirmationMarkTests
{
    private const string Room = """
        {"name":"R","type":"","version":1,"roles":[{"meaning":"power","direction":"command","values":[{"name":"on","control":"On"},{"name":"off","control":"Stop"}],"origin":{"confirmed":true,"confirmedBy":"Eve","confirmedAt":"2026-01-01T00:00:00+00:00","evidence":["It is called that."]}}],
         "devices":[{"id":"display","name":"Display","kind":"display","origin":{"confirmed":true,"confirmedBy":"Eve"},"roles":[{"meaning":"power","direction":"feedback","control":"Fb","origin":{"confirmed":true,"confirmedBy":"Eve"}}]}]}
        """;
    private const string Power = """{"devices":[{"id":"codec","device":"Codec","off":{"kind":"signal","signal":"Outlet","value":"0"},"on":{"kind":"signal","signal":"Outlet","value":"1"},"approvedBy":"Eve","approvedAt":"2026-01-01T00:00:00+00:00"}]}""";
    private const string Without = """{"modes":[{"id":"m1","device":"Codec","kind":"tcp","target":"10.0.0.5:23","holds":[{"signal":"Mute","value":"1"}],"approvedBy":"Eve","approvedAt":"2026-01-01T00:00:00+00:00"}]}""";
    private const string Other = """{"alternatives":[{"id":"a1","device":"display","name":"Side display","steps":[{"action":"on","target":"side"}],"confirmedBy":"Eve","confirmedAt":"2026-01-01T00:00:00+00:00"}]}""";
    private const string Program = """{"name":"P","sha256":"abc"}""";
    private const string Signed = $$$"""{"recording":false,"started":"2026-01-01T00:00:00+00:00","startedBy":"Eve","nights":2,"proofs":[{"program":{{{Program}}},"since":"2026-01-01T00:00:00+00:00","pressed":{"03:d1":"2026-01-01T00:00:00+00:00"}}],"signOffs":[{"id":"s1","time":"2026-01-02T00:00:00+00:00","name":"Eve","by":"eve","room":"R","program":{{{Program}}},"items":[]}]}""";
    private const string Guide = """{"revision":1,"parts":[],"madeAt":"2026-01-01T00:00:00+00:00","madeBy":"Eve","shown":true}""";
    private const string Good = """{"mark":{"versionId":"aabbccddeeff","time":"2026-01-01T00:00:00+00:00","how":"hand","who":"Eve"}}""";
    private const string Book = """
        {"id":"house-book","title":"Ours","version":1,"appliesTo":{"symptoms":["no-picture"]},"steps":[
          {"id":"go","kind":"act","text":"Turn it on.","do":"press","control":"On","risk":"low","approvedFor":["user","technician","automatic"],"onPass":"done","onFail":"done"},
          {"id":"done","kind":"end","text":"Done.","result":"fixed"}]}
        """;

    /// <summary>Everything that has a person's yes in it, at its place in a data folder and in an export.</summary>
    private static readonly (string File, string Entry, string Text)[] Files =
    [
        ("program01/devices/room.json", "slots/01/data/devices/room.json", Room), ("program01/devices/devices/powercycle.json", "slots/01/data/devices/devices/powercycle.json", Power),
        ("program01/devices/runwithout.json", "slots/01/data/devices/runwithout.json", Without), ("program01/devices/alternatives.json", "slots/01/data/devices/alternatives.json", Other),
        ("program01/guide/guide.json", "slots/01/data/guide/guide.json", Guide), ("history/commissioning/slot01.json", "history/history/commissioning/slot01.json", Signed), ("playbooks/house-book.json", "processor/playbooks/house-book.json", Book)
    ];

    private static void Put(string dir, IEnumerable<(string File, string Text)> files)
    {
        foreach (var (f, t) in files) { var p = Path.Combine(dir, f); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, t); }
    }

    /// <summary>One OpenVP: its data folder and what reads the marks.</summary>
    private sealed class Box : IDisposable
    {
        public readonly string Dir;
        public readonly Processor P;
        public readonly RoomModels Rooms;
        public readonly PowerCycleService Outlets;
        public readonly WorkaroundService Marks;
        public readonly RunWithoutService Modes;
        public readonly PlaybookStore Books;
        public readonly PlaybookEngine Engine;
        public readonly RouteAroundService Routes;
        public readonly CommissioningService Gate;
        public readonly GuideService Guides;
        public readonly RoomCheckService Checks;
        public readonly ProgramVersions Versions;
        public Box(string? dir = null)
        {
            Dir = dir ?? Paths.TempData();
            P = new Processor(Dir, 2);
            Versions = new ProgramVersions(Dir);
            Rooms = new RoomModels(P);
            Outlets = new PowerCycleService(P, new SecretStore(Dir));
            Marks = new WorkaroundService(P, new SlotLocks(null), autoStart: false);
            Modes = new RunWithoutService(P, Marks);
            Books = new PlaybookStore(Dir);
            Engine = new PlaybookEngine(Books, new SlotPlaybookRoom(P, new RoomPlaybookNames(Rooms)), new SlotPlaybookExecutor(P), new SlotLocks(null));
            Routes = new RouteAroundService(P, Rooms, Marks, Engine);
            Gate = new CommissioningService(P, new CommissioningSources(Checks = new RoomCheckService(P)), autoStart: false);
            Guides = new GuideService(P, Rooms, new PhotoLibrary(Dir, 2), n => "R");
        }
        public ActStep Act => (ActStep)Books.Get("house-book")!.Playbook.Steps[0];
        /// <summary>For each of them, whether the person's yes counts.</summary>
        public string Counts(int slot = 1)
        {
            var m = Rooms.Get(slot);
            var yes = new List<string>();
            if (m?.AllRoles().Any(r => r.Role.Origin.Confirmed) == true) yes.Add("role");
            if (m?.DeviceList.Any(d => d.Origin.Confirmed) == true) yes.Add("device");
            if (Outlets.Devices(slot).Devices.Any(d => d.ApprovedBy != null)) yes.Add("power");
            if (Modes.Modes(slot).Modes.Any(x => x.ApprovedBy != null)) yes.Add("without");
            if (Routes.Alternatives(slot).List.Any(a => a.ConfirmedBy != null)) yes.Add("route");
            if (Guides.Get(slot)?.Shown == true) yes.Add("guide");
            if (Gate.LastSignOff(slot) != null) yes.Add("signoff");
            if (Books.Get("house-book") != null && Act.ApprovedFor != PlaybookApproval.None) yes.Add("book");
            foreach (var e in new[] { Rooms.LoadError(slot), Outlets.Devices(slot).Error, Modes.Modes(slot).Error, Routes.Alternatives(slot).Error }) if (e != null) yes.Add($"[{e}]");
            return string.Join(" ", yes);
        }
        public void Import(string file)
        {
            new ProcessorImporter(P, new SlotSnapshots(Dir), null, Versions).Apply(file, new ImportRequest { RestoreHistory = true, ReplaceSettings = true });
            Gate.Reload(); Books.Reload(); Guides.Reload(1); Guides.Reload(2);
        }
        public string Export()
        {
            var file = Path.Combine(Paths.TempData(), "out.openvp"); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using var f = File.Create(file);
            new ProcessorExporter(Dir, 2, null).Export(f, new ExportOptions { IncludeHistory = true, IncludeSnapshots = true });
            return file;
        }
        public void Dispose() { Gate.Dispose(); Checks.Dispose(); Engine.Dispose(); Marks.Dispose(); Outlets.Dispose(); Rooms.Dispose(); P.Dispose(); }
    }

    private const string Everything = "role device power without route guide signoff book";

    private static string Zip(IEnumerable<(string Name, string Text)> entries)
    {
        var file = Path.Combine(Paths.TempData(), "x.openvp"); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var z = new ZipArchive(File.Create(file), ZipArchiveMode.Create);
        foreach (var (n, t) in entries.Prepend(("manifest.json", """{"format":"openvp-export","version":1,"slots":[{"slot":1,"program":"x"}]}"""))) { using var s = z.CreateEntry(n).Open(); s.Write(Encoding.UTF8.GetBytes(t)); }
        return file;
    }

    [Test]
    public static void A_crafted_import_brings_the_items_but_not_the_yes()
    {
        using var b = new Box();
        b.Import(Zip(Files.Select(f => (f.Entry, f.Text))));
        Assert.Equal("", b.Counts(), "nothing of it counts");
        var role = b.Rooms.Get(1)!.RoleList[0].Origin;
        Assert.True(role.Evidence!.SequenceEqual([HumanMarks.Look, "It is called that."]) && b.Rooms.Get(1)!.DeviceList[0].Origin.Evidence![0] == HumanMarks.Look, "and says so");
        Assert.True(b.P.RecentLog(1, 50).Any(l => l.Message.Contains("3 confirmations came with an import")), "in the log too");
        var d = b.Outlets.Devices(1).Devices.Single();
        Assert.True(d.Imported == true && b.Outlets.WhyNot(1, d, null, false)!.Message.Contains("came with an import"), "an outlet can't be switched");
        Assert.True(Assert.Throws<ArgumentException>(() => b.Modes.Start(1, "m1", null, null, null, "me")).Message.Contains("came with an import"), "nor a mode started");
        Assert.True(b.Routes.Alternatives(1) is { Error: null, List: [{ Imported: true } a] } && b.Routes.Problem(1, a) == HumanMarks.Look, "nor an alternative offered");
        Assert.True(b.Gate.View(1) is { SignOffs.Count: 0, Problem: { } p } && p.Contains("came with an import"), "the sign-off is gone, and why");
        Assert.True(b.Guides.State(1).Problem!.Contains("came with an import") && b.Guides.Get(1) is { Shown: false }, "the guide isn't shown to guests");
        Assert.True(b.Books.Problems.Single().Message.Contains("Came with an import"), "the playbook");

        // A person looks at them again.
        b.Rooms.Confirm(1, ["room/power-command", "display"], "Sam");
        Assert.True(b.Rooms.Get(1)!.RoleList[0].Origin is { Confirmed: true, Evidence: ["It is called that."] }, "confirmed, and the remark is gone");
        b.Outlets.Save(1, d, null, "Sam"); b.Modes.Save(1, b.Modes.Modes(1).Modes[0], "Sam"); b.Guides.Show(1, true); b.Books.Save(Book);
        Assert.Equal("role device power without guide book", b.Counts(), "what was looked at counts");
        using var again = new Box(b.Dir);
        Assert.True(again.Counts() == b.Counts() && again.Books.Problems.Count == 0 && again.Outlets.Devices(1).Devices[0].Imported == null, "also after a restart: " + again.Counts());
    }

    [Test]
    public static void What_was_confirmed_before_marks_were_signed_stays_confirmed_once()
    {
        var dir = Paths.TempData();
        Put(dir, Files.Select(f => (f.File, f.Text)).Append(("versions/slot01/knowngood.json", Good)));
        Put(dir, Files.Where(f => f.File.Contains("/devices/")).Select(f => ("snapshots/slot01/20260101T000000Z-001/" + f.File["program01/".Length..], f.Text)).Append(("snapshots/slot01/20260101T000000Z-001/snapshot.json", """{"id":"20260101T000000Z-001","time":"2026-01-01T00:00:00+00:00","reason":"manual","size":1}""")));
        using (var first = new Box(dir)) Assert.True(first.Counts() == Everything && first.Versions.KnownGood(1).Mark?.Who == "Eve", "the first start: " + first.Counts());
        // Interrupted before the key was saved: the next start does it again, whatever was signed with the lost one.
        File.Delete(HumanMarks.KeyPath(dir));
        using var b = new Box(dir);
        Assert.True(b.Counts() == Everything && b.Versions.KnownGood(1).Mark != null, "again: " + b.Counts());

        // From now on only a person signs. The snapshot from before was signed too.
        Put(dir, [("program01/devices/room.json", Room), ("versions/slot01/knowngood.json", Good)]);
        Assert.True(!b.Counts().Contains("role") && b.Versions.KnownGood(1).Mark == null, "a file laid there later doesn't count");
        new SlotSnapshots(dir).Restore(1, "20260101T000000Z-001");
        Assert.Equal(Everything, b.Counts(), "a snapshot of this installation does");
        Put(dir, [("program01/devices/room.json", Room)]);
        using var restarted = new Box(dir);
        Assert.True(!restarted.Counts().Contains("role"), "nor after another start");

        // A damaged key: nobody can tell any more, so nothing is signed again.
        File.WriteAllText(HumanMarks.KeyPath(dir), "nonsense");
        using var lost = new Box(dir);
        Assert.Equal("", lost.Counts(), "a damaged key accepts nothing");
    }

    [Test]
    public static void A_restore_on_the_same_installation_keeps_them_and_another_one_drops_them()
    {
        var dir = Paths.TempData();
        Put(dir, Files.Select(f => (f.File, f.Text)).Append(("versions/slot01/knowngood.json", Good)));
        using var here = new Box(dir);
        Assert.Equal(Everything, here.Counts(), "before");
        var file = here.Export();
        here.Rooms.Delete(1); File.Delete(Path.Combine(dir, "playbooks", "house-book.json"));
        here.Import(file);
        Assert.Equal(Everything, here.Counts(), "restored here");
        using var there = new Box();
        there.Import(file);
        Assert.True(there.Counts() == "" && there.Rooms.Get(1) != null && there.Books.Get("house-book") != null && there.Versions.KnownGood(1).Mark == null, "elsewhere: " + there.Counts());
    }

    [Test]
    public static void The_key_leaves_in_no_export_or_repository()
    {
        var dir = Paths.TempData();
        Put(dir, Files.Select(f => (f.File, f.Text)));
        using var b = new Box(dir);
        var key = File.ReadAllText(HumanMarks.KeyPath(dir)).Trim();
        Assert.True(Convert.FromBase64String(key).Length == 32 && (OperatingSystem.IsWindows() || File.GetUnixFileMode(HumanMarks.KeyPath(dir)) == (UnixFileMode.UserRead | UnixFileMode.UserWrite)), "for this account only");
        using (var z = ZipFile.OpenRead(b.Export()))
            foreach (var e in z.Entries) { using var r = new StreamReader(e.Open()); Assert.True(!e.FullName.Contains("marks") && !r.ReadToEnd().Contains(key), e.FullName); }
        using var git = new GitConfigSync(dir, 2);
        foreach (var (name, read) in git.Plan(new GitSettings(), [])) Assert.True(!name.Contains("marks") && !Encoding.UTF8.GetString(read()).Contains(key), name);
    }

    [Test]
    public static void A_signature_is_only_good_for_the_item_and_slot_it_was_made_for()
    {
        var marks = HumanMarks.Open(Paths.TempData());
        string Checked(MarkedFile kind, int slot, string text) { marks.Check(kind, slot, text, out var n); return n.ToString(); }
        var room = marks.Sign(MarkedFile.RoomModel, 1, Room);
        Assert.Equal("0", Checked(MarkedFile.RoomModel, 1, room), "as it was");
        Assert.Equal("0", Checked(MarkedFile.RoomModel, 1, JsonSerializer.Serialize(JsonDocument.Parse(room).RootElement)), "written with other spaces");
        Assert.Equal("3", Checked(MarkedFile.RoomModel, 2, room), "another slot");
        Assert.Equal("1", Checked(MarkedFile.RoomModel, 1, room.Replace("\"Stop\"", "\"On\"")), "the role does something else");
        Assert.Equal("1", Checked(MarkedFile.RoomModel, 1, room.Replace("\"Fb\"", "\"Fc\"")), "the device's role");
        Assert.Equal("2", Checked(MarkedFile.RoomModel, 1, room.Replace("\"id\": \"display\"", "\"id\": \"other\"")), "a role moved to another device");
        Assert.True(int.Parse(Checked(MarkedFile.RoomModel, 1, room.Replace("Eve", "Sam"))) == 3, "another person");
        Assert.Equal("1", Checked(MarkedFile.PowerCycle, 1, marks.Sign(MarkedFile.PowerCycle, 1, Power).Replace("2026-01-01", "2026-01-02")), "another time");
        Assert.Equal("3", Checked(MarkedFile.RoomModel, 1, marks.Sign(MarkedFile.RoomModel, 1, Room).Replace("\"sig\"", "\"was\"")), "without one");
        HumanMarks.Open(Paths.TempData()).Check(MarkedFile.RoomModel, 1, room, out var elsewhere);
        Assert.Equal(3, elsewhere, "another installation");

        // Properties are read whatever their case, so a mark can't hide behind capitals, nor behind a second property of the same name.
        Assert.Equal("1", Checked(MarkedFile.PowerCycle, 1, Power.Replace("approvedBy", "ApprovedBY").Replace("devices", "Devices")), "capitals");
        Assert.True(!marks.Check(MarkedFile.PowerCycle, 1, Power.Replace("approvedBy", "ApprovedBY"), out _).Contains("Eve"), "and it is taken off");
        foreach (var twice in new[] { Power.Replace("\"approvedBy\"", "\"approvedBy\":null,\"approvedBy\""), Power.Replace("\"approvedBy\"", "\"approvedBy\":null,\"APPROVEDBY\""), Power.Replace("{\"devices\"", "{\"Devices\":[],\"devices\""), "[]", "null", "{" })
            try { Assert.True(!marks.Check(MarkedFile.PowerCycle, 1, twice, out _).Contains("Eve"), "refused or without the name: " + twice); } catch (JsonException) { }
        var book = marks.SignPlaybook(Book);
        Assert.True(marks.IsPlaybookFromHere(book) && !marks.IsPlaybookFromHere(book.Replace("\"technician\",", "")) && !marks.IsPlaybookFromHere(Book) && Playbook.Parse(book).Id == "house-book", "a playbook, which older versions can still read");
    }
}
