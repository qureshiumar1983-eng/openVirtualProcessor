using System.Net;
using System.Net.Sockets;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Rigs;
using OpenVP.Core.Security;
using OpenVP.Server;
using OpenVP.Simpl;

namespace OpenVP.Tests;

/// <summary>Test rigs: reading one, setting it up, putting the slot back exactly, failures, a restart in between, writing one down, and the command line.</summary>
public static class RigTests
{
    private static string Samples => Path.Combine(Paths.RepoRoot, "samples");
    private static string SampleSmw => Path.Combine(Samples, "SimplWindows", "SampleProgram.smw");
    private static string PanelFile => Path.Combine(Samples, "SmartObjectProgram", "SmartObjectPanel.openvp-sg.json");

    private sealed class Lab : IDisposable
    {
        public readonly string Dir;
        public Processor P;
        public RigBuilder Rigs;
        public readonly List<string> Hooks = [];
        public ProgramSlot Slot => P.Slot(1);

        public Lab(string? dir = null)
        {
            Dir = dir ?? Paths.TempData();
            P = new Processor(Dir, 2);
            P.AddLoader(new SimplLoader(Path.Combine(Dir, "symbols.json")));
            Rigs = new RigBuilder(P, hooks: new RigHooks { Changing = n => Hooks.Add($"changing {n}"), FilesPutBack = n => Hooks.Add($"files {n}"), PutBack = (n, m) => Hooks.Add($"back {n} {m?.File}") });
        }

        public void LoadSample()
        {
            var dir = Path.Combine(Dir, "uploads", "slot01");
            Directory.CreateDirectory(dir);
            var data = ProgramSource.Companions(SampleSmw).Select(f => (f.Name, File.ReadAllBytes(f.Source))).ToList();
            foreach (var (name, bytes) in data) File.WriteAllBytes(Path.Combine(dir, name), bytes);
            new ProgramVersions(Dir).Record(1, data, "upload", "test");
            Slot.RememberProgram(new ProgramMemory { File = "SampleProgram.smw" });
            P.LoadProgram(1, Path.Combine(dir, "SampleProgram.smw"));
        }

        public string Nvram(string name) => Path.Combine(Slot.Directory, "nvram", name);

        /// <summary>A slot with something in every part a rig can change.</summary>
        public void Furnish()
        {
            LoadSample();
            File.WriteAllText(Nvram("room.txt"), "the real room");
            var sim = Slot.Io.Simulators.Add(new SimDef { Name = "Old lamp", Kind = "tcp", State = new() { ["power"] = "0" }, Rules = [new SimRule { Match = "ON", Reply = "OK" }] });
            sim.Engine.SetState("power", "1");
            sim.Faults.Inject(new SimFault("delay", DelayMs: 40));
            Slot.Io.Redirects.Add(new RedirectEntry { From = "10.0.0.9:23", To = "sim:" + sim.Def.Id });
            Slot.SetIpRemap(3, 0x0C);
            Slot.Io.DeviceWatches.Add(new DeviceWatchDef { Name = "Lamp", Kind = "tcp", Target = "10.0.0.9:23" });
            Slot.Monitor.SetWatches([new WatchDef("", "toggle_fb=1", Name: "Toggled")]);
            Slot.SetRoomId("BOARDROOM");
            using var f = File.OpenRead(PanelFile);
            new SmartGraphicsStore(Dir).Install(1, 0x0C, f, "Old.openvp-sg.json");
        }

        /// <summary>Everything a rig can change, as text.</summary>
        public string Picture() => Rigs.Export(1, "x", withState: true).Rig.ToJson() + "\n" + Slot.State + " " + Slot.ProgramPath + " " + Slot.Settings.Program + "\n"
            + string.Join("\n", Directory.EnumerateFiles(Path.Combine(Dir, "uploads", "slot01")).Order()) + "\n" + string.Join(",", Slot.Io.Simulators.All.Select(s => s.Def.Id + s.Error));

        public bool Keep;
        public void Dispose() { P.Dispose(); if (!Keep) try { Directory.Delete(Dir, true); } catch { } }
    }

    private static bool Digital(ProgramSlot s, string name) => s.Runtime!.GetSignals().Any(x => x.Name == name && x.Value is true);

    private const string Full = """
        {
          "openvpRig": 1, "name": "Evening demo",
          // comments are fine
          "roomId": "DEMO",
          "ipTable": [ { "ipId": "3", "answersAt": "0B" }, { "ipId": "77" } ],
          "panels": [ { "ipId": "0b", "file": "Demo.openvp-sg.json", "online": true } ],
          "simulators": [ { "name": "Display", "kind": "tcp", "profile": "display" }, { "name": "Amp", "com": "COM-01", "rules": [ { "match": "VOL?", "reply": "VOL=${vol}" } ], "state": { "vol": "20" } } ],
          "redirects": [ { "from": "192.168.1.50:23", "to": "sim:display" } ],
          "clock": { "speed": 10, "dateTime": "2030-06-21T05:30:00" },
          "state": { "files": [ { "path": "nvram/config.txt", "base64": "ZGVtbw==" } ], "inputs": [ { "ipId": "03", "kind": "s", "join": 999, "value": "hello" }, { "ipId": "5E", "kind": "d", "join": 1, "value": "1" } ] },
          "faults": [ { "simulator": "Amp", "kind": "offline" }, { "simulator": "display", "kind": "delay", "delayMs": 5 } ],
          "watches": [ { "expression": "source1_fb=1", "name": "One" } ],
          "deviceWatches": [ { "name": "Display", "kind": "tcp", "target": "192.168.1.50:23" } ],
        }
        """;

    private static RigBuildOptions Files(Lab l)
    {
        File.Copy(PanelFile, Path.Combine(l.Dir, "Demo.openvp-sg.json"), true);
        return new RigBuildOptions { Files = new DiskRigFiles(l.Dir), Who = "tester", SettleMs = 20 };
    }

    [Test]
    public static void A_rig_sets_up_every_part_and_taking_it_down_puts_everything_back()
    {
        using var l = new Lab();
        l.Furnish();
        var before = l.Picture();
        var rig = TestRig.Parse(Full);

        var plan = l.Rigs.Plan(1, rig, Files(l));
        Assert.True(plan.CanBuild, "it can be set up: " + string.Join(" ", plan.Problems));
        var says = string.Join("\n", plan.Changes);
        foreach (var part in new[] { "Loads ", "again", "Room ID DEMO (instead of BOARDROOM)", "2 simulators: Display, Amp (instead of Old lamp)", "192.168.1.50:23 to sim:display (instead of 10.0.0.9:23)", "03 at 0B", "2030-06-21 05:30:00, 10 times as fast", "1 file in NVRAM", "Amp offline", "One (instead of Toggled)", "Demo.openvp-sg.json at IP ID 0B", "sees a panel connected at IP ID 0B", "Without the panel projects" })
            Assert.True(says.Contains(part), $"the plan says “{part}”:\n{says}");
        Assert.True(plan.Warnings.Contains(RigBuilder.RealDevices), "and that real devices are still reached");
        Assert.True(before == l.Picture() && l.Rigs.Current(1) == null && !Directory.Exists(Path.Combine(l.Dir, "rigs", "slot01")), "a plan changes nothing");

        var up = l.Rigs.Build(1, rig, Files(l));
        var s = l.Slot;
        Assert.True(s.State == SlotState.Running && s.RoomId == "DEMO" && !s.Clock.IsPlain && s.Clock.Scale == 10 && s.Clock.Now.Year == 2030, "program, room and clock");
        Assert.Equal("Display,Amp", string.Join(",", s.Io.Simulators.All.Select(x => x.Def.Name)), "the simulators");
        Assert.True(s.Io.Simulators.Find("Display")!.Def.Rules.Count > 0 && s.Io.Simulators.Find("Amp")!.Faults.IsOffline, "a profile's rules, and a fault");
        Assert.True(s.Io.Redirects.Resolve("192.168.1.50", 23) is { Redirected: true, Host: "127.0.0.1" }, "the redirect reaches the simulator by name");
        Assert.True(File.ReadAllText(l.Nvram("config.txt")) == "demo" && !File.Exists(l.Nvram("room.txt")), "exactly the rig's files");
        Assert.True(s.FindPanelDevice(0x0B) is { IpId: 3, Online: true } d && (string)d.GetInput(new JoinKey(SigKind.Serial, 999)) == "hello", "a virtual panel is connected at the other number, with its input");
        Assert.True(PanelUi.ForSlot(l.P, 1).Single().IpId == 0x0B, "the rig's panel project only");
        Assert.True(s.Monitor.Watches.Definitions.Single().Name == "One" && s.Io.DeviceWatches.All.Single().Watch.Name == "Display", "watches");
        Assert.True(up.Warnings.Any(w => w.Contains("no IP ID 77")) && up.Warnings.Any(w => w.Contains("5E")), "what doesn't fit is said: " + string.Join(" ", up.Warnings));
        Assert.True(l.Rigs.Current(1) is { Name: "Evening demo", Who: "tester", Restarted: false } now && now.Warnings.Count == up.Warnings.Count, "it says it is up");
        Assert.Throws<RigException>(() => l.Rigs.Build(1, rig, Files(l)));

        var down = l.Rigs.TakeDown(1)!;
        Assert.True(down.Name == "Evening demo" && down.Warnings.Count == 0, "taken down: " + string.Join(" ", down.Warnings));
        Assert.Equal(before, l.Picture(), "everything is as it was");
        Assert.True(l.Slot.Clock.IsPlain || (Math.Abs((l.Slot.Clock.Now - DateTime.Now).TotalSeconds) < 1 && l.Slot.Clock.Scale == 1), "real time again");
        Assert.True(l.Slot.Io.Simulators.Find("Old lamp") is { } lamp && lamp.Engine.Get("power") == "1" && lamp.Faults.Has("delay"), "the simulator has its value and its fault back");
        Assert.True(l.Rigs.Current(1) == null && l.Rigs.TakeDown(1) == null && !Directory.Exists(Path.Combine(l.Dir, "rigs", "slot01")), "nothing is left behind");
        Assert.Equal("changing 1,changing 1,files 1,back 1 SampleProgram.smw", string.Join(",", l.Hooks), "the owner is told");
        Assert.Equal(0, new SlotSnapshots(l.Dir).List(1).Count, "the snapshots people see aren't used up");
    }

    [Test]
    public static void A_rig_that_cant_be_set_up_leaves_the_slot_as_it_was()
    {
        using var l = new Lab();
        l.Furnish();
        var before = l.Picture();
        using var taken = new TcpListener(IPAddress.Loopback, 0);
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;

        // Fails half way, after the program was stopped and files were replaced.
        var e = Assert.Throws<RigException>(() => l.Rigs.Build(1, TestRig.Parse($$"""{"openvpRig":1,"name":"x","state":{"files":[]},"roomId":"X","simulators":[{"name":"S","kind":"tcp","port":{{port}}}]}""")));
        Assert.True(e.Message.Contains("couldn't be set up") && e.Message.Contains($"{port}") && e.Message.Contains("put back as it was"), "it says why: " + e.Message);
        Assert.Equal(before, l.Picture(), "put back");
        Assert.True(l.Rigs.Current(1) == null, "no rig is up");

        // A program that can't be read does too.
        File.WriteAllText(Path.Combine(l.Dir, "Broken.smw"), "not a program");
        l.P.AddLoader(new Refuses());
        File.WriteAllText(Path.Combine(l.Dir, "Broken.bad"), "x");
        e = Assert.Throws<RigException>(() => l.Rigs.Build(1, TestRig.Parse("""{"openvpRig":1,"name":"x","program":{"file":"Broken.bad"}}"""), Files(l)));
        Assert.True(e.Message.Contains("no good"), "the loader's reason: " + e.Message);
        Assert.Equal(before, l.Picture(), "the program that was there runs again");

        // What can be seen beforehand never stops the program.
        l.Hooks.Clear();
        l.P.Slot(2).SetRoomId("TAKEN");
        foreach (var (json, says) in new[]
                 {
                     ("""{"openvpRig":1,"name":"x","program":{"file":"Nope.smw"}}""", "no file at"), ("""{"openvpRig":1,"name":"x","program":{"file":"room.exe"}}""", "no file at"),
                     ("""{"openvpRig":1,"name":"x","program":{"version":"0123456789ab"}}""", "no kept program version"), ("""{"openvpRig":1,"name":"x","roomId":"taken"}""", "already used"),
                     ("""{"openvpRig":1,"name":"x","redirects":[{"from":"a:1","to":"sim:Ghost"}]}""", "Ghost"), ("""{"openvpRig":1,"name":"x","faults":[{"simulator":"Ghost","kind":"offline"}]}""", "Ghost"),
                     ("""{"openvpRig":1,"name":"x","simulators":[{"name":"C","com":"COM-01"}],"redirects":[{"from":"a:1","to":"sim:C"}]}""", "COM port"), ("""{"openvpRig":1,"name":"x","state":{"snapshot":"gone"}}""", "gone"),
                 })
        {
            var x = Assert.Throws<RigException>(() => l.Rigs.Build(1, TestRig.Parse(json), Files(l)));
            Assert.True(x.Message.Contains(says), $"“{says}” in: {x.Message}");
        }
        Assert.Equal(0, l.Hooks.Count, "the slot wasn't touched");
        Assert.Equal(before, l.Picture(), "and is as it was");
    }

    private sealed class Refuses : IProgramLoader
    {
        public bool CanLoad(string path) => path.EndsWith(".bad", StringComparison.Ordinal);
        public IProgramRuntime Load(string path, ProgramSlot slot) => throw new InvalidDataException("this program is no good");
    }

    [Test]
    public static void Replacing_a_rig_and_a_restart_still_bring_back_the_first_state()
    {
        var dir = Paths.TempData();
        string before, picture;
        using (var l = new Lab(dir) { Keep = true })
        {
            l.Furnish();
            before = File.ReadAllText(l.Nvram("room.txt"));
            l.Rigs.Build(1, TestRig.Parse("""{"openvpRig":1,"name":"First","simulators":[{"name":"One","kind":"tcp"}],"state":{"files":[]}}"""));
            Assert.True(l.Rigs.Plan(1, TestRig.Parse("""{"openvpRig":1,"name":"Second"}""")).Problems.Single().Contains("First"), "one at a time");
            var second = l.Rigs.Build(1, TestRig.Parse("""{"openvpRig":1,"name":"Second","roomId":"TWO","program":{"start":false}}"""), new RigBuildOptions { Replace = true });
            Assert.Equal("Old lamp", l.Slot.Io.Simulators.All.Single().Def.Name, "the second starts from the slot as it was, not from the first");
            Assert.True(l.Slot.State == SlotState.Loaded && File.Exists(l.Nvram("room.txt")) && second.Name == "Second", "loaded, not started");
            picture = l.Slot.ProgramPath!;
        }
        // OpenVP starts again with the rig up.
        using (var l = new Lab(dir))
        {
            Assert.True(l.Rigs.Current(1) is { Name: "Second", Restarted: true }, "still up, and it says so");
            var down = l.Rigs.TakeDown(1)!;
            Assert.True(l.Slot.State == SlotState.Running && l.Slot.ProgramPath == picture && l.Slot.RoomId == "BOARDROOM" && File.ReadAllText(l.Nvram("room.txt")) == before, "the first state: " + string.Join(" ", down.Warnings));

            // Another program loaded meanwhile is offered to be kept; a damaged file is never overwritten.
            l.Rigs.Build(1, TestRig.Parse("""{"openvpRig":1,"name":"Third"}"""));
            var kept = 0;
            File.AppendAllText(Path.Combine(dir, "uploads", "slot01", "SampleProgram.smw"), "\n");
            l.P.LoadProgram(1, picture);
            l.Rigs.TakeDown(1, _ => kept++);
            Assert.Equal(1, kept, "the other program");
            l.Rigs.Build(1, TestRig.Parse("""{"openvpRig":1,"name":"Fourth"}"""));
            l.Rigs.TakeDown(1, _ => kept++);
            Assert.Equal(1, kept, "nothing to keep when it is the same program");

            l.Rigs.Build(1, TestRig.Parse("""{"openvpRig":1,"name":"Fifth","roomId":"FIVE"}"""));
            File.WriteAllText(Path.Combine(dir, "rigs", "slot01", "before.json"), "{ half");
            Assert.True(Assert.Throws<RigException>(() => l.Rigs.Build(1, TestRig.Parse("""{"openvpRig":1,"name":"Sixth"}"""), new RigBuildOptions { Replace = true })).Message.Contains("can't be read"), "says so");
            Assert.Throws<RigException>(() => l.Rigs.TakeDown(1));
            Assert.True(l.Rigs.Forget(1) && l.Slot.RoomId == "FIVE" && l.Rigs.Current(1) == null && !l.Rigs.Forget(1), "keeping the slot gets out of it");
        }
    }

    [Test]
    public static void An_exported_slot_can_be_set_up_again_from_its_file()
    {
        using var l = new Lab();
        l.Furnish();
        l.Slot.Io.Simulators.Add(new SimDef { Name = "old LAMP", Kind = "udp" });
        var x = l.Rigs.Export(1, withState: true);
        var text = x.Rig.ToJson();
        Assert.True(x.Rig.Program!.Version is { Length: 12 } && x.Notes.Any(n => n.Contains("passwords")) && x.Notes.Any(n => n.Contains("version")), "the kept version, and what to know");
        Assert.True(text.Contains("\"to\": \"sim:Old lamp\"") && text.Contains("old LAMP 2") && !text.Contains("\"id\""), "simulators by a name of their own:\n" + text);
        Assert.True(l.Rigs.Export(1).Rig.State == null, "no files unless asked for");

        var again = TestRig.Parse(text);
        Assert.Equal(text, again.ToJson(), "it reads back the same");
        File.WriteAllText(l.Nvram("room.txt"), "changed");
        l.Rigs.Build(1, again);
        Assert.Equal(text, l.Rigs.Export(1, withState: true).Rig.ToJson(), "and sets up the same slot");
        l.Rigs.TakeDown(1);
        Assert.Equal("changed", File.ReadAllText(l.Nvram("room.txt")), "back");

        // In a slot that never had the version; an account that may not see slot 1 doesn't find it.
        var other = again with { RoomId = null, Panels = null };
        Assert.True(!l.Rigs.Plan(2, other, new RigBuildOptions { CanSee = n => n == 2 }).CanBuild, "another slot's version is hidden");
        l.Rigs.Build(2, other);
        Assert.True(l.P.Slot(2).State == SlotState.Running && File.ReadAllText(Path.Combine(l.P.Slot(2).Directory, "nvram", "room.txt")) == "the real room", "runs in slot 2");
        l.Rigs.TakeDown(2);
        Assert.True(l.P.Slot(2).State == SlotState.Empty && l.P.Slot(2).Settings.Program == null && l.P.Slot(2).Io.Simulators.All.Count == 0, "an empty slot is empty again");
    }

    [Test]
    public static void A_rig_file_with_mistakes_is_refused_with_all_of_them()
    {
        static string Bad(string rest) => Assert.Throws<RigException>(() => TestRig.Parse($$"""{"openvpRig":1,"name":"x"{{rest}}}""")).Message;
        Assert.True(Assert.Throws<RigException>(() => TestRig.Parse("""{"name":"x"}""")).Message.Contains("isn't a test rig"), "some other JSON");
        Assert.True(Assert.Throws<RigException>(() => TestRig.Parse("""{"openvpRig":7,"name":"x"}""")).Message.Contains("format 7"), "a later format");
        Assert.True(Assert.Throws<RigException>(() => TestRig.Parse("{ nope")).Message.Contains("line 1"), "not JSON");
        Assert.True(Assert.Throws<RigException>(() => TestRig.Parse("null")).Message.Contains("empty"), "null");
        Assert.True(Bad(""","simulator":[]""").Contains("\"simulator\" isn't something a rig can have"), "a misspelt section");
        Assert.True(Bad(""","clock":{"speed":"fast"}""").Contains("wrong type"), "a wrong type");
        // Only the program's own files: never the slot's settings or anything outside.
        foreach (var path in new[] { "slot.json", "devices/simulators.json", "nvram/../slot.json", "../program02/nvram/x", "/etc/passwd", "nvram", "nvram//x", "user/a\\b", "NVRAM/x", "debug.json", "nvram/. ./x" })
            Assert.True(Bad($$""","state":{"files":[{"path":{{System.Text.Json.JsonSerializer.Serialize(path)}},"base64":""}]}""").Contains("isn't a file in the NVRAM or User folder"), "refused: " + path);
        var all = Bad(""","program":{"version":"x","file":"y"},"roomId":"a b","ipTable":[{"ipId":"zz"},{"ipId":"03"},{"ipId":"04","answersAt":"03"}],"simulators":[{"name":"A"},{"name":"a","rules":[{"match":"["  ,"regex":true}]},{"name":"a"},null],"redirects":[{"from":"x"}],"clock":{"speed":0,"dateTime":"soon"},"faults":[{"simulator":"A","kind":"disconnect"}],"watches":[{"expression":"= ="}],"deviceWatches":[{"kind":"tcp","target":"x"}]""");
        foreach (var part in new[] { "not both", "id of a program version", "roomId", "ipTable 1", "\"03\" is there twice", "simulators 2", "simulators: \"A\" is there twice", "simulators 4 is empty", "redirects 1", "speed must be", "dateTime", "disconnect happens once", "watches 1", "deviceWatches 1" })
            Assert.True(all.Contains(part), $"“{part}” in: {all}");

        var needs = TestRig.Parse(Full).Needs();
        Assert.True(new[] { Perm.LoadProgram, Perm.Simulator, Perm.Signal, Perm.Files, Perm.Debug }.All(needs.Contains), "what it needs");
        Assert.Equal("LoadProgram", string.Join(",", TestRig.Parse("""{"openvpRig":1,"name":"x","roomId":"A"}""").Needs()), "and no more");
    }

    [Test]
    public static void Files_sent_with_a_rig_are_found_by_name()
    {
        byte[] B(string s) => System.Text.Encoding.UTF8.GetBytes(s);
        var sent = new SentRigFiles([("Room v2.sig", B("sig")), ("ROOM.lpz", B("lpz")), ("Room.vtz", B("panel")), ("Room.openvp.json", B("side"))]);
        Assert.Equal("ROOM.lpz,ROOM.sig,Room.openvp.json", string.Join(",", sent.Program(@"C:\Jobs\Room.lpz").Select(f => f.Name)), "the program first, its .sig under its name, no panel");
        Assert.Equal("Room.vtz", sent.Panel("panels/room.vtz").Name, "a panel");
        Assert.True(Assert.Throws<RigException>(() => sent.Panel("Other.vtz")).Message.Contains("wasn't sent"), "missing");
        Assert.True(Assert.Throws<RigException>(() => NoRigFiles.Instance.Program("Room.lpz")).Message.Contains("Send it with the rig"), "none allowed");
    }

    [Test]
    public static void The_command_line_sets_up_a_rig_before_the_suite()
    {
        var dir = Paths.TempData();
        try
        {
            File.Copy(SampleSmw, Path.Combine(dir, "Room.smw"));
            File.Copy(Path.ChangeExtension(SampleSmw, ".openvp.json"), Path.Combine(dir, "Room.openvp.json"));
            var rig = Path.Combine(dir, "room.openvp-rig.json");
            File.WriteAllText(rig, """{"openvpRig":1,"name":"CLI rig","program":{"file":"Room.smw"},"simulators":[{"name":"Display","kind":"tcp","profile":"display"}],"clock":{"speed":5}}""");
            var suite = Path.Combine(dir, "t.openvp-test.json");
            File.WriteAllText(suite, """{"name":"t","program":"Missing.smw","tests":[{"name":"toggles","steps":[{"press":"toggle_press"},{"expect":"toggle_fb","value":true}]}]}""");
            var o = new StringWriter();
            Assert.Equal(0, TestCommand.Run([suite, "--rig", rig], o), "passes with the rig's program:\n" + o);
            Assert.True(o.ToString().Contains("CLI rig") && o.ToString().Contains("1 simulator: Display") && o.ToString().Contains("5 times as fast"), "says what it set up:\n" + o);
            o = new StringWriter();
            Assert.Equal(0, TestCommand.Run(["--rig", rig], o), "only the rig:\n" + o);
            File.WriteAllText(rig, """{"openvpRig":1,"name":"CLI rig","program":{"file":"Gone.smw"}}""");
            o = new StringWriter();
            Assert.True(TestCommand.Run([suite, "--rig", rig], o) == 2 && o.ToString().Contains("no file at"), "a rig that can't be set up exits 2:\n" + o);
            Assert.Equal(0, TestCommand.Run([suite, "--rig", rig, "--program", SampleSmw], new StringWriter()), "--program wins");
            Assert.Equal(2, TestCommand.Run([suite, "--rig", Path.Combine(dir, "none.json")], new StringWriter()), "no such rig");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
