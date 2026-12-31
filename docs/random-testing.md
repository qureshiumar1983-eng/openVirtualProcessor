# Random testing

OpenVP can press, slide, type and break things in a slot at random, with the program's clock running fast, and check after every action that nothing is wrong. When something is, it does the same again, leaves out what doesn't matter, and gives you the few steps that are left as a [test suite](test-suites.md).

## Which slots

It presses anything, so it only runs where nothing real can react. The slot must

- be marked **Allow AI testing (MCP)** in its settings, whoever starts the test;
- not be locked, by anyone, and not be held in the debugger;
- have a running program whose connections all end at one of the slot's own simulators: a [simulator](../README.md#device-simulators), or an address [redirected](../README.md#network-redirects) to one. Linked slots, remote EISCs, connected devices and CIP panels, serial device servers (also one on this computer), MQTT, OSC, Art-Net and webhooks also stand in the way. A COM port that goes nowhere doesn't.
- not go back to its known-good version by itself;
- have no code that OpenVP can't keep in, such as a SIMPL# program or library that starts other programs or uses native code. The message names the call.

What stands in the way is listed in plain words. While the test runs, the program reaches the slot's simulators and the servers it opened itself; every other connection is refused before it is made, also to another slot's program or to OpenVP's own pages on this computer. This is a barrier inside OpenVP's process, not an operating-system sandbox: see [what the barrier is](version-bisect.md#what-the-barrier-is).

The test stops when the slot is locked, unmarked or loaded with something else, when a person touches a panel, or when something real connects.

The program is restarted at the start, for each try and at the end. NVRAM and User files are put back, simulators too; faults you had put on simulators are cleared and the clock goes back to real time. Until the end the files are also kept as a state snapshot called `before-test-…`: if OpenVP itself dies halfway, `restore_state` puts them back. Exceptions and crashes the test causes are logged, and reach your alerts, like any others.

## What it does

Presses (short, long, on top of each other), levels, texts, replies from the simulators' own rules, broken replies on COM ports, simulator faults (offline, slow, dropped and garbled replies, disconnects), panels that drop off and come back, and pauses. By default it uses what the program reads from its panels: from the wiring of SIMPL Windows programs, and from the code and the loaded panel projects for SIMPL#. Joins a SIMPL# program works out at run time aren't seen; name those with `controls`.

Always wrong: an exception nothing caught, a program that stops, a signal that changes 20 times in a second or 50 times in one burst after one action, and work that isn't done after 10 s of the program's time. Your own rules, one a line:

| Rule | Holds when |
|---|---|
| `never Room_On=0 && Mic_Live=1` | it isn't true. `never … for 2s` allows it for a moment |
| `always Volume <= 80%` | it is true, once its signals have a value |
| `when Power_On then Power_fb=1 within 5s` | the second is true at most 5 s after the first came true |
| `Busy=0 within 30s` | it is never untrue for longer |

Conditions are written as for watches. Times are the program's. Rules are looked at when the program has come to rest after an event or a timer, so something true for an instant inside one event isn't seen.

## Doing it again

The same **seed** gives the same actions as long as the program's controls, ports and simulators are the same (the `fingerprint` says so). A program that looks at the date also needs the same `startAt`. Replies over sockets and a program's own threads run beside the clock, so a fault that hangs on their timing may not come back; the result then says so and keeps the actions.

The suite does each step in real time. It is run once when it is made, and the result says when it doesn't show the fault. A signal that flickers and stops at once, for example, is over before a suite can look.

## Using it

- **Console**: the Scripts tab of a slot, *Random test*.
- **REST**: `GET /api/slots/{n}/fuzz` (ready or why not, and the runs), `POST /api/slots/{n}/fuzz` with any of `seed`, `actions` (200), `rules`, `controls`, `exclude`, `kinds`, `startAt`, `maxSeconds` (300), `shrink` and `limits`; `GET …/fuzz/{id}`, `GET …/fuzz/{id}/suite`, `POST …/fuzz/stop`. Starting needs Operate, Signal and Simulator. The last 20 runs of a slot are kept.
- **MCP**: `random_test`.
- **Command line**: `openvp fuzz Room.cpz --rule "never A && B" --simulators simulators.json --redirects redirects.json --suite found.openvp-test.json`. It uses a processor of its own that is kept to its simulators from the start, so devices without a simulator are only noted. Exit code 0: nothing broke, 1: something did, 2: it couldn't run, 3: stopped.

## For other features

In `OpenVP.Core.Fuzzing`: `SlotSafety.Check` says whether a slot has no path to a real device. `IsolatedSlot.Open` checks it and holds the slot (`Reset`, `Interrupted`, `Dispose` puts it back). `TestSurface.Of` lists what there is to act on, `ActionGenerator` makes actions from a seed (`ActionProfile.Everyday` for normal use), `ActionPlayer` does them, and `RuleChecker` judges.
