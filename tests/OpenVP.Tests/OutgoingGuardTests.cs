using System.Net;
using OpenVP.Core.Integrations;
using OpenVP.Core.Power;

namespace OpenVP.Tests;

/// <summary>An IPv6 address that stands for an IPv4 address is judged as that one.</summary>
public static class OutgoingGuardTests
{
    [Test]
    public static void Every_way_to_write_the_metadata_address_is_refused()
    {
        foreach (var a in new[] { "169.254.169.254", "::ffff:a9fe:a9fe", "::169.254.169.254", "2002:a9fe:a9fe::1", "2001:0:a9fe:a9fe::", "2001:0:808:808:0:0:5601:5601", "64:ff9b::a9fe:a9fe",
            "64:ff9b:1::a9fe:a9fe", "64:ff9b:1:a9fe:a9:fe00::", "64:ff9b:1:a9:fe:a900::", "fd00:ec2::254", "fe80::1", "::", "2002:0:0::" })
            Assert.True(OutgoingGuard.Refusal(IPAddress.Parse(a), true) != null, a + " with private addresses allowed");
    }

    [Test]
    public static void Private_addresses_in_disguise_follow_the_setting()
    {
        foreach (var a in new[] { "2002:7f00:1::1", "2002:a00:5::1", "::10.0.0.5", "2001:0:808:808::f5ff:fffa", "64:ff9b::a00:5", "64:ff9b:1::c0a8:101", "::1", "127.0.0.1", "fd00::5" })
        {
            Assert.True(OutgoingGuard.Refusal(IPAddress.Parse(a), false) != null, a + " from outside");
            if (!a.StartsWith("64:ff9b:1")) Assert.True(OutgoingGuard.Refusal(IPAddress.Parse(a), true) == null, a + " when private is allowed: " + OutgoingGuard.Refusal(IPAddress.Parse(a), true));
        }
        foreach (var a in new[] { "8.8.8.8", "2606:4700::1111", "2002:808:808::1", "64:ff9b::808:808", "2001:db8::1" }) Assert.True(OutgoingGuard.Refusal(IPAddress.Parse(a), false) == null, a + " is a public one");
    }

    [Test]
    public static void An_outlet_cant_be_the_metadata_address()
    {
        foreach (var a in new[] { "fd00:ec2::254", "2002:a00:5::1", "::10.0.0.5" }) Assert.True(PowerNetwork.WhyNever(IPAddress.Parse(a)) != null, a);
        Assert.True(PowerNetwork.WhyNever(IPAddress.Parse("fd00:ec2::253")) == null && PowerNetwork.WhyNever(IPAddress.Parse("10.99.98.97")) == null, "others of a private network may");
        Assert.Throws<ArgumentException>(() => new PowerNetwork(Paths.TempData()).SetAllowed(["fd00:ec2::254"]));
    }
}
