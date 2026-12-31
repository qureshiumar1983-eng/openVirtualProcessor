using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using OpenVP.Core.Alerts;
using OpenVP.Core.Integrations;
using OpenVP.Core.Ops;
using OpenVP.Core.RoomHelp;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Care;

/// <summary>Something that has to be done in a room again and again, such as new batteries for the microphones.</summary>
public sealed record CareTask
{
    public const string Days = "day", Weeks = "week", Months = "month";
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Instructions { get; init; } = "";
    /// <summary>Every so many <see cref="Unit"/>s, counted from the day it was last done.</summary>
    public int Every { get; init; } = 1;
    public string Unit { get; init; } = Months;
    /// <summary>The day it is first due. Set anew by a person, it is the next day it is due.</summary>
    public DateOnly Start { get; init; }
    /// <summary>The id of a photo to show with it, or null. Never a path; whoever shows it looks the id up.</summary>
    public string? Photo { get; init; }
    /// <summary>Also on the page behind the room's QR code, where anyone with the code can read it and tick it off.</summary>
    public bool HelpPage { get; init; }
    public bool Enabled { get; init; } = true;
    /// <summary>The starter template it was made from, or null.</summary>
    public string? Template { get; init; }

    public DateOnly After(DateOnly done) => Unit switch { Days => done.AddDays(Every), Weeks => done.AddDays(7 * Every), _ => done.AddMonths(Every) };
}

/// <summary>What to set; null leaves a field as it is. An empty photo takes it away.</summary>
public sealed record CareChange(string? Title = null, string? Instructions = null, int? Every = null, string? Unit = null, DateOnly? Start = null, string? Photo = null, bool? HelpPage = null, bool? Enabled = null, string? Template = null);

/// <summary>One time a task was done.</summary>
/// <param name="Name">Who did it, as they wrote it.</param>
/// <param name="Source"><c>console</c>, <c>help-page</c> (someone with the QR code) or <c>mcp</c>.</param>
/// <param name="Start">The task's <see cref="CareTask.Start"/> then: with another one now, a person has set a new day since.</param>
public sealed record CareDone(string Id, string TaskId, string Title, DateTimeOffset Time, string Name, string? Note, string Source, DateOnly Start);

/// <param name="State"><c>overdue</c>, <c>due</c> (today), <c>later</c> or <c>off</c>.</param>
/// <param name="Days">Days until it is due; negative when it is overdue.</param>
public sealed record CareView(CareTask Task, DateOnly Due, string State, int Days, CareDone? Last);

/// <summary>A starter task for a kind of device in the room model.</summary>
public sealed record CareSuggestion(string Template, string Title, string Instructions, int Every, string Unit, IReadOnlyList<string> Devices);

public static class CareTemplates
{
    private static readonly (string Kind, string Title, string Instructions, int Every, string Unit)[] All =
    [
        (RoomKinds.Microphone, "Check the microphone batteries", "Change or charge the batteries of every wireless microphone. Then say a few words into each one. Skip microphones with a cable.", 2, CareTask.Weeks),
        (RoomKinds.TouchPanel, "Wipe the touch panel", "Use a soft, slightly damp cloth and no spray. Check that the panel still reacts afterwards.", 1, CareTask.Weeks),
        (RoomKinds.Projector, "Clean the projector's filter", "If it has a filter, clean or change it the way its manual says. Wait until the projector is off and cool. Dust the vents too.", 3, CareTask.Months),
        (RoomKinds.Display, "Dust the display", "Turn it off first. Use a dry, soft cloth, and dust the vents. Look for marks and loose cables.", 1, CareTask.Months),
        (RoomKinds.Camera, "Clean the camera's lens", "Use a lens cloth. Then look at the picture: is it sharp, and does it show the whole table?", 1, CareTask.Months),
        (RoomKinds.Codec, "Make a test call", "Call another room. Check picture and sound in both directions, then hang up.", 1, CareTask.Months),
        (RoomKinds.Screen, "Watch the screen go down and up", "It should stop where it should, without noise, and hang straight. Keep the space under it free.", 6, CareTask.Months),
        (RoomKinds.Switcher, "Dust the equipment rack", "Dust the vents and check that the fans turn and nothing is hot to the touch. Pull no cables.", 6, CareTask.Months),
    ];
    private const string RoomId = "room";

    /// <summary>Templates for the kinds of devices in the model, and one for any room, without those that <paramref name="have"/> a task already.</summary>
    public static IReadOnlyList<CareSuggestion> For(RoomModel? model, IEnumerable<CareTask> have)
    {
        var used = have.Select(t => t.Template).ToHashSet();
        var devices = model?.DeviceList ?? [];
        var res = All.Where(t => !used.Contains(t.Kind)).Select(t => new CareSuggestion(t.Kind, t.Title, t.Instructions, t.Every, t.Unit, devices.Where(d => d.Kind == t.Kind).Select(d => d.Name).ToList())).Where(s => s.Devices.Count > 0).ToList();
        if (!used.Contains(RoomId)) res.Add(new(RoomId, "Look around the room", "Are the cables and adapters on the table there and whole? Does the remote control work? Is anything loose or broken?", 1, CareTask.Months, []));
        return res;
    }

    internal static bool Known(string id) => id == RoomId || All.Any(t => t.Kind == id);
}

/// <summary>
/// Care tasks (docs/care-tasks.md): per slot what has to be done and how often, who did it, and an alert for what is overdue. The tasks are settings
/// (<c>program01/care/tasks.json</c>), what was done is history (<c>history/care/slot01.json</c>). Never touches a room. Safe to use from several threads.
/// </summary>
public sealed class CareService : IDisposable
{
    public const int MaxTasks = 50, MaxDone = 1000, MaxTitle = 80, MaxInstructions = 2000, MaxName = 60, MaxNote = 500;
    /// <summary>Reminders go out from this hour on, on the day after a task was due, and once more every <see cref="RemindAgain"/>.</summary>
    public const int RemindHour = 8;
    public static readonly TimeSpan RemindAgain = TimeSpan.FromDays(7);
    public const string FromConsole = "console", FromHelpPage = "help-page", FromMcp = "mcp";
    private static readonly Regex PhotoId = new(@"^[a-z0-9-]{1,64}\z", RegexOptions.CultureInvariant);

    private sealed class TaskFile { public List<CareTask> Tasks { get; set; } = new(); }
    private sealed class DoneFile { public List<CareDone> Done { get; set; } = new(); public List<string> Told { get; set; } = new(); public DateTimeOffset ToldAt { get; set; } }
    private sealed class Room { public TaskFile Tasks = new(); public DoneFile Log = new(); public string? Problem; }

    private readonly Processor _processor;
    private readonly RoomModels? _rooms;
    private readonly AlertEngine? _alerts;
    private readonly Func<int, string> _name;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;
    private readonly object _gate = new();
    private readonly Room[] _slots;
    private readonly Timer? _timer;
    private bool _disposed;

    public CareService(Processor processor, RoomModels? rooms = null, AlertEngine? alerts = null, Func<int, string>? nameOf = null, TimeZoneInfo? zone = null, Func<DateTimeOffset>? clock = null, bool autoStart = true)
    {
        _processor = processor; _rooms = rooms; _alerts = alerts; _name = nameOf ?? (n => $"Slot {n}"); _zone = zone ?? TimeZoneInfo.Local; _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _slots = processor.Slots.Select(_ => new Room()).ToArray();
        Reload();
        if (autoStart) _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1));
    }

    private Room Of(int slot) => slot >= 1 && slot <= _slots.Length ? _slots[slot - 1] : throw new ArgumentException($"Slot must be 1 to {_slots.Length}.");
    private string TasksOf(int slot) => Path.Combine(DataLayout.SlotFolder(_processor.DataDirectory, slot), "care", "tasks.json");
    private string LogOf(int slot) => Path.Combine(_processor.DataDirectory, "history", "care", $"slot{slot:00}.json");
    private DateTime Local => TimeZoneInfo.ConvertTime(_clock(), _zone).DateTime;
    private DateOnly DayOf(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, _zone).DateTime);
    public DateOnly Today => DateOnly.FromDateTime(Local);

    // ------------------------------------------------------------------ reading

    public bool Has(int slot) { lock (_gate) return Of(slot).Tasks.Tasks.Count > 0; }
    /// <summary>What was wrong with the saved files, or null.</summary>
    public string? Problem(int slot) { lock (_gate) return Of(slot).Problem; }

    /// <summary>The slot's tasks, the most urgent first.</summary>
    public IReadOnlyList<CareView> List(int slot)
    {
        lock (_gate) return Of(slot).Tasks.Tasks.Select(t => View(Of(slot), t)).OrderBy(v => v.State == "off").ThenBy(v => v.Due).ThenBy(v => v.Task.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>What was done, newest first.</summary>
    public IReadOnlyList<CareDone> History(int slot, int max = 100) { lock (_gate) return Of(slot).Log.Done.AsEnumerable().Reverse().Take(max).ToList(); }

    public IReadOnlyList<CareSuggestion> Suggestions(int slot) => CareTemplates.For(_rooms?.Get(slot), List(slot).Select(v => v.Task));

    private CareView View(Room r, CareTask t)
    {
        var last = r.Log.Done.LastOrDefault(d => d.TaskId == t.Id);
        var due = last != null && last.Start == t.Start ? t.After(DayOf(last.Time)) : t.Start;
        var days = due.DayNumber - Today.DayNumber;
        return new(t, due, !t.Enabled ? "off" : days < 0 ? "overdue" : days == 0 ? "due" : "later", days, last);
    }

    // ------------------------------------------------------------------ changing

    /// <summary>Adds a task (no <paramref name="id"/>) or changes one. Throws <see cref="ArgumentException"/>, <see cref="KeyNotFoundException"/>, or <see cref="InvalidOperationException"/> if it can't be saved.</summary>
    public CareView Save(int slot, string? id, CareChange c)
    {
        CareView v;
        lock (_gate)
        {
            var r = Of(slot);
            var at = id == null ? -1 : r.Tasks.Tasks.FindIndex(t => t.Id == id);
            if (id != null && at < 0) throw new KeyNotFoundException("There's no such care task.");
            if (id == null && r.Tasks.Tasks.Count >= MaxTasks) throw new ArgumentException($"A room can have at most {MaxTasks} care tasks.");
            var was = at >= 0 ? r.Tasks.Tasks[at] : new CareTask { Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), Start = Today };
            var now = was with
            {
                Title = c.Title ?? was.Title, Instructions = c.Instructions ?? was.Instructions, Every = c.Every ?? was.Every, Unit = c.Unit ?? was.Unit, Start = c.Start ?? was.Start,
                Photo = c.Photo == null ? was.Photo : c.Photo.Trim() is { Length: > 0 } p ? p : null, HelpPage = c.HelpPage ?? was.HelpPage, Enabled = c.Enabled ?? was.Enabled, Template = was.Template ?? c.Template
            };
            now = Valid(now);
            var list = new List<CareTask>(r.Tasks.Tasks);
            if (at >= 0) list[at] = now; else list.Add(now);
            Write(TasksOf(slot), new TaskFile { Tasks = list }, false);
            r.Tasks.Tasks = list;
            v = View(r, now);
        }
        Remind(slot);
        return v;
    }

    /// <summary>Deletes a task; what was done stays in the history. Null when there is none.</summary>
    public CareTask? Delete(int slot, string? id)
    {
        CareTask? gone;
        lock (_gate)
        {
            var r = Of(slot);
            if ((gone = r.Tasks.Tasks.Find(t => t.Id == id)) == null) return null;
            var list = r.Tasks.Tasks.Where(t => t.Id != id).ToList();
            Write(TasksOf(slot), new TaskFile { Tasks = list }, false);
            r.Tasks.Tasks = list;
        }
        Remind(slot);
        return gone;
    }

    /// <summary>Ticks a task off. Throws like <see cref="Save"/>; one that was done today and isn't due again is refused.</summary>
    /// <param name="stranger">Someone with the QR code: only the tasks that are on that page now.</param>
    public CareView Done(int slot, string? id, string? name, string? note, string source, bool stranger = false)
    {
        name = Line(name, MaxName, "name");
        if (name.Length == 0) throw new ArgumentException("Write down who did it.");
        var words = Words(note, MaxNote, "note");
        CareView v;
        lock (_gate)
        {
            var r = Of(slot);
            if (r.Tasks.Tasks.Find(t => t.Id == id) is not { } task || (stranger && !Shown(View(r, task)))) throw new KeyNotFoundException("There's no such care task.");
            v = View(r, task);
            if (v is { State: "later" or "off", Last: { } last } && DayOf(last.Time) == Today) throw new ArgumentException("It was already ticked off today.");
            var done = new List<CareDone>(r.Log.Done) { new(Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant(), task.Id, task.Title, _clock(), name, words.Length == 0 ? null : words, source, task.Start) };
            WriteLog(slot, r, Trim(done));
            v = View(r, task);
        }
        Remind(slot);
        return v;
    }

    /// <summary>Takes back a tick that was a mistake. Null when there is none with that id.</summary>
    public CareDone? Undo(int slot, string? id)
    {
        CareDone? gone;
        lock (_gate)
        {
            var r = Of(slot);
            if ((gone = r.Log.Done.Find(d => d.Id == id)) == null) return null;
            WriteLog(slot, r, r.Log.Done.Where(d => d.Id != id).ToList());
        }
        Remind(slot);
        return gone;
    }

    /// <summary>The oldest go first, but never the last time a task was done: its next day depends on it.</summary>
    private static List<CareDone> Trim(List<CareDone> all)
    {
        if (all.Count <= MaxDone) return all;
        var last = all.GroupBy(d => d.TaskId).Select(g => g.Last().Id).ToHashSet();
        var drop = all.Where(d => !last.Contains(d.Id)).Take(all.Count - MaxDone).Select(d => d.Id).ToHashSet();
        return all.Where(d => !drop.Contains(d.Id)).TakeLast(MaxDone * 2).ToList();
    }

    private static string Words(string? s, int max, string what)
    {
        s = new string((s ?? "").Replace("\r\n", "\n").Select(c => char.IsControl(c) && c != '\n' ? ' ' : c).ToArray()).Trim();
        return s.Length <= max ? s : throw new ArgumentException($"The {what} can be at most {max} characters.");
    }
    private static string Line(string? s, int max, string what) => Words(s, max, what).Replace('\n', ' ');

    private static CareTask Valid(CareTask t)
    {
        t = t with { Title = Line(t.Title, MaxTitle, "title"), Instructions = Words(t.Instructions, MaxInstructions, "instructions"), Unit = t.Unit?.Trim().ToLowerInvariant() ?? "" };
        if (t.Title.Length == 0) throw new ArgumentException("Give the task a title.");
        if (t.Unit is not (CareTask.Days or CareTask.Weeks or CareTask.Months)) throw new ArgumentException("The unit is day, week or month.");
        if (t.Every < 1 || t.Every > (t.Unit == CareTask.Days ? 1000 : t.Unit == CareTask.Weeks ? 200 : 60)) throw new ArgumentException("Choose from every day to every 60 months.");
        if (t.Start.Year is < 2000 or > 2200) throw new ArgumentException("Choose a day in this century.");
        if (t.Photo != null && !PhotoId.IsMatch(t.Photo)) throw new ArgumentException("A photo's id has 1 to 64 lower-case letters, digits and dashes.");
        if (t.Template != null && !CareTemplates.Known(t.Template)) throw new ArgumentException("There's no such template.");
        return t;
    }

    // ------------------------------------------------------------------ the QR page

    /// <summary>Whether the task is on the QR page now: allowed there, and due, overdue or due soon (a quarter of its interval, a week at most).</summary>
    public static bool Shown(CareView v) => v.Task.HelpPage && v.State != "off" && v.Days <= Math.Min(7, (v.Task.After(v.Due).DayNumber - v.Due.DayNumber) / 4);

    // ------------------------------------------------------------------ reminders

    /// <summary>Looks at every room. The timer calls it once a minute.</summary>
    public void Tick() { for (var n = 1; n <= _slots.Length; n++) try { Remind(n); } catch (Exception e) { _processor.Slot(n).Log("Warning", $"The care tasks couldn't be looked at: {e.Message}"); } }

    private void Remind(int slot)
    {
        if (_alerts == null) return;
        var key = $"{AlertKinds.CareOverdue}:{slot}";
        AlertCandidate? raise = null;
        lock (_gate)
        {
            var r = Of(slot);
            if (_disposed || (r.Tasks.Tasks.Count == 0 && r.Log.Told.Count == 0)) return;
            var late = List(slot).Where(v => v.State == "overdue").ToList();
            var now = _clock();
            if (late.Count == 0)
            {
                if (r.Log.Told.Count == 0) return;
                r.Log.Told = new();
            }
            else
            {
                var ids = late.Select(v => $"{v.Task.Id}@{v.Due:yyyy-MM-dd}").ToList();
                var alert = new AlertCandidate(AlertKinds.CareOverdue, key, AlertSeverity.Warning, $"{_name(slot)}: {(late.Count == 1 ? "a care task is overdue" : $"{late.Count} care tasks are overdue")}",
                    string.Join("\n", late.Take(10).Select(v => $"{v.Task.Title}: {(v.Days == -1 ? "1 day" : $"{-v.Days} days")} overdue{(v.Last == null ? "" : $", last done {DayOf(v.Last.Time):yyyy-MM-dd}")}.")) + (late.Count > 10 ? $"\nAnd {late.Count - 10} more." : ""), slot);
                // Told before OpenVP restarted: it is still going on, and nobody needs to hear it twice.
                if (ids.Any(r.Log.Told.Contains) && !_alerts.IsActive(key)) _alerts.Restore(alert);
                if (Local.Hour < RemindHour || (ids.All(r.Log.Told.Contains) && now >= r.Log.ToldAt && now - r.Log.ToldAt < RemindAgain)) return;
                (r.Log.Told, r.Log.ToldAt) = (ids, now);
                raise = alert;
            }
            // In memory it counts either way, so a full disk doesn't mean a reminder a minute.
            try { Write(LogOf(slot), r.Log, true); } catch (InvalidOperationException e) { _processor.Slot(slot).Log("Warning", e.Message); }
        }
        if (raise != null) _alerts.Raise(raise); else _alerts.Resolve(key, "Every care task that was overdue is done.");
    }

    // ------------------------------------------------------------------ files

    public void Reload() { for (var n = 1; n <= _slots.Length; n++) Reload(n); }

    /// <summary>Reads a slot's files again, after an import.</summary>
    public void Reload(int slot)
    {
        lock (_gate)
        {
            var r = Of(slot);
            r.Problem = null;
            r.Tasks = Read<TaskFile>(TasksOf(slot), r, "care tasks");
            r.Log = Read<DoneFile>(LogOf(slot), r, "care history");
            var ids = new HashSet<string>();
            r.Tasks.Tasks = (r.Tasks.Tasks ?? new()).Where(t => t is { Id.Length: > 0 and <= 40, Title: not null, Instructions: not null }).Select(t => { try { return Valid(t); } catch (ArgumentException) { return null; } })
                .OfType<CareTask>().Where(t => ids.Add(t.Id)).Take(MaxTasks).ToList();
            r.Log.Done = Trim((r.Log.Done ?? new()).Where(d => d is { Id: not null, TaskId: not null, Title: not null, Name: not null, Source: not null } && d.Time.Year is > 2000 and < 2200).ToList());
            r.Log.Told = (r.Log.Told ?? new()).Where(t => t != null).Take(MaxTasks).ToList();
        }
    }

    private T Read<T>(string path, Room r, string what) where T : new()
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
            r.Problem = $"The saved {what} couldn't be read, so the list starts again. The old file is kept as {Path.GetFileName(path)}.bad.";
            return new();
        }
    }

    private static void Write<T>(string path, T file, bool names)
    {
        try { IntegrationFiles.Save(path, file, ownerOnly: names); } // the history has people's names in it
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The care tasks couldn't be saved: {e.Message}", e); }
    }

    private void WriteLog(int slot, Room r, List<CareDone> done)
    {
        Write(LogOf(slot), new DoneFile { Done = done, Told = r.Log.Told, ToldAt = r.Log.ToldAt }, true);
        r.Log.Done = done;
    }

    public void Dispose() { _timer?.Dispose(); lock (_gate) _disposed = true; }
}

/// <summary>The care tasks a person allowed on the page behind the QR code, while they are due. Without the names of who did them.</summary>
public sealed class RoomHelpCare(CareService care) : IRoomHelpSection
{
    public string Id => "care";
    public int Order => 85;
    public IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; } = new Dictionary<string, RoomHelpLimit> { ["done"] = new(10, TimeSpan.FromMinutes(10)) };

    /// <summary>Somebody ticked a task off: the slot, the task and the name they gave.</summary>
    public event Action<int, CareTask, string>? Ticked;

    public object? Read(RoomHelpVisit visit)
    {
        var all = care.List(visit.Slot).Where(v => v.Task.HelpPage && v.State != "off").ToList();
        return all.Count == 0 ? null : new
        {
            tasks = all.Where(CareService.Shown).Select(v => new { id = v.Task.Id, title = v.Task.Title, instructions = v.Task.Instructions, late = v.State == "overdue", when = v.Days switch { < 0 => "Overdue", 0 => "Due today", 1 => "Due tomorrow", var d => $"Due in {d} days" } }).ToList(),
            maxName = CareService.MaxName
        };
    }

    public object Do(RoomHelpVisit visit, string action, JsonElement body)
    {
        CareView v;
        try { v = care.Done(visit.Slot, RoomHelpService.Text(body, "task"), RoomHelpService.Text(body, "name", CareService.MaxName), null, CareService.FromHelpPage, stranger: true); }
        catch (KeyNotFoundException) { throw new RoomHelpRefused(404, "This isn't on the list any more."); }
        catch (ArgumentException e) { throw RoomHelpRefused.Bad(e.Message); } // one of our own sentences
        catch (InvalidOperationException) { throw new RoomHelpRefused(500, "This couldn't be saved. Please try again later."); }
        Ticked?.Invoke(visit.Slot, v.Task, v.Last!.Name);
        return new { message = $"Thank you. “{v.Task.Title}” is ticked off." };
    }
}
