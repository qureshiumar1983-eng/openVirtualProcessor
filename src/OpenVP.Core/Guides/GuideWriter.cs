using OpenVP.Core.RoomHelp;
using OpenVP.Core.Rooms;

namespace OpenVP.Core.Guides;

/// <param name="Button">What the person sees on the panel.</param>
/// <param name="Page">The number of the panel's page it is on.</param>
internal sealed record PanelButton(string Button, uint IpId, int Page, bool Slider);

/// <summary>A part as it was just written.</summary>
/// <param name="Picture">The page of the panel that shows the buttons it names; page -1 is the panel as it starts.</param>
internal sealed record WrittenPart(string Id, string Text, string? Note, (uint IpId, int Page)? Picture);

/// <summary>
/// Writes a room's guide from what a person confirmed in the room model, with the words that are on the panel's buttons. Fixed sentences, nothing guessed: what the
/// model doesn't say isn't in the guide, and the note says so. No signal names: a label that looks like one isn't used.
/// </summary>
internal static class GuideWriter
{
    public static readonly IReadOnlyList<string> Ids = ["on", "present", "source", "volume", "call", "off", "more"];

    public static string TitleOf(string id) => id switch
    {
        "on" => "Turn the room on", "present" => "Show your laptop", "source" => "Change what is on the screen", "volume" => "Change the volume", "call" => "Make a call",
        "off" => "When you leave", _ => "Good to know"
    };

    private static readonly HashSet<string> Laptop = ["laptop", "notebook", "hdmi", "usb", "usbc", "vga", "displayport", "dp", "byod", "wireless", "present", "presentation", "guest"];
    private static readonly HashSet<string> Call = ["call", "calls", "conference", "conferencing", "vc", "vtc", "meeting", "phone", "dial"];

    public static IReadOnlyList<WrittenPart> Write(ProgramSlot slot, RoomModel? model)
    {
        var roles = (model?.AllRoles() ?? []).Where(x => x.Role.IsCommand && x.Role.Origin.Confirmed && x.Device?.Origin.Confirmed != false).ToList();
        var buttons = roles.Count == 0 ? new() : Buttons(slot);
        var parts = new List<WrittenPart>();
        const string NoButton = "OpenVP didn't find every button of this on the panel. Say where to press if it isn't clear.";

        PanelButton? On(RoomRole r, RoomValue v) => (v.Control ?? r.Control) is { } c && v.Action == RoomValue.Pulse ? buttons.GetValueOrDefault(RoomSignals.NameOf(c, true)) : null;
        static string It(RoomDevice? d) => d == null ? "the room" : RoomStateReader.Lower(RoomStateReader.The(d.Name));
        void Add(string id, List<string> lines, List<PanelButton?> used, string unknown) =>
            parts.Add(lines.Count == 0 ? new(id, "", unknown, null) : new(id, string.Join("\n", lines), used.Contains(null) ? NoButton : null,
                used.OfType<PanelButton>().GroupBy(b => (b.IpId, b.Page)).OrderByDescending(g => g.Count()).Select(g => ((uint, int)?)g.Key).FirstOrDefault()));

        // ---- on and off: the room's own switch, else each display's
        var power = roles.Where(x => x.Role.Meaning == RoomMeaning.Power).ToList();
        if (power.Any(x => x.Device == null)) power = power.Where(x => x.Device == null).ToList();
        else power = power.Where(x => x.Device!.Kind is RoomKinds.Display or RoomKinds.Projector).ToList();
        foreach (var (id, want) in new[] { ("on", "on"), ("off", "off") })
        {
            var lines = new List<string>(); var used = new List<PanelButton?>();
            foreach (var (_, d, r) in power)
            {
                var v = r.ValueList.FirstOrDefault(x => x.Name == want);
                var toggle = v == null ? v = r.ValueList.FirstOrDefault(x => x.Name == "toggle") : null;
                if (v == null) continue;
                var b = On(r, v); used.Add(b);
                lines.Add(b == null ? $"Turn {It(d)} {want}." : toggle != null ? $"Press “{b.Button}” to turn {It(d)} {want}. The same button turns it on and off." : $"Press “{b.Button}” to turn {It(d)} {want}.");
            }
            Add(id, lines, used, $"The room model has no confirmed way to turn the room {want}.");
        }

        // ---- what is on the screen
        var sources = roles.Where(x => x.Role.Meaning == RoomMeaning.Source).ToList();
        if (sources.Count == 0) sources = roles.Where(x => x.Role.Meaning == RoomMeaning.Input && x.Device!.Kind is RoomKinds.Display or RoomKinds.Projector or RoomKinds.Switcher).ToList();
        List<(string Name, PanelButton? Button)> Choices(RoomRole r, HashSet<string>? words) => r.ValueList.Select(v => (v.Name, Button: On(r, v)))
            .Where(c => Safe(c.Button?.Button ?? c.Name) && (words == null || Has(c.Name, words) || (c.Button != null && Has(c.Button.Button, words)))).ToList();
        static string List(List<(string Name, PanelButton? Button)> c) => string.Join(", ", c.Select(x => $"“{x.Button?.Button ?? x.Name}”"));

        var show = new List<string>(); var showUsed = new List<PanelButton?>();
        var change = new List<string>(); var changeUsed = new List<PanelButton?>();
        var call = new List<string>(); var callUsed = new List<PanelButton?>();
        foreach (var (_, d, r) in sources)
        {
            var where = d == null || sources.Count == 1 ? "" : $" for {It(d)}";
            var laptop = Choices(r, Laptop).Where(c => !Has(c.Name, Call)).ToList();
            if (laptop.Count > 0)
            {
                show.Add(laptop.Count == 1 ? $"Connect your laptop, then choose {List(laptop)}{where}." : $"Connect your laptop, then choose what you connected it to{where}: {List(laptop)}.");
                showUsed.AddRange(laptop.Select(c => c.Button));
            }
            var all = Choices(r, null);
            if (all.Count > 1) { change.Add($"Choose what to see{where}: {List(all)}."); changeUsed.AddRange(all.Select(c => c.Button)); }
            var calls = Choices(r, Call);
            if (calls.Count > 0) { call.Add($"Choose {List(calls)}{where}."); callUsed.AddRange(calls.Select(c => c.Button)); }
        }
        Add("present", show, showUsed, "The room model has no confirmed source that is clearly for a laptop.");
        Add("source", change, changeUsed, "The room model has no confirmed choice of sources.");

        // ---- volume: the room's own, else each device's that isn't a microphone
        var volume = new List<string>(); var volumeUsed = new List<PanelButton?>();
        foreach (var meaning in new[] { RoomMeaning.Volume, RoomMeaning.Mute })
        {
            var these = roles.Where(x => x.Role.Meaning == meaning && x.Device?.Kind != RoomKinds.Microphone).ToList();
            if (these.Any(x => x.Device == null)) these = these.Where(x => x.Device == null).ToList();
            foreach (var (_, d, r) in these)
            {
                var what = d == null || these.Count == 1 ? "the sound" : $"the sound of {It(d)}";
                PanelButton? Of(string name) => r.ValueList.FirstOrDefault(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } v ? On(r, v) : null;
                if (meaning == RoomMeaning.Volume)
                {
                    var slider = r.Control == null ? null : buttons.GetValueOrDefault(RoomSignals.NameOf(r.Control, true));
                    if (slider is { Slider: true }) { volume.Add($"Move the volume slider to make {what} louder or softer."); volumeUsed.Add(slider); }
                    else if (Of("up") is { } up && Of("down") is { } down) { volume.Add($"Press “{up.Button}” for louder and “{down.Button}” for softer."); volumeUsed.AddRange([up, down]); }
                    else { volume.Add($"You can make {what} louder or softer."); volumeUsed.Add(null); }
                }
                else if (Of("toggle") is { } t) { volume.Add($"Press “{t.Button}” to turn {what} off, and again to bring it back."); volumeUsed.Add(t); }
                else if (Of("on") is { } on) { volume.Add($"Press “{on.Button}” to turn {what} off{(Of("off") is { } off && off.Button != on.Button ? $", and “{off.Button}” to bring it back" : "")}."); volumeUsed.Add(on); }
                else { volume.Add($"You can turn {what} off for a moment."); volumeUsed.Add(null); }
            }
        }
        Add("volume", volume, volumeUsed, "The room model has no confirmed volume.");

        // ---- a call: only when a source says so; how to dial isn't in a room model
        if (call.Count > 0)
            foreach (var (_, d, r) in roles.Where(x => x.Role.Meaning == RoomMeaning.Mute && x.Device?.Kind == RoomKinds.Microphone))
                if ((r.ValueList.FirstOrDefault(v => v.Name == "toggle") ?? r.ValueList.FirstOrDefault(v => v.Name == "on")) is { } v && On(r, v) is { } b) { call.Add($"Press “{b.Button}” so that the others can't hear you."); callUsed.Add(b); }
        Add("call", call, callUsed, "The room model doesn't say how to make a call. Write it here if this room can.");
        if (call.Count > 0) parts[^1] = parts[^1] with { Note = "The room model doesn't say how to dial or join. Add it here." };
        parts.Add(new("more", "", "Anything else a guest should know, such as where the cable is or whom to call.", null));

        // A panel whose buttons can't be read is still worth a picture.
        if (parts.All(p => p.Picture == null) && parts.FirstOrDefault(p => p.Text.Length > 0) is { } first && Project(slot) is { } ip) parts[parts.IndexOf(first)] = first with { Picture = (ip, -1) };
        return Ids.Select(id => parts.First(p => p.Id == id)).ToList();
    }

    private static uint? Project(ProgramSlot slot)
    {
        try { return PanelUi.ForSlot(slot.Processor, slot.Number).FirstOrDefault(p => slot.FindPanelDevice(p.IpId) != null)?.IpId; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool Has(string text, HashSet<string> words) => text.ToLowerInvariant().Replace("usb-c", "usbc").Split(new[] { ' ', '-', '_', '/', '(', ')', '.', ',', '\n','1','2','3','4','5','6','7','8','9', '0' }, StringSplitOptions.RemoveEmptyEntries).Any(words.Contains);

    /// <summary>Words a guest can be shown: no address and nothing that looks like a signal.</summary>
    private static bool Safe(string label) => label.Length is > 0 and <= 60 && !label.Any(char.IsControl) && RoomHelpService.Plain(label) == label;

    /// <summary>The panel's buttons and sliders by the signal they work. A SIMPL Windows program knows it by name; otherwise it is the join itself.</summary>
    private static Dictionary<string, PanelButton> Buttons(ProgramSlot slot)
    {
        var found = new Dictionary<string, PanelButton>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<PanelUiProject> projects;
        try { projects = PanelUi.ForSlot(slot.Processor, slot.Number); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return found; }
        var graph = slot.Runtime is IProgramGraphSource;
        foreach (var p in projects)
        {
            if (p.Project == null || slot.FindPanelDevice(p.IpId) is not { } dev) continue;
            ProgramJoinUse? use = null;
            if (graph && slot.Runtime is IPanelJoinSource src) try { use = src.PanelJoins(dev.IpId); } catch (Exception) { continue; }
            var byJoin = use?.Joins.Where(j => j is { FromDevice: true, Live: true, Signal: not (null or "0" or "1") }).ToLookup(j => j.Join);
            void Add(PanelUiControl c, SigKind kind, uint join, string label)
            {
                label = string.Join(' ', label.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (join == 0 || !Safe(label)) return;
                var key = PanelUi.Key(c, kind, join);
                var signal = graph ? byJoin?[join].FirstOrDefault(j => j.Matches(key))?.Signal : $"IPID{dev.IpId:X2}.out.{key}";
                if (signal != null) found.TryAdd(signal, new(label, p.IpId, c.PageIndex, kind == SigKind.Analog));
            }
            foreach (var c in PanelUi.Controls(p.Project))
            {
                if (c.Type == "list")
                {
                    for (var i = 1; i <= Math.Min(c.Object.Items?.Count ?? 0, RoomModel.MaxValues); i++) Add(c, SigKind.Digital, PanelUi.ListItemJoins(c.Object, i).Press, c.Object.Items![i - 1] ?? "");
                    continue;
                }
                // Its own words only: the name a designer gave an object isn't on the panel.
                if (string.IsNullOrWhiteSpace(c.Object.Text)) continue;
                Add(c, SigKind.Digital, c.Joins.Press, c.Label);
                Add(c, SigKind.Analog, c.Joins.AnalogOut, c.Label);
            }
        }
        return found;
    }
}
