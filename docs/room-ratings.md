# Rate this room

Two buttons, **Good** and **Not good**, on the [room help page](room-help.md) behind the QR code and for each room on **Monitor → Room status**. They show whether people are content with a room, also when every check is green.

- **Good** is counted, and that is all.
- **Not good** asks what went wrong (a list, own words, or neither) and makes a [problem report](problem-reports.md): what the room was doing, the known faults, and the last minutes if the flight recorder is on. It raises the **problem.reported** alert like any report.

A rating never touches the room.

## Where you see it

**Monitor → Room health → History and wear** has a line per room: how many ratings were good, what was wrong most often, a bar per day, and **Not good…** with the last ones and their reports. The percentage is compared with as many days before; *better* or *worse* appears with at least 5 ratings on both sides and 10 points between them. The help page never shows results.

## What is kept

Counts per day for 400 days, and the time, choice and report of the last 100 thumbs down, in `data/history/ratings/slot01.json`. They go along with an export that includes history, not with Git.

No name, account or address is saved with a rating, its report, the activity feed or the audit log, also for people who are signed in. What somebody writes in their own words is kept as written.

## Limits

| | |
|---|---|
| One phone or account | 3 in 10 minutes for a room |
| A room | 30 an hour, 200 a day |
| Reports made by a thumbs down | the [room's own limits](problem-reports.md#limits); from the QR code together with its **Report a problem**: 4 an hour, 10 a day |

When no report can be made, the thumbs down still counts and keeps the person's words itself. The limits on ratings start again when OpenVP restarts. Phones behind one router can look like one phone.

Anyone with the code can rate, so read a trend as a hint.

## REST and MCP

| | | Needs |
|---|---|---|
| POST `/api/slots/{n}/ratings` | `{"up": true}`, or `{"up": false, "what": "no-picture", "text": "..."}` | View |
| GET `/api/health/wear?days=90`, `/api/slots/{n}/wear?days=90` | `ratings` for each room, with the counts per day | View |

Over MCP, `get_room_health` with `historyDays` has the same `ratings`, without the days. There is no tool that rates.
