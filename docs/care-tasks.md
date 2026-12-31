# Care tasks

What has to be done in a room again and again: new batteries for the microphones, a clean projector filter, a wiped panel. OpenVP keeps the list for each room, says when something is due, notes who did it, and reminds you when it is late. It only keeps the list: it doesn't touch the room or see whether the work was done.

**Monitor → Room health → Care.**

## Tasks

A task has a title, instructions, and an interval: every so many days, weeks or months. The next day it is due counts from the day it was last done, so a late task doesn't pile up. **Next due** sets another day by hand; after the next tick the interval counts again. A task that is turned off is never due.

**Suggestions for this room** are starter tasks that fit the kinds of devices in the [room model](room-model.md) (microphone, touch panel, projector, display, camera, codec, screen, switcher), and one for any room. They are general advice; the device's manual goes first. Nothing is added until you save it.

A task can hold the id of a photo (`photo`, over REST). Nothing shows it yet.

## Ticking off

**Done…** asks who did it, and takes a note. A task counts as done once a day. **History…** lists who did what; **Take back** there undoes a mistake, and the task is due again.

## Reminders

From 08:00 on the day after a task was due, the room raises a **care.overdue** alert (a warning) that names every overdue task, through the channels your [rules](../README.md) choose. It is repeated when another task becomes overdue, and otherwise once a week. It ends when nothing is overdue. After OpenVP restarts, the same alert is active again within a minute, and nobody is told a second time. When alerts are switched off in the settings, there are no reminders.

## On the QR page

With **Also on the page behind the room's QR code**, the task is on the [room help page](room-help.md) while it is due, and up to a quarter of its interval before (a week at most). Whoever has the code can read it and tick it off with a name; nobody checks the name. The history marks it as coming from the QR code. The page never shows who did something.

It is off for every task until [a person](room-model.md#who-is-a-person) turns it on. Only a person can change a task that is there, too: the access key, an API token and an assistant are refused.

## Where it is kept

- The tasks: `data/program01/care/tasks.json`. They go along with every export and Git.
- What was done, with the names: `data/history/care/slot01.json`, the last 1000 entries. Only in an export that includes history, never in Git. Restored without it, a task counts from its first day again.

A room holds 50 tasks. The tasks belong to the slot: change them when it gets another room.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/health/care` | every room you may see | View |
| GET `/api/slots/{n}/care` | one room: tasks, suggestions, history | View |
| POST `/api/slots/{n}/care`, PUT `.../care/{id}` | `title`, `instructions`, `every`, `unit` (`day`, `week`, `month`), `start` (`2026-03-31`), `enabled`, `helpPage`, `photo`; with PUT, what you leave out stays | Schedule |
| DELETE `/api/slots/{n}/care/{id}` | deletes the task, not its history | Schedule |
| POST `/api/slots/{n}/care/{id}/done` | `{"name": "Kim", "note": "..."}` | AlertAck |
| DELETE `/api/slots/{n}/care/done/{entry}` | takes a tick back | Schedule |

They work in a locked slot, because nothing in the room changes.

Over MCP, `care_tasks` lists, saves, ticks off and deletes. It can't put a task on the QR page or take a tick back. Changes follow the test-slot rule.
