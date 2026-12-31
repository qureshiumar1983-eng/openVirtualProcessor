# Run without it

Keeps a room usable while one of its devices is broken. An integrator writes down beforehand what "run without it" means for a device. When the device breaks, a person switches that on. It always ends by itself, and everything it changed is undone.

In the console: **Tools → Devices → Run without it** (`/devices.html?slot=1#without`).

## Prepare a device

A mode is for one device in one slot. It has any of these:

| | |
|---|---|
| **What answers in its place** | A simulator (a *copy* of one of the slot's, or of a profile; changing the original later changes nothing here), or a spare device at another address |
| **Signals to hold** | Digital and analog signals kept at a value |
| **Sources that don't work without it** | Left out of what can be asked for: `plan_room_action` refuses them, `get_room_state` names them |
| **What people should do meanwhile** | A sentence, shown wherever the workaround is |
| **Lasts / at most** | The usual time and the longest anyone may choose (14 days at the very most) |
| **End it when the device is back** | See below |

Saving approves the mode, with your name. A device can have several modes with names of their own ("with the spare"); only one can be on. The modes are in `devices/runwithout.json` in the slot's folder, so they go along with snapshots, exports and Git. One that came from another installation can't be switched on until somebody here saves it ([confirmations](confirmations.md)).

## Work around a device now

For a device that breaks and isn't prepared: **Work around a device now…** has the same choices, and asks why and for how long (a quarter of an hour to 14 days). It starts at once and isn't kept as a mode. Everything below holds for it too. See [temporary workarounds](workarounds.md).

## Switch it on

**Run without it…** asks for how long and why. It is refused when:

- there is already a workaround for that device, port, address or signal
- the slot is locked by somebody else, or a room check or reset is going on in it
- a [watched device](device-watch.md) says that the device is answering. You can go on anyway; it then doesn't end by itself when the device is back
- a signal doesn't exist, or the stand-in can't start

The program isn't changed or restarted. Its open connection to the device is closed, as if the device had hung up, so that it connects again and reaches the stand-in.

While it is on:

- the console has a banner and a badge on the slot, and [room status](room-status.md) says "running without the projector until 17:00"
- the alert **A room is running with a temporary workaround** stays up, and so does the "isn't answering" alert that was there: a stand-in that answers is no news about the device
- [room checks](room-checks.md) are amber at best, never green, because a check that passes says nothing about what was replaced. A failed check is still red
- a test suite run by hand says `workaround` in its result, and its report isn't a pass
- an alert reminds people a day and an hour before it ends
- it survives a program reload and a restart of OpenVP

## How it ends

- **Its time is up.** If that was while OpenVP was off, it isn't switched on again.
- **End it now**, or **Another end…** for more or less time.
- **The device is back**, if chosen. For a TCP device that was replaced, OpenVP tries to connect to the real address every 10 seconds and hangs up without sending anything. It must have failed first, and then work three times in a row. That shows that the device accepts connections, not that everything about it works. For a COM port, and when nothing answers in its place, OpenVP listens for the device itself.

It doesn't end by itself while the slot is locked or a check runs: it waits, and says so.

A held signal gets back the last value the program gave it. If the program meanwhile set it to exactly the held value, OpenVP can't see that.

## Limits

- Devices on UDP, and programs' encrypted connections (`SecureTCPClient`), can't be replaced.
- A program that never connects again by itself has to be restarted, when it starts and when it ends.
- A held signal is put back just *after* the program changes it, so logic behind it can see the other value for a moment. If the program changes it more than 20 times in 10 seconds it isn't held any more, and the page says so.
- On a COM port with a real serial connection, the device still gets what the program sends.

## Permissions, REST and MCP

| Endpoint | Needs | |
|---|---|---|
| `GET /api/slots/{n}/run-without` | View | `modes`, and `active`: what is on, with `text`, `until`, `notes` and `problems` |
| `POST /api/slots/{n}/run-without` | Simulator | Prepares a mode: `device`, `name`, `kind` (`com`, `tcp`), `target`, `simulator` (an id, or `profile:projector`), `spare`, `holds` (`[{"signal","value"}]`), `hiddenSources`, `guidance`, `hours`, `maxHours`, `endWhenBack` |
| `PUT`, `DELETE /api/slots/{n}/run-without/{id}` | Simulator | Changes one (what is left out stays) or deletes it. What is on goes on as it was |
| `POST /api/slots/{n}/run-without/{id}/start` | Operate, slot not locked | `hours`, `why`, `evenIfAnswering`. 409 with a `reason` when it can't be, 423 when locked |
| `POST /api/slots/{n}/workarounds` | Simulator, slot not locked | A one-off: the fields of a mode, with `hours`, `why` and `evenIfAnswering` |
| `POST /api/slots/{n}/workarounds/{id}/end` | Operate, slot not locked | |
| `POST /api/slots/{n}/workarounds/{id}/extend` | Operate (Simulator for a one-off), slot not locked | `hours` from now |

To use another display, microphone or source instead, see [route around it](route-around.md).

Over MCP, `run_without` with `action` `list` (View), `start`, `extend` or `end` (Operate), or `fix` for a one-off (Simulator). All but `list` need the "Allow AI testing (MCP)" rule. An assistant can't prepare or approve a mode there. None of this is on the internet tunnel.

## The engine

`WorkaroundService` (`src/OpenVP.Core/Workarounds`) takes any `WorkaroundPlan`: a device, a title, a reason, an end, and up to 12 actions (`standIn`, `redirect`, `hold`). Run without it makes one from a mode, with `Source` `run-without`. What is on is in `data/workarounds/active.json`. Stand-ins and redirects lie over the slot's own in memory (`DeviceDiversions`) and are never written into its files.
