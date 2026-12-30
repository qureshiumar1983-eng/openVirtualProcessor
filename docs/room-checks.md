# Room checks

A room check is a [test suite](test-suites.md) saved in a slot under a name, so OpenVP can run it by itself: every night at 03:30, press a few things, see that the program answers, and say so in the morning. A schedule can also replay a recording.

> **Not wired yet.** The engine described here is in `OpenVP.Core`. The web console, the REST API and the MCP tools don't offer it yet.

## Green, red, amber

| | Means |
|---|---|
| **Green** | Every test passed (tests marked `skip` aside). |
| **Red** | A test failed or errored, the check ran out of time, or a replay differed from its recording. |
| **Amber** | Nobody knows. The room wasn't tested, or not recently. |

Each result has one plain sentence saying why, the result of each test, the times, the program's name and file, what started it (a schedule, a person, MCP) and who.

A check that can't be done is amber, never green or red:

- the slot is locked, has no program, or its program is stopped or has faulted
- the slot is recording, replaying, paused in the debugger or already running another check
- the check was cancelled, or the slot was locked or the program replaced while it ran (if a test had already failed when it was cancelled, it is red)
- every test in it is skipped, or the check or recording was deleted or switched off

A slot is as bad as its worst check. It is green only when every check that is switched on passed, and passed recently: a result older than 36 hours turns amber, "Not checked since …". Change that time for all checks, or for one check (a weekly check needs more than a week). A check whose suite was edited is amber until it runs again. Green still says only what the suite tests, about the program that was loaded when it ran.

## Saving a check

| | |
|---|---|
| Name | Up to 80 characters, one of each per slot |
| Suite | The suite's JSON, up to 256 KB, 100 tests and 2000 steps |
| Depth | `quiet` or `full` |
| Enabled | Off: schedules skip it and it doesn't count towards the slot |
| Time limit | 1 to 1800 seconds (300) |
| Counts for | Hours until a result is out of date (the general setting) |

A slot holds up to 20 checks. The suite is checked when it is saved, and a suite with mistakes is refused. A signal or control the loaded program doesn't have is only a warning, since another program may be loaded by the time the check runs.

**The depth is a label.** OpenVP doesn't compare it with the steps: a check called quiet that presses "All On" at night turns everything on. Presses are real, on real devices if the slot has them.

A saved check can't use files on the OpenVP computer, so `panels` and replaying a recording from a file are refused. Load the panels first, and use recordings saved in the slot. `program` and `slot` in the suite are ignored: a check tests what is loaded in its own slot.

## Schedules

Two more things a schedule can do: **run a room check** (`runSuite`, with the check) and **replay a recording** (`replay`, with the recording, at its original speed). In the schedule's history green is *ok*, red is *failed* and amber is *skipped*.

A locked slot isn't tested. Locking a slot also stops the check that is running in it. When a check stops half way through a `press`, that button is released; anything else it changed stays as it was at that moment.

## Alerts

A check that goes red raises a **check.failed** alert ("A room check failed", a warning). It clears when the same check is green again, or is switched off or deleted. An amber result neither raises nor clears it. As with any warning, a rule's quiet hours hold it back.

## Where it is kept

Checks are in the slot's folder, `data/program01/checks/`, and go along with a processor export and import. The two settings are in `data/roomchecks.json`. Results are in `data/history/roomchecks/`, one file per slot, for 90 days by default, and never more than 5000 results or about 4 MB per slot; they are exported with the rest of the history. Results don't include log lines or the steps' text, but the message of a failed step does show the value the signal had.
