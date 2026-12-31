using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using OpenVP.Core.Hub;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;
using OpenVP.Core.Workarounds;

namespace OpenVP.Core.Swaps;

/// <summary>
/// The swap assistant (docs/device-swap.md): after a device was replaced or got another address, point the slot at it without changing the program, see whether it
/// answers, and be able to undo it. A swap is ordinary redirects or an IP ID remap, plus a record in <c>devices/swaps.json</c> in the slot's folder, so it goes
/// along with snapshots, exports and Git. Nothing here sends anything to a device: whether the new one answers shows from the program's own connection.
/// </summary>
/// <param name="busy">Why a slot shouldn't be changed under what is going on in it (a sentence), or null.</param>
public sealed class DeviceSwaps(Processor processor, RoomModels rooms, SlotLocks? locks = null, Func<int, string?>? busy = null, Func<DateTimeOffset>? clock = null)
{
    public const string Tcp = "tcp", Udp = "udp", Com = "com", IpId = "ipid";
    /// <summary>Swaps that are remembered per slot. The oldest go first, those still in place last.</summary>
    public const int MaxKept = 60;
    private const int MaxCandidates = 20;

    /// <summary>Connections that go straight to the address in the program: redirects aren't asked.</summary>
    private static readonly Dictionary<string, string> Straight = new()
    {
        ["SecureTCPClient"] = "The program reaches this device over an encrypted connection, and OpenVP can't send those to another address. Change the address in the program.",
        ["TCP/IP Client symbol"] = "This connection takes its address from the program's IP table, and redirects don't apply to it. Change the address in the program's IP table and load the program again.",
        ["UDP/IP symbol"] = "This connection takes its address from the program's IP table, and redirects don't apply to it. Change the address in the program's IP table and load the program again."
    };

    private sealed class FileShape { public List<DeviceSwap?>? Swaps { get; set; } }

    /// <summary>What there was when a swap was done, so that what came later can be told apart. In memory: after a restart everything is later.</summary>
    private sealed record Mark(long Socket, long Connection, IReadOnlyDictionary<long, (long In, long Out)> Udp);

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.Now);
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, Mark> _marks = new();

    private string FileOf(int slot) => Path.Combine(processor.Slot(slot).Io.Folder, "swaps.json");

    // ------------------------------------------------------------------ what there is

    /// <summary>The devices the slot's program reaches, as watched devices, the program's connections, the room model and the IP table know them.</summary>
    public IReadOnlyList<SwapDevice> Devices(int slot)
    {
        var s = processor.Slot(slot);
        var model = rooms.Get(slot);
        var watches = s.Io.DeviceWatches.All;
        var suggestions = s.Io.DeviceWatches.Suggest();
        var found = new List<(string Kind, string Target)>();
        void Add(string kind, string target)
        {
            try { target = Clean(s, kind, target); } catch (ArgumentException) { return; }
            if (!found.Any(f => Same(f.Kind, f.Target, kind, target))) found.Add((kind, target));
        }
        foreach (var w in watches) Add(w.Watch.Kind, w.Watch.Target);
        foreach (var g in suggestions) Add(g.Kind, g.Target);
        foreach (var c in (model?.DeviceList ?? []).Select(d => d.Connection))
        {
            if (c?.ComPort is { } com) Add(Com, com);
            if (c?.Socket is { } socket && !found.Any(f => Same(Udp, f.Target, Udp, socket))) Add(Tcp, socket);
            if (c?.IpId is { } id) Add(IpId, id);
        }
        foreach (var d in s.Devices.Where(d => Panel(d))) Add(IpId, d.IpId.ToString("X2", CultureInfo.InvariantCulture));
        return found.Select(f => Describe(s, model, watches, f.Kind, f.Target)).ToList();
    }

    private static bool Panel(JoinDevice d) => d.Type != JoinDevice.Waiting && DeviceKinds.Classify(d.Type) == DeviceClass.Panel;

    private static bool Same(string kindA, string a, string kindB, string b) => kindA == kindB && (kindA == Com ? DeviceTarget.Same(kindA, a, kindB, b) : a.Equals(b, StringComparison.OrdinalIgnoreCase));

    /// <summary>The target, tidied. Throws <see cref="ArgumentException"/> with a sentence for a person.</summary>
    private static string Clean(ProgramSlot s, string kind, string? target)
    {
        if (kind is not (Tcp or Udp or Com or IpId)) throw new ArgumentException("Say how the program reaches the device: tcp, udp, com or ipid.");
        if (kind == IpId) return Id(target).ToString("X2", CultureInfo.InvariantCulture);
        var t = DeviceWatches.Prepare(new DeviceWatchDef { Kind = kind, Target = target ?? "", Name = "x" }).Target;
        return kind == Com ? s.Io.Ports.Find(t)?.Key ?? t : t;
    }

    private static uint Id(string? s) => uint.TryParse(s?.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && id is >= 1 and <= 0xFE ? id
        : throw new ArgumentException("IP IDs are two hex digits from 01 to FE, like 03 or 0A.");

    private static string Key(string target) { var (h, p) = NetworkRedirects.ParseEndpoint(target); return $"{h}:{p}"; }

    /// <summary>The program's own connections to an address, the newest first.</summary>
    private static List<SocketRecord> Sockets(ProgramSlot s, string kind, string target)
    {
        var key = Key(target);
        return s.Io.Sockets.All.Where(r => r.Protocol == kind && (kind == Udp || r.Role == "client") && r.Remote.Trim().Equals(key, StringComparison.OrdinalIgnoreCase)).OrderByDescending(r => r.Id).ToList();
    }

    private static RoomDevice? InRoom(ProgramSlot s, RoomModel? model, string kind, string target) => model?.DeviceList.FirstOrDefault(d => kind == IpId
        ? target.Equals(d.Connection?.IpId, StringComparison.OrdinalIgnoreCase) : FleetReporter.SameDevice(s, new DeviceWatchDef { Kind = kind, Target = target }, d.Connection));

    private static SwapDevice Describe(ProgramSlot s, RoomModel? model, IReadOnlyList<DeviceWatchView> watches, string kind, string target)
    {
        var room = InRoom(s, model, kind, target);
        if (kind == IpId)
        {
            var id = Id(target);
            var d = s.FindDevice(id);
            var at = s.PublicIpId(id);
            return new(kind, target, room?.Name ?? (d == null || string.IsNullOrWhiteSpace(d.Description) ? $"{d?.Type ?? "Device"} at IP ID {target}" : d.Description), room?.Id, room?.Maker, room?.Model, at == id ? null : $"IP ID {at:X2}",
                d == null ? "The program hasn't registered it" : d.Online ? "Connected" : "Not connected", null, [], d?.TotalConnects > 0, false);
        }
        var watch = watches.FirstOrDefault(w => Same(w.Watch.Kind, w.Watch.Target, kind, target));
        string? to = null, whyNot = null;
        IReadOnlyList<string> also = [];
        bool answered;
        string state;
        if (kind == Com)
        {
            var port = s.Io.Ports.Find(target);
            answered = port?.RxBytes > 0;
            state = port == null ? "The program hasn't opened the port" : answered ? "It has answered" : "Nothing has come back yet";
            whyNot = "This device is on a COM port, so there is no address to change. Connect the new device to the same port, with the same speed and settings. If it needs other settings or commands, the program has to change.";
        }
        else
        {
            var records = Sockets(s, kind, target);
            answered = records.Any(r => r.BytesIn > 0);
            state = records.Count == 0 ? "The program hasn't connected to it" : records[0].Closed == null && records[0].State == "connected" ? "Connected" : records[0].State == "connect failed" ? "The program can't connect" : "Not connected now";
            if (records.Count > 0) whyNot = Straight.GetValueOrDefault(records[0].Kind);
            var (host, port) = NetworkRedirects.ParseEndpoint(target);
            if (s.Io.Redirects.Saved(host, port!.Value, kind) is { Redirected: true } r) to = $"{(r.Host.Contains(':') ? $"[{r.Host}]" : r.Host)}:{r.Port}";
            also = Siblings(s, watches, kind, target).Select(x => x.Target).ToList();
        }
        if (watch != null && watch.State is DeviceWatchState.Healthy or DeviceWatchState.NotAnswering) state = watch!.State == DeviceWatchState.Healthy ? "Answering" : "Not answering";
        var name = room?.Name ?? (watch != null && watch.Watch.Name != watch.Watch.Target ? watch.Watch.Name : target);
        return new(kind, target, name, room?.Id, room?.Maker, room?.Model, to, state, whyNot, also, answered || watch?.Answered > 0, watch != null);
    }

    /// <summary>Other addresses on the same host that the program uses.</summary>
    private static List<(string Kind, string Target)> Siblings(ProgramSlot s, IReadOnlyList<DeviceWatchView> watches, string kind, string target)
    {
        var host = NetworkRedirects.ParseEndpoint(target).Host;
        return watches.Select(w => (w.Watch.Kind, w.Watch.Target)).Concat(s.Io.DeviceWatches.Suggest().Select(g => (g.Kind, g.Target)))
            .Where(x => x.Kind is Tcp or Udp && !Same(x.Kind, x.Target, kind, target) && NetworkRedirects.ParseEndpoint(x.Target).Host.Equals(host, StringComparison.OrdinalIgnoreCase)
                && !(Sockets(s, x.Kind, x.Target).FirstOrDefault() is { } r && Straight.ContainsKey(r.Kind))).Distinct().Take(20).ToList();
    }

    // ------------------------------------------------------------------ which one is the new device

    /// <summary>
    /// The likeliest new devices first: from <paramref name="found"/>, what the last search of the network turned up, or for a panel, those that connected with an IP ID
    /// the program doesn't know. A person has to say which one it is; OpenVP can't.
    /// </summary>
    public IReadOnlyList<SwapCandidate> Candidates(int slot, string kind, string target, IReadOnlyList<FoundDevice> found)
    {
        var s = processor.Slot(slot);
        kind = (kind ?? "").Trim().ToLowerInvariant();
        target = Clean(s, kind, target);
        if (kind == Com) return [];
        if (kind == IpId)
            return s.Devices.Where(d => d.Type == JoinDevice.Waiting && d.Online).OrderByDescending(d => d.LastOnline).Take(MaxCandidates).Select(d =>
            {
                var c = d.Connections.LastOrDefault();
                return new SwapCandidate(d.IpId.ToString("X2", CultureInfo.InvariantCulture), c?.Hostname ?? c?.RemoteAddress, c?.Model ?? c?.ClientKind, c?.MacAddress, [$"It is connected with IP ID {d.IpId:X2}, which the program doesn't have."]);
            }).ToList();
        var (host, port) = NetworkRedirects.ParseEndpoint(target);
        var room = InRoom(s, rooms.Get(slot), kind, target);
        var used = Devices(slot).Where(d => d.Kind is Tcp or Udp).SelectMany(d => new[] { d.Target, d.GoesTo }).OfType<string>().Select(x => NetworkRedirects.ParseEndpoint(x).Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return found.Where(f => IPAddress.TryParse(f.Address, out _) && !used.Contains(f.Address)).Select(f =>
        {
            var why = new List<string>();
            var points = 0;
            if (f.Name is { Length: > 0 } n && (n.Equals(host, StringComparison.OrdinalIgnoreCase) || n.Split('.')[0].Equals(host.Split('.')[0], StringComparison.OrdinalIgnoreCase)) && !IPAddress.TryParse(host, out _))
            { points += 8; why.Add("It has the name the program uses."); }
            if (Mentions(f, room?.Model)) { points += 4; why.Add("Its model is that of the old device."); }
            else if (Mentions(f, room?.Maker)) { points += 2; why.Add("It seems to be from the same maker."); }
            if (kind == Tcp && f.Ports?.Contains(port!.Value) == true) { points += 4; why.Add($"It accepts connections on port {port}, which the program uses."); }
            if (NetworkOf(f.Address) is { } net && net == NetworkOf(host)) { points++; why.Add("It is in the same part of the network as the old address."); }
            return (Points: points, Item: new SwapCandidate(f.Address, f.Name, f.Model, f.Mac, why));
        }).OrderByDescending(x => x.Points).ThenBy(x => x.Item.To, StringComparer.Ordinal).Take(MaxCandidates).Select(x => x.Item).ToList();
    }

    private static bool Mentions(FoundDevice f, string? word) => word is { Length: >= 2 } && (f.Model?.Contains(word, StringComparison.OrdinalIgnoreCase) == true || f.Name?.Contains(word, StringComparison.OrdinalIgnoreCase) == true);

    /// <summary>The first three numbers of an IPv4 address, or null.</summary>
    internal static string? NetworkOf(string address) => IPAddress.TryParse(address, out var ip) && ip.GetAddressBytes() is { Length: 4 } b ? $"{b[0]}.{b[1]}.{b[2]}" : null;

    // ------------------------------------------------------------------ the plan

    /// <summary>What a swap would do and what else is needed. Changes nothing and asks nobody. Throws <see cref="ArgumentException"/> for what makes no sense.</summary>
    public SwapPlan Plan(int slot, SwapRequest q)
    {
        var s = processor.Slot(slot);
        var kind = (q.Kind ?? "").Trim().ToLowerInvariant();
        var target = Clean(s, kind, q.Target);
        var d = Describe(s, rooms.Get(slot), s.Io.DeviceWatches.All, kind, target);
        var (maker, model) = (Text(q.Maker, "maker"), Text(q.Model, "model"));
        Text(q.Name, "name", 100);
        List<string> steps = [], notes = [], change = [];
        if (d.WhyNot is { } no) change.Add(no);
        string? to = null;
        if (d.WhyNot == null && !string.IsNullOrWhiteSpace(q.To))
        {
            to = Destination(s, kind, target, q.To);
            if (kind == IpId) steps.Add($"The panel that connects with IP ID {to} drives what the program knows as IP ID {target}. Nothing answers at {d.GoesTo?[^2..] ?? target} any more.");
            else
            {
                steps.Add($"When the program connects to {target}, OpenVP connects to {to} instead.");
                steps.AddRange(Siblings(s, s.Io.DeviceWatches.All, kind, target).Select(x => $"The same for {x.Target}, which the program also uses: it goes to {Moved(x.Target, to)}."));
                if (kind == Tcp) steps.Add("The program's open connection is closed, so that it connects again.");
            }
            if (d.RoomDevice != null && (maker != null || model != null) && (maker ?? d.Maker, model ?? d.Model) != (d.Maker, d.Model)) steps.Add("The room model gets the new maker and model.");
            if (d.Watched) steps.Add("The device stays watched. What was heard from the old one doesn't count any more.");
            else if (q.Watch && kind != IpId) steps.Add("The device is watched, with an alert when it stops answering.");
        }
        if (model != null && d.Model != null && !model.Equals(d.Model, StringComparison.OrdinalIgnoreCase))
            change.Add($"The old device was a {string.Join(" ", new[] { d.Maker, d.Model }.OfType<string>())}, the new one is a {string.Join(" ", new[] { maker, model }.OfType<string>())}. The program still sends the old one's commands. If the new one doesn't understand them, the program has to change.");
        else if (kind == IpId) notes.Add("If the new panel is another model, its pages have to be made for it. The program needs a change when it uses joins the old one didn't have.");
        else notes.Add("The program still sends the old device's commands. Another model may not understand them; then the program has to change.");
        if (kind is Tcp or Udp)
        {
            notes.Add("If the device needs a login or a setting to allow control over the network, set the new one up like the old one.");
            if (kind == Udp && d.WhyNot == null) notes.Add("Some programs look up a UDP address only when they start. If the new device isn't reached, restart the program.");
        }
        if (kind == IpId && s.FindDevice(Id(target)) == null) notes.Add("The running program hasn't registered this IP ID, so the panel does nothing until it does.");
        return new(d, to, d.WhyNot == null, steps, notes, change);
    }

    private static string? Text(string? s, string what, int max = RoomModel.MaxNameLength)
    {
        var t = (s ?? "").Trim();
        if (t.Length > max || t.Any(char.IsControl)) throw new ArgumentException($"A {what} is one line of at most {max} characters.");
        return t.Length == 0 ? null : t;
    }

    private static string Moved(string target, string to)
    {
        var (h, _) = NetworkRedirects.ParseEndpoint(to);
        return $"{(h.Contains(':') ? $"[{h}]" : h)}:{NetworkRedirects.ParseEndpoint(target).Port}";
    }

    /// <summary>The new address in full. Throws when it can't be one.</summary>
    private static string Destination(ProgramSlot s, string kind, string target, string to)
    {
        if (kind == IpId)
        {
            var id = Id(to);
            if (id == s.PublicIpId(Id(target))) throw new ArgumentException($"The program's IP ID {target} already answers at {id:X2}.");
            return id.ToString("X2", CultureInfo.InvariantCulture);
        }
        to = to.Trim();
        if (to.StartsWith("sim:", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("A simulator isn't the new device. Use a network redirect for that.");
        if (IPAddress.TryParse(to, out var bare) && bare.GetAddressBytes().Length == 16 && !to.StartsWith('[')) to = $"[{to}]";
        var (host, port) = NetworkRedirects.ParseEndpoint(to);
        port ??= to.EndsWith(']') || !to.Contains(':') ? NetworkRedirects.ParseEndpoint(target).Port : null;
        if (host.Length is 0 or > 180 || port is null or < 1 or > 65535 || Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new ArgumentException("Give the new device's address, like 192.168.1.60 or 192.168.1.60:23.");
        to = $"{(host.Contains(':') ? $"[{host}]" : host)}:{port}";
        var (oldHost, oldPort) = NetworkRedirects.ParseEndpoint(target);
        if (to.Equals(target, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("That is the address the program uses already. If the device is back there, undo the swap instead.");
        if (s.Io.Redirects.Saved(oldHost, oldPort!.Value, kind) is { Redirected: true } now && $"{now.Host}:{now.Port}".Equals($"{host}:{port}", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("The program is sent to that address already.");
        if (s.Io.IsSimulator(kind, to)) throw new ArgumentException("One of OpenVP's simulators answers there. Use a network redirect for that.");
        return to;
    }

    // ------------------------------------------------------------------ doing it

    /// <summary>Points the slot at the new device. Throws <see cref="ArgumentException"/> or <see cref="SwapException"/>; then nothing was changed.</summary>
    /// <param name="by">Who asks, for the slot lock.</param>
    /// <param name="mayModel">Whether they may change the room model.</param>
    /// <param name="person">Their name when it is a person who can confirm the room model, else null.</param>
    public SwapView Apply(int slot, SwapRequest q, Principal? by, string who, bool mayModel = true, string? person = null)
    {
        var s = processor.Slot(slot);
        MayChange(slot, by);
        DeviceSwap swap;
        var notes = new List<string>();
        lock (_gate)
        {
            var plan = Plan(slot, q);
            var d = plan.Device;
            if (!plan.Possible) throw new SwapException(SwapRefusal.Conflict, plan.ProgramChange[0]);
            if (plan.To is not { } to) throw new ArgumentException(d.Kind == IpId ? "Give the IP ID the new panel connects with." : "Give the new device's address.");
            var (list, error) = Read(slot);
            if (error != null) throw new SwapException(SwapRefusal.Failed, error);
            if (d.Kind == Tcp && s.Io.Diversions.Covers(Tcp, d.Target)) throw new SwapException(SwapRefusal.Conflict, "A temporary workaround stands in for this device. End it first.");
            var name = Text(q.Name, "name", 100) ?? d.Name;
            swap = new DeviceSwap(Guid.NewGuid().ToString("N")[..8], d.Kind, d.Target, to, name, who, _clock());
            _marks[swap.Id] = Marked(s, d.Kind, d.Target);
            try
            {
                if (d.Kind == IpId)
                {
                    swap = swap with { PublicBefore = s.PublicIpId(Id(d.Target)).ToString("X2", CultureInfo.InvariantCulture) };
                    s.SetIpRemap(Id(d.Target), Id(to));
                }
                else
                    foreach (var (kind, from) in Siblings(s, s.Io.DeviceWatches.All, d.Kind, d.Target).Prepend((d.Kind, d.Target)))
                    {
                        var r = Send(s, kind, from, Same(kind, from, d.Kind, d.Target) ? to : Moved(from, to), name);
                        swap = swap with { Redirects = [.. swap.Redirects, r] };
                    }
                var (maker, model) = (Text(q.Maker, "maker"), Text(q.Model, "model"));
                if (d.RoomDevice != null && (maker ?? d.Maker, model ?? d.Model) is var next && next != (d.Maker, d.Model))
                {
                    if (!mayModel) notes.Add("The room model still has the old maker and model: you may not change it.");
                    else if (rooms.Relabel(slot, d.RoomDevice, next.Item1, next.Item2, person) != null)
                    {
                        swap = swap with { RoomDevice = d.RoomDevice, MakerBefore = d.Maker, ModelBefore = d.Model, Maker = next.Item1, Model = next.Item2 };
                        if (person == null) notes.Add("A person has to confirm the device in the room model again.");
                    }
                }
                if (q.Watch && !d.Watched && d.Kind != IpId)
                {
                    try { swap = swap with { WatchId = s.Io.DeviceWatches.Add(new DeviceWatchDef { Kind = d.Kind, Target = d.Target, Name = name }).Watch.Id }; }
                    catch (ArgumentException e) { notes.Add($"The device isn't watched: {e.Message}"); }
                }
                Write(slot, [.. list, swap]);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Restore(s, swap, person);
                _marks.TryRemove(swap.Id, out _);
                throw new SwapException(SwapRefusal.Failed, $"Nothing was changed: {e.Message}");
            }
        }
        Switched(s, swap);
        s.Log("Notice", $"Device swap: {swap.Name} ({(swap.Kind == IpId ? "IP ID " : "")}{swap.Target}) is now at {swap.To} ({who})");
        return View(slot, swap, notes);
    }

    /// <summary>Puts everything a swap changed back. Null when there is no such swap.</summary>
    public SwapView? Undo(int slot, string id, Principal? by, string who, string? person = null)
    {
        var s = processor.Slot(slot);
        MayChange(slot, by);
        DeviceSwap swap;
        lock (_gate)
        {
            var (list, error) = Read(slot);
            var at = list.FindIndex(x => x.Id == id);
            if (at < 0) return error == null ? null : throw new SwapException(SwapRefusal.Failed, error);
            if (WhyNotUndo(s, list, list[at]) is { } no) throw new SwapException(SwapRefusal.Conflict, no);
            swap = list[at] with { UndoneBy = who, UndoneAt = _clock() };
            var next = list.ToList();
            next[at] = swap;
            // First the note, so that a disk that is full leaves the swap as it is.
            try { Write(slot, next); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new SwapException(SwapRefusal.Failed, $"It couldn't be undone: {e.Message}"); }
            if (Restore(s, swap, person) is { } problem)
            {
                try { Write(slot, list); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                throw new SwapException(SwapRefusal.Failed, $"Not all of it could be undone: {problem}");
            }
        }
        Switched(s, swap);
        s.Log("Notice", $"Device swap undone: {swap.Name} ({(swap.Kind == IpId ? "IP ID " : "")}{swap.Target}) ({who})");
        return View(slot, swap, []);
    }

    private void MayChange(int slot, Principal? by)
    {
        if (locks?.Blocking(slot, by) is { } held) throw new SwapException(SwapRefusal.Locked, SlotLocks.Message(held));
        if (busy?.Invoke(slot) is { } why) throw new SwapException(SwapRefusal.Busy, why);
    }

    /// <summary>Makes the redirect, or changes the one there is for exactly this address (it would win over a new one).</summary>
    private static SwapRedirect Send(ProgramSlot s, string kind, string from, string to, string name)
    {
        var note = $"Device swap: {name}";
        var old = s.Io.Redirects.List.FirstOrDefault(e => (e.Proto == "any" || e.Proto == kind) && e.Enabled && e.From.Equals(from, StringComparison.OrdinalIgnoreCase));
        if (old == null) return new(s.Io.Redirects.Add(new RedirectEntry { From = from, To = to, Proto = kind, Note = note, Moved = true }).Id, from, to, null);
        s.Io.Redirects.Update(old.Id, new RedirectEntry { From = old.From, To = to, Proto = old.Proto, Note = note, Moved = true });
        return new(old.Id, from, to, old);
    }

    /// <summary>Puts back what a swap changed, as far as it is still as the swap left it. What couldn't be put back, or null.</summary>
    private string? Restore(ProgramSlot s, DeviceSwap swap, string? person)
    {
        string? problem = null;
        void Try(Action a) { try { a(); } catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException) { problem ??= e.Message; } }
        foreach (var r in swap.Redirects) Try(() => { if (r.Before is { } b) s.Io.Redirects.Update(r.Id, b); else s.Io.Redirects.Remove(r.Id); });
        if (swap is { Kind: IpId, PublicBefore: { } was } && s.PublicIpId(Id(swap.Target)) == Id(swap.To)) Try(() => s.SetIpRemap(Id(swap.Target), Id(was)));
        if (swap.WatchId is { } w) Try(() => s.Io.DeviceWatches.Remove(w));
        if (swap.RoomDevice is { } rd && rooms.Get(s.Number)?.DeviceList.FirstOrDefault(d => d.Id == rd) is { } now && now.Maker == swap.Maker && now.Model == swap.Model)
            Try(() => rooms.Relabel(s.Number, rd, swap.MakerBefore, swap.ModelBefore, person));
        return problem;
    }

    /// <summary>The program connects again and so reaches the other address, and what a watch knew is about the other device.</summary>
    private static void Switched(ProgramSlot s, DeviceSwap swap)
    {
        foreach (var from in swap.Redirects.Select(r => r.From))
        {
            foreach (var c in s.Io.Diversions.Connections(from)) if (c.Closed == null) c.HangUp?.Invoke();
            s.Io.DeviceWatches.Forget(Tcp, from);
            s.Io.DeviceWatches.Forget(Udp, from);
        }
    }

    // ------------------------------------------------------------------ did it work

    /// <summary>The swaps of a slot, the newest first, each with whether the program talks to the new device; and why some couldn't be read.</summary>
    public (IReadOnlyList<SwapView> Swaps, string? Error) List(int slot)
    {
        var (list, error) = Read(slot);
        return (Enumerable.Reverse(list).Select(x => View(slot, x, [], list)).ToList(), error);
    }

    public SwapView? Get(int slot, string id) => Read(slot).Swaps.FirstOrDefault(x => x.Id == id) is { } swap ? View(slot, swap, []) : null;

    private SwapView View(int slot, DeviceSwap swap, IReadOnlyList<string> notes, List<DeviceSwap>? all = null)
    {
        var s = processor.Slot(slot);
        var check = Check(s, swap);
        if (check.State == "answering" && swap.AnsweredAt == null) swap = Answered(slot, swap);
        return new(swap, check, swap.UndoneAt != null ? "It was undone." : WhyNotUndo(s, all ?? Read(slot).Swaps, swap), notes);
    }

    private DeviceSwap Answered(int slot, DeviceSwap swap)
    {
        lock (_gate)
        {
            var (list, error) = Read(slot);
            var at = list.FindIndex(x => x.Id == swap.Id);
            if (at < 0 || error != null || list[at].AnsweredAt != null) return at < 0 ? swap : list[at];
            list[at] = list[at] with { AnsweredAt = _clock() };
            try { Write(slot, list); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* it is noted the next time somebody looks */ }
            return list[at];
        }
    }

    private static bool InPlace(ProgramSlot s, DeviceSwap swap)
    {
        if (swap.Kind == IpId) return s.PublicIpId(Id(swap.Target)) == Id(swap.To);
        var now = s.Io.Redirects.List;
        return swap.Redirects.Count > 0 && swap.Redirects.All(r => now.Any(e => e.Id == r.Id && e.Enabled && e.To.Equals(r.To, StringComparison.OrdinalIgnoreCase) && e.From.Equals(r.From, StringComparison.OrdinalIgnoreCase)));
    }

    private static string? WhyNotUndo(ProgramSlot s, List<DeviceSwap> all, DeviceSwap swap)
    {
        if (swap.UndoneAt != null) return "It was undone already.";
        var mine = swap.Redirects.Select(r => r.Id).ToHashSet();
        var later = all.SkipWhile(x => x.Id != swap.Id).Skip(1).Any(x => x.UndoneAt == null && (x.Kind == IpId ? Same(x.Kind, x.Target, swap.Kind, swap.Target) : x.Redirects.Any(r => mine.Contains(r.Id))));
        if (later) return "The device was swapped again after this. Undo that one first.";
        return InPlace(s, swap) ? null : swap.Kind == IpId ? "Somebody changed the IP ID remap since, so OpenVP leaves it as it is." : "Somebody changed the network redirect since, so OpenVP leaves it as it is. Change it under Network redirects.";
    }

    private static Mark Marked(ProgramSlot s, string kind, string target) => kind == IpId
        ? new(0, s.Devices.SelectMany(d => d.Connections).Select(c => long.TryParse(c.Id, out var n) ? n : 0).DefaultIfEmpty(0).Max(), new Dictionary<long, (long, long)>())
        : new(s.Io.Sockets.All.Select(r => r.Id).DefaultIfEmpty(0).Max(), 0, kind == Udp ? Sockets(s, kind, target).ToDictionary(r => r.Id, r => (r.BytesIn, r.BytesOut)) : new Dictionary<long, (long, long)>());

    private const string Works = "Try the device from the touch panel now: an answer doesn't prove that it understands every command.";

    private SwapCheck Check(ProgramSlot s, DeviceSwap swap)
    {
        if (swap.UndoneAt != null) return new("undone", "This swap was undone.", null);
        if (!InPlace(s, swap)) return new("changed", "Somebody changed where the program is sent since this swap.", null);
        if (s.State != SlotState.Running) return new("stopped", "The program isn't running, so nothing can be said about the new device.", "Start the program.");
        var mark = _marks.GetValueOrDefault(swap.Id) ?? new Mark(0, 0, new Dictionary<long, (long, long)>());
        if (swap.Kind == IpId)
        {
            var d = s.FindDevice(Id(swap.Target));
            if (d?.Connections.LastOrDefault(c => long.TryParse(c.Id, out var n) && n > mark.Connection) is { } c)
                return new("answering", $"A panel is connected with IP ID {swap.To}{(c.Hostname ?? c.Model) switch { { Length: > 0 } h => $" ({h})", _ => "" }}.", "Press a few buttons to make sure.");
            return d == null ? new("not-followed", $"The program hasn't registered IP ID {swap.Target}.", "The program has to have this IP ID. If it doesn't, it needs a change.")
                : new("waiting", "No panel has connected with the new IP ID yet.", $"Set the panel's IP ID to {swap.To} and its processor address to this OpenVP, and restart it.");
        }
        var all = Sockets(s, swap.Kind, swap.Target);
        if (swap.Kind == Udp)
        {
            long In(SocketRecord r) => r.BytesIn - (mark.Udp.TryGetValue(r.Id, out var was) ? was.In : 0);
            long Out(SocketRecord r) => r.BytesOut - (mark.Udp.TryGetValue(r.Id, out var was) ? was.Out : 0);
            if (all.Any(r => r.Closed == null && r.Kind == "SIMPL+ UDP socket" && r.Id <= mark.Socket)) return new("not-followed", "The program looked the old address up when it started, and still uses it.", "Restart the program.");
            return all.Any(r => In(r) > 0) ? new("answering", "The new device answers the program.", Works)
                : all.Any(r => Out(r) > 0) ? new("silent", "The program has sent something, and nothing has come back yet.", Quiet)
                : new("waiting", "The program hasn't sent anything to it yet.", "Use the device from the touch panel. If nothing happens, restart the program.");
        }
        var recs = all.Where(r => r.Id > mark.Socket).ToList();
        if (recs.Count == 0) return new("waiting", "The program hasn't connected again yet.", "Use the device from the touch panel. If the program doesn't connect by itself, restart it.");
        var newest = recs[0];
        if (Straight.TryGetValue(newest.Kind, out var straight)) return new("not-followed", "The program still goes to the old address.", straight);
        if (newest.RedirectedTo is not { } went) return newest.State == "opening" ? new("waiting", "The program is connecting.", null)
            : new("not-followed", "The program still goes to the old address.", "This kind of connection can't be sent elsewhere. Change the address in the program.");
        if (!went.Equals(Key(swap.To), StringComparison.OrdinalIgnoreCase)) return new("changed", "Something else decides where the program is sent now, such as a temporary workaround.", null);
        if (newest.State == "connect failed") return new("no-connection", "The program can't connect to the new address.", "Check the address, that the device is on, and that control over the network is switched on in it. If it uses another port, swap again with address:port.");
        if (newest.BytesIn > 0 || (newest.Closed == null && recs.Any(r => r.BytesIn > 0))) return new("answering", "The new device answers the program.", Works);
        if (newest.Closed != null) return new("hung-up", "The new device closed the connection without an answer.", "It may allow only one connection, or only certain addresses. Look at its network settings.");
        if (newest.State != "connected") return new("waiting", "The program is connecting.", null);
        return newest.BytesOut > 0 ? new("silent", "The program is connected and has sent something, but nothing has come back yet.", Quiet)
            : new("connected", "The program is connected. It hasn't sent anything yet.", "Use the device from the touch panel to see whether it answers.");
    }

    private const string Quiet = "If it stays like this, the new device may not understand the program's commands, or it wants a login first. Then the program or the device's settings have to change.";

    // ------------------------------------------------------------------ the file

    private (List<DeviceSwap> Swaps, string? Error) Read(int slot)
    {
        try
        {
            var list = (SecurityFiles.Load<FileShape>(FileOf(slot)).Swaps ?? []).OfType<DeviceSwap>().Where(Whole).ToList();
            return (list, null);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return ([], "The file with the swaps (devices/swaps.json in the slot's folder) can't be read. Move it away to start a new one; the redirects themselves aren't in it.");
        }
    }

    private static bool Whole(DeviceSwap x)
    {
        if (string.IsNullOrEmpty(x.Id) || x.Target == null || x.To == null || x.Redirects == null || x.Redirects.Any(r => r?.Id == null || r.From == null || r.To == null)) return false;
        if (x.Kind is Tcp or Udp) return true;
        if (x.Kind != IpId) return false;
        try { Id(x.Target); Id(x.To); if (x.PublicBefore != null) Id(x.PublicBefore); return true; } catch (ArgumentException) { return false; }
    }

    private void Write(int slot, List<DeviceSwap> list)
    {
        while (list.Count > MaxKept)
        {
            var old = list.FindIndex(x => x.UndoneAt != null);
            if (list.Count > 0) _marks.TryRemove(list[Math.Max(0, old)].Id, out _);
            list.RemoveAt(Math.Max(0, old));
        }
        SecurityFiles.Save(FileOf(slot), new FileShape { Swaps = [.. list] });
    }
}
