# Asset records

What is installed in each room: maker, model, serial number, firmware, address, MAC address, install date, end of the warranty and notes. What changed is kept, with who and when.

**Monitor → Room health → Devices on record** (`health.html#assets`).

## Where a value comes from

| | |
|---|---|
| The [room model](room-model.md) | Every device a person confirmed there is listed by itself, with its name, kind, maker, model and the network address the program calls |
| The device itself | A touch panel that is connected and answers OpenVP's identification: model, firmware, MAC address, address. These go before the room model |
| A person | Everything else, and anything you want to say differently. This goes before both |

Leave a field empty when OpenVP knows it, and it stays up to date by itself. Other devices (displays, projectors, DSPs) aren't asked for a serial number or firmware; write those down, or import them. Something that isn't in the room model, such as a power supply, is added by hand. A browser or an app that uses a panel's IP ID isn't taken for the panel.

**Don't write down passwords.** There is no field for one, a CSV column with another name isn't read, and text that looks like `password: …` is refused. OpenVP can't recognise every password.

## What stands out

- **The warranty** ends within 60 days, or has ended. A `warranty.ending` alert goes out from 08:00, 60 and 14 days before and when it has ended.
- **The record isn't what the device says**, or two devices in a room have the same serial number.
- **"The firmware changed the day before the faults began."** Also for a new model, serial number, MAC address or address. It is there when a fault began within 7 days after the change, none was seen in the 14 days before, OpenVP watched the room in that time, and it saw the fault begin. It says what came after what: timing, not proof. A change a panel reports happened between the last time it gave the old value and the first time it gave the new one, and both are shown. A change that a person writes down counts from the moment it was written, unless they say on which day it was made.

The faults come from [history and wear](history-and-wear.md), so they need confirmed feedback or a device watch.

## CSV

The download has the columns `slot, room, id, name, kind, maker, model, serial, firmware, address, mac, installed, warranty_ends, notes`. An import needs a first line with at least one of them, and reads commas, semicolons or tabs. A line belongs to the device with its `id`, else its serial number, else its name; otherwise it is added. An empty cell changes nothing. Lines for another `slot` are passed over. OpenVP shows first what would change, and when one line is wrong nothing is taken over. Days look like `2026-03-31`. A spreadsheet can turn long serial numbers into rounded ones: format that column as text.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/health/assets`, `/api/health/assets/export` | every room you may see; as CSV | View |
| GET `/api/slots/{n}/assets`, `.../export` | one room, with up to 1000 changes; as CSV | View |
| POST `/api/slots/{n}/assets`, PUT `.../{id}` | the fields as text, such as `{"serial": "A1", "warrantyEnds": "2028-01-31"}`; null takes yours away; `on` is the day the device was changed | Schedule |
| DELETE `/api/slots/{n}/assets/{id}` | deletes what a person wrote; the history stays | Schedule |
| POST `/api/slots/{n}/assets/import` | `{"csv": "…", "apply": true}`; without `apply` it only says what would change | Schedule |

They work in a locked slot, because nothing in the room changes. Over MCP, `room_assets` lists, saves and deletes.

## Where it is kept

- What people wrote: `data/program01/assets/assets.json`, at most 200 devices. It goes along with every export and Git.
- What devices said and what changed, with names: `data/history/assets/slot01.json`, the last 1000 changes. Only in an export that includes history, never in Git.

The records belong to the slot and the device's id in the room model: change them when the slot gets another room.
