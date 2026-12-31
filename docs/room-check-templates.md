# Room check templates

A full [room check](room-checks.md) takes work to write: what to press, what proves it, how loud, how to leave the room. A template writes one from the slot's [room model](room-model.md), using only what a person confirmed there. What the model lacks is listed as **not tested**. Nothing is guessed, and making a check presses and saves nothing.

Open **Monitor → Room health → New room check…**, choose the type of room and press **Fill in from the room model**. Read what is tested and what isn't, change the suite if you like, and save.

| Template | Waits until nobody touched a panel for | Volume cap | The model should have |
|---|---|---|---|
| `huddle` | 15 minutes | 30% | power, a display or projector, sources, volume |
| `boardroom` | 30 minutes | 30% | the same, mute and a touch panel |
| `divisible` | 60 minutes | 20% | as a boardroom, with two displays or projectors |
| `classroom` | 30 minutes | 40% | as a boardroom, a microphone, and a screen if there is a projector |

The type only decides these things. Whatever else the model has is tested too. The type the room model names is chosen first.

## What the check does

1. Looks: the program runs, and each device with an IP ID is connected.
2. Turns on the room, and each device that has its own on and off.
3. Looks again: devices report they are online, and the [watched devices](device-watch.md) answer.
4. Selects every input and source, sets the volume to half the cap and to the cap, mutes and unmutes, and moves a projection screen down and up. Each is followed by the feedback that proves it.
5. Looks for errors and [faults](error-codes.md).
6. In the teardown: the room off, then each device it turned on, and waits until they say so.

It has a [live block](test-suites.md#testing-a-real-room-live-suites) with the idle time, `abortOnTouch`, a limit on every volume level the model knows (also a suggested one), and `neverPress` for volume buttons and for things that move and aren't a screen.

## What it won't do

- **Turn on what it can't turn off.** That takes a confirmed on and off, and feedback that shows both. A toggle isn't enough. Without any sure way off, the check is a quiet one: it only looks.
- **Use a suggestion.** Confirm it in the room model and make the check again.
- **Press without proof.** A source whose feedback the model doesn't know is a gap.
- **Hold volume buttons.** A press on "up" can't be held to a limit, so a volume with only up and down isn't tested.

## Good to know

- The volume stays at the cap afterwards, since putting back a louder one would break the check's own limit. The limit holds what the check sends, not a level the program sets by itself.
- If the room was left on, it is off afterwards. If it was on already, "turns on" proves less.
- A projector gets 60 seconds to say it is on, and as long to say it is off. That is the most one step can wait: split it into several if yours needs longer.
- A room model has no word for "divided" or "combined". The divisible template says so and never moves the divider.
- A check holds at most 90 tests from a template. What doesn't fit is counted in the gaps.
- The check is a copy. When the room model changes, make it again.

## REST and MCP

| | |
|---|---|
| `GET /api/slots/{n}/checks/templates` | The templates, and the one `suggested` by the room model's type |
| `GET /api/slots/{n}/checks/templates/{type}?maxVolume=25` | A check: `suite`, `depth`, `timeoutSeconds`, `tests`, `gaps`, `notes`. `409` with the reason when the program isn't running or nothing is confirmed |

Both need View. Save the result with `POST /api/slots/{n}/checks`, which needs what the check's steps need. Over MCP: `list_room_checks` with `template` and `maxVolume`, then `save_room_check` after the user's yes.

## Tests in the SIMPL# starter project

The starter under **Tools → Templates** comes with two files that pass on it as it is: `StarterProgram.openvp-test.json`, a test suite for `openvp test`, and `StarterRoomCheck.openvp-test.json`, a room check with a live block and a teardown. The CH5 panel starter has no program of its own; the suite covers the joins it uses with the starter program.
