# Room help page (QR code)

A sticker on the wall. Whoever scans it gets a page on their phone for that one room, without signing in: how the room is, what is probably wrong, help step by step, and a way to report a problem.

Make it in **Monitor → Report a problem → QR code for the room**: choose the room, **Make the QR code**, check the address, **Print**. The QR code is drawn in your browser; nothing is sent anywhere.

## What the page does

- **How the room is**: the [room status](room-status.md), and what the room is doing now as far as a person confirmed it in the [room model](room-model.md).
- **The touch panel is offline**: only then, and only for a panel somebody allowed, [the same panel on the phone](backup-panel.md).
- **What is wrong?**: the [troubleshooter](troubleshooter.md)'s likely causes, then a [playbook](playbooks.md) with the steps for users.
- **Rate this room**: [good or not good](room-ratings.md), without a name.
- **Looking after this room**: the [care tasks](care-tasks.md) you allowed here, while they are due. Ticking one off asks for a name.
- **How to use this room**: the room's [guide](room-guide.md), once a person turned it on.
- **Let support in**: [live help](live-help.md), once a person turned it on.
- **Report a problem**: a [report](problem-reports.md) like any other, marked as coming from the QR code.

It shows no signal names, network addresses, program names or people's names. OpenVP replaces what looks like an address or a signal name in its own sentences, but the names you give rooms, devices, inputs and playbook steps are shown as you wrote them, so write them for a guest.

## Who can do what

The code holds a random 192-bit token. It opens the calls of this page for one slot, and nothing else: not the console, the API or a shared panel. Being signed in in the same browser changes nothing on this page. Anyone who photographs the sticker has the code too.

- **Changing the room is off.** With **May carry out playbook steps that are approved for users**, the page can do those steps, after the person says yes. A locked slot refuses them. The troubleshooter's own fix is never offered here.
- **Only your own network.** With **Also works from outside this network**, this room's page is also served through Internet access. The free tunnel gets a new address each time it starts, so a printed code for it stops working then.
- Turning either on takes [a person](room-model.md#who-is-a-person): the access key and API tokens are refused, and there is no MCP tool for it.
- What visitors read there is only written by a person too: care tasks and known issues on the page, the guide, and the photos and playbooks the page can show. A program that changes the guide takes it off the page; the others it can't change. It can save a playbook with `"enabled": false` for a person to look at and turn on.
- **Make a new code** and **Turn it off** stop the old sticker at once, and end what it had open.

The code belongs to the slot. If you load another room's program into the slot, the sticker shows that room: make new codes when rooms move.

Over plain http, as on most local networks, others on the same network could read along, as with a shared panel.

## Limits

| | |
|---|---|
| Calls | 120 a minute per phone, 600 per code |
| Looking for a cause | 30 a minute per code |
| Starting step-by-step help | 10 in 10 minutes; at most 2 open, the oldest makes way |
| Doing something in the room | 5 in 10 minutes |
| Reports, also those of a thumbs down | 4 an hour and 10 a day, and the room's own limits |
| Ratings | 3 in 10 minutes per phone |
| Ticking off care tasks | 10 in 10 minutes |
| Unknown codes | 30 a minute per phone |
| What is sent | 16 KB |

## REST

| Request | Needs | |
|---|---|---|
| `GET /api/slots/{n}/help-page` | Share | The code's `path`, `internet`, `actions`, `liveHelp`, `address`, when it was made and last used; `link` is null while it is off |
| `POST /api/slots/{n}/help-page` | Share | Makes a code, or a new one in place of the old |
| `PUT /api/slots/{n}/help-page` | Share | `{"internet": false, "actions": false, "liveHelp": false, "address": "http://192.168.1.20:8080"}`, each optional |
| `DELETE /api/slots/{n}/help-page` | Share | Turns the page off |
| `GET /r/{token}`, `GET /r/{token}/now`, `POST /r/{token}/{section}/{action}` | the code | The page, its data and its calls |
| `GET /r/{token}/photo/{id}` | the code | A [photo](photos.md) of this room, only while the page shows it to this visitor |

The codes are kept with the other secrets (`data/integrations/secrets.json`): only in the encrypted part of an export, never in Git.

## Adding a part to the page

1. A class that implements `IRoomHelpSection` (`OpenVP.Core.RoomHelp`): its `Id`, its place (`Order`), what `Read` shows, and the `Actions` it allows with a limit for each.
2. `roomHelp.Add(new ...)` in `OpenVpServer.cs`.
3. An entry with the same id in `parts` in `wwwroot/share/room-help.html`, with a `title` and `draw(box, data, first)`.

Routes, permissions, the tunnel, the token and the limits are then taken care of. Everything `Read` and `Do` return is seen by strangers. A part that shows photos also implements `IRoomHelpPictures`: `Shows` says which ids this visitor sees now, and `/r/{token}/photo/{id}` serves only those. On the page, `photo(p)` draws one. Anything else that serves files needs a route of its own next to `/r/{token}/now`.
