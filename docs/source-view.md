# Source view: variables and lines of a running program

Looks into a running SIMPL# program, or a compiled SIMPL+ module, without stopping it. In the debugger, open **Source** under the lists, or right-click a signal and choose **Which line sets it?**

**There are no true line breakpoints.** OpenVP can't stop a program at a line of its SIMPL# or SIMPL+ source, step through source, or show local variables. Break and step in the debugger work on signals. Stopping at a line takes a .NET debugger attached to OpenVP: see [below](#stopping-at-a-line-attach-a-net-debugger).

## Variables

A tree of what objects hold now. It starts at:

- SIMPL#: the `ControlSystem` object (also while `InitializeSystem` hangs) and each class with static fields.
- SIMPL+: each compiled module by its place in the program (`S-3.2`), in a `.lpz` or borrowed by a `.smw`, and the static fields of the SIMPL# libraries they use. SIMPL Windows logic itself has signals, not variables: use the signal list.

It reads fields only and never runs the program's code: no property, `ToString`, enumerator or class set-up. So:

- An automatic property shows its stored value. A computed property isn't listed.
- Static fields of a class that sets them up itself (`static List<int> X = new();`) show **not read**: reading one could run that code. Instance fields are always read.
- .NET lists, dictionaries, queues and sets show their items. Other .NET objects (sockets, tasks, locks) show only their type. Panels, joins, timers and other library objects are described in words.
- It takes no lock and doesn't stop the program, so values read together can be from slightly different moments.

At most 4 levels, 200 items of each object and 1000 values at a time, and 300 characters of a text. Nothing is saved.

**Passwords and keys.** A value is hidden when its name says it is a password, PIN, token or key: a field, a dictionary's key, or the name in a name-and-value pair. In texts, `password=…`, the same in JSON and XML, authorization headers and `user:password@` in addresses are taken out. **A secret under a name that doesn't say so is shown**, which is why reading needs the Debug permission.

## Which line set it?

Choose a signal. From then on, each time it is set, OpenVP looks at the call stack on the thread that sets it and keeps the last 10: time, value, file and line, method and callers. Nothing is known from before you chose it.

| The signal is set by | You get |
|---|---|
| SIMPL# code (`IPID03.in.d5`) | file and line when the program came with its portable `.pdb`, else the method |
| a compiled SIMPL+ module | the handler and the line the module itself notes as it runs (compiled modules do), linked to the source when the program came with it |
| SIMPL Windows logic | the logic symbol. There is no line |
| a panel, a device, the debugger | that it came from outside |

**Release builds are only near.** .NET optimizes a Release build and then only knows roughly where in a method a call was: the line can be a few off, usually too early. Such lines say `near` (`"exact": false`). A Debug build gives the exact line.

**What it costs.** The stack can only be seen on the program's own thread, so each look takes that thread's time. It is measured and shown under the list. On a busy two-core test machine a look took 0.04 to 0.25 ms on average, and up to 7 ms the first time at a place. At most 50 looks a second per slot; more are only counted. While anything is chosen the slot traces its changes, as with an open debugger. It switches itself off after 10 minutes (1 to 240) and isn't on after a restart of OpenVP. At most 20 signals per slot. With nothing chosen it costs nothing.

## Stopping at a line: attach a .NET debugger

Do this on a test machine, never on one that runs rooms: **while a debugger holds at a line, the whole OpenVP process stands still**, all slots, panels and the web console.

1. Build the program as **Debug** with `<DebugType>portable</DebugType>`, and load it with its `.pdb` in the archive or beside it.
2. Run OpenVP on the machine with the debugger, or where it can reach it. The debugger must run as the same user or an administrator; in a container it needs the `SYS_PTRACE` capability.
3. Attach to the process:
   - Visual Studio: Debug, Attach to Process, `openvp`, code type *Managed (.NET Core, .NET 5+)*.
   - VS Code with the C# extension: a launch entry with `"type": "coreclr", "request": "attach"`, then pick the process.
   - Rider: Run, Attach to Process.
4. Open the source file and set a breakpoint. If it stays hollow, switch off *Just My Code* and look in the debugger's list of modules whether the program's symbols were loaded.

OpenVP loads programs from memory with their symbols. The steps above are general .NET ones and **haven't been tried with every debugger**. SIMPL+ modules can't be debugged this way: they come without symbols. A call that waits for a slot's thread gives up after 30 seconds, so expect timeouts in the log after a long stop.

## REST and MCP

All need Debug, reading too.

| Under `/api/slots/{n}` | |
|---|---|
| `GET /objects?path=&depth=1&from=0&items=100` | what is at a path; none gives the places to start. Use the `path` a result gives: `ControlSystem/_rooms/[0]` |
| `GET /set-by` | the chosen signals, who set them, and the measured cost |
| `POST /set-by` `{"signal", "minutes"}` | choose one, or start its time again |
| `DELETE /set-by?signal=` | remove one, or all without `signal` |

MCP: `inspect_program` with `action` `read`, `who_set`, `watch` or `unwatch`. `watch` and `unwatch` follow the slot lock and the test-slot rule; reading changes nothing and works on any slot the account may use.
