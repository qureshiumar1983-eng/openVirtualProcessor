namespace OpenVP.Core.Alerts;

/// <summary>
/// Turns watched devices that stop answering (<see cref="DeviceWatches"/>) into alerts, and clears them when the device answers or connects
/// again, the program stops or the watch goes. <see cref="MonitorLoop"/> calls <see cref="Tick"/> once a second; it isn't meant to be called
/// from two threads at once.
/// </summary>
public sealed class DeviceWatchAlerts(AlertEngine engine)
{
    // What was last told to the engine, per alert key: raise again only when it changed, not every second.
    private readonly Dictionary<string, (string Name, AlertSeverity Severity, string? Reason)> _raised = new();
    // Raised, and then something else began to answer in the device's place. That is no reason to say that the device is back.
    private readonly HashSet<string> _standIn = new();

    /// <summary>The alert of one watch: the same key is the same alert.</summary>
    public static string KeyFor(int slot, string watchId) => $"{AlertKinds.DeviceSilent}:{slot}:{watchId}";

    public void Tick(IEnumerable<ProgramSlot> slots)
    {
        Dictionary<string, (string Name, DeviceWatchState State)>? seen = null;
        foreach (var slot in slots)
        {
            if (!slot.Io.DeviceWatches.Active) continue;
            foreach (var (watch, state, reason) in slot.Io.DeviceWatches.Check())
            {
                var key = KeyFor(slot.Number, watch.Id);
                if (_raised.ContainsKey(key))
                {
                    var covered = slot.Io.Diversions.Covers(watch.Kind, watch.Target);
                    if (covered) _standIn.Add(key);
                    if (covered || (state == DeviceWatchState.NoData && _standIn.Contains(key))) { (seen ??= new())[key] = (watch.Name, DeviceWatchState.NotAnswering); continue; }
                }
                (seen ??= new())[key] = (watch.Name, state);
                if (state != DeviceWatchState.NotAnswering) continue;
                var now = (watch.Name, watch.Severity, reason);
                if (_raised.TryGetValue(key, out var told) && told == now) continue;
                if (slot.Io.DeviceWatches.Find(watch.Id) is not { State: DeviceWatchState.NotAnswering } view) continue;   // it answered meanwhile
                engine.Raise(Alert(slot, key, view));
                _raised[key] = now;
            }
        }
        if (_raised.Count == 0) return;
        foreach (var (key, told) in _raised.ToList())
        {
            var found = seen != null && seen.TryGetValue(key, out var s) ? s : ((string Name, DeviceWatchState State)?)null;
            if (found?.State == DeviceWatchState.NotAnswering) continue;
            _raised.Remove(key);
            _standIn.Remove(key);
            engine.Resolve(key, found?.State switch
            {
                null => $"{told.Name} is no longer watched.",
                DeviceWatchState.Healthy => $"{found.Value.Name} is answering again.",
                DeviceWatchState.Stopped => $"The program stopped, so OpenVP can't tell whether {found.Value.Name} answers.",
                _ => told.Reason == "closed" ? $"The connection to {found.Value.Name} is no longer down." : $"The program started again and hasn't heard from {found.Value.Name} yet.",
            });
        }
    }

    private static AlertCandidate Alert(ProgramSlot slot, string key, DeviceWatchView v)
    {
        var w = v.Watch;
        var today = DateTimeOffset.Now;
        var facts = new List<KeyValuePair<string, string>>
        {
            new("Device", w.Name), new(w.Kind == "com" ? "COM port" : "Address", w.Target),
            new("Last sent", v.LastSent is { } s ? DeviceWatches.Clock(s, today) : "never"), new("Last reply", v.LastReply is { } r ? DeviceWatches.Clock(r, today) : "never"),
            new("Unanswered in a row", v.MissedInARow.ToString()),
        };
        if (v.Connection.Length > 0) facts.Add(new("Connection", v.Connection));
        if (v.ReplyTimes is { MedianMs: { } median, WorstMs: { } worst }) facts.Add(new("Reply time before", $"usually {median:0} ms, at worst {worst:0} ms"));
        if (v.AnsweredBy != null) facts.Add(new("Goes to", v.AnsweredBy));
        return new AlertCandidate(AlertKinds.DeviceSilent, key, w.Severity,
            $"Slot {slot.Number}{(string.IsNullOrWhiteSpace(slot.Name) ? "" : $" ({slot.Name})")}: {w.Name} isn't answering", v.Detail, slot.Number, false, facts);
    }
}
