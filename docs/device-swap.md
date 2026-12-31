# Swap a device

A display broke and another one hangs there now, or a device got a new address. The program still looks for the old one. The swap assistant points the slot at the new device without changing the program, shows whether it answers, and can undo it.

In the console: **Tools → Devices → Swap a device** (`/devices.html?slot=1#swap`).

## How it goes

1. Choose the device. The list has what the program connects to, watched devices, the devices of the [room model](room-model.md), and touch panels.
2. Say which one is new. The list comes from the last network search, the likeliest first: the same name or model, the port the program uses, the same part of the network. OpenVP can't know which box it is, so compare the MAC address with the label, or type the address. For a panel, those connected with an IP ID the program doesn't have are listed.
3. **Show what will change**, then **Swap**.
4. The card on top says what became of it: *answering*, *no answer yet*, *can't connect*, *waiting* for the program to connect again, or *program change needed*. This is read from the program's own connection. OpenVP sends nothing to the device itself.

## What it changes

| | |
|---|---|
| Network address | A network redirect from the old address to the new one, also for other ports of the same device that the program uses. The open TCP connection is closed, so that the program connects again |
| IP ID | An IP ID remap: the new panel's number drives the program's own. A panel that waits at that number is told to connect again |
| Room model | The new maker and model, if you gave them. The device stays confirmed when a person who may confirm does the swap |
| Watched device | It stays, and starts fresh; or a new watch, if you ask for one |

The room model and the watch keep the address *the program* uses, because that is how they find the device. A redirect made by a swap isn't a stand-in: the device counts as itself, so watches, wear and room status go on with it.

**Undo** puts all of it back, including a redirect that was there before. Swaps of one device are undone newest first. When somebody changed the redirect or remap by hand since, OpenVP leaves it alone and says so. The last 60 swaps are kept in `devices/swaps.json` in the slot's folder, with who did them, and go along with snapshots, exports and Git.

## When the program has to change

OpenVP says so before the swap, or on the card after it:

- The new device is another model that doesn't understand the old one's commands. OpenVP compares the models only by name; it doesn't know their protocols.
- The device is on a COM port. Connect the new one to the same port with the same settings.
- The connection is encrypted (`SecureTCPClient`) or made by a TCP/IP or UDP/IP symbol of a SIMPL Windows program, which takes its address from the IP table. Redirects don't apply to those. SSH connections aren't listed at all.
- A SIMPL+ UDP socket looks its address up once: restart the program.

A swap is refused in a locked slot, while a room check or reset runs, and while [a workaround](run-without-it.md) stands in for the device.

## REST and MCP

| | Needs | |
|---|---|---|
| `GET /api/slots/{n}/swaps` | View | `devices`, and `swaps` with `check` and `whyNotUndo` |
| `GET /api/slots/{n}/swaps/candidates?kind=&target=` | Simulator | From the last search (`POST /api/discovery` starts one) |
| `POST /api/slots/{n}/swaps/plan` | View | `kind` (`tcp`, `udp`, `com`, `ipid`), `target`, `to`, `maker`, `model`, `watch`. Changes nothing |
| `POST /api/slots/{n}/swaps` | Simulator, slot not locked | The same body. 409 with a `reason` when it can't be, 423 when locked |
| `POST /api/slots/{n}/swaps/{id}/undo` | Simulator, slot not locked | |

The maker and model are only written with the permission to load programs, as for the room model itself. Over MCP, `plan_device_swap` lists, plans and ranks; an assistant can't do the swap there. None of this is on the internet tunnel.
