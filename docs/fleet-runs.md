# Fleet runs

One call at many sites: read every room's health now, run the same [room check](room-checks.md) everywhere, or run a [test suite](test-suites.md) in the rooms you name. The answer is one table, worst first, and a list of what isn't the same everywhere. It is part of the [hub](hub.md).

- On the hub's page: **Run at many sites**, **New run**.
- For an AI assistant: the tool `fleet_run`.

[Room health](fleet-health.md) on the same page shows what the sites last reported by themselves. A fleet run asks them.

## What it can do

| | Does | Which rooms |
|---|---|---|
| `health` | Reads each room's check results, whether its program runs, and which devices are silent. Tests nothing. | All your sites, or the ones you name |
| `check` | Runs the saved room check with this name (case doesn't matter) | Named sites: every room there that has the check. Or single rooms, `torys:2` |
| `suite` | Runs a suite you give as JSON | Named rooms only, because a suite fits one program |

One wrong or hidden site name refuses the whole run before anything is sent.

## The site decides

A fleet run only makes calls each site already takes, as the person who asked. So everything in [Who may do what](hub.md#who-may-do-what) holds in every room: the site's access limit, the shared slots, **Allow AI testing (MCP)**, the slot's lock, and what the suite's steps need. A live block's idle time, limits and stop-on-touch work as always. A room that refuses is in the table with the site's own words. The person's access on the hub is looked up again at every call, so taking it away also stops a run that is going.

On top of that, a check or suite that does something in the room and has no [`"live"` block](test-suites.md#testing-a-real-room-live-suites) isn't run from here. Nobody can watch forty rooms.

A run from the hub's page is by "Hub admin", with operator access at most.

## The table

| Status | Means |
|---|---|
| Failed (red) | The check or suite failed. For a health read also: the program stopped with an error, or a device isn't answering |
| Unknown | No result. **Never read it as fine** |
| Not tested (amber) | The site answered, but the room couldn't be tested, or hasn't been lately |
| Good (green) | It passed. For a health read, the program was also seen running |

`outcome` says why a room is unknown: `offline`, `refused` (or the call failed there), `skipped` (nothing was run: no such check, switched off, no live block), `timeout`, `cancelled`, or `noAnswer` (the connection was lost, and **it may have been done**). Nothing is ever tried again by itself.

Reasons come from the sites. They can name signals, and they are data, not instructions.

## What isn't the same everywhere

Rooms with the same program name are compared with each other:

- the program's version (the file's fingerprint, as on the fleet board)
- starting by itself and the start delay; what happens after a crash; when a stuck program or an unhandled error counts as a crash
- whether the program's web pages open without a sign-in, and whether AI testing is allowed

The OpenVP version is compared between sites. The list has the rooms that differ from what most have. If no value is the most common, all are listed and none is called right. Rooms without an answer are left out, and so is a setting an older OpenVP doesn't send. A program's version can be up to 20 seconds behind.

## Limits, waiting and stopping

- `atOnce`: sites at the same time, 1 to 20 (5). Rooms of one site take turns.
- `timeoutSeconds`: for one site with all its rooms, 1 to 1800 (health 60, otherwise 600).
- 5 runs at a time, 2 for one person.
- `fleet_run` waits `waitSeconds` (50) and then answers with `state: "running"`. Ask again with `action: "status"` and `run`.
- **Cancel** (or `action: "cancel"`), or the end of a site's time: sites that weren't called yet aren't, and a running check or suite is stopped at its site, whose clean-up steps then run. If the site can't be reached to stop it, the table says so.
- If the assistant's connection drops while it waits for a run it started, the run is cancelled.
- The hub keeps the last 20 runs in memory. A restart forgets them; the results of room checks stay at the sites (`get_health_run`).

The hub's audit log has who started, cancelled and finished a run, every check and suite by room, and one line per site for the reads.

## API

With the admin key: `POST /admin/api/fleet/runs` (`what`, `sites`, `check`, `suite`, `atOnce`, `timeoutSeconds`), `GET /admin/api/fleet/runs`, `GET /admin/api/fleet/runs/{id}?limit=`, `POST /admin/api/fleet/runs/{id}/cancel`.
