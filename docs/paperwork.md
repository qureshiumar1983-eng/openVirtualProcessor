# Paperwork

Two documents that OpenVP writes from what it already has on record, each one HTML file that needs nothing else, to print, keep or send. Nothing in them is estimated: what nobody recorded says "not known".

**Monitor → Room health → Paperwork** (`health.html#paperwork`).

## Handover pack

For one room: whom to call, what is installed ([asset records](asset-records.md)), [how to use the room](room-guide.md) with its pictures, the [room checks](room-checks.md) and their last results, the last [commissioning](commissioning.md) sign-off with its list, the [care tasks](care-tasks.md), and room for two signatures. At the top it lists what is missing or out of date; the page shows the same list. **Contacts…** is where you write down whom to call. There are no passwords in it, unless somebody wrote one into a guide, a note or a task: read it before you hand it over.

## Service report

For a month, about one room or all of them. The meaning of each number is in the report:

| | |
|---|---|
| Ready at 08:00 | Of the known days, how many the room was ready. Ready: the program ran, no device had a fault OpenVP knew of, and the last run of each room check in the 24 hours before had passed. Not ready: one of those was wrong. Not known: everything else, and not counted. No percentage when fewer than half of the days are known |
| Incident | A time in which the program didn't run, a device had a fault or a failed check hadn't passed again. What overlaps is one incident. A person's [problem report](problem-reports.md) at another time is one of its own, until it is closed. Under two minutes is an interruption |
| Time to detect | From the beginning OpenVP saw, until the first alert arrived in a channel other than the computer's own screen, or somebody reported it |
| Time to fix | From the beginning to the end, only where OpenVP saw both |
| First sign to seen working | For the others, such as a failed check until the next one that passed. Never mixed with the time to fix |
| Remotely, on site, by itself | As a person wrote it down under **Incidents…**. OpenVP can't see it, and says how often nobody did |

Below the numbers: the incidents one by one, the days that weren't ready or aren't known with the reason, hours on, care that was done, changes to the devices, warranties and [ratings](room-ratings.md).

Good to know:

- Without a room check every night, most days are "not known". A quiet check is enough.
- Stopping a program on purpose, and OpenVP being off, count as not running.
- The records don't go back for ever: when the program ran is kept for 90 days, check results for as long as set on the Checks tab (90 days), the last 500 alerts and the last 500 device faults of a room. The report says when a month isn't covered, so make it soon after the month ends.
- With alerts switched off on the server there is no record of when the program ran or who was told.

## Sending it

**Send every month…** (Admins): the day and time, the [alert channels](../README.md), by when a room has to be ready, whether weekends count, and the site's name. It sends last month's report about every room. Email gets a short text and the report as an attached file; a webhook gets the HTML in `html`; chats get the main numbers; the desktop and the alert history get neither rooms nor numbers. A report that was due while OpenVP was off goes out when it starts.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/health/paperwork` | the rooms you may see, with contacts and what their packs lack | View |
| GET `/api/slots/{n}/paperwork` | one room, with its incidents of the last 62 days | View |
| GET `/api/slots/{n}/paperwork/handover` | the pack | View |
| GET `/api/slots/{n}/paperwork/service?month=2026-11&format=html` | the report, or with `format=json` its numbers. Without a month the last full one | View |
| GET `/api/health/paperwork/service?month=…&format=…` | about every room you may see | View |
| PUT `/api/slots/{n}/paperwork/contacts` | `{"contacts": [{"role": "…", "name": "…", "phone": "…", "email": "…", "note": "…"}]}`, the whole list | Schedule |
| PUT `/api/slots/{n}/paperwork/incidents/{id}` | `{"how": "remote", "name": "Kim", "note": "…"}`; `onsite`, `self`, or null to take it back. The last 92 days | AlertAck |
| GET, PUT `/api/paperwork/settings` | `enabled`, `day` (1 to 28), `time`, `channels`, `readyAt`, `weekdays`, `site` | Admin, all slots |
| POST `/api/paperwork/send` | `{"document": "service", "month": "2026-11"}`, or `{"document": "handover", "slot": 1}`; also `channels` | Admin, all slots |

Over MCP, `room_paperwork` gives the numbers with their gaps and definitions, says what a pack lacks, and writes down how an incident was fixed. It can't send anything.

## Where it is kept

- Contacts: `data/program01/paperwork/contacts.json`, in every export, never in Git.
- How incidents were fixed: `data/history/paperwork/slot01.json`, only in an export that includes history.
- The settings are with the alerts' (`alerts/config.json`). The documents aren't kept; they are written anew each time.
