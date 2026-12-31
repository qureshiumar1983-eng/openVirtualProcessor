# Fix playbooks

A playbook says how to fix one known fault, step by step, for three audiences: the person in the room, the technician on site and the programmer. OpenVP picks the playbooks that fit a situation, walks someone through one, checks and presses things in the room where it is allowed to, and ends with *fixed*, *not fixed*, or *escalate* and a summary of what was tried.

In the console: **Monitor → Fix a problem** (`/playbooks.html`). It works on a phone, one large step at a time, and an active alert has a **How to fix it** link to it. The **Playbooks** tab lists, checks and edits them. An AI assistant can do the same over MCP, and there is a [REST API](#rest).

## Who gets which steps

That always follows from the account, never from what a request asks for:

| Account | Works through it as |
|---|---|
| Viewer, read-only token | user |
| Technician, operator token | technician |
| Programmer, Admin, access key, this computer | programmer |

Someone can choose to get *fewer* steps (`"as": "user"`, or **Only the steps for someone in the room** on the page) to help a person who is standing there. Asking for more is refused. An account that may not set signals never presses anything, also not for a step that is approved for users.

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

`no-picture`, `no-sound` and `laptop-wont-share` put what the person sees or hears next to what the room reports, to tell the room, the laptop and the cable apart. For a technician the first and last use a [test picture](test-picture.md).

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
| `say` | `audience`, `photo`, `testPicture`, `next`, `ifNotAudience` | An instruction |
| `ask` | `answers` (2 to 12), `audience`, `photo`, `testPicture`, `ifNotAudience`, `timeoutSeconds` with `onTimeout` | A question; each answer leads to its own step |
| `check` | `condition`, `withinSeconds` (0 to 600; 0 looks once), `onPass`, `onFail`, `onUnavailable` | OpenVP waits until the condition is true |
| `act` | `do`, `control`, `value`, `holdMs`, `risk`, `approvedFor`, `onPass`, `onFail`, `onUnavailable` | OpenVP does something in the room |
| `end` | `result`: `fixed`, `not-fixed` or `escalate` | The end |

- **`audience`** is `user` (default), `technician` or `programmer`. A technician also sees what is for users, a programmer everything. Someone a step isn't for goes to `ifNotAudience`; without it the session ends there and escalates.
- **`photo`** is the id of a [photo](photos.md), never a file name or address. The room's own photo with that id is shown, else the one for every room; without either, the step just has its text.
- **`testPicture`**: `true` shows the address of the [test picture](test-picture.md) page with the step.
- **`onUnavailable`** is for what couldn't be tried: this room has no such signal or control, the caller isn't approved, the slot is locked, or the person said no. Without it, `onFail` is used.
- An `end` with `escalate` is where the summary matters: what was asked, checked and done, with the answers.

A playbook is refused, with every problem listed, when a step leads nowhere, can't be reached or has no way to an end, and when there is no end at all. Going back to try again is fine.

### Actions

`do` is `press` (a button, held for `holdMs`, 200 by default), `set` (a control to a `value`), `show` (select the source that has the [test picture](test-picture.md); no `control`) `restart` (the room's program), `reconnect` (closes the program's TCP connection to a watched device, so that it connects again) or `power-cycle` (a device, by its power: see [Restart a stuck device](power-cycle.md)). Controls are ids, labels or signal names, as elsewhere in OpenVP.

Every action must say its `risk` (`low`, `medium`, `high`) and who it is `approvedFor`: one or more of `user`, `technician` and `automatic`. What is approved for a user is also approved for a technician. `automatic` (nobody present) is never implied, and it does nothing until a person allows the playbook for a slot: see [Self-healing](self-healing.md). A restart and `show` are at least `medium`, and `high` can only be approved for a technician.

Before each action OpenVP checks again that:

- it is approved for the caller
- a signed-in caller has the permission (set signals, or restart) for that slot
- the slot isn't locked, unless the caller is the one who locked it or an Admin. A lock always stops the person in the room and anything automatic, although the touch panel itself keeps working.

A person is asked before an action runs. Whatever happens, also a refusal, is in the session's history.

### Named signals

A name that starts with `@` isn't a signal of the program but a name that is looked up for the room, so one playbook works in every room. OpenVP answers three itself:

- `@program.running`: the slot's program is running
- `@device.online`: the device the fault is about is connected (for a panel or device in the IP table, given by its IP ID)
- `@test-picture.open`: the [test picture](test-picture.md) is open and visible on a computer for this room

The others come from the slot's [room model](room-model.md), and only from what a person confirmed in it:

| Name | From the room model |
|---|---|
| `@room.on`, `@room.power-on` | the room's power feedback and command |
| `@audio.muted`, `@audio.mute-off` | the room's own mute feedback and command (not a device's) |
| `@audio.low` | the room's own volume feedback is at 5% or less |
| `@test-picture.selected` | the source or input feedback says the source with the test picture is selected |
| `@display.on`, `@display.online`, `@display.power-on` | the display's or projector's power, online and power command |
| `@mic.muted`, `@mic.mute-off` | the microphone's mute feedback and command |
| `@device.online` | the online feedback of the device the fault is about, given by its id or name in the room model |

"The display" is the one the fault is about; if that isn't given, the only one. With two and nothing that says which, there is no answer. Nor is there one while the program has never set the feedback, or while the device is offline and has only its last report. A toggle is pressed only when it is known to be off. A command that sets a value instead of pulsing a button isn't used.

When a name has no answer the playbook goes on with the step for that, which in the built-in ones asks the person. The device's kind, maker and model, and the room's type, are also taken from the room model when a playbook is looked for.

## REST

Send and get JSON. Words are written as in the file (`not-fixed`, `built-in`).

| Request | Needs | |
|---|---|---|
| `GET /api/playbooks` | View | All playbooks, files that couldn't be read, the known symptoms and names |
| `GET /api/playbooks/{id}` | View | One playbook |
| `POST /api/playbooks/check` | View | Body: a playbook. Returns `valid` and the `problems` |
| `PUT /api/playbooks/{id}?expectedVersion=` | LoadProgram, all slots | Saves one. 409 when someone changed it meanwhile (`0`: it must be new) |
| `DELETE /api/playbooks/{id}` | LoadProgram, all slots | Deletes one, or brings the built-in one back |
| `POST /api/slots/{n}/playbooks/match` | View | Body: `symptoms`, `alertKind`, `failedTest`, `deviceId`, `deviceKind`, `maker`, `model`, `roomType` |
| `GET /api/slots/{n}/playbooks/sessions?active=true` | View | The slot's sessions |
| `POST /api/slots/{n}/playbooks/sessions` | View | Starts one: `playbookId`, `situation` (as for match), `as` |
| `GET /api/slots/{n}/playbooks/sessions/{sid}` | View | Where it is; ask about once a second while `phase` is `check` or `act` |
| `POST /api/slots/{n}/test-picture` | View | The test picture page says that it is open: `screen`, `source`, `visible`. Returns the `sources` to choose from |
| `POST …/{sid}/continue`, `/answer`, `/decline`, `/stop` | View | Send the `seq` of the step you see (and `answer`). 409 when it is out of date |

Once a room has a [QR code](room-help.md), visitors read the playbooks for what they notice, so only [a person](room-model.md#who-is-a-person) can save one of those. A program or an assistant can save it with `"enabled": false`.

View is enough to read along; each action then needs Signal (a restart: Operate) on that slot, and a locked slot refuses it.

## MCP

`find_playbooks`, `list_playbooks` (also names the [photos](photos.md) there are), `get_playbook`, `check_playbook`, `save_playbook`, `start_playbook`, `playbook_step` and `get_playbook_session`. The permissions are the same. Going ahead with an action also follows the "Allow AI testing (MCP)" rule for the slot, and because a playbook works in every slot, `save_playbook` needs every slot with a program to be marked when that rule applies (`OpenVP:McpRequireTestSlot`, or a call through the Hub). There is no tool to delete one.

## Activity, export and backup

Every action that ran or was refused, and how each session ended, is in the activity feed and the audit log; an assistant's are marked (MCP). Playbooks made or changed here are part of an export, a backup and the Git-backed config, with the processor's settings. Importing replaces those with the same id and leaves the others. After an import from elsewhere, or a change to a file outside OpenVP, none of a playbook's actions is approved until somebody saves it here ([confirmations](confirmations.md)). A `set` action's value is plain text in all of these, so never put a password in a playbook.

## Limits

- Sessions are kept in memory: restarting OpenVP ends them. At most 5 are open per slot and 50 in all, and the last 100 finished ones are kept.
- A session nobody goes on with ends as not fixed after 30 minutes. One session takes at most 100 steps, does the same action at most 3 times, and lasts at most 4 hours.
- One action runs at a time in a slot. It counts as failed after 3 minutes; a restart that takes longer still finishes. A power cycle has the time that was set for the device.
- Checks look twice a second, so a signal that is true for less than that can be missed.
- A processor can have 500 playbooks besides the built-in ones, each at most 256 KB and 100 steps.
- Playbooks don't start by themselves. Failed test suites have no link to the page; open it with `?slot=1&test=<name>`. People without an account get the steps for users on the [room help page](room-help.md).
