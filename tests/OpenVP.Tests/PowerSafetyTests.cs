using System.IO.Compression;
using System.Text;
using OpenVP.Core;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Power;
using OpenVP.Core.Security;
using Role = OpenVP.Core.Security.Role;

namespace OpenVP.Tests;

/// <summary>Power that OpenVP took away is given back whatever happens to the slot's files, the record or the computer's clock, and the limits neither open nor last for years.</summary>
public static class PowerSafetyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly Principal Tess = Principal.ForRole(Role.Technician, "Tess", "");
    private const string Yes = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", No = "HTTP/1.1 500 No\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";

    private sealed class Rig : IDisposable
    {
        public DateTimeOffset Now;
        public TimeSpan Up;
        public readonly string Dir;
        public readonly Processor P;
        public readonly AlertEngine Alerts;
        public readonly SecretStore Secrets;
        public readonly PowerCycleService S;

        /// <param name="wall">The clock and the time OpenVP has been running go their own ways.</param>
        public Rig(string? dir = null, DateTimeOffset? now = null, bool wall = false)
        {
            Dir = dir ?? Paths.TempData(); Now = now ?? T0;
            P = new Processor(Dir, 2);
            var cfg = AlertEngineTests.Config(new AlertRule { Id = "r", Name = "all", MinSeverity = AlertSeverity.Info, Channels = ["a"] });
            Alerts = new AlertEngine(() => cfg, new FakeDispatcher(), null, () => Now, TimeZoneInfo.Utc);
            Secrets = new SecretStore(Dir);
            S = new PowerCycleService(P, Secrets, null, Alerts, clock: () => Now, delay: async (d, c) => { await Task.Yield(); c.ThrowIfCancellationRequested(); Now += d; Up += d; }, uptime: wall ? () => Up : null);
            S.Network.Never = _ => null;
        }

        public string DeviceFile => Path.Combine(P.Slot(1).Io.Folder, "devices", "powercycle.json");
        public bool Owed => S.Owing(1).Count > 0;
        public PowerDevice Save(FakeOutlet o, string? password = null, string name = "Display") =>
            S.Save(1, new PowerDevice("", name, o.Http("/off"), o.Http(password == null ? "/on" : "/on?p={password}"), OffSeconds: 5, CheckSeconds: 0, MaxPerDay: 2), password, "Ingrid")!;
        public PowerRun Cycle(PowerDevice d, bool automatic = false) => S.CycleAsync(1, d.Id, automatic ? null : Tess, "Tess", automatic, default).GetAwaiter().GetResult();
        public string? WhyNot(PowerDevice d, bool automatic = false) => S.WhyNot(1, d, automatic ? null : Tess, automatic)?.Message;
        public bool Alerted(string id) => Alerts.IsActive($"power.owed:1:{id}");
        public void Dispose() { S.Dispose(); Alerts.Dispose(); P.Dispose(); }
    }

    private static int Ons(FakeOutlet o) => o.Got.Count(g => g.StartsWith("GET /on"));

    /// <summary>A device that was switched off and couldn't be switched on again, in a data folder.</summary>
    private static (string Dir, PowerDevice Device, DateTimeOffset Now) LeftOff(FakeOutlet o, string? password = null)
    {
        using var r = new Rig();
        r.S.Network.SetAllowed([$"127.0.0.1:{o.Port}"]);
        var d = r.Save(o, password);
        o.Answer = t => t.StartsWith("GET /on") ? No : Yes;
        Assert.True(r.Cycle(d) is { Result: "failed", Owed: true } && r.Alerted(d.Id), "left without power");
        return (r.Dir, d, r.Now);
    }

    [Test]
    public static void Power_comes_back_with_what_was_written_down_when_the_slots_devices_are_gone_or_others()
    {
        const string Pass = "s3cret-word";
        using var o = new FakeOutlet(); using var other = new FakeOutlet();
        foreach (var with in new[] { "", "{ torn", "other" })
        {
            var (dir, d, now) = LeftOff(o, Pass);
            foreach (var f in Directory.EnumerateFiles(Path.Combine(dir, "power"))) Assert.True(!File.ReadAllText(f).Contains(Pass), "no password in " + f);
            using var r = new Rig(dir, now);
            if (with == "") Directory.Delete(r.P.Slot(1).Io.Folder, true);
            else File.WriteAllText(r.DeviceFile, with == "other" ? File.ReadAllText(r.DeviceFile).Replace($":{o.Port}/", $":{other.Port}/") : with);
            Assert.True(r.S.Runs(1)[0].Owed && r.S.WhyKeep(1)!.Contains("Display") && r.S.WhyKeep(2) == null, "it still knows");
            o.Answer = _ => Yes;
            r.S.FinishOwed();
            Assert.Eventually(() => !r.Owed && r.S.Runs(1)[0].Phase == "done", "switched on, devices: " + with, 5000);
            Assert.True(o.Got.Any(g => g.Contains($"/on?p={Pass}")) && other.Got.IsEmpty && r.S.WhyKeep(1) == null, "with its password, at the outlet it was switched off with");
            o.Got.Clear();
        }
    }

    [Test]
    public static void Power_that_is_owed_isnt_forgotten_when_nothing_says_how_to_switch_it_on()
    {
        var dir = Paths.TempData();
        Directory.CreateDirectory(Path.Combine(dir, "power"));
        // Written by an OpenVP that didn't keep how; the device was replaced by an import.
        File.WriteAllText(Path.Combine(dir, "power", "runs.json"), """{"runs":[{"id":"aabbccddeeff","slot":1,"deviceId":"gone","device":"Display","by":"auto","automatic":true,"started":"2026-05-31T23:59:00Z","phase":"waiting","owed":true}]}""");
        using var r = new Rig(dir);
        Assert.True(r.S.Runs(1).Single().Owed, "read");
        r.S.FinishOwed();
        Assert.Eventually(() => r.S.Runs(1).Single().Phase == "done", "it ended");
        Assert.True(r.S.Runs(1).Single().Owed && r.Alerted("gone"), "the display may be off, and that is said");
        Assert.True(r.S.SwitchOnAsync(1, "gone", Tess, "Tess").ContinueWith(t => t.Exception?.InnerException?.Message).Result!.Contains("by hand"), "and what to do");
        Assert.True(!r.S.HasPower(1, "nope", "Tess") && r.S.HasPower(1, "gone", "Tess") && !r.Owed && !r.Alerted("gone"), "a person looked");
    }

    [Test]
    public static void It_tries_every_ten_minutes_for_as_long_as_it_takes_also_after_a_restart()
    {
        using var o = new FakeOutlet();
        var (dir, d, now) = LeftOff(o);
        for (var restart = 0; restart < 2; restart++)
        {
            using var r = new Rig(dir, now);
            r.S.FinishOwed();
            Assert.Eventually(() => r.S.Runs(1)[0].Phase == "done", "the first half hour is over", 5000);
            Assert.True(r.Owed && r.Alerted(d.Id), "still owed, with the alert");
            for (var hour = 0; hour < 30; hour++)
            {
                var before = Ons(o);
                r.Now += TimeSpan.FromMinutes(9); r.S.Tick(); Thread.Sleep(5);
                Assert.Equal(before, Ons(o), "not yet");
                r.Now += TimeSpan.FromMinutes(2); r.S.Tick();
                Assert.Eventually(() => Ons(o) == before + 1, "tried again", 5000);
                Thread.Sleep(20);
            }
            Assert.True(r.Owed && r.Alerted(d.Id), "hours later too");
            now = r.Now;
            if (restart == 0) continue;
            o.Answer = _ => Yes;
            r.Now += TimeSpan.FromMinutes(11);
            Assert.Eventually(() => { r.S.Tick(); return !r.Owed; }, "and then it is on", 5000);
            Assert.True(!r.Alerted(d.Id), "the alert ends");
        }
    }

    [Test]
    public static void A_person_can_correct_how_it_is_switched_on_but_not_take_it_away()
    {
        using var o = new FakeOutlet(); using var moved = new FakeOutlet();
        var (dir, d, now) = LeftOff(o, "pw-one");
        using var r = new Rig(dir, now);
        r.S.Network.SetAllowed([$"127.0.0.1:{moved.Port}"]);
        var next = d with { Off = moved.Http("/off"), On = moved.Http("/on?p={password}") };
        Assert.True(Assert.Throws<ArgumentException>(() => r.S.Save(1, d with { On = null }, null, "x")).Message.Contains("may be off"), "not without a way on");
        Assert.True(Assert.Throws<ArgumentException>(() => r.S.Save(1, next, null, "x")).Message.Contains("password"), "nor without the password for the new place");
        r.S.Save(1, next, "pw-two", "x");
        Assert.True(r.S.SwitchOnAsync(1, d.Id, Tess, "Tess").Result == null && moved.Got.Any(g => g.Contains("p=pw-two")) && !r.Owed, "switched on at the new place");
    }

    [Test]
    public static void An_import_and_a_snapshot_leave_a_slot_alone_that_owes_power()
    {
        using var o = new FakeOutlet();
        var (dir, d, now) = LeftOff(o, "pw-one");
        using var r = new Rig(dir, now);
        var snapshots = new SlotSnapshots(dir) { WhyKeep = r.S.WhyKeep };
        var shot = snapshots.Take(1, null, null, "manual")!;
        Assert.True(Assert.Throws<IOException>(() => snapshots.Restore(1, shot.Id)).Message.Contains("Display"), "the snapshot isn't restored, and it says why");
        var file = Path.Combine(dir, "x.openvp");
        using (var z = new ZipArchive(File.Create(file), ZipArchiveMode.Create))
            foreach (var (n, t) in new[] { ("manifest.json", """{"format":"openvp-export","version":1,"slots":[{"slot":1},{"slot":2}]}"""), ("slots/01/data/devices/devices/powercycle.json", "{}"), ("slots/02/data/user/a.txt", "x") })
            { using var s = z.CreateEntry(n).Open(); s.Write(Encoding.UTF8.GetBytes(t)); }
        ImportResult Import() => new ProcessorImporter(r.P, snapshots, r.Secrets, null) { WhyKeep = r.S.WhyKeep }.Apply(file, new ImportRequest());
        var res = Import();
        Assert.True(res.Slots is [{ Slot: 1, Ok: false }, { Slot: 2, Ok: true }] && res.Slots[0].Message.Contains("Switch it on first"), string.Join("|", res.Slots));
        Assert.True(r.S.Find(1, d.Id) != null, "nothing was replaced");
        r.S.HasPower(1, d.Id, "Tess");
        Assert.True(Import().Slots.All(s => s.Ok) && snapshots.Restore(1, shot.Id) != null, "both work once it has power");
    }

    [Test]
    public static void A_damaged_record_is_read_from_its_second_copy_and_with_both_gone_a_person_has_to_look()
    {
        using var o = new FakeOutlet();
        var (dir, d, now) = LeftOff(o);
        string first = Path.Combine(dir, "power", "runs.json"), second = Path.Combine(dir, "power", "runs.copy.json");
        foreach (var bad in new[] { "", "{ torn", "null", "{}", """{"runs":[null]}""", "gone" })
        {
            if (bad == "gone") File.Delete(first); else File.WriteAllText(first, bad);
            using var r = new Rig(dir, now);
            Assert.True(r.S.LoadError == null && r.Owed && r.S.Runs(1).Count == 1, "from the second copy, with the first: " + bad);
            Assert.True(File.ReadAllText(first) == File.ReadAllText(second), "and there are two again");
        }
        File.WriteAllText(first, "{ torn"); File.WriteAllText(second, "\0\0\0");
        using (var r = new Rig(dir, now.AddDays(3)))
        {
            Assert.True(r.S.LoadError is { } e && !e.Contains("elete") && r.Alerts.Active().Single() is { Severity: AlertSeverity.Critical, Kind: "power.owed" }, "said, as bad as it is: " + r.S.LoadError);
            Assert.True(r.WhyNot(d) == r.S.LoadError, "nothing is switched");
            Assert.True(File.ReadAllText(first) == "{ torn", "and it isn't written over");
            Assert.True(r.S.StartOver("Ann") && r.S.LoadError == null && r.Alerts.Active().Count == 0 && r.WhyNot(d) == null && !r.S.StartOver("Ann"), "after a person looked it goes on");
            Assert.True(Directory.EnumerateFiles(Path.Combine(dir, "power"), "*.bad").Any(f => File.ReadAllText(f) == "{ torn"), "the files are kept");
        }
    }

    [Test]
    public static void A_clock_that_was_wrong_once_doesnt_lock_a_person_out_for_years()
    {
        using var o = new FakeOutlet();
        var dir = Paths.TempData();
        PowerDevice d;
        using (var r = new Rig(dir)) { r.S.Network.SetAllowed([$"127.0.0.1:{o.Port}"]); d = r.Save(o); }
        string Run(int i) => $$"""{"id":"aabbccddeef{{i}}","slot":1,"deviceId":"{{d.Id}}","device":"Display","by":"me","automatic":false,"started":"2036-01-01T00:0{{i}}:00Z","phase":"done","ended":"2036-01-01T00:0{{i}}:30Z","result":"back"}""";
        void Write(params string[] runs) { Directory.CreateDirectory(Path.Combine(dir, "power")); File.WriteAllText(Path.Combine(dir, "power", "runs.json"), $$"""{"runs":[{{string.Join(",", runs)}}]}"""); }
        Write(Run(0));
        using (var r = new Rig(dir))
        {
            Assert.True(r.WhyNot(d) == null, "refused until 2036: " + r.WhyNot(d));
            Assert.True(r.WhyNot(d, automatic: true)!.Contains("less than 5 minutes"), "by itself it waits, as if it had been now");
        }
        Write(Run(0), Run(1));
        using (var r = new Rig(dir)) Assert.True(r.WhyNot(d)!.Contains("2 times in 24 hours"), "the day's limit still holds");
        // Restarted again and again: it ends a day after the first look, not after the last.
        foreach (var hours in new[] { 8, 16, 23 }) using (var r = new Rig(dir, T0.AddHours(hours))) Assert.True(r.WhyNot(d) != null, hours + " hours later");
        using (var r = new Rig(dir, T0.AddHours(25))) Assert.True(r.WhyNot(d) == null, "and ends");
    }

    [Test]
    public static void A_clock_that_jumps_gives_no_extra_tries_and_takes_none_away()
    {
        using var o = new FakeOutlet();
        foreach (var jump in new[] { TimeSpan.FromDays(400), -TimeSpan.FromDays(400) })
        {
            var dir = Paths.TempData(); DateTimeOffset now; PowerDevice d;
            using (var r = new Rig(dir, wall: true))
            {
                r.S.Network.SetAllowed([$"127.0.0.1:{o.Port}"]);
                d = r.Save(o);
                r.Cycle(d);
                r.Now += jump;
                Assert.True(r.WhyNot(d)!.Contains("less than 5 minutes"), "the clock jumped, not the time: " + jump);
                r.Now += TimeSpan.FromMinutes(6); r.Up += TimeSpan.FromMinutes(6);
                r.Cycle(d);
                r.Now += TimeSpan.FromMinutes(6); r.Up += TimeSpan.FromMinutes(6);
                Assert.True(r.WhyNot(d)!.Contains("2 times"), "the day's limit");
                now = r.Now;
            }
            using (var r = new Rig(dir, now, wall: true))
            {
                Assert.True(r.WhyNot(d)!.Contains("2 times"), "after a restart too");
                r.Now += TimeSpan.FromHours(25); r.Up += TimeSpan.FromHours(25);
                Assert.True(r.WhyNot(d) == null, "a day later it is over");
            }
        }
    }

    [Test]
    public static void The_API_lets_a_person_and_nobody_else_say_that_a_device_has_power()
    {
        using var o = new FakeOutlet();
        var (dir, d, _) = LeftOff(o);
        // This server may not reach the "outlet" on this computer, so the power stays owed.
        using var s = new OpsTestServer(existingData: dir);
        const string Url = "/api/slots/1/power-cycle";
        string Token(string scope) => s.Post("/api/tokens", new { name = scope, scope }).Json.GetProperty("token").GetString()!;
        using var viewer = new SecClient(s, Token("read-only")); using var admin = new SecClient(s, Token("admin"));
        Assert.Eventually(() => s.Get("/api/alerts").Text.Contains("may be without power") || s.Get(Url).Json.GetProperty("owed").GetArrayLength() == 1, "owed", 10_000);
        var seen = viewer.Get(Url);
        Assert.True(seen.Json.GetProperty("owed")[0].GetProperty("device").GetString() == "Display" && !seen.Text.Contains("/on"), "a viewer sees that, not how: " + seen.Text);
        var shot = s.Post("/api/slots/1/snapshots", new { });
        Assert.Equal(200, shot.Status, shot.Text);
        var back = s.Post($"/api/slots/1/snapshots/{shot.Json.GetProperty("id").GetString()}/restore", new { });
        Assert.True(back.Status == 409 && back.Text.Contains("Display"), "no roll back: " + back.Text);
        Assert.True(viewer.Post($"{Url}/{d.Id}/has-power", new { confirm = true }).Status == 403 && admin.Post($"{Url}/{d.Id}/has-power", new { confirm = true }).Status == 403, "a token hasn't looked");
        Assert.True(admin.Post("/api/power-cycle/looked", new { confirm = true }).Status == 403 && s.Person.Post("/api/power-cycle/looked", new { confirm = true }).Status == 409, "nothing got lost here");
        Assert.True(s.Person.Post($"{Url}/{d.Id}/has-power", new { }).Status == 400 && s.Person.Post($"{Url}/{d.Id}/has-power", new { confirm = true }).Status is 200 or 409, "a person has");
        Assert.Eventually(() => { s.Person.Post($"{Url}/{d.Id}/has-power", new { confirm = true }); return s.Get(Url).Json.GetProperty("owed").GetArrayLength() == 0; }, "and it is over", 10_000);
    }
}
