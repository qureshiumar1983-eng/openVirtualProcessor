# AV or IT? (network check)

A device doesn't answer. Is it off or broken, or is it the network? The network check looks from OpenVP's computer, compares the device with the room's other devices, and gives a careful verdict with what it goes by, and a text to send to IT.

In the console: **Is it the network?** on a watched device or a swapped one (**Tools → Devices**), and on a silent device under **Monitor → Fix a problem**.

## What it does

Only when a person asks, and in at most 12 seconds:

- looks up the device's name, when the program uses a name
- sends one ping, where this computer may
- opens a TCP connection to the port the program uses and hangs up without sending anything. Not when the program has a connection open: many devices allow only one
- reads this computer's own addresses, gateway and ARP table. The gateway itself isn't contacted
- compares it with up to five or so other devices of the slot in the same /24: what the program or a panel connection says about them, else one ping each

A UDP port can't be tested without sending the device something, so for UDP there is only ping and the comparison.

**It is no scanner.** It goes only to addresses the slot's program uses, its [watched devices](device-watch.md), devices a person confirmed in the [room model](room-model.md), and where a [swap](device-swap.md) sent one of them; one port, the program's. Broadcast addresses and OpenVP's own computer are refused. At most 6 checks a minute in a slot and 20 in all, and the same device within 15 seconds gives the last result.

## The verdict

| | When |
|---|---|
| **Probably the network** | OpenVP's computer has no network; the name service gives no answer; there is no route; or this device and at least two others in the same part of the network can't be reached |
| **Probably the device** | The port accepts connections but the device doesn't answer the program; the connection is refused; it answers ping in the same network, but not on its port; or only this device can't be reached and others next to it can |
| **Can't tell** | Everything else: an unknown name; a device behind a router that answers ping but not on its port (it may be stuck, or a firewall blocks it); some neighbours reachable and some not; nothing to compare with |
| **Nothing wrong with the network** | The device can be reached and no watch says it is silent |

Another device counts as unreachable only when the program can't reach it either: many never answer ping. These are fixed rules, and one computer sees only its own side:

- A pulled cable or a dead switch port of just this device looks like a device that is off.
- A room without power looks like a network fault. The advice says to look at that first.
- "Refused" can also come from a firewall, or from another device that got the address.

## Where it is used

The [troubleshooter](troubleshooter.md) and the [next step](next-step.md) on the room pages add a result to their evidence and take over its advice for 15 minutes. They never start a check. Results are kept in memory only. Each check is in the activity feed.

## REST and MCP

| | Needs | |
|---|---|---|
| `GET /api/slots/{n}/network-check` | View | `targets` that can be checked, and the last `results` |
| `POST /api/slots/{n}/network-check` | IpTable, slot not locked | `{"kind":"tcp","target":"192.168.1.50:23"}`, or `{"device":"display-1"}` (a room model id or name, or `watch-ID`). `verdict` is `likely-network`, `likely-device`, `unclear` or `fine`; `evidence`, `advice`, `textForIt`. 404 for an address the slot doesn't use, 409 while a test runs or when something stands in for the device, 429 after too many |

Over MCP it is `check_device_network`, with the same permission, the slot lock and the "Allow AI testing (MCP)" rule. None of this is on the internet tunnel.
