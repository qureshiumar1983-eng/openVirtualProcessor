# Scripts

A script is a small program for one slot: press this, wait for that, do it for every source, and stop when something is wrong. OpenVP runs it on the processor, so it doesn't depend on a browser or an assistant staying connected. Write one in the console (**Scripts**, with the slot's tools) or let an assistant write it over MCP.

Its steps are the steps of [test suites](test-suites.md), plus variables, branches, loops and functions. That is all it can do: there is no way from a script to files, the network, other programs or .NET.

```jsonc
{
  "name": "Try every source",
  "vars": { "last": 3 },                       // a run can be given other values for these
  "live": { "limits": { "volume_level": "40%" }, "neverPress": [ "*Evacuate*" ] },
  "functions": {
    "check": [
      { "waitFor": "source${n}_fb = 1 for 500ms", "timeoutMs": 5000, "else": [ { "fail": "Source ${n} didn't come on." } ] }
    ]
  },
  "steps": [
    { "for": "i", "from": 1, "to": "${last}", "do": [
      { "press": "source${i}_press" },
      { "call": "check", "with": { "n": "${i}" } }
    ] },
    { "let": "level", "signal": "volume_level" },
    { "if": "${level} > 10%", "then": [ { "set": "volume_level", "value": "5%" } ] },
    { "log": "The volume was ${level}." }
  ],
  "teardown": [ { "set": "volume_level", "value": 0 } ]
}
```

| Property | |
|---|---|
| `name`, `steps` | Needed |
| `vars` | Variables and their first values: text, a number, or true/false |
| `functions` | Lists of steps to `call` |
| `teardown` | Steps that run at the end, however the script ended. Every one is tried, and they have 30 seconds. They don't run when the script never began |
| `live` | The [live block of test suites](test-suites.md#testing-a-real-room-live-suites), without `retries`: only start in an idle room, stop when someone touches a panel, limits, `neverPress`. It is held against every step after its variables are filled in, in the teardown too |
| `timeoutSeconds` | 1 to 3600 (300) |
| `maxSteps` | Steps to run before it is stopped, 1 to 10,000 (2000). Every time round a loop counts |

## Steps

Any test step (`press`, `set`, `wait`, `expect`, `pressPanel`, `expectPortTx`, `restart` …), and:

| Step | |
|---|---|
| `{ "let": "x", "value": 5 }` | Give a variable a value |
| `{ "let": "x", "calc": "min(${x} + 1, 10)" }` | A sum: `+ - * / %`, brackets, `round`, `min`, `max` |
| `{ "let": "x", "signal": "Volume_fb" }` | What a signal is now |
| `{ "if": "…", "then": [ … ], "else": [ … ] }` | |
| `{ "while": "…", "do": [ … ] }` | |
| `{ "for": "x", "in": [ "HDMI 1", "HDMI 2" ], "do": [ … ] }` | Once for each value |
| `{ "for": "i", "from": 1, "to": 8, "by": 1, "do": [ … ] }` | Counts, `to` included |
| `{ "waitFor": "…", "timeoutMs": 10000, "else": [ … ] }` | Wait until it comes true. Without `else` the script fails when it doesn't |
| `{ "call": "name", "with": { "x": 1 } }` | Run a function. `with` sets variables first; all variables belong to the whole script |
| `{ "log": "…" }` | Write a line in the run's log |
| `{ "stop": "…" }`, `{ "fail": "…" }` | End here, well or badly |

A step that fails, such as an `expect`, ends the script. `expectLog` looks at log lines since the script started.

**Variables** go into any text as `${name}`; a text that is only `${name}` keeps the variable's type. Write `$${` for the characters themselves.

**Conditions** are the expressions of watches and breakpoints: `Room_On=1 && Vol > 50%`. They can also use `${name}`, without quotes around it, and signal names with a variable in them (`source${i}_fb`). A name that isn't exactly a signal can be a control's id or label, which means its feedback. An unknown name is an error, not false.

**Text from the room is data.** Text read from a signal can be sent as a value, compared and logged. It can't choose a control or a signal, or go into a pattern, so what a device sends never decides what is pressed except through your own `if`. What is in a variable is never read as an expression.

## Saving and running

Saving checks the whole script. The last 10 versions are kept (up to 50 scripts in a slot, 64 KB each), in `program01/scripts` in the data folder. They are part of exports and of git-backed config. Don't put passwords in them.

You need the permission for **everything** in the script, reached or not: setting signals, and what steps such as `restart` or `replay` ask for. It is checked when you save, change or delete one, and again when you run one. A locked slot refuses a run. While it runs, OpenVP asks before every step whether it may go on: the script stops when the account or token that started it is gone, switched off or lacks a permission it needs, when someone else locks the slot, or when its program is replaced or restarted by anything but the script. After a change of program the teardown isn't run either.

One script runs in a slot at a time, and none next to a live test suite.

| Status | |
|---|---|
| `done` | It got to the end, or to a `stop` |
| `failed` | The program didn't do what a step expected, or a `fail` step |
| `error` | The script is wrong, broke a limit, ran out of time or was refused something |
| `stopped` | Someone stopped it, it might not go on, or the room was in use. It says nothing about the program |

`cleanUpProblem` says that the teardown failed: the room may not be back to normal. Starts and ends are in the activity feed. The lines of a run (the last 500) and the last 20 runs of a slot are kept in memory until OpenVP restarts, not on disk, since they can hold what devices sent.

## REST

| | |
|---|---|
| `GET /api/slots/{n}/scripts` | Scripts, the running one and the latest runs |
| `GET /api/slots/{n}/scripts/{id}?version=` | One, with its text and versions |
| `POST /api/slots/{n}/scripts/check` | `{ "source": "…" }`: problems, or what it needs. Saves nothing |
| `POST /api/slots/{n}/scripts`, `PUT …/{id}` | `{ "source": "…", "expectedVersion": 3 }` |
| `DELETE /api/slots/{n}/scripts/{id}` | |
| `POST /api/slots/{n}/scripts/{id}/run` | `{ "vars": { … } }`; 202 while it runs |
| `POST /api/slots/{n}/scripts/run` | `{ "source": "…", "vars": { … } }`, without saving |
| `GET /api/slots/{n}/scripts/runs/{run}?after=` | How it is doing, and the lines after a number |
| `POST /api/slots/{n}/scripts/stop` | |

MCP: `list_scripts`, `save_script`, `run_script`, `script_status`. An assistant can't delete a script.

## In code

`ScriptRunner` (OpenVP.Core.Scripting) is the one way to run a script. For a feature that starts scripts by itself:

```csharp
var script = Script.Parse(saved.Latest.Source);              // throws with every problem; script.Needs, script.Acts, script.Live
var run = runner.Start(script, slot, new ScriptRunOptions
{
    Allows = p => permissionsOfWhoeverSetThisUp.Contains(p),  // every permission in script.Needs is asked for
    Who = "Trigger “Projector off”", Trigger = "trigger", ScriptId = saved.Id, Version = saved.Latest.Version,
    Vars = new Dictionary<string, ScriptValue> { ["text"] = ScriptValue.Of(eventText, fromRoom: true) },
    MayAct = () => locks.Blocking(slot, null) is { } l ? SlotLocks.Message(l) : null,
    RequireLive = true                                        // nobody is watching
});
await run.Completion;                                         // never faults; run.Status, run.Message, run.Lines()
```

`Start` throws when it can't run now (`InvalidOperationException`), a permission is missing (`ScriptNotAllowedException`) or a variable is wrong (`ArgumentException`). `Finished`, `Running`, `Recent`, `Get` and `Cancel` do the rest; call `Recheck(slot)` when the answer of `MayAct` may have changed. A saved script can change after you were allowed to run it: keep its version and compare.
