# Room how-to guide

A short guide for the people in a room: turn it on, show your laptop, change what is on the screen, the volume, make a call, and what to do when you leave. OpenVP writes it from the [room model](room-model.md), you correct it, and it can be printed and shown on the page behind the room's [QR code](room-help.md).

In the console: **Tools → Room model → How to use the room**.

## What it says

- Only what a person **confirmed** in the room model. A part OpenVP can't fill stays empty, is left out for guests, and tells you what is missing.
- With the words on the buttons of the slot's touch panel project. When no button is found, it names the choice and tells you to say where it is. A label that looks like a signal name isn't used.
- With pictures of the real panel, one for each page whose buttons are named, at most 6. They need Chrome, Edge or Chromium on the OpenVP computer, as `panel_screenshot` does; without one the guide has only text. The panel is opened as the browser panel is, and shows what it shows at that moment. A CH5 project's buttons can't be read, so it gets one picture, and a slot without a panel project gets none.
- A room model doesn't say how to dial or join a call, which cable to use or whom to phone. Add that yourself; **Good to know** is an empty part for it.

## Your changes

Change any title or text, leave a part out, take a photo instead of the picture, or have none. **Make it again** writes OpenVP's part anew and keeps all of that. If OpenVP would write something else than when you wrote yours, the part shows it.

The guide says it is **outdated** when another program is loaded, or when the room model or the panel gives other sentences than it has. Guests are told that some of it may be different when another program is loaded. A new program whose buttons did not change needs only **Make it again**.

## Who sees it

People who may see the slot. **Show it on the page behind the room's QR code** is off until [a person](room-model.md#who-is-a-person) turns it on; the access key and API tokens are refused. Anyone with the code can then read it, so look at the pictures first: a panel can show names or a meeting's title. If a program or an assistant makes or changes the guide, it is taken off that page until a person turns it on again.

## REST and MCP

| Request | Needs | |
|---|---|---|
| `GET /api/slots/{n}/guide` | View | The parts, `outdated` with the reasons, and what OpenVP would write (`auto`) |
| `GET /api/slots/{n}/guide/print` | View | One page to read or print |
| `POST /api/slots/{n}/guide` | LoadProgram, slot lock | Makes it, or makes it again. Takes a few seconds for each picture |
| `PUT /api/slots/{n}/guide` | LoadProgram, slot lock | `{"revision": 3, "parts": [{"id": "call", "text": "…"}]}`; also `title`, `photo` (`""`: none) and `hidden`. null brings back OpenVP's own |
| `PUT /api/slots/{n}/guide/shown` | Share, a person | `{"shown": true}` |
| `DELETE /api/slots/{n}/guide` | LoadProgram, slot lock | Deletes it with the pictures OpenVP took |

`room_guide` reads, makes and edits it over MCP. It can't put it on the QR page.

It is kept in `guide/guide.json` in the slot's folder: in exports, backups and Git, not in snapshots, so rolling back a program doesn't lose your texts. One that came from another installation isn't on the help page until somebody here shows it ([confirmations](confirmations.md)). The pictures are the slot's [photos](photos.md).
