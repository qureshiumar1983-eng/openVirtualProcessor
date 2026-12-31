using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.RoomHelp;

namespace OpenVP.Core.Meetings;

/// <summary>What one room's calendar is used for.</summary>
public sealed record MeetingRoom
{
    /// <summary>Tell the room's people when it has a problem before a meeting. Off, its calendar only says when it is free.</summary>
    public bool Enabled { get; init; }
    /// <summary>The alert channels of the people who look after this room.</summary>
    public string[] Channels { get; init; } = [];
}

/// <summary>Saved in <c>calendars.json</c>, without the calendars' addresses: those are secrets.</summary>
public sealed record MeetingSettings
{
    /// <summary>How long before a meeting people are told.</summary>
    public int MinutesBefore { get; init; } = 60;
    /// <summary>Also write to the organizer, when the calendar has the address. Only an Admin turns this on.</summary>
    public bool Organizers { get; init; }
    /// <summary>The email channel whose server and sender are used for that.</summary>
    public string? Mail { get; init; }
    public Dictionary<int, MeetingRoom> Rooms { get; init; } = [];
}

/// <summary>What is known of one room's calendar.</summary>
/// <param name="Source"><c>address</c>, <c>file</c>, or null when it has none.</param>
/// <param name="ReadAt">When it was last read well.</param>
/// <param name="Until">Up to when it is known.</param>
/// <param name="Unread">Entries OpenVP couldn't read. The room isn't called free then.</param>
/// <param name="Error">Why it couldn't be read the last time. Never the address.</param>
public sealed record CalendarState(string? Source, IReadOnlyList<Meeting> Meetings, DateTimeOffset? ReadAt, DateTimeOffset? Until, int Unread, string? Error);

public sealed record FreeRoom(int Slot, string Room);
public sealed record MeetingAhead(DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<FreeRoom> Free);

/// <summary>A room with a problem and the meetings that begin there soon.</summary>
/// <param name="Broken">What is wrong, in sentences.</param>
/// <param name="Meanwhile">The workarounds of its known issues.</param>
/// <param name="Next">What somebody should do about it, or null.</param>
public sealed record HeadsUp(int Slot, string Room, IReadOnlyList<MeetingAhead> Meetings, IReadOnlyList<string> Broken, IReadOnlyList<string> Meanwhile, string? Next);

/// <summary>
/// Heads-up before a meeting (docs/meetings.md): reads from each room's calendar when it is taken, and when a room is red shortly before a meeting, tells the room's people what is
/// wrong, what to do meanwhile, and which other rooms are free and OK. Of a calendar it keeps start and end only. It never touches a room or a calendar. Create it after the room status and dispose it before.
/// </summary>
public sealed class MeetingService : IDisposable
{
    public const string FromAddress = "address", FromFile = "file";
    public const int MaxFree = 5, MaxMails = 50;
    /// <summary>How far ahead a calendar is read, how often an address is asked, and how old what was read may be to call a room free or to send a heads-up.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromDays(60), Every = TimeSpan.FromMinutes(15), FreshAddress = TimeSpan.FromHours(2), FreshFile = TimeSpan.FromHours(24), Stale = TimeSpan.FromHours(24);
    private const string PrivateSetting = "OpenVP:CalendarPrivateAddresses=false";

    private sealed class Calendar
    {
        public CalendarState State = new(null, [], null, null, 0, null);
        /// <summary>Only in memory, and only while writing to organizers is on.</summary>
        public IReadOnlyDictionary<DateTimeOffset, string> Organizers = new Dictionary<DateTimeOffset, string>();
        public DateTimeOffset Next;
        /// <summary>One look at the address at a time. What a stranger's server sends keeps nothing else waiting.</summary>
        public readonly SemaphoreSlim Reading = new(1, 1);
    }
    private sealed class FileShape { public List<Meeting?>? Meetings { get; set; } public DateTimeOffset ReadAt { get; set; } public DateTimeOffset Until { get; set; } public int Unread { get; set; } }
    private sealed record Told(int Slot, DateTimeOffset Start);
    private sealed class ToldShape { public List<Told?>? Told { get; set; } }

    private readonly Processor _processor;
    private readonly SecretStore _secrets;
    private readonly RoomStatusService _status;
    private readonly Func<RoomStatusRow, string?>? _next;
    private readonly AlertEngine? _alerts;
    private readonly Func<AlertConfig>? _config;
    private readonly IAlertDispatcher? _mail;
    private readonly TimeZoneInfo _zone;
    private readonly Func<DateTimeOffset> _clock;
    private readonly HttpClient _http;
    private readonly RoomHelpLimits _mails;
    private readonly object _gate = new();
    private int _ticking;
    private readonly CancellationTokenSource _stop = new();
    private readonly Calendar[] _rooms;
    private readonly Timer? _timer;
    private MeetingSettings _settings = new();
    private List<Told> _told = new();
    private volatile bool _disposed;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(20);
    /// <summary>For the activity feed: the action, a sentence and the slot.</summary>
    public event Action<string, string, int>? Noted;

    /// <param name="next">What to do about a room that isn't OK.</param>
    /// <param name="mail">Sends to organizers. The history of the alerts never sees that.</param>
    /// <param name="allowPrivate">Calendars may be on this computer or a private network.</param>
    /// <param name="autoStart">False for tests: nothing happens until <see cref="TickAsync"/>.</param>
    public MeetingService(Processor processor, SecretStore secrets, RoomStatusService status, Func<RoomStatusRow, string?>? next = null, AlertEngine? alerts = null, Func<AlertConfig>? config = null, IAlertDispatcher? mail = null,
        bool allowPrivate = false, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null, bool autoStart = true)
    {
        _processor = processor; _secrets = secrets; _status = status; _next = next; _alerts = alerts; _config = config; _mail = mail; _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _mails = new RoomHelpLimits(_clock);
        // As for tickets: not redirected, no cookies. And only to addresses that are allowed, looked at when it connects, so without a proxy.
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, AutomaticDecompression = DecompressionMethods.All, ConnectTimeout = TimeSpan.FromSeconds(10),
            ConnectCallback = (c, ct) => OutgoingGuard.ConnectAsync(c, allowPrivate, ct, PrivateSetting)
        }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenVP/0.1");
        _http.DefaultRequestHeaders.Accept.ParseAdd("text/calendar, */*;q=0.5");
        _rooms = processor.Slots.Select(_ => new Calendar()).ToArray();
        if (autoStart) _timer = new Timer(_ => _ = TickAsync(), null, System.Threading.Timeout.InfiniteTimeSpan, System.Threading.Timeout.InfiniteTimeSpan);
        Reload();
    }

    private string SettingsPath => Path.Combine(_processor.DataDirectory, "calendars.json");
    private string Folder => Path.Combine(_processor.DataDirectory, "history", "meetings");
    private string FileOf(int slot) => Path.Combine(Folder, $"slot{slot:00}.json");
    private string ToldPath => Path.Combine(Folder, "told.json");
    private static string SecretOf(int slot) => $"calendar.slot{slot:00}";
    private Calendar Of(int slot) => _processor.IsValidSlot(slot) ? _rooms[slot - 1] : throw new ArgumentException($"There's no slot {slot}.");

    // ------------------------------------------------------------------ reading

    public MeetingSettings Settings { get { lock (_gate) return _settings; } }
    public MeetingRoom Room(int slot) { lock (_gate) return _settings.Rooms.GetValueOrDefault(slot) ?? new(); }
    public CalendarState State(int slot) { lock (_gate) return Of(slot).State; }
    /// <summary>Only the host of the calendar's address: the rest is as good as a password.</summary>
    public string? Host(int slot) => _secrets.Get(SecretOf(slot)) is { } a && Uri.TryCreate(a, UriKind.Absolute, out var u) ? u.Host : null;

    /// <summary>Whether the calendar says when the room is free at that time: read lately, far enough, and without entries nobody could read.</summary>
    private static bool Knows(CalendarState s, DateTimeOffset now, DateTimeOffset until) =>
        s is { ReadAt: { } read, Until: { } far, Unread: 0 } && until <= far && (now - read).Duration() <= (s.Source == FromFile ? FreshFile : FreshAddress);

    /// <summary>Why the room's calendar says that somebody may be there: a meeting is going on or begins soon. Also by a calendar that couldn't be read lately; null says nothing about a room without one.</summary>
    public string? Taken(int slot, TimeSpan soon)
    {
        var now = _clock();
        Meeting? m;
        lock (_gate) m = Of(slot).State.Meetings.Where(m => m.Start < now + soon && m.End > now).OrderBy(m => m.Start).FirstOrDefault();
        return m == null ? null : m.AllDay ? "The room's calendar has it taken all day." : m.Start <= now ? $"By the room's calendar a meeting goes on until {At(m.End)}." : $"By the room's calendar a meeting begins at {At(m.Start)}.";
    }

    /// <summary>The rooms that are free then by their calendar and OK now by their checks.</summary>
    public IReadOnlyList<FreeRoom> Free(DateTimeOffset start, DateTimeOffset end, int? except = null) => Free(_status.Build(), start, end, except);

    private List<FreeRoom> Free(RoomStatusReport status, DateTimeOffset start, DateTimeOffset end, int? except)
    {
        var now = _clock();
        return status.Rooms.Where(r => r.Slot != except && r.Status == RoomHealth.Green && r.Issues.Count == 0 && State(r.Slot) is var s && Knows(s, now, end) && !s.Meetings.Any(m => m.Start < end && m.End > start))
            .Select(r => new FreeRoom(r.Slot, r.Name)).ToList();
    }

    /// <summary>What there is to tell about a room now, or null: it is red and a meeting begins soon.</summary>
    public HeadsUp? Now(int slot) => Soon(slot) is { Count: > 0 } soon ? Make(_status.Build(), slot, soon) : null;

    /// <summary>Meetings that haven't begun and begin within the set time. A whole day has no beginning anybody waits for.</summary>
    private List<Meeting> Soon(int slot)
    {
        var now = _clock();
        lock (_gate)
        {
            var s = Of(slot).State;
            if (s.Source == null || (s.Source == FromAddress && !((now - s.ReadAt)?.Duration() <= Stale))) return [];
            return s.Meetings.Where(m => !m.AllDay && m.Start > now && m.Start <= now.AddMinutes(_settings.MinutesBefore)).ToList();
        }
    }

    private HeadsUp? Make(RoomStatusReport status, int slot, IReadOnlyList<Meeting> meetings) =>
        status.Rooms.FirstOrDefault(r => r.Slot == slot) is not { Status: RoomHealth.Red } row ? null
            : new HeadsUp(slot, row.Name, meetings.Select(m => new MeetingAhead(m.Start, m.End, Free(status, m.Start, m.End, slot))).ToList(), row.Text.Select(RoomStatusService.Sentence).ToList(),
                row.Issues.Select(i => i.Workaround).Where(w => w.Length > 0).ToList(), _next?.Invoke(row));

    // ------------------------------------------------------------------ the words

    private string At(DateTimeOffset t)
    {
        var local = TimeZoneInfo.ConvertTime(t, _zone);
        return local.ToString(local.Date == TimeZoneInfo.ConvertTime(_clock(), _zone).Date ? "HH:mm" : "ddd d MMM HH:mm", CultureInfo.InvariantCulture);
    }

    public string Title(HeadsUp h) => $"{h.Room} has a problem, and a meeting begins there at {At(h.Meetings[0].Start)}";

    private static string FreeText(IReadOnlyList<FreeRoom> free) => free.Count == 0 ? "No other room is known to be free and OK."
        : $"Free by their calendar, and OK when last checked: {string.Join(", ", free.Take(MaxFree).Select(f => f.Room))}{(free.Count > MaxFree ? $" and {free.Count - MaxFree} more" : "")}.";

    private static IEnumerable<string> Trouble(HeadsUp h) => [$"What is wrong: {string.Join(" ", h.Broken)}", .. h.Meanwhile.Select(w => $"Meanwhile: {w}")];

    public string Text(HeadsUp h) => string.Join("\n", (IEnumerable<string>)[.. Trouble(h), .. h.Next == null ? Array.Empty<string>() : [$"What to do: {h.Next}"], .. h.Meetings.Select(m => $"Meeting {At(m.Start)} to {At(m.End)}. {FreeText(m.Free)}")]);

    private string OrganizerText(HeadsUp h, MeetingAhead m) => string.Join("\n", (IEnumerable<string>)[$"Your meeting at {At(m.Start)} is in {h.Room}, and that room has a problem now.",
        // Why a check couldn't be done may name who had locked the room.
        .. Trouble(h with { Broken = h.Broken.Where(t => !t.StartsWith("It couldn't be checked", StringComparison.Ordinal)).Select(RoomHelpService.Plain).ToList(), Meanwhile = h.Meanwhile.Select(RoomHelpService.Plain).ToList() }), FreeText(m.Free), "OpenVP hasn't booked or moved anything."]);

    // ------------------------------------------------------------------ settings

    /// <summary>For every room. Null leaves something as it is; an empty mail channel takes it away. Throws <see cref="ArgumentException"/>, or <see cref="InvalidOperationException"/> when it can't be saved.</summary>
    public MeetingSettings Save(int? minutesBefore = null, bool? organizers = null, string? mail = null)
    {
        lock (_gate)
        {
            var s = _settings with { MinutesBefore = minutesBefore ?? _settings.MinutesBefore, Organizers = organizers ?? _settings.Organizers, Mail = mail == null ? _settings.Mail : mail.Trim() is { Length: > 0 } m ? m : null };
            if (s.MinutesBefore is < 5 or > 1440) throw new ArgumentException("Tell people 5 to 1440 minutes before a meeting.");
            if (s.Mail != null && _config?.Invoke().Channel(s.Mail) is not { Type: "email" }) throw new ArgumentException("Choose an email channel to write to organizers with.");
            if (s.Organizers && s.Mail == null) throw new ArgumentException("Choose an email channel to write to organizers with.");
            var changed = s.Organizers != _settings.Organizers;
            Keep(s);
            // Addresses are read again when it is turned on, and forgotten at once when it is turned off.
            if (changed) foreach (var r in _rooms) { r.Next = default; r.Organizers = new Dictionary<DateTimeOffset, string>(); }
        }
        Arm();
        return Settings;
    }

    /// <summary>For one room. A new address takes the place of the old one or of a file; an empty one takes the calendar away.</summary>
    public void SaveRoom(int slot, bool? enabled = null, string[]? channels = null, string? address = null)
    {
        address = address?.Trim();
        if (!string.IsNullOrEmpty(address))
        {
            if (address.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) address = "https://" + address[9..];
            if (address.Length > 2000 || !Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0) throw new ArgumentException("The address must start with https:// or http://.");
            if (u.UserInfo.Length > 0) throw new ArgumentException("Leave a user name and a password out of the address.");
        }
        lock (_gate)
        {
            var c = Of(slot);
            var was = _settings.Rooms.GetValueOrDefault(slot) ?? new();
            var list = channels?.Where(x => x != null).Distinct().ToArray() ?? was.Channels;
            if (channels != null) foreach (var id in list) if (_config?.Invoke().Channel(id) == null) throw new ArgumentException("One of the channels doesn't exist.");
            var now = was with { Enabled = enabled ?? was.Enabled, Channels = list };
            Keep(_settings with { Rooms = new(_settings.Rooms) { [slot] = now } });
            if (address != null) Replace(slot, c, address);
        }
        Arm();
    }

    private void Replace(int slot, Calendar c, string address)
    {
        try
        {
            _secrets.Set(SecretOf(slot), address.Length == 0 ? null : address);
            File.Delete(FileOf(slot));
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("The calendar's address couldn't be saved.", e); }
        c.State = new(address.Length == 0 ? null : FromAddress, [], null, null, 0, null);
        c.Organizers = new Dictionary<DateTimeOffset, string>(); c.Next = default;
    }

    /// <summary>Takes a calendar file. Only the times are kept, for <see cref="Ahead"/>; the file itself isn't. Throws <see cref="ArgumentException"/>, or <see cref="InvalidOperationException"/> when it can't be saved.</summary>
    public CalendarState Import(int slot, byte[] file)
    {
        var c = Of(slot);
        if (file.Length > CalendarReader.MaxBytes) throw new ArgumentException(TooBig);
        var now = _clock();
        var read = Parse(file, now, false);
        lock (_gate)
        {
            try
            {
                IntegrationFiles.Save(FileOf(slot), new FileShape { Meetings = [.. read.Meetings], ReadAt = now, Until = read.Until, Unread = read.Unread }, ownerOnly: true);
                _secrets.Set(SecretOf(slot), null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("The meeting times couldn't be saved.", e); }
            c.State = new(FromFile, read.Meetings, now, read.Until, read.Unread, null);
            c.Organizers = new Dictionary<DateTimeOffset, string>();
        }
        Arm();
        return State(slot);
    }

    /// <summary>Forgets the room's calendar, its address and its settings. False when there was nothing.</summary>
    public bool Remove(int slot)
    {
        lock (_gate)
        {
            var c = Of(slot);
            if (c.State.Source == null && !_settings.Rooms.ContainsKey(slot)) return false;
            var rooms = new Dictionary<int, MeetingRoom>(_settings.Rooms); rooms.Remove(slot);
            Keep(_settings with { Rooms = rooms });
            Replace(slot, c, "");
        }
        Arm();
        return true;
    }

    private void Keep(MeetingSettings s)
    {
        try { IntegrationFiles.Save(SettingsPath, s); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException("The calendar settings couldn't be saved.", e); }
        _settings = s;
    }

    /// <summary>Reads everything from disk again, after an import.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            var s = IntegrationFiles.Load<MeetingSettings>(SettingsPath);
            _settings = s with
            {
                MinutesBefore = Math.Clamp(s.MinutesBefore, 5, 1440), Organizers = s.Organizers && s.Mail != null,
                Rooms = (s.Rooms ?? []).Where(r => _processor.IsValidSlot(r.Key) && r.Value != null).ToDictionary(r => r.Key, r => r.Value with { Channels = (r.Value.Channels ?? []).Where(x => x != null).ToArray() })
            };
            _told = (IntegrationFiles.Load<ToldShape>(ToldPath).Told ?? []).OfType<Told>().TakeLast(1000).ToList();
            for (var n = 1; n <= _rooms.Length; n++)
            {
                var c = _rooms[n - 1];
                c.Organizers = new Dictionary<DateTimeOffset, string>(); c.Next = default;
                if (_secrets.Has(SecretOf(n))) { c.State = new(FromAddress, [], null, null, 0, null); continue; }
                c.State = new(null, [], null, null, 0, null);
                if (!File.Exists(FileOf(n))) continue;
                try
                {
                    if (new FileInfo(FileOf(n)).Length > 8 * 1024 * 1024 || JsonSerializer.Deserialize<FileShape>(File.ReadAllText(FileOf(n)), IntegrationFiles.Json) is not { Meetings: { } all } f) throw new JsonException();
                    c.State = new(FromFile, all.OfType<Meeting>().Where(m => m.End > m.Start).OrderBy(m => m.Start).Take(CalendarReader.MaxMeetings).ToList(), f.ReadAt, f.Until, Math.Max(0, f.Unread), null);
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { c.State = new(FromFile, [], null, null, 0, "The saved meeting times couldn't be read. Upload the calendar again."); }
            }
        }
        Arm();
    }

    /// <summary>Without a calendar nothing runs.</summary>
    private void Arm()
    {
        if (_disposed || _timer == null) return;
        bool any; lock (_gate) any = _rooms.Any(r => r.State.Source != null);
        try { _timer.Change(any ? TimeSpan.FromSeconds(5) : System.Threading.Timeout.InfiniteTimeSpan, any ? TimeSpan.FromSeconds(30) : System.Threading.Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    // ------------------------------------------------------------------ the calendars' addresses

    private const string TooBig = "This calendar is bigger than 5 MB. Publish a shorter span of time.";

    // At most CalendarReader.MaxTime, and no longer than OpenVP runs. Call it without a lock.
    private CalendarContent Parse(byte[] file, DateTimeOffset now, bool organizers) => CalendarReader.Read(Encoding.UTF8.GetString(file), now.AddDays(-1), now + Ahead, _zone, organizers, _stop.Token);

    /// <summary>Reads the calendar at the room's address now. For one that has none, nothing happens.</summary>
    public async Task<CalendarState> RefreshAsync(int slot)
    {
        _ = Of(slot);
        await FetchAsync(slot, wait: true);
        return State(slot);
    }

    private async Task FetchAsync(int slot, bool wait)
    {
        var c = Of(slot);
        if (wait) await c.Reading.WaitAsync(_stop.Token);
        else if (!c.Reading.Wait(0)) return; // it is being read just now
        try { await FetchAsync(slot, c); } finally { c.Reading.Release(); }
    }

    private async Task FetchAsync(int slot, Calendar c)
    {
        if (_secrets.Get(SecretOf(slot)) is not { } address) return;
        bool organizers; lock (_gate) { organizers = _settings.Organizers; c.Next = _clock() + Every; }
        CalendarContent? read = null; string? error = null;
        try { read = Parse(await GetAsync(address), _clock(), organizers); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
        // Only sentences of our own: a message from below could hold the address.
        catch (Exception e)
        {
            error = Cause<AddressRefusedException>(e) is { } no ? $"OpenVP won't read a calendar there: {no.Message}" : e switch
            {
                ArgumentException => e.Message,
                OperationCanceledException => $"The calendar's server didn't answer within {Timeout.TotalSeconds:0} seconds.",
                _ => "The calendar's server couldn't be reached."
            };
        }
        lock (_gate)
        {
            if (_secrets.Get(SecretOf(slot)) != address) return; // changed meanwhile
            c.State = read == null ? c.State with { Error = error } : new(FromAddress, read.Meetings, _clock(), read.Until, read.Unread, null);
            if (read != null) c.Organizers = _settings.Organizers ? read.Organizers : new Dictionary<DateTimeOffset, string>();
        }
    }

    private static T? Cause<T>(Exception? e) where T : Exception { for (; e != null; e = e.InnerException) if (e is T t) return t; return null; }

    private async Task<byte[]> GetAsync(string address)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        stop.CancelAfter(Timeout); // the whole of it, not only the beginning
        using var r = await _http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, stop.Token);
        if ((int)r.StatusCode is >= 300 and < 400) throw new ArgumentException("The calendar's address leads to another one, and OpenVP doesn't follow that. Enter the address it ends at.");
        if (!r.IsSuccessStatusCode) throw new ArgumentException($"The calendar's server answered {(int)r.StatusCode}{((int)r.StatusCode is 401 or 403 or 404 or 410 ? ". The address may have been taken back" : "")}.");
        if (r.Content.Headers.ContentLength > CalendarReader.MaxBytes) throw new ArgumentException(TooBig);
        await using var body = await r.Content.ReadAsStreamAsync(stop.Token);
        using var all = new MemoryStream();
        var part = new byte[64 * 1024];
        for (int n; (n = await body.ReadAsync(part, stop.Token)) > 0;)
        {
            all.Write(part, 0, n);
            if (all.Length > CalendarReader.MaxBytes) throw new ArgumentException(TooBig);
        }
        return all.ToArray();
    }

    // ------------------------------------------------------------------ telling people

    /// <summary>Reads the calendars that are due and tells about rooms that aren't ready. One at a time; a second call while one is going on does nothing.</summary>
    public async Task TickAsync()
    {
        if (_disposed || Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            for (var n = 1; n <= _rooms.Length && !_stop.IsCancellationRequested; n++)
            {
                bool due; var now = _clock();
                lock (_gate) due = _rooms[n - 1] is { State.Source: FromAddress, Next: var next } && (now >= next || next - now > Every); // the clock may have been put back
                if (due) await FetchAsync(n, wait: false);
            }
            for (var n = 1; n <= _rooms.Length && !_stop.IsCancellationRequested; n++)
                try { await LookAsync(n); }
                catch (Exception e) when (e is not OperationCanceledException) { _processor.Slot(n).Log("Warning", $"The heads-up before a meeting couldn't be sent: {e.Message}"); }
        }
        catch (OperationCanceledException) { }
        finally { Volatile.Write(ref _ticking, 0); }
    }

    private async Task LookAsync(int slot)
    {
        if (_alerts == null || Room(slot) is not { Enabled: true } room) return;
        var soon = Soon(slot);
        lock (_gate) soon = soon.Where(m => !_told.Contains(new(slot, m.Start))).ToList();
        if (soon.Count == 0 || Make(_status.Build(), slot, soon) is not { } h) return;
        IReadOnlyDictionary<DateTimeOffset, string> organizers; MeetingSettings s;
        lock (_gate)
        {
            (organizers, s) = (_rooms[slot - 1].Organizers, _settings);
            // First, so that nothing that goes wrong later makes it a message every half minute.
            _told = [.. _told.Where(t => t.Start > _clock().AddDays(-1)), .. soon.Select(m => new Told(slot, m.Start))];
            try { IntegrationFiles.Save(ToldPath, new ToldShape { Told = [.. _told] }); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _processor.Slot(slot).Log("Warning", $"That people were told about a meeting couldn't be saved: {e.Message}"); }
        }
        if (s.Organizers && s.Mail is { } mail && _mail != null && _config?.Invoke().Channel(mail) is { Type: "email", Enabled: true } ch)
            foreach (var m in h.Meetings) if (organizers.GetValueOrDefault(m.Start) is { } to) Write(ch, to, h, m);
        if (room.Channels.Length == 0) return;
        string said;
        try
        {
            var (title, text) = (Title(h), Text(h));
            // The history and the desktop notifications reach accounts that may only see some rooms, so those don't say which.
            var view = await _alerts.SendReportAsync("A room with a problem has a meeting soon", "Room health, Meetings, says which room, and which others are free.", null, [], room.Channels,
                change: (c, n) => c.Type == "desktop" ? n : n with { Title = title, Text = text, ConsoleUrl = string.IsNullOrEmpty(n.ConsoleUrl) ? null : n.ConsoleUrl.TrimEnd('/') + "/health.html#meetings" });
            var bad = view.Deliveries.Count(d => d.Status == "failed");
            said = $"({view.Deliveries.Count - bad} of {view.Deliveries.Count} {(view.Deliveries.Count == 1 ? "channel" : "channels")} ok)";
        }
        catch (InvalidOperationException) { said = "(it has no channel that is turned on, so nobody got it)"; }
        Noted?.Invoke("meeting.headsup", $"Heads-up: {Title(h)} {said}", slot);
    }

    /// <summary>One mail to an organizer. The address goes nowhere else: not into the feed, the log or the alert history.</summary>
    private void Write(AlertChannel ch, string to, HeadsUp h, MeetingAhead m)
    {
        if (_mails.Take("mail", new(MaxMails, TimeSpan.FromDays(1))) != null) { Noted?.Invoke("meeting.organizer", $"An organizer of a meeting in slot {h.Slot} wasn't written to: {MaxMails} a day is the limit", h.Slot); return; }
        var id = Guid.NewGuid().ToString("N")[..12];
        var note = new Notification("report", id, "meeting:" + id, "report", AlertSeverity.Info, $"{h.Room} has a problem before your meeting at {At(m.Start)}", OrganizerText(h, m), null, null, null, _clock(), 1, [], "OpenVP");
        _mail!.Enqueue(ch with { To = to }, note, true, o => Noted?.Invoke("meeting.organizer", $"{(o.Ok ? "Wrote" : "Couldn't write")} to the organizer of the meeting at {At(m.Start)} in slot {h.Slot}", h.Slot));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel(); _timer?.Dispose(); _http.Dispose();
    }
}
