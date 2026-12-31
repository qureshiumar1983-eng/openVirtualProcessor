using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Assets;

/// <summary>
/// Asset records (docs/asset-records.md): per slot what is known of each device, from a person, from the room model and from what touch panels say about
/// themselves; who changed what; warranty reminders; and changes that happened shortly before faults began. What a person wrote is a setting
/// (<c>program01/assets/assets.json</c>), what changed is history (<c>history/assets/slot01.json</c>). It asks no device anything and never touches a room.
/// Safe to use from several threads.
/// </summary>
public sealed class AssetService : IDisposable
{
    public const int MaxAssets = 200, MaxChanges = 1000, WarnDays = 60, SoonDays = 14, EndedDays = 30;
    /// <summary>For the timing flag: how long after a change faults may begin, how long before it there must have been none, and how old the change may be.</summary>
    public const int FaultDays = 7, QuietDays = 14, FlagDays = 90;
    private static readonly TimeSpan SaveSeen = TimeSpan.FromHours(1);

    private sealed class AssetFile { public List<Asset> Assets { get; set; } = new(); }
    private sealed class HistoryFile
    {
        public List<AssetChange> Changes { get; set; } = new();
        /// <summary>By asset, then by field.</summary>
        public Dictionary<string, Dictionary<string, AssetSeen>> Seen { get; set; } = new();
        public List<string> Told { get; set; } = new();
    }
    private sealed class Room { public AssetFile File = new(); public HistoryFile History = new(); public string? Problem; public DateTimeOffset Saved; public bool Unsaved; }

    private readonly Processor _processor;
    private readonly RoomModels _rooms;
    private readonly RoomWearService? _wear;
    private readonly AlertEngine? _alerts;
    private readonly Func<int, string> _name;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;
    private readonly object _gate = new();
    private readonly Room[] _slots;
    private readonly Timer? _timer;
    private bool _disposed;

    /// <summary>A device says something else about itself than before: slot and a sentence, for the activity feed.</summary>
    public event Action<int, string>? Noticed;

    /// <param name="wear">Knows the faults, for the timing flag; null: no such flag.</param>
    public AssetService(Processor processor, RoomModels rooms, RoomWearService? wear = null, AlertEngine? alerts = null, Func<int, string>? nameOf = null, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null, bool autoStart = true)
    {
        _processor = processor; _rooms = rooms; _wear = wear; _alerts = alerts; _name = nameOf ?? (n => $"Slot {n}"); _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _slots = processor.Slots.Select(_ => new Room()).ToArray();
        Reload();
        if (autoStart) _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(40), TimeSpan.FromMinutes(1));
    }

    private Room Of(int slot) => slot >= 1 && slot <= _slots.Length ? _slots[slot - 1] : throw new ArgumentException($"Slot must be 1 to {_slots.Length}.");
    private string FileOf(int slot) => Path.Combine(DataLayout.SlotFolder(_processor.DataDirectory, slot), "assets", "assets.json");
    private string HistoryOf(int slot) => Path.Combine(_processor.DataDirectory, "history", "assets", $"slot{slot:00}.json");
    private DateOnly DayOf(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, _zone).DateTime);
    private DateTimeOffset StartOf(DateOnly d) { var t = d.ToDateTime(TimeOnly.MinValue); while (_zone.IsInvalidTime(t)) t = t.AddMinutes(30); return new(t, _zone.GetUtcOffset(t)); }
    private string When(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, _zone).ToString("yyyy-MM-dd HH:mm");
    public DateOnly Today => DayOf(_clock());

    // ------------------------------------------------------------------ reading

    /// <summary>Whether there is anything to list.</summary>
    public bool Has(int slot) { lock (_gate) if (Of(slot).File.Assets.Count > 0) return true; return _rooms.Get(slot)?.DeviceList.Any(d => d.Origin.Confirmed) == true; }

    /// <summary>What changed, newest first.</summary>
    public IReadOnlyList<AssetChange> History(int slot, int max = 100) { lock (_gate) return Of(slot).History.Changes.AsEnumerable().Reverse().Take(max).ToList(); }

    public AssetRoom Get(int slot)
    {
        var devices = _rooms.Get(slot)?.DeviceList ?? [];
        var known = devices.Where(d => d.Origin.Confirmed).ToList();
        List<(string Id, RoomDevice? Device, Dictionary<string, AssetValue> Fields)> rows;
        List<AssetChange> changes;
        string? problem;
        lock (_gate)
        {
            var r = Of(slot);
            rows = known.Select(d => (d.Id, (RoomDevice?)d)).Concat(r.File.Assets.Where(a => known.All(d => d.Id != a.Id)).Select(a => (a.Id, devices.FirstOrDefault(d => d.Id == a.Id)))).Select(x => (x.Id, x.Item2, Fields(r, x.Id, x.Item2))).ToList();
            changes = r.History.Changes.ToList();
            problem = r.Problem;
        }
        var twice = rows.Where(x => x.Fields.ContainsKey(AssetFields.Serial)).GroupBy(x => x.Fields[AssetFields.Serial].Value, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var list = rows.Select(x =>
        {
            var name = NameIn(x.Fields, x.Id);
            var flags = new List<AssetFlag>();
            int? days = AssetFields.Day(x.Fields.GetValueOrDefault(AssetFields.WarrantyEnds)?.Value) is { } end ? end.DayNumber - Today.DayNumber : null;
            if (Timing(slot, x.Id, changes) is { } timing) flags.Add(timing);
            foreach (var (f, v) in x.Fields.Where(f => f.Value.Seen != null))
                flags.Add(new(AssetFlag.Differs, $"The {AssetFields.Text(f)} on record isn't what the device says", $"On record: {v.Value}. The device itself said {v.Seen} on {When(v.At!.Value)}."));
            if (x.Fields.GetValueOrDefault(AssetFields.Serial)?.Value is { } serial && twice.TryGetValue(serial, out var same))
                flags.Add(new(AssetFlag.Serial, "Another device has the same serial number", $"Also on record for {string.Join(", ", same.Where(o => o.Id != x.Id).Select(o => NameIn(o.Fields, o.Id)))}."));
            if (days <= WarnDays) flags.Add(new(AssetFlag.Warranty, days < 0 ? "The warranty has ended" : days == 0 ? "The warranty ends today" : $"The warranty ends in {(days == 1 ? "1 day" : $"{days} days")}", $"It runs until {x.Fields[AssetFields.WarrantyEnds].Value}."));
            var inModel = x.Device?.Origin.Confirmed == true;
            if (!inModel && !x.Id.StartsWith("x-", StringComparison.Ordinal))
                flags.Add(new(AssetFlag.Gone, x.Device == null ? "It is no longer in the room model" : "It isn't confirmed in the room model any more", x.Device == null ? "If the device is gone, delete its record; the history stays." : "Confirm it there if it is still right."));
            return new AssetView(x.Id, inModel, name, x.Fields, Reached(x.Device?.Connection), days, flags);
        }).ToList();
        return new(slot, list, devices.Count(d => !d.Origin.Confirmed), problem);
    }

    private static string NameIn(IReadOnlyDictionary<string, AssetValue> f, string id) => f.GetValueOrDefault(AssetFields.Name)?.Value ?? id;

    private static string? Reached(RoomConnection? c) => c switch { { IpId: { } ip } => $"IP ID {ip}", { Socket: { } s } => $"network, {s}", { ComPort: { } p } => $"COM port {p}", _ => null };

    /// <summary>What the room model says about a device. The address is the one the program calls.</summary>
    private static string? FromModel(RoomDevice? d, string field) => d == null ? null : field switch
    {
        AssetFields.Name => d.Name, AssetFields.Kind => d.Kind, AssetFields.Maker => d.Maker, AssetFields.Model => d.Model,
        AssetFields.Address => d.Connection?.Socket is { Length: > 0 } s ? Host(s) : null, _ => null
    };

    private static string Host(string socket)
    {
        var at = socket.LastIndexOf(':');
        return at > 0 && int.TryParse(socket.AsSpan(at + 1), out _) && (socket.IndexOf(':') == at || socket[at - 1] == ']') ? socket[..at].Trim('[', ']') : socket;
    }

    /// <summary>What OpenVP knows without a person: the device itself goes before the room model.</summary>
    private static AssetValue? Own(Room r, string id, RoomDevice? d, string field) =>
        r.History.Seen.GetValueOrDefault(id)?.GetValueOrDefault(field) is { } s ? new(s.Value, AssetValue.Device, At: s.At) : FromModel(d, field) is { Length: > 0 } m ? new(m, AssetValue.RoomModel) : null;

    private static Dictionary<string, AssetValue> Fields(Room r, string id, RoomDevice? d)
    {
        var mine = r.File.Assets.Find(a => a.Id == id)?.Values;
        var res = new Dictionary<string, AssetValue>();
        foreach (var f in AssetFields.All)
        {
            var own = Own(r, id, d, f);
            if (mine?.GetValueOrDefault(f) is { } v) res[f] = own is { From: AssetValue.Device } && !own.Value.Equals(v, StringComparison.OrdinalIgnoreCase) ? new(v, AssetValue.Person, own.Value, own.At) : new(v, AssetValue.Person);
            else if (own != null) res[f] = own;
        }
        return res;
    }

    // ------------------------------------------------------------------ changes and faults

    /// <summary>
    /// Whether faults began shortly after the device changed. Only when OpenVP saw them begin, watched the room before the change, and saw no fault then.
    /// It says what came after what, and no more.
    /// </summary>
    private AssetFlag? Timing(int slot, string id, List<AssetChange> changes)
    {
        if (_wear == null) return null;
        var now = _clock();
        foreach (var g in changes.Where(c => c.Asset == id && c is { From: not null, To: not null } && AssetFields.Hardware.Contains(c.Field)).GroupBy(c => (c.Time, c.Source, c.Before, c.On)).OrderByDescending(g => g.Key.Time))
        {
            // It changed at some time from "from" to "to".
            var (from, to) = g.Key.On is { } on ? (StartOf(on), StartOf(on.AddDays(1))) : (g.Key.Before ?? g.Key.Time, g.Key.Time);
            if (now - to > TimeSpan.FromDays(FlagDays) || to - from > TimeSpan.FromDays(FaultDays)) continue;
            var early = from.AddDays(-QuietDays);
            var all = _wear.Faults(slot, DateTimeOffset.MinValue, now);
            if (all.Count >= RoomWearStore.MaxFaults && all.Min(f => f.Start) > early) continue; // the older ones aren't kept, so nobody can say there were none
            var near = all.Where(f => f.Device == id && f.Start <= to.AddDays(FaultDays) && (f.End ?? now) >= early).OrderBy(f => f.Start).ToList();
            var first = near.FirstOrDefault();
            if (first == null || first.Start < from || !first.StartSeen) continue; // none, some before it too, or nobody saw when they began
            var (day, last) = (DayOf(from), DayOf(from).AddDays(-1));
            var watched = _wear.Days(slot, day.AddDays(-QuietDays), last).Count(d => d.WatchedSeconds > 0);
            if (watched == 0) continue;
            var whatList = g.Select(c => AssetFields.Text(c.Field)).Distinct().ToList();
            var what = whatList.Count == 1 ? whatList[0] : string.Join(", ", whatList[..^1]) + " and " + whatList[^1];
            var noted = g.Key.Source != AssetChange.FromDevice && g.Key.On == null; // when it really changed, nobody said
            var gap = DayOf(first.Start).DayNumber - (g.Key.On ?? DayOf(to)).DayNumber;
            var when = gap <= 0 ? "on the day" : gap == 1 ? "the day before" : $"{gap} days before";
            var kind = first.Kind switch { WearFault.Offline => "it went offline", WearFault.Silent => "it stopped answering", _ => "it reported an error" };
            var count = near.Count;
            return new(AssetFlag.Timing, $"The {what} {(noted ? "was noted as changed" : "changed")} {when} the faults began",
                string.Join(", ", g.Select(c => $"{AssetFields.Text(c.Field)} from {c.From} to {c.To}")) + (g.Key.On is { } d ? $", on {d:yyyy-MM-dd}. " : noted ? $", written down {When(to)}; when it really changed isn't known. " : from == to ? $", {When(to)}. " : $", at some time from {When(from)} to {When(to)}. ")
                + $"The first fault after that: {kind}, {When(first.Start)}{(first.Start < to ? ", which may have been before or after the change" : "")}. {(count == 1 ? "That is the only one" : $"{count} faults began")} up to {FaultDays} days after it, and none was seen in the {QuietDays} days before (OpenVP watched the room on {watched} of them). This is timing, not proof.");
        }
        return null;
    }

    // ------------------------------------------------------------------ changing

    /// <summary>
    /// Writes down values; null or empty takes a person's value away, so what OpenVP knows itself shows again. No <paramref name="id"/>: something new that isn't in the room model.
    /// Throws <see cref="ArgumentException"/>, <see cref="KeyNotFoundException"/>, or <see cref="InvalidOperationException"/> if it can't be saved.
    /// </summary>
    /// <param name="on">The day the change was made to the device, if it is known.</param>
    public AssetView Save(int slot, string? id, IReadOnlyDictionary<string, string?> values, string by, string source, DateOnly? on = null)
    {
        if (values.Count == 0) throw new ArgumentException($"Say what to write down: {string.Join(", ", AssetFields.All)}.");
        if (on > Today) throw new ArgumentException("The day of the change is in the future.");
        lock (_gate)
        {
            var r = Of(slot);
            var assets = r.File.Assets.ToList();
            var changes = new List<AssetChange>();
            id = Put(slot, r, assets, changes, id, values, by, source, on, out _);
            Commit(slot, r, assets, changes);
        }
        Remind(slot);
        return Get(slot).Assets.First(a => a.Id == id);
    }

    /// <summary>One device in <paramref name="assets"/>, without saving. Returns its id.</summary>
    private string Put(int slot, Room r, List<Asset> assets, List<AssetChange> changes, string? id, IReadOnlyDictionary<string, string?> values, string by, string source, DateOnly? on, out List<AssetImportChange> diff)
    {
        var at = id == null ? -1 : assets.FindIndex(a => a.Id == id);
        var device = id == null ? null : _rooms.Get(slot)?.DeviceList.FirstOrDefault(d => d.Id == id && (at >= 0 || d.Origin.Confirmed));
        if (id != null && at < 0 && device == null) throw new KeyNotFoundException("There's no such device in this room.");
        var isNew = id == null;
        id ??= "x-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var mine = at < 0 ? new Dictionary<string, string>() : new(assets[at].Values);
        diff = new();
        foreach (var (field, given) in values)
        {
            var v = AssetFields.Clean(field, given);
            var own = Own(r, id, device, field)?.Value;
            var was = mine.GetValueOrDefault(field) ?? own;
            if (v == null || v == own) mine.Remove(field); else mine[field] = v; // the same as OpenVP knows isn't written down, so it stays up to date
            if ((v ?? own) != was) diff.Add(new(field, was, v ?? own));
        }
        if (device == null && !mine.ContainsKey(AssetFields.Name)) throw new ArgumentException("Give the device a name.");
        if (AssetFields.Day(mine.GetValueOrDefault(AssetFields.Installed)) is { } i && AssetFields.Day(mine.GetValueOrDefault(AssetFields.WarrantyEnds)) is { } e && e < i) throw new ArgumentException("The warranty ends before the device was installed.");
        var name = mine.GetValueOrDefault(AssetFields.Name) ?? device!.Name;
        var now = _clock();
        if (isNew) changes.Add(new(id, name, AssetChange.Added, null, name, now, by, source));
        else changes.AddRange(diff.Select(c => new AssetChange(id, name, c.Field, c.From, c.To, now, by, source, On: on)));
        var next = new Asset(id, mine);
        if (mine.Count == 0) { if (at >= 0) assets.RemoveAt(at); }
        else if (at >= 0) assets[at] = next;
        else if (assets.Count >= MaxAssets) throw new ArgumentException($"A room can have at most {MaxAssets} devices on record.");
        else assets.Add(next);
        return id;
    }

    /// <summary>Deletes what a person wrote down; the history stays. A device in the room model stays in the list with what OpenVP knows. Null when there is nothing.</summary>
    public string? Delete(int slot, string? id, string by, string source)
    {
        string name;
        lock (_gate)
        {
            var r = Of(slot);
            if (r.File.Assets.Find(a => a.Id == id) is not { } gone) return null;
            name = gone.Values.GetValueOrDefault(AssetFields.Name) ?? _rooms.Get(slot)?.DeviceList.FirstOrDefault(d => d.Id == id)?.Name ?? gone.Id;
            Commit(slot, r, r.File.Assets.Where(a => a.Id != id).ToList(), [new(gone.Id, name, AssetChange.Removed, name, null, _clock(), by, source)]);
        }
        Remind(slot);
        return name;
    }

    /// <summary>
    /// Takes over a CSV file: all of it, or nothing when a line is wrong. A line belongs to the device with its id, else its serial number, else its name; otherwise it is new.
    /// An empty cell changes nothing. Throws <see cref="ArgumentException"/> when it isn't a table at all.
    /// </summary>
    /// <param name="apply">False: only say what would change.</param>
    public AssetImport Import(int slot, string csv, string by, bool apply)
    {
        var (rows, ignored, errors) = AssetCsv.Read(csv);
        var other = rows.RemoveAll(x => x.Slot is { } s && s != slot);
        var have = Get(slot).Assets;
        var done = new List<AssetImportRow>();
        var used = new HashSet<string>();
        lock (_gate)
        {
            var r = Of(slot);
            var assets = r.File.Assets.ToList();
            var changes = new List<AssetChange>();
            foreach (var x in rows)
                try
                {
                    AssetView? One(Func<AssetView, bool> same) => have.Where(same).Take(2).ToList() is [var one] ? one : null;
                    var to = One(a => a.Id == x.Id)
                        ?? (x.Values.GetValueOrDefault(AssetFields.Serial) is { } serial ? One(a => serial.Equals(a[AssetFields.Serial], StringComparison.OrdinalIgnoreCase)) : null)
                        ?? (x.Values.GetValueOrDefault(AssetFields.Name) is { } name ? One(a => name.Equals(a.Name, StringComparison.OrdinalIgnoreCase)) : null);
                    if (to != null && !used.Add(to.Id)) throw new ArgumentException($"another line is for {to.Name} already.");
                    if (x.Values.Count == 0) continue;
                    var id = Put(slot, r, assets, changes, to?.Id, x.Values.ToDictionary(v => v.Key, v => (string?)v.Value), by, AssetChange.FromCsv, null, out var diff);
                    done.Add(new(x.Line, x.Values.GetValueOrDefault(AssetFields.Name) ?? to?.Name ?? id, to == null ? "add" : diff.Count > 0 ? "change" : "same", diff));
                }
                catch (Exception e) when (e is ArgumentException or KeyNotFoundException) { errors.Add($"Line {x.Line}: {e.Message}"); }
            if (errors.Count > 0 || !apply) return new(false, done, errors.Take(50).ToList(), ignored, other);
            Commit(slot, r, assets, changes);
        }
        Remind(slot);
        return new(true, done, [], ignored, other);
    }

    private void Commit(int slot, Room r, List<Asset> assets, List<AssetChange> changes)
    {
        try
        {
            IntegrationFiles.Save(FileOf(slot), new AssetFile { Assets = assets });
            r.File.Assets = assets;
            if (changes.Count == 0) return;
            r.History.Changes = r.History.Changes.Concat(changes).TakeLast(MaxChanges).ToList();
            SaveHistory(slot, r);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The asset records couldn't be saved: {e.Message}", e); }
    }

    private void SaveHistory(int slot, Room r) { r.Saved = _clock(); IntegrationFiles.Save(HistoryOf(slot), r.History, ownerOnly: true); r.Unsaved = false; }

    // ------------------------------------------------------------------ what devices say, and reminders

    /// <summary>Reads what connected panels said about themselves and sees to the reminders. The timer calls it once a minute.</summary>
    public void Tick()
    {
        for (var n = 1; n <= _slots.Length; n++)
            try { Look(n); Remind(n); }
            catch (Exception e) { _processor.Slot(n).Log("Warning", $"The asset records couldn't be brought up to date: {e.Message}"); }
    }

    private void Look(int slot)
    {
        foreach (var d in _rooms.Get(slot)?.DeviceList.Where(d => d.Origin.Confirmed && d.Connection?.IpId != null) ?? [])
        {
            // Only a client that named its model itself: a browser or an app on somebody's laptop isn't the device.
            var said = _processor.Slot(slot).FindDevice(PanelUi.ParseIpId(d.Connection!.IpId!))?.Connections.Where(c => c.Transport == "CIP" && !string.IsNullOrWhiteSpace(c.Model)).ToList() ?? [];
            if (said.Count == 0) continue;
            string? Same(Func<DeviceConnection, string?> of) => said.Select(of).Distinct().Take(2).ToList() is [{ } one] ? one : null;
            var found = new[] { (AssetFields.Model, Same(c => c.Model)), (AssetFields.Firmware, Same(c => c.Firmware)), (AssetFields.Mac, Same(c => c.MacAddress)), (AssetFields.Address, Same(c => Ip(c.RemoteAddress))) };
            var news = new List<string>();
            lock (_gate)
            {
                if (_disposed) return;
                var r = Of(slot);
                var now = _clock();
                if (!r.History.Seen.TryGetValue(d.Id, out var seen)) r.History.Seen[d.Id] = seen = new();
                var name = NameIn(Fields(r, d.Id, d), d.Id);
                var changed = false;
                foreach (var (field, raw) in found)
                {
                    string? v;
                    try { v = AssetFields.Clean(field, raw); } catch (ArgumentException) { continue; }
                    if (v == null) continue;
                    if (seen.TryGetValue(field, out var was) && was.Value != v)
                    {
                        r.History.Changes.Add(new(d.Id, name, field, was.Value, v, now, "", AssetChange.FromDevice, was.At));
                        news.Add($"{name} now says its {AssetFields.Text(field)} is {v}; it was {was.Value}");
                    }
                    changed |= was?.Value != v;
                    seen[field] = new(v, now);
                    r.Unsaved = true;
                }
                if (r.History.Changes.Count > MaxChanges) r.History.Changes = r.History.Changes.TakeLast(MaxChanges).ToList();
                if (changed || now - r.Saved >= SaveSeen || now < r.Saved) SaveHistory(slot, r);
            }
            foreach (var x in news) Noticed?.Invoke(slot, x);
        }
    }

    private static string? Ip(string address) => IPAddress.TryParse(address, out var ip) ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString() : null;

    private void Remind(int slot)
    {
        if (_alerts == null) return;
        var key = $"{AlertKinds.WarrantyEnding}:{slot}";
        lock (_gate) if (_disposed || (Of(slot).File.Assets.Count == 0 && Of(slot).History.Told.Count == 0)) return;
        var due = Get(slot).Assets.Where(a => a.WarrantyDays is <= WarnDays and >= -EndedDays).OrderBy(a => a.WarrantyDays).ToList();
        AlertCandidate? raise = null;
        lock (_gate)
        {
            var r = Of(slot);
            var told = r.History.Told;
            var ids = due.Select(a => $"{a.Id}@{a[AssetFields.WarrantyEnds]}@{(a.WarrantyDays < 0 ? "ended" : a.WarrantyDays <= SoonDays ? "soon" : "ahead")}").ToList();
            if (ids.Count == 0 ? told.Count == 0 : ids.All(told.Contains) || TimeZoneInfo.ConvertTime(_clock(), _zone).Hour < 8) return;
            r.History.Told = ids;
            if (ids.Count > 0)
                raise = new AlertCandidate(AlertKinds.WarrantyEnding, key, AlertSeverity.Warning, $"{_name(slot)}: {(due.Count == 1 ? "a warranty ends or has ended" : $"{due.Count} warranties end or have ended")}",
                    string.Join("\n", due.Take(10).Select(a => $"{a.Name}: {(a.WarrantyDays < 0 ? "ended" : "ends")} {a[AssetFields.WarrantyEnds]}.")) + (due.Count > 10 ? $"\nAnd {due.Count - 10} more." : ""), slot);
            // In memory it counts either way, so a full disk doesn't mean a reminder a minute.
            try { SaveHistory(slot, r); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _processor.Slot(slot).Log("Warning", $"The asset history couldn't be saved: {e.Message}"); }
        }
        if (raise != null) _alerts.Raise(raise); else _alerts.Resolve(key, "No warranty is about to end.");
    }

    // ------------------------------------------------------------------ files

    public void Reload() { for (var n = 1; n <= _slots.Length; n++) Reload(n); }

    /// <summary>Reads a slot's files again, after an import.</summary>
    public void Reload(int slot)
    {
        lock (_gate)
        {
            var r = Of(slot);
            r.Problem = null; r.Unsaved = false; r.Saved = _clock();
            r.File = Read<AssetFile>(FileOf(slot), r, "asset records");
            r.History = Read<HistoryFile>(HistoryOf(slot), r, "asset history");
            var ids = new HashSet<string>();
            r.File.Assets = (r.File.Assets ?? new()).Where(a => a is { Id.Length: > 0 and <= 60, Values: not null } && ids.Add(a.Id)).Take(MaxAssets).Select(a => a with { Values = a.Values.Select(v => (v.Key, Value: Try(v.Key, v.Value))).Where(v => v.Value != null).ToDictionary(v => v.Key, v => v.Value!) }).ToList();
            r.History.Changes = (r.History.Changes ?? new()).Where(c => c is { Asset: not null, Name: not null, Field: not null, By: not null, Source: not null } && c.Time.Year is > 2000 and < 2200).TakeLast(MaxChanges).ToList();
            r.History.Seen = (r.History.Seen ?? new()).Where(s => s.Value != null).Take(MaxAssets).ToDictionary(s => s.Key, s => s.Value.Where(v => v.Value?.Value != null && Try(v.Key, v.Value.Value) != null).ToDictionary(v => v.Key, v => v.Value));
            r.History.Told = (r.History.Told ?? new()).Where(t => t != null).Take(MaxAssets).ToList();
        }
        static string? Try(string field, string? v) { try { return AssetFields.Clean(field, v); } catch (ArgumentException) { return null; } }
    }

    private static T Read<T>(string path, Room r, string what) where T : new()
    {
        try
        {
            if (!File.Exists(path)) return new();
            if (new FileInfo(path).Length > 8 * 1024 * 1024) throw new JsonException("It is too big.");
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), IntegrationFiles.Json) ?? throw new JsonException("It is empty.");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Copy(path, path + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            r.Problem = $"The saved {what} couldn't be read, so they start again. The old file is kept as {Path.GetFileName(path)}.bad.";
            return new();
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            for (var n = 1; n <= _slots.Length; n++) if (_slots[n - 1].Unsaved) try { SaveHistory(n, _slots[n - 1]); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
