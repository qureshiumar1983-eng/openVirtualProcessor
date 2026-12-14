using System.ComponentModel;
using System.IO.Compression;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>
/// Loading, listing and removing the real touch-panel projects of a slot over MCP: a smart-graphics project (.vtz, .c3p, an .xml/.json
/// export, .openvp-sg.json) or a CH5 web app (.ch5z) for one IP ID. The work is the same as the console's Panels uploads
/// (<see cref="SmartGraphicsStore.Install"/>, <see cref="Ch5Panels.Install"/>, same permission and activity entries), and the files come
/// the way <c>upload_program</c> and <c>load_program_from_url</c> take a program (same size limit and URL rules).
/// </summary>
public sealed partial class OpenVpTools
{
    private static readonly string[] SgTypes = { ".vtz", ".c3p", ".xml", ".json" };
    private static readonly string[] Ch5Types = { ".ch5z", ".ch5" };
    private const string PanelTypes = ".vtz, .c3p, .xml or .json export, .openvp-sg.json (smart graphics), or .ch5z (CH5)";

    [McpServerTool(Name = "load_panel", Title = "Load a touch-panel project", Destructive = true)]
    [Description("Loads the real touch-panel project for one IP ID of a slot, as Panels > upload in the web console does, so you can then read and press its buttons by their designed labels. "
        + "Smart graphics (.vtz, .c3p, an .xml or .json export, or an .openvp-sg.json) are read into pages and objects; a CH5 project (.ch5z) is a web app that browsers can open but whose controls can't be listed. "
        + "Give the file exactly one way: path (full path on the OpenVP computer; only when you run on that computer, like load_program), contentBase64 with fileName, or an http(s) url (same rules and size limit as load_program_from_url). "
        + "Replaces any project already loaded for that IP ID (smart graphics or CH5). The program isn't touched. "
        + "Returns the project's kind, name, pages (name, kind, object count), the import report (what couldn't be imported) and whether the slot's program has a device at that IP ID. "
        + "Next: list_panel_controls to see the buttons, then press_panel_button.")]
    public async Task<object> LoadPanel(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The panel's IP ID, two hex digits (01-FE), e.g. 03. Normally the IP ID of a panel the program defines (list_slots shows its devices).")] string ipId,
        [Description("Or: the project's full path on the OpenVP computer, e.g. C:\\\\Projects\\\\Room\\\\Room.vtz or /home/me/room/Room.ch5z.")] string? path = null,
        [Description("Or: the project file, base64-encoded (give fileName too).")] string? contentBase64 = null,
        [Description("With contentBase64 (or a url that doesn't show one): the file name, e.g. Room.vtz or Room.ch5z. Its extension decides how it is read.")] string? fileName = null,
        [Description("Or: an http:// or https:// address of the project file.")] string? url = null)
    {
        bridge.Require(Perm.LoadProgram, slot);
        var ip = Ip(ipId);
        var ways = new[] { path, contentBase64, url }.Count(x => !string.IsNullOrWhiteSpace(x));
        if (ways != 1) throw new McpException("Give the project exactly one way: path, contentBase64 (with fileName), or url.");
        var limit = Math.Min(bridge.MaxUploadBytes, Ch5Panels.MaxArchiveBytes);

        string name, how;
        byte[] data;
        if (!string.IsNullOrWhiteSpace(path))
        {
            var ctx = http.HttpContext;
            if (ctx == null || !ApiAuth.IsDirectLocal(ctx))
                throw new McpException("Loading from a path only works when the MCP client runs on the computer OpenVP runs on. Send the file as contentBase64 (with fileName), or a url.");
            var p = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(p)) throw new McpException("Give the project's full path.");
            if (!File.Exists(p)) throw new McpException($"There's no file at {p}.");
            try
            {
                var len = new FileInfo(p).Length;
                if (len > limit) throw PanelTooBig(len, limit);
                data = await File.ReadAllBytesAsync(p);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new McpException($"Couldn't read {p}: {e.Message}"); }
            name = Path.GetFileName(p);
            how = "from a path";
        }
        else if (!string.IsNullOrWhiteSpace(contentBase64))
        {
            name = SafeName(fileName, "fileName");
            var estimate = (long)contentBase64.Length / 4 * 3;
            if (estimate > limit + 3) throw PanelTooBig(estimate, limit);
            try { data = Convert.FromBase64String(contentBase64.Trim()); }
            catch (FormatException) { throw new McpException($"{name} isn't valid base64."); }
            if (data.LongLength > limit) throw PanelTooBig(data.LongLength, limit);
            how = "uploaded";
        }
        else
        {
            var (d, served, uri) = await Download(url!, null);
            if (d.LongLength > limit) throw PanelTooBig(d.LongLength, limit);
            data = d;
            name = new[] { served?.Trim('"', ' '), fileName, Uri.UnescapeDataString(uri.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() ?? "") }
                .Select(x => x == null ? null : Path.GetFileName(x.Replace('\\', '/')))
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x) && PanelKind(x, null) != null)
                ?? throw new McpException($"Couldn't tell what kind of project that is from the address. Pass fileName (e.g. Room.vtz or Room.ch5z): a {PanelTypes}.");
            name = SafeName(name, "file name");
            how = $"downloaded from {uri.Host}";
        }
        if (data.Length == 0) throw new McpException($"{name} is empty.");
        var kind = PanelKind(name, data) ?? throw new McpException($"{name} isn't a panel project OpenVP reads. Use a {PanelTypes}.");

        var sg = new SmartGraphicsStore(P.DataDirectory);
        var ch5 = new Ch5Panels(P.DataDirectory);
        var before = PanelUi.ForSlot(P, slot).FirstOrDefault(x => x.IpId == ip);
        var s = P.Slot(slot);
        object result;
        try
        {
            using var ms = new MemoryStream(data, writable: false);
            if (kind == "ch5")
            {
                var info = ch5.Install(slot, ip, ms, name);
                sg.Remove(slot, ip);   // a smart-graphics project at the same IP ID would hide it (smart graphics win in PanelUi)
                bridge.Note?.Invoke("panel.upload", $"Uploaded the CH5 project {info.Name} for slot {slot}, IP ID {ip:X2}, {how} (MCP)", slot);
                result = new
                {
                    slot, ipId = $"{ip:X2}", kind = "ch5", name = info.Name, fileName = name, source = how,
                    replaced = before == null ? null : new { kind = before.Kind, name = before.Name },
                    files = info.Files, bytes = info.Bytes, usesWebXPanel = ch5.UsesWebXPanel(slot, ip),
                    device = DeviceAt(s, ip),
                    openInBrowser = $"/emulate/{slot}/{ip:X2}/as/{slot}/{ip:X2}/",
                    next = "A CH5 project is a web app: OpenVP can't list its buttons, so list_panel_controls doesn't work on it. Use list_controls and press_button (the program's joins), or open it in a browser at openInBrowser. For label-level testing, load the panel as a .vtz, .c3p or .openvp-sg.json instead."
                };
            }
            else
            {
                var proj = sg.Install(slot, ip, ms, name);
                ch5.Remove(slot, ip);   // keep one project per IP ID
                bridge.Note?.Invoke("panel.upload", $"Uploaded the smart-graphics project {proj.Name} for slot {slot}, IP ID {ip:X2}, {how} (MCP)", slot);
                result = new
                {
                    slot, ipId = $"{ip:X2}", kind = "smart-graphics", name = proj.Name, format = proj.Format, fileName = name, source = how,
                    replaced = before == null ? null : new { kind = before.Kind, name = before.Name },
                    pages = proj.Pages.Select((pg, i) => new { number = i + 1, name = pg.Name, kind = pg.Kind, objects = pg.Objects.Count, join = pg.Join == 0 ? (uint?)null : pg.Join }),
                    objects = proj.Pages.Sum(pg => pg.Objects.Count),
                    report = new { format = proj.Report.Format, imported = proj.Report.Supported, unsupported = proj.Report.Unsupported, notes = proj.Report.Notes },
                    device = DeviceAt(s, ip),
                    openInBrowser = $"/sgpanel.html?src={slot}:{ip:X2}&slot={slot}&ipid={ip:X2}",
                    next = $"Call list_panel_controls(slot={slot}, ipId=\"{ip:X2}\") to see its buttons by label, then press_panel_button to press one like a real touch."
                };
            }
        }
        catch (Exception e) when (e is Ch5Exception or InvalidDataException or ArgumentException or System.Text.Json.JsonException)
        {
            bridge.Note?.Invoke("panel.upload", $"Couldn't load the panel project {name} for slot {slot}, IP ID {ip:X2} ({how}): {e.Message} (MCP)", slot);
            throw new McpException($"Couldn't load {name} for IP ID {ip:X2}: {e.Message}");
        }
        return result;
    }

    [McpServerTool(Name = "list_panels", Title = "List loaded touch-panel projects", ReadOnly = true, Idempotent = true)]
    [Description("Lists the touch-panel projects loaded for a slot (or every slot you may see): IP ID, kind (smart-graphics or ch5), name, pages and object count (smart graphics), when it was loaded, and whether the slot's program has a device at that IP ID and whether a panel is connected to it now. "
        + "Use it to find the ipId for list_panel_controls and press_panel_button; load one with load_panel.")]
    public object ListPanels([Description("Slot number, 1-based; leave out for every slot.")] int? slot = null)
    {
        var who = bridge.Require(Perm.View, slot);
        var slots = slot is { } n ? new[] { n } : P.Slots.Where(x => who.CanSlot(x.Number)).Select(x => x.Number).ToArray();
        var sgTimes = new SmartGraphicsStore(P.DataDirectory).List().ToDictionary(i => (i.Slot, i.IpId), i => i.UploadedAt);
        return slots.SelectMany(sn => PanelUi.ForSlot(P, sn).Select(pp => new
        {
            slot = sn, ipId = $"{pp.IpId:X2}", kind = pp.Kind, name = pp.Name, format = pp.Project?.Format,
            pages = pp.Project?.Pages.Select(pg => new { name = pg.Name, kind = pg.Kind, objects = pg.Objects.Count }),
            objects = pp.Project?.Pages.Sum(pg => pg.Objects.Count),
            uploadedAt = pp.Ch5?.UploadedAt ?? (sgTimes.TryGetValue((sn, pp.IpId), out var t) ? t : null),
            device = DeviceAt(P.Slot(sn), pp.IpId)
        })).ToList();
    }

    [McpServerTool(Name = "remove_panel", Title = "Remove a touch-panel project", Destructive = true, Idempotent = true)]
    [Description("Removes the touch-panel project (smart graphics or CH5) loaded for one IP ID of a slot, as Panels > remove in the web console does. The program and its panel device aren't touched; only the stored project goes. list_panels shows what is loaded.")]
    public object RemovePanel(
        [Description("Slot number, 1-based.")] int slot,
        [Description("The panel's IP ID, two hex digits (01-FE), e.g. 03.")] string ipId)
    {
        bridge.Require(Perm.LoadProgram, slot);
        var ip = Ip(ipId);
        var before = PanelUi.ForSlot(P, slot);
        var had = before.FirstOrDefault(x => x.IpId == ip);
        var removedSg = new SmartGraphicsStore(P.DataDirectory).Remove(slot, ip);
        var removedCh5 = new Ch5Panels(P.DataDirectory).Remove(slot, ip);
        if (!removedSg && !removedCh5)
            throw new McpException($"Slot {slot} has no panel project for IP ID {ip:X2}." + (before.Count > 0 ? " Loaded: " + string.Join(", ", before.Select(x => $"{x.IpId:X2} ({x.Kind} \"{x.Name}\")")) + "." : " None is loaded."));
        var what = removedSg ? "smart-graphics" : "CH5";
        bridge.Note?.Invoke("panel.remove", $"Removed the {what} project of slot {slot}, IP ID {ip:X2} (MCP)", slot);
        return new { slot, ipId = $"{ip:X2}", removed = true, kind = had?.Kind, name = had?.Name, remaining = PanelUi.ForSlot(P, slot).Select(x => $"{x.IpId:X2}").ToList() };
    }

    // ------------------------------------------------------------------ helpers

    private static uint Ip(string? ipId)
    {
        try { return PanelUi.ParseIpId(ipId ?? ""); }
        catch (PanelUiException e) { throw new McpException(e.Message); }
    }

    /// <summary>Whether the slot's program has a panel device at this (public) IP ID, what it is, and whether a panel is connected to it.</summary>
    private static object DeviceAt(ProgramSlot s, uint ip)
    {
        if (s.Runtime == null) return new { present = false, note = $"Slot {s.Number} has no program loaded, so nothing answers this panel yet. Load the program (load_program / upload_program)." };
        var d = s.FindPanelDevice(ip);
        if (d == null) return new { present = false, note = $"The program in slot {s.Number} defines no device at IP ID {ip:X2}, so presses on this panel go nowhere. list_slots shows the IP IDs it has." };
        return new { present = true, type = d.Type, description = d.Description, programIpId = $"{d.IpId:X2}", online = d.Online };
    }

    /// <summary>"smart-graphics", "ch5", or null when the name isn't a panel project. A .zip (with <paramref name="data"/>) is CH5 when it holds an index.html or a .ch5.</summary>
    private static string? PanelKind(string name, byte[]? data)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (Ch5Types.Contains(ext)) return "ch5";
        if (SgTypes.Contains(ext)) return "smart-graphics";
        if (ext != ".zip") return null;
        if (data == null) return "zip";
        try
        {
            using var z = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            return z.Entries.Any(e => e.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".ch5", StringComparison.OrdinalIgnoreCase))
                ? "ch5" : "smart-graphics";
        }
        catch (InvalidDataException) { throw new McpException($"{name} is damaged or isn't a zip file."); }
    }

    private static McpException PanelTooBig(long bytes, long limit) =>
        new($"That's too big: about {bytes / 1048576.0:0.#} MB, and the limit for a panel project is {limit / 1048576.0:0.#} MB (the smaller of OpenVP:McpUploadMaxMB and {Ch5Panels.MaxArchiveBytes / 1048576} MB).");
}
