# Triggers

"When this happens, do that", for one slot, also when nobody is there. In the console: the slot tools, **Scripts**, below the editor. A new trigger is off until someone switches it on, and a slot without one that is on listens to nothing.

| When | |
|---|---|
| `expression` | An [expression](scripts.md#steps) of watches and breakpoints comes true: `Room_On=1 && Lamp_fb=0 for 5s`. What is already true when the program has started, or when the trigger is saved, doesn't count until it was false |
| `exception` | The program throws an exception nothing caught; `contains`: only with this text in it |
| `crash` | The running program faults; `contains` as above |
| `deviceSilent` | A [watched device](device-watch.md) stops answering; `device`: only this one, by its whole name |
| `deviceFault` | A device reports a [fault](error-codes.md) that its table raises an alert for; `device`, `code` |
| `alert` | Any alert about this slot; `kinds`, `contains`. What people report (`problem.reported`), strangers with the room's QR code among them, only counts when you name that kind |

The last three come from the alert engine, so they need `OpenVP:Alerts` on. No alert rule is needed.

| Do (at most one of each, in the order you give) | Needs |
|---|---|
| `flight`: save a [flight capture](flight-recorder.md) (the recorder must be on) | Debug |
| `snapshot`: copy the slot's program and files. Triggers keep three of the ten snapshots of a slot at most | Snapshot |
| `note`: write `text` and what happened in the log | |
| `script`: run a [saved script](scripts.md). If it has a variable `event`, it gets what happened as text from the room | What its steps need |

## Scripts, unattended

A script that changes something in the room needs a `live` block, with its limits. Whoever saves the trigger needs the Schedule permission and everything the actions need, and the script runs with no more than that. It runs in the version it had then: after a change to the script, look at it and save the trigger again. A locked slot, a program that isn't running, or another script in the slot means that it isn't run. Changing or switching off the trigger, or locking the slot, stops it.

A trigger runs for the account or API token that saved it, and that is looked up before each run and before each step of its script. When the account was deleted or switched off, the token revoked or expired, or either lost the slot or a permission that the trigger needs, OpenVP switches the trigger off, writes the reason on it and raises the info alert **Something that ran by itself lost the person it ran for**. Somebody who may do what it does looks at it and switches it on: then it is theirs. Before an account is deleted, **Users** shows what still runs for it.

The same holds for [schedules](../README.md) (all but backups), [self-healing](self-healing.md), [staged deploys](safe-deploy.md), which pause, and [scripts](scripts.md) that are running. What was saved before OpenVP kept this has nobody to look up: it goes on, and the [setup audit](setup-audit.md) lists it until somebody saves it again.

## Limits

| | |
|---|---|
| `debounceSeconds` | 0 to 3600 (0). Wait after the event. An expression has to stay true, and an alert to stay active; other events in this time join the first. After a crash, this is the time to let the program come back |
| `cooldownSeconds` | 5 to 86400 (60). Nothing for this long after a run ended |
| `maxPerHour` | 1 to 60 (6), also across a restart of OpenVP, and when the computer's clock is set |
| `expires` | Optional end date |

- One run of a trigger at a time.
- **Loops**: what happens during a trigger's script, or in the 10 seconds after it, is taken to be caused by it and doesn't fire that trigger again, nor through a second trigger that it set off. A room that takes longer to answer, or a loop through another slot, is only held back by the pause and the hourly limit.
- Three failures in a row switch it off. Failed: the script failed or went wrong, was changed or deleted, its clean-up failed, or the capture or snapshot couldn't be made. A run that was only held back doesn't count.
- A run is on disk before it does anything; if it can't be written, nothing is done. A run that OpenVP didn't outlive counts as failed, so a trigger that brings OpenVP down is off after three.
- What is held back isn't made up for later.

The last 100 entries of a slot say what happened and what was done, or why nothing was (the same reason again and again is one entry). They are kept in `triggers/slot01.json` in the data folder and aren't exported. Runs are in the activity feed.

Triggers are saved in `program01/triggers`, and are part of exports and git-backed config. After an import those that run a script are off until someone here switches them on.

## REST and MCP

| | |
|---|---|
| `GET /api/slots/{n}/triggers` | Triggers with their state and any problem, and the history |
| `POST /api/slots/{n}/triggers`, `PUT …/{id}` | A trigger; with PUT, what you leave out stays. `{ "enabled": false }` always works |
| `DELETE /api/slots/{n}/triggers/{id}` | |

```json
{ "name": "Lamp didn't come on", "enabled": true, "when": { "type": "expression", "expression": "Room_On=1 && Lamp_fb=0 for 30s" },
  "then": [ { "type": "flight" }, { "type": "script", "scriptId": "0a1b2c3d4e" } ], "cooldownSeconds": 600, "maxPerHour": 2 }
```

Switching on a trigger whose script acts on the room takes [a person](room-model.md#who-is-a-person), over REST too: the access key and API tokens can only save it switched off.

MCP: `list_triggers`, `save_trigger`. An assistant can't delete a trigger, nor switch on one whose script acts on the room: a person does that in the console.
