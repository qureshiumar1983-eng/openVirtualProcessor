# Soak test

Runs a program for days of its own time in minutes of yours, with its panels used as people use them, and says whether something keeps growing, piles up or goes wrong.

It runs in the same slots as [random testing](random-testing.md#which-slots), with the same safeguards: marked **Allow AI testing (MCP)**, unlocked, every device a simulator, every connection to another computer refused, and the program restarted and its files put back at the end. A lock, a touch, another program or a real device ends it.

## What happens

Each virtual panel presses and slides on its own, often in working hours and rarely outside them, so presses overlap as they do in a full room. Between them the program's clock jumps to the next thing that is due, and every timer on the way fires in order. Panels and simulators can drop off and come back a few times a day.

The scenario is a JSON file. Everything in it is optional:

```json
{ "name": "Busy office", "days": 5, "panels": 4, "actionsPerHour": 60, "quietActionsPerHour": 1,
  "workDays": ["monday", "tuesday", "wednesday", "thursday", "friday"], "workFrom": "08:00", "workTo": "18:00",
  "panelDropsPerDay": 2, "deviceDropsPerDay": 1, "dropMinutes": 5,
  "controls": [], "exclude": ["Emergency*"], "rules": ["Busy=0 within 30s"],
  "seed": 7, "startAt": "2026-05-04T00:00:00", "maxMinutes": 30,
  "limits": { "memoryGrowthMb": 30, "handleGrowth": 25, "threadGrowth": 5, "timerGrowth": 25,
              "backlog": 1000, "slowestEventMs": 1000, "slowestAnswerMs": 1000, "faults": 0 } }
```

The rules are those of [random testing](random-testing.md#what-it-does). The same seed and `startAt` give the same presses on the same program.

## The verdict

| Check | What is compared with its limit |
|---|---|
| Memory, handle, thread and timer growth | The first quarter of the samples is left out as warming up. Of the rest, the middle value of the last third minus that of the first third. One odd sample changes nothing. With fewer than 6 samples left it isn't judged |
| Events waiting at once | The longest the slot's queue was when it was looked at |
| Slowest event | Real time of one event on the slot's thread, after the start |
| Longest wait at a panel | The program's time until it took up new work after a press. A pause of 3 s in the program's own code counts as 3 s |
| Faults | Exceptions, flickering signals and broken rules. The test notes them and goes on; it ends when the program stops or hangs, or after 200 |

**Passed**: within every limit. **Failed**: over one. **Stopped**: ended early, or too short to judge. When `maxMinutes` is up, it judges the days it got to, and says how many those were.

## What the figures mean

- **Memory is that of the whole OpenVP process**, after a full garbage collection, and so are handles and threads (without the shared thread pool). Other slots and people using the console count too. `openvp soak` has a process to itself.
- **Measuring makes every slot wait** for the time of a garbage collection, up to about 80 times in a run. The result says how long the longest was (`longestPauseMs`). The test also keeps the computer busy. Don't run it on a processor whose other rooms are in use.
- Only what follows the slot's clock is sped up. A SIMPL# program that waits with .NET's own timers and `Thread.Sleep` gets minutes of those, not days.
- A program with very frequent timers, or that polls devices over sockets every second, takes longer: about ten minutes for a day in the worst case.

## Using it

- **Console**: the Scripts tab of a slot, *Soak test*, with a chart of each figure.
- **REST**: `GET /api/slots/{n}/soak` (ready or why not, and the runs), `POST /api/slots/{n}/soak` with a scenario, `GET …/soak/{id}` (checks, faults, slow events, samples), `POST …/soak/stop`. Starting needs Operate, Signal and Simulator. One runs at a time on a processor; the last 20 of a slot are kept.
- **MCP**: `stability_test` with `test=soak`.
- **Command line**: `openvp soak Room.cpz --scenario office.json --simulators simulators.json --redirects redirects.json --report result.json`. Exit code 0: within the limits, 1: over one, 2: it couldn't run, 3: stopped or too short.
