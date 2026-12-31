# Self-healing

When an [alert](../README.md) is raised in a room, OpenVP can work through a [fix playbook](playbooks.md) by itself: connect to a device again, press a button again, restart the program, or [take a stuck device's power away](power-cycle.md) for a moment. It then looks whether the alert ends. If it doesn't, OpenVP stops and calls for a person.

It is off everywhere until a person switches it on, per slot and per playbook.

In the console: **Monitor → Fix a problem → By itself** (`/playbooks.html#auto`).

## Switching it on

1. Write a playbook whose steps are approved for automatic use (`"approvedFor": ["automatic"]`), with the `alertKinds` it is for. None of the built-in ones has such steps.
2. Choose the room, tick the playbook, and begin with **Only say what it would do**. Read what it says for a while.
3. Choose **Fix it**.

A playbook is allowed as it is at that moment. When it is changed, or, if it switches power, when the way the slot's devices are switched changes, it isn't used until a person allows it again. It takes [a person](room-model.md#who-is-a-person): the access key, API tokens, calls through the hub and AI assistants can't switch self-healing on or start it again; there is no MCP tool for it.

The settings aren't in the slot's folder: a snapshot, an import, Git or a copied slot never switches it on.

## An example

A device that stopped answering: connect again, then restart it by its power, then give up.

```jsonc
{
  "id": "codec-silent",
  "title": "The codec stopped answering",
  "appliesTo": { "alertKinds": ["device.silent"] },
  "steps": [
    { "id": "again", "kind": "act", "text": "Close the connection, so that the program connects again.", "do": "reconnect", "control": "@device", "risk": "low", "approvedFor": ["technician", "automatic"], "onPass": "look", "onFail": "power" },
    { "id": "look", "kind": "check", "text": "Does it answer now?", "condition": "@device.online", "withinSeconds": 90, "onPass": "fixed", "onFail": "power" },
    { "id": "power", "kind": "act", "text": "Take its power away for a moment.", "do": "power-cycle", "control": "@device", "risk": "medium", "approvedFor": ["technician", "automatic"], "onPass": "look-again", "onFail": "call" },
    { "id": "look-again", "kind": "check", "text": "Does it answer now?", "condition": "@device.online", "withinSeconds": 180, "onPass": "fixed", "onFail": "call" },
    { "id": "fixed", "kind": "end", "result": "fixed", "text": "It answers again." },
    { "id": "call", "kind": "end", "result": "escalate", "text": "Someone has to look at the codec." }
  ]
}
```

What the steps can do:

| `do` | |
|---|---|
| `reconnect` | Closes the program's TCP connection to a [watched device](device-watch.md), as if the device had hung up, so that the program connects again. It sends the device nothing. A program that never connects again by itself needs a restart |
| `press`, `set` | Presses a button or sets a control: the program sends its command again |
| `restart` | Restarts the room's program |
| `power-cycle` | Restarts a device by its power |

`@device` is the device the alert is about; `@device.online` is whether it answers.

## What holds it back

- **The slot lock.** Nothing is done in a locked slot, whoever locked it.
- **People in the room.** The room counts as in use while its own signal says so; while its [calendar](meetings.md) has a meeting, or one begins within 30 minutes; while something in it is on, a source is chosen or there is a call; and until, for the time you set (30 minutes, at least 5), no panel was touched and the program sent no device anything out of the ordinary. Questions it asks again and again at the same pace aren't that; a program whose every message is different (a counter, the time) keeps its room in use. The broken device itself doesn't count. After OpenVP starts, that time has to pass first. You can allow single steps for a room in use; never a restart or a power cycle.
- **Rooms where nobody could tell.** A long presentation touches no panel. So a restart or a power cycle is never done where nothing confirmed says whether somebody is there: OpenVP stops and calls for a person. To allow it, open the [room model](room-model.md) and confirm the feedback for **In use** (an occupancy sensor), or the **Power** feedback of the room or its display. The tab says when this is missing.
- **Whoever allowed it.** It runs for the person who saved it. When their account is deleted or switched off, or loses the slot or the permissions (Schedule, Operate, Signal), it is switched off with the reason and an info alert. Somebody who may do it looks at it, and saves it again: then it runs for them.
- **Work in the room.** A room check, reset, recording or somebody debugging goes first.
- **Limits.** In any hour (2, at most 4), in any 24 hours (6, at most 12) and for one alert (3, at most 5). Each thing it does is written to disk before it is done, so restarting OpenVP doesn't reset the count, and neither does a clock that is wrong or gets set. When it can't be written, nothing is done.
- **One thing at a time** in a slot, and two minutes of quiet afterwards.

An alert has to last 30 seconds first. When something is in the way, OpenVP looks again every 30 seconds, for up to 12 hours (1 hour for an alert that is a single event, such as a crash).

## When it stops

It stops in that slot, and raises the alert **OpenVP stopped fixing a room by itself**, when

- the playbook ended without fixing it, or
- it ended as fixed but the alert is still there after 5 minutes, or
- a limit is reached.

Then nothing is done there by itself until a person chooses **Start again**. The limits go on counting what was done before. **Stop it now** stops it at once: a held button is let go, and a device that is without power gets it back.

It starts with the *next* alert. One that was already there when it was switched on, or when OpenVP was restarted, isn't picked up.

## Dry run

The checks are real, the actions aren't: it notes each one and goes on as if it had been done. As the fault is still there, that shows everything it might have tried, up to the limit for one alert. The limits per hour and day aren't counted, and it never stops or raises an alert.

Everything is in the activity feed: when it begins, each step, why it waits, how it ended.

**Not tried in real rooms yet**, only with test programs and simulated devices.

## Permissions, REST and MCP

| Endpoint | Needs |
|---|---|
| `GET /api/slots/{n}/self-healing` | View |
| `PUT /api/slots/{n}/self-healing` | Schedule, Operate and Signal, and a person |
| `POST /api/slots/{n}/self-healing/pause` | Operate |
| `POST /api/slots/{n}/self-healing/resume` | Operate, and a person |

```json
{ "mode": "dry-run", "maxPerHour": 2, "maxPerDay": 6, "maxPerIncident": 3, "idleMinutes": 30, "playbooks": [ { "id": "codec-silent", "version": 1, "inUseSteps": ["again"] } ] }
```

What is left out counts as the usual value, and `playbooks` replaces the whole list. MCP: `self_healing` reads it, together with the devices that can be restarted by their power. It changes nothing.
