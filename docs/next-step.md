# Next step and Check now

A red room is only useful to know about if someone knows what to do. For each room that isn't green, OpenVP says what to do next in plain words, opens the right guided fix, and checks the room again when you have done something.

On **Monitor → Room status** and **Monitor → Room health**, for accounts that may run checks (the Signal permission). Everyone else sees the pages as before.

## The next step

Fixed rules, no AI. The first that fits:

| | What it says | Start guided fix opens |
|---|---|---|
| The program isn't running | It has to run again first | the playbook for a stopped program |
| A device isn't answering, or reports an error or fault | What to do about it. For a fault it is the action from the device's [error table](error-codes.md), and what OpenVP goes by is listed below it | the playbook for a silent device, or for that fault, else for what the check found |
| The last check failed | Go through the steps, or, when no playbook fits, look and ask someone | the playbook that fits what failed |
| Not checked, or too long ago | Check it (again) | the one for what failed the last time, if anything did |
| No program, or no check set up | Who has to do something | none |

- What failed comes from the last result of the [room checks](room-checks.md), and what it means from what a person confirmed in the [room model](room-model.md). Without a model, playbooks are only found by the test's name (`failedTests`).
- What is wrong now comes from the [troubleshooter](troubleshooter.md). The device the failed test was about comes first. A minor fault of another device is only mentioned under *Also*. That the room or a display is off isn't mentioned at all: after a check it should be.
- **Start guided fix** starts a [playbook](playbooks.md) session with the device, symptom, alert kind and failed test filled in. Nothing is pressed until you agree to a step, and each step checks your permission and the slot lock as always.

## Check now

1. Only the tests that failed last time run, each with the suite's setup and clean-up, so you know soon whether the repair helped.
2. Then every check of the room that is turned on runs completely, whatever came out of the first part.

**Only the whole check counts.** The first part isn't a result: it changes no colour, raises or clears no alert, marks no program as known-good and leaves no report. It is in the activity feed. A test that needs an earlier test to have run may fail in the first part and pass in the second; the outcome then says it may come and go.

The first part is left out when nothing failed, when the check was changed since, or when everything in it failed (the whole check is then the same). If the first part can't be done, because the slot is locked, someone is in the room or you stop it, nothing else runs and the room stays as red as it was.

It presses things for real. The [live block](test-suites.md#testing-a-real-room-live-suites) counts in both parts, so a check that waits for an empty room refuses for a while after you used the touch panel. You are asked first, with a warning when a check has no live block. It needs what the checks' steps need. Nothing here ever starts by itself.

A replayed recording isn't part of it: replay it again on Room health.

## REST and MCP

| | Needs | |
|---|---|---|
| `GET /api/status/rooms` | View | With Signal, each room also has `next` (`text`, `because`, `also`, `guide` with `id`, `title` and `facts`, `first`, `canCheck`, `whyNot`, `unattended`) and `recheck` (`stage`: failed, whole or done; `text`; `status`) for 10 minutes after a check, in memory only |
| `POST /api/slots/{n}/checks/run?failedFirst=true` | Signal, and what the steps need | Check now. Without `failedFirst`, only the whole check |
| `POST /api/slots/{n}/playbooks/sessions` | View | Start the fix: `playbookId` is the guide's `id`, `situation` its `facts` |

Over MCP: `get_room_health` with `plain: true`, `run_room_check` with `failedFirst: true` (test slots only, where that rule is on), and `start_playbook`.
