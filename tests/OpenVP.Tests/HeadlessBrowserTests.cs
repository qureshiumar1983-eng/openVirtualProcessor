using OpenVP.Server;

namespace OpenVP.Tests;

/// <summary>The browser that takes pictures of the panels opens OpenVP's own page and talks to nobody else by itself.</summary>
public static class HeadlessBrowserTests
{
    [Test]
    public static void The_screenshot_browser_doesnt_phone_home()
    {
        var a = HeadlessBrowser.Arguments(new("http://127.0.0.1:1/", 800, 600, 0, new Dictionary<string, string>()), "/tmp/x");
        foreach (var f in new[] { "--disable-background-networking", "--disable-component-update", "--disable-sync", "--no-first-run", "--no-default-browser-check", "--disable-default-apps", "--disable-domain-reliability" }) Assert.True(a.Contains(f), f);
        Assert.Equal(a.Count, a.Select(x => x.Split('=')[0]).Distinct().Count(), "a switch given twice counts only once");
        var dir = Paths.TempData(); HeadlessBrowser.Quiet(dir);
        Assert.True(File.ReadAllText(Path.Combine(dir, "Default", "Preferences")) is var p && p.Contains("blocked_dictionaries") && p.Contains("\"en-US\""), "no spelling dictionary is fetched for a page with a text field");
    }
}
