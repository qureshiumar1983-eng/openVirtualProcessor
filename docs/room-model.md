# Room model

A program knows `Disp_In_Fb = 2`. A person wants to hear "The display is on HDMI 2." The room model is the translation: for one slot, it says which room the program runs, which devices are in it, and what the signals mean.

> **Not in the console or MCP yet.** This is the engine only: the model, the state reader, action plans, checks and proposals work inside OpenVP and are tested, but no web page, REST endpoint or MCP tool uses them yet.

## What is in it

- **The room**: a name, a type (boardroom, classroom, …) and its own roles: power, source, volume, mute, error.
- **Devices**: a plain name, a kind (`display`, `projector`, `screen`, `switcher`, `dsp`, `microphone`, `camera`, `touchpanel`, `codec`, `other`), maker and model if you like, and how the program reaches it: a COM port, a socket endpoint or an IP ID.
- **Roles** on a device: `power`, `input`, `volume`, `mute`, `online`, `position` (up or down), `error`. Each has a direction: `feedback` is read, `command` is done. The room and each device have at most one role per meaning and direction.

A role names a signal, or a control of the generated panel (`IPID03.d10`: the press for a command, the feedback for feedback). Named values say what it can be:

```json
{ "meaning": "input", "direction": "feedback", "control": "Disp_In_Fb",
  "values": [ { "name": "HDMI 1", "value": "1" }, { "name": "HDMI 2", "value": "2" } ] }
{ "meaning": "power", "direction": "feedback",
  "values": [ { "name": "on", "when": "Proj_Lamp=1 and Proj_Cooling=0" }, { "name": "cooling down", "when": "Proj_Cooling=1" } ] }
{ "meaning": "power", "direction": "command",
  "values": [ { "name": "on", "control": "Proj_On" }, { "name": "off", "control": "Proj_Off" } ] }
{ "meaning": "volume", "direction": "feedback", "control": "Vol_Fb", "min": 0, "max": 65535 }
```

`when` is the same expression language as watches (without `for`). A command pulses its digital signal, or sets the signal when it has a `value`. Power, mute, online and error feedback on one digital signal need no values: high is on. A negative `min` means the level is a signed analog.

## Reading the room

The reader gives sentences and the same facts as data. It doesn't guess. A state is **unknown**, with the reason, when:

- the program has no such signal, or isn't running;
- nothing has been seen to set the signal. A SIMPL Windows signal at 0 looks the same whether the program turned something off or never touched it, so OpenVP watches the signals the model reads and only believes a 0, or an empty text, once it has seen a change (or once the program loaded the signal with another value). After you add a model to a running program, a device that is off can read as unknown until it next changes;
- two states hold at once, or the value has no name in the model.

If a device is offline, its other states are marked as what it last reported. A device with an IP ID and no online signal takes online or offline from OpenVP's own connection.

## Actions

"Turn on", "select HDMI 2", "mute", "volume 40%" become a **plan**: the exact signal, and whether to pulse it or what to set. Nothing is carried out. A request that could mean two devices is refused with the choices. If there is only a toggle, it is used only when the feedback says which way it will go.

## Confirming

OpenVP can propose a model from signal names, panel labels, the program's devices, simulators and sockets, and the comments on symbols. Each item comes with a confidence and the evidence for it ("The signal is called power_press. A panel sets it. It works a Toggle symbol.").

Every proposal is **unconfirmed** until a person confirms it. Unconfirmed roles are never used for actions, and are left out of the state unless asked for (then they are marked). Changing a confirmed role makes it unconfirmed again.

The proposer only uses a name when it understands every word in it, so `PowerPoint_Start`, `Display_Page_3` and `Volume_Popup_FB` are left alone. It misses unusual names rather than inventing roles: expect to add some by hand. It reads English words and usual short forms only, and it can't propose which number an analog input selector uses.

## When the program changes

The model remembers the signals it used and their types. A few seconds after another program starts, it is checked again. Signals that are gone or changed type are reported as drift in the slot's log, with similar names as suggestions. The check also finds signals that nothing in a SIMPL Windows program sets or reads. It compares names, types and wiring; it can't tell that a signal with the same name now does something else.

## Where it is kept

`devices/room.json` in the slot's folder, so it goes along with the slot's snapshots, exports and Git sync, and rolling back a snapshot brings its model back. A file that can't be read is kept as `room.json.bad` when you save a new one. It holds names, not secrets.

A slot without a model costs nothing. With one, OpenVP listens to the slot's signal changes while the model has feedback roles, as it does for a watch.
