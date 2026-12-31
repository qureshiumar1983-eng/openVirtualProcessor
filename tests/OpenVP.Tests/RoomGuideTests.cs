using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Guides;
using OpenVP.Core.Ops;
using OpenVP.Core.Photos;
using OpenVP.Core.Rooms;
using OpenVP.Core.Testing;
using OpenVP.SimplSharpHost;

namespace OpenVP.Tests;

/// <summary>A room's how-to guide: written from what is confirmed, kept edits, outdated, printed, on the QR page, and who may do what.</summary>
public static class RoomGuideTests
{
    private const string Panel = """
        { "openvpSmartGraphics": 1, "name": "Board", "pages": [
          { "name": "pg_main_v2", "kind": "page", "width": 1024, "height": 600, "objects": [
            { "type": "button", "name": "b1", "text": "Start\nroom", "x": 1, "y": 1, "w": 9, "h": 9, "joins": { "press": 10 } },
            { "type": "button", "name": "b2", "text": "Laptop <1>", "x": 1, "y": 1, "w": 9, "h": 9, "joins": { "press": 11 } },
            { "type": "button", "name": "b3", "text": "Video call", "x": 1, "y": 1, "w": 9, "h": 9, "joins": { "press": 12 } },
            { "type": "slider", "name": "s", "text": "Loudness", "x": 1, "y": 1, "w": 9, "h": 9, "joins": { "analogOut": 10 } },
            { "type": "button", "name": "b4", "text": "Cam_Sel_3", "x": 1, "y": 1, "w": 9, "h": 9, "joins": { "press": 14 } } ] },
          { "name": "pg_end", "kind": "page", "width": 1024, "height": 600, "objects": [
            { "type": "button", "name": "b5", "text": "All off", "x": 1, "y": 1, "w": 9, "h": 9, "joins": { "press": 13 } } ] } ] }
        """;

    private static RoomModel Model(string off = "IPID03.d13") => new("Board <b>room", "", [
        new("power", "command", null, [new RoomValue("on", "IPID03.d10"), new RoomValue("off", off)]),
        new("source", "command", null, [new RoomValue("Laptop", "IPID03.d11"), new RoomValue("Call", "IPID03.d12"), new RoomValue("Camera", "IPID03.d14")]),
        new("volume", "command", "IPID03.a10")]);

    private static void Load(Processor p, int slot = 1)
    {
        p.LoadProgram(slot, Paths.SmartObjectDll);
        new SmartGraphicsStore(p.DataDirectory).Install(slot, 0x03, new MemoryStream(Encoding.UTF8.GetBytes(Panel)), "Board.openvp-sg.json");
    }
    private static readonly string[] All = ["room/power-command", "room/source-command", "room/volume-command"];
    private static string TextOf(RoomGuide g, string id) => g.Parts.Single(p => p.Id == id).ShownText;

    [Test]
    public static void It_says_only_what_is_confirmed_in_the_panels_words_and_keeps_what_people_changed()
    {
        using var p = new Processor(Paths.TempData(), 2);
        p.AddLoader(new SimplSharpLoader());
        Load(p);
        Assert.Eventually(() => p.Slot(1).FindDevice(3) != null, "the panel registered");
        using var rooms = new RoomModels(p);
        var photos = new PhotoLibrary(p.DataDirectory, 2);
        var guides = new GuideService(p, rooms, photos, _ => "Board <b>room");
        photos.AddUses(guides.Uses);
        var asked = new List<string?>(); PictureResult? answer = null;
        Task<PictureResult> Take(PictureRequest r, CancellationToken c) { asked.Add(r.Page); return Task.FromResult(answer ?? new(PhotoTests.Png(20, 10 + asked.Count), null)); }
        RoomGuide Make(bool person = true) => guides.Make(1, "Sam", person, Take).GetAwaiter().GetResult();

        Assert.Throws<ArgumentException>(() => Make());
        rooms.Save(1, Model());
        Assert.Throws<ArgumentException>(() => Make()); // only suggestions
        Assert.True(guides.Get(1) == null && asked.Count == 0, "nothing was made");
        rooms.Confirm(1, All, "Sam");

        var g = Make();
        Assert.Equal("Press “Start room” to turn the room on.", TextOf(g, "on"), "on, with the words of the button");
        Assert.Equal("Press “All off” to turn the room off.", TextOf(g, "off"), "off");
        Assert.Equal("Connect your laptop, then choose “Laptop <1>”.", TextOf(g, "present"), "laptop");
        Assert.Equal("Choose what to see: “Laptop <1>”, “Video call”, “Camera”.", TextOf(g, "source"), "a label that looks like a signal isn't used, the model's word is");
        Assert.True(g.Parts.Single(x => x.Id == "source").Note != null && TextOf(g, "volume") == "Move the volume slider to make the sound louder or softer." && TextOf(g, "call") == "Choose “Video call”.", "volume and call");
        Assert.True(!g.Parts.Single(x => x.Id == "more").Visible && !g.Shown && g.Program!.Length == 64, "nothing invented, and not shown to strangers");
        Assert.True(asked.SequenceEqual(["1", "2"]) && g.Parts.Single(x => x.Id == "on").ShownPhoto == "guide-03-1" && g.Parts.Single(x => x.Id == "off").ShownPhoto == "guide-03-2" && photos.Slot(1).List().Count == 2, "one picture for each page: " + string.Join(",", asked));
        Assert.Equal(0, guides.State(1).Outdated.Count, "it fits");

        g = guides.Edit(1, g.Revision, [new("off", null, "Press “All off”.\r\nTake your things.", "", false), new("more", "Coffee", "Second floor", null, false), new("on", GuideWriterTitle, TextOf(g, "on"), null, false), new("volume", null, null, null, true)], "Kim", true);
        Assert.True(g.Parts.Single(x => x.Id == "on") is { Text: null, Title: null } && TextOf(g, "off") == "Press “All off”.\nTake your things." && !g.Parts.Single(x => x.Id == "volume").Visible, "what is the same isn't an edit");
        Assert.Throws<GuideConflictException>(() => guides.Edit(1, g.Revision - 1, [], "Kim", true));
        foreach (var bad in new GuideEdit[] { new("nope", null, null, null, false), new("on", null, new string('x', 3001), null, false), new("on", new string('x', 101), null, null, false), new("on", null, "a\0b", null, false), new("on", null, null, "../x", false) })
            Assert.Throws<ArgumentException>(() => guides.Edit(1, g.Revision, [bad], "Kim", true));
        photos.Slot(1).Save("guide-03-1", PhotoTests.Jpeg, "Kim"); // a better picture, under the same name
        guides.Show(1, true);

        // The room changes: another button for off.
        rooms.Save(1, Model("IPID03.d12"), rooms.Get(1)!.Revision); rooms.Confirm(1, ["room/power-command"], "Sam");
        Assert.True(guides.State(1).Outdated.Single().Contains("room model"), "outdated");
        Assert.True(guides.Print(1)!.Contains("some of it may be different"), "and says so to a guest");
        g = Make();
        Assert.True(TextOf(g, "off").EndsWith("Take your things.") && g.Parts.Single(x => x.Id == "off") is { AutoChanged: true, Auto: "Press “Video call” to turn the room off.", ShownPhoto: null } && TextOf(g, "more") == "Second floor" && g.Parts.Single(x => x.Id == "volume").Hidden, "every edit is still there, with what OpenVP would write");
        Assert.True(g.Shown && photos.Slot(1).Get("guide-03-1")!.By == "Kim" && photos.Slot(1).Get("guide-03-2") == null, "their picture too; one that nothing uses any more is gone");
        Assert.True(guides.State(1).Outdated.Count == 0 && !Make(person: false).Shown, "made by an assistant: a person has to look first");

        answer = new(null, "no browser was found.");
        g = Make();
        Assert.True(g.PictureProblem!.Contains("no browser") && g.Parts.Single(x => x.Id == "on").ShownPhoto == "guide-03-1", "without a browser the pictures stay");

        var html = guides.Print(1)!;
        Assert.True(html.Contains("Laptop &lt;1&gt;") && html.Contains("Board &lt;b&gt;room") && !html.Contains("<script") && html.Contains("Coffee") && !html.Contains("IPID") && !html.Contains("Loudness") && html.Contains("data:image/jpeg"), "the page to print");
        Assert.True(photos.Uses(1)["guide-03-1"].Any(u => u.Contains("Turn the room on")), "the photo list knows");

        var file = Path.Combine(DataLayout.SlotFolder(p.DataDirectory, 1), "guide", "guide.json");
        Assert.Equal(g.ToJson(), new GuideService(p, rooms, photos, _ => "").Get(1)!.ToJson(), "after a restart");
        foreach (var junk in new[] { "{", "null", "[]", "{\"parts\":[null,{\"id\":\"zzz\"},{\"id\":\"on\",\"text\":\"a\\u0000\"}]}", new string(' ', 600_000) }) { File.WriteAllText(file, junk); guides.Reload(1); Assert.True(guides.State(1) is { Guide: null, Problem: not null }, "damaged: " + junk[..Math.Min(junk.Length, 30)]); }
        Make(); Assert.True(File.Exists(file + ".bad") && guides.State(1).Problem == null, "the damaged one is kept beside the new one");
        Assert.True(guides.Delete(1) && !guides.Delete(1) && !File.Exists(file) && photos.Slot(1).Get("guide-03-1")?.By == "Kim", "deleted; a person's photo stays");
        p.LoadProgram(2, Paths.SmartObjectDll); Assert.True(guides.State(2) is { Guide: null, Problem: null }, "slot 2 has none");
    }
    private const string GuideWriterTitle = "Turn the room on";

    private static string S(JsonElement j, string key) => j.GetProperty(key).ToString();
    private static JsonElement Part(JsonElement dto, string id) => dto.GetProperty("guide").GetProperty("parts").EnumerateArray().Single(p => S(p, "id") == id);

    [Test]
    public static void On_a_server_with_permissions_the_QR_page_and_an_assistant()
    {
        using var s = new OpsTestServer(more: ["--OpenVP:ScreenshotBrowser=off", "--OpenVP:McpRequireTestSlot=true"]);
        Load(s.P); Load(s.P, 2);
        Assert.Eventually(() => s.P.Slot(1).FindDevice(3) != null, "the panel registered");
        using (var m = new RoomModels(s.P)) { m.Save(1, Model()); m.Confirm(1, All, "Sam"); }
        SecClient Token(string scope, int[]? slots = null) => new(s, S(s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json, "token"));
        using var viewer = Token("read-only"); using var prog = Token("programmer"); using var limited = Token("programmer", [2]); using var phone = new SecClient(s);
        const string G = "/api/slots/1/guide";
        Assert.True(phone.Get(G).Status == 401 && viewer.Post(G).Status == 403 && limited.Get(G).Status == 403 && limited.Post(G).Status == 403 && limited.Get(G + "/print").Status == 403, "who may not");
        Assert.True(viewer.Get(G).Json.GetProperty("guide").ValueKind == JsonValueKind.Null && viewer.Get(G + "/print").Status == 404 && prog.Put(G, new { revision = 1, parts = new[] { new { id = "on" } } }).Status == 404 && s.Person.Put(G + "/shown", new { shown = true }).Status == 404, "none yet");
        Assert.Equal(400, limited.Post("/api/slots/2/guide").Status, "nothing is confirmed in room 2");
        s.Post("/api/slots/1/lock", new { reason = "live event" }); Assert.Equal(423, prog.Post(G).Status, "locked"); s.Delete("/api/slots/1/lock");

        var made = s.Post(G);
        Assert.True(made.Status == 200 && Part(made.Json, "on").GetProperty("text").GetString()!.Contains("Start room") && S(made.Json.GetProperty("guide"), "pictureProblem").Contains("no browser"), "made, without pictures: " + made.Text);
        var rev = made.Json.GetProperty("guide").GetProperty("revision").GetInt64();
        PhotoTests.Raw(s.Url + "/api/slots/1/photos/guide-on", HttpMethod.Put, s.Key, PhotoTests.Jpeg); PhotoTests.Raw(s.Url + "/api/slots/1/photos/private", HttpMethod.Put, s.Key, PhotoTests.Jpeg);
        var edit = s.Put(G, new { revision = rev, parts = new object[] { new { id = "on", photo = "guide-on" }, new { id = "more", text = "<img src=x onerror=alert(1)>\nCoffee" }, new { id = "volume", photo = "private", hidden = true } } });
        Assert.True(edit.Status == 200 && Part(edit.Json, "on").GetProperty("text").GetString()!.Contains("Start room") && S(Part(edit.Json, "on"), "photo") == "guide-on", "edited: " + edit.Text);
        Assert.True(s.Put(G, new { revision = rev, parts = new[] { new { id = "on" } } }).Status == 409 && s.Put(G, new { revision = rev + 1, parts = new[] { new { id = "zz" } } }).Status == 400 && s.Put(G, new { revision = rev + 1 }).Status == 400 && s.Put(G, new { parts = 1 }).Status == 400, "refused");
        var print = PhotoTests.Raw(s.Url + G + "/print", HttpMethod.Get, s.Key);
        var text = Encoding.UTF8.GetString(print.Body);
        Assert.True(print.Status == 200 && text.Contains("&lt;img src=x") && !text.Contains("<script") && print.R.Headers.GetValues("Content-Security-Policy").Single().Contains("sandbox"), "to print");

        // Strangers.
        var one = S(s.Post("/api/slots/1/help-page").Json.GetProperty("link"), "path"); var two = S(s.Post("/api/slots/2/help-page").Json.GetProperty("link"), "path");
        JsonElement? Guide(string at) => phone.Get(at + "/now").Json.GetProperty("sections").EnumerateArray().Where(x => S(x, "id") == "guide").Select(x => (JsonElement?)x.GetProperty("data")).FirstOrDefault();
        int Pic(string at, string id) => PhotoTests.Raw(s.Url + at + "/photo/" + id, HttpMethod.Get).Status;
        Assert.True(Guide(one) == null && Pic(one, "guide-on") == 404, "not until a person turns it on");
        Assert.True(prog.Put(G + "/shown", new { shown = true }).Status == 403 && viewer.Put(G + "/shown", new { shown = true }).Status == 403 && s.Person.Put(G + "/shown", new { shown = "yes" }).Status == 400 && s.Person.Put(G + "/shown", new { shown = true }).Status == 200, "a person does");
        var d = Guide(one)!.Value;
        Assert.True(d.GetProperty("parts").EnumerateArray().Select(p => S(p, "title")).SequenceEqual(["Turn the room on", "Show your laptop", "Change what is on the screen", "Make a call", "When you leave", "Good to know"]) && S(d.GetProperty("parts")[0].GetProperty("photo"), "id") == "guide-on", "there: " + d.GetRawText());
        foreach (var no in new[] { "IPID", "note\":\"OpenVP", "madeBy", "auto", "pg_" }) Assert.True(!d.GetRawText().Contains(no), "nothing for others: " + no);
        Assert.True(Pic(one, "guide-on") == 200 && Pic(one, "private") == 404 && Pic(two, "guide-on") == 404 && Guide(two) == null, "its pictures, not one of a part that is left out, and not in another room");

        // An assistant.
        McpClient Mcp(string key) => McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + key } })).GetAwaiter().GetResult();
        (bool Error, string Text) Call(McpClient c, Dictionary<string, object?> a) { var r = c.CallToolAsync("room_guide", a).GetAwaiter().GetResult(); return (r.IsError == true, string.Concat(r.Content.OfType<TextContentBlock>().Select(b => b.Text))); }
        var ai = Mcp(s.Key); var low = Mcp(viewer.Bearer!); var other = Mcp(limited.Bearer!);
        var got = Call(ai, new() { ["slot"] = 1 }); rev = JsonDocument.Parse(got.Text).RootElement.GetProperty("guide").GetProperty("revision").GetInt64();
        Dictionary<string, object?> Edit() => new() { ["slot"] = 1, ["action"] = "edit", ["revision"] = rev, ["parts"] = "[{\"id\":\"call\",\"text\":\"Choose the call, then dial.\"}]" };
        Assert.True(!got.Error && !Call(low, new() { ["slot"] = 1 }).Error && Call(low, new() { ["slot"] = 1, ["action"] = "make" }).Error && Call(other, new() { ["slot"] = 1 }).Error, "who may");
        Assert.True(Call(ai, Edit()) is { Error: true } r1 && r1.Text.Contains("Allow AI testing"), "a slot that isn't for assistants");
        s.Put("/api/slots/1/settings", new { mcpTesting = true });
        var done = Call(ai, Edit());
        Assert.True(!done.Error && done.Text.Contains("then dial") && Guide(one) == null, "changed, and off the QR page until a person looks: " + done.Text);
        Assert.True(Call(ai, Edit()).Error && Call(ai, new() { ["slot"] = 1, ["action"] = "show" }).Error && Call(ai, new() { ["slot"] = 1, ["action"] = "edit", ["revision"] = rev, ["parts"] = "nonsense" }).Error, "an old revision, no such action, no JSON");
        Assert.True(!Call(ai, new() { ["slot"] = 1, ["action"] = "make" }).Error && s.Get(G).Text.Contains("then dial"), "made again, and the edit stays");
        foreach (var c in new[] { ai, low, other }) c.DisposeAsync().AsTask().GetAwaiter().GetResult();
        var feed = s.Get("/api/activity").Text; Assert.True(new[] { "guide.make", "guide.edit", "guide.show", "(MCP)" }.All(feed.Contains), "in the feed");

        // Another program.
        s.LoadSample(1);
        Assert.True(s.Get(G).Json.GetProperty("outdated").EnumerateArray().Any(x => x.GetString()!.Contains("Another program")), "outdated: " + s.Get(G).Text);
        s.Person.Put(G + "/shown", new { shown = true }); Assert.True(S(Guide(one)!.Value, "note").Contains("may be different"), "and the page says so");
        Assert.True(s.Delete(G).Status == 200 && s.Delete(G).Status == 404 && Guide(one) == null, "deleted");
    }
}
