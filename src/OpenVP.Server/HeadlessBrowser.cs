using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenVP.Server;

/// <summary>The browser couldn't be found, started or driven. The message says why, for the person.</summary>
public sealed class HeadlessBrowserException(string message) : Exception(message);

/// <summary>
/// Takes a picture of a page with a Chromium-based browser (Chrome, Edge, Chromium, Brave) already on the computer, run headless and
/// driven over its DevTools protocol on a WebSocket (no extra package: <see cref="ClientWebSocket"/> and <see cref="Process"/>). The
/// browser gets a fresh, empty profile in a temporary folder that is deleted afterwards. OpenVP doesn't ship a browser: when none is found
/// the caller gets a <see cref="HeadlessBrowserException"/> and shows something else.
/// </summary>
public static class HeadlessBrowser
{
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    /// <summary>
    /// The browser to use: <paramref name="configured"/> (a path; <c>off</c> for none) when given, else the first Chrome, Edge, Chromium or
    /// Brave found in the usual places for this OS, on the PATH, or in a Playwright browser folder. Null when there is none.
    /// </summary>
    public static string? Find(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var c = configured.Trim().Trim('"');
            if (c.Equals("off", StringComparison.OrdinalIgnoreCase) || c.Equals("none", StringComparison.OrdinalIgnoreCase)) return null;
            if (File.Exists(c)) return c;
            if (Directory.Exists(c)) return Candidates(c).FirstOrDefault(File.Exists);
            return OnPath(c);
        }
        foreach (var p in Candidates(null)) if (File.Exists(p)) return p;
        foreach (var n in new[] { "google-chrome", "google-chrome-stable", "chromium", "chromium-browser", "microsoft-edge", "microsoft-edge-stable", "brave-browser", "chrome", "msedge" })
            if (OnPath(n) is { } hit) return hit;
        return null;
    }

    private static IEnumerable<string> Candidates(string? root)
    {
        if (root != null)
        {
            // A folder: a browser in it, or a Playwright-style folder of browsers.
            foreach (var n in new[] { "chrome", "chrome.exe", "msedge.exe", "chromium", "chrome-headless-shell", "Google Chrome" }) yield return Path.Combine(root, n);
            foreach (var p in Playwright(root)) yield return p;
            yield break;
        }
        if (OperatingSystem.IsWindows())
        {
            foreach (var env in new[] { "ProgramFiles", "ProgramFiles(x86)", "LocalAppData" })
            {
                var b = Environment.GetEnvironmentVariable(env);
                if (string.IsNullOrEmpty(b)) continue;
                yield return Path.Combine(b, "Google", "Chrome", "Application", "chrome.exe");
                yield return Path.Combine(b, "Microsoft", "Edge", "Application", "msedge.exe");
                yield return Path.Combine(b, "Chromium", "Application", "chrome.exe");
                yield return Path.Combine(b, "BraveSoftware", "Brave-Browser", "Application", "brave.exe");
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var apps in new[] { "/Applications", Path.Combine(home, "Applications") })
            {
                yield return Path.Combine(apps, "Google Chrome.app", "Contents", "MacOS", "Google Chrome");
                yield return Path.Combine(apps, "Microsoft Edge.app", "Contents", "MacOS", "Microsoft Edge");
                yield return Path.Combine(apps, "Chromium.app", "Contents", "MacOS", "Chromium");
                yield return Path.Combine(apps, "Brave Browser.app", "Contents", "MacOS", "Brave Browser");
            }
        }
        else
        {
            foreach (var p in new[] { "/usr/bin/google-chrome", "/usr/bin/google-chrome-stable", "/usr/bin/chromium", "/usr/bin/chromium-browser", "/snap/bin/chromium",
                         "/usr/bin/microsoft-edge", "/usr/bin/microsoft-edge-stable", "/opt/google/chrome/chrome", "/opt/microsoft/msedge/msedge", "/usr/bin/brave-browser" })
                yield return p;
        }
        // Browsers installed for Playwright (npx playwright install chromium).
        var pw = Environment.GetEnvironmentVariable("PLAYWRIGHT_BROWSERS_PATH");
        if (!string.IsNullOrEmpty(pw) && pw != "0") foreach (var p in Playwright(pw)) yield return p;
        var cache = OperatingSystem.IsWindows() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ms-playwright")
            : OperatingSystem.IsMacOS() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Caches", "ms-playwright")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "ms-playwright");
        foreach (var p in Playwright(cache)) yield return p;
        if (OperatingSystem.IsLinux()) foreach (var p in Playwright("/opt/pw-browsers")) yield return p;
    }

    private static IEnumerable<string> Playwright(string root)
    {
        string[] dirs;
        try { dirs = Directory.Exists(root) ? Directory.GetDirectories(root, "chromium*").OrderByDescending(d => d, StringComparer.Ordinal).ToArray() : Array.Empty<string>(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var d in dirs)
        {
            yield return Path.Combine(d, "chrome-linux64", "chrome");
            yield return Path.Combine(d, "chrome-linux", "chrome");
            yield return Path.Combine(d, "chrome-win64", "chrome.exe");
            yield return Path.Combine(d, "chrome-win", "chrome.exe");
            yield return Path.Combine(d, "chrome-mac", "Chromium.app", "Contents", "MacOS", "Chromium");
            yield return Path.Combine(d, "chrome-mac-arm64", "Chromium.app", "Contents", "MacOS", "Chromium");
            yield return Path.Combine(d, "chrome-headless-shell-linux64", "chrome-headless-shell");
        }
    }

    private static string? OnPath(string name)
    {
        if (name.Contains(Path.DirectorySeparatorChar) || name.Contains('/')) return null;
        var exts = OperatingSystem.IsWindows() ? new[] { ".exe", "" } : new[] { "" };
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var e in exts)
            {
                var p = Path.Combine(dir, name + e);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    /// <summary>What to capture.</summary>
    /// <param name="Headers">Sent with every request the page makes (the caller's own sign-in).</param>
    /// <param name="Script">Run in the page after it loaded and settled (e.g. click a tab), then it settles again.</param>
    /// <param name="FullPage">Capture the whole page height (up to <see cref="MaxHeight"/>), not just the window.</param>
    public sealed record Shot(string Url, int Width, int Height, int SettleMs, IReadOnlyDictionary<string, string> Headers, string? Script = null, bool FullPage = false);

    public const int MaxHeight = 4000;

    /// <summary>What the browser is started with. It opens one page of this OpenVP and nothing else, so everything it would do on the internet by itself is off: updates of itself and its parts, sync, first-run checks, reports. See also <see cref="Quiet"/>.</summary>
    public static List<string> Arguments(Shot shot, string profile) =>
    [
        "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--hide-scrollbars", "--mute-audio",
        "--no-proxy-server", "--disable-extensions", "--disable-background-networking", "--disable-sync", "--disable-component-update",
        "--disable-default-apps", "--disable-domain-reliability", "--no-pings",
        "--ignore-certificate-errors", "--remote-debugging-port=0", "--remote-debugging-address=127.0.0.1",
        $"--user-data-dir={profile}", $"--window-size={shot.Width},{shot.Height}", "about:blank"
    ];

    // The languages Chrome has spelling dictionaries for.
    private static readonly string[] Dictionaries = ("af bg ca cs cy da de de-AT de-CH de-DE el en en-AU en-CA en-GB en-US es es-419 es-AR es-ES es-MX es-US et fa fo fr fr-FR he hi hr hu hy id it it-IT ko "
        + "lt lv nb nl pl pt pt-BR pt-PT ro ru sh sk sl sq sr sv ta tg tr uk vi").Split(' ');

    /// <summary>No switch stops this one: for a page with a text field Chrome downloads a spelling dictionary (from redirector.gvt1.com), unless the new profile says that the language is blocked.</summary>
    public static void Quiet(string profile)
    {
        var dir = Directory.CreateDirectory(Path.Combine(profile, "Default")).FullName;
        File.WriteAllText(Path.Combine(dir, "Preferences"), JsonSerializer.Serialize(new { browser = new { enable_spellchecking = false }, spellcheck = new { blocked_dictionaries = Dictionaries } }));
    }

    /// <summary>A PNG of the page. Throws <see cref="HeadlessBrowserException"/> if it can't be taken within <paramref name="timeout"/>.</summary>
    public static async Task<byte[]> Screenshot(string browser, Shot shot, TimeSpan timeout)
    {
        if (!await OneAtATime.WaitAsync(timeout)) throw new HeadlessBrowserException("Another screenshot is still being taken. Try again in a moment.");
        var profile = Directory.CreateTempSubdirectory("openvp-shot-").FullName;
        Process? proc = null;
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            Quiet(profile);
            var args = Arguments(shot, profile);
            // Chromium refuses to start its sandbox as root (in a container, typically).
            if (OperatingSystem.IsLinux() && Environment.UserName == "root") args.Insert(0, "--no-sandbox");
            var psi = new ProcessStartInfo(browser) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            var stderr = new StringBuilder();
            try { proc = Process.Start(psi) ?? throw new HeadlessBrowserException($"Couldn't start the browser at {browser}."); }
            catch (System.ComponentModel.Win32Exception e) { throw new HeadlessBrowserException($"Couldn't start the browser at {browser}: {e.Message}"); }
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) if (stderr.Length < 4000) stderr.AppendLine(e.Data); };
            proc.OutputDataReceived += (_, _) => { };
            proc.BeginErrorReadLine(); proc.BeginOutputReadLine();

            // The browser writes the port it chose and the browser target's path to DevToolsActivePort in its profile.
            var portFile = Path.Combine(profile, "DevToolsActivePort");
            string[]? lines = null;
            while (lines == null)
            {
                if (proc.HasExited) { string err; lock (stderr) err = stderr.ToString(); throw new HeadlessBrowserException($"The browser at {browser} quit at once (exit code {proc.ExitCode}). {Last(err)}"); }
                if (cts.IsCancellationRequested) throw new HeadlessBrowserException("The browser didn't start in time.");
                try { if (File.Exists(portFile)) { var l = (await File.ReadAllTextAsync(portFile, cts.Token)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); if (l.Length >= 2) lines = l; } }
                catch (IOException) { }
                if (lines == null) await Task.Delay(50, cts.Token);
            }

            await using var cdp = await Cdp.Connect(new Uri($"ws://127.0.0.1:{lines[0]}{lines[1]}"), cts.Token);
            var target = await cdp.Send("Target.createTarget", new JsonObject { ["url"] = "about:blank" }, null, cts.Token);
            var attached = await cdp.Send("Target.attachToTarget", new JsonObject { ["targetId"] = target["targetId"]!.GetValue<string>(), ["flatten"] = true }, null, cts.Token);
            var session = attached["sessionId"]!.GetValue<string>();

            await cdp.Send("Page.enable", new JsonObject(), session, cts.Token);
            await cdp.Send("Network.enable", new JsonObject(), session, cts.Token);
            if (shot.Headers.Count > 0)
            {
                var h = new JsonObject();
                foreach (var (k, v) in shot.Headers) h[k] = v;
                await cdp.Send("Network.setExtraHTTPHeaders", new JsonObject { ["headers"] = h }, session, cts.Token);
            }
            await cdp.Send("Emulation.setDeviceMetricsOverride", new JsonObject { ["width"] = shot.Width, ["height"] = shot.Height, ["deviceScaleFactor"] = 1, ["mobile"] = false }, session, cts.Token);
            var loaded = cdp.WaitFor("Page.loadEventFired", session);
            var nav = await cdp.Send("Page.navigate", new JsonObject { ["url"] = shot.Url }, session, cts.Token);
            if (nav["errorText"] is JsonValue ev && ev.GetValue<string>() is { Length: > 0 } navErr) throw new HeadlessBrowserException($"The browser couldn't open {shot.Url}: {navErr}");
            await Task.WhenAny(loaded, Task.Delay(Math.Min(10_000, (int)timeout.TotalMilliseconds / 2), cts.Token));
            await Task.Delay(Math.Clamp(shot.SettleMs, 0, 30_000), cts.Token);
            if (!string.IsNullOrEmpty(shot.Script))
            {
                await cdp.Send("Runtime.evaluate", new JsonObject { ["expression"] = shot.Script, ["awaitPromise"] = true }, session, cts.Token);
                await Task.Delay(Math.Clamp(shot.SettleMs / 2, 100, 5_000), cts.Token);
            }
            var cap = new JsonObject { ["format"] = "png" };
            if (shot.FullPage)
            {
                var m = await cdp.Send("Page.getLayoutMetrics", new JsonObject(), session, cts.Token);
                var size = m["cssContentSize"] ?? m["contentSize"];
                var h = Math.Min(MaxHeight, Math.Max(shot.Height, (int)Math.Ceiling(size?["height"]?.GetValue<double>() ?? shot.Height)));
                cap["captureBeyondViewport"] = true;
                cap["clip"] = new JsonObject { ["x"] = 0, ["y"] = 0, ["width"] = shot.Width, ["height"] = h, ["scale"] = 1 };
            }
            var pic = await cdp.Send("Page.captureScreenshot", cap, session, cts.Token);
            var png = Convert.FromBase64String(pic["data"]!.GetValue<string>());
            try { await cdp.Send("Browser.close", new JsonObject(), null, new CancellationTokenSource(2000).Token); } catch { /* killed below */ }
            return png;
        }
        catch (OperationCanceledException) { throw new HeadlessBrowserException($"The screenshot took longer than {timeout.TotalSeconds:0} s and was given up."); }
        catch (WebSocketException e) { throw new HeadlessBrowserException("Lost the connection to the browser: " + e.Message); }
        finally
        {
            if (proc != null)
            {
                try { if (!proc.WaitForExit(2000)) proc.Kill(entireProcessTree: true); } catch { }
                try { proc.WaitForExit(3000); } catch { }
                proc.Dispose();
            }
            for (var i = 0; i < 5; i++)
            {
                try { Directory.Delete(profile, true); break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
            }
            OneAtATime.Release();
        }
    }

    private static string Last(string err)
    {
        var l = err.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return l.Length == 0 ? "" : "It said: " + string.Join(" ", l.TakeLast(3));
    }

    /// <summary>A minimal DevTools protocol client: commands with ids, flat sessions, and waiting for one event.</summary>
    private sealed class Cdp : IAsyncDisposable
    {
        private readonly ClientWebSocket _ws;
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode>> _pending = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _events = new();
        private readonly SemaphoreSlim _send = new(1, 1);
        private readonly CancellationTokenSource _stop = new();
        private Task? _reader;
        private int _id;

        private Cdp(ClientWebSocket ws) => _ws = ws;

        public static async Task<Cdp> Connect(Uri uri, CancellationToken ct)
        {
            var ws = new ClientWebSocket();
            ws.Options.Proxy = null;
            await ws.ConnectAsync(uri, ct);
            var c = new Cdp(ws);
            c._reader = Task.Run(c.Read);
            return c;
        }

        /// <summary>The next time this event arrives (from now on; an earlier one doesn't count).</summary>
        public Task WaitFor(string method, string? session)
        {
            var t = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _events[method + "|" + session] = t;
            return t.Task;
        }

        public async Task<JsonNode> Send(string method, JsonObject args, string? session, CancellationToken ct)
        {
            var id = Interlocked.Increment(ref _id);
            var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;
            var msg = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = args };
            if (session != null) msg["sessionId"] = session;
            var bytes = Encoding.UTF8.GetBytes(msg.ToJsonString());
            await _send.WaitAsync(ct);
            try { await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct); }
            finally { _send.Release(); }
            using (ct.Register(() => tcs.TrySetCanceled()))
                return await tcs.Task;
        }

        private async Task Read()
        {
            var buf = new byte[64 * 1024];
            using var ms = new MemoryStream();
            try
            {
                while (_ws.State == WebSocketState.Open && !_stop.IsCancellationRequested)
                {
                    var r = await _ws.ReceiveAsync(buf, _stop.Token);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    ms.Write(buf, 0, r.Count);
                    if (!r.EndOfMessage) continue;
                    JsonNode? node;
                    try { node = JsonNode.Parse(ms.GetBuffer().AsSpan(0, (int)ms.Length)); } catch (JsonException) { node = null; }
                    ms.SetLength(0);
                    if (node is not JsonObject o) continue;
                    if (o["id"] is JsonValue idv && _pending.TryRemove(idv.GetValue<int>(), out var tcs))
                    {
                        if (o["error"] is JsonObject err) tcs.TrySetException(new HeadlessBrowserException("The browser refused a request: " + (err["message"]?.ToString() ?? err.ToJsonString())));
                        else tcs.TrySetResult(o["result"] ?? new JsonObject());
                    }
                    else if (o["method"]?.ToString() is { } m)
                    {
                        var key = m + "|" + o["sessionId"]?.ToString();
                        if (_events.TryRemove(key, out var waiting)) waiting.TrySetResult(true);
                    }
                }
            }
            catch (Exception) { /* closed */ }
            foreach (var p in _pending.Values) p.TrySetException(new HeadlessBrowserException("The browser closed the connection."));
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            try { if (_ws.State == WebSocketState.Open) await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", new CancellationTokenSource(1000).Token); } catch { }
            try { if (_reader != null) await _reader.WaitAsync(TimeSpan.FromSeconds(2)); } catch { }
            _ws.Dispose();
        }
    }
}
