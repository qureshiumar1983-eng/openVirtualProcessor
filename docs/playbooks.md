# Fix playbooks

A playbook says how to fix one known fault, step by step, for three audiences: the person in the room, the technician on site and the programmer. OpenVP picks the playbooks that fit a situation, walks someone through one, checks and presses things in the room where it is allowed to, and ends with *fixed*, *not fixed*, or *escalate* and a summary of what was tried.

> **Not wired yet.** The engine is in OpenVP.Core (`OpenVP.Core.Playbooks`). There are no pages, REST endpoints or MCP tools for it yet, so for now it can only be used from code. Playbook files put in `data/playbooks/` are read once the server uses the store.

## The built-in ones

| Id | For |
|---|---|
| `no-picture` | The display is dark or has no signal |
| `no-sound` | Nothing is heard in the room |
| `cant-be-heard` | The other side of a call can't hear the room |
| `laptop-wont-share` | A laptop doesn't appear on the display |
| `touch-panel-offline` | The touch panel is blank, frozen or offline |
| `device-not-answering` | A device can't be reached |
| `room-wont-turn-on` | Pressing On does nothing |
| `program-stopped` | The room's program faulted or is stuck |

They name no maker or model. What they ask of the person in the room is safe for anyone: look, listen, press a button, push in a signal cable within reach. Never open or climb on anything or touch mains wiring; keep to that when you write your own. They restart a program only for a technician, and none of them does anything by itself.

Save a playbook with the same id to replace a built-in one (delete yours to get it back), or save it with `"enabled": false` to turn it off.

## The file

One playbook is one file, `data/playbooks/<id>.json`, for the whole processor. Comments and trailing commas are allowed.

```jsonc
{
  "id": "projector-lamp",             // lower-case letters, digits and dashes; also the file name
  "title": "The projector doesn't light up",
  "version": 1,                       // goes up by itself with every change
  "appliesTo": {
    "symptoms": ["no-picture"],
    "deviceKinds": ["projector"],
    "model": "VX-4*"
  },
  "when": "Proj_Power=1 and Proj_Lamp=0",
  "steps": [
    { "id": "wait", "kind": "check", "text": "Waiting for the lamp", "condition": "Proj_Lamp=1 for 3s", "withinSeconds": 60, "onPass": "fixed", "onFail": "again" },
    { "id": "again", "kind": "act", "text": "Turn the projector on again?", "do": "press", "control": "Projector On", "risk": "low", "approvedFor": ["user", "technician"], "onPass": "look", "onFail": "escalate" },
    { "id": "look", "kind": "ask", "text": "Is there a picture now?", "answers": [
      { "id": "yes", "text": "Yes", "next": "fixed" },
      { "id": "no", "text": "No", "next": "tech" } ] },
    { "id": "tech", "kind": "say", "audience": "technician", "text": "Read the lamp hours in the projector's menu.", "photo": "projector-menu", "next": "escalate", "ifNotAudience": "escalate" },
    { "id": "fixed", "kind": "end", "result": "fixed", "text": "The projector works." },
    { "id": "escalate", "kind": "end", "result": "escalate", "text": "The lamp probably has to be replaced." }
  ]
}
```

### What it is for

`appliesTo` has two halves:

- **Why** someone would open it: `symptoms`, `alertKinds` (as in Alerts, such as `device.offline`) and `failedTests` (test names, with `*` and `?`). One that fits is enough.
- **Where** it fits: `deviceKinds`, `roomTypes`, `maker` and `model` (with `*` and `?`). Everything you give has to fit.

Known symptoms: `no-picture`, `no-sound`, `cant-be-heard`, `cant-share`, `no-control`, `panel-offline`, `device-not-answering`, `wont-turn-on`, `program-stopped`. You can use your own.

`when` is an optional condition over the slot's signals, written like a watch. While it is false the playbook isn't offered. If the program has no such signal it is still offered, lower down and with a note, as long as something else fits.

Each match says why it is offered ("It is for this model: VX-4100") and what couldn't be told.

### Steps

The first step in the list is where it starts. Leaving out `next`, `onPass`, `onFail` or an answer's `next` means the step after it.

| Kind | Properties | What it does |
|---|---|---|
| `say` | `audience`, `photo`, `next`, `ifNotAudience` | An instruction |
| `ask` | `answers` (2 to 12), `audience`, `photo`, `ifNotAudience`, `timeoutSeconds` with `onTimeout` | A question; each answer leads to its own step |
| `check` | `condition`, `withinSeconds` (0 to 600; 0 looks once), `onPass`, `onFail`, `onUnavailable` | OpenVP waits until the condition is true |
| `act` | `do`, `control`, `value`, `holdMs`, `risk`, `approvedFor`, `onPass`, `onFail`, `onUnavailable` | OpenVP does something in the room |
| `end` | `result`: `fixed`, `not-fixed` or `escalate` | The end |

- **`audience`** is `user` (default), `technician` or `programmer`. A technician also sees what is for users, a programmer everything. Someone a step isn't for goes to `ifNotAudience`; without it the session ends there and escalates.
- **`photo`** is the id of a photo, never a file name or address.
- **`onUnavailable`** is for what couldn't be tried: this room has no such signal or control, the caller isn't approved, the slot is locked, or the person said no. Without it, `onFail` is used.
- An `end` with `escalate` is where the summary matters: what was asked, checked and done, with the answers.

A playbook is refused, with every problem listed, when a step leads nowhere, can't be reached or has no way to an end, and when there is no end at all. Going back to try again is fine.

### Actions

`do` is `press` (a button, held for `holdMs`, 200 by default), `set` (a control to a `value`) or `restart` (the room's program). Controls are ids, labels or signal names, as elsewhere in OpenVP.

Every action must say its `risk` (`low`, `medium`, `high`) and who it is `approvedFor`: one or more of `user`, `technician` and `automatic`. What is approved for a user is also approved for a technician. `automatic` (nobody present) is never implied. A restart is at least `medium`, and `high` can only be approved for a technician.

Before each action OpenVP checks again that:

- it is approved for the caller
- a signed-in caller has the permission (set signals, or restart) for that slot
- the slot isn't locked, unless the caller is the one who locked it or an Admin. A lock always stops the person in the room and anything automatic, although the touch panel itself keeps working.

A person is asked before an action runs. Whatever happens, also a refusal, is in the session's history.

### Named signals

A name that starts with `@` isn't a signal of the program but a name that is looked up for the room, so one playbook works in every room. OpenVP answers two itself:

- `@program.running`: the slot's program is running
- `@device.online`: the device the fault is about is connected (for a panel or device in the IP table, given by its IP ID)

The built-in playbooks also use `@room.on`, `@room.power-on`, `@display.on`, `@display.power-on`, `@audio.muted`, `@audio.mute-off`, `@mic.muted` and `@mic.mute-off`. Nothing supplies those until rooms can be described in OpenVP; until then those steps are passed over and the person is asked instead.

## Limits

- Sessions are kept in memory: restarting OpenVP ends them. At most 5 are open per slot and 50 in all, and the last 100 finished ones are kept.
- A session nobody goes on with ends as not fixed after 30 minutes. One session takes at most 100 steps, does the same action at most 3 times, and lasts at most 4 hours.
- One action runs at a time in a slot. It counts as failed after 3 minutes; a restart that takes longer still finishes.
- Checks look twice a second, so a signal that is true for less than that can be missed.
- A processor can have 500 playbooks besides the built-in ones, each at most 256 KB and 100 steps.
- Playbooks don't start by themselves. A step's photo is only an id; storing and showing photos isn't part of this.
