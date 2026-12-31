using OpenVP.Core;
using OpenVP.Lpz;
using OpenVP.Simpl;
using OpenVP.SimplSharpHost;

namespace OpenVP.Server;

/// <summary>
/// A program in a processor of its own, for the automatic tests on the command line: nothing listens, the data folder is temporary, and the program can
/// reach nothing but its simulators from its first moment.
/// </summary>
internal sealed class CommandLineSlot : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("openvp-test").FullName;
    private readonly Processor _processor;
    private readonly IDisposable _fence;
    public ProgramSlot Slot => _processor.Slot(1);

    private CommandLineSlot(string? simulators, string? redirects)
    {
        var devices = Directory.CreateDirectory(Path.Combine(_data, "program01", "devices")).FullName;
        if (simulators != null) File.Copy(simulators, Path.Combine(devices, "simulators.json"));
        if (redirects != null) File.Copy(redirects, Path.Combine(devices, "redirects.json"));
        _processor = new Processor(_data, 1);
        _fence = Slot.Io.Redirects.Fence.Raise();
        _processor.AddLoader(new SimplSharpLoader());
        _processor.AddLoader(new SimplLoader(Path.Combine(_data, "symbols.json")));
        _processor.AddLoader(new LpzLoader(Path.Combine(_data, "primitives.json")));
    }

    /// <summary>Loads and starts it. Null when that can't be done; why is written to <paramref name="o"/>.</summary>
    public static CommandLineSlot? Open(string program, string? simulators, string? redirects, bool verbose, TextWriter o)
    {
        var me = new CommandLineSlot(simulators, redirects);
        if (me.Load(program, simulators, verbose, o)) return me;
        me.Dispose();
        return null;
    }

    private bool Load(string program, string? simulators, bool verbose, TextWriter o)
    {
        if (verbose) _processor.LogWritten += e => o.WriteLine($"  {e.Time:HH:mm:ss.fff} {e.Level,-7} {e.Message}");
        Slot.UpdateSettings(s => s with { McpTesting = true }); // this processor is there for nothing else
        Slot.Io.Start();
        var broken = Slot.Io.Simulators.All.Where(s => s.Error != null).Select(s => $"{s.Def.Name}: {s.Error}").ToList();
        foreach (var b in broken) o.WriteLine(b);
        if (broken.Count > 0) return false;
        if (simulators != null && Slot.Io.Simulators.All.Count == 0) { o.WriteLine($"There are no simulators in {simulators}."); return false; }

        // A copy, so the original folder is never written to.
        var dir = Directory.CreateDirectory(Path.Combine(_data, "uploads", "slot01")).FullName;
        var full = Path.GetFullPath(program);
        foreach (var f in ProgramSource.Companions(full)) File.Copy(f.Source, Path.Combine(dir, Path.GetFileName(f.Name)), true);
        try { _processor.LoadProgram(1, Path.Combine(dir, Path.GetFileName(full))); return true; }
        catch (Exception e) { o.WriteLine($"Couldn't load {Path.GetFileName(full)}: {_processor.IsolationRefusal ?? Readiness.Explain(e)}"); return false; }
    }

    public void Dispose()
    {
        _fence.Dispose();
        _processor.Dispose();
        try { Directory.Delete(_data, true); } catch (Exception) { /* a file still held open; the temp folder is cleaned up eventually */ }
    }
}
