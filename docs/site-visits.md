# Site visits

`/visit.html` (Monitor → Service desk → **Site visit**) is a checklist on the phone for a technician on site. It needs the Technician role or higher.

## The list

Choose one or more rooms of this OpenVP and type the technician's name; client and place may stay empty. For each room the list has

1. what is on the [service desk](service-desk.md): reports, a ticket or failed check, device faults, silent devices, each with its details, the fitting [playbook](playbooks.md) and what fixed it before
2. the [care tasks](care-tasks.md) that are overdue or due within 7 days
3. a [room check](room-checks.md) at the end

**Look for new faults** adds what has come up since, and **Add something you noticed** a step of your own.

## Ticked off, and confirmed

Every step shows what OpenVP sees itself at that moment, next to what the technician says:

| Step | OpenVP confirms it when |
|---|---|
| device fault | the device doesn't report it any more |
| not answering | the device answers |
| ticket, failed check | the room's checks passed |
| room check | every check of the room that is turned on passed, begun on this visit and after the last step in that room |
| report, care task, a step of your own | it can't: it says so |

A simulator that answers confirms nothing. You can tick off something OpenVP still sees as wrong; the visit and its report show both.

**Done** works where the thing belongs: a report is closed, a care task is ticked off with the technician's name, and cause and fix go to the [fix memory](fix-memory.md), also when the fault has already left the queue. With **It worked** unticked the step stays open. **Skip** asks why.

**Go through the steps** opens the playbook as an ordinary session with the steps for your account; its result and summary are kept with the step. **Check the room now** runs the room's checks as on the Room health page, with the same permissions, lock and live block. Nothing in a room starts by itself.

## When the connection is lost

The visit is kept by OpenVP, so it goes on after a reload, on another phone, or after OpenVP restarts: open the same address, or **All visits**. While there is no connection, what you tick, skip, add or write waits on the phone and is sent when it is back. Each change has its own id, so one that arrives twice is done once. The page has to be open already: it can't be loaded without a connection. Photos, playbooks, room checks and finishing need the connection.

## The report

One HTML file that needs nothing else: a verdict, every step with what was done and what OpenVP saw, the notes, what was gone through in playbooks, the photos, and room to sign on paper. The verdict is only good when every step is done, nothing is still wrong and every room passed its check at the end. The names are as typed and marked so; nobody checked them, and they are not a signature.

You can download it before the visit is finished; it says so then. A finished visit can't be changed.

A visit can have 40 photos (5 MB each, 40 MB together). Where and when a photo was taken is removed. Photos that don't fit in the 16 MB file are named in it.

## REST

All need AlertAck, and only show visits whose rooms you may all use.

| | |
|---|---|
| GET `/api/visits` | the visits, and the rooms to choose from |
| POST `/api/visits` | `{"slots": [1, 2], "technician": "Kim", "client": "", "place": ""}` |
| GET, PUT `/api/visits/{id}` | one with its steps; PUT changes `technician`, `client`, `place`, `notes` |
| POST `/api/visits/{id}/refresh`, `/finish` | |
| POST `/api/visits/{id}/steps` | `{"slot": 1, "title": "Loose table plate"}` |
| POST `.../steps/{step}/done`, `/skip` | `{"cause", "fix", "text", "worked"}`, `{"text"}` |
| POST `.../steps/{step}/playbook`, `/check` | opens the playbook; runs the room's checks (what their steps need) |
| PUT, DELETE `.../photos/{photo}`, GET `.../photos/{photo}/image` | the picture as the body, `?step=&caption=` |
| GET `/api/visits/{id}/report` | the HTML file |
| DELETE `/api/visits/{id}` | Admin; its photos too |

A change can have an `"op"` of your own, 1 to 40 letters, digits and dashes: sent again, it isn't done again.

Visits are in `data/visits/<id>/`, readable only by OpenVP's account, because they hold names and photos. They aren't in exports, backups or Git. The last 100 are kept, 20 of them open at most.
