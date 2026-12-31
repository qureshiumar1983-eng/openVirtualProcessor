using System.Diagnostics;
using System.Globalization;
using OpenVP.Core.Fuzzing;

namespace OpenVP.Core.Testing;

/// <summary>Step kinds the suites made by random testing use, and handy by hand: a condition (<c>expectTrue</c>), a program at rest (<c>expectSteady</c>) and a panel that connects or drops off (<c>panelLink</c>).</summary>
public static class FuzzSteps
{
    public static IReadOnlyList<TestStepKind> All { get; } =
    [
        new TestStepKind
        {
            Name = "expectTrue", Options = ["timeoutMs"],
            Description = "Wait until a condition on signals is true, written as for a watch: { \"expectTrue\": \"Room_On=1 && Volume <= 50%\", \"timeoutMs\": 2000 }.",
            Validate = c =>
            {
                c.Args.Int("timeoutMs", 2000, 0, 60_000);
                try
                {
                    var e = Read(c.Args.MainText("a condition"));
                    if (c.Slot?.Runtime is IProgramGraphSource and IProgramRuntime rt && rt.GetSignals().Select(s => s.Name).ToHashSet(StringComparer.Ordinal) is var has)
                        foreach (var s in e.UnknownSignals(has.Contains)) c.Problem($"The program has no signal \"{s}\".");
                }
                catch (TestStepFailedException x) { c.Problem(x.Message); }
            },
            Run = async c =>
            {
                if (c.Slot.Runtime == null) c.Fail($"Slot {c.Slot.Number} has no program.");
                var e = Read(c.Args.MainText("a condition"));
                var timeout = c.Args.Int("timeoutMs", 2000, 0, 60_000);
                var sw = Stopwatch.StartNew();
                while (true)
                {
                    var now = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var s in c.Slot.Runtime?.GetSignals() ?? []) now.TryAdd(s.Name, s.Value);
                    var values = string.Join(", ", e.Signals.Take(8).Select(s => $"{s} = {(now.TryGetValue(s, out var v) ? v is bool b ? b ? "1" : "0" : Convert.ToString(v, CultureInfo.InvariantCulture) : "nothing")}"));
                    if (e.Evaluate(now.GetValueOrDefault)) { c.Saw(e.Text, values); return; }
                    if (sw.ElapsedMilliseconds >= timeout) c.Fail($"Not true: {e.Text} ({values}; waited {timeout} ms).", e.Text, values);
                    await Task.Delay(20, c.Cancel);
                }
            }
        },
        new TestStepKind
        {
            Name = "expectSteady",
            Description = "Watch the program for this many ms and fail if it stops, throws an exception, has a signal that oscillates, or doesn't get through its work: { \"expectSteady\": 2000 }.",
            Validate = c => c.Args.MainInt(100, 60_000),
            Run = async c =>
            {
                c.RequireRunning();
                using var checker = new RuleChecker(c.Slot);
                await Task.Delay(c.Args.MainInt(100, 60_000), c.Cancel);
                if (checker.Observe() is { } v) c.Fail(v.Message, "steady", v.Kind);
                var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                c.Slot.Dispatcher.Post(() => reached.TrySetResult(), "expectSteady");
                if (await Task.WhenAny(reached.Task, Task.Delay(1000, c.Cancel)) == reached.Task) return;
                c.Cancel.ThrowIfCancellationRequested();
                var s = c.Slot.Dispatcher.GetSnapshot();
                c.Fail($"The program doesn't get through its work: it is in {s.CurrentLabel ?? "an event"} and {s.QueueLength} more are waiting.", "steady", "backlog");
            }
        },
        new TestStepKind
        {
            Name = "panelLink", Options = ["online"],
            Description = "Connect a test panel to an IP ID of the program, or let it drop off, so the program sees it come online and go offline: { \"panelLink\": \"03\", \"online\": true }.",
            Validate = c => { IpId(c.Args); c.Args.Bool("online", true); },
            Run = c =>
            {
                var id = IpId(c.Args);
                var online = c.Args.Bool("online", true);
                if (!TestPanel.Set(c.Slot, id, online) && online) c.Fail($"The program has no panel at IP ID {id:X2}.");
                return Task.CompletedTask;
            }
        }
    ];

    private static uint IpId(TestStepArgs a) => uint.TryParse(a.MainText("an IP ID in hex"), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) && id is > 0 and <= 0xFE
        ? id : throw new TestSuiteFormatException("\"panelLink\" is an IP ID in hex, 03 to FE.");

    private static SignalExpression Read(string text) => !SignalExpression.TryParse(text, out var e, out var error) ? throw new TestStepFailedException($"The condition can't be read: {error}")
        : e!.ForMs > 0 ? throw new TestStepFailedException("\"for\" doesn't work in expectTrue; use timeoutMs.") : e;
}
