# Route around it

The projector is broken, but the room has a side display. When a device in use doesn't answer, OpenVP offers what the room can use instead: another display, microphone or source. It shows what will be switched, and does it when a person agrees. The same person, or another, can switch back.

It works with what is confirmed in the [room model](room-model.md), and the program isn't changed. To put a simulator or a spare unit in a device's place, see [run without it](run-without-it.md).

## Prepare it

In the console: **Tools → Devices → Run without it → Use something else instead** (`/devices.html?slot=1#without`).

An alternative is for one device. It has:

| | |
|---|---|
| **What is used instead** | Its name, and which device of the room model it is, if any. When that one isn't answering either, it isn't offered |
| **What to switch** | One to four things, in order: turn on or off, select a source or input, mute, unmute, a volume, up or down |
| **Sources that need the broken device** | Then it is only offered while one of them is selected, and they aren't offered while the alternative is used |
| **What people should know** | A sentence, may be empty |
| **Hours** | How long the room is marked as running like this (8, at most 336) |

**Suggestions** come from confirmed devices of the same kind: a display or projector for another, a microphone for another, and one source for another when the devices' names say which source they are. A suggestion is never offered to anybody. An integrator looks at it, completes it (the display's input, say) and saves it. Saving confirms it, and that takes a signed-in person who may load programs, not a token, the access key or an assistant.

They are in `devices/alternatives.json` in the slot's folder and go along with snapshots, exports and Git. One that came from another installation isn't offered until somebody here confirms it ([confirmations](confirmations.md)). When the room model changes so that one can't be done any more, the page says so and it isn't offered.

## When the device breaks

[Fix a problem](troubleshooter.md) offers it as its fix when all of this is true:

- the first cause it finds is that this device isn't answering
- the device is in use: the room isn't known to be off, and one of the alternative's sources is selected if it has any
- the other device isn't known to be down, and the room can do every step now

The first alternative in the list that fits is offered. OpenVP says so when it can't tell whether the other device works. With several displays and none named, it asks first which one it is about.

The agreement is for exactly the steps shown. If the room, its program or the alternative changed meanwhile, nothing is done and you look again. The steps run one after the other through the playbooks' executor, with up to 30 seconds for the room to show each and 45 for all.

Meanwhile the room is marked as running with a [workaround](workarounds.md): a banner, an alert, reminders before the end, and room checks that are amber at best.

## Switching back

**Fix a problem** shows **Switch back…** with what will be put back, last thing first, and asks. OpenVP never switches back by itself:

- when the device is back, the card says so
- when the time is up, or somebody ends the mark, only the mark goes away. Switching back stays possible for a day after the time that was set

Only what OpenVP itself switched is put back, to what the room said just before. What somebody changed since, or what wasn't known before, stays as it is, and the card says so. It survives a restart of OpenVP (`data/workarounds/routes.json`).

If a step fails halfway, OpenVP stops there and says which part was done; **Switch back…** undoes that part.

## Permissions, REST and MCP

| Endpoint | Needs | |
|---|---|---|
| `GET /api/slots/{n}/alternatives` | View | `alternatives` (with `problem`), `suggestions`, `switchBack`, and what the dialog needs |
| `POST /api/slots/{n}/alternatives` | LoadProgram, a person, slot not locked | `device`, `name`, `uses`, `steps` (`[{"action":"select","target":"side","value":"HDMI 1"}]`, target `room` or a device's id), `whileSources`, `guidance`, `hours` |
| `PUT /api/slots/{n}/alternatives/{id}` | The same | Replaces it |
| `DELETE /api/slots/{n}/alternatives/{id}` | LoadProgram, slot not locked | |
| `POST /api/slots/{n}/troubleshoot/fix` | Signal, slot not locked | Switches to it, as for any other fix; `fix.steps` and `fix.note` say what it does |
| `POST /api/slots/{n}/alternatives/switch-back/{id}` | Signal, slot not locked | `plan` from `switchBack`. 409 when the room changed since |

Over MCP: `troubleshoot_room` and `apply_room_fix` for the offer, and `run_without` with `action` `switch-back` to go back. Both need the "Allow AI testing (MCP)" rule. Whether the person really agreed OpenVP can't check; the tools tell the assistant to ask first. An assistant can't confirm an alternative.

## Limits

- It knows that a device is down only from the room model's online feedback or a [watched device](device-watch.md).
- *Worked* means that the room says it switched. Whether there is a picture or sound only people in the room know.
- The help page behind the room's QR code doesn't offer it.
- Not tried in real rooms yet, only with test programs.
