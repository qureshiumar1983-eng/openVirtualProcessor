# Room model

A program knows `Disp_In_Fb = 2`. A person wants to hear "The display is on HDMI 2." The room model is the translation: for one slot, it says which room the program runs, which devices are in it, and what the signals mean.

Open it in the console under **Tools, Room model** (`/room.html?slot=1`). The page shows what the room is doing now, lets OpenVP suggest a model from the program, and shows each item with its evidence for you to change, confirm or remove.

## What is in it

- **The room**: a name, a type (boardroom, classroom, …) and its own roles: power, source, volume, mute, error, and `occupied` (feedback only: occupied or empty), which keeps [scheduled room checks](room-checks.md#never-in-the-way) from starting while someone is there, and `call` (feedback only: in a call or not; a device can have it too). OpenVP restarts a program or takes a device's power [by itself](self-healing.md) only where `occupied`, or the power feedback of the room or a device, is confirmed.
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

`when` is the same expression language as watches (without `for`). A command pulses its digital signal, or sets the signal when it has a `value`. Power, mute, online, error, occupied and call feedback on one digital signal need no values: high is on. A negative `min` means the level is a signed analog.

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

### Who is a person

Some things OpenVP takes only from a person: confirming a room model, what strangers get to see or do behind a [QR code](room-help.md), and what OpenVP may do by itself. The rule is the same everywhere. A person is someone signed in with their own user name, or someone at the OpenVP computer (a direct request from `localhost` that needs no login). An API token, the access key, an MCP client, a call through the Hub and any request with a key or token in a header are refused by the server, whatever their permissions, and there is no MCP tool for it.

If you only use the access key, make yourself a user on the **Security** page and sign in with it, or do it on the OpenVP computer itself (sign out of the access key there first).

Two limits. OpenVP can't tell a program running on the OpenVP computer from a person sitting at it, so switch off "this computer needs no login" (Security) if an assistant runs commands there. And confirmations count only on the installation where they were given: after an import from elsewhere, or a change to the file by hand, the items are suggestions again ([confirmations](confirmations.md)).

The proposer only uses a name when it understands every word in it, so `PowerPoint_Start`, `Display_Page_3` and `Volume_Popup_FB` are left alone. It misses unusual names rather than inventing roles: expect to add some by hand. It reads English words and usual short forms only, and it can't propose which number an analog input selector uses.

## When the program changes

The model remembers the signals it used and their types. A few seconds after another program starts, it is checked again. Signals that are gone or changed type are reported as drift in the slot's log, with similar names as suggestions. The check also finds signals that nothing in a SIMPL Windows program sets or reads. It compares names, types and wiring; it can't tell that a signal with the same name now does something else.

## Where it is kept

`devices/room.json` in the slot's folder, so it goes along with the slot's snapshots, exports and Git sync, and rolling back a snapshot brings its model back. A file that can't be read is kept as `room.json.bad` when you save a new one. It holds names, not secrets.

A slot without a model costs nothing. With one, OpenVP listens to the slot's signal changes while the model has feedback roles, as it does for a watch.

## REST

All under `/api/slots/{n}/room-model`. (`/api/slots/{n}/room` is something else: the slot's Room ID.) A bad model is a 400, an outdated revision a 409.

| | | Needs |
|---|---|---|
| GET | the model, `revision`, `unconfirmed`, `actions`, `loadError` and `whyNotConfirm` (null when you can). `model` is null when there is none | View |
| GET `/state` | what the room is doing now; `?unconfirmed=1` includes suggestions | View |
| GET `/check` | the comparison with the loaded program | View |
| GET `/proposal` | a suggested model; nothing is saved | View |
| POST `/plan` | `{"action":"select","target":"display","value":"HDMI 2"}`: the exact signal changes. Nothing is carried out | View |
| PUT | save a whole model; `?revision=` is needed when there is one. New and changed items come out unconfirmed | LoadProgram, slot lock |
| POST `/proposal` | add the suggestions to the saved model, unconfirmed | LoadProgram, slot lock |
| POST `/confirm` | `{"refs":["room/power-feedback"],"revision":3}` | LoadProgram, slot lock, **a person** |
| POST `/unconfirm` | the same body | LoadProgram, slot lock |
| DELETE | remove the model | LoadProgram, slot lock |

None of these carries a plan out. The [troubleshooter](troubleshooter.md) does, for the one fix it offers and only after a person agrees.

## From an AI assistant

`get_room_state`, `get_room_model`, `propose_room_model`, `check_room_model` and `plan_room_action` only read. `save_room_model` saves a model, or OpenVP's own suggestions, always unconfirmed; it follows the slot lock and the "Allow AI testing (MCP)" rule. Through the [Hub](hub.md) they work the same, with a `site`.

When the check after a program start finds that something no longer fits, it is also in the activity feed.
