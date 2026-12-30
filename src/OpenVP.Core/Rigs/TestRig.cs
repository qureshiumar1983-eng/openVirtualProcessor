using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using OpenVP.Core.Security;

namespace OpenVP.Core.Rigs;

/// <summary>A rig that can't be read, set up or taken down. <see cref="Problems"/> says why, one sentence each.</summary>
public sealed class RigException : Exception
{
    public RigException(params string[] problems) : base(string.Join(" ", problems)) => Problems = problems;
    public IReadOnlyList<string> Problems { get; }
}

/// <summary>The program of a rig: a version OpenVP keeps, or a file. With neither it is the program the slot has now.</summary>
public sealed record RigProgram
{
    /// <summary>The id of a kept program version.</summary>
    public string? Version { get; init; }
    /// <summary>A program file, next to the rig file or with its full path.</summary>
    public string? File { get; init; }
    /// <summary>What the program is called, for people. Not used.</summary>
    public string? Name { get; init; }
    public bool Start { get; init; } = true;
}

/// <summary>One line of the IP table: an IP ID the program should have, and the ID panels reach it at if that is another one.</summary>
public sealed record RigIpEntry
{
    public string IpId { get; init; } = "";
    public string? AnswersAt { get; init; }
    /// <summary>For people. Not used.</summary>
    public string? Type { get; init; }
    public string? Description { get; init; }
}

/// <summary>A panel at one IP ID: a project to load (else the one that is loaded there is kept), and whether the program sees a panel connected.</summary>
public sealed record RigPanel
{
    public string IpId { get; init; } = "";
    public string? File { get; init; }
    /// <summary>What the project is called, for people. Not used.</summary>
    public string? Name { get; init; }
    /// <summary>Tell the program that a panel is connected here for as long as the rig is up.</summary>
    public bool Online { get; init; }
}

public sealed record RigClock
{
    /// <summary>How many times faster than real time.</summary>
    public double? Speed { get; init; }
    /// <summary>The local date and time the program sees when it starts, ISO 8601.</summary>
    public string? DateTime { get; init; }
}

/// <summary>
/// What the program finds when it starts. Either a state snapshot of the slot by name, or the parts themselves in the shape such a snapshot is saved in.
/// <see cref="Files"/> are all the NVRAM and User files: an empty list starts the program with none.
/// </summary>
public sealed record RigState
{
    public string? Snapshot { get; init; }
    public List<StateFile>? Files { get; init; }
    public List<StateInput>? Inputs { get; init; }
    public List<StateSignal>? Signals { get; init; }
}

/// <summary>A fault a simulator has from the start (see <see cref="SimFault"/>).</summary>
public sealed record RigFault
{
    public string Simulator { get; init; } = "";
    public string Kind { get; init; } = "";
    public int DelayMs { get; init; }
    public int JitterMs { get; init; }
    public int Percent { get; init; } = 100;
    public int? Seed { get; init; }
    public string? Mode { get; init; }
    public string? Text { get; init; }
    /// <summary>It clears itself after this long. Null: it stays.</summary>
    public int? DurationMs { get; init; }

    internal SimFault ToFault() => new(Kind ?? "", DelayMs, JitterMs, Percent, Seed, Mode ?? "", Text ?? "");
}

public sealed record RigWatch
{
    public string Expression { get; init; } = "";
    public string? Name { get; init; }
    public bool PauseStep { get; init; }
    public bool Enabled { get; init; } = true;
}

/// <summary>
/// A whole test setup for one slot, as one JSON file (docs/test-rigs.md). A section that is left out leaves that part of the slot as it is; one that is there replaces
/// it, so an empty list of simulators means none. <see cref="RigBuilder"/> sets it up and takes it down. Nothing in it names a slot: that is chosen when it is set up.
/// </summary>
public sealed record TestRig
{
    public const int CurrentFormat = 1, MaxNameLength = 80, MaxDescriptionLength = 2000;
    public const int MaxTextLength = 64 * 1024 * 1024;

    [JsonPropertyName("$schema")] public string? Schema { get; init; }
    /// <summary>The version of the format. Its presence is what makes a JSON file a rig.</summary>
    [JsonPropertyName("openvpRig")] public int Format { get; init; }
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public RigProgram? Program { get; init; }
    public string? RoomId { get; init; }
    public List<RigIpEntry>? IpTable { get; init; }
    public List<RigPanel>? Panels { get; init; }
    /// <summary>As in the slot's <c>simulators.json</c>. Told apart by name; a <c>profile</c> with no rules of its own brings the profile's.</summary>
    public List<SimDef>? Simulators { get; init; }
    /// <summary><c>to</c> is <c>sim:Name</c> or <c>host:port</c>.</summary>
    public List<RedirectEntry>? Redirects { get; init; }
    public RigClock? Clock { get; init; }
    public RigState? State { get; init; }
    public List<RigFault>? Faults { get; init; }
    public List<RigWatch>? Watches { get; init; }
    public List<DeviceWatchDef>? DeviceWatches { get; init; }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // Simulators, redirects and watched devices get their id in the slot they are put in, so an empty one isn't written.
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { t => { foreach (var p in t.Properties) if (p.Name == "id") p.ShouldSerialize = (_, v) => v is string { Length: > 0 }; } } }
    };

    /// <summary>The rig as the text of its file.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a rig and checks everything that can be checked without a slot. Throws <see cref="RigException"/>.</summary>
    public static TestRig Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new RigException("The rig is empty.");
        if (text.Length > MaxTextLength) throw new RigException($"The rig is too big: at most {MaxTextLength / (1024 * 1024)} MB.");
        TestRig? rig;
        try { rig = JsonSerializer.Deserialize<TestRig>(text, Json); }
        catch (Exception e) when (e is JsonException or NotSupportedException) { throw new RigException("The rig can't be read: " + Explain(e)); }
        if (rig == null) throw new RigException("The rig is empty.");
        return rig.Checked();
    }

    private static string Explain(Exception e)
    {
        if (e is not JsonException j) return e.Message;
        var where = j.Path is { Length: > 2 } p ? $" (at {p[2..]}{(j.LineNumber is { } l ? $", line {l + 1}" : "")})" : j.LineNumber is { } n ? $" (line {n + 1})" : "";
        const string unknown = "The JSON property '";
        if (j.Message.StartsWith(unknown, StringComparison.Ordinal) && j.Message.IndexOf('\'', unknown.Length) is > 0 and var end)
            return $"\"{j.Message[unknown.Length..end]}\" isn't something a rig can have{where}.";
        return (j.InnerException is not JsonException && j.Path is { Length: > 2 } ? "a value has the wrong type" : "it isn't valid JSON") + where + ".";
    }

    /// <summary>What an account needs to set this rig up: loading programs, and what each section would need by itself.</summary>
    public IReadOnlyList<Perm> Needs()
    {
        var list = new List<Perm> { Perm.LoadProgram };
        if (Simulators != null || Redirects != null || Faults != null || DeviceWatches != null || IpTable != null) list.Add(Perm.Simulator);
        if (Clock != null || State is { Snapshot: not null } or { Inputs: not null } or { Signals: not null } || Panels?.Any(p => p.Online) == true) list.Add(Perm.Signal);
        if (State is { Snapshot: not null } or { Files: not null }) list.Add(Perm.Files);
        if (Watches != null) list.Add(Perm.Debug);
        return list;
    }

    // ------------------------------------------------------------------ checking

    /// <summary>A copy with every part cleaned up and checked. Throws <see cref="RigException"/> with everything that is wrong.</summary>
    public TestRig Checked()
    {
        if (Format != CurrentFormat)
            throw new RigException(Format == 0 ? $"This isn't a test rig: a rig has \"openvpRig\": {CurrentFormat}." : $"This rig has format {Format}; this OpenVP reads format {CurrentFormat}.");
        var bad = new List<string>();
        void Try(string where, Action check)
        {
            try { check(); }
            catch (Exception e) when (e is ArgumentException or PanelUiException) { bad.Add($"{where}: {e.Message}"); }
        }
        List<T>? Each<T>(string section, List<T>? items, int max, Func<T, string, T> clean) where T : class
        {
            if (items == null) return null;
            if (items.Count > max) { bad.Add($"{section}: at most {max}."); return items; }
            var done = new List<T>();
            for (var i = 0; i < items.Count; i++)
            {
                var where = $"{section} {i + 1}";
                if (items[i] is not { } item) { bad.Add($"{where} is empty."); continue; }
                Try(where, () => done.Add(clean(item, where)));
            }
            return done;
        }
        static string Ip(string? s) => PanelUi.ParseIpId(s ?? "").ToString("X2");
        void Twice(string section, IEnumerable<string> keys)
        {
            foreach (var g in keys.GroupBy(k => k, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) bad.Add($"{section}: \"{g.Key}\" is there twice.");
        }

        var name = (Name ?? "").Trim();
        if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl)) bad.Add($"The rig needs a \"name\" of at most {MaxNameLength} characters.");
        if (Description is { Length: > MaxDescriptionLength }) bad.Add($"The description can be at most {MaxDescriptionLength} characters.");
        if (Program is { Version: not null, File: not null }) bad.Add("program: give \"version\" or \"file\", not both.");
        if (Program?.Version is { } v && !Ops.ProgramVersions.IsValidId(v)) bad.Add("program: that isn't the id of a program version.");
        if (Program?.File is { } pf && string.IsNullOrWhiteSpace(pf)) bad.Add("program: \"file\" is empty.");
        if (RoomId != null) Try("roomId", () => ProgramSlot.ValidateRoomId(RoomId));

        var ips = Each("ipTable", IpTable, 254, (e, _) => e with { IpId = Ip(e.IpId), AnswersAt = e.AnswersAt == null || Ip(e.AnswersAt) == Ip(e.IpId) ? null : Ip(e.AnswersAt) });
        if (ips != null)
        {
            Twice("ipTable", ips.Select(e => e.IpId));
            Twice("ipTable (where panels connect)", ips.Select(e => e.AnswersAt ?? e.IpId));
        }
        var panels = Each("panels", Panels, 254, (p, _) => string.IsNullOrWhiteSpace(p.File) && p.File != null ? throw new ArgumentException("\"file\" is empty.") : p with { IpId = Ip(p.IpId) });
        if (panels != null) Twice("panels", panels.Select(p => p.IpId));

        var sims = Each("simulators", Simulators, SlotSimulators.MaxPerSlot, (s, _) => Clean(s));
        if (sims != null)
        {
            Twice("simulators", sims.Select(s => s.Name));
            Twice("simulators", sims.Where(s => s is { Enabled: true, Kind: not "com", Port: > 0 }).Select(s => $"{s.Kind} port {s.Port}"));
        }
        var redirects = Each("redirects", Redirects, 100, (r, _) =>
        {
            var e = new RedirectEntry { From = r.From ?? "", To = r.To ?? "", Proto = r.Proto ?? "any", Enabled = r.Enabled, Note = r.Note ?? "" };
            NetworkRedirects.Validate(e);
            return e;
        });
        if (Clock is { } c)
        {
            if (c.Speed is { } s && (double.IsNaN(s) || s < SlotClock.MinScale || s > SlotClock.MaxScale)) bad.Add($"clock: the speed must be {SlotClock.MinScale} to {SlotClock.MaxScale}.");
            if (c.DateTime != null && When(c) == null) bad.Add("clock: \"dateTime\" must look like 2030-06-21T05:30:00.");
        }
        var state = State == null ? null : CleanState(State, bad);
        var faults = Each("faults", Faults, SlotSimulators.MaxPerSlot * 5, (f, _) =>
        {
            if (string.IsNullOrWhiteSpace(f.Simulator)) throw new ArgumentException("name the simulator.");
            var checkedFault = SimFaultSet.Validate(f.ToFault());
            if (checkedFault.Kind == SimFaultSet.Disconnect) throw new ArgumentException("disconnect happens once, so it belongs in a test and not in a rig.");
            if (f.DurationMs is < 1 or > SimFaultSet.MaxDurationMs) throw new ArgumentException($"\"durationMs\" must be 1 to {SimFaultSet.MaxDurationMs}.");
            return f with { Simulator = f.Simulator.Trim(), Kind = checkedFault.Kind };
        });
        if (faults != null) Twice("faults", faults.Select(f => $"{f.Kind} on {f.Simulator}"));
        var watches = Each("watches", Watches, 100, (w, _) =>
            SignalExpression.TryParse(w.Expression ?? "", out var _, out var err) ? w : throw new ArgumentException($"{w.Expression}: {err}"));
        var devices = Each("deviceWatches", DeviceWatches, OpenVP.Core.DeviceWatches.MaxPerSlot, (d, _) => OpenVP.Core.DeviceWatches.Prepare(d));
        if (devices != null) Twice("deviceWatches", devices.Select(d => $"{d.Kind} {d.Target}"));

        if (bad.Count > 0) throw new RigException(bad.Take(30).ToArray());
        return this with
        {
            Name = name, RoomId = RoomId?.Trim(), IpTable = ips, Panels = panels, Simulators = sims, Redirects = redirects, State = state, Faults = faults, Watches = watches, DeviceWatches = devices
        };
    }

    internal static DateTime? When(RigClock c) =>
        DateTimeOffset.TryParse(c.DateTime?.Trim(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var t) ? t.LocalDateTime : null;

    private static SimDef Clean(SimDef s)
    {
        var profile = (s.Profile ?? "").Trim();
        static List<T> Own<T>(List<T>? own, Func<SimDef, List<T>> from, SimDef? p) => own is { Count: > 0 } ? own : p == null ? [] : from(p);
        var based = profile.Length > 0 && s.Rules is not { Count: > 0 } ? SimProfiles.Create(profile) : null;
        if (profile.Length > 0 && s.Rules is not { Count: > 0 } && based == null) throw new ArgumentException($"there's no profile called \"{profile}\". Use {string.Join(", ", SimProfiles.All.Select(p => p.Id))}, or give \"rules\".");
        var d = new SimDef
        {
            Name = s.Name ?? "", Profile = profile, Kind = s.Kind ?? "com", Com = s.Com ?? "", Port = s.Port, Enabled = s.Enabled,
            Rules = Own(s.Rules, p => p.Rules, based), Unsolicited = Own(s.Unsolicited, p => p.Unsolicited, based), OnConnect = Own(s.OnConnect, p => p.OnConnect, based),
            State = based == null ? new() : new(based.State)
        };
        foreach (var (k, v) in s.State ?? []) d.State[k] = v ?? "";
        if (d.Rules.Any(r => r is null or { Match: null } or { Reply: null } or { Set: null }) || d.Unsolicited.Any(t => t?.Text == null) || d.OnConnect.Any(t => t == null))
            throw new ArgumentException("a rule or a message is empty.");
        foreach (var r in d.Rules) r.Name ??= "";
        SlotSimulators.Prepare(d);
        return d;
    }

    private static RigState CleanState(RigState s, List<string> bad)
    {
        if (s.Snapshot != null)
        {
            if (!SlotStateStore.IsValidName(s.Snapshot)) bad.Add("state: that isn't the name of a state snapshot.");
            if (s.Files != null || s.Inputs != null || s.Signals != null) bad.Add("state: give the name of a snapshot, or the files, inputs and signals themselves, not both.");
            return s;
        }
        long size = 0;
        foreach (var f in s.Files ?? [])
        {
            if (f?.Path == null || f.Base64 == null || !IsStateFile(f.Path)) { bad.Add($"state: \"{f?.Path}\" isn't a file in the NVRAM or User folder. Write nvram/name or user/name."); continue; }
            size += (long)f.Base64.Length * 3 / 4;
            if (!Convert.TryFromBase64String(f.Base64, new byte[f.Base64.Length], out _)) bad.Add($"state: {f.Path} isn't valid base64.");
        }
        if (size > SlotStateStore.MaxFileBytes) bad.Add($"state: the files can be at most {SlotStateStore.MaxFileBytes / (1024 * 1024)} MB together.");
        foreach (var g in (s.Files ?? []).Where(f => f?.Path != null).GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)) bad.Add($"state: {g.Key} is there twice.");
        foreach (var i in s.Inputs ?? [])
            if (i is not { Kind: "d" or "a" or "s", Value: not null } || !uint.TryParse(i.IpId, System.Globalization.NumberStyles.HexNumber, null, out var ip) || ip is 0 or > 0xFE)
            { bad.Add("state: an input is { \"ipId\": \"03\", \"kind\": \"d\", \"join\": 1, \"value\": \"1\" }, with kind d, a or s."); break; }
        foreach (var x in s.Signals ?? [])
            if (x is not { Kind: "d" or "a" or "s", Value: not null, Name.Length: > 0 }) { bad.Add("state: a signal is { \"name\": \"Power_On\", \"kind\": \"d\", \"value\": \"1\" }, with kind d, a or s."); break; }
        // Two digits in capitals is how a device's IP ID is matched.
        return s with { Inputs = bad.Count > 0 ? s.Inputs : s.Inputs?.Select(i => i with { IpId = Convert.ToUInt32(i.IpId, 16).ToString("X2") }).ToList() };
    }

    /// <summary>Only what a program may write itself: a file in the NVRAM or User folder, or the runtime's <c>nvram.json</c>. Never the slot's settings.</summary>
    internal static bool IsStateFile(string path)
    {
        if (path == "nvram.json") return true;
        var parts = path.Split('/');
        return parts.Length >= 2 && SlotFiles.BrowsableRoots.Contains(parts[0]) && path.Length <= 400 && !path.Any(c => c is '\\' or ':' || char.IsControl(c))
            && parts.All(p => p.Length > 0 && p.Trim(' ', '.').Length > 0);
    }
}
