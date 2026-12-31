# Report a problem

"The projector went off again" is reported an hour later, by phone, and nobody knows what the room was doing. With this, someone in the room presses one button at the moment it happens, and OpenVP keeps what it knows.

In the console it is **Monitor → Report a problem** (`/problem.html?slot=1`): choose what is wrong from a short list, add a few words, or neither, and press **Send the report**.

## What a report holds

- the room, the time, who reported it, and what they said
- what the room was doing, in sentences, from the [room model](room-model.md) (only what a person confirmed; without a model it says so)
- what OpenVP already knew was wrong: active [device faults](error-codes.md), [watched devices](device-watch.md) that aren't answering, a program that stopped with an error
- the id of a [flight recorder](flight-recorder.md) capture with the minutes before it. The capture names the report, not what the person typed. Another report within 10 minutes points to the same one

Reporting only reads the room. It sets no signal, and works in a locked slot and when the program has stopped.

**If the flight recorder is off** for the slot, the report says so and has everything else. It isn't switched on for you, because captures can hold device passwords. A capture takes a few more seconds to be ready, and can be deleted later to make room for newer ones; the report then says that it is gone.

Every report raises a **problem.reported** alert ("Somebody reported a problem in a room", a warning), sent once through the channels your rules choose. The person's words, the state and the faults are in the message.

## Limits

A slot takes one report a minute, 6 an hour and 20 a day; after that the person is told when they can send another. A text or note has at most 1000 characters. A slot keeps 200 reports; the oldest closed ones go first, and open ones only when there are no closed ones left.

## Following up

The **Reports** tab lists them, open ones first. A report is `open` until somebody closes it, and can be opened again. Notes are kept with the name of who wrote them.

## A button on the panel

In the Reports tab choose one room, then **A button on the panel**: an IP ID and a digital join. When somebody presses that join on that panel, OpenVP makes a report, without a question. Off until you set it.

Take a join the program doesn't use, because OpenVP only listens: the press still reaches the program. OpenVP sends nothing back to the panel either, so if the button should say "Thank you", the panel or the program has to do that. Presses by a test suite, forced in the debugger or coming over an EISC don't count.

The button is saved in `devices/problembutton.json` in the slot's folder, so it goes along with snapshots, exports and Git.

## REST

| Endpoint | Needs | |
|---|---|---|
| `GET /api/problems?status=&max=` | View | reports of the slots you may use, with the rooms and the choices. `status` is `open`, `closed` or `all` (the default) |
| `GET /api/slots/{n}/problems?status=&max=` | View | one slot's, with its panel button and whether the minutes before a problem would be saved |
| `POST /api/slots/{n}/problems` | View | `{"what": "no-picture", "text": "..."}`, both optional. `what` is one of the [playbook](playbooks.md) symptoms. 429 with `retryAt` when it is too soon |
| `GET /api/slots/{n}/problems/{id}` | View | one report. `capture.status` is `collecting`, `saved` or `gone` |
| `POST /api/slots/{n}/problems/{id}/note`, `/close`, `/reopen` | AlertAck | `{"note": "..."}`, optional for the last two |
| `PUT` or `DELETE /api/slots/{n}/problem-button` | LoadProgram | `{"ipId": "03", "join": 500}` |

Anyone who can see a slot can report a problem in it, a Viewer and a read-only token too: the person in the room is the one who notices. Reading the capture needs Debug. None of this is on the internet tunnel. Someone without an account can report from the [room help page](room-help.md), with limits of its own.

MCP has `list_problem_reports` (View) and `update_problem_report` (AlertAck), which adds a note, closes or reopens. There is no tool to make a report.

## Where they are

`data/problems/slotNN/<id>.json`, one file each, readable only by the account OpenVP runs as (on Linux and macOS). They hold what people typed, so they aren't in exports, backups or Git.

In code, `ProblemReportService` in `OpenVP.Core.Problems` makes and changes reports, and its `Store` reads them. Pass your own `Source` in the `ProblemRequest` to tell your reports apart, and use the `Reported` event to hear about new ones.
