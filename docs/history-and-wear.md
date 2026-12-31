# History and wear

How long the projector was on, how often the screen went up and down, which source people use, what went wrong and when. Open **Monitor → Room health**, tab **History and wear** (`/health.html#wear`).

## What is counted

Only [room model](room-model.md) feedback that a person confirmed. A suggestion counts for nothing until then; counting starts by itself once an item is confirmed.

| | From | |
|---|---|---|
| Hours on, times turned on | power | Warming up counts as on, cooling down doesn't. Turned on: it was off and is on |
| Sources | the room's source, a device's input | Hours on each, only while the room or device is on |
| Up and down | position | Each time it arrives at the other end. A stop on the way isn't counted |
| Reported errors | the error role, or an [error table](error-codes.md) on the same port | From none to an error. A second error on top of the first is the same fault |
| Offline | the online role, or OpenVP's own connection | Not for touch panels: a panel nobody has open is no fault |
| Stopped answering | a [device watch](device-watch.md) on the same port or address | |
| Uptime | the uptime history (90 days; needs alerts switched on) | How much of the time the program ran. Time OpenVP was off counts as down |

One failure can show up as an error, as offline and as stopped answering, so these are never added up.

## Gaps

OpenVP doesn't fill in what it didn't see. Nothing is counted while:

- OpenVP or the program isn't running, or in the first minute after the program starts, when feedback may still show what it starts with
- a device is offline, or its state is unknown
- a simulator or a network redirect answers instead of the device
- the slot runs on a test clock, is paused in the debugger, or replays a recording
- the computer sleeps, or its clock jumps by more than 90 seconds

That time is shown as a gap and is hatched in the bars. In the CSV its counts are empty, not 0. So the hours are what was seen: the real ones can be higher. What changed over a gap (off before, on after) counts once. A fault that began or ended in one says "some time before".

OpenVP looks once a second, so a change that lasts less than that can be missed. Feedback that someone forces in the debugger or a test looks like the real thing and is counted.

## Starting hours and service life

**Set…** takes over what the device's own menu shows, or 0 after a new lamp; counting goes on from there. A service life in hours or movements gives a bar, and when it is reached a **wear.limit** alert and a line in the activity feed. The alert ends when the counter or the limit is changed. Setting a counter needs LoadProgram and respects the slot lock. It touches nothing in the room.

The counters belong to the slot and the device's id in the room model. When a slot gets another room, set them again.

## Where it is kept

`data/history/wear/`: `slot01.json` with the totals, settings and the last 500 faults, and `slot01-days.jsonl` with a line per day for 400 days. They are saved every five minutes and when OpenVP stops, so a crash loses at most five minutes. They go along with an export that includes history, not with snapshots or Git.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/health/wear?days=90` | every room you may see | View |
| GET `/api/slots/{n}/wear?days=90` | one room: uptime, devices, days (1 to 400), faults | View |
| GET `/api/slots/{n}/wear/export?what=days&days=90` | CSV: `days` (a row per device and day) or `devices` (the counters now) | View |
| PUT `/api/slots/{n}/wear/{device}` | `hours`, `hoursLimit`, `movements`, `movementsLimit`; a limit of 0 takes it away | LoadProgram, slot lock |

Over MCP, `get_room_health` with `historyDays` gives the same without the days. There is no tool that sets a counter.

In code, `RoomWearService` (OpenVP.Core.Rooms) answers `Get(slot, days)`, `Days(slot, from, to)` and `Faults(slot, from, to, device)`.
