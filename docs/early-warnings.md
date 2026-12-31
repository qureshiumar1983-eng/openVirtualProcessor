# Early warnings

Some failures announce themselves: a device answers slower every week, drops out more often, or OpenVP uses more and more memory. OpenVP compares what it measures anyway with what is usual for that room at that time of day, and warns when something is clearly worse: "DSP: replies slowed from 40 ms to 900 ms."

**Monitor → Room health → Early warnings.**

It only looks. It sends nothing to a room or a device.

## What is compared

| | From | Per | Warns from |
|---|---|---|---|
| Time to answer | [watched devices](device-watch.md) | hour, the middle value of 10 replies or more | 2.5 times the usual, and 100 ms more |
| Left unanswered | watched devices | hour, with 20 sends or more | twice the usual, and 15 percentage points more |
| Events waiting in the program | the metrics history | hour | 3 times the usual, and 20 more |
| Errors in the slot's log | the log | hour | 3 times the usual, and 20 more |
| Memory of OpenVP as a whole | the metrics history | hour | 1.5 times the usual, and 200 MB more; or it climbs steadily for seven full days, by a quarter and 200 MB |
| Dropped out | [history and wear](history-and-wear.md): went offline or stopped answering | day | 3 times the usual, and 5 more |
| Errors the device reported | history and wear | day | 3 times the usual, and 5 more |

On top of that a value must be further away than the noise: six times the usual scatter.

**Usual** is the median of the same time of day, an hour more or less, over the last 28 days; for what is counted per day, of the days before. The scatter is the median distance from it. Both hardly move because of a few bad hours, and hours that were out of the ordinary don't count towards what is usual.

- With fewer than **7 days** to compare with, it says *Learning* and never warns. A time of day at which nothing happens is never judged.
- A warning needs **three such hours in a row**, and ends after three ordinary ones. In a simulation of 200 devices over 60 days, with a scatter of up to 50% from hour to hour and now and then a really bad hour, at most one warning was false. What is counted per day warns as soon as the day's count is too high, and ends when neither today nor yesterday is out of the ordinary.
- Another program, or another address or port of a watch, starts the learning again. Memory starts again when any slot's program changes.
- Left out: a simulator or a redirect that answers for the device, a test clock, a program that is stopped or paused in the debugger, and a recording that is replayed. A device that doesn't answer at all has its own alert (`device.silent`).

## The alert

Kind `early.warning`, a warning, sent through the channels your alert rules choose. It ends by itself. After OpenVP restarts it goes on without telling anybody again.

**This is usual now…** (needs Schedule) is for after a device was replaced or a room is used differently: the warning ends, and what is usual is learned from then on. If nobody does that and it stays the same for about three weeks, it becomes what is usual by itself, and the alert says so.

## Good to know

- It is a hint, not a diagnosis, and no warning isn't proof of health. A device that dies at once gives none.
- An hour that was going on when OpenVP stopped is judged from what came after.
- Replies later than the watch's own limit count as unanswered, not as slow.
- With `OpenVP:Alerts` off there are no alerts and no metrics history, so only devices and errors are compared, on the page.

## Where it is kept

`data/history/trends/slot01.json` (and `openvp.json`): a summary of each day with a value per hour, for 35 days. Part of an export with history, never in Git.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/health/trends` | every room you may see, and OpenVP as a whole | View |
| GET `/api/slots/{n}/trends` | one room | View |
| POST `/api/slots/{n}/trends/accept` | `{"key": "reply:1a2b3c4d"}`: this is usual now | Schedule |
| POST `/api/health/trends/accept` | the same for OpenVP's memory | Schedule, for all slots |

Over MCP, `get_room_health` with `trends: true` reads it.
