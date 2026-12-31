using OpenVP.Core;
using OpenVP.Core.Care;
using OpenVP.Core.Guides;
using OpenVP.Core.Playbooks;
using OpenVP.Core.RoomHelp;
using OpenVP.Core.Security;

namespace OpenVP.Server;

/// <summary>
/// Which photos and playbooks people with a room's QR code can see now. Strangers follow what they read there, so only a person changes it (<see cref="PersonOnly"/>); care tasks and
/// known issues have the same rule in their own endpoints. Shared by REST and MCP.
/// </summary>
public sealed class QrPageWords(Processor processor, RoomHelpLinks links, GuideService guides, CareService care, PlaybookStore books)
{
    private const string What = "change what is on the page behind a room's QR code";

    /// <summary>Why this caller can't change or delete the photo or its caption, or null.</summary>
    /// <param name="slot">The room's own photo, or null for the one for every room.</param>
    public string? WhyNotPhoto(int? slot, string id, Principal? who) => PersonOnly.WhyNot(who, What) is { } no && (slot is { } n ? Shows(n, id) : processor.Slots.Any(s => Shows(s.Number, id))) ? no : null;

    private bool Shows(int slot, string id) =>
        guides.Get(slot) is { Shown: true } g && g.Parts.Any(p => p.Visible && p.ShownPhoto == id)
        || care.List(slot).Any(v => v.Task.HelpPage && v.Task.Photo == id)
        || links.Get(slot) != null && books.List().Any(b => ForVisitors(b.Playbook) && b.Playbook.Steps.Any(s => s switch { SayStep x => x.Photo, AskStep x => x.Photo, _ => null } == id));

    /// <summary>Why this caller can't save this playbook, or null. Before a room has a QR code nobody reads it there; one that is off isn't offered.</summary>
    /// <exception cref="PlaybookFormatException">It has mistakes in it.</exception>
    public string? WhyNotPlaybook(string json, Principal? who)
    {
        if (PersonOnly.WhyNot(who, What) is not { } no || processor.Slots.All(s => links.Get(s.Number) == null)) return null;
        var pb = Playbook.Parse(json);
        if (books.Get(pb.Id)?.Playbook is { } old && ForVisitors(old)) return (pb with { Version = old.Version }).ToJson() == old.ToJson() ? null : no;
        return ForVisitors(pb) ? $"{no} Or save it with \"enabled\": false, so that a person can look at it and turn it on." : null;
    }

    /// <summary>Whether the page could offer it: somebody says what they notice, and that alone brings it up.</summary>
    private static bool ForVisitors(Playbook p) => p.Enabled && (p.AppliesTo.Symptoms.Count > 0 || p.AppliesTo.AlertKinds.Count + p.AppliesTo.FailedTests.Count == 0);
}
