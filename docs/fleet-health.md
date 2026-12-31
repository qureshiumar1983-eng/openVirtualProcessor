# Fleet health board

Every room at every site on one page of the [hub](hub.md), worst first: what is wrong, when it was last checked, which program and OpenVP it runs. Open the hub and sign in; **Room health** is at the top. An AI assistant has the same board as `get_fleet_health`.

The board shows what each site last reported. Looking at it tests nothing and sends nothing to a room.

## Status

| | Means |
|---|---|
| **Needs attention** (red) | A [room check](room-checks.md) failed, the program stopped with an error, or a device isn't answering. |
| **Unknown** | The site is offline or doesn't report. Its rooms stay on the board with when the site was last seen and what they were before that. |
| **Not tested** (amber) | No room check, none lately, or the program isn't running. |
| **Good** (green) | Every room check passed recently, and no device is known to be silent. |

A site's own Room health page only goes by the checks, so a room can be green there and red here because of a silent device or a crash.

Within a status, rooms with more silent devices come first, then those with another program version, an older OpenVP, and the longest since a check. The search looks for every word in the site, room, program, reason, version and silent devices.

## Program and OpenVP versions

A program's version is a fingerprint of its file. Rooms whose program has the same name but not the same file are marked **Program differs**: the ones that differ from what most rooms run, or all of them when no version is the most common. Two unrelated programs with the same name are marked too. Rooms at unknown sites are left out.

**Sites with an older OpenVP** are those behind the newest one on the board.

## Devices

Devices come from a slot's [watched devices](device-watch.md) and the confirmed devices of its [room model](room-model.md). When both have the same port or address they are one device, with the maker and model from the room model. A device answered by a simulator, or that nobody has talked to, is unknown. So is a touch panel that is offline, because nobody may have it open.

**Device models failing most** needs the model filled in in the room model. It lists models with a device that isn't answering now, or that stopped answering in the last 30 days. That count is from each site's alert history, which keeps the last 500 alerts, so it can be low at a busy site.

## What isn't set up

Under the board: what rooms and sites lack, from each site's [setup audit](setup-audit.md), the most important first. **Setup incomplete** shows only those rooms.

## What a site sends

Over the link it already has, a message of type `health`: right after connecting, within 20 seconds of a change, and at least every 5 minutes.

```json
{ "v": 1, "rooms": [ { "slot": 1, "name": "Boardroom 6A", "program": "Boardroom", "programId": "1a2b3c4d5e6f", "state": "Running", "status": "red",
  "reason": "“Morning”: 1 of 4 tests failed: “Display turns on”.", "lastChecked": "2026-03-04T03:30:12+00:00",
  "devices": [ { "name": "Main display", "state": "notAnswering", "kind": "display", "maker": "Acme", "model": "X1", "since": "2026-03-04T02:10:00+00:00", "failures": 3 } ],
  "lacks": [ "nightly-check" ] } ], "lacks": [ "backups" ] }
```

- Only the slots the site shares with the hub. No addresses, ports, logs, signal values, steps or file paths. A reason or a test's name that mentions one of the program's signals is replaced by plain words. The other names are sent as people at the site wrote them.
- At most 100 rooms, 100 devices in a room and 500 at a site; long texts are cut.
- **Older versions.** An older hub ignores the message. An older site doesn't send it, so its rooms show as unknown, with their programs. `v` only goes up when an older hub would misread the message; the board then says to update the hub.
- A connected site that hasn't reported for 15 minutes is unknown.

The hub keeps the last report of each site in `hub-data/fleet/`, and deletes it with the site.

## Who sees it

The hub page is for the hub's admin and shows every site. With `get_fleet_health` a person gets only the sites they may use, and the counts, version comparison and models are worked out from those alone.

`GET /admin/api/fleet` (admin key) and the tool take `search`, `status` (`red`, `unknown`, `amber`, `green`), `only` (`drift`, `devices`, `oldversion`, `setup`) and `limit` (up to 500). The answer has `summary`, `matching`, `rows`, `models`, `setup` and `setupUnknown`.
