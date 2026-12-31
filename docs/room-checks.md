# Room checks

A room check is a [test suite](test-suites.md) saved in a slot under a name, so OpenVP can run it by itself: every night at 03:30, press a few things, see that the program answers, and say so in the morning. A schedule can also replay a recording.

Open **Monitor → Room health** in the console: every slot green, amber or red with the reason, when it was last checked, the last 90 days, and its checks to run, read and edit, and the [next step](next-step.md) for each room that isn't green. For everyone else there is the [Room status](room-status.md) page and its morning message.

## Green, red, amber

| | Means |
|---|---|
| **Green** | Every test passed (tests marked `skip` aside). |
| **Red** | A test failed or errored, the clean-up (teardown) failed, the check ran out of time, or a replay differed from its recording. |
| **Amber** | Nobody knows. The room wasn't tested, or not recently. |

Each result has one plain sentence saying why, the result of each test, the times, the program's name and file, what started it (a schedule, a person, MCP) and who.

A check that can't be done is amber, never green or red:

- the slot is locked, has no program, or its program is stopped or has faulted (a [quiet check](#quiet-and-full) that looks at the program is red then)
- the slot is recording, replaying, paused in the debugger or already running another check
- someone used a panel shortly before or during a check with a [live block](test-suites.md#testing-a-real-room-live-suites)
- the check was cancelled, or the slot was locked or the program replaced while it ran (if a test had already failed when it was cancelled, it is red)
- every test in it is skipped, or the check or recording was deleted or switched off

A slot is as bad as its worst check. It is green only when every check that is switched on passed, and passed recently: a result older than 36 hours turns amber, "Not checked since …". Change that time for all checks, or for one check (a weekly check needs more than a week). A check whose suite was edited is amber until it runs again. Green still says only what the suite tests, about the program that was loaded when it ran.

## Quiet and full

| | Quiet | Full |
|---|---|---|
| What it does | Only looks | May press, set, restart |
| Safe with people in the room | Yes | Only with a [live block](test-suites.md#testing-a-real-room-live-suites) |
| When OpenVP offers to run it | Every night at 02:30 | Sundays at 03:30 |

**Quiet means quiet.** A check saved as quiet is refused if any step, setup and teardown included, sends or changes something. These steps only look: `wait`, `capture`, `expect` and the other `expect…` steps. A `screenshot` isn't one, because it opens a panel and the program sees that panel come online. Neither is a step kind a plugin added, unless the plugin says it only looks. Without a depth, a check gets the one its steps have. A check from before this rule that is called quiet but presses is shown, and treated, as full.

**A quiet check made for the room.** Choose **Look every night…** on the page (or save a check with depth `quiet` and no suite). OpenVP makes four tests:

- the program is running. If it has stopped or faulted, this check is **red**; every other check would be amber
- the panels are online: those that were online when the check was made. After you add a panel, use **Fill in a quiet check for this slot** in the editor again
- the [watched devices](device-watch.md) answer, whatever is watched when it runs
- no device [reports a fault](error-codes.md)

When nobody can tell, because no device is watched, the program hasn't talked to one lately or a simulator answers in its place, that test is *not tested* and says so. It isn't a pass, but it doesn't turn the room amber. Green then rests on the other tests. OpenVP asks the devices nothing itself.

A full check is one you or an assistant write; OpenVP doesn't guess what may be pressed. When one is set to run weekly this way, its result counts for 8 days.

In a room that has a full check, only that one marks a program [known-good](last-known-good.md): a check that only looks proves less.

The page shows quiet and full apart when a room has both. The slot itself is as bad as the worse of them.

## Flaky tests

A test that passes one time and fails another, though nothing changed, says little about the room and hides real faults. OpenVP looks for them in the last 50 kept runs of a check, since its suite or tags last changed. A test is **flaky** when at least two of these happened: it went from passing to failing or back, or it needed a retry. Failing from one night on isn't flaky: something broke. A change between two runs with different programs (by name or file name) doesn't count; a new version under the same name isn't noticed.

Room health marks the check, and **Results…** lists the tests with how often they failed and what they said last. It is a hint only: red stays red.

## Saving a check

| | |
|---|---|
| Name | Up to 80 characters, one of each per slot |
| Suite | The suite's JSON, up to 256 KB, 100 tests and 2000 steps, counted with blocks and rows filled in |
| Tags | Run only the suite's tests with one of these [tags](test-suites.md#shorter-suites-variables-blocks-rows-and-tags), or leave out those with one. What is left out is no part of the check: not of its result, nor of the permissions it needs |
| Depth | `quiet` (only looks) or `full`. Left out: by its steps |
| Enabled | Off: schedules skip it and it doesn't count towards the slot |
| Time limit | 1 to 1800 seconds (300) |
| Counts for | Hours until a result is out of date (the general setting) |

A slot holds up to 20 checks. The suite is checked when it is saved, and a suite with mistakes is refused. A signal or control the loaded program doesn't have is only a warning, since another program may be loaded by the time the check runs.

**Nobody is watching.** Presses are real, on real devices if the slot has them. A check that presses things without a [`"live"` block](test-suites.md#testing-a-real-room-live-suites) carries a warning wherever it is shown, and when it is saved or put on a schedule: it won't wait for an empty room, won't stop when someone touches a panel and has no volume limit. OpenVP warns; it doesn't refuse. Add teardown steps too, so the room is off again afterwards.

**Permissions.** Saving, running and scheduling a check needs what its steps need, teardown included: Signal to press, Operate for `restart`, Recording for `replay`, Simulator for `sendPortRx` and `restoreState`, Snapshot for `snapshotState`. Saving, changing and deleting also need Schedule. A schedule runs with nobody's rights, so this is checked when it is set up.

A saved check can't use files on the OpenVP computer, so `panels` and replaying a recording from a file are refused. Load the panels first, and use recordings saved in the slot. `program` and `slot` in the suite are ignored: a check tests what is loaded in its own slot.

## Schedules

Two more things a schedule can do: **run a room check** (`runSuite`, with the check) and **replay a recording** (`replay`, with the recording, at its original speed). In the schedule's history green is *ok*, red is *failed* and amber is *skipped*.

A locked slot isn't tested. Locking a slot also stops the check that is running in it. **Run now** on the Schedules page starts it and answers at once (`202`), since a check can take half an hour. When a check stops half way through a `press`, that button is released. Teardown steps still run; without them, anything else it changed stays as it was at that moment.

## Alerts

A check that goes red raises a **check.failed** alert ("A room check failed", a warning). It clears when the same check is green again, or is switched off or deleted. An amber result neither raises nor clears it. As with any warning, a rule's quiet hours hold it back.

## Where it is kept

Checks are in the slot's folder, `data/program01/checks/`, and go along with a processor export and import. The two settings are in `data/roomchecks.json`. Results are in `data/history/roomchecks/`, one file per slot, for 90 days by default, and never more than 5000 results or about 4 MB per slot; they are exported with the rest of the history. Results don't include log lines or the steps' text, but the message of a failed step does show the value the signal had. The newest runs also have their steps, for a [report](evidence-reports.md) to print and sign.


They are also copied by [Git-backed config](../README.md#git-backed-config), without the results.

## From an AI assistant (MCP)

| Tool | |
|---|---|
| `get_room_health` | Every room (or one) with its status, reason, checks, what runs now and how long the panel has been idle |
| `get_health_run` | One result with every test, or the latest results |
| `list_room_checks` | The slot's checks and their `flaky` tests; with `checkId` also the suite |
| `save_room_check`, `delete_room_check` | Add, change or delete a check |
| `run_room_check` | Run a check, or replay a recording as one; `failedFirst` begins with what failed last time. After `waitSeconds` it goes on by itself |
| `cancel_room_check` | Stop it |

The permissions are the ones above, and the tools that change anything (saving, deleting, running, stopping) follow the rule for [test slots](../README.md#testing-with-an-ai-assistant-mcp): where MCP may only change slots marked **Allow AI testing (MCP)**, that goes for saved checks too. No MCP tool makes a schedule; a person decides what runs at night. If a schedule already runs a check, a change made over MCP counts from the next run.

The `write_room_check` prompt has the assistant look at the room without pressing anything, propose a check with a live block, a volume limit and a teardown that turns the room off, and list the risky controls for you to approve before it saves.

## REST

| | |
|---|---|
| `GET /api/health/rooms` | Every slot's health |
| `GET /api/health/rooms/days?days=90` | The days on which something ran, per slot |
| `GET`, `POST /api/slots/{n}/checks` | The slot's checks; add one (`name`, `suite`, `depth`, `enabled`, `timeoutSeconds`, `staleAfterHours`, `tags`, `excludeTags`) |
| `GET /api/slots/{n}/checks/quiet-suite` | The quiet check OpenVP would make now. `POST` with `"depth": "quiet"` and no suite saves it |
| `GET`, `PUT`, `DELETE /api/slots/{n}/checks/{id}` | One check, with its suite and `flaky` tests. A PUT changes only the fields it has |
| `POST /api/slots/{n}/checks/{id}/run` | Run one; `?kind=replay` with a recording's id. `200` with the result if it was over at once, else `202` |
| `POST /api/slots/{n}/checks/run` | Run all that are turned on, one after the other (`202`). `?failedFirst=true`: [what failed last time first](next-step.md) |
| `POST /api/slots/{n}/checks/cancel` | Stop |
| `GET /api/slots/{n}/checks/history` | Results: `limit`, `check`, `status`, `before`; `/history/{run}` for one with its tests |
| `GET`, `PUT /api/checks/settings` | `staleAfterHours`, `keepDays` (changing them is for Admins) |
