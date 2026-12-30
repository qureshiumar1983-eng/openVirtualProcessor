# Morning room status

One page and one message each morning that say how every room is, for people who don't know the programs:

> **Room status: 1 room has a problem, 1 wasn't checked, 6 are OK**
> Problems
> \- Boardroom 6: the display didn't turn on
> Not checked
> \- Lobby: the planned check didn't run, because OpenVP was off at the time
> OK: Boardroom 1, Boardroom 2, …

It reports what the [room checks](room-checks.md) found. By itself it never starts a check and never changes a room, so put the checks' schedules well before the message.

## The page

**Monitor → Room status** (`status.html`): each room with **OK**, **Problem** or **Not checked**, problems first, in large type for a phone or a wall. It updates itself every minute and prints without its buttons. It needs View, and an account limited to some slots sees only their rooms. Accounts that may run checks also get the [next step](next-step.md) for each room that isn't OK, **Start guided fix** and **Check now**.

## Where the words come from

- **Problem**: a check failed, its clean-up failed, or the room's program has stopped since. When a failed `expect` or `expectPortRx` step looked at something a person confirmed in the [room model](room-model.md), it is said as what it means there: "The display didn't turn on". Nothing is guessed from suggestions. Otherwise the test's own name is used, so give tests names anyone understands; a name that looks like a signal is left out ("one of its tests failed"). Results from before this feature, and other kinds of step, always use the test's name.
- **Not checked**: no check is set up, it never ran, it couldn't be done (with the reason), OpenVP was off when it was due, the check was changed since, or the result is too old. A check that was skipped because OpenVP was off counts as not checked for a day, even if an older result would still count.
- **The room's name**: the one set for the status, else the room model's, else the slot's, else "Slot 3".

## The message

**Monitor → Alerts → Reports → Morning room status**, for Admins: on or off, the time (this computer's), the alert channels, whether to send it when every room is OK (on by default, so that silence means something is wrong), and the room names. **Preview** shows it as it would be now; **Send a test** sends it.

It goes out once a day, like the health report. One missed while OpenVP was off goes out when it starts. Each one is in the alert history and the activity feed with the counts only, because accounts limited to some slots can read those; a desktop channel gets the counts only too. With `OpenVP:Alerts=false` there is a page but no message.

The settings are in `data/alerts/config.json`, and go along with an export and Git sync.

## REST and MCP

| | Needs | |
|---|---|---|
| `GET /api/status/rooms` | View | The status |
| `GET`, `PUT /api/status/settings` | Admin | `enabled`, `time`, `channels`, `whenAllWell`, `names` (slot to name; empty goes back to the room's own) |
| `GET /api/status/preview` | Admin | `title` and `text`; `?format=html` for the email |
| `POST /api/status/send` | Admin | Send a test, to `channels` or the saved ones |

The Admin ones also need an account that may use every slot. Over MCP, `get_room_health` with `plain: true` gives the status.
