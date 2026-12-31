# Heads-up before a meeting

When a room is red shortly before a meeting, the people who look after it are told: what is broken, what to do meanwhile, and which other rooms are free then and OK. OpenVP learns when a room is taken from the room's calendar. It needs no account at the calendar and books or moves nothing.

**Monitor → Room health → Meetings.** Only an Admin can set it up.

## A room's calendar

Under **Add a calendar…**, either

- the address of the room's calendar in iCalendar format (`.ics`), read every 15 minutes, or
- a calendar file, read once.

Use the calendar of the room itself (its mailbox or resource), one per room. Many calendar programs can publish a calendar at such an address; a calendar that shows only free and busy times is enough, and the better choice.

**What is kept.** Only when meetings begin and end, 60 days ahead. Titles, descriptions, places and people are passed over while reading and never saved, shown or logged. The times from an address are only in memory; those from a file are in `data/history/meetings/`, and the file itself isn't kept. Everyone who may see a room can see when it is taken.

**The address is a secret.** Whoever has it can read the calendar, so it is kept with OpenVP's other secrets, never shown again (only its host), and is not in Git, logs or an export without secrets.

**Where it may be.** The same rules as for other outgoing requests: `http` or `https`, no user name in the address, no redirects, no cookies, 20 seconds, 5 MB. OpenVP looks at the address it really connects to and refuses this computer and private networks, unless the server is started with `OpenVP:CalendarPrivateAddresses=true` for a calendar server in your own network. Link-local and cloud metadata addresses are always refused. Requests don't go through a proxy.

## When people are told

A room gets one message per meeting, when all of this is true:

- the [room status](room-status.md) is **red**. Amber (nobody knows, or a workaround is on) isn't enough
- a meeting begins within the set time (60 minutes; 5 to 1440). If the room becomes red after that, the message goes out then. A meeting that has begun, or takes the whole day, gets none
- **Tell people when this room has a problem before a meeting** is on, and the room has a channel
- the calendar was read within the last 24 hours (a file: until the day it is known to)

The message goes through the [alert channels](../README.md) chosen for the room, outside the alert rules and quiet hours. It has the faults from the room status, the workaround of its [known issues](known-issues.md), the [next step](next-step.md), and the free rooms for each meeting. The desktop notification and the alert history only say that there is a room with a problem, because accounts that may see only some rooms read them too.

A meeting also keeps OpenVP from restarting anything there [by itself](self-healing.md).

A room that is repaired after that gets no second message.

## Which rooms are called free

Only those where OpenVP knows it: the calendar was read within 2 hours (a file: uploaded within 24 hours), reaches far enough and has no entry that couldn't be read; nothing in it overlaps the meeting; and the room is green without a known issue. At most five are named. OpenVP doesn't compare size or equipment, and somebody may book the room in the meantime, so look before you move a meeting.

## Writing to organizers

Off. An Admin who is [a person](room-model.md#who-is-a-person) (not the access key or an API token) can turn on **Also write to the organizer of the meeting** and choose an email channel for its server and sender. If the calendar has the organizer's email address, they get what is wrong, the workaround and the free rooms. The address is only in memory, is never saved, shown or logged, and is forgotten when this is turned off. It works with an address, not with a file. At most 50 a day.

## What it can read

| | |
|---|---|
| Entries | with an end or a duration; several in a row; whole days. Cancelled ones and those shown as free don't count |
| Repeating | every so many days, weeks, months or years, with a count or an end; on weekdays, days of the month (also from the end), the first to fifth or last weekday (`BYDAY=2MO`, `BYSETPOS`), months; extra days (`RDATE`) and left-out ones (`EXDATE`) |
| Changed instances | one of a series moved or cancelled |
| Limits | 5 MB, 20,000 entries, 200 time zones with 200 parts each, and 5 seconds to read it. A file with more in it is refused |
| Time zones | UTC; IANA names (`America/Toronto`); Windows names (`Eastern Standard Time`); zones described in the file, whose clocks change by a yearly rule or on single days. A time without a zone is the server's. Summer time is followed |
| Free/busy | `VFREEBUSY` with busy times |

**Not supported:** repeating by the hour, minute or second, `BYWEEKNO`, `BYYEARDAY`, `BYHOUR` and the like, yearly on a weekday without a month, `EXRULE`, periods in `RDATE`, changes to "this and all following" (`RANGE`), and zones that are neither known nor described. Such an entry is left out and counted, the page says how many, and the room is never called free while there are any. Calendars that need a sign-in, CalDAV, and one calendar for several rooms aren't supported either.

If OpenVP runs without the ICU library, Windows names of zones only work when the file describes them, as Outlook's do.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/meetings?start=&end=` | when rooms are taken in the next 7 days, and `headsUp`; with a start and an end also `free` | View |
| GET, PUT `/api/meetings/settings` | `minutesBefore`, `organizers`, `mail` (an email channel's id) | Admin, all slots |
| PUT `/api/slots/{n}/calendar` | `enabled`, `channels`, `address` (`""` takes the calendar away). Reads a new address at once and says how that went | Admin |
| POST `/api/slots/{n}/calendar/file` | the `.ics` file as the body | Admin |
| POST `/api/slots/{n}/calendar/refresh` | reads the address now | Admin |
| DELETE `/api/slots/{n}/calendar` | forgets the calendar and the room's settings | Admin |

Over MCP, `room_meetings` reads the same: when rooms are taken, what is wrong before a meeting, and which rooms are free in a span of time. It changes nothing.

The settings are in `data/calendars.json` and go along with exports and Git. Which meetings people were told about is in `data/history/meetings/told.json`.
