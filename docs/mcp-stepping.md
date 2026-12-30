# Stepping a program over MCP

An AI assistant can use the debugger's own controls: watches, breakpoints, pause, step, and the values at an earlier point. It drives the same stepper and watches as the debugger window (`SignalStepper`, `SlotMonitor`), so both always show the same thing.

| Tool | Needs | |
|---|---|---|
| `debug_control` | `status` and `back`: View; `pause`, `step`, `resume`: Debug | Stop at the next change, let changes through one by one, look back, let it run |
| `set_breakpoints` | Debug | Stop when a signal changes or a condition comes true. Each call replaces the assistant's earlier ones |
| `debug_watches` | `list`: View; `add`, `remove`: Debug | Log a warning when an expression comes true. Never stops the program |
| `read_history_at` | View | Every signal just after an earlier pause, change or moment, next to its value now |

What needs Debug also needs the slot to be marked for AI testing (when that rule is on, and always through the hub), and is refused on a slot locked by someone else.

## A stopped program is a stopped room

So an assistant never gets more than a **hold**, which ends by itself:

- The program runs again when the assistant makes no call to `debug_control`, `set_breakpoints` or `read_history_at` for 60 seconds. `autoResumeSeconds` sets 5 to 600. An assistant that keeps calling keeps the hold.
- That goes for breakpoints that haven't been reached yet too: they are removed, so a later press by a person can't freeze the room.
- Locking the slot, stopping or reloading its program, or a person's **Run** ends it at once.
- No hold is given while a person is stepping, another account has a hold, or a room check or live test suite is running. A live suite and a room check don't start on a held slot.
- "Pause" stops at the next signal change. A program in which nothing changes isn't frozen; it goes on waiting for something to happen.

Starting and ending a hold is in the activity feed. A hold belongs to the account or token, so two assistants with the same token share it.

## In the debugger window

The bar under the toolbar says which account is debugging over MCP and counts down to the moment the program runs again. **Take over** keeps the program where it is and ends the countdown: it then stays stopped until the person presses **Run**. Next, or a change to what it breaks on, takes over as well. The person's marked signals and conditions are put aside during a hold and come back afterwards.

`GET /api/slots/{n}/step` has the same in `hold`: `by`, `seconds`, `since` and `secondsLeft`, or `null`.

## Looking back

Recording starts with the first call to one of these tools (or `trace_signals`, `explain_signal`), keeps the last 20,000 changes in memory, and stops after 15 minutes without a call. Values from before a change drops out are kept, so an earlier point is exact; a signal whose earlier value was never seen is marked `unknown`. Looking back never moves the program. Joins of smart objects aren't included: use `trace_signals` for those.
