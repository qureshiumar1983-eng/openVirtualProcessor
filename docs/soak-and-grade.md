# Soak test and stability grade

Two long automatic tests. The [soak test](#soak-test) looks for what goes wrong only after days. The [stability grade](#stability-grade) says how a program copes when devices fail, before it goes to a room.

## Soak test

Runs a program for days of its own time in minutes of yours, with its panels used as people use them, and says whether something keeps growing, piles up or goes wrong.

It runs in the same slots as [random testing](random-testing.md#which-slots), with the same safeguards: marked **Allow AI testing (MCP)**, unlocked, every device a simulator, every other connection refused ([what the barrier is](version-bisect.md#what-the-barrier-is)), and the program restarted and its files put back at the end. A lock, a touch, another program or a real device ends it.

### What happens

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

### The verdict

| Check | What is compared with its limit |
|---|---|
| Memory, handle, thread and timer growth | The first quarter of the samples is left out as warming up. Of the rest, the middle value of the last third minus that of the first third. One odd sample changes nothing. With fewer than 6 samples left it isn't judged |
| Events waiting at once | The longest the slot's queue was when it was looked at |
| Slowest event | Real time of one event on the slot's thread, after the start |
| Longest wait at a panel | The program's time until it took up new work after a press. A pause of 3 s in the program's own code counts as 3 s |
| Faults | Exceptions, flickering signals and broken rules. The test notes them and goes on; it ends when the program stops or hangs, or after 200 |

**Passed**: within every limit. **Failed**: over one. **Stopped**: ended early, or too short to judge. When `maxMinutes` is up, it judges the days it got to, and says how many those were.

### What the figures mean

- **Memory is that of the whole OpenVP process**, after a full garbage collection, and so are handles and threads (without the shared thread pool). Other slots and people using the console count too. `openvp soak` has a process to itself.
- **Measuring makes every slot wait** for the time of a garbage collection, up to about 80 times in a run. The result says how long the longest was (`longestPauseMs`). The test also keeps the computer busy. Don't run it on a processor whose other rooms are in use.
- Only what follows the slot's clock is sped up. A SIMPL# program that waits with .NET's own timers and `Thread.Sleep` gets minutes of those, not days.
- A program with very frequent timers, or that polls devices over sockets every second, takes longer: about ten minutes for a day in the worst case.

### Using it

- **Console**: the Scripts tab of a slot, *Soak test*, with a chart of each figure.
- **REST**: `GET /api/slots/{n}/soak` (ready or why not, and the runs), `POST /api/slots/{n}/soak` with a scenario, `GET …/soak/{id}` (checks, faults, slow events, samples), `POST …/soak/stop`. Starting needs Operate, Signal and Simulator. One runs at a time on a processor; the last 20 of a slot are kept.
- **MCP**: `stability_test` with `test=soak`.
- **Command line**: `openvp soak Room.cpz --scenario office.json --simulators simulators.json --redirects redirects.json --report result.json`. Exit code 0: within the limits, 1: over one, 2: it couldn't run, 3: stopped or too short.

## Stability grade

An automatic pass in the same kind of slot, with the same safeguards. The program starts afresh for every part:

1. **The program itself**: what OpenVP can't run in it (the same check as before loading), and the panel wiring of the loaded panel projects.
2. **Everything works**: every button and level once, in an order the seed gives.
3. **Each simulator in turn**, first left alone to see how the program talks to it, then failed in each way: a network device drops off (hangs up and refuses connections), stays connected but doesn't answer, and sends garbage; a serial or UDP device doesn't answer, and sends garbage. Each time the device works for a minute, fails for a minute and works again, while the controls that make the program talk to it are used (40 at most).

There is no score. Each rule has a letter, the best that is left when it isn't held, and the lowest counts:

| Rule | At best, if not held |
|---|---|
| With every device working, the program doesn't stop or hang, throws no exception, and no signal flickers | F |
| It doesn't stop or hang when a device fails | D |
| Once the device works again, the program sends it something and gets a reply within 60 s, without a restart | D |
| When a device fails: no exception, no flickering signal, no work piling up | C |
| Whatever fails, the program takes the next press within 1000 ms (its own time) | C |
| After a failure the panels' lights end up as they do when the device never failed. Lights that blink by themselves are left out | B |
| Every device the program uses was made to fail | B |
| The program uses nothing OpenVP can't run | B |
| Every control on the loaded panels reaches the program, and it drives every light on them | B |

A rule that can't be checked, such as the wiring without a panel project, is shown as not judged and costs nothing. A pass that is stopped has no grade. A and B count as passed. The result names the program file's SHA-256, so you can see which version it is of.

The times are options: `{ "phaseSeconds": 60, "recoverSeconds": 60, "answerMs": 1000, "seed": 1, "controls": [], "exclude": [], "maxMinutes": 30 }`.

What it can't tell: whether the panel *shows* that a device is gone, and how the real device behaves. A simulator is as good as its rules. Texts to the program are left out; [random testing](random-testing.md) sends those.

- **Console**: the Scripts tab, *Stability grade*.
- **REST**: `GET` and `POST /api/slots/{n}/grade`, `GET …/grade/{id}` (rules with reasons, and the evidence for each failure), `POST …/grade/stop`. Permissions as for the soak test.
- **MCP**: `stability_test` with `test=grade`.
- **Command line**: `openvp grade Room.cpz --simulators simulators.json --redirects redirects.json --least B`. Exit code 0: good enough, 1: not, 2: it couldn't run, 3: no grade.
