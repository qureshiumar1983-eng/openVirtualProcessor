using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenVP.Core.Integrations;
using OpenVP.Core.Security;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Ops;

/// <summary>A named test suite kept for one slot, to run by hand or from a schedule (docs/room-checks.md).</summary>
public sealed record RoomCheck
{
    /// <summary><see cref="Depth"/>: <c>quiet</c> only looks, so it is safe on any night: a suite with a step that sends or changes anything is refused. <c>full</c> may exercise the room. Empty when saving: by its steps.</summary>
    public const string Quiet = "quiet", Full = "full";
    public const int DefaultTimeoutSeconds = 300, MaxTimeoutSeconds = 1800, MaxStaleHours = 8760, MaxIdleMinutes = 1440;

    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Depth { get; init; } = "";
    /// <summary>Off: schedules skip it and it doesn't count towards the slot's health. It can still be run by hand.</summary>
    public bool Enabled { get; init; } = true;
    /// <summary>The suite's JSON as written (the <c>*.openvp-test.json</c> format).</summary>
    public string Suite { get; init; } = "";
    /// <summary>Run only the suite's tests with one of these tags; empty for all. What is left out isn't part of this check at all.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
    /// <summary>Leave out the tests with one of these tags.</summary>
    public IReadOnlyList<string> ExcludeTags { get; init; } = [];
    /// <summary>The run is stopped, and red, after this long.</summary>
    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;
    /// <summary>A result older than this no longer counts. Null uses <see cref="RoomCheckSettings.StaleAfterHours"/>.</summary>
    public int? StaleAfterHours { get; init; }
    /// <summary>When a schedule may run it, if it does something: "22:00-06:00" (<see cref="QuietWindow"/>), or "any". Null uses <see cref="RoomCheckSettings.Window"/>.</summary>
    public string? Window { get; init; }
    /// <summary>A schedule only runs it once no panel was touched for this long, if it does something. Null uses <see cref="RoomCheckSettings.IdleMinutes"/>.</summary>
    public int? IdleMinutes { get; init; }
    public DateTimeOffset Created { get; init; }
    /// <summary>When <see cref="Suite"/>, or which of its tests to run, last changed. A result from before it says nothing about the suite as it is now.</summary>
    public DateTimeOffset SuiteChanged { get; init; }
}

/// <summary>A saved check, and what doesn't fit the program that is loaded now (unknown signals, for instance), which doesn't stop the save.</summary>
public sealed record RoomCheckSaved(RoomCheck Check, IReadOnlyList<string> Warnings);

public sealed record RoomCheckSettings
{
    /// <summary>A last result older than this is reported as "not checked since", whatever it was.</summary>
    public int StaleAfterHours { get; init; } = 36;
    /// <summary>How long results are kept.</summary>
    public int KeepDays { get; init; } = 90;
    /// <summary>The quiet window for scheduled checks that do something, "22:00-06:00". Null: they run at their schedule's time, once.</summary>
    public string? Window { get; init; }
    /// <summary>How long no panel may have been touched before a scheduled check that does something. 0: it doesn't matter.</summary>
    public int IdleMinutes { get; init; }
    /// <summary>How many failed checks each slot keeps with the room as it was and the device traffic, to play again (docs/reproduce.md). 0: none.</summary>
    public int KeepFailures { get; init; } = 5;

    public RoomCheckSettings Validated()
    {
        if (StaleAfterHours is < 1 or > RoomCheck.MaxStaleHours) throw new ArgumentException($"A result can count for 1 to {RoomCheck.MaxStaleHours} hours.");
        if (KeepDays is < 1 or > 3650) throw new ArgumentException("Results can be kept for 1 to 3650 days.");
        if (KeepFailures is < 0 or > 50) throw new ArgumentException("0 to 50 failed checks can be kept to play again.");
        if (IdleMinutes is < 0 or > RoomCheck.MaxIdleMinutes) throw new ArgumentException($"The idle time is 0 to {RoomCheck.MaxIdleMinutes} minutes.");
        return this with { Window = QuietWindow.Tidy(Window) is { } w && w != QuietWindow.Any ? w : null };
    }
}

/// <summary>
/// The room checks of every slot: <c>program01/checks/&lt;id&gt;.json</c> in the data folder, one file each, so a damaged file costs one check.
/// Ids are generated here; anything else is refused, so a request can't reach outside the folder. Files are read when asked for, so an import needs no reload.
/// </summary>
public sealed class RoomCheckStore
{
    public const int MaxPerSlot = 20, MaxSuiteBytes = 256 * 1024, MaxTests = 100, MaxSteps = 2000;

    private static readonly Regex IdPattern = new(@"^[0-9a-f]{10}\z", RegexOptions.Compiled);
    private readonly string _data;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private RoomCheckSettings _settings;
    private readonly Dictionary<(int, string), (string Suite, string Tags, bool Looks)> _looks = new(); // under _gate

    /// <summary>Raised (outside the lock) after a check is saved, or deleted (null), with the slot and the id.</summary>
    public event Action<int, string, RoomCheck?>? Changed;

    public RoomCheckStore(string dataDirectory, Func<DateTimeOffset>? clock = null)
    {
        _data = dataDirectory;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _settings = LoadSettings();
    }

    public static bool IsValidId(string? id) => id != null && IdPattern.IsMatch(id);

    private string Folder(int slot) => Path.Combine(DataLayout.SlotFolder(_data, slot), "checks");
    private string FileOf(int slot, string id) => Path.Combine(Folder(slot), id + ".json");
    private string SettingsFile => Path.Combine(_data, "roomchecks.json");

    // ------------------------------------------------------------------ settings

    public RoomCheckSettings Settings { get { lock (_gate) return _settings; } }

    public RoomCheckSettings UpdateSettings(RoomCheckSettings s)
    {
        s = s.Validated();
        lock (_gate) { IntegrationFiles.Save(SettingsFile, s); _settings = s; }
        return s;
    }

    /// <summary>Reads the settings from disk again (after an import).</summary>
    public void Reload() { lock (_gate) _settings = LoadSettings(); }

    private RoomCheckSettings LoadSettings()
    {
        try { return IntegrationFiles.Load<RoomCheckSettings>(SettingsFile).Validated(); }
        catch (ArgumentException) { return new RoomCheckSettings(); }
    }

    // ------------------------------------------------------------------ checks

    /// <summary>The slot's checks by name. A file that can't be read is left out.</summary>
    public IReadOnlyList<RoomCheck> List(int slot)
    {
        lock (_gate)
            return Ids(slot).Select(id => Read(slot, id)).OfType<RoomCheck>().OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
    }

    public RoomCheck? Get(int slot, string? id)
    {
        if (slot < 1 || !IsValidId(id)) return null;
        lock (_gate) return Read(slot, id!);
    }

    /// <summary>Adds a check under a new id. Throws <see cref="ArgumentException"/> with a plain message when something is wrong with it.</summary>
    /// <param name="loaded">The slot, to also compare the suite's names with its program; what doesn't fit comes back as warnings.</param>
    public RoomCheckSaved Add(int slot, RoomCheck check, ProgramSlot? loaded = null, SlotRecordings? recordings = null)
    {
        if (slot < 1) throw new ArgumentException("Choose a slot.");
        var (valid, warnings) = Validated(slot, check, loaded, recordings);
        lock (_gate)
        {
            var ids = Ids(slot).ToList();
            if (ids.Count >= MaxPerSlot) throw new ArgumentException($"At most {MaxPerSlot} room checks per slot.");
            RequireFreeName(slot, valid.Name, null);
            string id;
            do id = Convert.ToHexString(RandomNumberGenerator.GetBytes(5)).ToLowerInvariant(); while (ids.Contains(id));
            var now = _clock();
            valid = valid with { Id = id, Created = now, SuiteChanged = now };
            IntegrationFiles.Save(FileOf(slot, id), valid);
        }
        Raise(slot, valid.Id, valid);
        return new RoomCheckSaved(valid, warnings);
    }

    /// <summary>Changes a check. Returns null when there's no such check; throws like <see cref="Add"/>.</summary>
    public RoomCheckSaved? Update(int slot, string? id, Func<RoomCheck, RoomCheck> change, ProgramSlot? loaded = null, SlotRecordings? recordings = null)
    {
        RoomCheck valid;
        IReadOnlyList<string> warnings;
        lock (_gate)
        {
            if (Get(slot, id) is not { } old) return null;
            (valid, warnings) = Validated(slot, change(old), loaded, recordings);
            RequireFreeName(slot, valid.Name, id);
            valid = valid with { Id = old.Id, Created = old.Created, SuiteChanged = valid.Suite == old.Suite && valid.Tags.SequenceEqual(old.Tags) && valid.ExcludeTags.SequenceEqual(old.ExcludeTags) ? old.SuiteChanged : _clock() };
            IntegrationFiles.Save(FileOf(slot, old.Id), valid);
        }
        Raise(slot, valid.Id, valid);
        return new RoomCheckSaved(valid, warnings);
    }

    /// <summary>Deletes a check. Its past results stay in the history until they age out.</summary>
    public bool Delete(int slot, string? id)
    {
        if (slot < 1 || !IsValidId(id)) return false;
        lock (_gate)
        {
            var path = FileOf(slot, id!);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            _looks.Remove((slot, id!));
        }
        Raise(slot, id!, null);
        return true;
    }

    /// <summary>
    /// What a person needs to be allowed to do to save or run this suite: press (<see cref="Perm.Signal"/>) and whatever its steps ask for (restart, replay, simulators).
    /// A schedule runs with nobody's rights, so this is checked when the check is saved.
    /// </summary>
    public static IReadOnlyList<Perm> RequiredPermissions(TestSuite suite, TestStepRegistry? registry = null) =>
        suite.StepsToRun(null).Select(s => s.KindIn(registry ?? TestStepRegistry.Default).Permission).OfType<Perm>().Prepend(Perm.Signal).Distinct().ToList();

    /// <summary>Reads and checks a suite's text the way a save does, without a program. Throws <see cref="ArgumentException"/>.</summary>
    public static TestSuite ParseSuite(string? json) => ParseSuite(json, null);

    /// <summary>What this check runs: its suite with only the tests its tags take. Throws <see cref="ArgumentException"/>.</summary>
    public static TestSuite SuiteOf(RoomCheck c) => ParseSuite(c.Suite, new TestSelection(null, c.Tags, c.ExcludeTags));

    private static TestSuite ParseSuite(string? json, TestSelection? only)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new ArgumentException("The room check has no test suite.");
        if (Encoding.UTF8.GetByteCount(json) > MaxSuiteBytes) throw new ArgumentException($"The suite is too large for a room check ({MaxSuiteBytes / 1024} KB at most).");
        TestSuite suite;
        try { suite = TestSuite.Parse(json); }
        catch (TestSuiteFormatException e) { throw new ArgumentException(e.Message); }
        if (only is { ByTag: true })
        {
            if (only.Problem(suite, strict: true) is { } none) throw new ArgumentException(none);
            suite = suite.Only(only);
        }
        if (suite.Panels.Count > 0) throw new ArgumentException("A room check can't load panel projects. Load them into the slot first, then remove \"panels\" from the suite.");
        if (suite.Tests.Count > MaxTests) throw new ArgumentException($"A room check can have at most {MaxTests} tests.");
        if (suite.StepsToRun(null).Count() > MaxSteps) throw new ArgumentException($"A room check can have at most {MaxSteps} steps.");
        // Files are off: a saved check runs with nobody at the OpenVP computer, so its steps may only name recordings kept in the slot.
        var v = TestSuiteValidator.Validate(suite, null, new TestRunOptions { AllowFiles = false });
        if (!v.Valid) throw new ArgumentException("The suite has problems: " + string.Join(" ", v.Problems.Take(10).Select(Problem)) + (v.Problems.Count > 10 ? $" And {v.Problems.Count - 10} more." : ""));
        return suite;
    }

    private static string Problem(SuiteProblem p) => $"{p.Where}{(p.Step is { } s ? $", step {s}" : "")}: {p.Message}";

    private static (RoomCheck Check, IReadOnlyList<string> Warnings) Validated(int slot, RoomCheck c, ProgramSlot? loaded, SlotRecordings? recordings)
    {
        var name = (c.Name ?? "").Trim();
        if (name.Length == 0) throw new ArgumentException("Give the room check a name.");
        if (name.Length > 80) throw new ArgumentException("The name can be at most 80 characters.");
        if (name.Any(char.IsControl)) throw new ArgumentException("The name can't contain control characters.");
        var depth = (c.Depth ?? "").Trim().ToLowerInvariant();
        if (depth is not ("" or RoomCheck.Quiet or RoomCheck.Full)) throw new ArgumentException("The depth is quiet or full.");
        if (c.TimeoutSeconds is < 1 or > RoomCheck.MaxTimeoutSeconds) throw new ArgumentException($"The time limit is 1 to {RoomCheck.MaxTimeoutSeconds} seconds.");
        if (c.StaleAfterHours is < 1 or > RoomCheck.MaxStaleHours) throw new ArgumentException($"A result can count for 1 to {RoomCheck.MaxStaleHours} hours.");
        if (c.IdleMinutes is < 0 or > RoomCheck.MaxIdleMinutes) throw new ArgumentException($"The idle time is 0 to {RoomCheck.MaxIdleMinutes} minutes.");
        c = c with { Window = QuietWindow.Tidy(c.Window) };
        IReadOnlyList<string> Tags(IReadOnlyList<string>? t) => TestSelection.ParseTags(string.Join(',', t ?? []));
        c = c with { Tags = Tags(c.Tags), ExcludeTags = Tags(c.ExcludeTags) };
        var suite = SuiteOf(c);
        if (suite.Environment == SuiteEnvironments.SimName) throw new ArgumentException(SuiteEnvironments.NotInARoom);
        var acts = QuietCheck.WhyNotQuiet(suite);
        if (depth == RoomCheck.Quiet && acts != null) throw new ArgumentException(acts);
        if (depth.Length == 0) depth = acts == null ? RoomCheck.Quiet : RoomCheck.Full;
        var warnings = new List<string>();
        if (suite.Slot is { } n && n != slot) warnings.Add($"The suite says slot {n}; as a room check it runs in slot {slot}.");
        if (suite.Program != null) warnings.Add("The suite names a program; a room check tests what is loaded and doesn't load it.");
        if (loaded?.Runtime != null)
            warnings.AddRange(TestSuiteValidator.Validate(suite, loaded, new TestRunOptions { AllowFiles = false, Recordings = recordings }).Problems.Take(20).Select(Problem));
        return (c with { Name = name, Depth = depth }, warnings);
    }

    private void RequireFreeName(int slot, string name, string? except)
    {
        if (List(slot).Any(c => c.Id != except && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new ArgumentException($"Slot {slot} already has a room check called “{name}”.");
    }

    private IEnumerable<string> Ids(int slot)
    {
        try { return Directory.Exists(Folder(slot)) ? Directory.EnumerateFiles(Folder(slot), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Where(IsValidId).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private RoomCheck? Read(int slot, string id)
    {
        try
        {
            var path = FileOf(slot, id);
            // Escaping can make the file larger than the suite in it, but not by more than this.
            if (!File.Exists(path) || new FileInfo(path).Length > 6L * MaxSuiteBytes + 4096) return null;
            var c = JsonSerializer.Deserialize<RoomCheck>(File.ReadAllText(path), IntegrationFiles.Json);
            return c is { Name.Length: > 0, Suite.Length: > 0 }
                ? c with { Id = id, Tags = c.Tags ?? [], ExcludeTags = c.ExcludeTags ?? [], Depth = c.Depth != RoomCheck.Full && Looks(slot, id, c) ? RoomCheck.Quiet : RoomCheck.Full, TimeoutSeconds = Math.Clamp(c.TimeoutSeconds, 1, RoomCheck.MaxTimeoutSeconds), StaleAfterHours = c.StaleAfterHours is { } h ? Math.Clamp(h, 1, RoomCheck.MaxStaleHours) : null, IdleMinutes = c.IdleMinutes is { } m ? Math.Clamp(m, 0, RoomCheck.MaxIdleMinutes) : null } : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Whether the suite of a check that was saved as quiet only looks. Before the depth meant anything, quiet was what every check was called: one that presses
    /// is a full one, whatever its file says. The answer is kept, since checks are read often.
    /// </summary>
    private bool Looks(int slot, string id, RoomCheck c)
    {
        var tags = string.Join(',', c.Tags ?? []) + "|" + string.Join(',', c.ExcludeTags ?? []);
        if (_looks.TryGetValue((slot, id), out var was) && was.Suite == c.Suite && was.Tags == tags) return was.Looks;
        bool looks;
        try { looks = QuietCheck.WhyNotQuiet(SuiteOf(c with { Tags = c.Tags ?? [], ExcludeTags = c.ExcludeTags ?? [] })) == null; }
        catch (ArgumentException) { looks = true; } // it can't run at all
        _looks[(slot, id)] = (c.Suite, tags, looks);
        return looks;
    }

    private void Raise(int slot, string id, RoomCheck? c) { try { Changed?.Invoke(slot, id, c); } catch { } }
}
