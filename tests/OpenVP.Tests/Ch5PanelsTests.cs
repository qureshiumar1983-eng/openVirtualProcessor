using System.IO.Compression;
using System.Text;
using OpenVP.Core;

namespace OpenVP.Tests;

public static class Ch5PanelsTests
{
    private static MemoryStream Zip(params (string name, string content)[] files)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (name, content) in files)
            {
                var e = z.CreateEntry(name);
                using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                w.Write(content);
            }
        ms.Position = 0;
        return ms;
    }

    private static (Ch5Panels p, string dir) Make()
    {
        var dir = Directory.CreateTempSubdirectory("openvp-ch5").FullName;
        return (new Ch5Panels(dir), dir);
    }

    private static void Rejects(Ch5Panels p, MemoryStream z, string what)
    {
        try { p.Install(1, 3, z); }
        catch (Ch5Exception) { return; }
        throw new AssertException("should have been refused: " + what);
    }

    [Test]
    public static void ReadsAContractEditorContractFromTheProject()
    {
        var c = Ch5Contract.Parse(LpzRuntimeTests.TestContract);
        Assert.Equal("Test", c.Name, "contract name");
        Assert.Equal(9, c.Signals.Count, "7 states and 2 events");
        Assert.Equal("List.aItem[0].Selected", c.NameOf(new JoinKey(SigKind.Digital, 1, 3), false), "state: smart object 3, join 1");
        Assert.Equal("List.aItem[0].Select", c.NameOf(new JoinKey(SigKind.Digital, 1, 3), true), "event on the same join");
        Assert.Equal("List.aItem[1].Name", c.NameOf(new JoinKey(SigKind.Serial, 1, 4), false), "serial state");
        Assert.True(c.NameOf(new JoinKey(SigKind.Digital, 1, 2), true) == null, "no event there");

        // ch5-cli's archive: ui.ch5z holds ui.ch5 (pages plus config/contract.cse2j) and a manifest.
        var (p, _) = Make();
        Assert.True(p.Contract(1, 3) == null, "no project, no contract");
        var inner = Zip(("index.html", "x"), ("config/contract.cse2j", LpzRuntimeTests.TestContract));
        var outer = new MemoryStream();
        using (var z = new ZipArchive(outer, ZipArchiveMode.Create, true))
        {
            using (var e = z.CreateEntry("ui.ch5").Open()) inner.CopyTo(e);
            using (var w = new StreamWriter(z.CreateEntry("ui_manifest.json").Open())) w.Write("{}");
        }
        outer.Position = 0;
        p.Install(1, 3, outer, "ui.ch5z");
        Assert.Equal("Test", p.Contract(1, 3)?.Name, "contract found at config/contract.cse2j");
    }

    [Test]
    public static void InstallsAndServesAProject()
    {
        var (p, dir) = Make();
        var info = p.Install(2, 0x0A, Zip(("index.html", "<html></html>"), ("assets/app.js", "1"), ("assets/sub/x.css", "2")), "room.ch5z");
        Assert.True(p.Exists(2, 0x0A), "installed");
        Assert.Equal(3, info.Files, "file count");
        Assert.True(Directory.Exists(Path.Combine(dir, "panels", "slot02", "ipid0A")), "data/panels/slotNN/ipidXX");
        Assert.True(p.ResolveFile(2, 0x0A, "assets/sub/x.css") != null, "nested file");
        Assert.True(p.ResolveFile(2, 0x0A, "") != null, "empty path is index.html");
        Assert.True(p.ResolveFile(2, 0x0A, "nope.js") == null, "missing file");
        Assert.True(p.ResolveFile(2, 0x0B, "") == null, "other IP ID has no project");
        Assert.Equal(1, p.List().Count, "listed");
        Assert.Equal("room.ch5z", p.Get(2, 0x0A)!.Name, "name");
        Assert.True(p.Remove(2, 0x0A) && !p.Exists(2, 0x0A), "removed");
    }

    [Test]
    public static void InstallsAProjectWrappedInACh5File()
    {
        // What Crestron's archiver makes: NAME.ch5 (a zip with the pages) and a manifest, inside the .ch5z.
        var (p, _) = Make();
        var inner = Zip(("index.html", "wrapped"), ("assets/app.js", "1"));
        var outer = new MemoryStream();
        using (var z = new ZipArchive(outer, ZipArchiveMode.Create, true))
        {
            using (var w = z.CreateEntry("room.ch5").Open()) inner.CopyTo(w);
            using (var w = new StreamWriter(z.CreateEntry("room_manifest.json").Open())) w.Write("{}");
        }
        outer.Position = 0;
        var info = p.Install(1, 3, outer, "room.ch5z");
        Assert.Equal(2, info.Files, "the project's own files are counted");
        Assert.Equal("wrapped", File.ReadAllText(p.ResolveFile(1, 3, "")!), "index.html from inside the .ch5");
        Assert.True(p.ResolveFile(1, 3, "assets/app.js") != null, "nested file");
        Assert.True(p.ResolveFile(1, 3, "room.ch5") == null, "the wrapper is not served");
    }

    [Test]
    public static void FindsAProjectInAZipOfAnyNameAndAStartPageDeepDown()
    {
        var (p, _) = Make();
        var inner = Zip(("a/b/c/d/index.html", "deep"), ("a/b/c/d/app.js", "1"));
        var outer = new MemoryStream();
        using (var z = new ZipArchive(outer, ZipArchiveMode.Create, true))
        {
            using (var w = new StreamWriter(z.CreateEntry("notes.txt").Open())) w.Write("x");
            using (var w = z.CreateEntry("payload/project.bin").Open()) inner.CopyTo(w);
        }
        outer.Position = 0;
        p.Install(1, 3, outer);
        Assert.Equal("deep", File.ReadAllText(p.ResolveFile(1, 3, "")!), "index.html from the zip inside");
        Assert.True(p.ResolveFile(1, 3, "app.js") != null, "its neighbour");
    }

    [Test]
    public static void ARefusalSaysWhatTheArchiveHolds()
    {
        var (p, _) = Make();
        try { p.Install(1, 3, Zip(("main.html", "x"), ("room_manifest.json", "{}"))); }
        catch (Ch5Exception e)
        {
            Assert.True(e.Message.Contains("main.html") && e.Message.Contains("room_manifest.json") && e.Message.Contains("2 files"), e.Message);
            return;
        }
        throw new AssertException("should have been refused");
    }

    [Test]
    public static void ReplacingAProjectLeavesNoOldFiles()
    {
        var (p, _) = Make();
        p.Install(1, 3, Zip(("index.html", "v1"), ("old.js", "x")));
        p.Install(1, 3, Zip(("index.html", "v2")));
        Assert.True(p.ResolveFile(1, 3, "old.js") == null, "old file gone");
        Assert.Equal("v2", File.ReadAllText(p.ResolveFile(1, 3, "")!), "new index");
    }

    [Test]
    public static void ProjectInsideOneFolderIsServedFromThatFolder()
    {
        var (p, _) = Make();
        p.Install(1, 3, Zip(("MyProject/index.html", "hi"), ("MyProject/a/b.js", "1")));
        Assert.True(p.ResolveFile(1, 3, "a/b.js") != null, "re-rooted");
    }

    [Test]
    public static void ZipSlipIsRefused()
    {
        var (p, dir) = Make();
        Rejects(p, Zip(("index.html", "x"), ("../evil.txt", "pwned")), "../");
        Rejects(p, Zip(("index.html", "x"), ("a/../../evil.txt", "pwned")), "a/../../");
        Rejects(p, Zip(("index.html", "x"), ("..\\evil.txt", "pwned")), "backslash");
        Rejects(p, Zip(("index.html", "x"), ("/etc/evil.txt", "pwned")), "absolute");
        Rejects(p, Zip(("index.html", "x"), ("C:/evil.txt", "pwned")), "drive");
        Rejects(p, Zip(("index.html", "x"), ("C:\\Windows\\evil.txt", "pwned")), "drive backslash");
        Assert.True(!p.Exists(1, 3), "nothing installed after a refusal");
        Assert.True(!File.Exists(Path.Combine(dir, "evil.txt")) && !File.Exists(Path.Combine(dir, "panels", "evil.txt")) && !File.Exists(Path.Combine(dir, "panels", "slot01", "evil.txt")), "nothing written outside");
        Assert.True(!Directory.GetFileSystemEntries(Path.Combine(dir, "panels", "slot01")).Any(), "scratch folder cleaned up");
    }

    [Test]
    public static void RefusesNonZipNoIndexAndTooManyFiles()
    {
        var (p, _) = Make();
        Rejects(p, new MemoryStream(Encoding.UTF8.GetBytes("this is not a zip")), "not a zip");
        Rejects(p, Zip(("readme.txt", "no start page")), "no index.html");
        var many = new MemoryStream();
        using (var z = new ZipArchive(many, ZipArchiveMode.Create, true))
            for (var i = 0; i <= Ch5Panels.MaxFiles; i++) z.CreateEntry($"f{i}.txt");
        many.Position = 0;
        Rejects(p, many, "too many files");
    }

    [Test]
    public static void ResolveFileCannotLeaveTheProject()
    {
        var (p, dir) = Make();
        p.Install(1, 3, Zip(("index.html", "x")));
        File.WriteAllText(Path.Combine(dir, "secret.txt"), "s");
        Assert.True(p.ResolveFile(1, 3, "../../../secret.txt") == null, "../ blocked");
        Assert.True(p.ResolveFile(1, 3, "..\\..\\secret.txt") == null, "..\\ blocked");
        Assert.True(p.ResolveFile(1, 3, "a/../../x") == null, "inner .. blocked");
        Assert.True(p.ResolveFile(1, 3, "/etc/passwd") == null, "absolute blocked");
        Assert.True(p.ResolveFile(1, 3, "C:/Windows/win.ini") == null, "drive blocked");
        Assert.True(p.ResolveFile(1, 3, "index.html\0.js") == null, "nul blocked");
    }

    [Test]
    public static void SafeEntryPathRules()
    {
        Assert.Equal("a/b.js", Ch5Panels.SafeEntryPath("a/b.js"), "plain");
        Assert.Equal("a/b.js", Ch5Panels.SafeEntryPath("a\\b.js"), "backslashes");
        Assert.Equal("a/b.js", Ch5Panels.SafeEntryPath("./a/./b.js"), "dots");
        Assert.True(Ch5Panels.SafeEntryPath("folder/") == null, "folder entry");
    }
}
