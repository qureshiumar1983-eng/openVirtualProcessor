# Find the version that broke something

A test that used to pass fails now. Which program version did it? OpenVP keeps every program that was loaded into a slot, so it can try them and name the first one that fails.

In the console: **Versions…** in the History section, then **Find what broke…** (`/versions.html?slot=1`). Choose what fails (a room check, a recording, or a test suite file), a version that worked and one that fails, and press **Start**. When the step is found, the comparison of those two versions opens below.

## How it looks

1. The newest version of the range has to fail, and the oldest one that can be tried has to pass. If not, there is no step to find, and it says which of the two it was.
2. Then it tries the version in the middle, and halves the range until two versions are left. Thirty versions take about seven.
3. A version that fails is tried again, up to three times in all (1 or 5 if you choose), and the majority decides. The last version that passes is tried again at the end, so that one lucky pass doesn't decide.
4. It follows what fails in the newest version. A version in which only some other test fails counts as passing, and that is noted beside it. For a recording, any difference counts.

Versions go by when they were first loaded; loading an old one again doesn't make it new. The search takes it that what broke stayed broken. If it was mended and broken again in between, it names one of those steps, not always the first.

## When the answer isn't certain

It says so, and why:

- the last version that passes or the first that fails gave different results on different tries;
- versions between the two couldn't be tried (they don't load, or take too long), so it may have started in one of those;
- every version was tried only once.

## Where the versions run

Each try is a new **throwaway processor** inside OpenVP, with a folder of its own in `throwaway` of the data folder that is deleted afterwards (if OpenVP is killed meanwhile, at the next start). It starts from a copy of the slot's NVRAM, User files, settings, simulators, network redirects and panel projects, taken when the search started, and has the same slot number. The slot itself is only read: its program, files and panels go on as they were.

The programs there reach copies of the slot's own simulators and nothing else that OpenVP can see: see [What the barrier is](#what-the-barrier-is).

So:

- A test that needs a real device fails in every version. Add a simulator for it first.
- A recording that began in the middle of things (the room already on) starts from a freshly started program here, and may fail in every version. Record from a restart.
- A suite's `live` block is ignored, because nobody is in that room. `panels` and files named in steps can't be used; the slot's own panel projects are there.
- It costs the computer about what running the program once more does. One search runs at a time on an OpenVP, for at most two hours. A try is given up after five minutes, or after the room check's own limit.
- A program that hangs and can't be stopped ends the search, and says that its copy stays in memory until OpenVP is restarted.

The last result of each slot is kept until OpenVP restarts. Start, stop and result are in the activity feed.

## What the barrier is

A throwaway processor, and a slot under a [random](random-testing.md), [soak or grade](soak-and-grade.md) test, keep a program away from real devices. **It is a barrier inside OpenVP's own process, not an operating-system sandbox.** It is there so that a room's ordinary program can be tried without anything real reacting. It isn't made to hold a program that somebody wrote in order to get out: don't use it to try a program you don't trust.

How it works:

- **Crestron's classes and SIMPL+ sockets** are OpenVP's own, and ask before every connection.
- **Plain .NET calls** (in SIMPL# programs, and in the SIMPL# libraries of SIMPL Windows programs) are looked at when the code is loaded. Calls that connect, send, listen, look up a name, open a file, or call something by reflection, `dynamic` or an expression go through OpenVP first. HTTP clients ask again at every connection, so a redirect or a proxy doesn't lead out either, and they don't follow redirects by themselves.
- **Anything else of .NET that isn't known to be harmless** makes the assembly "can't be kept in": starting programs, native code (`DllImport`, function pointers), serial ports, `HttpListener`, .NET's mail client, Unix sockets, QUIC, loading code past the usual calls, ending the process, and .NET classes OpenVP doesn't know. It isn't run, and the message names the call. This goes by what the code contains, so a program that has such a call and never makes it is refused too.

| | Throwaway processor | Slot under a random, soak or grade test |
|---|---|---|
| May reach | its own simulators | its own simulators, and servers it opened itself |
| Its servers listen | on a free port, on this computer only | plain .NET ones on their port, on this computer only; Crestron's as ever, and the test stops when something real connects |
| Files | only inside its own folder, links and `..` followed | the slot's, put back afterwards; any other file of this computer that the program names is used, and not put back |
| COM and IR ports | simulators only, never a hardware bridge | the test isn't started when ports are bridged to hardware |
| Code that can't be kept in | isn't loaded; the version "couldn't be tried" | the test isn't started |

A room that runs normally isn't affected: nothing is refused there.

What can still get out, or do harm:

- **Code that writes to memory it doesn't own** (`unsafe` pointers, `Marshal`) can change OpenVP itself, and so the barrier.
- **Assemblies put together by hand** so that a call names a class of another library that only inherits it from .NET. Compilers don't write that.
- **Everything in the process is shared.** A program can use up memory, processor time and threads, and change settings that .NET keeps once per process (environment variables, `ServicePointManager`, culture). A crash that no program can catch, such as a stack overflow, ends OpenVP and its rooms.
- **Requests that .NET makes by itself** while it does something harmless aren't seen. Known ones, such as certificate revocation checks, are turned off.
- Connections the slot's program had open before a random, soak or grade test: the test isn't started when OpenVP saw one, but a program's thread that goes on after its program was unloaded can go on using it.

For more than that, run OpenVP itself in a virtual machine or a container without a network.

## REST and MCP

| | | |
|---|---|---|
| `GET /api/slots/{n}/versions/bisect` | View | `run`: the search going on, or the last one, or null |
| `POST /api/slots/{n}/versions/bisect` | LoadProgram | Start: one of `checkId`, `recordingId` and `suite` (the JSON), and optionally `from`, `to` (version ids), `tries` (1, 3, 5), `timeoutSeconds`, `fast` (shorten a recording's pauses) |
| `DELETE /api/slots/{n}/versions/bisect` | LoadProgram | Stop |

`run.state` is `running`, `found`, `none` (there is no step to name; `headline` says why) or `stopped`. With `found`, `lastPass` and `firstFail` are the ids to give to `POST /versions/diff`, `certain` says whether anything speaks against the answer, and `doubts` what.

Over MCP: `bisect_versions` with `action` start, status or stop. The answer includes what changed in that step. Starting keeps to slots marked for AI testing where that is required.

## For developers

`ThrowawayBench` and `ThrowawayProcessor` (OpenVP.Core.Testing) can be used for anything that has to try a program without a room:

```csharp
using var bench = new ThrowawayBench(slot, ServerThrowaway.Options(dataDirectory), recordings); // copies the slot's state once
await using var p = await bench.LoadAsync(versions.ReadFiles(slot.Number, id)!, cancel);        // the program first, then its companions
var suite  = await p.RunSuiteAsync(testSuite, TimeSpan.FromMinutes(5), cancel: cancel);
var replay = await p.ReplayAsync(recording, new ReplayOptions { Fast = true }, cancel);
```

Watch `p.Slot` (signals, port traffic, panels) while they run. A program that can't be tried is a `ThrowawayException`; after a `ThrowawayStuckException` stop trying. `p.Incomplete` says when part of a program wasn't run.
