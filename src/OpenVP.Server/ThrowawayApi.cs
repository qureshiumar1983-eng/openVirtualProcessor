using System.Text.Json;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Testing;

namespace OpenVP.Server;

/// <summary>What the features that try programs in throwaway processors ask of a caller: which program, which suite. Every message is for the caller.</summary>
public sealed class ThrowawayInputs(OpsServices ops, RoomCheckStore checks, RecordingStore recordings)
{
    /// <summary>A kept version by its id, or the program that is loaded (null or <c>loaded</c>).</summary>
    public SideProgram Program(int slot, string? version)
    {
        version = Blank(version);
        if (version is null or "loaded")
        {
            if (!ops.Processor.IsValidSlot(slot) || ops.Processor.Slot(slot).Runtime == null) throw new ArgumentException("The slot has no program loaded.");
            return new SideProgram($"the program loaded now, {ops.Processor.Slot(slot).Runtime?.ProgramName}", null, DeployEndpoints.Program(ops, slot, null));
        }
        var v = ops.Versions.Get(slot, version);
        return v != null && ops.Versions.ReadFiles(slot, version) is { } files ? new SideProgram($"{v.Name} ({v.Id[..7]})", v.Id, files) : throw new KeyNotFoundException("There's no such version, or its files are gone.");
    }

    /// <summary>A saved room check, or a suite's JSON, one of the two. The caller must have the permissions its steps need.</summary>
    public (string Name, TestSuite Suite, int? TimeoutSeconds) Suite(int slot, string? checkId, string? suite)
    {
        var check = Blank(checkId) is { } id ? checks.Get(slot, id) ?? throw new KeyNotFoundException("There's no such room check.") : null;
        var s = check != null ? RoomCheckStore.SuiteOf(check) : RoomCheckStore.ParseSuite(suite);
        if (RoomCheckApi.Missing(RoomCheckStore.RequiredPermissions(s)) is { } perm) throw new UnauthorizedAccessException($"That test suite needs the {perm} permission, which you don't have.");
        return (check?.Name ?? s.Name, s, check?.TimeoutSeconds);
    }

    public Recording Recording(int slot, string id) => recordings.Load(slot, id.Trim()) ?? throw new KeyNotFoundException("There's no such recording.");

    public static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>Runs an endpoint's work and turns what <see cref="Program"/> and the services throw into an answer.</summary>
    public static IResult Try(Func<IResult> work)
    {
        static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
        try { return work(); }
        catch (ArgumentException e) { return Error(400, e.Message); }
        catch (UnauthorizedAccessException e) { return Error(403, e.Message); }
        catch (KeyNotFoundException e) { return Error(404, e.Message); }
        catch (InvalidOperationException e) { return Error(409, e.Message); }
        catch (IOException e) { return Error(500, e.Message); }
    }
}

/// <summary>A JSON body, read strictly: a value of the wrong type is an <see cref="ArgumentException"/>, not a default.</summary>
internal readonly struct BodyReader
{
    private readonly JsonElement _body;
    public BodyReader(JsonElement body) => _body = body.ValueKind == JsonValueKind.Object ? body : throw new ArgumentException("Send a JSON object.");

    private JsonElement? Get(string k, params JsonValueKind[] kinds) => !_body.TryGetProperty(k, out var v) || v.ValueKind == JsonValueKind.Null ? null
        : kinds.Contains(v.ValueKind) ? v : throw new ArgumentException($"{k} has the wrong type.");
    public string? Text(string k) => Get(k, JsonValueKind.String)?.GetString();
    public int? Whole(string k) => Get(k, JsonValueKind.Number) is not { } v ? null : v.TryGetInt32(out var i) ? i : throw new ArgumentException($"{k} must be a whole number.");
    public bool Flag(string k) => Get(k, JsonValueKind.True, JsonValueKind.False)?.GetBoolean() == true;
    /// <summary>A suite: the JSON itself, or as text.</summary>
    public string? Json(string k) => Get(k, JsonValueKind.String, JsonValueKind.Object) is { } s ? s.ValueKind == JsonValueKind.String ? s.GetString() : s.GetRawText() : null;
    public string[] Texts(string k) => Get(k, JsonValueKind.Array) is not { } a ? []
        : a.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : throw new ArgumentException($"{k} is a list of texts.")).ToArray();
}
