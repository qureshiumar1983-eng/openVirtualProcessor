using OpenVP.Core;
using OpenVP.Core.Fuzzing;

namespace OpenVP.Tests;

/// <summary>
/// A small room for the soak test and the stability grade: buttons a and b, a volume, and a display on COM-01 that is asked for its power every 5 s.
/// What is wrong with it is chosen by its file's text.
/// </summary>
internal sealed class RoomProgram(ProgramSlot slot, string bugs) : IProgramRuntime
{
    private readonly Dictionary<string, object> _v = new() { ["a"] = false, ["b"] = false, ["volume"] = (ushort)0, ["power"] = false, ["busy"] = false };
    private readonly List<byte[]> _kept = new();
    private readonly List<ClockTimer> _timers = new();
    private readonly CancellationTokenSource _over = new();
    private PortChannel? _port;
    private int _network;
    private System.Net.Sockets.TcpClient? _tcp;
    private JoinDevice? _panel;
    private string _rx = "";
    private int _missed;
    private long _chain;

    public string Kind => "Test"; public string ProgramName => "Room";
    public void Start()
    {
        _panel = slot.RegisterDevice(3, "Tsw1070", "");
        if (bugs.Contains("no display")) return;
        if (bugs.Contains("port ")) { _network = int.Parse(bugs[(bugs.IndexOf("port ") + 5)..].Split(' ')[0]); Every(5000, Poll); return; }
        _port = slot.Io.Ports.Open("COM-01", "COM port 1", t => slot.Dispatcher.Post(() => Received(t), "display reply"));
        Every(5000, Poll);
    }
    public void Stop() { _over.Cancel(); lock (_timers) foreach (var t in _timers) t.Dispose(); _tcp?.Dispose(); slot.Io.Ports.Close("COM-01"); }
    public void Dispose() => Stop();
    public IReadOnlyList<SignalInfo> GetSignals() { lock (_v) return _v.Select(p => new SignalInfo(p.Key, p.Value is bool ? SigKind.Digital : SigKind.Analog, p.Value)).ToList(); }
    public bool TrySetSignal(string name, object value)
    {
        lock (_v) if (!_v.ContainsKey(name)) return false;
        slot.Dispatcher.Post(() => { _chain++; Set(name, value); }, "press " + name);
        return true;
    }

    private void Set(string name, object value)
    {
        lock (_v) { var old = _v[name]; value = SigValue.Coerce(old is bool ? SigKind.Digital : SigKind.Analog, value); if (SigValue.AreEqual(old, value)) return; _v[name] = value; }
        slot.Trace(name, value is bool ? SigKind.Digital : SigKind.Analog, value, "test", chain: _chain);
        if (name == "power") _panel?.SetFeedback(new JoinKey(SigKind.Digital, 1), value);
        if (value is not true) return;
        if (name == "a")
        {
            if (bugs.Contains("memory leak")) _kept.Add(new byte[400_000]);
            if (bugs.Contains("thread leak")) new Thread(() => { using (slot.Metrics.TrackThread("test")) _over.Token.WaitHandle.WaitOne(); }) { IsBackground = true }.Start();
            if (bugs.Contains("timer leak")) Every(3_000_000, () => { });
            if (bugs.Contains("sleeps")) slot.Clock.Sleep(3000);
            if (bugs.Contains("slow")) Thread.Sleep(30);
            if (bugs.Contains("throws")) throw new InvalidOperationException("a went wrong");
        }
        if (name == "b" && bugs.Contains("hangs")) slot.Clock.Sleep(60_000);
    }

    private void Poll()
    {
        if (bugs.Contains("gives up") && _missed >= 2) return; // and never asks again
        _missed++;
        _chain++;
        Set("busy", true);
        if (_network > 0) Ask(); else _port!.FromProgram("PWR?\r");
        if (_missed > 1 && bugs.Contains("waits for the display")) slot.Clock.Sleep(4000);
        if (_missed > 1 && bugs.Contains("sticks")) { Set("power", false); _missed = 1000; }
    }

    /// <summary>The display on the network: connects when there is no connection, and asks.</summary>
    private void Ask()
    {
        if (_tcp is not { Connected: true })
        {
            if (_tcp != null && bugs.Contains("never reconnects")) return;
            var rec = slot.Io.Sockets.Open("TCPClient", "client", "tcp", "", $"127.0.0.1:{_network}");
            var c = _tcp = new System.Net.Sockets.TcpClient();
            try { c.Connect("127.0.0.1", _network); rec.Connected(); }
            catch (System.Net.Sockets.SocketException) { rec.Close("connect failed"); return; }
            _ = Task.Run(() =>
            {
                var b = new byte[1000];
                try { while (c.GetStream().Read(b) is > 0 and var n) { var t = System.Text.Encoding.Latin1.GetString(b, 0, n); slot.Dispatcher.Post(() => Received(t), "display reply"); } }
                catch (Exception) { /* hung up */ }
                rec.Close(); c.Dispose();
            });
        }
        try { _tcp.GetStream().Write("PWR?\r"u8); } catch (Exception e) when (e is IOException or InvalidOperationException) { _tcp.Dispose(); }
    }

    private void Received(string text)
    {
        for (_rx += text; _rx.IndexOf('\r') is >= 0 and var end; _rx = _rx[(end + 1)..])
        {
            var line = _rx[..end];
            if (bugs.Contains("trusts replies") && !line.StartsWith("PWR=")) { _rx = ""; throw new FormatException("not a reply: " + line.Length); }
            if (line != "PWR=1") continue;
            _chain++;
            if (_missed < 1000) Set("power", true);
            if (_missed < 1000) _missed = 0;
            Set("busy", false);
        }
    }

    private void Every(int ms, Action a) { var t = slot.Clock.CreateTimer(() => slot.Dispatcher.Post(a, "timer")); lock (_timers) _timers.Add(t); t.Change(ms, ms); }

    internal sealed class Loader : IProgramLoader
    {
        public bool CanLoad(string path) => path.EndsWith(".room", StringComparison.Ordinal);
        public IProgramRuntime Load(string path, ProgramSlot slot) => new RoomProgram(slot, File.ReadAllText(path));
    }
}

/// <summary>That program in a slot marked for testing, with a simulator for the display.</summary>
internal sealed class StabilityRig : IDisposable
{
    public readonly string Dir = Paths.TempData();
    public readonly Processor P;
    public ProgramSlot Slot => P.Slot(1);
    public string? LockedBy;
    public SlotSafetyOptions Safety => new() { Locked = _ => LockedBy };
    public StabilityRig(string bugs = "", bool simulator = true)
    {
        P = new Processor(Dir, 2);
        P.AddLoader(new RoomProgram.Loader());
        var f = Path.Combine(Dir, "test.room");
        File.WriteAllText(f, bugs);
        P.LoadProgram(1, f);
        Slot.UpdateSettings(s => s with { McpTesting = true });
        if (simulator && !bugs.Contains("no display")) Slot.Io.Simulators.Add(new SimDef { Name = "Display", Kind = "com", Com = "COM-01", Rules = { new SimRule { Match = "PWR?", Reply = "PWR=1\\r" } } });
    }
    public void Dispose() { P.Dispose(); try { Directory.Delete(Dir, true); } catch { } }
}
