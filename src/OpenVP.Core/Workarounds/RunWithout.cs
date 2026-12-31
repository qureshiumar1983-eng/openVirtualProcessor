using System.Text.Json;
using OpenVP.Core.Rooms;
using OpenVP.Core.Security;

namespace OpenVP.Core.Workarounds;

/// <summary>A signal and the value it is kept at.</summary>
public sealed record HeldSignal(string Signal, string Value);

/// <summary>What "run without it" means for one device, written down and approved beforehand by whoever looks after the room's program.</summary>
/// <param name="Name">What tells two modes for one device apart: "with the spare". May be empty.</param>
/// <param name="Kind">How the program reaches the device: <c>com</c>, <c>tcp</c>, or null when it doesn't matter.</param>
/// <param name="Simulator">A simulator that answers in the device's place: a copy, taken when the mode was saved.</param>
/// <param name="Spare">Or the address of a spare device.</param>
/// <param name="HiddenSources">Sources that need the device, by the names people know them by.</param>
/// <param name="Guidance">What people should do meanwhile.</param>
/// <param name="Hours">How long it lasts unless someone chooses otherwise.</param>
/// <param name="MaxHours">The longest anyone may choose.</param>
public sealed record RunWithoutMode(string Id, string Device, string? Name = null, string? Kind = null, string? Target = null, SimDef? Simulator = null, string? Spare = null,
    IReadOnlyList<HeldSignal>? Holds = null, IReadOnlyList<string>? HiddenSources = null, string? Guidance = null, double Hours = 8, double MaxHours = 72, bool EndWhenBack = true)
{
    public const string Source = "run-without";
    public string? ApprovedBy { get; init; }
    public DateTimeOffset? ApprovedAt { get; init; }
    /// <summary>It came with an import, and nobody here has approved it yet.</summary>
    public bool? Imported { get; init; }

    internal WorkaroundPlan Plan(DateTimeOffset until, string? why)
    {
        var actions = new List<WorkaroundAction>();
        if (Simulator != null && !string.IsNullOrWhiteSpace(Spare)) throw new ArgumentException("Choose a stand-in or a spare address, not both.");
        if (Simulator != null) actions.Add(new(WorkaroundAction.StandIn, Kind, Target, Simulator: Simulator));
        else if (!string.IsNullOrWhiteSpace(Spare)) actions.Add(new(WorkaroundAction.Redirect, Kind, Target, Spare));
        actions.AddRange((Holds ?? []).Select(h => new WorkaroundAction(WorkaroundAction.Hold, Signal: h?.Signal, Value: h?.Value)));
        var device = WorkaroundPlan.Line(Device, WorkaroundPlan.MaxName, "the device's name", true)!;
        return new WorkaroundPlan(device, $"Running without {RoomStateReader.Lower(RoomStateReader.The(device))}{(WorkaroundPlan.Line(Name, 30, "the name") is { } n ? $", {n}" : "")}", why, until, actions)
        { Source = Source, SourceId = Id, Guidance = Guidance, HiddenSources = HiddenSources ?? [], EndWhenBack = EndWhenBack, Kind = Kind, Target = Target }.Checked();
    }

    /// <summary>The mode, tidied. Throws <see cref="ArgumentException"/>.</summary>
    internal RunWithoutMode Checked()
    {
        if (!double.IsFinite(Hours) || !double.IsFinite(MaxHours) || MaxHours > WorkaroundService.Longest.TotalHours || MaxHours < 0.25)
            throw new ArgumentException($"The longest time must be a quarter of an hour to {WorkaroundService.Longest.TotalHours:0} hours.");
        if (Hours < 0.25 || Hours > MaxHours) throw new ArgumentException("The usual time must be a quarter of an hour or more, and not more than the longest time.");
        var p = Plan(default, null);
        return this with
        {
            Device = p.Device, Name = WorkaroundPlan.Line(Name, 30, "the name"), Kind = p.Kind, Target = p.Target,
            Simulator = p.Actions.FirstOrDefault(a => a.Do == WorkaroundAction.StandIn)?.Simulator, Spare = p.Actions.FirstOrDefault(a => a.Do == WorkaroundAction.Redirect)?.To,
            Holds = p.Actions.Where(a => a.Do == WorkaroundAction.Hold).Select(a => new HeldSignal(a.Signal!, a.Value!)).ToList(), HiddenSources = p.HiddenSources, Guidance = p.Guidance
        };
    }
}

/// <summary>
/// "Run without it" (docs/run-without-it.md): the approved modes of each slot, in <c>devices/runwithout.json</c> in the slot's folder (so they go along with
/// snapshots, exports and Git), and switching one on through the <see cref="WorkaroundService"/>. Nothing here switches one on by itself.
/// </summary>
public sealed class RunWithoutService(Processor processor, WorkaroundService workarounds, Func<DateTimeOffset>? clock = null)
{
    public const int MaxPerSlot = 40;

    private sealed class FileShape { public List<RunWithoutMode?>? Modes { get; set; } }

    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly object _gate = new();
    private readonly HumanMarks _marks = HumanMarks.Open(processor.DataDirectory);

    public WorkaroundService Workarounds { get; } = workarounds;

    private string FileOf(int slot) => Path.Combine(processor.Slot(slot).Io.Folder, "runwithout.json");

    /// <summary>The slot's modes, and why some couldn't be read.</summary>
    public (IReadOnlyList<RunWithoutMode> Modes, string? Error) Modes(int slot) { lock (_gate) return Read(slot); }

    private (List<RunWithoutMode> Modes, string? Error) Read(int slot)
    {
        var list = new List<RunWithoutMode>();
        string? error = null;
        try
        {
            foreach (var m in (File.Exists(FileOf(slot)) ? JsonSerializer.Deserialize<FileShape>(_marks.Check(MarkedFile.RunWithout, slot, File.ReadAllText(FileOf(slot)), out _), SecurityFiles.Json)?.Modes : null) ?? [])
            {
                if (m == null || list.Count >= MaxPerSlot) continue;
                try { if (!string.IsNullOrWhiteSpace(m.Id) && list.All(x => x.Id != m.Id)) list.Add(m.Checked()); }
                catch (ArgumentException e) { error = $"A saved mode was left out: {e.Message}"; }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { error = "The file with the modes couldn't be read. Saving a mode keeps it as runwithout.json.bad."; }
        return (list, error);
    }

    /// <summary>Adds a mode (no id) or replaces one, approved by the caller. Null when there's no such mode. One that is on now goes on as it was.</summary>
    public RunWithoutMode? Save(int slot, RunWithoutMode mode, string by)
    {
        lock (_gate)
        {
            var (list, error) = Read(slot);
            var at = string.IsNullOrEmpty(mode.Id) ? -1 : list.FindIndex(m => m.Id == mode.Id);
            if (at < 0 && !string.IsNullOrEmpty(mode.Id)) return null;
            if (at < 0 && list.Count >= MaxPerSlot) throw new ArgumentException($"At most {MaxPerSlot} modes in one slot.");
            mode = (mode with { Id = at < 0 ? Guid.NewGuid().ToString("N")[..8] : mode.Id, ApprovedBy = by, ApprovedAt = _clock(), Imported = null }).Checked();
            if (list.Any(m => m.Id != mode.Id && m.Device.Equals(mode.Device, StringComparison.OrdinalIgnoreCase) && string.Equals(m.Name, mode.Name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"There is already a mode for {mode.Device}. Give this one a name of its own.");
            if (at < 0) list.Add(mode); else list[at] = mode;
            Write(slot, list, error != null);
            return mode;
        }
    }

    public bool Delete(int slot, string id)
    {
        lock (_gate)
        {
            var (list, error) = Read(slot);
            if (list.RemoveAll(m => m.Id == id) == 0) return false;
            Write(slot, list, error != null);
            return true;
        }
    }

    private void Write(int slot, List<RunWithoutMode> list, bool keepOld)
    {
        var f = FileOf(slot);
        try
        {
            if (keepOld && File.Exists(f)) File.Copy(f, f + ".bad", true);
            SecurityFiles.SaveText(f, _marks.Sign(MarkedFile.RunWithout, slot, JsonSerializer.Serialize(new FileShape { Modes = [.. list] }, SecurityFiles.Json)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new InvalidOperationException($"The modes couldn't be saved: {e.Message}", e); }
    }

    /// <summary>
    /// Switches a mode on, for a person who asked. Throws <see cref="KeyNotFoundException"/> for a mode that isn't there, else as <see cref="WorkaroundService.Start"/>.
    /// </summary>
    /// <param name="hours">How long; null for the mode's usual time. Not more than it was approved for.</param>
    public WorkaroundView Start(int slot, string id, double? hours, string? why, Principal? by, string who, bool evenIfAnswering = false)
    {
        var m = Modes(slot).Modes.FirstOrDefault(m => m.Id == id) ?? throw new KeyNotFoundException("There's no such mode.");
        if (m.ApprovedBy == null) throw new ArgumentException(m.Imported == true ? "This came with an import, so nobody here has approved it. Whoever looks after the room's program has to look at it again and save it." : "Nobody has approved this.");
        var h = hours ?? m.Hours;
        if (!double.IsFinite(h) || h <= 0) throw new ArgumentException("Say for how many hours.");
        if (h > m.MaxHours) throw new ArgumentException($"This was approved for at most {m.MaxHours:0.##} hours at a time.");
        return Workarounds.Start(slot, m.Plan(_clock() + TimeSpan.FromHours(h), why), by, who, evenIfAnswering);
    }

    /// <summary>
    /// A workaround made up on the spot for a device that broke, for someone who may set simulators and redirects: described like a mode, but not saved as one. It says why
    /// and for how long. Throws as <see cref="WorkaroundService.Start"/>.
    /// </summary>
    /// <param name="fix">What to do, with <see cref="RunWithoutMode.Hours"/> as how long. Its name and <see cref="RunWithoutMode.MaxHours"/> don't count.</param>
    public WorkaroundView StartOnce(int slot, RunWithoutMode fix, string? why, Principal? by, string who, bool evenIfAnswering = false)
    {
        fix = (fix with { Id = "", Name = null, MaxHours = WorkaroundService.Longest.TotalHours }).Checked();
        var p = fix.Plan(_clock() + TimeSpan.FromHours(fix.Hours), WorkaroundPlan.Line(why, WorkaroundPlan.MaxWhy, "the reason", true));
        return Workarounds.Start(slot, p with { Title = $"Running with a workaround for {RoomStateReader.Lower(RoomStateReader.The(p.Device))}", Source = WorkaroundPlan.OneOff, SourceId = null }, by, who, evenIfAnswering);
    }

    /// <summary>Gives a workaround that is on more (or less) time from now, within what its mode was approved for. Null when it isn't on.</summary>
    public WorkaroundView? Extend(int slot, string workaroundId, double hours, Principal? by, string who)
    {
        if (!double.IsFinite(hours) || hours <= 0 || hours > 100_000) throw new ArgumentException("Say for how many hours.");
        if (Workarounds.Get(slot, workaroundId) is not { } w) return null;
        TimeSpan? max = null;
        if (w.Plan.Source == RunWithoutMode.Source)
            max = TimeSpan.FromHours((Modes(slot).Modes.FirstOrDefault(m => m.Id == w.Plan.SourceId) ?? throw new ArgumentException("The mode it came from was deleted, so it can't go on for longer.")).MaxHours);
        return Workarounds.Extend(slot, workaroundId, _clock() + TimeSpan.FromHours(hours), by, who, max);
    }
}
