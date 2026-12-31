# Play a failure again

A [room check](room-checks.md) failed last night, and today everything works. OpenVP keeps what it takes to try that failure again: the program, the room as it was when the check began, what went to and from the devices, and the date and time. It can play it in a processor of its own, away from the room, here or on another computer, and says whether it failed the same way.

In the console: **Monitor > Room health > Results…**, then **Play it again…** beside a failed result.

## What is kept

When a check begins, OpenVP writes down the slot: NVRAM and User files, panel inputs, signals, simulators, redirects, the clock and which panels are connected. While it runs it notes the device traffic and what people press. When the check passes, all of it is thrown away. When it fails, it is kept in `data/repro/slotNN`, which only the account OpenVP runs as can read (on Windows: whoever can read the data folder).

The last 5 failures per slot are kept. Change that, or switch it off with 0, in the settings on the Room health page. They aren't in exports, backups or Git. Only complete room checks are kept: not replays of a recording, nor runs of only what failed before.

The program isn't copied each time. It comes from the kept versions when you download or play. If the [flight recorder](flight-recorder.md) has a capture from around the check, its traffic from before the check is used too.

## How it is played

The program runs in a [throwaway processor](version-bisect.md#where-the-versions-run), with the same limits and the same care: it is kept away from real devices ([what the barrier is](version-bisect.md#what-the-barrier-is)), and the slot isn't touched.

- For each port or address that a real device answered on, OpenVP makes a [learned simulator](learned-simulators.md) from the traffic. Commands whose answers no rule explains, or that got none, get the recorded answers, one after another.
- The slot's own simulators come along with their state.
- What people pressed, and what devices sent by themselves, comes again at the same moment.
- The clock starts at that date and time.

It tries twice at most (1 to 5): once with the signals put back, then from a fresh start. It stops when it fails the same way.

| Answer | |
|---|---|
| **Failed the same way** | The same tests failed at the same steps. Now you can look for the cause here, and see when it is mended |
| **Failed differently** | Something failed, but not the same |
| **Doesn't fail here** | The cause isn't in what was kept: something the program held in memory, the network, how busy the computer was. It doesn't mean that the fault is gone |
| **Couldn't be tried** | The program doesn't load, or can't be kept away from devices |

## As a test

**Save as a test** gives a zip with the suite, a [test rig](test-rigs.md) with the simulators, and the program. `openvp test NAME.openvp-test.json --rig NAME.openvp-rig.json` fails until the program is mended. What people pressed meanwhile and messages that devices sent by themselves aren't in it; `README.txt` says so when there were any.

## Passwords

**The file can hold passwords. Look through it before you give it to anyone.** Replaced everywhere, also in NVRAM and User files, are values of controls and signals whose name says so ("Login Password"), and what the device traffic announces as one. The stand-in is the same everywhere, so a code that is typed still matches the one that is stored. Key files (`.pem`, `.key`, `.pfx`, `.p12`) are left out. A password nothing announces, one inside the program, or one a program stores encoded isn't found.

The other way round: playing a file runs the program in it on your computer. Only open files you trust.

## Command line, REST and MCP

`openvp repro failure.openvp-repro.json [--program FILE] [--tries N] [--save-test FOLDER]`: exit code 0 it failed the same way, 1 it didn't, 2 it couldn't be tried.

| Under `/api/slots/{n}/repro` | | |
|---|---|---|
| `GET` | View | the runs that can be played, and the replay going on or the last one |
| `GET /{run}` | Debug | what is in it |
| `GET /{run}/download?program=false` | Debug | the file, with or without the program |
| `POST /replay` | LoadProgram | `{"run": "…", "tries": 2}`, or a form with a `file`. Also needs Debug and what the suite's steps need. One at a time |
| `DELETE /replay` | LoadProgram | stop |
| `GET /replay/test` | Debug | the last replay as a test, in a zip |

Over MCP: `reproduce_failure` with `action` list, describe, replay, stop or test. Playing keeps to slots marked for AI testing where that is required.

## Limits

- What a program holds in memory, such as a toggle's state, can't be put back.
- A suite that replays a recording: the recording isn't in the file, and that step fails.
- The program is left out above 150 MB.
