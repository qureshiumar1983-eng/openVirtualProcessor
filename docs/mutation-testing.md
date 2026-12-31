# What does a test suite miss?

A suite that passes says that what it looks at works. It doesn't say what it doesn't look at. Mutation testing finds out: OpenVP makes one small change at a time in copies of the program, runs the suite on each, and lists the changes **nobody noticed**.

In the console: **Monitor → Room health**, then **What it misses…** beside a room check. For CI: `openvp mutate`.

Only for SIMPL Windows programs (`.smw`, `.lpz`). A SIMPL# program has no symbols and wires to change; it is refused.

## The changes

| Kind | What |
|---|---|
| `gate` | an AND works as an OR, an OR as an AND, a NAND as a NOR, a NOR as a NAND |
| `invert` | the result of a gate is inverted; a NOT no longer inverts; a Transition Gate acts on the other edge |
| `wire` | a wire is taken off one input of a symbol, a SIMPL+ module, a port or a panel (a lamp that never lights) |
| `delay` | a time is twice as long |
| `preset` | a value is half, or one more when it is small; one character of a text to send is another |

Only symbols that OpenVP runs are changed. Of a `.smw` with its compiled `.lpz` beside it, each symbol is changed in the one it runs from. Changes that plainly make no difference are left out, such as an AND with one input made an OR.

## How it goes

1. The suite runs twice on the unchanged program, and has to pass both times. The copy has the slot's simulators but no real devices, so a suite that needs one doesn't pass there: add a simulator first.
2. At most 30 changes (up to 300) are picked, in turn from every kind. The same seed picks the same ones, so you can compare the score after adding a test.
3. Each is tried in a new [throwaway processor](version-bisect.md#where-the-versions-run). The slot itself is only read, and the copy is kept away from real devices ([what the barrier is](version-bisect.md#what-the-barrier-is)). A suite that runs much longer than normal is cut off, which counts as noticed.
4. At the end the suite runs on the unchanged program once more. If it fails now, it says so: some changes may only seem noticed.

It stops after 15 minutes (up to 120) and reports what it has. One run at a time on an OpenVP, and none beside a side-by-side run or a search through the versions. The last result of each slot is kept until OpenVP restarts.

## Reading the result

The score is the percentage of the changes tried that some test noticed. 100% isn't the goal: some changes make no difference anyone could see (a 100 ms pulse that is now 200 ms), and with 30 of thousands of changes the score is a sample. Go through the list instead. For each change nobody noticed, ask whether you would want to know. If so, that is the test to write.

**Never reached** means that no signal there changed while the suite ran, so it couldn't notice: a part of the program without a test.

## Command line

```
openvp mutate Room.openvp-test.json --program Room.smw --max 50 --seed 1 --min-score 70 --report missed.txt
```

Exit code 0 when done, 1 below `--min-score`, 2 when the suite couldn't be scored. A report that ends in `.json` is JSON.

## REST and MCP

| | | |
|---|---|---|
| `GET /api/slots/{n}/mutation-test` | View | `run`: the one going on, or the last, or null. `?format=text` for the report as text |
| `POST /api/slots/{n}/mutation-test` | LoadProgram | Start: `checkId` or `suite` (the JSON), and optionally `version` (a version id; default the program that is loaded), `max`, `minutes`, `seed` |
| `DELETE /api/slots/{n}/mutation-test` | LoadProgram | Stop |

A suite also needs the permissions of its steps. `run.state` is `running`, `done`, `none` (`headline` says why) or `stopped`. Each of `run.changes` has `change` (`kind`, `symbol`, `place`, `change`, `signals`), `result` (`noticed`, `unnoticed`, `unknown`, or null when it wasn't tried), `by`, `why` and `reached`.

Over MCP: `mutate_suite` with `action` start, status or stop.
