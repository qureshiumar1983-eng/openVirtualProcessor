using OpenVP.Core;
using OpenVP.Core.Testing;

namespace OpenVP.Server;

/// <summary>
/// Pictures for a suite's screenshot steps, taken by <see cref="HeadlessBrowser"/>. A suite run over MCP uses its caller's own access. A room check may run at
/// night with nobody signed in: the browser then opens the panel as this computer, so it only opens OpenVP's own panel pages, never an uploaded CH5 project,
/// whose scripts would get that access too.
/// </summary>
internal static class SuitePictures
{
    /// <param name="self">This server's address when it lets this computer in without signing in, else null.</param>
    public static Func<PictureRequest, CancellationToken, Task<PictureResult>> ByItself(Processor processor, string? browser, Func<Uri?> self) => (r, _) =>
        self() is { } url ? Take(processor, browser, url.GetLeftPart(UriPartial.Authority), new Dictionary<string, string>(), r, uploadedPages: false)
            : Task.FromResult(new PictureResult(null, "OpenVP asks for a sign-in on its own computer too, so a room check can't open the panel."));

    public static async Task<PictureResult> Take(Processor processor, string? browser, string baseUrl, IReadOnlyDictionary<string, string> headers, PictureRequest r, bool uploadedPages)
    {
        if (HeadlessBrowser.Find(browser) is not { } exe) return new(null, "no browser was found on the OpenVP computer, or pictures are switched off.");
        string path;
        string? script = null;
        var store = new SmartGraphicsStore(processor.DataDirectory);
        if (store.List().FirstOrDefault(i => i.Slot == r.Slot && (r.IpId == null || i.IpId == r.IpId)) is { } sg && store.Get(r.Slot, sg.IpId) is { } project)
        {
            if (!string.IsNullOrWhiteSpace(r.Page))
            {
                int index;
                try { index = PanelUi.ResolvePage(project, r.Page); }
                catch (PanelUiException e) { return new(null, e.Message); }
                script = $"(() => {{ const b = document.querySelectorAll('.sg-tabs button'); if (b[{index}]) b[{index}].click(); }})()";
            }
            path = $"/sgpanel.html?src={r.Slot}:{sg.IpId:X2}&slot={r.Slot}&ipid={sg.IpId:X2}&kiosk=1";
        }
        else if (new Ch5Panels(processor.DataDirectory).List().FirstOrDefault(i => i.Slot == r.Slot && (r.IpId == null || i.IpId == r.IpId)) is { } ch5)
        {
            if (!uploadedPages) return new(null, "a room check doesn't take pictures of a CH5 panel.");
            path = $"/emulate/{r.Slot}/{ch5.IpId:X2}/as/{r.Slot}/{ch5.IpId:X2}/?kiosk=1";
        }
        else if (r.IpId is { } ip) return new(null, $"slot {r.Slot} has no panel project for IP ID {ip:X2}.");
        else path = $"/autopanel.html?slot={r.Slot}&kiosk=1";
        try { return new(await HeadlessBrowser.Screenshot(exe, new HeadlessBrowser.Shot(baseUrl + path, 1024, 600, 1500, headers, script), TimeSpan.FromSeconds(45)), null); }
        catch (HeadlessBrowserException e) { return new(null, e.Message); }
    }
}
