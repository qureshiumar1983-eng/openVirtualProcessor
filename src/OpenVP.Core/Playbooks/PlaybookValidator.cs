using OpenVP.Core.Alerts;

namespace OpenVP.Core.Playbooks;

/// <summary>One thing wrong with a playbook: the step (its id, or "step 3" when it has none; null for the playbook itself) and what.</summary>
public sealed record PlaybookProblem(string? Step, string Message)
{
    public override string ToString() => Step == null ? Message : $"{Step}: {Message}";
}

/// <summary>
/// Checks that a playbook can be followed: every target exists, every step can be reached, and from every step there is a way to an end. A loop is fine
/// ("try it again") as long as something leads out of it.
/// </summary>
public static class PlaybookValidator
{
    public static List<PlaybookProblem> Validate(Playbook pb)
    {
        var problems = new List<PlaybookProblem>();
        void Bad(string? step, string message) => problems.Add(new PlaybookProblem(step, message));

        if (!Playbook.IsValidId(pb.Id)) Bad(null, $"The id \"{Short(pb.Id)}\" can't be used. Use lower-case letters, digits and dashes, 64 at most.");
        Text(null, "title", pb.Title, Playbook.MaxTitle);
        if (pb.Description != null) Text(null, "description", pb.Description, Playbook.MaxText, true);
        if (pb.Version < 1) Bad(null, "The version is a whole number, 1 or more.");

        var a = pb.AppliesTo;
        if (!a.SaysWhy && !a.SaysWhere && pb.When == null) Bad(null, "Say what the playbook is for: at least one thing in \"appliesTo\", or a \"when\" condition.");
        Tokens("symptoms", a.Symptoms); Tokens("deviceKinds", a.DeviceKinds); Tokens("roomTypes", a.RoomTypes);
        if (a.AlertKinds.Count > Playbook.MaxListItems) Bad(null, $"\"alertKinds\" can have at most {Playbook.MaxListItems} items.");
        foreach (var k in a.AlertKinds.Where(k => !AlertKinds.IsKnown(k)).Take(5)) Bad(null, $"There's no alert kind \"{Short(k)}\". Known: {string.Join(", ", AlertKinds.All.Select(x => x.Id))}.");
        if (a.FailedTests.Count > Playbook.MaxListItems) Bad(null, $"\"failedTests\" can have at most {Playbook.MaxListItems} items.");
        foreach (var t in a.FailedTests.Take(Playbook.MaxListItems)) Pattern("failedTests", t);
        if (a.Maker != null) Pattern("maker", a.Maker);
        if (a.Model != null) Pattern("model", a.Model);
        if (pb.When is { ForMs: > 0 }) Bad(null, "\"when\" is looked at once, so it can't have a \"for\" time.");

        if (pb.Steps.Count == 0) { Bad(null, "The playbook has no steps."); return problems; }
        if (pb.Steps.Count > Playbook.MaxSteps) { Bad(null, $"A playbook can have at most {Playbook.MaxSteps} steps."); return problems; }

        var byId = new Dictionary<string, PlaybookStep>(StringComparer.Ordinal);
        foreach (var s in pb.Steps)
        {
            if (!Playbook.IsValidId(s.Id)) Bad(Short(s.Id), "The step id can't be used. Use lower-case letters, digits and dashes, 64 at most.");
            if (!byId.TryAdd(s.Id, s)) Bad(Short(s.Id), "Two steps have this id.");
            Text(s.Id, "text", s.Text, Playbook.MaxText);
            Check(s);
        }

        var ok = true;
        foreach (var s in pb.Steps)
            foreach (var (prop, target) in s.Targets())
                if (!byId.ContainsKey(target)) { ok = false; Bad(s.Id, $"{prop} goes to \"{Short(target)}\", which isn't a step."); }

        if (!pb.Steps.Any(s => s is EndStep)) { Bad(null, "The playbook never ends: add at least one \"end\" step with \"result\": fixed, not-fixed or escalate."); return problems; }
        if (!ok || byId.Count != pb.Steps.Count) return problems; // the rest would only repeat it

        // Reached from the first step?
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var todo = new Stack<string>([pb.Steps[0].Id]);
        while (todo.TryPop(out var id))
            if (reached.Add(id))
                foreach (var (_, t) in byId[id].Targets()) todo.Push(t);
        foreach (var s in pb.Steps.Where(s => !reached.Contains(s.Id))) Bad(s.Id, "Nothing leads to this step.");

        // Can every step get to an end? Walk back from the ends.
        var into = pb.Steps.SelectMany(s => s.Targets().Select(t => (t.Target, From: s.Id))).ToLookup(x => x.Target, x => x.From);
        var exits = new HashSet<string>(StringComparer.Ordinal);
        todo = new Stack<string>(pb.Steps.Where(s => s is EndStep).Select(s => s.Id));
        while (todo.TryPop(out var id))
            if (exits.Add(id))
                foreach (var f in into[id]) todo.Push(f);
        var stuck = pb.Steps.Where(s => reached.Contains(s.Id) && !exits.Contains(s.Id)).Select(s => s.Id).ToList();
        if (stuck.Count > 0) Bad(stuck[0], $"There's no way to an end from here: {string.Join(", ", stuck.Take(10))} only lead{(stuck.Count == 1 ? "s" : "")} back to {(stuck.Count == 1 ? "itself" : "each other")}.");
        return problems;

        void Check(PlaybookStep step)
        {
            switch (step)
            {
                case SayStep s: Photo(s.Id, s.Photo); break;
                case AskStep s:
                    Photo(s.Id, s.Photo);
                    if (s.Answers.Count is < 2 or > Playbook.MaxAnswers) Bad(s.Id, $"A question needs 2 to {Playbook.MaxAnswers} answers.");
                    foreach (var x in s.Answers)
                    {
                        if (!Playbook.IsValidId(x.Id)) Bad(s.Id, $"The answer id \"{Short(x.Id)}\" can't be used. Use lower-case letters, digits and dashes.");
                        Text(s.Id, $"answer \"{Short(x.Id)}\"", x.Text, 200);
                    }
                    if (s.Answers.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != s.Answers.Count) Bad(s.Id, "Two answers have the same id.");
                    if (s.TimeoutSeconds.HasValue != (s.OnTimeout != null)) Bad(s.Id, "\"timeoutSeconds\" and \"onTimeout\" go together: give both or neither.");
                    break;
                case CheckStep s:
                    if (s.Condition.Signals.Count == 0) Bad(s.Id, "The condition reads no signal, so it would always give the same answer.");
                    if (s.WithinSeconds is < 0 or > Playbook.MaxWithinSeconds) Bad(s.Id, $"\"withinSeconds\" must be from 0 to {Playbook.MaxWithinSeconds}.");
                    if (s.Condition.ForMs > 0 && s.Condition.ForMs >= s.WithinSeconds * 1000L) Bad(s.Id, "The condition's \"for\" time has to be shorter than \"withinSeconds\", or it can never pass.");
                    break;
                case ActStep s:
                    var act = s.Action;
                    if (!PlaybookAction.Kinds.Contains(act.Do)) Bad(s.Id, $"\"do\" is one of {string.Join(", ", PlaybookAction.Kinds)}.");
                    var restart = act.Do == PlaybookAction.Restart;
                    if (restart && (act.Control != null || act.Value != null)) Bad(s.Id, "A restart takes no \"control\" or \"value\".");
                    var show = act.Do == PlaybookAction.Show;
                    if (show && (act.Control != null || act.Value != null)) Bad(s.Id, "\"show\" takes no \"control\" or \"value\": the source is chosen on the test picture's page.");
                    if (show && s.Risk == PlaybookRisk.Low) Bad(s.Id, "Showing the test picture replaces what is on the display, so its risk is medium or high.");
                    if (!restart && !show && (string.IsNullOrWhiteSpace(act.Control) || act.Control.Length > 300)) Bad(s.Id, "\"control\" is missing or too long: which button or control.");
                    if (act.Do == PlaybookAction.Set && act.Value == null) Bad(s.Id, "\"set\" needs a \"value\".");
                    if (act.Do == PlaybookAction.Press && act.Value != null) Bad(s.Id, "\"press\" takes no \"value\". Use \"set\".");
                    if (act.Value is { Length: > 1000 }) Bad(s.Id, "The value is too long.");
                    if (act.HoldMs is < 1 or > PlaybookAction.MaxHoldMs) Bad(s.Id, $"\"holdMs\" must be from 1 to {PlaybookAction.MaxHoldMs}.");
                    if (s.ApprovedFor == PlaybookApproval.None) Bad(s.Id, "Say who it is approved for: user, technician, automatic.");
                    if (act.Do == PlaybookAction.Reconnect && act.Value != null) Bad(s.Id, "\"reconnect\" takes no \"value\".");
                    if (act.Do == PlaybookAction.PowerCycle)
                    {
                        if (act.Value != null) Bad(s.Id, "\"power-cycle\" takes no \"value\".");
                        if (s.Risk == PlaybookRisk.Low) Bad(s.Id, "Taking a device's power away interrupts the room, so its risk is medium or high.");
                        if (s.ApprovedFor.HasFlag(PlaybookApproval.User)) Bad(s.Id, "Taking a device's power away can't be approved for a user, only for a technician or automatic use.");
                    }
                    if (restart && s.Risk == PlaybookRisk.Low) Bad(s.Id, "Restarting the program interrupts the room, so its risk is medium or high.");
                    if (s.Risk == PlaybookRisk.High && s.ApprovedFor != PlaybookApproval.Technician && s.ApprovedFor != PlaybookApproval.None) Bad(s.Id, "A high-risk action can only be approved for a technician.");
                    break;
            }
        }

        void Photo(string step, string? id) { if (id != null && !Playbook.IsValidId(id)) Bad(step, $"\"photo\" is the id of a photo (lower-case letters, digits and dashes), not a file or an address: \"{Short(id)}\"."); }

        void Text(string? step, string what, string? s, int max, bool mayBeEmpty = false)
        {
            if (string.IsNullOrWhiteSpace(s)) { if (!mayBeEmpty) Bad(step, $"The {what} is empty."); return; }
            if (s.Length > max) Bad(step, $"The {what} is too long ({max} characters at most).");
            if (s.Any(c => char.IsControl(c) && c != '\n')) Bad(step, $"The {what} can't contain control characters.");
        }

        void Tokens(string key, IReadOnlyList<string> list)
        {
            if (list.Count > Playbook.MaxListItems) Bad(null, $"\"{key}\" can have at most {Playbook.MaxListItems} items.");
            foreach (var t in list.Where(t => !Playbook.IsValidId(t)).Take(5)) Bad(null, $"\"{Short(t)}\" can't be used in \"{key}\". Use lower-case letters, digits and dashes, such as no-picture.");
        }

        void Pattern(string key, string p)
        {
            if (string.IsNullOrWhiteSpace(p) || p.Length > Playbook.MaxPattern) Bad(null, $"\"{key}\" has an empty or too long pattern ({Playbook.MaxPattern} characters at most).");
            else if (p.All(c => c is '*' or '?')) Bad(null, $"\"{key}\" matches anything. Leave it out instead.");
        }
    }

    private static string Short(string? s) => s == null ? "" : s.Length > 80 ? s[..80] + "…" : s;

    /// <summary>
    /// Whether the playbook can fix something with nobody present: a way to "fixed" through at least one action, over checks and actions approved for automatic
    /// use only. What it says and asks is passed over through <c>ifNotAudience</c>. Doesn't start anything; it is for a feature that chooses playbooks to run by itself.
    /// </summary>
    public static bool CanRunAutomatically(Playbook pb)
    {
        var seen = new HashSet<(string, bool)>();
        var todo = new Stack<(string? Id, bool Acted)>([(pb.Steps.FirstOrDefault()?.Id, false)]);
        while (todo.TryPop(out var at))
        {
            if (at.Id == null || !seen.Add((at.Id, at.Acted)) || pb.Step(at.Id) is not { } step) continue;
            switch (step)
            {
                case EndStep { Result: PlaybookResult.Fixed } when at.Acted: return true;
                case SayStep s: todo.Push((s.IfNotAudience, at.Acted)); break;
                case AskStep s: todo.Push((s.IfNotAudience, at.Acted)); break;
                case ActStep s when !s.ApprovedFor.HasFlag(PlaybookApproval.Automatic): todo.Push((s.OnUnavailable ?? s.OnFail, at.Acted)); break;
                default: foreach (var (prop, t) in step.Targets()) todo.Push((t, at.Acted || step is ActStep && prop == "onPass")); break;
            }
        }
        return false;
    }
}
