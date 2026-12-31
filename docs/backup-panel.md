# A phone as the touch panel

When a room's touch panel goes offline, people can open the same panel in the browser of a phone, through a [share link](../README.md) that OpenVP makes on the spot and takes back by itself.

## Allowing it

**Monitor → Report a problem → QR code for the room → A phone as the touch panel**: tick the panel and choose for how long at a time (5 to 240 minutes, 60 to begin with). Nothing is allowed by itself. It takes [a person](room-model.md#who-is-a-person) with the Programmer role or higher; the access key, API tokens and assistants are refused. Taking back the room's QR code ends every phone link that was given out with it, also when somebody who is signed in opened the panel first; they can open it again.

The panel needs its **CH5 project** loaded in OpenVP (**HTML web xpanel** in the console), because that is what a share link can show. A smart-graphics project, or no project, can't be offered: OpenVP's test panel with numbered buttons isn't the same panel.

## Using it

After the panel has been gone for 30 seconds (`OpenVP:BackupPanelAfterSeconds`), it is offered in two places:

- the page behind the [room's QR code](room-help.md), to anyone with the code;
- [Room status](room-status.md), to accounts that may use panels (Technician or higher).

Several phones share one link. It ends

- when the panel itself has been connected again for 5 seconds,
- when the time is up; while the panel is still gone, it can be opened again,
- when somebody presses **End it**, revokes it under **Shared panels**, changes what is allowed, or makes a new QR code (for what the old one opened),
- when another program is loaded, or OpenVP stops.

A button that is held down on the phone at that moment is let go.

## Limits

- The link opens one panel of one room and nothing else. It is kept in memory only, and lists show it without its address.
- **Only your own network**, unless a person ticks **Also from outside this network** for the panel. From outside, the room's QR page must be open to the internet too.
- A locked slot can't be opened this way, except by whoever locked it or an Admin, signed in. What was open already goes on, like other shared panels.
- 10 tries in 10 minutes per QR code.
- While a phone stands in, the program sees that panel as connected, as with any shared panel.
- What is allowed belongs to the slot and the IP ID. If you load another room's program into the slot, look at it again. It is kept in `data/security/backup-panels.json`, and is in no export and not in Git.

Allowing, opening and ending are in the activity feed.

## REST and MCP

| Request | Needs | |
|---|---|---|
| `GET /api/slots/{n}/backup-panels` | View | The room's panels, what is allowed and what is open |
| `PUT /api/slots/{n}/backup-panels/{ipid}` | LoadProgram, a person | `{"allowed": true, "minutes": 60, "internet": false}`, each optional |
| `POST /api/slots/{n}/backup-panels/{ipid}/open` | Signal, a person | The link's `path` and `until`, while the panel is offline |
| `DELETE /api/slots/{n}/backup-panels/{ipid}/open` | Signal | Ends it |

`GET /api/status/rooms`, and over MCP `get_room_health` with `plain: true`, list the panels on offer as `backupPanels`. An assistant can't open one.
