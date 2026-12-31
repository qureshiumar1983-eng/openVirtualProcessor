# Flight recorder

Answers "what happened in the minutes before it failed at 2:14 am". For each slot that has it switched on, OpenVP keeps the last five minutes in memory, on one timeline:

- signal changes, with what caused them when the runtime knows
- panel touches and EISC inputs
- text sent and received on COM ports and sockets
- log lines, exceptions (with the stack trace) and changes of the slot's state

When something goes wrong it keeps collecting for ten more seconds and then saves all of it as a **capture**.

It is off until you switch it on, slot by slot, and a slot that has it off pays nothing for it.

## Using it

In the console open **Monitor → Flight recorder**, choose the slot and press **Switch on**. The page lists the slot's captures and shows one as a timeline that you can narrow by kind, time and text. **Capture now** saves the last minutes for a problem that isn't a crash.

| REST, under `/api/slots/{n}/flight` | Needs | |
|---|---|---|
| `GET` | View | settings, what it is doing now, and the list of captures |
| `PUT /settings` | Debug | changes the settings you send; the others keep their value |
| `POST /trigger` `{"reason": "..."}` | Debug | captures now; the answer has the `id` and when it can be read (`readyAt`) |
| `GET /{id}` | Debug | the capture as JSON |
| `GET /{id}/text?max=&kinds=&from=&to=` | Debug | as text: at most `max` events (1000, up to 20000), only these kinds (`touch,log`), only this time (seconds from the trigger; negative is before it) |
| `GET /{id}/download` | Debug | the file as it was saved |
| `DELETE /{id}` | Debug | deletes it for good |

| MCP tool | Needs | |
|---|---|---|
| `flight_recorder_status` | View | settings, state and captures |
| `set_flight_recorder` | Debug | on or off, and the main settings |
| `capture_flight` | Debug | captures now, with a reason |
| `read_flight_capture` | Debug | the text, with `kinds`, `fromSeconds` and `toSeconds`; at most 300 events and 40,000 characters unless asked for more |
| `delete_flight_capture` | Debug | deletes it for good |

The tools that change something follow the test-slot rule ("Allow AI testing"). A slot lock doesn't stop any of this, because none of it touches the program. Changes, captures, downloads and deletions are in the activity feed.

## What makes a capture

| Trigger | When |
|---|---|
| `fault` | the program faults (a crash, or stuck longer than the crash policy allows), or fails to load or start |
| `exception` | the program throws an exception nothing catches, even if it keeps running |
| `watch` | one of the slot's watches comes true |
| `manual` | somebody asks for one, with a reason |
| `report` | somebody [reports a problem](problem-reports.md) with the room |

The first three can each be switched off. A trigger that hits while a capture is still collecting is added to that capture instead of starting another. An exception that also faults the slot is therefore one capture, and if the crash policy restarts the program within those ten seconds, the restart is on the timeline too. Reloading a program doesn't clear the timeline.

## What is in a capture

A JSON file, `data/flight/slotNN/<id>.json`:

- the reason, what triggered it, and any other triggers that joined it
- the program: name, kind, file name, size and date, and the kept version if known; and OpenVP's version
- the slot when it was triggered: state, last error, what its thread was running and for how long, how many events were waiting, and each IP ID with online or offline
- the timeline, oldest first; `t` is in milliseconds from the trigger, negative before it
- notes about gaps, for instance when the slot was too busy for the whole five minutes to fit

The same capture can be had as plain text, to read or to give to an AI assistant. The text shows at most 1000 events unless asked for more: the ones nearest the trigger, with half the room kept for everything that isn't a signal change.

It does not hold the value of every signal at the start, only the changes. Text longer than 1024 characters is cut, with its real length noted.

## Captures can contain passwords

A login sent to a display over RS-232 or Telnet is on the timeline as it was sent, and so is anything the program puts in a serial signal or a log line. OpenVP doesn't know which text is a password, so it doesn't try to hide any.

- On Linux and macOS the files and their folders can only be read by the account OpenVP runs as. On Windows they get the permissions of the data folder, so keep that folder private.
- Deleting a capture deletes it for good; it doesn't go to the trash.
- Reading, downloading or deleting one needs the Debug permission (Programmer or Admin). Anyone who can see the slot sees the list, with each capture's reason, which can quote an error message.
- Captures aren't in backups, exports, Git or the support bundle.
- Read a capture before you send it to anyone, and leave the flight recorder off in slots where this isn't acceptable.

## Limits

| Setting | Default | Allowed |
|---|---|---|
| `windowSeconds`: how far back | 300 | 10 to 3600 |
| `tailSeconds`: how long after the trigger | 10 | 0 to 120 |
| `maxEvents`: events held in memory | 20000 | 100 to 200000 |
| `maxKilobytes`: memory for them, roughly | 4096 | 64 to 65536 |
| `keep`: captures kept per slot, newest first | 20 | 1 to 200 |
| `minIntervalSeconds`: between automatic captures of one kind | 60 | 5 to 3600 |

Signal changes have three quarters of the events and half of the memory to themselves, so a flickering signal can't push out the touches and log lines that explain it.

So that a crash loop can't fill the disk or push out other captures, there are also fixed limits per slot: at most 6 automatic captures of one kind an hour, at most 3 a day for the same reason (numbers in it aside), at most 30 manual ones an hour, and 100 MB in all. The next capture says how many triggers were skipped.

When there are more than `keep`, the kind with the most captures gives up its oldest. Captures from problem reports are counted apart, because anyone in the room can cause them: 5 are kept, or up to 20 with those an open report points to, in at most 25 of the 100 MB. The newest capture of a fault and that of an open ticket always stay, and one an open report points to goes last.

The settings are saved in `flight.json` in the slot's folder. They are in exports and backups, and an import brings them back and switches recording on or off to match. Changing them doesn't clear the timeline; switching off does, after saving a capture that is still collecting.

## What it costs

Measured twice on a busy, shared 2-core Linux build machine, per signal change:

| | |
|---|---|
| Off | 1 ns, and no memory |
| Anything listening to the slot's changes (a debugger, for instance) | 0.2 to 0.3 µs |
| Flight recorder on | 0.2 to 0.6 µs |

A slot with 1000 changes a second spends at most about 0.06% of one core on it. A trigger with a full buffer held the slot's thread for 0.8 ms, once per capture; files are written on another thread. A full buffer of simple changes makes a file of about 1.8 MB. Expect other figures on other machines; the test `FlightRecorderTests.Cost_per_signal_change_is_small` prints yours.

## What it can't do

The timeline is in memory until it is saved. If the OpenVP process itself is killed, or the machine loses power, the minutes before that are lost. A normal shutdown saves a capture that is still collecting, but doesn't start one.
