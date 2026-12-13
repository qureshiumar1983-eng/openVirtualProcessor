using System.IO.Compression;
using System.Reflection;
using OpenVP.Core;

namespace OpenVP.SimplSharpHost;

/// <summary>Loads SIMPL# Pro programs: a .cpz archive or the program .dll itself.</summary>
public sealed class SimplSharpLoader : IProgramLoader
{
    private readonly string _shimDir;

    public SimplSharpLoader(string? shimDir = null)
    {
        _shimDir = shimDir ?? AppContext.BaseDirectory;
    }

    public bool CanLoad(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext is ".cpz" or ".dll" or ".zip";
    }

    public IProgramRuntime Load(string path, ProgramSlot slot)
    {
        var appDir = Path.Combine(slot.Directory, "app");
        if (Directory.Exists(appDir)) Directory.Delete(appDir, recursive: true);
        Directory.CreateDirectory(appDir);

        string programDll;
        if (Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase))
        {
            // Copy the dll and anything next to it (its own dependencies).
            // Along with each .dll, its .pdb: it is what lets an exception name the file and line.
            var from = Path.GetDirectoryName(Path.GetFullPath(path))!;
            foreach (var f in Directory.GetFiles(from, "*.dll").Concat(Directory.GetFiles(from, "*.pdb")))
                File.Copy(f, Path.Combine(appDir, Path.GetFileName(f)), overwrite: true);
            programDll = Path.Combine(appDir, Path.GetFileName(path));
        }
        else
        {
            ZipFile.ExtractToDirectory(path, appDir, overwriteFiles: true);
            programDll = Directory.GetFiles(appDir, "*.dll", SearchOption.AllDirectories)
                .FirstOrDefault(CompatScanner.DefinesControlSystem)
                ?? throw new InvalidDataException("No class deriving from CrestronControlSystem was found in the archive.");
            // A .pdb that came beside the .cpz (not inside it) goes next to the program .dll.
            var beside = Path.ChangeExtension(Path.GetFullPath(path), ".pdb");
            var want = Path.ChangeExtension(programDll, ".pdb");
            if (File.Exists(beside) && !File.Exists(want)) File.Copy(beside, want);
        }

        return new SimplSharpRuntime(slot, programDll, _shimDir);
    }
}

/// <summary>A SIMPL# Pro program running in one slot.</summary>
public sealed class SimplSharpRuntime : IProgramRuntime, IProgramAnalysis
{
    private readonly ProgramSlot _slot;
    private readonly string _programDll;
    private readonly string _shimDir;
    private SlotLoadContext? _alc;
    private object? _controlSystem;
    private Type? _bridge;

    public SimplSharpRuntime(ProgramSlot slot, string programDll, string shimDir)
    {
        _slot = slot;
        _programDll = programDll;
        _shimDir = shimDir;
        ProgramName = Path.GetFileNameWithoutExtension(programDll);

        // Check compatibility up front against a reference copy of the shim.
        var shim = Assembly.LoadFrom(Path.Combine(shimDir, "OpenVP.SimplSharp.dll"));
        Compat = CompatScanner.Scan(programDll, shim);
        _deviceTypes = Compat.UsedTypes.Where(n => shim.GetType(n) is { IsAbstract: false } t && IsDeviceType(t)).Select(n => n[(n.LastIndexOf('.') + 1)..]).Distinct().ToList();
        foreach (var t in Compat.MissingTypes)
        {
            slot.Log("Warning", $"Not implemented in OpenVP yet: type {t}");
            slot.ReportUnsupported("SIMPL# type", t, program: ProgramName);
        }
        foreach (var m in Compat.MissingMembers)
        {
            slot.Log("Warning", $"Not implemented in OpenVP yet: {m}");
            slot.ReportUnsupported("SIMPL# member", m, program: ProgramName);
        }
        foreach (var m in Compat.MissingDotNet)
        {
            slot.Log("Warning", $"Not in .NET 8 (the program was built for .NET Framework): {m}");
            slot.ReportUnsupported(".NET API", m, "Not in .NET 8: the call fails when it runs", ProgramName);
        }
        foreach (var a in Compat.MissingAssemblies)
        {
            slot.Log("Warning", $"Assembly not found: {a}. It isn't in the program's folder or in .NET 8.");
            slot.ReportUnsupported(".NET assembly", a, "Not in the program's folder or in .NET 8", ProgramName);
        }
        foreach (var n in Compat.Notes) slot.Log("Info", $"Library check: {n}");
    }

    public string Kind => "SIMPL#";
    public string ProgramName { get; }
    public CompatReport Compat { get; }

    private readonly List<string> _deviceTypes;

    private static bool IsDeviceType(Type? t)
    {
        for (; t != null; t = t.BaseType) if (t.Name == "BasicTriList") return true;
        return false;
    }

    string? IProgramAnalysis.Blocker => Compat.ControlSystemType == null
        ? "No class deriving from CrestronControlSystem was found, so there is nothing to start. Is this the program's own .dll?" : null;

    IReadOnlyList<ReadinessProblem> IProgramAnalysis.Problems() =>
        Compat.MissingTypes.Select(t => new ReadinessProblem("SIMPL# type", t))
            .Concat(Compat.MissingMembers.Select(m => new ReadinessProblem("SIMPL# member", m)))
            .Concat(Compat.MissingDotNet.Select(m => new ReadinessProblem(".NET API", m)))
            .Concat(Compat.MissingAssemblies.Select(a => new ReadinessProblem(".NET assembly", a))).ToList();

    /// <summary>A SIMPL# program makes its devices when it starts, so before then only the device types it refers to are known.
    /// Once it runs (and has registered devices), the summary is of what it registered.</summary>
    public ProgramSummary Summarize()
    {
        var devices = _slot.Devices.ToList();
        if (devices.Count == 0)
            return new ProgramSummary(Kind, Array.Empty<string>(), Array.Empty<string>(), 0, 0, 0, 0, 0, 0, DevicesKnown: false, Uses: _deviceTypes);
        var panels = new List<string>();
        var eiscs = new List<string>();
        var other = 0;
        foreach (var d in devices.OrderBy(d => d.IpId))
        {
            switch (DeviceKinds.Classify(d.Type))
            {
                case DeviceClass.Panel: panels.Add($"{d.IpId:X2}"); break;
                case DeviceClass.Eisc: eiscs.Add($"{d.IpId:X2}"); break;
                default: other++; break;
            }
        }
        return new ProgramSummary(Kind, panels, eiscs, other, 0, 0, 0, 0, 0);
    }

    public void Start()
    {
        if (Compat.ControlSystemType == null)
            throw new InvalidOperationException($"{ProgramName}: no class deriving from CrestronControlSystem.");

        _alc = new SlotLoadContext(_slot.Number, Path.GetDirectoryName(_programDll)!, _shimDir);
        var shim = _alc.LoadFromAssemblyPath(Path.Combine(_shimDir, "OpenVP.SimplSharp.dll"));
        _bridge = shim.GetType("OpenVP.SimplSharp.OpenVPBridge", throwOnError: true)!;
        _bridge.GetProperty("Slot")!.SetValue(null, _slot);

        _alc.OnRewritten = (dll, n) => _slot.Log("Info",
            $"{dll}: {n} plain .NET file or network call{(n == 1 ? "" : "s")} pointed at OpenVP, so processor paths (/user, /nvram) open the slot's folders and network redirects apply");
        var program = _alc.LoadWithSymbols(_programDll); // from memory (unlocked, so a reload can replace it), with its .pdb so stack traces have file and line
        NoteSymbols();
        var csType = program.GetType(Compat.ControlSystemType, throwOnError: true)!;

        _slot.Dispatcher.Invoke(() =>
        {
            try
            {
                _controlSystem = Activator.CreateInstance(csType);
                csType.GetMethod("InitializeSystem", Type.EmptyTypes)!.Invoke(_controlSystem, null);
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                throw Explain(e.InnerException);
            }
            catch (Exception e)
            {
                throw Explain(e);
            }
        });
    }

    /// <summary>A .pdb that is there but can't be read says so in the log, once. (A missing .pdb is not worth a line: the Exceptions list explains it when it matters.)</summary>
    private void NoteSymbols()
    {
        var pdb = ProgramSymbols.Find(_programDll);
        if (pdb != null && !ProgramSymbols.IsPortable(File.ReadAllBytes(pdb)))
            _slot.Log("Info", $"{Path.GetFileName(pdb)} is a Windows (full) PDB, which OpenVP can't read. Build with <DebugType>portable</DebugType> to get file and line numbers in exceptions.");
    }

    private Exception Explain(Exception e)
    {
        if (_alc?.Unresolved.Count > 0)
        {
            foreach (var a in _alc.Unresolved.Distinct())
                _slot.ReportUnsupported("SIMPL# assembly", a, "No facade: add it to tools/facade-names.txt and run tools/regen-facades.sh", ProgramName);
            return new InvalidOperationException(
                $"Program needs Crestron assemblies OpenVP has no facade for: {string.Join(", ", _alc.Unresolved.Distinct())}. " +
                "Add them to tools/facade-names.txt and run tools/regen-facades.sh.", e);
        }
        if (e is MissingMethodException or MissingFieldException or TypeLoadException)
        {
            _slot.ReportUnsupported("SIMPL# runtime error", e.Message, e.GetType().Name, ProgramName);
            return new InvalidOperationException($"Program uses a Crestron API OpenVP doesn't implement yet: {e.Message}", e);
        }
        return e;
    }

    public void Stop()
    {
        if (_bridge == null) return;
        try { _slot.Dispatcher.Invoke(() => _bridge.GetMethod("Shutdown")!.Invoke(null, null)); }
        catch (Exception e) { _slot.Log("Error", $"Shutdown: {e.Message}"); }
        _bridge.GetProperty("Slot")!.SetValue(null, null);
        _controlSystem = null;
        _bridge = null;
        var alc = _alc;
        _alc = null;
        alc?.Unload();
    }

    public IReadOnlyList<SignalInfo> GetSignals() => DeviceSignals.List(_slot);

    public bool TrySetSignal(string name, object value) => DeviceSignals.TrySet(_slot, name, value);

    public void Dispose() => Stop();
}

/// <summary>
/// Debugger view of a slot's devices. Names look like IPID03.out.d1 (panel press into the program)
/// and IPID03.in.s5 (program feedback to the panel).
/// </summary>
public static class DeviceSignals
{
    public static IReadOnlyList<SignalInfo> List(ProgramSlot slot)
    {
        var list = new List<SignalInfo>();
        foreach (var d in slot.Devices.OrderBy(d => d.IpId))
        {
            foreach (var (k, v) in d.InputSnapshot().OrderBy(p => p.Key.Kind).ThenBy(p => p.Key.Join))
                list.Add(new SignalInfo($"IPID{d.IpId:X2}.out.{k}", k.Kind, v));
            foreach (var (k, v) in d.FeedbackSnapshot().OrderBy(p => p.Key.Kind).ThenBy(p => p.Key.Join))
                list.Add(new SignalInfo($"IPID{d.IpId:X2}.in.{k}", k.Kind, v));
        }
        return list;
    }

    public static bool TrySet(ProgramSlot slot, string name, object value)
    {
        var parts = name.Split('.');
        if (parts.Length != 3 || !parts[0].StartsWith("IPID", StringComparison.OrdinalIgnoreCase)) return false;
        if (!uint.TryParse(parts[0][4..], System.Globalization.NumberStyles.HexNumber, null, out var ipid)) return false;
        var dev = slot.FindDevice(ipid);
        if (dev == null || parts[2].Length < 2) return false;
        var kind = JoinKey.ParseKind(parts[2][..1]);
        if (!uint.TryParse(parts[2][1..], out var join)) return false;
        var key = new JoinKey(kind, join);
        if (parts[1] == "out") dev.ReceiveInput(key, value);
        else if (parts[1] == "in") dev.SetFeedback(key, value);
        else return false;
        return true;
    }
}
