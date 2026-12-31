using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenVP.Core.Security;

/// <summary>A kind of file in which a person's word counts: "confirmed by", "approved by", "signed off".</summary>
public enum MarkedFile { RoomModel, PowerCycle, RunWithout, Alternatives, KnownGood, Commissioning, Guide }

/// <summary>
/// Signs what a person said yes to, so that a file from somewhere else can't bring such a yes along (docs/confirmations.md). The signature is an HMAC over the whole item (what was
/// confirmed, by whom and when) and its slot, with a key in <c>data/security/marks.key</c> that only this data folder has: it isn't in exports, backups, Git or support bundles.
/// It is looked at whenever a file is read, not when it is imported, so it doesn't matter which way the file came. A mark without a good signature is taken off; the item stays, and
/// says that it came with an import. A file from this same installation still has its signatures, so restoring one keeps them.
/// <para>What was there before marks were signed is signed once, when there is no key yet. The key is written after that: a start that is interrupted begins again, and
/// once there is a key nothing is ever signed without a person again.</para>
/// </summary>
public sealed class HumanMarks
{
    /// <summary>What is said about something whose confirmation didn't count.</summary>
    public const string Look = "Came with an import. Look at it again.";
    private const string Sig = "sig";
    private const int KeyBytes = 32;
    private static readonly object Opening = new();
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    // The properties are read without regard to case, as the files are; a name that is there twice makes the file unreadable instead of ambiguous.
    private static readonly JsonNodeOptions AnyCase = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly byte[] _key;

    private HumanMarks(byte[] key) => _key = key;

    public static string KeyPath(string dataDirectory) => Path.Combine(dataDirectory, "security", "marks.key");

    /// <summary>
    /// The marks of a data folder. Makes the key when there is none, after signing what is already there. Throws IOException or UnauthorizedAccessException when the key can't be read or
    /// saved: going on without it would take every confirmation away, or accept any.
    /// </summary>
    public static HumanMarks Open(string dataDirectory)
    {
        var path = KeyPath(dataDirectory);
        lock (Opening)
        {
            if (File.Exists(path))
            {
                var saved = new byte[KeyBytes];
                if (Convert.TryFromBase64String(File.ReadAllText(path).Trim(), saved, out var n) && n == KeyBytes) return new(saved);
                // Damaged: a new key, and nothing is signed with it, because nobody can tell any more what was confirmed here.
                File.Move(path, path + ".bad", true);
                return Save(path, new(RandomNumberGenerator.GetBytes(KeyBytes)));
            }
            var made = new HumanMarks(RandomNumberGenerator.GetBytes(KeyBytes));
            made.SignWhatIsThere(dataDirectory);
            return Save(path, made);
        }
    }

    private static HumanMarks Save(string path, HumanMarks marks)
    {
        FlightStore.MakePrivate(Path.GetDirectoryName(path)!);
        var how = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        File.Delete(path + ".tmp");
        using (var f = new StreamWriter(new FileStream(path + ".tmp", how))) f.Write(Convert.ToBase64String(marks._key));
        File.Move(path + ".tmp", path, true);
        return marks;
    }

    // ------------------------------------------------------------------ what was confirmed before there was a key

    private void SignWhatIsThere(string data)
    {
        foreach (var dir in Directories(data, "program*"))
            if (int.TryParse(Path.GetFileName(dir)["program".Length..], out var slot))
            {
                SignDevices(Path.Combine(dir, "devices"), slot);
                SignFile(MarkedFile.Guide, Path.Combine(dir, "guide", "guide.json"), slot);
            }
        foreach (var dir in Directories(Path.Combine(data, "snapshots"), "slot*"))
            if (int.TryParse(Path.GetFileName(dir)["slot".Length..], out var slot))
                foreach (var snapshot in Directories(dir, "*")) SignDevices(Path.Combine(snapshot, "devices"), slot);
        foreach (var dir in Directories(Path.Combine(data, "versions"), "slot*"))
            if (int.TryParse(Path.GetFileName(dir)["slot".Length..], out var slot)) SignFile(MarkedFile.KnownGood, Path.Combine(dir, "knowngood.json"), slot);
        foreach (var f in Files(Path.Combine(data, "history", "commissioning"), "slot*.json"))
            if (int.TryParse(Path.GetFileNameWithoutExtension(f)["slot".Length..], out var slot)) SignFile(MarkedFile.Commissioning, f, slot);
        foreach (var f in Files(Path.Combine(data, "playbooks"), "*.json")) Rewrite(f, SignPlaybook);
    }

    private void SignDevices(string dir, int slot)
    {
        SignFile(MarkedFile.RoomModel, Path.Combine(dir, "room.json"), slot);
        SignFile(MarkedFile.PowerCycle, Path.Combine(dir, "devices", "powercycle.json"), slot);
        SignFile(MarkedFile.RunWithout, Path.Combine(dir, "runwithout.json"), slot);
        SignFile(MarkedFile.Alternatives, Path.Combine(dir, "alternatives.json"), slot);
    }

    private void SignFile(MarkedFile kind, string path, int slot) => Rewrite(path, t => Sign(kind, slot, t));

    /// <summary>A file that can't be read, or isn't what it should be, is left as it is: the store it belongs to says so.</summary>
    private static void Rewrite(string path, Func<string, string> sign)
    {
        string was, now;
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 32L * 1024 * 1024) return;
            now = sign(was = File.ReadAllText(path));
        }
        catch (JsonException) { return; }
        if (now == was) return;
        var mode = OperatingSystem.IsWindows() ? default : File.GetUnixFileMode(path);
        File.WriteAllText(path + ".tmp", now, new UTF8Encoding(false));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path + ".tmp", mode);
        File.Move(path + ".tmp", path, true);
    }

    private static IEnumerable<string> Directories(string dir, string pattern) => Directory.Exists(dir) ? Directory.EnumerateDirectories(dir, pattern).ToList() : [];
    private static IEnumerable<string> Files(string dir, string pattern) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, pattern).ToList() : [];

    // ------------------------------------------------------------------ signing and looking

    /// <summary>The file with every mark in it signed. Only for what this installation writes itself. Throws <see cref="JsonException"/> for something else than a JSON object.</summary>
    public string Sign(MarkedFile kind, int slot, string json)
    {
        try
        {
            var root = Parse(json);
            var any = false;
            foreach (var m in Marks(kind, root)) { m.Holder.Remove(Sig); m.Holder[Sig] = Mac(m, slot); any = true; }
            return any ? root.ToJsonString(Pretty) : json;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { throw new JsonException(e.Message, e); }
    }

    /// <summary>
    /// The file as it may be used: marks whose signature isn't right are taken off, and what they were on says <see cref="Look"/>. Always read what this returns, never the text itself.
    /// Throws <see cref="JsonException"/> for something else than a JSON object.
    /// </summary>
    public string Check(MarkedFile kind, int slot, string json, out int dropped)
    {
        dropped = 0;
        try
        {
            var root = Parse(json);
            foreach (var m in Marks(kind, root).ToList())
            {
                var sig = m.Holder[Sig] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
                m.Holder.Remove(Sig);
                if (sig != null && Same(sig, Mac(m, slot))) continue;
                m.Drop();
                dropped++;
            }
            return root.ToJsonString(Pretty);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { throw new JsonException(e.Message, e); }
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json, AnyCase, Lenient) as JsonObject ?? throw new JsonException("It isn't a JSON object.");

    /// <param name="What">Which item: a mark can't be moved to another one.</param>
    /// <param name="Item">All that was said yes to, with the name and the time.</param>
    /// <param name="Holder">Where the signature is: the item, or an object in it.</param>
    /// <param name="Without">What of the item isn't covered, because it has marks of its own.</param>
    private sealed record Mark(string What, JsonObject Item, JsonObject Holder, Action Drop, string? Without = null);

    private string Mac(Mark m, int slot)
    {
        // Without its signature. The file's own values and order are covered, so a later version that writes more doesn't make older signatures wrong.
        var copy = (JsonObject)m.Item.DeepClone();
        if (m.Without != null) copy.Remove(m.Without);
        return Hmac($"{m.What}\n{slot}\n{copy.ToJsonString()}");
    }

    private string Hmac(string text) => Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes("openvp-mark-1\n" + text))).ToLowerInvariant();
    private static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static bool Says(JsonObject o, string name) => o[name] is { } v && v.GetValueKind() != JsonValueKind.False;
    private static IEnumerable<JsonObject> Items(JsonObject root, string list) => (root[list] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

    private static IEnumerable<Mark> Marks(MarkedFile kind, JsonObject root)
    {
        switch (kind)
        {
            case MarkedFile.RoomModel:
                foreach (var r in Items(root, "roles")) if (Origin("room-role:room", r) is { } m) yield return m;
                foreach (var d in Items(root, "devices"))
                {
                    foreach (var r in Items(d, "roles")) if (Origin($"room-role:{d["id"]}", r) is { } m) yield return m;
                    if (Origin("room-device", d, "roles") is { } x) yield return x;
                }
                break;
            case MarkedFile.PowerCycle: foreach (var m in Named("power-cycle", root, "devices", "approvedBy", "approvedAt")) yield return m; break;
            case MarkedFile.RunWithout: foreach (var m in Named("run-without", root, "modes", "approvedBy", "approvedAt")) yield return m; break;
            case MarkedFile.Alternatives: foreach (var m in Named("alternative", root, "alternatives", "confirmedBy", "confirmedAt")) yield return m; break;
            case MarkedFile.KnownGood:
                if (root["mark"] is JsonObject good) yield return new("known-good", good, good, () => root.Remove("mark"));
                break;
            case MarkedFile.Commissioning:
                // All of it: a sign-off rests on what was seen, so that counts as little from elsewhere as the sign-off itself.
                if (new[] { "decisions", "signOffs", "proofs" }.Any(n => root[n] is JsonObject { Count: > 0 } or JsonArray { Count: > 0 }) || Says(root, "recording"))
                    yield return new("commissioning", root, root, () => { foreach (var n in new[] { "decisions", "signOffs", "proofs", "recording", "started", "startedBy" }) root.Remove(n); });
                break;
            case MarkedFile.Guide:
                if (Says(root, "shown")) yield return new("guide", root, root, () => root["shown"] = false);
                break;
        }

        static Mark? Origin(string what, JsonObject item, string? without = null) => item["origin"] is not JsonObject o || !Says(o, "confirmed") ? null
            : new(what, item, o, () =>
            {
                foreach (var n in new[] { "confirmed", "confirmedBy", "confirmedAt" }) o.Remove(n);
                var why = (o["evidence"] as JsonArray)?.Where(e => e?.GetValueKind() == JsonValueKind.String).Select(e => e!.GetValue<string>()).Where(e => e != Look) ?? [];
                o["evidence"] = new JsonArray([JsonValue.Create(Look), .. why.Select(e => (JsonNode?)JsonValue.Create(e))]);
            }, without);

        static IEnumerable<Mark> Named(string what, JsonObject root, string list, string by, string at) =>
            Items(root, list).Where(i => Says(i, by)).Select(i => new Mark(what, i, i, () => { i.Remove(by); i.Remove(at); i["imported"] = true; }));
    }

    // ------------------------------------------------------------------ playbooks: text that people write, so it is signed as it stands, in a comment at the end

    private const string Approved = "// approved here ";

    /// <summary>The playbook's text with a last line that says it was saved here. Older versions of OpenVP read it as a comment.</summary>
    public string SignPlaybook(string text)
    {
        var body = Split(text).Body;
        var at = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        return $"{body}\n{Approved}{at} {Hmac($"playbook\n0\n{at}\n{body}")}\n";
    }

    /// <summary>The playbook without that line.</summary>
    internal static string PlaybookOf(string text) => Split(text).Body;
    /// <summary>What that line can add to a file.</summary>
    internal const int PlaybookExtra = 200;

    /// <summary>Whether this installation saved the playbook as it is.</summary>
    public bool IsPlaybookFromHere(string text)
    {
        var (body, at, sig) = Split(text);
        return sig != null && Same(sig, Hmac($"playbook\n0\n{at}\n{body}"));
    }

    private static (string Body, string? At, string? Sig) Split(string text)
    {
        text = text.TrimEnd();
        var line = text.LastIndexOf('\n');
        if (line < 0 || !text.AsSpan(line + 1).StartsWith(Approved)) return (text, null, null);
        var parts = text[(line + 1 + Approved.Length)..].Split(' ');
        return parts.Length == 2 ? (text[..line].TrimEnd(), parts[0], parts[1]) : (text[..line].TrimEnd(), null, null);
    }
}
