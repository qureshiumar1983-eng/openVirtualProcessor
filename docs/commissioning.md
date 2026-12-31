# Commissioning a room

A list per room that has to be complete before the room is handed over. OpenVP ticks off what it can see itself, a person confirms what only a person can judge, and what won't be done is waived with a name and a reason. The result is a sign-off to print.

**Monitor → Room health → Commissioning** (`health.html#commissioning`).

## The list

| Item | Proven when |
|---|---|
| The room checks pass | every [room check](room-checks.md) that is on is green, with the version that is loaded |
| Every panel button was pressed | each button, slider and list of the loaded panel designs was touched on a panel since commissioning started |
| Panel and program fit together | the wiring check finds nothing: no button the program ignores, no feedback it never changes, no unknown object |
| Every watched device was disconnected and came back | each [watched device](device-watch.md) that is on was seen to stop answering and then answer again |
| The room comes back after a restart | the last [Start fresh](room-reset.md) restarted the program and everything came back |
| N nights in a row were green | the scheduled room checks passed in the last N nights (3, or 1 to 30) with this version |
| Backups are on | the daily backup is on, the last one worked and is at most two days old |
| Alerts reach somebody | a stopped program, repeated crashes, a silent device and a failed check each go to a channel other than the OpenVP computer's own screen, and the last message that way arrived (a test counts) |
| The loaded version is marked known-good | see [last known good](last-known-good.md) |

Below them come items of your own, which a person confirms. A room starts with two: picture and sound, and showing somebody how the room works. **List…** changes them and the number of nights.

## How it goes

1. **Start.** From now on OpenVP notes presses, device drops and restarts in this room. Before that, and after the sign-off, it notes nothing.
2. Press every button, unplug each device until OpenVP says it isn't answering and plug it in again, start the room fresh once, and let the nightly check run.
3. **Confirm…** what OpenVP can't see. **Waive…** what won't be done. Both need a name and a note.
4. **Sign off…** when nothing is open. **Report** gives the sign-off as one file, with room for two signatures on paper. **Report so far** is the same list at any time, with nothing to sign.

Deciding and signing take [a person](room-model.md#who-is-a-person): a signed-in user, or someone at the OpenVP computer. An access key, an API token, the hub and an AI assistant are refused.

## What counts, and for how long

- Everything counts for **one version of the program**. With another version loaded the sign-off is out of date, and what was seen, confirmed or waived has to be done again. OpenVP remembers the last three versions, so going back to a signed one brings its proof back.
- A waiver or confirmation covers what was missing at that moment. If more turns up, such as a new button without a function, the item is open again.
- What OpenVP can see isn't done can't be confirmed, only waived.
- A night goes from noon to noon. A red one starts the row again. A night in which the room couldn't be tested neither counts nor ends the row.
- After a sign-off the list stays live: if a check fails later, the room says that something is no longer in order.

## What it can't see

- CH5 projects, and panels without a loaded design: their buttons can't be listed, so a person goes through them and confirms it.
- Whether a touch came from the panel on the wall. A panel opened in a browser counts too, and so do an assistant's panel-press tools. A test suite's presses don't. A list counts once one of its lines was pressed.
- For some kinds of program, which buttons it listens to. Then a person compares.
- Drops while a simulator or a network redirect answers for the device don't count, nor do drops shorter than the watch needs to notice.
- The restart is one of the program. Cutting the power of the processor or the rack is a good item of your own.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/health/commissioning` | every room you may see | View |
| GET `/api/slots/{n}/commissioning` | one room | View |
| GET `/api/slots/{n}/commissioning/report?signOff=<id>` | the report; without an id how far it is now | View |
| POST `/api/slots/{n}/commissioning/start`, `/stop` | | LoadProgram, slot lock |
| PUT `/api/slots/{n}/commissioning/settings` | `{"nights": 3, "manual": ["Labels are on"]}`, both optional | LoadProgram, slot lock |
| PUT, DELETE `/api/slots/{n}/commissioning/items/{id}` | `{"decision": "confirmed" or "waived", "name": "...", "note": "..."}`; DELETE takes it back | LoadProgram, slot lock, a person |
| POST `/api/slots/{n}/commissioning/sign` | `{"name": "...", "note": "..."}`; 409 while something is open | LoadProgram, slot lock, a person |

Over MCP, `get_room_health` with `commissioning: true` reads the list. No tool changes it.

## Where it is kept

`data/history/commissioning/slot01.json`: what was seen, the decisions and the last 20 sign-offs, with people's names. It goes along with an export that includes history, not with snapshots or Git. On another installation the sign-offs, decisions and what was seen don't count ([confirmations](confirmations.md)).

## For developers

`SetupChecks` (`OpenVP.Core.Setup`) answers "is this set up?" for a room, one question per method: `NightlyCheck`, `RecentGreen`, `Backups`, `AlertRoutes`, `Watches`, `KnownGood`. Each only looks at what it is given and returns a `SetupResult`: `Ok`, `Missing` or `Unknown`, a sentence, and what is missing. `CommissioningService` (`OpenVP.Core.Commissioning`) keeps the gate; `View(slot)` is the whole of it.
