# Service desk

**Monitor → Service desk** (`/desk.html`) is one queue of what needs somebody:

| Kind | Comes from |
|---|---|
| reported | open [reports](problem-reports.md) |
| ticket | open [tickets](tickets.md) of rooms that keep failing |
| room check failed | a red room without a ticket, also one whose program has stopped |
| device fault | faults a device [reports](error-codes.md) that aren't over |
| not answering | [watched devices](device-watch.md) |

Each item has what is known about it, links to the evidence, the [playbook](playbooks.md) that fits best, and [what fixed it before](fix-memory.md) as counts. A room with a ticket is listed once, as the ticket. It is a view: nothing is copied. The desk itself only keeps who looks after what, and notes on what has none of its own (`data/desk/desk.json`, readable only by OpenVP's account; not in exports, backups or Git). Notes on a report are the report's notes.

An empty queue doesn't prove that every room works: OpenVP only knows what people report, what checks find and what devices say.

## The order

Rooms that fail and critical faults; then reports and silent devices; then warnings of devices; last what is only information, such as a report of a [known issue](known-issues.md). Within that, what has waited longest comes first. What was called fixed and waits for its proof is at the end.

## Talk them through it

Opens the suggested playbook with only the steps for someone in the room, to read aloud to a person who is standing there. You choose what they answer. It is an ordinary playbook session as *user*: what may be pressed, and the rule that a locked room refuses it, are the same. **Work on it yourself** opens the playbooks with the steps for your own account.

## Closing

**Close it** or **It's fixed** asks for the cause and the fix and remembers both.

- A report is closed.
- A ticket, a red room, a fault and a silent device aren't closed by hand. They are marked *called fixed, waiting for the proof*, and leave the queue when the room's check passes, the device doesn't report the fault any more, or it answers. If a check fails again, the device reports it again, or it is still silent (or the program still stopped) after 5 minutes, the item is open again with a note, and the fix is remembered as one that didn't help. This is looked at whenever somebody opens the queue.
- With **It worked** unticked, the try is remembered and noted, and nothing is closed.

What is gone for an hour is forgotten with its notes; if it comes back sooner, it is the same item.

## All sites

The [hub's](hub.md) page has a **Service desk** with the queues of every site that is online. The hub keeps no copy: it asks each site, and says which ones it couldn't ask. You can talk somebody through a playbook from there too. An assistant on the hub gets the same with `get_fleet_desk`.

Reading works with any access. For assigning, notes and closing from the hub, a site has to give the hub **Technician** access. The slot needn't be marked **Allow AI testing (MCP)**, because nothing in the room changes. Otherwise the site refuses, and the hub shows what it said. A site with an older OpenVP still needs **Programmer** and the mark.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/desk` | the queue of the rooms you may see, and how many are open, unassigned and waiting | View |
| GET `/api/slots/{n}/desk/{id}` | one item | View |
| POST `/api/slots/{n}/desk/{id}/assign` | `{"to": "Kim"}`; an empty name takes it back | AlertAck |
| POST `/api/slots/{n}/desk/{id}/note` | `{"text": "..."}`, up to 1000 characters | AlertAck |
| POST `/api/slots/{n}/desk/{id}/close` | `{"cause": "cable", "fix": "cable", "text": "...", "worked": true}`, all optional; the words are in [fix memory](fix-memory.md) | AlertAck |

Over MCP, `service_desk` lists, assigns, notes and closes. None of this touches a room, so it works in a locked slot.
