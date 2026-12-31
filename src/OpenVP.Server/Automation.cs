using OpenVP.Core.Ops;
using OpenVP.Core.Security;
using OpenVP.Core.SelfHealing;
using OpenVP.Core.Triggers;

namespace OpenVP.Server;

/// <summary>What goes on acting without anybody signed in, and for whom: for the question before an account is deleted, and for the setup audit.</summary>
public sealed class Automation(TriggerService triggers, Scheduler schedules, SelfHealService? selfHealing, DeployService deploys)
{
    private sealed record Item(Author? Author, int? Slot, string Text);

    private IEnumerable<Item> All() =>
        triggers.AllOn().Select(t => new Item(t.Trigger.Author, t.Slot, $"the trigger “{t.Trigger.Name}” of slot {t.Slot}"))
            .Concat(schedules.List().Where(s => s.Def is { Enabled: true, Action.Acts: true }).Select(s => new Item(s.Def.Author, s.Def.Action.Slot, $"the schedule “{s.Def.Name}”{(s.Def.Action.Slot is { } n ? $" for slot {n}" : "")}")))
            .Concat((selfHealing?.On() ?? []).Select(s => new Item(s.Author, s.Slot, $"self-healing in slot {s.Slot}")))
            .Concat(deploys.List().Where(d => !DeployState.Over(d.State)).Select(d => new Item(d.Author, null, $"the deploy of {d.Program}")));

    /// <summary>What runs for this account or token.</summary>
    public IReadOnlyList<string> Of(string kind, string id) => All().Where(i => i.Author?.Kind == kind && i.Author.Id == id).Select(i => i.Text).ToList();

    /// <summary>What was set up before OpenVP kept for whom it runs, in one slot, or in none (null).</summary>
    public IReadOnlyList<string> Unowned(int? slot) => All().Where(i => i.Author == null && i.Slot == slot).Select(i => i.Text).ToList();

    /// <summary>Accounts have changed: what runs for somebody who may not do it any more stops now, not when it is next due.</summary>
    public void CheckAuthors() { triggers.CheckAuthors(); schedules.CheckAuthors(); selfHealing?.CheckAuthors(); }
}
