using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.Reports;

namespace OpenVP.Core.Tickets;

/// <summary>
/// Opens a ticket when a room keeps failing its checks, updates it while it goes on and resolves it when the checks pass again (docs/tickets.md). One is open per slot
/// at most. It goes out as an alert, so through the alert channels, and as a signed request to a ticket system, which is tried again until it arrives, also after a
/// restart. It only looks at results: it never runs a check or touches a room. Create it after the room checks and dispose it before them.
/// </summary>
public sealed class TicketService : IDisposable
{
    public const int MaxTickets = 500, MaxRuns = 20, MaxCause = 2000, MaxTries = 30, MaxHeaders = 10;
    private const int MaxAnswer = 64 * 1024;
    private const string AddressSecret = "tickets.url", SigningSecret = "tickets.secret";
    private static readonly TimeSpan[] Pauses = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1)];
    private static readonly Regex HeaderName = new(@"^[A-Za-z0-9-]{1,60}\z", RegexOptions.CultureInvariant);

    private sealed class TicketFile { public List<Ticket> Tickets { get; set; } = new(); }

    private readonly Processor _processor;
    private readonly RoomCheckService _checks;
    private readonly SecretStore _secrets;
    private readonly Func<int, TicketFacts> _describe;
    private readonly AlertEngine? _alerts;
    private readonly FlightRecorder? _flight;
    private readonly Func<string?> _console;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;
    private readonly HttpClient _http;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _sending = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Timer? _timer;
    private List<Ticket> _tickets = new();
    private TicketSettings _settings = new();
    private long _delivery;
    private volatile bool _disposed;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(15);
    /// <summary>What was wrong with the saved tickets, or null.</summary>
    public string? Problem { get; private set; }
    /// <summary>For the activity feed: the action, a sentence and the slot.</summary>
    public event Action<string, string, int>? Happened;
    /// <summary>A ticket was resolved because its checks passed again.</summary>
    public event Action<Ticket>? Settled;

    /// <param name="describe">The room in plain words, right after a check failed.</param>
    /// <param name="console">The address people open the console at, without a slash at the end, or null.</param>
    /// <param name="autoStart">False for tests: nothing is sent until <see cref="SendDueAsync"/>.</param>
    public TicketService(Processor processor, RoomCheckService checks, SecretStore secrets, Func<int, TicketFacts> describe, AlertEngine? alerts = null, FlightRecorder? flight = null, Func<string?>? console = null,
        TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null, bool autoStart = true)
    {
        _processor = processor; _checks = checks; _secrets = secrets; _describe = describe; _alerts = alerts; _flight = flight; _console = console ?? (() => null);
        _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        // Not redirected: the headers may hold a login that isn't meant for another address. A ticket system may well be on the own network, but an address that hands out a
        // cloud computer's keys never is one. That is looked at when it connects, so without a proxy.
        _http = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10), MaxResponseHeadersLength = 64,
            ConnectCallback = (c, ct) => OutgoingGuard.ConnectAsync(c, true, ct)
        }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("OpenVP/0.1");
        if (autoStart) _timer = new Timer(_ => _ = TickAsync(), null, System.Threading.Timeout.InfiniteTimeSpan, System.Threading.Timeout.InfiniteTimeSpan);
        Reload();
        _checks.Finished += OnFinished;
        _checks.Store.Changed += OnCheckChanged;
    }

    private string SettingsPath => Path.Combine(_processor.DataDirectory, "tickets.json");
    private string TicketsPath => Path.Combine(_processor.DataDirectory, "history", "tickets", "tickets.json");

    // ------------------------------------------------------------------ settings

    public TicketSettings Settings { get { lock (_gate) return _settings; } }
    /// <summary>The ticket system's address. It may hold a key, so it is never shown in full.</summary>
    public string? Address => _secrets.Get(AddressSecret);
    /// <summary>What the signing secret and the headers' values are tied to: they go nowhere else.</summary>
    private string Place => SecretStore.PlaceOf(Address);
    /// <summary>A signing secret is saved for the address of now.</summary>
    public bool HasSecret => _secrets.GetFor(SigningSecret, Place) != null;
    /// <summary>The headers whose value was entered for another address, or isn't here, so it has to be entered again.</summary>
    public IReadOnlyList<string> MissingHeaders { get { var place = Place; return Settings.Headers.Where(h => _secrets.GetFor(HeaderSecret(h), place) == null).ToList(); } }
    /// <summary>The signing secret was entered for another address.</summary>
    public bool SecretElsewhere => _secrets.IsForElsewhere(SigningSecret, Place);

    /// <summary>Checks and saves the settings. Throws <see cref="ArgumentException"/>, or <see cref="InvalidOperationException"/> when they can't be saved.</summary>
    public TicketSettings Save(TicketSettingsChange c)
    {
        var address = c.Address?.Trim();
        if (!string.IsNullOrEmpty(address))
        {
            if (address.Length > 2000 || !Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0) throw new ArgumentException("The address must start with http:// or https://.");
            if (u.UserInfo.Length > 0 || u.Fragment.Length > 0) throw new ArgumentException("Leave a user name, a password and # out of the address. Put a login in a header.");
        }
        lock (_gate)
        {
            Tie();
            var headers = _settings.Headers.ToList();
            foreach (var (name, value) in c.Headers ?? [])
            {
                if (!HeaderName.IsMatch(name) || name.StartsWith("X-OpenVP-", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase) || name.ToLowerInvariant() is "host" or "connection" or "transfer-encoding" or "expect" or "upgrade")
                    throw new ArgumentException($"“{TicketBody.Cut(name, 60)}” can't be used as a header.");
                if (value != null && (value.Length > 4000 || value.Any(ch => ch is < ' ' or > '~'))) throw new ArgumentException($"The value of the header {name} can only have ordinary characters on one line.");
                headers.RemoveAll(h => h.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(value)) headers.Add(name);
            }
            if (headers.Count > MaxHeaders) throw new ArgumentException($"At most {MaxHeaders} headers.");
            var requests = new Dictionary<string, TicketRequest?>(_settings.Requests.Select(r => KeyValuePair.Create(r.Key, (TicketRequest?)r.Value)));
            foreach (var (evt, r) in c.Requests ?? []) requests[evt] = r;
            var next = Valid(new TicketSettings
            {
                Enabled = c.Enabled ?? _settings.Enabled, AfterFailures = c.AfterFailures ?? _settings.AfterFailures, Slots = c.Slots ?? _settings.Slots, UpdateMinutes = c.UpdateMinutes ?? _settings.UpdateMinutes,
                IdField = c.IdField ?? _settings.IdField, Headers = headers.ToArray(), Requests = requests.Where(r => r.Value != null).ToDictionary(r => r.Key, r => r.Value!)
            });
            foreach (var n in next.Slots) if (!_processor.IsValidSlot(n)) throw new ArgumentException($"There's no slot {n}.");
            try
            {
                IntegrationFiles.Save(SettingsPath, next);
                if (address != null) _secrets.Set(AddressSecret, address);
                var place = Place;
                if (c.Secret != null) _secrets.SetFor(SigningSecret, c.Secret, place);
                foreach (var (name, value) in c.Headers ?? []) _secrets.SetFor(HeaderSecret(name), string.IsNullOrWhiteSpace(value) ? null : value.Trim(), place);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The ticket settings couldn't be saved: {e.Message}", e); }
            _settings = next;
            // What was wrong may be right now.
            _tickets = _tickets.Select(t => t.Delivery.GaveUp || t.Delivery.NextTry != null ? t with { Delivery = Again(t.Delivery) } : t).ToList();
        }
        ShowAlerts();
        Wake();
        return Settings;
    }

    // Secrets from before their place was kept belong to the address they have been going to.
    private void Tie()
    {
        var place = Place;
        _secrets.GetFor(SigningSecret, place);
        foreach (var h in _settings.Headers) _secrets.GetFor(HeaderSecret(h), place);
    }

    private static string HeaderSecret(string name) => "tickets.header." + name.ToLowerInvariant();
    private static TicketDelivery Again(TicketDelivery d) => d with { GaveUp = false, Tries = 0, NextTry = null };

    private static TicketSettings Valid(TicketSettings s)
    {
        if (s.AfterFailures is < 1 or > 20) throw new ArgumentException("Open a ticket after 1 to 20 failures.");
        if (s.UpdateMinutes is < 0 or > 10080) throw new ArgumentException("The time between updates is 0 to 10080 minutes.");
        var field = (s.IdField ?? "").Trim();
        if (field.Length > 100 || !Regex.IsMatch(field, @"^[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)*\z", RegexOptions.CultureInvariant)) throw new ArgumentException("Write where the answer has the ticket's number like id or result.number.");
        foreach (var evt in (s.Requests ?? []).Keys) if (!TicketRequest.Events.Contains(evt)) throw new ArgumentException("The requests are open, update and resolve.");
        return s with
        {
            IdField = field, Slots = (s.Slots ?? []).Distinct().Order().ToArray(), Headers = (s.Headers ?? []).Where(h => h != null && HeaderName.IsMatch(h)).Take(MaxHeaders).ToArray(),
            Requests = (s.Requests ?? []).Where(r => r.Value != null).ToDictionary(r => r.Key, r => TicketBody.Valid(r.Key, r.Value))
        };
    }

    /// <summary>Reads everything from disk again, after an import.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            try { _settings = Valid(IntegrationFiles.Load<TicketSettings>(SettingsPath)); } catch (ArgumentException) { _settings = new(); }
            Tie();
            Problem = null;
            try
            {
                _tickets = !File.Exists(TicketsPath) ? new()
                    : Trim((JsonSerializer.Deserialize<TicketFile>(File.ReadAllText(TicketsPath), IntegrationFiles.Json)?.Tickets ?? new()).Where(t => t is { Id.Length: 12 } && ReportStore.IsId(t.Id) && _processor.IsValidSlot(t.Slot))
                        .DistinctBy(t => t.Id).Select(Whole).ToList());
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                try { File.Copy(TicketsPath, TicketsPath + ".bad", true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                Problem = "The saved tickets couldn't be read, so the list starts again. The old file is kept as tickets.json.bad. A room that still fails gets a new ticket.";
                _tickets = new();
            }
        }
        ShowAlerts();
        Wake();
    }

    /// <summary>An edited file may say null where something belongs.</summary>
    private static Ticket Whole(Ticket t) => t with
    {
        Room = string.IsNullOrWhiteSpace(t.Room) ? $"Slot {t.Slot}" : t.Room, Reason = t.Reason ?? "", Status = t.Status == Ticket.Resolved ? Ticket.Resolved : Ticket.Open, Checks = t.Checks?.Where(c => c is { Id: not null, Kind: not null, Name: not null }).ToList() ?? [],
        Runs = t.Runs?.Where(r => r is { Check: not null } && ReportStore.IsId(r.Id)).ToList() ?? [], Problems = t.Problems?.Where(p => p != null).ToList() ?? [], Delivery = t.Delivery ?? new(), Cause = t.Cause?.Text == null ? null : t.Cause
    };

    // ------------------------------------------------------------------ reading

    /// <summary>Open tickets first, then the newest.</summary>
    public IReadOnlyList<Ticket> List(string? status = null)
    {
        lock (_gate) return _tickets.Where(t => status == null || t.Status == status).OrderByDescending(t => t.IsOpen).ThenByDescending(t => t.Opened).ToList();
    }

    public Ticket? Get(int slot, string? id) { lock (_gate) return _tickets.Find(t => t.Id == id && t.Slot == slot); }

    /// <summary>What still has to be sent to the ticket system: open, update, resolve, or null.</summary>
    public string? Waiting(Ticket t) => Address == null ? null : Next(t);

    private static string? Next(Ticket t) => !t.Delivery.Created ? t.IsOpen ? TicketRequest.OpenEvent : null
        : !t.IsOpen ? t.Delivery.Closed ? null : TicketRequest.ResolveEvent : t.Delivery.Changes > t.Delivery.Sent ? TicketRequest.UpdateEvent : null;

    // ------------------------------------------------------------------ from the room checks

    private void OnFinished(RoomCheckRun run)
    {
        if (_disposed || !Settings.Enabled) return;
        try
        {
            if (run.Status == RoomHealth.Red) Failed(run); else Look(run.Slot);
        }
        catch (Exception e) { _processor.Slot(run.Slot).Log("Warning", $"The room's ticket couldn't be looked after: {e.Message}"); }
        Wake();
    }

    private void OnCheckChanged(int slot, string id, RoomCheck? check)
    {
        if (_disposed || !Settings.Enabled) return;
        Look(slot);
        Wake();
    }

    /// <summary>The checks that are switched on and failed the last time they could be done.</summary>
    private List<RoomCheckHealth> Red(int slot) => _checks.Health(slot).Checks.Where(c => c.Enabled && c.LastTested is { Status: RoomHealth.Red }).ToList();

    private void Failed(RoomCheckRun run)
    {
        // An assistant that works on a check makes it fail many times; that says nothing about the room.
        if (run.Trigger == RoomCheckRequest.Mcp || !Red(run.Slot).Any(c => c.Kind == run.Kind && c.CheckId == run.CheckId)) return;
        var (count, first) = InARow(run);
        var s = Settings;
        bool open;
        lock (_gate) open = _tickets.Any(t => t.Slot == run.Slot && t.IsOpen);
        if (!open && (count < s.AfterFailures || (s.Slots.Length > 0 && !s.Slots.Contains(run.Slot)))) return;

        TicketFacts f;
        try { f = _describe(run.Slot); }
        catch (Exception) { f = new($"Slot {run.Slot}", "A room check failed."); }
        var capture = open ? null : Capture(run.Slot);
        var check = new TicketCheck(run.Kind, run.CheckId, TicketBody.Cut(Clean(run.Name, 120), 120));
        Ticket? now;
        lock (_gate)
        {
            var at = _tickets.FindIndex(t => t.Slot == run.Slot && t.IsOpen);
            var was = at >= 0 ? _tickets[at] : new Ticket { Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), Slot = run.Slot, Opened = _clock(), FirstFailed = first, Failures = count - 1, Capture = capture };
            if (was.Runs.Any(r => r.Id == run.Id)) return;
            now = was with
            {
                Room = TicketBody.Cut(Clean(f.Room, 100), 100), Reason = Clean(f.Reason, 1000), NextStep = f.NextStep == null ? null : Clean(f.NextStep, 1000), PlaybookId = f.PlaybookId, PlaybookTitle = f.PlaybookTitle, About = f.About ?? was.About,
                Problems = f.Problems?.Take(10).ToList() ?? [], Program = run.Program, Updated = _clock(), LastFailed = run.Finished, Failures = was.Failures + 1,
                Checks = [.. was.Checks.Where(c => (c.Kind, c.Id) != (check.Kind, check.Id)).TakeLast(20), check], Runs = [.. was.Runs.TakeLast(MaxRuns - 1), new TicketRun(run.Id, check.Name, run.Finished)],
                Delivery = Again(was.Delivery) with { Changes = was.Delivery.Changes + 1 }
            };
            if (at >= 0) _tickets[at] = now; else _tickets = Trim([.. _tickets, now]);
            Keep();
        }
        if (now.Runs.Count == 1) Tell("ticket.open", $"Opened a ticket for {now.Room} ({now.Id}): the room failed its check {(count == 1 ? "once" : $"{count} times in a row")}", now.Slot);
        Raise(now);
    }

    /// <summary>How often this check failed in a row, up to this run, and since when. Runs that couldn't be done, and an assistant's failures, don't count either way.</summary>
    private (int Count, DateTimeOffset First) InARow(RoomCheckRun run)
    {
        var (n, first) = (0, run.Finished);
        foreach (var r in _checks.History.Query(run.Slot, 200, run.CheckId).Where(r => r.Kind == run.Kind))
        {
            if (r.Status == RoomHealth.Green) break;
            if (r.Status != RoomHealth.Red || r.Trigger == RoomCheckRequest.Mcp) continue;
            n++; first = r.Finished;
        }
        return (Math.Max(n, 1), first);
    }

    /// <summary>The captures that the slot's open ticket points to.</summary>
    public IReadOnlySet<string> CapturesInUse(int slot) { lock (_gate) return _tickets.Where(t => t.Slot == slot && t.IsOpen && t.Capture != null).Select(t => t.Capture!).ToHashSet(); }

    private string? Capture(int slot)
    {
        try { return _flight?.Settings(slot).Enabled == true && _flight.Trigger(slot, "A ticket was opened for the room", Actors.Auto) is { Accepted: true } t ? t.Id : null; }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Resolves the slot's ticket when none of its checks is failing any more.</summary>
    private void Look(int slot)
    {
        lock (_gate) if (!_tickets.Any(t => t.Slot == slot && t.IsOpen)) return;
        if (Red(slot).Count > 0) return;
        var health = _checks.Health(slot).Checks;
        Ticket now;
        bool passed;
        lock (_gate)
        {
            var at = _tickets.FindIndex(t => t.Slot == slot && t.IsOpen);
            if (at < 0) return;
            var was = _tickets[at];
            passed = was.Checks.Count > 0 && was.Checks.All(c => health.Any(h => h.Enabled && h.Kind == c.Kind && h.CheckId == c.Id && h.LastTested is { Status: RoomHealth.Green }));
            var words = passed ? $"The room works again: {string.Join(", ", was.Checks.Select(c => $"“{c.Name}”"))} passed." : "The check that failed was switched off or deleted, or its result is gone, so nobody knows if the room works. OpenVP doesn't follow it any more.";
            now = was with { Status = Ticket.Resolved, ResolvedAt = _clock(), Updated = _clock(), Resolution = words, Delivery = Again(was.Delivery) with { Changes = was.Delivery.Changes + 1 } };
            _tickets[at] = now;
            Keep();
        }
        _alerts?.Resolve(AlertKey(slot), now.Resolution);
        if (passed) try { Settled?.Invoke(now); } catch { /* a listener's trouble isn't the ticket's */ }
        Tell("ticket.resolve", $"Resolved the ticket for {now.Room} ({now.Id}). {now.Resolution}", slot);
    }

    // ------------------------------------------------------------------ notes and sending again

    /// <summary>
    /// Writes down what an assistant thinks is wrong, in place of what it wrote before. Passwords and addresses are taken out. Null when there's no such ticket;
    /// throws <see cref="ArgumentException"/> for an empty or too long text, or a ticket that is over.
    /// </summary>
    public Ticket? SetCause(int slot, string? id, string? text, string by)
    {
        text = new string((text ?? "").Replace("\r\n", "\n").Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim();
        if (text.Length == 0) throw new ArgumentException("Write what the cause probably is.");
        if (text.Length > MaxCause) throw new ArgumentException($"The note can be at most {MaxCause} characters.");
        var t = Change(slot, id, t => !t.IsOpen ? throw new ArgumentException("This ticket is resolved.")
            : t with { Cause = new(Clean(text, MaxCause), by, _clock()), Updated = _clock(), Delivery = Again(t.Delivery) with { Changes = t.Delivery.Changes + 1, Urgent = true } });
        Wake();
        return t;
    }

    /// <summary>Tries again now what couldn't be sent. Null when there's no such ticket.</summary>
    public Ticket? SendAgain(int slot, string? id)
    {
        var t = Change(slot, id, t => t with { Delivery = Again(t.Delivery) with { Urgent = true } });
        Wake();
        return t;
    }

    private Ticket? Change(int slot, string? id, Func<Ticket, Ticket> change)
    {
        lock (_gate)
        {
            var at = _tickets.FindIndex(t => t.Id == id && t.Slot == slot);
            if (at < 0) return null;
            var now = _tickets[at] = change(_tickets[at]);
            Keep();
            return now;
        }
    }

    // ------------------------------------------------------------------ the ticket system

    /// <summary>Sends what is due. One at a time, so a ticket is never opened twice at once.</summary>
    public async Task SendDueAsync()
    {
        try { await _sending.WaitAsync(_stop.Token); } catch (OperationCanceledException) { return; }
        try
        {
            List<string> ids;
            lock (_gate) ids = _tickets.Select(t => t.Id).ToList();
            foreach (var id in ids) if (!await SendAsync(id)) return;
        }
        finally { _sending.Release(); }
    }

    /// <summary>When this is due, or null when nothing is.</summary>
    private DateTimeOffset? Due(Ticket t, string system)
    {
        t = Here(t, system);
        if (Next(t) is not { } evt || t.Delivery.GaveUp) return null;
        var at = t.Delivery.NextTry ?? DateTimeOffset.MinValue;
        if (evt == TicketRequest.UpdateEvent && !t.Delivery.Urgent && t.Delivery.LastSent is { } last && last + TimeSpan.FromMinutes(_settings.UpdateMinutes) is var next && next > at && last <= _clock()) at = next;
        return at;
    }

    /// <summary>The ticket as this ticket system knows it: one that was opened at another address isn't there, and its number would be somebody else's.</summary>
    private static Ticket Here(Ticket t, string system) => t.Delivery.System is { } s && s != system ? t with { ExternalId = null, Delivery = t.Delivery with { Created = false, System = null, LastSent = null } } : t;

    private static string SystemOf(string address) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(new Uri(address).GetLeftPart(UriPartial.Path).TrimEnd('/')))).ToLowerInvariant()[..16];

    /// <summary>False when nothing more can be sent now.</summary>
    private async Task<bool> SendAsync(string id)
    {
        Ticket t; TicketSettings s; string evt;
        if (_disposed || Address is not { } address) return false;
        var system = SystemOf(address);
        lock (_gate)
        {
            s = _settings;
            if (!s.Enabled) return false;
            if (_tickets.Find(x => x.Id == id) is not { } found || !(Due(found, system) <= _clock())) return true;
            t = Here(found, system);
            evt = Next(t)!;
        }
        var (ok, status, error, answer) = await PostAsync(address, s, evt, evt, t);
        if (_stop.IsCancellationRequested && !ok) return false; // not the ticket system's fault; it is tried again after the start
        string? gaveUp = null;
        lock (_gate)
        {
            var at = _tickets.FindIndex(x => x.Id == id);
            if (at < 0) return true;
            var now = Here(_tickets[at], system);
            var d = now.Delivery;
            if (ok)
            {
                d = Again(d) with { Error = null, Sent = Math.Max(d.Sent, t.Delivery.Changes), LastSent = _clock(), Urgent = d.Urgent && d.Changes > t.Delivery.Changes, Closed = evt == TicketRequest.ResolveEvent };
                if (evt == TicketRequest.OpenEvent) (now, d) = (now with { ExternalId = TicketBody.IdIn(answer, s.IdField) }, d with { Created = true, System = system });
            }
            else
            {
                var tries = d.Tries + 1;
                var final = status is >= 300 and < 500 and not (408 or 429) || tries >= MaxTries || error is null;
                d = d with { Tries = tries, Error = error ?? answer, GaveUp = final, NextTry = final ? null : _clock() + Pauses[Math.Min(tries, Pauses.Length) - 1] };
                if (final) gaveUp = $"The ticket for {now.Room} ({now.Id}) didn't reach the ticket system: {d.Error}";
            }
            _tickets[at] = now with { Delivery = d };
            Keep();
        }
        if (gaveUp != null) Tell("ticket.failed", gaveUp, t.Slot);
        return true;
    }

    /// <summary>One try. When it couldn't even be sent, the error is null and the answer says why: trying again wouldn't help.</summary>
    private async Task<(bool Ok, int? Status, string? Error, string? Answer)> PostAsync(string address, TicketSettings s, string request, string evt, Ticket t)
    {
        var place = SecretStore.PlaceOf(address);
        var headers = new Dictionary<string, string> { ["X-OpenVP-Ticket"] = t.Id };
        foreach (var h in s.Headers)
            if (_secrets.GetFor(HeaderSecret(h), place) is { } v) headers[h] = v;
            else return (false, null, null, _secrets.Has(HeaderSecret(h)) ? $"The value of the header {h} was entered for another address. Enter it again." : $"The value of the header {h} isn't saved here. Enter it again.");
        if (_secrets.IsForElsewhere(SigningSecret, place)) return (false, null, null, "The signing secret was entered for another address. Enter it again, or remove it.");
        var how = s.Requests.GetValueOrDefault(request);
        string url;
        try { url = TicketBody.Address(address, how, t); }
        catch (InvalidOperationException e) { return (false, null, null, e.Message); }
        var r = await WebhookHttp.PostAsync(_http, url, TicketBody.Build(how, evt, t, _console(), Environment.MachineName, _clock(), _zone), headers, _secrets.GetFor(SigningSecret, place), "ticket." + evt, Interlocked.Increment(ref _delivery), [], Timeout, _stop.Token,
            new HttpMethod(how?.Method ?? "POST"), MaxAnswer);
        return (r.Ok, r.Status, r.Ok ? null : Why(r), r.Body);
    }

    /// <summary>In words of our own: what the other end wrote, also in its status line, isn't shown. Only the number of a new ticket is taken from an answer.</summary>
    private string Why(HttpDeliveryResult r)
    {
        for (var e = r.Fault; e != null; e = e.InnerException)
            if (e is AddressRefusedException no) return $"OpenVP won't send tickets there: {no.Message}";
            else if (e is System.Net.Sockets.SocketException s) return $"The ticket system couldn't be reached: {s.Message}";
            else if (e is System.Security.Authentication.AuthenticationException) return "The ticket system couldn't be reached: its certificate can't be checked.";
        return r.Fault != null ? "The ticket system couldn't be reached, or its answer couldn't be read." : r.Status is { } code ? $"The ticket system answered {code}." : r.Error ?? "It didn't work.";
    }

    private Ticket Sample() => new()
    {
        Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), Slot = 1, Room = "Test from OpenVP", Reason = "This is a test. Nothing is wrong, and the ticket can be closed.", Opened = _clock(), Updated = _clock(), FirstFailed = _clock(), LastFailed = _clock(), Failures = 1,
        Checks = [new("suite", "000000000000", "Test")], Runs = [new("000000000000", "Test", _clock())], NextStep = "Close this ticket."
    };

    /// <summary>What would be sent for each event, with an invented ticket.</summary>
    public IReadOnlyList<(string Event, string Method, string Path, string Body)> Preview()
    {
        var s = Settings;
        var t = Sample() with { ExternalId = "12345" };
        return TicketRequest.Events.Select(e =>
        {
            var how = s.Requests.GetValueOrDefault(e);
            var x = e == TicketRequest.ResolveEvent ? t with { Status = Ticket.Resolved, Resolution = "The room works again: “Test” passed." } : t;
            if (e == TicketRequest.OpenEvent) x = x with { ExternalId = null };
            return (e, how?.Method ?? "POST", how is { Path.Length: > 0 } ? new Uri(TicketBody.Address("http://x", how, x)).AbsolutePath : "", Encoding.UTF8.GetString(TicketBody.Build(how, e, x, _console(), Environment.MachineName, _clock(), _zone)));
        }).ToList();
    }

    /// <summary>Opens a test ticket in the ticket system, once. It isn't kept here.</summary>
    public async Task<(bool Ok, int? Status, string? Error, string? ExternalId)> TestAsync()
    {
        var address = Address ?? throw new ArgumentException("Save the ticket system's address first.");
        var s = Settings;
        var (ok, status, error, answer) = await PostAsync(address, s, TicketRequest.OpenEvent, "test", Sample());
        return (ok, status, ok ? null : error ?? answer, ok ? TicketBody.IdIn(answer, s.IdField) : null);
    }

    // ------------------------------------------------------------------ the timer: only while something is open or waiting

    private async Task TickAsync()
    {
        try
        {
            if (_disposed || !Settings.Enabled) return;
            foreach (var t in List(Ticket.Open)) Look(t.Slot); // a recording that was deleted, a result that is gone
            await SendDueAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { if (!_disposed) _processor.Slot(1).Log("Warning", $"The tickets couldn't be looked after: {e.Message}"); }
        finally { Arm(null); }
    }

    /// <summary>Something changed: look at once.</summary>
    private void Wake() => Arm(TimeSpan.Zero);

    private void Arm(TimeSpan? soon)
    {
        if (_timer == null || _disposed) return;
        var wait = System.Threading.Timeout.InfiniteTimeSpan;
        var system = Address is { } a ? SystemOf(a) : null;
        lock (_gate)
            if (_settings.Enabled)
            {
                var due = system == null ? null : _tickets.Select(t => Due(t, system)).Where(d => d != null).Min();
                if (due != null || _tickets.Any(t => t.IsOpen))
                    wait = soon ?? TimeSpan.FromSeconds(Math.Clamp(due is { } d ? (d - _clock()).TotalSeconds : 60, 1, 60));
            }
        try { _timer.Change(wait, System.Threading.Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException) { }
    }

    // ------------------------------------------------------------------ alerts, files

    private static string AlertKey(int slot) => $"{AlertKinds.TicketOpen}:{slot}";

    private void Raise(Ticket t)
    {
        if (_alerts == null) return;
        var facts = new List<KeyValuePair<string, string>> { new("Ticket", t.ExternalId == null ? t.Id : $"{t.ExternalId} ({t.Id})") };
        if (t.PlaybookTitle != null) facts.Add(new("Guided fix", t.PlaybookTitle));
        if (t.Runs.Count > 0) facts.Add(new("Evidence", TicketBody.ReportOf(t, t.Runs[^1], _console())));
        if (t.Capture != null) facts.Add(new("Flight recorder capture", t.Capture));
        _alerts.Raise(new AlertCandidate(AlertKinds.TicketOpen, AlertKey(t.Slot), AlertSeverity.Warning, $"{t.Room}: a ticket is open", $"{t.Reason}{(t.NextStep == null ? "" : $"\n{t.NextStep}")}\nFailed {(t.Failures == 1 ? "once" : $"{t.Failures} times")}.", t.Slot, Facts: facts));
    }

    /// <summary>The alert engine forgets what was active when OpenVP stopped.</summary>
    private void ShowAlerts()
    {
        if (_alerts == null) return;
        var on = Settings.Enabled;
        foreach (var t in List(Ticket.Open))
            if (!on) _alerts.Resolve(AlertKey(t.Slot), "Tickets were turned off.");
            else if (!_alerts.IsActive(AlertKey(t.Slot))) Raise(t);
    }

    private static string Clean(string s, int max) => SecretWords.Clean(s, [], max);

    private void Tell(string action, string text, int slot) { try { Happened?.Invoke(action, text, slot); } catch { } }

    /// <summary>The oldest that are over go first; an open one never goes.</summary>
    private static List<Ticket> Trim(List<Ticket> all)
    {
        if (all.Count <= MaxTickets) return all;
        var drop = all.Where(t => !t.IsOpen).OrderBy(t => t.Opened).Take(all.Count - MaxTickets).Select(t => t.Id).ToHashSet();
        return all.Where(t => !drop.Contains(t.Id)).ToList();
    }

    /// <summary>Holding the lock. In memory it counts either way.</summary>
    private void Keep()
    {
        try { IntegrationFiles.Save(TicketsPath, new TicketFile { Tickets = _tickets }, ownerOnly: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _processor.Slot(1).Log("Warning", $"The tickets couldn't be saved: {e.Message}"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _checks.Finished -= OnFinished;
        _checks.Store.Changed -= OnCheckChanged;
        _timer?.Dispose();
        _stop.Cancel();
        if (_sending.Wait(TimeSpan.FromSeconds(3))) _sending.Release(); // what is being sent notes how it ended
        _http.Dispose();
    }

    /// <summary>The room in the words of the room status page, with its next step and playbook.</summary>
    public static Func<int, TicketFacts> FromRoom(RoomStatusService status, NextSteps? next, Func<int, IReadOnlyList<string>>? problems = null) => slot =>
    {
        var row = status.Build(n => n == slot).Rooms.FirstOrDefault();
        var step = row == null ? null : next?.For(row);
        return new(status.NameOf(slot), row is { Text.Count: > 0 } ? string.Join(" ", row.Text.Select(RoomStatusService.Sentence)) : "A room check failed.", step?.Text, step?.Guide?.Id, step?.Guide?.Title, problems?.Invoke(slot),
            step?.Guide?.Facts is { } a ? new(a.Symptoms.FirstOrDefault(), a.DeviceId, a.DeviceKind, a.Maker, a.Model) : null);
    };
}
