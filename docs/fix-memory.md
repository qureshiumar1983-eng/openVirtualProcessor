# Fix memory

OpenVP remembers what went wrong and what fixed it, and says so the next time: "Seen 14 times on this model (VX-4100): 12 fixed by a power cycle, 2 not fixed."

These are counts, nothing more. OpenVP estimates nothing and shows no percentage or confidence; with few incidents, the small number is there to see.

In the console: **Monitor → Fix a problem → Fixed before**, and above the playbooks that fit a fault (for a Technician or higher).

## Where it comes from

| Source | What is remembered |
|---|---|
| A [playbook](playbooks.md) gone through to one of its own ends | fixed or not, and what was done last: a power cycle, a restart, a new connection, a control of the room, or else the playbook's steps. One that was stopped, left alone or handed over half-way isn't counted, nor one in which nothing was tried |
| A [report](problem-reports.md) that is closed | the cause and the fix you choose when you close it. Without them it counts as seen, with "closed without a word about the fix". A report without a symptom is only remembered when you say more |
| A [ticket](tickets.md) resolved by a passing check | that it was seen. What fixed it is only known if somebody writes it down |
| Somebody writes it down | what they say |

Causes and fixes are chosen from a fixed list, so that the same thing counts as the same everywhere. Up to 300 characters in your own words can go with them. The device's kind, maker and model come from the [room model](room-model.md).

## How it counts

- It counts **incidents**, not entries. Reports, tickets and playbook runs about the same symptom in the same room that overlap in time are one, and so are playbook runs within 2 hours of each other. Each of them may be a try; the last one that worked is what fixed it.
- *Seen* is always *fixed* + *not fixed* + *closed without a word*.
- Fixes that were tried without success are listed on their own.
- It says how alike the incidents are: on the same model; if there are none, on the same kind of device; if there are none, with the same symptom on any device. Capitals, spaces and dashes in a model don't matter.
- A report that is opened again turns its fix into one that didn't help.

Someone who may only use some slots gets counts of those slots.

## The order of playbooks

A playbook that fixed the same trouble before moves up: two points for each time it helped more often than not, 9 at most. The least that any other reason counts is 10, so a good record never outweighs one more thing that fits here. A playbook with an action of a higher risk is never lifted over a safer one that fits at least as well, and a record never brings in a playbook that doesn't fit. The reason is shown with its numbers. Other sites' counts don't change the order.

## Other sites

With an [OpenVP Hub](hub.md), sites can share their counts. It is **off** until an Admin switches it on, on the **Hub** page of that site; only sites that share get the others' counts. They are shown apart from your own, with how many of the other sites they are from ("At 2 of the 12 other sites"; "at least" when it can't be told). No site counts for more than 50 incidents of one model with one trouble, or 200 of one trouble, so one site can't speak for all.

| Switch | What the hub and the other sites get |
|---|---|
| Share the counts | per symptom, kind of alert, kind of device, maker and model: how often seen and what fixed it |
| Also what people wrote | the last 100 texts about a fix. Addresses, keys and the names of your rooms are taken out, but no program can recognise everything |
| The other sites see that those words are from this site | the site's name with those texts |

Never sent: slots, rooms, people, times, reports, playbooks of your own. A maker or model that holds an address or the name of the site or a room is left out. Only the slots you share with the hub count. **What is sent now** on that page shows it word for word. When you switch it off, the hub forgets it as soon as the site is connected.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/fixes?symptom=&kind=&maker=&model=&slot=&device=&max=` | `before` with `here` and `elsewhere` (counts and a sentence), and the `entries` | View |
| GET `/api/fixes/choices` | causes, fixes and symptoms to choose from | View |
| POST `/api/slots/{n}/fixes` | `symptom`, `deviceId` or `deviceKind`, `maker`, `model`, `cause`, `fix`, `words`, `worked`; with `report` or `ticket` it belongs to that, and `"close": true` closes the report | AlertAck |
| DELETE `/api/slots/{n}/fixes/{id}` | takes one back | AlertAck |
| GET, PUT `/api/fixes/sharing` | `on`, `words`, `name` | Admin, all slots |

`POST /api/slots/{n}/playbooks/match` has the same `before`. Over MCP, `fix_memory` finds and adds; an assistant can't change what is shared.

The last 3000 entries are kept in `data/history/fix-memory/cases.json`, only in an export that includes history, and never in Git. The sharing switches are in `data/fix-sharing.json` and in no export.
