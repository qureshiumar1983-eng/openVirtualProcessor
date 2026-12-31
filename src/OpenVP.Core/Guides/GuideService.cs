using OpenVP.Core.Ops;
using OpenVP.Core.Photos;
using OpenVP.Core.Reports;
using OpenVP.Core.RoomHelp;
using OpenVP.Core.Rooms;
using OpenVP.Core.Testing;
using System.Text.Json;

namespace OpenVP.Core.Guides;

/// <param name="Outdated">Why the guide may be wrong now; empty when nothing says so.</param>
public sealed record GuideState(int Slot, RoomGuide? Guide, string? Problem, IReadOnlyList<string> Outdated);

/// <summary>
/// The how-to guides of the rooms (docs/room-guide.md): written from the confirmed room model with real pictures of the touch panel, edited by people, printed and shown behind the
/// room's QR code. Making one again keeps every edit. One per slot, kept in the slot's folder. Safe to use from several threads; not for a slot's thread.
/// </summary>
public sealed class GuideService(Processor processor, RoomModels rooms, PhotoLibrary photos, Func<int, string> nameOf, Func<DateTimeOffset>? clock = null)
{
    /// <summary>Pictures of the panel in one guide: one for each page that is used.</summary>
    public const int MaxPictures = 6;
    public const string By = "OpenVP";

    private sealed class Entry { public readonly object Gate = new(); public readonly SemaphoreSlim Making = new(1, 1); public bool Read; public RoomGuide? Guide; public string? Problem; public bool Damaged; }
    private readonly Security.HumanMarks _marks = Security.HumanMarks.Open(processor.DataDirectory);
    private readonly Entry[] _slots = processor.Slots.Select(_ => new Entry()).ToArray();
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);

    private string FileOf(int slot) => GuideFile.PathOf(DataLayout.SlotFolder(processor.DataDirectory, slot));

    private Entry Open(int slot)
    {
        var e = _slots[processor.Slot(slot).Number - 1];
        lock (e.Gate) if (!e.Read) { (e.Guide, e.Problem, e.Damaged) = GuideFile.Load(FileOf(slot), _marks, slot); e.Read = true; }
        return e;
    }

    /// <summary>After an import: reads the file again when it is next needed.</summary>
    public void Reload(int slot) { var e = _slots[slot - 1]; lock (e.Gate) e.Read = false; }

    public RoomGuide? Get(int slot) { var e = Open(slot); lock (e.Gate) return e.Guide; }

    /// <summary>The guide and whether it still fits the room. Reads the program's file and the panel's when they are new.</summary>
    public GuideState State(int slot)
    {
        var e = Open(slot);
        RoomGuide? g; string? problem;
        lock (e.Gate) (g, problem) = (e.Guide, e.Problem);
        var why = new List<string>();
        if (g != null && processor.Slot(slot) is { Runtime: not null } s)
        {
            if (OtherProgram(slot, g)) why.Add("Another program was loaded since the guide was made.");
            var now = GuideWriter.Write(s, rooms.Get(slot));
            if (now.Any(n => n.Text != (g.Parts.FirstOrDefault(p => p.Id == n.Id)?.Auto ?? ""))) why.Add("The room model or the panel says something else now.");
        }
        return new(slot, g, problem, why);
    }

    private bool OtherProgram(int slot, RoomGuide g) => processor.Slot(slot) is { Runtime: not null } s && g.Program != null && ProgramHash.Of(s.ProgramPath) is { } sha && sha != g.Program;

    /// <summary>
    /// Writes the guide, or writes it again: titles, texts, pictures and hidden parts that a person chose stay. Throws <see cref="ArgumentException"/> when there is nothing to
    /// write from, <see cref="GuideConflictException"/> while it is being made already, or what the disk says.
    /// </summary>
    /// <param name="person">False for a program or an assistant: then a guide that strangers see is taken off the QR page until a person has looked at it.</param>
    /// <param name="take">Takes the pictures, or null for none.</param>
    public async Task<RoomGuide> Make(int slot, string by, bool person, Func<PictureRequest, CancellationToken, Task<PictureResult>>? take, CancellationToken cancel = default)
    {
        var e = Open(slot);
        var s = processor.Slot(slot);
        if (s.Runtime == null) throw new ArgumentException("No program is loaded in this slot, so there is nothing to write a guide from.");
        if (!e.Making.Wait(0, CancellationToken.None)) throw new GuideConflictException("The guide is being made already. Wait a moment.");
        try
        {
            var (sha, name) = (ProgramHash.Of(s.ProgramPath), s.Runtime.ProgramName);
            var written = GuideWriter.Write(s, rooms.Get(slot));
            if (written.All(w => w.Text.Length == 0)) throw new ArgumentException("Nobody has confirmed yet how this room is worked. Confirm in the room model how it is turned on, what can be chosen and how the volume is changed, then make the guide.");

            var taken = new Dictionary<string, byte[]>();
            var ids = new Dictionary<(uint, int), string>();
            string? problem = null;
            foreach (var at in written.Select(w => w.Picture).OfType<(uint IpId, int Page)>().Distinct().Take(MaxPictures))
            {
                if (problem != null) break;
                PictureResult r;
                try { r = take == null ? new(null, "pictures aren't available.") : await take(new PictureRequest(slot, at.IpId, at.Page < 0 ? null : (at.Page + 1).ToString()), cancel).ConfigureAwait(false); }
                catch (Exception x) when (x is not OperationCanceledException) { r = new(null, x.Message); }
                if (r.Image == null) problem = r.Problem ?? "the picture couldn't be taken.";
                else taken[ids[at] = $"guide-{at.IpId:x2}-{at.Page + 1}"] = r.Image;
            }
            cancel.ThrowIfCancellationRequested();

            lock (e.Gate)
            {
                var old = e.Guide;
                var store = photos.Slot(slot);
                bool Ours(string id) => store.Get(id) is not { } p || (old?.Made?.GetValueOrDefault(id) == p.Version);
                var made = new Dictionary<string, string>();
                foreach (var (id, image) in taken)
                    try { if (Ours(id)) made[id] = store.Save(id, image, By, "The touch panel").Version; }
                    catch (PhotoException x) { problem = x.Message; }
                // When no picture could be taken, the ones there are stay.
                var parts = written.Select(w =>
                {
                    var was = old?.Parts.FirstOrDefault(p => p.Id == w.Id) ?? new GuidePart(w.Id);
                    var photo = w.Picture is { } at ? ids.GetValueOrDefault(at) ?? (problem != null ? was.AutoPhoto : null) : null;
                    return was with { Auto = w.Text, Note = w.Note, AutoPhoto = photo != null && store.Get(photo) != null ? photo : null, AutoChanged = was.Text != null && (was.AutoChanged || was.Auto != w.Text) };
                }).ToList();
                foreach (var (id, version) in old?.Made ?? new Dictionary<string, string>())
                    if (!made.ContainsKey(id) && Ours(id) && store.Get(id) != null)
                    {
                        if (parts.Any(p => p.AutoPhoto == id || p.Photo == id)) made[id] = version; else store.Delete(id);
                    }
                var g = new RoomGuide((old?.Revision ?? 0) + 1, parts, _clock(), by, sha, name, old?.Shown == true && person, old?.EditedAt, old?.EditedBy, problem, made);
                Save(slot, e, g);
                return g;
            }
        }
        finally { e.Making.Release(); }
    }

    /// <summary>Takes over what a person wrote. Parts that aren't named stay. Throws <see cref="ArgumentException"/>, or <see cref="GuideConflictException"/> when the revision is out of date.</summary>
    public RoomGuide Edit(int slot, long revision, IReadOnlyList<GuideEdit> edits, string by, bool person) => Change(slot, revision, g =>
    {
        var parts = g.Parts.ToList();
        foreach (var x in edits)
        {
            var i = parts.FindIndex(p => p.Id == x.Id);
            if (i < 0) throw new ArgumentException($"The guide has no part \"{x.Id}\". It has: {string.Join(", ", parts.Select(p => p.Id))}.");
            var was = parts[i];
            var (title, text) = (RoomGuide.Line(x.Title), RoomGuide.Text(x.Text));
            // What is the same as OpenVP's own isn't an edit, so it goes along with the room.
            if (title == GuideWriter.TitleOf(x.Id)) title = null;
            if (text == was.Auto) text = null;
            parts[i] = was with { Title = title, Text = text, Photo = RoomGuide.Id(x.Photo), Hidden = x.Hidden, AutoChanged = text != null && text == was.Text && was.AutoChanged };
        }
        return parts.SequenceEqual(g.Parts) ? g : g with { Parts = parts, EditedAt = _clock(), EditedBy = by, Shown = g.Shown && person };
    });

    /// <summary>Whether the page behind the QR code has it. Callers only pass on "yes" from a person.</summary>
    public RoomGuide Show(int slot, bool shown) => Change(slot, null, g => g with { Shown = shown });

    private RoomGuide Change(int slot, long? revision, Func<RoomGuide, RoomGuide> change)
    {
        var e = Open(slot);
        lock (e.Gate)
        {
            if (e.Guide is not { } old) throw new KeyNotFoundException("This room has no guide yet.");
            if (revision is { } r && r != old.Revision) throw new GuideConflictException("Someone else changed the guide meanwhile. Load it again and redo the change.");
            var next = change(old);
            if (next == old) return old;
            Save(slot, e, next with { Revision = old.Revision + 1 });
            return e.Guide!;
        }
    }

    private void Save(int slot, Entry e, RoomGuide g)
    {
        GuideFile.Save(FileOf(slot), g, e.Damaged, _marks, slot);
        (e.Guide, e.Problem, e.Damaged) = (g, null, false);
    }

    /// <summary>Removes the guide and the pictures OpenVP took for it. A person's photos stay.</summary>
    public bool Delete(int slot)
    {
        var e = Open(slot);
        lock (e.Gate)
        {
            if (e.Guide is not { } g) return false;
            File.Delete(FileOf(slot));
            e.Guide = null;
            foreach (var (id, version) in g.Made ?? new Dictionary<string, string>()) if (photos.Slot(slot).Get(id)?.Version == version) photos.Slot(slot).Delete(id);
            return true;
        }
    }

    /// <summary>For <see cref="PhotoLibrary.AddUses"/>.</summary>
    public IEnumerable<PhotoUse> Uses() => processor.Slots.SelectMany(s => (Get(s.Number)?.Parts ?? []).Where(p => p.ShownPhoto != null).Select(p => new PhotoUse(p.ShownPhoto!, s.Number, $"Guide of slot {s.Number}, “{p.ShownTitle}”")));

    // ------------------------------------------------------------------ for guests

    public const string OutdatedNote = "Something in this room was changed since this was written, so some of it may be different.";

    /// <summary>The guide as one page to print, or null when there is none. It needs nothing else, and has no scripts.</summary>
    public string? Print(int slot)
    {
        if (State(slot) is not { Guide: { } g } state) return null;
        var h = new HtmlReport("How to use this room", nameOf(slot));
        if (state.Outdated.Count > 0) h.Note(OutdatedNote);
        var seen = new HashSet<string>();
        foreach (var p in g.Parts.Where(p => p.Visible))
        {
            h.Heading(p.ShownTitle);
            foreach (var line in p.ShownText.Split('\n')) h.Text(line);
            if (p.ShownPhoto is { } id && seen.Add(id) && photos.Read(slot, id) is { } x) h.Picture(x.Data, x.Photo.Caption.Length > 0 ? x.Photo.Caption : p.ShownTitle);
        }
        return h.Build();
    }

    /// <summary>What the QR page shows, or null: only a guide that a person turned on there. Cheap enough for every call.</summary>
    internal (IReadOnlyList<GuidePart> Parts, bool Outdated)? Public(int slot) =>
        Get(slot) is { Shown: true } g && g.Parts.Where(p => p.Visible).ToList() is { Count: > 0 } parts ? (parts, OtherProgram(slot, g)) : null;
}

/// <summary>"How to use this room" on the page behind the QR code, once a person turned it on.</summary>
public sealed class RoomHelpGuide(GuideService guides, PhotoLibrary photos) : IRoomHelpSection, IRoomHelpPictures
{
    public string Id => "guide";
    public int Order => 30;
    public IReadOnlyDictionary<string, RoomHelpLimit> Actions { get; } = new Dictionary<string, RoomHelpLimit>();
    public object Do(RoomHelpVisit visit, string action, JsonElement body) => throw RoomHelpRefused.Bad();
    public bool Shows(RoomHelpVisit visit, string id) => guides.Public(visit.Slot)?.Parts.Any(p => p.ShownPhoto == id) == true;

    public object? Read(RoomHelpVisit visit) => guides.Public(visit.Slot) is not { } g ? null : new
    {
        note = g.Outdated ? GuideService.OutdatedNote : null,
        parts = g.Parts.Select(p => new { title = p.ShownTitle, text = p.ShownText, photo = photos.Find(visit.Slot, p.ShownPhoto) is { } x ? new { id = x.Id, caption = x.Caption, width = x.Width, height = x.Height } : null }).ToList()
    };
}
