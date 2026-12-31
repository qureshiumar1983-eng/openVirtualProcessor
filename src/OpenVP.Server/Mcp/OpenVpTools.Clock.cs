using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using OpenVP.Core;
using OpenVP.Core.Security;

namespace OpenVP.Server.Mcp;

/// <summary>The slot's virtual clock (see <see cref="SlotClock"/>): run timers faster, set the date, jump ahead.</summary>
public sealed partial class OpenVpTools
{
    private const double MaxAdvanceMs = 7 * 24 * 3600 * 1000.0;

    [McpServerTool(Name = "get_clock", Title = "Get the slot's clock", ReadOnly = true, Idempotent = true)]
    [Description("The slot's clock: its speed (scale), the date and time the program sees, how far it is ahead of real time, how many timers are waiting on it, and which time sources follow it and which don't (plain .NET DateTime.Now, Thread.Sleep and Task.Delay inside SIMPL# code never do).")]
    public object GetClock([Description("Slot number, 1-based.")] int slot)
    {
        bridge.Require(Perm.View, slot);
        return ClockDto(P.Slot(slot));
    }

    [McpServerTool(Name = "set_clock", Title = "Set the slot's clock", Destructive = true)]
    [Description("Changes the slot's clock so long waits and time-of-day logic can be tested quickly. scale runs it faster (10 = a 90 s projector warm-up delay takes 9 s; 0.1-1000); timers already waiting keep their place and speed up too. dateTime sets the local date and time the program sees (e.g. 2030-06-21T05:30:00), which then runs on at the clock's speed: Clock Driver, SIMPL+ Date/Time/GetHourNum, SIMPL# CrestronEnvironment.GetLocalTime. reset=true goes back to real time and the real date. The clock belongs to the slot and stays set across program reloads until reset. Use advance_clock to jump ahead at once.")]
    public object SetClock(
        [Description("Slot number, 1-based.")] int slot,
        [Description("How many times faster than real time (1 = real time).")] double? scale = null,
        [Description("The local date and time the program should see, ISO 8601 (2030-06-21T05:30:00). An offset or Z is converted to local time.")] string? dateTime = null,
        [Description("Back to real time and the real date first (default false).")] bool reset = false)
    {
        bridge.Require(Perm.Signal, slot, locks: true);
        var s = P.Slot(slot);
        if (!reset && scale == null && string.IsNullOrWhiteSpace(dateTime)) throw new McpException("Give a scale, a dateTime or reset=true.");
        DateTime? when = null;
        if (!string.IsNullOrWhiteSpace(dateTime))
        {
            if (!DateTimeOffset.TryParse(dateTime.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dto))
                throw new McpException($"\"{dateTime}\" isn't a date and time. Use ISO 8601, e.g. 2030-06-21T05:30:00.");
            when = dto.LocalDateTime;
        }
        var parts = new List<string>();
        try
        {
            if (reset) { s.Clock.Reset(); parts.Add("reset to real time"); }
            if (scale is { } x) { s.Clock.SetScale(x); parts.Add($"speed {x.ToString(CultureInfo.InvariantCulture)}x"); }
            if (when is { } w) { s.Clock.SetDateTime(w); parts.Add($"date {w:yyyy-MM-dd HH:mm:ss}"); }
        }
        catch (ArgumentException e) { throw new McpException(e.Message); }
        bridge.Note?.Invoke("clock", $"Clock of slot {slot}: {string.Join(", ", parts)} (MCP)", slot);
        return ClockDto(s);
    }

    [McpServerTool(Name = "advance_clock", Title = "Jump the slot's clock ahead", Destructive = true)]
    [Description("Jumps the slot's clock forward by a number of milliseconds at once, firing every timer that comes due on the way in order (a delay that ends, the one-shot it starts, a SIMPL+ WAIT, a CTimer), letting the program run each before the next. The date moves forward too. Use it to skip a long warm-up or cool-down instead of waiting. An oscillator or fast repeating timer can make a long jump slow: it stops after 100000 steps or 30 s and says so.")]
    public async Task<object> AdvanceClock(
        [Description("Slot number, 1-based.")] int slot,
        [Description("How far to jump, in ms (e.g. 90000 for 90 s; at most 7 days).")] double ms,
        [Description("How long to let the program settle after the jump, in ms (default 200).")] int settleMs = 200)
    {
        bridge.Require(Perm.Signal, slot, locks: true);
        if (double.IsNaN(ms) || ms <= 0 || ms > MaxAdvanceMs) throw new McpException("ms must be more than 0 and at most 7 days (604800000).");
        var s = P.Slot(slot);
        var r = await Task.Run(() => s.Clock.Advance(ms, () => SlotStateStore.Settle(s, 0)));
        await Task.Delay(Math.Clamp(settleMs, 0, 10_000));
        bridge.Note?.Invoke("clock", $"Advanced the clock of slot {slot} by {ms.ToString(CultureInfo.InvariantCulture)} ms (MCP)", slot);
        return new { advancedMs = r.AdvancedMs, steps = r.Steps, timersFired = r.Fired, truncated = r.Truncated, note = r.Note, clock = ClockDto(s) };
    }

    private static object ClockDto(ProgramSlot s)
    {
        var c = s.Clock;
        var real = SlotClock.RealMs();
        return new
        {
            slot = s.Number, scale = c.Scale, plain = c.IsPlain,
            now = c.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture),
            realNow = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture),
            aheadOfRealMs = Math.Round(c.NowMs() - real),
            pendingTimers = c.PendingTimers,
            follows = SlotClock.Follows, doesNotFollow = SlotClock.DoesNotFollow
        };
    }
}
