# What is wrong? (symptom troubleshooter)

Someone says "there's no picture". OpenVP often knows why: the display reports that it is off, or on another input than the laptop. The troubleshooter looks, says the likely cause in plain words with what it goes by, and offers at most one fix.

In the console: **Monitor → Fix a problem**, then choose what is wrong. The [playbooks](playbooks.md) for it are always listed below the answer.

## What it goes by

- the [room model](room-model.md)'s live state, and only what a person confirmed in it
- [watched devices](device-watch.md) that aren't answering, matched to the room model by COM port or address
- faults devices report themselves ([error codes](error-codes.md))
- which touch panels are connected, and whether the program runs

These are fixed rules in a fixed order, with no AI in it. The first that fits comes first:

| | |
|---|---|
| Program not running | Nothing else is looked at |
| Room off | Hides what follows from it, such as a dark display |
| A device or panel that isn't connected or doesn't answer | What it last said about itself isn't used |
| Muted sound or microphone, volume turned down | For sound and calls |
| A fault a device reports | A critical one goes before a display that is off, a warning after it |
| Display off, warming up or cooling down; projection screen up | For the picture |
| Wrong source or input | See below |

A cause is `certain`, `likely` or `possible`. Possible means something is wrong that may have nothing to do with it: a watched device the room model doesn't have, a low volume, or one of two displays when nobody said which.

**It says when it doesn't know.** With no cause found it lists what looked fine and what it couldn't tell. A signal the program never set isn't "off".

**Wrong input.** OpenVP can't see which socket a laptop is plugged into, so it asks, with the choices of the room model: "What should be on the display?" It compares by itself only when the names say it: with *Laptop* as the source, a display input called *Laptop (HDMI 1)* is the right one. *HDMI 1* of a switcher isn't taken for *HDMI 1* of the display. Name inputs after what is on them and it needs to ask less.

## The fix

One fix, for the first cause: turn on the room or a display, choose a source or input, unmute, set a silent volume to 25%, lower a projection screen. It is a [plan](room-model.md#actions) of the room model, so there is none when its command isn't confirmed.

For a device that isn't answering, the fix can be to [use something else instead](route-around.md): another display, microphone or source that an integrator confirmed.

- Nothing happens until a person agrees. The agreement is for exactly the change that was shown: if the room, its program or its model changed meanwhile, it is refused and you look again.
- It needs the permission to set signals, and a locked slot refuses it. Both are checked again just before. It runs through the playbooks' executor, one action at a time per slot, and never by itself.
- Then OpenVP waits up to 8 seconds (30 for turning something on) for the room to say it changed, and looks again. *Worked* means the room says so; whether there is a picture only the person knows, so the page asks.
- If the room doesn't show the change, the same fix isn't offered for a minute: a projector needs time, and a second press of a toggle would undo the first.

Every fix that was done is in the activity feed and the audit log. A fix that didn't show is remembered for 10 minutes, in memory only.

## REST

| Request | Needs | |
|---|---|---|
| `POST /api/slots/{n}/troubleshoot` | View | `{"symptom":"no-picture","device":"display-1","want":"HDMI 1"}`; the last two are optional and answer a `question`. Changes nothing |
| `POST /api/slots/{n}/troubleshoot/fix` | Signal, slot lock | The same body with `fix`: the id of the offered fix. `outcome` is `worked`, `not-seen` or `failed`, `after` is the room looked at again. 409 when the room changed since |

Symptoms are the playbooks' known ones. `fix.whyNot` says why this caller can't have it done.

## MCP

`troubleshoot_room` looks, `apply_room_fix` does the offered fix after the person agreed. The second follows the slot lock and the "Allow AI testing (MCP)" rule. Whether the person really agreed OpenVP can't check; the tool tells the assistant to ask first.

## Limits

- It knows only what the program is told. A pulled cable, a laptop that sends nothing or a mute inside a call can't be seen.
- Texts in error tables and device names are shown as they were entered.
- An alert's **How to fix it** still goes straight to the playbooks.
