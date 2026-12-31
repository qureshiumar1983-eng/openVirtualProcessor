# Live help

Somebody in a room lets support see and use that room's touch panels for a while. The room gives the consent, support needs its code, and it ends by itself.

## How it goes

1. Once per room, a person turns it on: **Monitor → Report a problem → QR code for the room → People in the room may let support in for a while** (Share permission, and [a person](room-model.md#who-is-a-person): the access key and API tokens are refused).
2. In the room, somebody opens the page behind the [QR code](room-help.md), chooses 15, 30 or 60 minutes (30 to begin with) under **Let support in**, and presses **Allow it and show the code**. The phone shows a 6-digit code.
3. Support, signed in to OpenVP, sees the request on **Monitor → Report a problem → Live help** and on **Room status**, and types the code that the room reads out. The code is good for 10 minutes, once. After 5 wrong tries the room has to ask again.
4. Support gets a link to each touch panel of that room: its CH5 project if one is loaded, else OpenVP's test panel. They see the program's feedback and can press what somebody at the panel can press. Which page the real panel is on isn't shown.

While it is on, the room's QR page has a red banner with **End it now**, and Room status says who is in. The touch panel on the wall itself shows nothing.

## When it ends

- when the time is up;
- at once when somebody in the room presses **End it now**, on any phone with the page open;
- when support, or somebody with the Share permission, ends it or revokes the links under **Shared panels**;
- when it is turned off for the room, the room gets a new QR code, another program is loaded, the helper's account is disabled or limited to other rooms, or OpenVP stops.

Open connections are cut, and a button that support holds down at that moment is let go.

## What it doesn't do

- It gives nothing but those panels. The helper's role, slots and other rights stay as they are, and an account that may not see the room doesn't see the request and can't be let in.
- The links work only for the person who typed the code, while they are signed in, and never through Internet access. Support that isn't on the network needs its own way in, such as a VPN.
- Nobody can ask for it but the QR page: not the console, the REST API with a key, a token, an assistant or the [hub](hub.md). Through the internet the page can't ask either, because then nothing says that the person is in the room. A photo of the sticker, on the room's network, is enough to ask, though, as for everything else on that page.
- Accounts that may use panels already (Technician and higher) could always do so without asking. Live help doesn't take that away.
- A room that somebody locked lets in only who locked it, or an Admin.

The code and the links are kept in memory only. Asking, wrong codes, going in, opening a panel and the end are in the activity feed and the audit log, with the helper's name.

## REST and MCP

| Request | Needs | |
|---|---|---|
| `GET /api/live-help` | View | Rooms that ask or are being helped, only those you may see. `panels` with their links is only there for who was let in |
| `POST /api/slots/{n}/live-help` | View, a person | `{"code": "123456"}`: go in |
| `DELETE /api/slots/{n}/live-help` | who was let in, or Share | Ends it |

`GET /api/status/rooms`, and over MCP `get_room_health` with `plain: true`, say `liveHelp`: `waiting` or `active`, until when and by whom. An assistant can't be let in.
