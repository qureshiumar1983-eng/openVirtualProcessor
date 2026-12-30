# Logpoints

A logpoint writes your own line in a slot's log while its program runs. The program isn't recompiled, restarted or stopped, and nothing in it changes.

`Source is {Src_Name}, volume {Vol}` → `Logpoint Source is HDMI 2, volume 41200`

In the debugger, open **Logpoints** under the lists, or right-click a signal and choose **Log when it changes…**.

## When it writes

| `on` | `target` | Fires when |
|---|---|---|
| `signal` | the signal's name | it changes (a serial: each time it is sent) |
| `expression` | [an expression](debugger-paths.md#4-debugger-services-watches-traces-why) such as `Room_On=1 && Proj_Power=0 for 2s` | it becomes true. One that is true already fires the next time |
| `symbol` | the id of a logic symbol | the symbol changes one of its outputs: one line per output. A symbol that ran and changed nothing isn't seen |
| `function` | a SIMPL+ handler such as `POWER_OnPush_0`, or `module path POWER_OnPush_0` for one module instance | the handler is about to run |

Functions are the event handlers (push, release, change, event, gather, socket) and `FunctionMain` of compiled SIMPL+ modules. A function that a handler calls itself, a `WAIT` body and calls into the Crestron API can't be caught. SIMPL# programs have no logic symbols or SIMPL+ handlers: use their joins (`IPID03.in.d5`) as signals.

## The line

`{Name}` is a signal's value at that moment. `{$signal}` and `{$value}` are the change that fired it; `{$module}` and `{$function}` the SIMPL+ handler; `{{` and `}}` plain braces. A value nobody knows is `?`. Without a text you get a standard line. SIMPL+ handlers run beside the logic, so their line shows the values just before the handler starts.

Values are cut at 200 characters, and control characters are written as `\x0D`, so text from a device can't look like another log line. The line goes to the slot's log, so the [persistent log](persistent-log.md) keeps it, **with whatever the signals held, passwords too**.

## Limits

- It switches itself off after `minutes` (60; 1 to 10080, a week), also when OpenVP was restarted in between, and says so in the log. Switching it on again, or sending `minutes`, starts the time again.
- `maxPerMinute` (60; up to 600) for each, and 600 lines a minute for all logpoints of a slot together. What is over is counted, and the next line says how many were left out.
- 50 per slot. They are saved in `logpoints.json` in the slot's folder and stay when another program is loaded. Exports and Git sync leave them out.
- Counts start again when OpenVP restarts.

A slot with no logpoint on pays nothing. One that is on makes the slot trace its changes, as an open debugger does.

## REST and MCP

| Under `/api/slots/{n}/logpoints` | Needs | |
|---|---|---|
| `GET` | View | the list: settings, `problem`, `hits`, `written`, `skipped`, `lastLine`, `until` |
| `GET /targets?on=symbol&search=proj` | View | what a `signal`, `symbol` or `function` is called |
| `POST` `{"on","target","text","name","minutes","maxPerMinute","level"}` | Debug | add one; only `target` is required. `level` is Info, Notice or Warning |
| `PUT /{id}` | Debug | change what you send; `{"enabled": false}` switches it off |
| `DELETE /{id}`, `DELETE` | Debug | remove one, or all |

MCP: `logpoints` with `action` `list` or `find` (View), `add` or `remove` (Debug, and the test-slot rule).
