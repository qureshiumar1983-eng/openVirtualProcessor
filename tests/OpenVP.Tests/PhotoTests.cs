using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using OpenVP.Core;
using OpenVP.Core.Ops;
using OpenVP.Core.Photos;
using OpenVP.Core.Security;

namespace OpenVP.Tests;

/// <summary>Photos for playbook steps: what is taken out of a picture, the store, and who may see, change and delete them, also with a room's QR code.</summary>
public static class PhotoTests
{
    // 24 x 16 pixels, made with an image library; the first has a camera's name, a place, "turn me" (6) and a comment in it.
    private const string JpegB64 = "/9j/4AAQSkZJRgABAQAAAQABAAD/4QB6RXhpZgAATU0AKgAAAAgAAwEPAAIAAAAKAAAAMgESAAMAAAABAAYAAIglAAQAAAABAAAAPAAAAABTZWNyZXRDYW0AAAIAAQACAAAAAk4AAAAAAgAFAAAAAwAAAFoAAAAAAAAAKwAAAAEAAAAbAAAAAQAAAAEAAAAB//4ADFNlY3JldE5vdGX/2wBDAA0JCgsKCA0LCgsODg0PEyAVExISEyccHhcgLikxMC4pLSwzOko+MzZGNywtQFdBRkxOUlNSMj5aYVpQYEpRUk//2wBDAQ4ODhMREyYVFSZPNS01T09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT0//wAARCAAQABgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDmKntf4vwqeit8Vmnt6Tp8lr+fn6HrYXKfq9VVOe9vLy9QoooryT2D/9k=";
    private const string ProgressiveB64 = "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAA0JCgsKCA0LCgsODg0PEyAVExISEyccHhcgLikxMC4pLSwzOko+MzZGNywtQFdBRkxOUlNSMj5aYVpQYEpRUk//2wBDAQ4ODhMREyYVFSZPNS01T09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT0//wgARCAAQABgDASIAAhEBAxEB/8QAFwABAAMAAAAAAAAAAAAAAAAAAAIDBf/EABUBAQEAAAAAAAAAAAAAAAAAAAQC/9oADAMBAAIQAxAAAAHLsmtYEZ//xAAWEAADAAAAAAAAAAAAAAAAAAAAAiD/2gAIAQEAAQUCFn//xAAaEQAABwAAAAAAAAAAAAAAAAACAwQQERIT/9oACAEDAQE/ASkmYrS3/8QAGREAAQUAAAAAAAAAAAAAAAAAEgIDBBAR/9oACAECAQE/AXZRpHK//8QAFBABAAAAAAAAAAAAAAAAAAAAIP/aAAgBAQAGPwJf/8QAFhAAAwAAAAAAAAAAAAAAAAAAACBB/9oACAEBAAE/IS1//9oADAMBAAIAAwAAABC77//EABgRAAIDAAAAAAAAAAAAAAAAABFhECFx/9oACAEDAQE/EANoS2P/xAAYEQACAwAAAAAAAAAAAAAAAAARYRAhcf/aAAgBAgEBPxAnSW8j/8QAFhAAAwAAAAAAAAAAAAAAAAAAACDB/9oACAEBAAE/ECC//9k=";
    private const string WebPB64 = "UklGRlAAAABXRUJQVlA4IEQAAADQAgCdASoYABAAPtFUo0uoJKMhsAgBABoJQBdgBg2AAP7q+bY6yynKzL/4hyj+Uc/k33IBevUT9+j+hv/rb0dZH4AAAA==";
    private const string WebPLosslessB64 = "UklGRrgAAABXRUJQVlA4WAoAAAAIAAAAFwAADwAAVlA4TCAAAAAvF8ADAA9wHvZT0B4Mef6DB0ICwv+1HqgmRPR/ArDpB0VYSUZyAAAATU0AKgAAAAgAAwEPAAIAAAAKAAAAMgESAAMAAAABAAYAAIglAAQAAAABAAAAPAAAAABTZWNyZXRDYW0AAAIAAQACAAAAAk4AAAAAAgAFAAAAAwAAAFoAAAAAAAAAKwAAAAEAAAAbAAAAAQAAAAEAAAAB";
    private const string WebPAlphaB64 = "UklGRvoAAABXRUJQVlA4WAoAAAAYAAAAFwAADwAAQUxQSBIAAAARD/CU/4iIMAgR/Q8AAQAAAABWUDggSAAAANACAJ0BKhgAEAA+0VSjS6gkoyGwCAEAGglAF2AGDYAA/ur5tjrLKcrXzslqj/+Ico/lHP5N9yAXr1E/fo/ob/629HWR+AAAAEVYSUZyAAAATU0AKgAAAAgAAwEPAAIAAAAKAAAAMgESAAMAAAABAAYAAIglAAQAAAABAAAAPAAAAABTZWNyZXRDYW0AAAIAAQACAAAAAk4AAAAAAgAFAAAAAwAAAFoAAAAAAAAAKwAAAAEAAAAbAAAAAQAAAAEAAAAB";
    internal static byte[] Jpeg => Convert.FromBase64String(JpegB64);

    private static uint Crc(byte[] d) { var c = uint.MaxValue; foreach (var b in d) { c ^= b; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; } return ~c; }
    private static byte[] Chunk(string type, byte[] data)
    {
        var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray(); var o = new byte[body.Length + 8];
        BinaryPrimitives.WriteUInt32BigEndian(o, (uint)data.Length); body.CopyTo(o, 4); BinaryPrimitives.WriteUInt32BigEndian(o.AsSpan(body.Length + 4), Crc(body));
        return o;
    }
    /// <summary>A grey PNG of this size, with more chunks after the first.</summary>
    internal static byte[] Png(int w = 20, int h = 10, params byte[][] extra)
    {
        var head = new byte[13]; BinaryPrimitives.WriteInt32BigEndian(head, w); BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h); head[8] = 8;
        using var z = new MemoryStream(); using (var c = new ZLibStream(z, CompressionLevel.Fastest, true)) c.Write(new byte[Math.Min(1_000_000, (w + 1) * h)]);
        return [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. Chunk("IHDR", head), .. extra.SelectMany(x => x), .. Chunk("IDAT", z.ToArray()), .. Chunk("IEND", [])];
    }
    private static bool Has(byte[] data, string text) => data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;
    private static string Why(byte[] data) { try { PhotoCleaner.Clean(data); return "kept"; } catch (PhotoException e) { return e.Message; } }

    [Test]
    public static void Only_the_picture_is_kept()
    {
        Assert.True(Has(Jpeg, "SecretCam") && Has(Jpeg, "SecretNote"), "the test picture has something to take out");
        var j = PhotoCleaner.Clean([.. Jpeg, .. "ftypmp42 a film"u8]);
        Assert.True(j is { Type: "image/jpeg", Width: 16, Height: 24 } && !Has(j.Data, "Secret") && !Has(j.Data, "ftyp") && !Has(j.Data, "JFIF"), "camera, place, comment and film are gone, and it is measured as it is shown");
        Assert.True(Has(j.Data, "Exif") && j.Data[^2..].SequenceEqual(new byte[] { 0xFF, 0xD9 }), "only which way up is kept");
        Assert.True(PhotoCleaner.Clean(Convert.FromBase64String(ProgressiveB64)) is { Width: 24, Height: 16 } p && !Has(p.Data, "Exif"), "progressive");

        var png = PhotoCleaner.Clean([.. Png(20, 10, Chunk("tEXt", "Secret\0x"u8.ToArray()), Chunk("eXIf", "Secret"u8.ToArray()), Chunk("gAMA", [0, 0, 1, 0])), .. "Secret"u8]);
        Assert.True(png is { Type: "image/png", Width: 20, Height: 10 } && !Has(png.Data, "Secret") && Has(png.Data, "gAMA"), "PNG");
        foreach (var (b64, alpha) in new[] { (WebPB64, false), (WebPLosslessB64, false), (WebPAlphaB64, true) })
        {
            var w = PhotoCleaner.Clean([.. Convert.FromBase64String(b64), .. "Secret"u8]);
            Assert.True(w is { Type: "image/webp", Width: 24, Height: 16 } && !Has(w.Data, "Secret") && !Has(w.Data, "EXIF") && Has(w.Data, "ALPH") == alpha, "WebP, alpha " + alpha);
        }
        foreach (var d in new[] { Jpeg, Convert.FromBase64String(ProgressiveB64), Png(), Convert.FromBase64String(WebPB64), Convert.FromBase64String(WebPLosslessB64), Convert.FromBase64String(WebPAlphaB64) })
        {
            var once = PhotoCleaner.Clean(d).Data;
            Assert.True(PhotoCleaner.Clean(once).Data.SequenceEqual(once), "cleaning again changes nothing");
            // Cut off anywhere, or with any byte changed: refused or kept, never anything else.
            for (var n = 0; n < once.Length; n++) Assert.True(Why(once[..n]) != "kept", $"cut off at {n}");
            var rnd = new Random(5);
            for (var i = 0; i < 3000; i++) { var bad = (byte[])once.Clone(); for (var k = rnd.Next(1, 4); k > 0; k--) bad[rnd.Next(bad.Length)] = (byte)rnd.Next(256); Why(bad); }
        }
    }

    [Test]
    public static void What_is_no_picture_or_too_large_is_refused()
    {
        foreach (var no in new[] { "", "<svg xmlns='http://www.w3.org/2000/svg' onload='alert(1)'/>", "GIF89a.....", "<html><script>alert(1)</script>", "%PDF-1.7", "BM....", "RIFF....WAVE" }) Assert.True(Why(Encoding.ASCII.GetBytes(no)).Contains("isn't a JPEG"), no);
        Assert.True(Why([0xFF, 0xD8, 0xFF, .. "<script>"u8]).Contains("damaged"), "a page that starts as a JPEG");
        Assert.True(Why(Png(9000, 10)).Contains("too many pixels") && Why(Png(7000, 7000)).Contains("too many pixels"), "pixels");
        Assert.True(Why(Png(20, 10, Chunk("ABCD", []))).Contains("can't be used"), "a part nobody knows");
        var crc = Png(); crc[^20] ^= 1; Assert.True(Why(crc).Contains("damaged"), "a wrong checksum");
        Assert.True(Why([.. Png(), .. new byte[PhotoCleaner.MaxBytes]]).Contains("too large"), "bytes");
    }

    [Test]
    public static void The_store_keeps_replaces_survives_bad_files_and_stays_within_its_limits()
    {
        var dir = Path.Combine(Paths.TempData(), "photos");
        var s = new PhotoStore(dir);
        Assert.True(s.List().Count == 0 && !Directory.Exists(dir), "nothing until something is saved");
        var a = s.Save("cable", Jpeg, "Sam", "The <b>blue</b> cable");
        Assert.Throws<PhotoExistsException>(() => s.Save("cable", Png(), "Kim", mustBeNew: true));
        var b = s.Save("cable", Png(), "Kim");
        Assert.True(b.Version != a.Version && b is { Caption: "The <b>blue</b> cable", Type: "image/png", By: "Kim" } && s.List().Count == 1, "replaced, and the caption stays");
        foreach (var bad in new[] { "", "../x", "a/b", "A", "con", "a.b", "-a", new string('a', 65), "a\0" }) { Assert.Throws<PhotoException>(() => s.Save(bad, Jpeg, "")); Assert.True(s.Get(bad) == null && s.Read(bad) == null && !s.Delete(bad), "not a name: " + bad); }
        Assert.Throws<PhotoException>(() => s.SetCaption("cable", new string('x', 201))); Assert.Throws<PhotoException>(() => s.SetCaption("cable", "a\nb"));
        Assert.True(s.SetCaption("cable", " Blue ")!.Caption == "Blue" && s.SetCaption("nope", "x") == null, "caption");

        File.WriteAllBytes(Path.Combine(dir, "raw.img"), Jpeg); File.WriteAllText(Path.Combine(dir, "page.img"), "<script>"); File.WriteAllBytes(Path.Combine(dir, "Bad Name.img"), Png());
        File.WriteAllText(Path.Combine(dir, "cable.json"), "{ nonsense");
        var again = new PhotoStore(dir);
        Assert.True(again.List().Single() is { Id: "cable", Caption: "", Type: "image/png" }, "read again, without the damaged caption");
        Assert.True(again.Problems.Count == 3 && again.Read("raw") == null && again.Problems.Any(p => p.File == "raw.img" && p.Message.Contains("isn't as OpenVP saves")), "a picture with a place in it that was put there by hand isn't used");
        File.WriteAllBytes(Path.Combine(dir, "cable.img"), Jpeg);
        Assert.True(again.Read("cable") == null, "nor one that was changed since");
        Assert.True(s.Delete("cable") && !s.Delete("cable") && !File.Exists(Path.Combine(dir, "cable.json")), "deleted");

        var full = new PhotoStore(Path.Combine(Paths.TempData(), "photos"));
        for (var i = 0; i < PhotoStore.MaxPhotos; i++) full.Save("p" + i, Png(), "");
        Assert.Throws<PhotoException>(() => full.Save("one-more", Png(), "")); full.Save("p1", Jpeg, "");
    }

    [Test]
    public static void A_room_shows_its_own_photo_before_the_shared_one()
    {
        var data = Paths.TempData();
        var lib = new PhotoLibrary(data, 2);
        lib.AddUses(() => [new("box", null, "Playbook"), new("box", 2, "Guide of slot 2"), new("own", 2, "Guide of slot 2")]);
        lib.Shared.Save("box", Jpeg, ""); lib.Slot(1).Save("box", Png(), "");
        Assert.True(lib.Find(1, "box")!.Type == "image/png" && lib.Read(2, "box")!.Value.Photo.Type == "image/jpeg" && lib.Find(1, "own") == null, "own first");
        Assert.True(lib.Uses(null)["box"].Count() == 2 && lib.Uses(1)["box"].Count() == 1 && !lib.Uses(1)["own"].Any() && lib.Uses(null, n => n != 2)["box"].Count() == 1, "where it is used, as far as the caller may know");
    }

    // ------------------------------------------------------------------ a real server

    private const string Book = """
        { "id": "photo-book", "title": "House book", "appliesTo": { "symptoms": ["no-picture"] }, "steps": [
          { "id": "look", "kind": "say", "text": "Push in the blue cable.", "photo": "cable" },
          { "id": "tech", "kind": "say", "audience": "technician", "text": "Open the rack.", "photo": "rack", "ifNotAudience": "ask" },
          { "id": "ask", "kind": "ask", "text": "Better?", "photo": "nobody-took-it", "answers": [ { "id": "yes", "text": "Yes", "next": "good" }, { "id": "no", "text": "No", "next": "bad" } ] },
          { "id": "good", "kind": "end", "result": "fixed", "text": "Done." }, { "id": "bad", "kind": "end", "result": "escalate", "text": "Call someone." } ] }
        """;

    internal static (int Status, byte[] Body, HttpResponseMessage R) Raw(string url, HttpMethod m, string? key = null, byte[]? body = null)
    {
        using var http = new HttpClient();
        var q = new HttpRequestMessage(m, url);
        if (key != null) q.Headers.Authorization = new("Bearer", key);
        if (body != null) q.Content = new ByteArrayContent(body);
        var r = http.Send(q);
        return ((int)r.StatusCode, r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult(), r);
    }
    private static string S(JsonElement j, string key) => j.GetProperty(key).ToString();
    private static string Token(OpsTestServer s, string scope, int[]? slots = null) => S(s.Post("/api/tokens", new { name = scope + slots?.Length, scope, slots }).Json, "token");

    [Test]
    public static void Who_may_see_and_change_photos()
    {
        using var s = new OpsTestServer();
        var prog = Token(s, "programmer"); var viewer = Token(s, "read-only"); var limited = Token(s, "programmer", [2]);
        int Put(string? key, string path, byte[]? body = null) => Raw(s.Url + path, HttpMethod.Put, key, body ?? Jpeg).Status;
        int Get(string? key, string path) => Raw(s.Url + path, HttpMethod.Get, key).Status;
        int Del(string? key, string path) => Raw(s.Url + path, HttpMethod.Delete, key).Status;
        Assert.True(Put(null, "/api/photos/cable") == 401 && Put(viewer, "/api/photos/cable") == 403 && Put(limited, "/api/photos/cable") == 403 && Put(limited, "/api/slots/1/photos/cable") == 403, "who may not");
        Assert.True(Put(prog, "/api/photos/cable") == 200 && Put(limited, "/api/slots/2/photos/cable", Png()) == 200 && Put(prog, "/api/slots/1/photos/rack") == 200, "who may");
        Assert.True(Put(prog, "/api/photos/cable?isNew=1") == 409 && Put(prog, "/api/photos/x", "<svg/>"u8.ToArray()) == 400 && Put(prog, "/api/photos/Bad.Name") == 400 && Put(prog, "/api/photos/x", new byte[PhotoCleaner.MaxBytes + 1]) == 413 && Put(prog, "/api/slots/9/photos/x") == 404, "refused");

        var pic = Raw(s.Url + "/api/slots/1/photos/cable/image", HttpMethod.Get, viewer);
        Assert.True(pic.Status == 200 && pic.R.Content.Headers.ContentType!.MediaType == "image/jpeg" && !Has(pic.Body, "Secret") && pic.R.Headers.GetValues("X-Content-Type-Options").Single() == "nosniff" && pic.R.Headers.GetValues("Content-Security-Policy").Single().Contains("sandbox"), "the shared one, clean, and only ever a picture");
        Assert.Equal("image/png", Raw(s.Url + "/api/slots/2/photos/cable/image", HttpMethod.Get, viewer).R.Content.Headers.ContentType!.MediaType, "slot 2 has its own");
        Assert.True(Get(limited, "/api/slots/1/photos") == 403 && Get(limited, "/api/slots/1/photos/rack/image") == 403 && Get(limited, "/api/slots/2/photos/rack/image") == 404 && Get(limited, "/api/photos/rack/image") == 404 && Get(null, "/api/photos/cable/image") == 401, "another slot's photos stay there");
        Assert.True(Get(viewer, "/api/photos/..%2f..%2fapikey.txt/image") == 404 && Get(viewer, "/api/photos/%2e%2e/image") is 404 or 401, "an id is no path");

        s.Put("/api/playbooks/photo-book", JsonDocument.Parse(Book).RootElement);
        var list = s.Get("/api/photos").Json;
        Assert.True(list.GetProperty("photos").EnumerateArray().Single().GetProperty("usedBy")[0].GetString()!.Contains("House book") && list.GetProperty("missing").EnumerateArray().Select(m => S(m, "id")).SequenceEqual(["nobody-took-it", "rack"]), "used by, and what is missing: " + list.GetRawText());
        Assert.True(Del(viewer, "/api/photos/cable") == 403 && Del(limited, "/api/photos/cable") == 403 && Del(prog, "/api/photos/cable") == 409 && Get(prog, "/api/photos/cable/image") == 200, "in use: asks first");
        Assert.True(s.Put("/api/photos/cable/caption", new { caption = "The blue one" }).Status == 200 && s.Put("/api/photos/cable/caption", new { caption = 5 }).Status == 400 && s.Put("/api/photos/nope/caption", new { caption = "x" }).Status == 404, "caption");
        s.Post("/api/slots/1/lock", new { reason = "live event" });
        Assert.Equal(423, Put(prog, "/api/slots/1/photos/rack"), "a locked slot");
        s.Delete("/api/slots/1/lock");
        var feed = s.Get("/api/activity").Text; Assert.True(feed.Contains("photo.save") && feed.Contains("The blue one") == false, "in the feed");

        var c = McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(s.Url + "/mcp"), AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + limited } })).GetAwaiter().GetResult();
        string Tool(Dictionary<string, object?> args) => string.Concat(c.CallToolAsync("list_playbooks", args).GetAwaiter().GetResult().Content.OfType<TextContentBlock>().Select(b => b.Text));
        var j = JsonDocument.Parse(Tool(new() { ["slot"] = 2 })).RootElement;
        Assert.True(S(j.GetProperty("photos").GetProperty("photos")[0], "caption") == "The blue one" && j.GetProperty("slotPhotos").GetProperty("photos").GetArrayLength() == 1 && j.GetProperty("playbooks").GetArrayLength() > 3, "an assistant knows which there are");
        Assert.True(Tool(new() { ["slot"] = 1 }).Contains("slot 1") , "but not another slot's");
        c.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.True(Del(prog, "/api/photos/cable?used=1") == 200 && Del(prog, "/api/photos/cable") == 404, "deleted");
    }

    [Test]
    public static void With_the_rooms_code_only_the_photo_of_the_step_somebody_is_at()
    {
        using var s = new OpsTestServer();
        s.LoadSample(1); s.LoadSample(2);
        s.Put("/api/playbooks/photo-book", JsonDocument.Parse(Book).RootElement);
        foreach (var (path, body) in new[] { ("/api/photos/cable", Jpeg), ("/api/photos/rack", Jpeg), ("/api/photos/secret", Jpeg), ("/api/slots/2/photos/cable", Png()) }) Raw(s.Url + path, HttpMethod.Put, s.Key, body);
        string Make(int n) => S(s.Post($"/api/slots/{n}/help-page").Json.GetProperty("link"), "path");
        var one = Make(1); var two = Make(2);
        using var phone = new SecClient(s);
        (int Status, byte[] Body, HttpResponseMessage R) Pic(string at, string id) => Raw(s.Url + at + "/photo/" + id, HttpMethod.Get, s.Key);
        Assert.True(Pic(one, "cable").Status == 404, "nothing is shown yet, not even with the access key");
        var v = phone.Post(one + "/trouble/start", new { symptom = "no-picture", playbook = "photo-book" });
        Assert.True(v.Status == 200 && S(v.Json.GetProperty("step").GetProperty("photo"), "id") == "cable" && !v.Text.Contains("\"by\""), "the step has it: " + v.Text);
        var p = Pic(one, "cable");
        Assert.True(p.Status == 200 && p.R.Content.Headers.ContentType!.MediaType == "image/jpeg" && p.R.Headers.CacheControl!.NoStore && p.R.Headers.GetValues("Referrer-Policy").Single() == "no-referrer", "shown");
        foreach (var id in new[] { "rack", "secret", "nobody-took-it", "nope", "..%2frack", "Cable", new string('a', 500) }) Assert.Equal(404, Pic(one, id).Status, "no other: " + id);
        Assert.Equal(404, Pic(two, "cable").Status, "nor with the code of another room");
        Assert.Equal(410, Pic("/r/" + new string('A', 32), "cable").Status, "nor with a made-up one");
        var step = new { session = S(v.Json, "session"), seq = v.Json.GetProperty("seq").GetInt32(), @do = "continue" };
        v = phone.Post(one + "/trouble/step", step);
        Assert.True(S(v.Json, "phase") == "answer" && v.Json.GetProperty("step").GetProperty("photo").ValueKind == JsonValueKind.Null && Pic(one, "cable").Status == 404, "the next step has none: " + v.Text);
        v = phone.Post(two + "/trouble/start", new { symptom = "no-picture", playbook = "photo-book" });
        Assert.Equal("image/png", Pic(two, "cable").R.Content.Headers.ContentType!.MediaType, "room 2 shows its own cable");
        s.Delete("/api/slots/2/help-page");
        Assert.Equal(410, Pic(two, "cable").Status, "and nothing once the code was taken back");
    }

    [Test]
    public static void They_travel_with_an_export_as_far_as_they_fit()
    {
        using var s = new OpsTestServer(); s.LoadSample(1);
        Raw(s.Url + "/api/photos/cable", HttpMethod.Put, s.Key, Jpeg); s.Put("/api/photos/cable/caption", new { caption = "Blue" });
        Raw(s.Url + "/api/slots/1/photos/rack", HttpMethod.Put, s.Key, Png());
        var file = Path.Combine(Paths.TempData(), "x.openvp");
        ArchiveManifest m; using (var f = File.Create(file)) m = new ProcessorExporter(s.Dir, 3, null).Export(f);
        Assert.True(m is { Photos: 2, PhotosLeftOut: 0 } && m.Settings.Contains("photos"), "counted");
        using var t = new OpsTestServer();
        Raw(t.Url + "/api/photos/kept", HttpMethod.Put, t.Key, Png()); Raw(t.Url + "/api/photos/cable", HttpMethod.Put, t.Key, Png()); t.Get("/api/slots/1/photos");
        var done = t.Upload("/api/import", file, null, ("replaceSettings", "true"));
        Assert.Equal(200, done.Status, done.Text);
        var shared = t.Get("/api/photos").Json.GetProperty("photos").EnumerateArray().ToList();
        Assert.True(shared.Select(p => S(p, "id")).SequenceEqual(["cable", "kept"]) && S(shared[0], "caption") == "Blue" && S(shared[0], "type") == "image/jpeg", "laid over what was there: " + t.Get("/api/photos").Text);
        Assert.Equal("rack", S(t.Get("/api/slots/1/photos").Json.GetProperty("photos")[0], "id"), "the slot's own");
    }
}
