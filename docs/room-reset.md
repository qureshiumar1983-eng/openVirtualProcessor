# Start a room fresh

"Have you tried turning it off and on again?" for a whole room, done in the right order, with an answer at the end.

In the console: **Monitor → Report a problem**, the **Start fresh** tab (`/problem.html?slot=1#reset`). Choose the room and press **Start the room fresh**.

## What it does

1. **Turns everything off** with the power commands a person confirmed in the [room model](room-model.md): first the room's own off, then each device that still doesn't say it is off. It waits up to 30 seconds for them to say so. A device with one button for on and off is left alone after the room's own off, because the press could turn it on. Without a confirmed command nothing is turned off, and the result says so.
2. **Restarts the program**, like Restart in the console.
3. **Waits**, up to 90 seconds, until the panels and other equipment that were connected before are back, along with those the confirmed room model names by IP ID, and until the [watched devices](device-watch.md) answer.
4. **Runs a quiet [room check](room-checks.md)**, if one was chosen in the settings.
5. **Says how the room is**, in plain words:

| | |
|---|---|
| ready (green) | Nothing wrong was found |
| not sure (amber) | Something couldn't be made sure of: nothing could be turned off, a device wasn't heard from, the check couldn't be done, or the reset was stopped |
| problem (red) | The program isn't running, something stayed on or came on again, a panel or device is missing, a device reports an error, or the check failed |

If the program had stopped, it is restarted first and everything is turned off after that. "Ready" goes by what OpenVP can see. A room with no room model, watched devices or check can't show much.

## When it doesn't start

- **Someone may be using the room**: a panel was touched in the last 15 minutes, the room or a device says it is on, or the room is locked and you are one of those who may pass the lock. It says so and does nothing until you choose **Start it fresh anyway**. No warning isn't proof that the room is empty.
- **Locked** by somebody else: refused. If someone locks the room during a reset, it stops before it turns off or restarts anything more.
- **Busy**: another reset, a room check, a recording or replay, or someone in the debugger. There is one reset at a time per room, and no room check starts during one.

**Stop** ends it before the next step. What was already done stays done. Nothing starts a reset by itself: there is no schedule for it.

A live check that wants an idle room (`requireIdleMinutes`) can't be done when a panel was just used; the result is then "not sure".

## Who may

Anyone with **Operate** (a Technician). Under **Settings** on the tab, a Programmer can allow it for everyone who signs in and may see the room. That never covers read-only API tokens, the hub or assistants.

The settings are in `devices/roomreset.json` in the slot's folder, so they go along with snapshots, exports and Git. The last result is only kept until OpenVP restarts; start, stop and result are in the activity feed.

## REST and MCP

| Endpoint | Needs | |
|---|---|---|
| `GET /api/slots/{n}/room-reset` | View | `allowed`, `whyNot`, `warnings`, `canTurnOff`, `settings`, and `run`: the steps, `headline`, `notes` and `status` (`green`, `amber`, `red`) of the reset going on or the last one |
| `POST /api/slots/{n}/room-reset` | Operate, or allowed as above | `{"evenIfInUse": true}` after a warning. 202 when started; 409 with `reason` and `warnings` when not, 423 when locked |
| `POST /api/slots/{n}/room-reset/stop` | the same | |
| `PUT /api/slots/{n}/room-reset/settings` | LoadProgram | `{"allowUsers": true, "checkId": "..."}`. The check has to be a quiet one that you may run yourself; `null` for none |

Over MCP, `reset_room` with `action` `status` (View), `start` or `stop` (Operate, and the "Allow AI testing (MCP)" rule). None of this is on the internet tunnel.
