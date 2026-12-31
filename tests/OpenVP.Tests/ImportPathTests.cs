using System.IO.Compression;
using System.Text;
using OpenVP.Core;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;

namespace OpenVP.Tests;

/// <summary>An export file that somebody made up can't write anything an export never has.</summary>
public static class ImportPathTests
{
    private const string Manifest = """{"format":"openvp-export","version":1,"slots":[{"slot":1,"program":"x"}]}""";

    private static string Zip(params (string Name, string Text)[] entries)
    {
        var file = Path.Combine(Paths.TempData(), "x.openvp"); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using var z = new ZipArchive(File.Create(file), ZipArchiveMode.Create);
        foreach (var (n, t) in entries.Prepend(("manifest.json", Manifest))) { using var s = z.CreateEntry(n).Open(); s.Write(Encoding.UTF8.GetBytes(t)); }
        return file;
    }

    private static readonly ImportRequest All = new() { RestoreHistory = true, ReplaceSettings = true };

    [Test]
    public static void A_path_an_export_never_has_refuses_the_whole_file_before_anything_changes()
    {
        var dir = Paths.TempData();
        using var p = new Processor(dir, 1);
        var importer = new ProcessorImporter(p, new SlotSnapshots(dir), new SecretStore(dir), new ProgramVersions(dir));
        var kept = Path.Combine(dir, "program01", "nvram", "kept.txt"); Directory.CreateDirectory(Path.GetDirectoryName(kept)!); File.WriteAllText(kept, "mine");
        foreach (var bad in new[] { "history/security/users.json", "history/power/allowed.json", "history/selfheal/settings.json", "history/alerts/config.json", "history/history", "history/activity.jsonl/x", "history/activity.jsonl.x", "history/integrations/secrets.json",
            "history/program01/devices/room.json", "history/versions/slot01/knowngood.json", "History/history/x.json", "history/History/x.json", "history\\security\\marks.key", "processor/shares.json", "processor/integrations/hooks.json", "processor/Shares.json" })
        {
            var file = Zip(("history/history/uptime-1.jsonl", "{}"), ("processor/schedules.json", """{"schedules":[]}"""), ("slots/01/data/nvram/a.txt", "theirs"), (bad, "{\"planted\":true}"));
            foreach (var act in new Action[] { () => importer.Apply(file, All), () => importer.Apply(file, new ImportRequest()), () => importer.Preview(file) })
                Assert.Equal("unsafe-path", Assert.Throws<ArchiveException>(act).Code, bad);
        }
        Assert.True(File.ReadAllText(kept) == "mine" && !File.Exists(Path.Combine(dir, "schedules.json")) && !Directory.Exists(Path.Combine(dir, "history")) && !File.Exists(Path.Combine(dir, "shares.json")), "nothing was changed");
        Assert.Equal("marks.key", string.Join(",", Directory.EnumerateFiles(Path.Combine(dir, "security")).Select(Path.GetFileName)), "nothing beside the key of this installation");
    }

    [Test]
    public static void Every_history_path_of_an_export_is_still_taken()
    {
        var dir = Paths.TempData();
        using var p = new Processor(dir, 1);
        var names = new[] { "history/uptime-1.jsonl", "history/tickets/tickets.json", "activity.jsonl", "alerts/state.json", "alerts/report-state.json", "schedules-history.jsonl", "traces/slot01/a.json" };
        new ProcessorImporter(p, new SlotSnapshots(dir), null, null).Apply(Zip(names.Select(n => ("history/" + n, "{}")).ToArray()), All);
        foreach (var n in names) Assert.True(File.Exists(Path.Combine(dir, n)), n);
    }

    [Test]
    public static void An_import_cant_switch_on_what_only_somebody_here_may()
    {
        var dir = Paths.TempData();
        using var p = new Processor(dir, 1);
        var file = Zip(("slots/01/data/slot.json", """{"name":"Theirs","mcpTesting":true,"cwsPublic":true}"""));
        var importer = new ProcessorImporter(p, new SlotSnapshots(dir), null, null);
        importer.Apply(file, new ImportRequest());
        Assert.True(p.Slot(1).Settings is { Name: "Theirs", McpTesting: false, CwsPublic: false }, "off");
        p.Slot(1).UpdateSettings(s => s with { McpTesting = true });
        importer.Apply(file, new ImportRequest());
        Assert.True(p.Slot(1).Settings is { McpTesting: true, CwsPublic: false }, "what is on here stays on");
    }
}
