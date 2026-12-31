namespace OpenVP.Core.Playbooks;

public enum PlaybookActStatus { Done, Failed, Unavailable }

/// <param name="Message">What happened, in plain words, for the history.</param>
public sealed record PlaybookActOutcome(PlaybookActStatus Status, string Message);

/// <summary>One action to run. It has already been allowed: the engine checked who it is approved for, permissions and the slot lock.</summary>
/// <param name="Action">What to do, with <c>@names</c> already replaced by this program's control.</param>
public sealed record PlaybookActRequest(string SessionId, string PlaybookId, int PlaybookVersion, string StepId, int Slot, PlaybookAction Action, PlaybookRisk Risk, PlaybookActor By);

/// <summary>The one way a playbook changes a room. Failing is an outcome, not an exception (an exception counts as failed).</summary>
public interface IPlaybookExecutor
{
    Task<PlaybookActOutcome> RunAsync(PlaybookActRequest request, CancellationToken cancel);
}

/// <summary>Runs actions on the processor's slots. Controls are found as everywhere else (<see cref="PanelControls"/>): by id, label or signal name.</summary>
/// <param name="restart">Restarts a slot; defaults to <see cref="Processor.Restart"/>. The server passes its own, which also clears crash history.</param>
/// <param name="pictures">Where the test picture is open; without it a show step can't be done.</param>
public sealed class SlotPlaybookExecutor(Processor processor, Func<int, Task>? restart = null, TestPictures? pictures = null) : IPlaybookExecutor
{
    public async Task<PlaybookActOutcome> RunAsync(PlaybookActRequest request, CancellationToken cancel)
    {
        if (!processor.IsValidSlot(request.Slot)) return new(PlaybookActStatus.Unavailable, $"There's no slot {request.Slot}.");
        var slot = processor.Slot(request.Slot);
        var a = request.Action;
        if (a.Do == PlaybookAction.Restart)
        {
            if (slot.ProgramPath == null) return new(PlaybookActStatus.Unavailable, $"Slot {slot.Number} has no program to restart.");
            slot.Log("Notice", $"Restarting the program: playbook \"{request.PlaybookId}\", step \"{request.StepId}\" ({request.By.Name}).");
            try { await (restart != null ? restart(slot.Number) : Task.Run(() => processor.Restart(slot.Number), CancellationToken.None)).ConfigureAwait(false); }
            catch (Exception e) { return new(PlaybookActStatus.Failed, $"The program didn't restart: {e.Message}"); }
            return slot.State == SlotState.Running ? new(PlaybookActStatus.Done, "The program was restarted.")
                : new(PlaybookActStatus.Failed, $"The program was restarted but is {slot.State}{(slot.LastError is { } err ? " (" + err + ")" : "")}.");
        }

        if (slot.State != SlotState.Running) return new(PlaybookActStatus.Failed, $"The program in slot {slot.Number} isn't running, so its controls do nothing.");
        var said = "";
        if (a.Do == PlaybookAction.Show)
        {
            if (pictures == null) return new(PlaybookActStatus.Unavailable, "There's no test picture here.");
            var (plan, why) = pictures.Plan(slot.Number);
            if (plan is not { Steps: [var step] }) return new(PlaybookActStatus.Unavailable, why ?? "The room model has no single command for it.");
            a = PlaybookAction.For(step);
            said = plan.Text + " ";
            // Controls are found by more than the signal's name; it has to come out at exactly the planned signal.
            try { if (PanelControls.Resolve(slot, step.Signal).Drive != step.Signal) return new(PlaybookActStatus.Unavailable, "The program has another control with that signal's name."); }
            catch (ControlNotFoundException e) { return new(PlaybookActStatus.Unavailable, e.Message); }
        }
        ResolvedControl c;
        try { c = PanelControls.Resolve(slot, a.Control ?? ""); }
        catch (ControlNotFoundException e) { return new(PlaybookActStatus.Unavailable, e.Message); }
        if (a.Do == PlaybookAction.Set)
        {
            object value;
            try { value = PanelControls.ParseValue(c.SigKind, a.Value); }
            catch (FormatException e) { return new(PlaybookActStatus.Failed, e.Message); }
            return slot.ForceSignal(c.Drive, value) ? new(PlaybookActStatus.Done, $"{said}Set {c.Label} to {a.Value}.") : Gone();
        }
        if (c.SigKind != SigKind.Digital) return new(PlaybookActStatus.Failed, $"{c.Label} isn't a button, so it can't be pressed.");
        if (!slot.ForceSignal(c.Drive, SigValue.True)) return Gone();
        // Always let go, also when it is cancelled: a button left held keeps doing what it does.
        try { await Task.Delay(a.HoldMs, cancel).ConfigureAwait(false); }
        finally { slot.ForceSignal(c.Drive, SigValue.False); }
        return new(PlaybookActStatus.Done, $"{said}Pressed {c.Label}.");

        PlaybookActOutcome Gone() => new(PlaybookActStatus.Unavailable, $"The program has no {c.Label} any more.");
    }
}
