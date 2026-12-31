using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Learning;
using OpenVP.Core.Ops;
using OpenVP.Core.Rigs;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Repro;

/// <summary>A reproduction that can't be read, made or run. The message is for a person.</summary>
public sealed class ReproException(string message) : Exception(message);

public sealed record ReproBlob(string Name, string Base64);

/// <param name="Version">The kept version it was, on the OpenVP it ran on.</param>
/// <param name="Files">The program first, then what belongs with it; empty when it was left out.</param>
public sealed record ReproProgram(string? Name, string? File, string? Sha256, string? Version, IReadOnlyList<ReproBlob> Files);

/// <summary>How a test failed.</summary>
public sealed record ReproFailure(string Test, string Status, string Phase, int Step, string Kind, string Message, string? Expected, string? Actual)
{
    /// <summary>Stands for the suite's own clean-up.</summary>
    public const string Teardown = "(clean-up)";

    public string Where => Step > 0 ? $"“{Test}”, {(Phase is "setup" or "teardown" ? Phase + " " : "")}step {Step}{(Kind.Length > 0 ? $" ({Kind})" : "")}" : $"“{Test}”";
    public bool SameAs(ReproFailure o) => Test == o.Test && Phase == o.Phase && Step == o.Step && Kind == o.Kind;

    public static IReadOnlyList<ReproFailure> Of(SuiteResult r)
    {
        static ReproFailure F(string test, string status, FailedStep? f) => new(test, status, f?.Phase ?? "", f?.Index ?? 0, f?.Kind ?? "", f?.Message ?? "", Shown(f?.Expected), Shown(f?.Actual));
        static string? Shown(object? o) => o == null ? null : Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture) is { Length: > 400 } s ? s[..400] : Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture);
        return r.Tests.Where(t => t.Status is TestStatus.Fail or TestStatus.Error).Select(t => F(t.Name, t.Status, t.Failure))
            .Concat((r.TeardownFailures ?? []).Select(t => F(t.Test ?? Teardown, TestStatus.Fail, t.Failure with { Phase = "teardown" }))).ToList();
    }
}

/// <summary>What went over one COM port or connection. Times are milliseconds from the start of the check, negative before it. U+E000 stands for a password.</summary>
public sealed record ReproTraffic(string Kind, string Target, IReadOnlyList<ReproLine> Lines);
public sealed record ReproLine(double T, string Dir, string Text, string? Connection = null, string? Origin = null);

/// <summary>Something a person at a panel, or a program at the other end of an EISC, sent while the check ran.</summary>
public sealed record ReproInput(double T, string IpId, uint SmartObject, string Kind, uint Join, string Value, bool Eisc = false);

/// <summary>
/// One failed room check in one file (docs/reproduce.md): the program, what the room was like when the check began, what went to and came from its devices, and how it failed.
/// <see cref="ReproRunner"/> plays it again, away from any room. Passwords that are known or can be recognised are taken out when it is made (<see cref="RunWitness"/>).
/// </summary>
public sealed record ReproFile
{
    public const int CurrentFormat = 1;
    public const long MaxBytes = 300L * 1024 * 1024, MaxProgramBytes = 150L * 1024 * 1024, MaxPanelBytes = 40L * 1024 * 1024;
    public const string Suffix = ".openvp-repro.json";
    /// <summary>To show with every file.</summary>
    public const string Warning = "This file holds the program, its saved files and what went to and from the devices. Passwords that OpenVP knows or can recognise were replaced, but others may be in it, also inside the program. Look through it before you give it to anyone.";

    [JsonPropertyName("openvpRepro")] public int Format { get; init; }
    public string About { get; init; } = Warning;
    /// <summary>The run's id.</summary>
    public string Id { get; init; } = "";
    public int Slot { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Why the check was red, in a sentence.</summary>
    public string Reason { get; init; } = "";
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset Finished { get; init; }
    public string? OpenVpVersion { get; init; }
    public ReproProgram Program { get; init; } = new(null, null, null, null, []);
    /// <summary>The check's suite as JSON text.</summary>
    public string Suite { get; init; } = "";
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> ExcludeTags { get; init; } = [];
    public int TimeoutSeconds { get; init; } = RoomCheck.DefaultTimeoutSeconds;
    public IReadOnlyList<ReproFailure> Failures { get; init; } = [];
    /// <summary>The room when the check began, as a test rig without its program.</summary>
    public JsonElement Rig { get; init; }
    /// <summary>The slot's panel projects as OpenVP keeps them; only when the suite uses a panel.</summary>
    public IReadOnlyList<ReproBlob> Panels { get; init; } = [];
    public IReadOnlyList<ReproTraffic> Traffic { get; init; } = [];
    /// <summary>Connections that were open when the check began.</summary>
    public IReadOnlyList<string> Connected { get; init; } = [];
    public IReadOnlyList<ReproInput> Inputs { get; init; } = [];
    /// <summary>How many different passwords were taken out.</summary>
    public int Hidden { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = [];

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, Json);

    /// <summary>Reads a file and checks all of it. Throws <see cref="ReproException"/>.</summary>
    public static ReproFile Parse(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > MaxBytes) throw new ReproException($"The file is too big: at most {MaxBytes / (1024 * 1024)} MB.");
        if (utf8.StartsWith("\uFEFF"u8)) utf8 = utf8[3..];
        ReproFile? f;
        try { f = JsonSerializer.Deserialize<ReproFile>(utf8, Json); }
        catch (Exception e) when (e is JsonException or NotSupportedException) { throw new ReproException($"The file can't be read: {e.Message}"); }
        if (f == null || f.Format == 0) throw new ReproException("This isn't a reproduction of a failed check: such a file has \"openvpRepro\": 1.");
        if (f.Format != CurrentFormat) throw new ReproException($"This file has format {f.Format}; this OpenVP reads format {CurrentFormat}.");
        if (f.Slot is < 1 or > 99) throw new ReproException("The file names no slot.");
        static List<T> All<T>(IReadOnlyList<T>? l) where T : class => l?.Where(x => x != null).ToList() ?? [];
        var p = f.Program ?? new(null, null, null, null, []);
        f = f with
        {
            Name = Cut(f.Name ?? "", 80), Reason = Cut(f.Reason ?? "", 1000), Suite = f.Suite ?? "", Program = p with { Files = All(p.Files) }, Tags = All(f.Tags), ExcludeTags = All(f.ExcludeTags), Panels = All(f.Panels), Connected = All(f.Connected).Take(100).ToList(),
            Failures = All(f.Failures), Inputs = All(f.Inputs), Notes = All(f.Notes), Traffic = All(f.Traffic).Select(t => t with { Kind = t.Kind ?? "", Target = t.Target ?? "", Lines = All(t.Lines) }).ToList(),
            TimeoutSeconds = Math.Clamp(f.TimeoutSeconds, 1, RoomCheck.MaxTimeoutSeconds)
        };
        foreach (var b in f.Program.Files.Concat(f.Panels)) if (string.IsNullOrWhiteSpace(b.Name) || b.Base64 == null) throw new ReproException("A file in it has no name or no contents.");
        if (f.Traffic.Any(t => t.Kind is not ("com" or "tcp" or "udp") || t.Target.Length is 0 or > 200 || t.Lines.Any(l => l.Text == null || l.Dir is not ("tx" or "rx") || !double.IsFinite(l.T))))
            throw new ReproException("The device traffic in the file can't be read.");
        if (f.Inputs.Any(i => i is not { Kind: "d" or "a" or "s", Value: not null, Join: > 0 } || !double.IsFinite(i.T) || !uint.TryParse(i.IpId, System.Globalization.NumberStyles.HexNumber, null, out _))) throw new ReproException("The inputs in the file can't be read.");
        f.ReadSuite();
        f.ReadRig();
        return f;
    }

    internal static string Cut(string s, int max) => s.Length > max ? s[..max] : s;

    /// <summary>The suite as the check ran it.</summary>
    public TestSuite ReadSuite()
    {
        try { return RoomCheckStore.SuiteOf(new RoomCheck { Suite = Suite, Tags = Tags, ExcludeTags = ExcludeTags }); }
        catch (ArgumentException e) { throw new ReproException($"The test suite in the file can't be used: {e.Message}"); }
    }

    public TestRig ReadRig()
    {
        try { return Rig.ValueKind == JsonValueKind.Object ? TestRig.Parse(Rig.GetRawText()) : throw new ReproException("The file doesn't say what the room was like."); }
        catch (RigException e) { throw new ReproException($"The room in the file can't be used: {e.Message}"); }
    }

    /// <summary>The program and what belongs with it, or null when it isn't in the file.</summary>
    public IReadOnlyList<(string Name, byte[] Data)>? ProgramFiles() => Program.Files.Count == 0 ? null : Decode(Program.Files);

    internal static IReadOnlyList<(string Name, byte[] Data)> Decode(IReadOnlyList<ReproBlob> files)
    {
        try { return files.Select(f => (f.Name, Convert.FromBase64String(f.Base64))).ToList(); }
        catch (FormatException) { throw new ReproException("A file in it is damaged."); }
    }

    internal TrafficLog Log(ReproTraffic t) => new(t.Kind, t.Target, t.Lines.OrderBy(l => l.T).Select(l => new TrafficLine(l.T, l.Dir == "tx" ? TrafficDir.Tx : TrafficDir.Rx, l.Text, l.Connection ?? "", l.Origin ?? "")).ToList(), true, []);
}
