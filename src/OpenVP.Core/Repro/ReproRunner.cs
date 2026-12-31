using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVP.Core.Learning;
using OpenVP.Core.Ops;
using OpenVP.Core.Rigs;
using OpenVP.Core.Testing;

namespace OpenVP.Core.Repro;

/// <summary>How it went.</summary>
/// <param name="Verdict"><see cref="Same"/>, <see cref="Different"/>, <see cref="Passes"/> or <see cref="Unknown"/>.</param>
/// <param name="Headline">The answer in a sentence or two.</param>
/// <param name="Failures">What failed this time.</param>
/// <param name="FreshStart">It took a program that had just started, without the signals of that night put back.</param>
public sealed record ReproResult(string Verdict, string Headline, IReadOnlyList<ReproFailure> Failures, IReadOnlyList<string> Notes, int Tries, bool FreshStart)
{
    public const string Same = "same", Different = "different", Passes = "passes", Unknown = "unknown";
}

/// <summary>A file made ready to run: the room with a simulator for each device that answered, and what else happened.</summary>
internal sealed record ReproSetup(TestRig Rig, TestSuite Suite, IReadOnlyList<(string Simulator, double T, string Text)> Says, IReadOnlyList<ReproInput> Inputs, IReadOnlyList<string> Notes)
{
    /// <summary>Simulators from the captured answers join those the slot had.</summary>
    public static ReproSetup Of(ReproFile f)
    {
        var rig = f.ReadRig();
        var notes = new List<string>();
        var sims = rig.Simulators?.ToList() ?? [];
        var redirects = rig.Redirects?.ToList() ?? [];
        var says = new List<(string, double, string)>();
        // The ports they had may be taken here. A program that connects to one directly is sent to where it is now.
        for (var i = 0; i < sims.Count; i++)
        {
            if (sims[i] is not { Kind: "tcp" or "udp", Port: > 0 } s) continue;
            foreach (var host in new[] { "127.0.0.1", "localhost" })
            {
                foreach (var r in redirects.Where(r => r.To.Equals($"{host}:{s.Port}", StringComparison.OrdinalIgnoreCase))) r.To = "sim:" + s.Name;
                if (!redirects.Any(r => r.From.Equals($"{host}:{s.Port}", StringComparison.OrdinalIgnoreCase))) redirects.Add(new RedirectEntry { From = $"{host}:{s.Port}", To = "sim:" + s.Name, Proto = s.Kind });
            }
            (sims[i] = s.Clone()).Port = 0;
        }

        string Free(string name) { name = ReproFile.Cut(name, 70); var n = name; for (var i = 2; sims.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); i++) n = $"{name} {i}"; return n; }
        void Add(SimDef d, string target)
        {
            sims.Add(d);
            if (d.Kind == "com") return;
            redirects.RemoveAll(r => r.From.Equals(target, StringComparison.OrdinalIgnoreCase) && (r.Proto == "any" || r.Proto == d.Kind));
            redirects.Insert(0, new RedirectEntry { From = target, To = "sim:" + d.Name, Proto = d.Kind });
        }
        foreach (var t in f.Traffic)
        {
            if (t.Lines.Any(l => l is { Dir: "rx", Origin: TrafficOrigin.Simulator }) || t.Lines.All(l => l.Dir == "tx") && t.Kind == "com") continue; // the slot's own simulator, or nothing answered
            var play = DevicePlayback.Of(f.Log(t), 0, Free($"Device on {t.Target}"));
            Add(play.Simulator, t.Target);
            says.AddRange(play.Says.Select(s => (play.Simulator.Name, s.T, s.Text)));
            if (play.PlayedBack > 0) notes.Add($"{t.Target}: {play.PlayedBack} {(play.PlayedBack == 1 ? "command gets its" : "commands get their")} recorded answers one after another, because no rule explains them.");
        }
        // Connected, but not a word: it still has to be there.
        foreach (var c in f.Connected.Where(c => f.Traffic.All(t => t.Target != c) && !redirects.Any(r => r.Enabled && r.From.Equals(c, StringComparison.OrdinalIgnoreCase) && r.To.StartsWith("sim:", StringComparison.OrdinalIgnoreCase))))
            Add(new SimDef { Name = Free($"Device on {c}"), Kind = "tcp" }, c);
        if (sims.Count > SlotSimulators.MaxPerSlot) { notes.Add($"There were more devices than the {SlotSimulators.MaxPerSlot} simulators a slot can have; the others don't answer."); var kept = sims.Take(SlotSimulators.MaxPerSlot).ToList(); redirects.RemoveAll(r => r.To.StartsWith("sim:", StringComparison.Ordinal) && !kept.Any(k => r.To[4..].Equals(k.Name, StringComparison.OrdinalIgnoreCase))); sims = kept; }
        says.RemoveAll(s => !sims.Any(x => x.Name == s.Item1));
        return new ReproSetup(rig with { Name = "Reproduction", Simulators = sims, Redirects = redirects.Take(100).ToList() }, f.ReadSuite(), says, f.Inputs, notes);
    }
}

/// <summary>
/// Plays a failed check again (docs/reproduce.md) in a processor made for it (<see cref="ThrowawayProcessor"/>): the same program and saved files, the date and time of that
/// night, simulators that answer as the devices did, and what people and devices sent by themselves at the same moments. Then it says whether the same test failed at the same step.
/// </summary>
public static class ReproRunner
{
    public const int MaxTries = 5;

    /// <param name="program">The program's files; null takes the ones in the file.</param>
    /// <param name="tries">How often to try at most; it stops at the first run that fails the same way.</param>
    /// <exception cref="ReproException">The file can't be used, or has no program.</exception>
    /// <exception cref="ThrowawayStuckException">The program hangs and can't be stopped.</exception>
    public static async Task<ReproResult> RunAsync(ReproFile file, ThrowawayOptions options, IReadOnlyList<(string Name, byte[] Data)>? program = null, int tries = 2, Action<string>? say = null, CancellationToken cancel = default)
    {
        program ??= file.ProgramFiles() ?? throw new ReproException("The program isn't in the file. Give it with the file.");
        if (tries is < 1 or > MaxTries) throw new ReproException($"It can be tried 1 to {MaxTries} times.");
        var setup = ReproSetup.Of(file);
        var panels = ReproFile.Decode(file.Panels);
        using var bench = ThrowawayBench.Empty(file.Slot, options);
        ReproResult? best = null;
        for (var i = 1; i <= tries; i++)
        {
            // What a program holds in memory can't be put back, only its signals. So also try it as it is after a start.
            var fresh = i % 2 == 0;
            say?.Invoke($"Try {i} of {tries}{(fresh ? ", from a fresh start" : "")}…");
            var r = await OnceAsync(file, setup, bench, program, panels, fresh, i, cancel).ConfigureAwait(false);
            if (r.Verdict == ReproResult.Same) return r;
            if (best == null || Rank(r) > Rank(best)) best = r;
        }
        return best! with { Tries = tries };
        static int Rank(ReproResult r) => r.Verdict switch { ReproResult.Different => 2, ReproResult.Passes => 1, _ => 0 };
    }

    private static async Task<ReproResult> OnceAsync(ReproFile file, ReproSetup setup, ThrowawayBench bench, IReadOnlyList<(string Name, byte[] Data)> program, IReadOnlyList<(string Name, byte[] Data)> panels, bool fresh, int attempt, CancellationToken cancel)
    {
        var notes = setup.Notes.ToList();
        var rig = setup.Rig with { Program = new RigProgram { File = program[0].Name }, Simulators = setup.Rig.Simulators!.Select(s => { var d = s.Clone(); if (setup.Says.Any(x => x.Simulator == d.Name)) d.Unsolicited.Clear(); return d; }).ToList() };
        if (fresh) rig = rig with { State = new RigState { Files = rig.State?.Files } };
        ThrowawayProcessor p;
        try
        {
            p = await bench.SetUpAsync(t =>
            {
                var folder = Path.Combine(t.Processor.DataDirectory, "panels", $"slot{t.Slot.Number:00}");
                foreach (var (name, data) in panels)
                {
                    var to = SafeZip.SafeJoin(folder, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.WriteAllBytes(to, data);
                }
                var up = new RigBuilder(t.Processor).Build(t.Slot.Number, rig, new RigBuildOptions { Files = new SentRigFiles(program), Who = "reproduction" });
                notes.AddRange(up.Warnings.Where(w => w != RigBuilder.RealDevices));
            }, cancel).ConfigureAwait(false);
        }
        catch (ThrowawayException e) when (e is not ThrowawayStuckException) { return new(ReproResult.Unknown, $"It couldn't be tried: {e.Message}", [], notes, attempt, fresh); }
        await using (p.ConfigureAwait(false))
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var others = Task.Run(() => OthersAsync(p.Slot, setup, stop.Token), CancellationToken.None);
            SuiteResult r;
            try { r = await p.RunSuiteAsync(setup.Suite, TimeSpan.FromSeconds(file.TimeoutSeconds), cancel: cancel).ConfigureAwait(false); }
            finally { await stop.CancelAsync().ConfigureAwait(false); try { await others.ConfigureAwait(false); } catch (OperationCanceledException) { } }
            cancel.ThrowIfCancellationRequested();
            foreach (var h in p.Slot.Io.Simulators.All.Where(h => h.Engine.Unmatched > 0))
                notes.Add($"“{h.Def.Name}” got {(h.Engine.Unmatched == 1 ? "a command" : $"{h.Engine.Unmatched} commands")} the captured traffic has no answer for.");
            if (p.Incomplete is { } no) return new(ReproResult.Unknown, $"It couldn't be tried: {no}", [], notes, attempt, fresh);
            if (r.Error != null) return new(ReproResult.Unknown, $"It couldn't be tried: {r.Error}", [], notes, attempt, fresh);
            return Judge(file.Failures, ReproFailure.Of(r), notes, attempt, fresh);
        }
    }

    /// <summary>What the devices and people did by themselves, at the moment they did it.</summary>
    private static async Task OthersAsync(ProgramSlot slot, ReproSetup setup, CancellationToken cancel)
    {
        var all = setup.Says.Select(s => (s.T, Do: (Action)(() => slot.Io.Simulators.Find(s.Simulator)?.Say(s.Text))))
            .Concat(setup.Inputs.Select(i => (i.T, Do: (Action)(() => slot.FindDevice(Convert.ToUInt32(i.IpId, 16))?.ReceiveInput(new JoinKey(JoinKey.ParseKind(i.Kind), i.Join, i.SmartObject), SlotStateStore.Value(i.Kind, i.Value), i.Eisc ? InputSource.Eisc : InputSource.Panel)))))
            .OrderBy(x => x.T).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (t, act) in all)
        {
            var wait = t - clock.Elapsed.TotalMilliseconds;
            if (wait > 1) await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(wait, 3_600_000)), cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            act();
        }
    }

    /// <summary>Compares what failed then with what fails now.</summary>
    public static ReproResult Judge(IReadOnlyList<ReproFailure> then, IReadOnlyList<ReproFailure> now, IReadOnlyList<string> notes, int tries, bool fresh)
    {
        ReproResult R(string verdict, string headline) => new(verdict, headline, now, notes, tries, fresh);
        if (now.Count == 0)
            return R(ReproResult.Passes, "It doesn't fail here: every test passed. What made it fail isn't in the file: something the program held in memory, a device that did more than answer, the network, or how busy the computer was.");
        var again = then.Where(t => now.Any(n => n.SameAs(t))).ToList();
        if (then.Count > 0 && again.Count == then.Count)
        {
            var first = then[0];
            var other = now.First(n => n.SameAs(first)).Actual is var a && a != first.Actual ? $" The value was another one this time: {a ?? "none"} instead of {first.Actual ?? "none"}." : "";
            return R(ReproResult.Same, $"It failed the same way: {first.Where}: {first.Message}{(then.Count > 1 ? $" And so did the {then.Count - 1} other failed {(then.Count == 2 ? "test" : "tests")}." : "")}{other}");
        }
        return R(ReproResult.Different, $"It failed, but differently: {now[0].Where}: {now[0].Message}" + (then.Count == 0 ? "" : again.Count > 0 ? $" {again.Count} of the {then.Count} failures are the same." : $" That night it was {then[0].Where}: {then[0].Message}"));
    }

    // ------------------------------------------------------------------ as a test to keep

    /// <summary>
    /// The files of a test that fails like this until the program is mended: the suite, a rig with the simulators, and the program. Run it with
    /// <c>openvp test NAME.openvp-test.json --rig NAME.openvp-rig.json</c>.
    /// </summary>
    /// <param name="freshStart">Without the signals of that night, when that is what reproduced it (<see cref="ReproResult.FreshStart"/>).</param>
    public static IReadOnlyList<(string Name, byte[] Data)> TestFiles(ReproFile file, IReadOnlyList<(string Name, byte[] Data)>? program = null, bool freshStart = false)
    {
        var setup = ReproSetup.Of(file);
        program ??= file.ProgramFiles();
        var name = new string(file.Name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()).Trim('-') is { Length: > 0 } n ? ReproFile.Cut(n, 40) : "check";
        var suite = JsonNode.Parse(file.Suite, null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!.AsObject();
        // Nobody is in that room, and the rig brings the program.
        foreach (var k in new[] { "live", "program", "panels", "$schema" }) suite.Remove(k);
        suite["name"] = $"Reproduces: {file.Name}";
        suite["slot"] = file.Slot;
        suite["description"] = $"Failed on {file.Started:yyyy-MM-dd HH:mm}: {file.Reason}";
        var rig = setup.Rig with
        {
            Name = ReproFile.Cut($"{file.Name}, {file.Started:yyyy-MM-dd HH:mm}", TestRig.MaxNameLength), Program = new RigProgram { File = program?[0].Name ?? file.Program.File ?? "program", Name = file.Program.Name },
            State = freshStart ? new RigState { Files = setup.Rig.State?.Files } : setup.Rig.State
        };
        var notes = setup.Notes.ToList();
        if (setup.Inputs.Count > 0) notes.Add($"{setup.Inputs.Count} inputs by people or other programs came while the check ran. They aren't in this test; add steps for them if they matter.");
        if (setup.Says.Count > 0) notes.Add($"{setup.Says.Count} messages that devices sent by themselves aren't in this test, unless they came at an even pace; add sendPortRx steps if they matter.");
        if (file.Panels.Count > 0) notes.Add("The suite uses a panel. Load the panel project into the slot, or name its file in the rig.");
        var tags = (file.Tags.Count > 0 ? $" --tag {string.Join(',', file.Tags)}" : "") + (file.ExcludeTags.Count > 0 ? $" --exclude-tag {string.Join(',', file.ExcludeTags)}" : "");
        var read = $"openvp test {name}{TestSuite.FileSuffix} --rig {name}.openvp-rig.json{tags}\n\n{file.Reason}\n\n{ReproFile.Warning}\n{string.Concat(notes.Concat(file.Notes).Select(x => "\n- " + x))}\n{(program == null ? $"\nPut the program {file.Program.File} next to these files.\n" : "")}";
        return [($"{name}{TestSuite.FileSuffix}", Encoding.UTF8.GetBytes(suite.ToJsonString(new JsonSerializerOptions(ReproFile.Json) { WriteIndented = true }))), ($"{name}.openvp-rig.json", Encoding.UTF8.GetBytes(rig.ToJson())), ("README.txt", Encoding.UTF8.GetBytes(read)), .. program ?? []];
    }
}
