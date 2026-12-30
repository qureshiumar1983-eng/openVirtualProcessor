# Device watch

Alerts when a display, DSP or other device stops answering your program. You give a slot's COM port or a network address a plain name ("Boardroom display"), and OpenVP listens to what the program and the device already say to each other. **It never sends anything itself**, so it can't disturb a room.

Open **Tools → Devices → Watched devices**. The lower list shows the ports and addresses the program uses that aren't watched; **Watch** adds one with a click.

## States

| State | Meaning |
|---|---|
| **Healthy** (the page says *Answering*) | The device answered the program in time, and recently. |
| **No data** | Nobody has talked to it, or not for a while, so nobody knows. This is not a fault, and it isn't healthy either. |
| **Not answering** | It missed several sends in a row, or its connection has been down too long. This raises the alert. |
| **Stopped** | The program isn't running. |
| **Off** | The watch is turned off. |

## Settings

| Setting | Default | |
|---|---|---|
| Kind and target | | `com` with a port (`COM-01`, or the whole path `IP-ID-11/Slot-08/COM-01` if several ports share that name); `tcp` or `udp` with `host:port`, spelled the way the program spells it. |
| Time to answer | 3 s | 100 ms to 10 min. |
| Sends without an answer | 3 in a row | One answer in time starts the count again. |
| Time without a connection | 60 s | TCP only: refused, unreachable or hung up on by the device. 0 leaves the connection out of it. Use 0 for a device that hangs up when idle. |
| Count when the program hangs up | off | Many programs disconnect on purpose. |
| No data after | 60 min | How long an answer counts as recent. |
| Severity | Warning | Info, Warning or Critical. |

Up to 50 watches per slot, saved in `devices/watches.json` in the slot's folder. Snapshots, exports and Git sync include them.

The page also lists the COM ports and addresses the program uses that aren't watched yet, those that have answered first. Be careful with a device that never replies to anything: a watch would always call it "not answering".

## Alerts

The kind is `device.silent`, "A watched device stopped answering". Rules, quiet hours, repeats and muting work as for every other alert. It clears when the device answers or connects again, the program stops, or the watch goes. The message has the last send, the last reply and the usual reply time, but never what was sent.

## Reply times

OpenVP keeps the last 200 reply times per watch, with their median and worst. They are in memory only and start again with OpenVP.

## REST and MCP

Reading needs View, changing needs the Simulator permission (as for redirects), on a slot the account may use.

| Method | Path under `/api/slots/{n}` | |
|---|---|---|
| GET | `/watched-devices` | `watches` (settings in `watch`, then `state`, `stateText`, `detail`, `lastSent`, `lastReply`, `replyTimes`, `connection`, `answeredBy`, counts) and `loadError` |
| GET | `/watched-devices/suggestions` | Ports and addresses the program uses that aren't watched |
| GET | `/watched-devices/{id}/reply-times?afterSeq=0` | Kept reply times newer than a number: `seq`, `time`, `ms` |
| POST | `/watched-devices` | Add: `{"kind":"tcp","target":"192.168.1.50:23","name":"Boardroom display"}`, plus `replyWithinMs`, `misses`, `closedForSeconds`, `closedByProgramCounts`, `noDataAfterMinutes`, `severity`, `enabled` |
| PUT · DELETE | `/watched-devices/{id}` | Change (what you leave out stays) · remove |

An AI assistant has `list_watched_devices`, `watch_device` (adds a watch, or changes one with `id`) and `unwatch_device`. The last two refuse a locked slot, and a slot not marked for AI testing where that is required.

## How it counts

- A reply time runs from the first unanswered send to the first thing that comes back. OpenVP doesn't understand the device's protocol, so a message the device sends by itself just after a send looks like an answer.
- Pieces sent within 50 ms of each other, with nothing coming back in between, are one send.
- An answer after its time counts as late: it doesn't clear the count and isn't in the reply times.
- Text typed in the terminal, or put in by a test or an AI assistant, isn't an answer. A **simulator's** is, so a simulated device can be healthy while the real one is off; the watch says what is answering.
- Waits use real time, also when a test speeds up the slot's clock.

## What it can't see

- Devices reached over HTTP, SSH or plain .NET sockets, devices that connect to the program's own TCP server, and IR.
- With UDP, which device a datagram came from, or a send to another address than the one the socket was opened for: everything counts for the address it was opened with.
- Whether the program is at fault. A program that is stuck and doesn't read its socket makes its devices look silent too.
