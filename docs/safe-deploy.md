# Staged deploy

Puts one program in several rooms on other OpenVP servers, one room after the other, and tests each room before the next. (A plain [push](../README.md) loads every target at once and tests nothing.)

Open **Push ↗** in the console, then **Staged deploy**. The targets are the push targets on that page.

## What happens in each room

1. **Wait** for the quiet time, until nobody used the room for some minutes (15 unless you change it), and until no one has the slot locked.
2. **Snapshot** of the slot on the target: program, NVRAM and User files.
3. **Load** the new program and start it.
4. **Wait until it runs**, and keeps running for a few seconds.
5. **Run the room's [room checks](room-checks.md)**: all that are switched on in that slot. Their presses are real.

| The room | Then |
|---|---|
| All checks green | On to the next room |
| A check is red, or the program doesn't run or stops | The snapshot is put back, right away, also after the quiet time ends. The deploy stops; rooms still queued aren't touched. Rooms that passed keep the new program |
| Amber: a check couldn't be done, or there is none | The deploy pauses until a person chooses **Test it again**, **Keep the new program and go on**, or **Go back and stop** |

A slot that was empty is emptied again. A program that was stopped before comes back stopped. If the way back fails too, the room says so: someone has to look at it.

If the slot already runs exactly this version, nothing is loaded and only its checks are run.

## Before it starts

**Check the rooms** looks at every room and changes nothing. A problem (no answer, a key that may not load programs, no such slot) prevents the start. Notes are for you to read: no room check, a locked slot, a check that presses things without a live block.

The **quiet time** is in the time zone of the server that deploys. It says when a room may be *begun*; a room that has begun is finished. Put the easiest room first, and tick **Pause after the first room** to look at it yourself before the rest.

## Pause, cancel, restart

- **Pause** and **Cancel** finish the room being worked on first, so none is left half done. Cancelling doesn't take the new program out of rooms that have it.
- When the server that deploys restarts, the deploy goes on. Each step is saved before it is taken, and the target is asked which version it has before anything is sent, so a program that got there isn't loaded again.
- A deploy runs for whoever started it. When that account or token is gone, switched off or no longer an Admin, the deploy pauses before the next room and raises an info alert; the room being worked on is finished. Whoever resumes it takes it over.
- If a target stops answering for 5 minutes, the deploy pauses. After a load, nobody can tell how that room is, so you decide.
- If someone loads another program into the slot meanwhile, the deploy leaves it alone and asks.
- A deploy that waited for 7 days asks before it goes on.

At most 10 deploys can be unfinished, a slot can be in only one of them, and the last 20 finished ones are kept. They are in `data/deploys/`, with the program's files until the deploy is over; they aren't part of exports, backups or Git.

## Permissions

Here, a deploy needs **Admin** for every slot, like a push, because it uses the targets' saved keys. On the target it can do what the target's saved key may do there; a **programmer** token as that key is enough.

A target's slot lock is respected even if the saved key is an Admin's.

## From an AI assistant (MCP)

| Tool | |
|---|---|
| `get_deploys` | The targets and the deploys, with every room |
| `deploy_program` | `plan`, `start`, `pause`, `resume`, `cancel` |

A room that needs a person can only be decided in the console. Where MCP may only change slots marked **Allow AI testing (MCP)**, here, on the target, or because the assistant comes through the hub, the slots on the targets must be marked too.

## REST

| | |
|---|---|
| `GET /api/deploys`, `GET /api/deploys/{id}` | Targets and deploys; one deploy |
| `POST /api/deploys/plan` | Look at the rooms, change nothing |
| `POST /api/deploys` | Start. `409` with the plan when a room has a problem |
| `POST /api/deploys/{id}/pause`, `/cancel` | |
| `POST /api/deploys/{id}/resume` | `{"decision":"keep"}`, `recheck` or `back` when a room needs a person |

```json
{ "slot": 1, "version": "loaded", "rooms": [ { "targetId": "1a2b3c4d", "slot": 1 } ],
  "quietFrom": "22:00", "quietTo": "05:00", "idleMinutes": 15, "pauseAfterFirst": true }
```

## Limits

- The target needs an OpenVP with versions, snapshots and room checks in its REST API.
- A pause at night raises no alert yet; it is in the Activity feed and on the page. A red check does raise the target's own `check.failed` alert.
- Green says only what the room's checks test.
