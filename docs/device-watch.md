# Device watch

Alerts when a display, DSP or other device stops answering your program. You give a slot's COM port or a network address a plain name ("Boardroom display"), and OpenVP listens to what the program and the device already say to each other. **It never sends anything itself**, so it can't disturb a room.

The engine is in place and the alerts run, but the console page and the MCP tools aren't wired yet: there is no screen for it so far.

## States

| State | Meaning |
|---|---|
| **Healthy** | The device answered the program in time, and recently. |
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

OpenVP can also list the COM ports and addresses the program uses that aren't watched yet, those that have answered first. Be careful with a device that never replies to anything: a watch would always call it "not answering".

## Alerts

The kind is `device.silent`, "A watched device stopped answering". Rules, quiet hours, repeats and muting work as for every other alert. It clears when the device answers or connects again, the program stops, or the watch goes. The message has the last send, the last reply and the usual reply time, but never what was sent.

## Reply times

OpenVP keeps the last 200 reply times per watch, with their median and worst. They are in memory only and start again with OpenVP.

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
