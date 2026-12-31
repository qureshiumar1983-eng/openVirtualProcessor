# Run two versions side by side

You changed a program and nothing else should be different. Or it should, and you want to see everything the change does. OpenVP runs both versions at the same time, gives them the same presses, and lists what they do differently.

In the console: **Versions…** in the History section, then **Run side by side…** (`/versions.html?slot=1`). Choose the two versions, A and B, and what they are given: a room check, a recording or a test suite file.

## What is compared

- every signal change, by name;
- what the program sends to COM ports and sockets;
- the joins it sends to panels and EISCs;
- which page and subpages each panel with a Smart Graphics project shows (pages are followed by their joins, as in the panel tools; CH5 projects have no such pages).

Watching begins before the programs start, so what they do at start-up counts too. The first difference is named in the headline, with the input it came after and the symbol that made the change: that is usually the one to look at, because the rest follows from it.

## What counts as the same

- **Time**: a change that comes at most 500 ms earlier or later (0 to 10,000). Times are measured from the input before, because a test suite goes on as soon as it sees what it waits for: a program that answers sooner gets its next press sooner.
- **Analog values**: exactly the same, or within the tolerance you give.
- **Port text**: the same bytes in other pieces are the same.
- **Leave out**: names with `*` and `?`, such as `clock_*`. With `signal:`, `port:`, `panel:` or `page:` in front, only that kind: `port:*`.
- Signals that only one version has are listed, not compared. So are signals without a name (a `.lpz` without its `.sig`): their numbers mean something else in every compile.

If a test fails in one version, the rest of its steps is skipped there, and it says that the two didn't get all the same inputs.

Not sure what a program does differently by itself, from one run to the next? Run a version side by side with itself and leave out what shows up.

## Where they run

In two throwaway processors, as in [Find the version that broke something](version-bisect.md#where-the-versions-run): with a copy of the slot's files, settings, simulators and panel projects, and kept away from real devices ([what the barrier is](version-bisect.md#what-the-barrier-is)). The slot goes on as it was. One run at a time on an OpenVP, and none while a search through the versions runs. At most 100,000 changes per side are kept; the first 200 differences are listed and all are counted. The last result of each slot is kept until OpenVP restarts. What looks like a password is hidden, by its name and its form; nothing can recognise every one.

Comparing with a program on a real processor isn't possible yet.

## REST and MCP

| | | |
|---|---|---|
| `GET /api/slots/{n}/versions/side-by-side` | View | `run`: the one going on, or the last, or null |
| `POST /api/slots/{n}/versions/side-by-side` | LoadProgram | Start: `a` and `b` (version ids, or `loaded`), one of `checkId`, `recordingId` and `suite` (the JSON), and optionally `toleranceMs`, `analogTolerance`, `ignore` (a list), `timeoutSeconds`, `fast` (shorten a recording's pauses) |
| `DELETE /api/slots/{n}/versions/side-by-side` | LoadProgram | Stop |

A suite also needs the permissions of its steps. `run.state` is `running`, `same`, `different`, `none` (one of the two couldn't be tried; `headline` says why) or `stopped`. `run.first` is the first difference and `run.result` has the rest: `total`, `counts` by kind, `differences` (`kind`, `name`, `what` is `onlyA`, `onlyB`, `value` or `timing`, `atMs`, `a`, `b`, `deltaMs`, `after`, `symbol`, `text`).

Over MCP: `run_side_by_side` with `action` start, status or stop.

## For developers

What is compared is an `ICompareSource` (OpenVP.Core.Testing): something that takes the inputs and returns a `RunCapture`, what it did and when. `ThrowawaySource` is the only one there is. Another, such as a processor on the network, can be given to `SideBySide.CaptureAsync`, and `SideBySideCompare.Compare` compares any two captures.
