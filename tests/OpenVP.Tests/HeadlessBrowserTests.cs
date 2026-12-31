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
        Assert.True(a.Any(x => x.StartsWith("--host-resolver-rules=") && x.Contains("*.gvt1.com ~NOTFOUND")), "and what is left of it goes nowhere");
        Assert.Equal(a.Count, a.Select(x => x.Split('=')[0]).Distinct().Count(), "a switch given twice counts only once");
    }
}
