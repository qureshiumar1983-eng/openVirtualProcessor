using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVP.Core.Photos;

namespace OpenVP.Core.Guides;

/// <summary>Someone else changed the guide since the caller read it, or it is being made.</summary>
public sealed class GuideConflictException(string message) : Exception(message);

/// <summary>One part of a guide, such as "Change the volume". What OpenVP wrote and what a person made of it are kept apart, so writing it again never loses an edit.</summary>
/// <param name="Id">One of <see cref="GuideWriter.Ids"/>.</param>
/// <param name="Auto">What OpenVP wrote last; empty when it doesn't know.</param>
/// <param name="Note">For whoever edits it: what OpenVP couldn't find out. Never shown to guests.</param>
/// <param name="AutoPhoto">The picture of the panel OpenVP took for it.</param>
/// <param name="Title">A person's own title; null for the usual one.</param>
/// <param name="Text">A person's own text; null for <paramref name="Auto"/>.</param>
/// <param name="Photo">A person's choice: a photo's id, "" for none, or null for <paramref name="AutoPhoto"/>.</param>
/// <param name="AutoChanged">OpenVP would write it differently since the person wrote theirs.</param>
public sealed record GuidePart(string Id, string Auto = "", string? Note = null, string? AutoPhoto = null, string? Title = null, string? Text = null, string? Photo = null, bool Hidden = false, bool AutoChanged = false)
{
    [JsonIgnore] public string ShownTitle => Title ?? GuideWriter.TitleOf(Id);
    [JsonIgnore] public string ShownText => Text ?? Auto;
    [JsonIgnore] public string? ShownPhoto => Photo == null ? AutoPhoto : Photo.Length == 0 ? null : Photo;
    /// <summary>Whether a guest gets to see it.</summary>
    [JsonIgnore] public bool Visible => !Hidden && ShownText.Length > 0;
}

/// <summary>What one person changed in a part. Everything is as it will be; null text or title: OpenVP's own.</summary>
public sealed record GuideEdit(string Id, string? Title, string? Text, string? Photo, bool Hidden);

/// <param name="Shown">On the page behind the room's QR code. Only a person turns it on.</param>
/// <param name="Program">The program it was made for, by the SHA-256 of its file; null when that wasn't known.</param>
/// <param name="Made">The pictures OpenVP took, with their versions: one that a person replaced since is theirs.</param>
public sealed record RoomGuide(long Revision, IReadOnlyList<GuidePart> Parts, DateTimeOffset MadeAt, string MadeBy, string? Program = null, string? ProgramName = null,
    bool Shown = false, DateTimeOffset? EditedAt = null, string? EditedBy = null, string? PictureProblem = null, IReadOnlyDictionary<string, string>? Made = null)
{
    public const int MaxTitle = 100, MaxText = 3000, MaxFileBytes = 512 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a guide's file, wherever it came from: known parts only, nothing endless. Throws <see cref="JsonException"/>.</summary>
    public static RoomGuide FromJson(string json)
    {
        var g = JsonSerializer.Deserialize<RoomGuide>(json, Json) ?? throw new JsonException("It is empty.");
        try
        {
            var parts = (g.Parts ?? []).Where(p => p != null && GuideWriter.Ids.Contains(p.Id)).DistinctBy(p => p.Id)
                .Select(p => p with { Auto = Text(p.Auto) ?? "", Note = Text(p.Note), Title = Line(p.Title), Text = Text(p.Text), Photo = Id(p.Photo), AutoPhoto = PhotoStore.IsValidId(p.AutoPhoto) ? p.AutoPhoto : null }).ToList();
            return g with
            {
                Parts = parts, MadeBy = g.MadeBy ?? "", Revision = Math.Max(1, g.Revision),
                Made = g.Made?.Where(m => PhotoStore.IsValidId(m.Key) && m.Value != null).Take(GuideService.MaxPictures).ToDictionary(m => m.Key, m => m.Value)
            };
        }
        catch (ArgumentException e) { throw new JsonException(e.Message); }
    }

    /// <summary>A person's text: lines are kept, other control characters aren't text. Throws <see cref="ArgumentException"/>.</summary>
    internal static string? Text(string? s)
    {
        if (s == null) return null;
        s = s.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (s.Length > MaxText) throw new ArgumentException($"A text can be at most {MaxText} characters.");
        return s.Any(c => char.IsControl(c) && c != '\n') ? throw new ArgumentException("A text can't have control characters.") : s;
    }
    internal static string? Line(string? s) => s == null || s.Trim() is not { Length: > 0 } t ? null : t.Length > MaxTitle ? throw new ArgumentException($"A title can be at most {MaxTitle} characters.") : t.Any(char.IsControl) ? throw new ArgumentException("A title is one line of text.") : t;
    internal static string? Id(string? s) => string.IsNullOrEmpty(s) || PhotoStore.IsValidId(s) ? s : throw new ArgumentException("That isn't the name of a photo.");
}

/// <summary>The guides' files: <c>guide/guide.json</c> in the slot's folder.</summary>
internal static class GuideFile
{
    public static string PathOf(string slotFolder) => Path.Combine(slotFolder, "guide", "guide.json");

    public static (RoomGuide? Guide, string? Problem, bool Damaged) Load(string path, Security.HumanMarks marks, int slot)
    {
        try
        {
            var f = new FileInfo(path);
            if (!f.Exists) return (null, null, false);
            if (f.Length > RoomGuide.MaxFileBytes) throw new JsonException("It is too large.");
            // Only a person here puts it on the page behind the QR code.
            var g = RoomGuide.FromJson(marks.Check(Security.MarkedFile.Guide, slot, File.ReadAllText(path), out var dropped));
            return (g, dropped == 0 ? null : "This guide came with an import, so it isn't on the help page. Look at it again, then show it.", false);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException) { return (null, $"The saved guide couldn't be read. Making a new one keeps the old file as guide.json.bad. ({e.Message})", true); }
    }

    public static void Save(string path, RoomGuide g, bool keepBad, Security.HumanMarks marks, int slot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (keepBad && File.Exists(path)) File.Move(path, path + ".bad", true);
        File.WriteAllText(path + ".tmp", marks.Sign(Security.MarkedFile.Guide, slot, g.ToJson()), new UTF8Encoding(false));
        File.Move(path + ".tmp", path, true);
    }
}
