# Temporary workarounds

A device in a room breaks, and the integrator is somewhere else. A workaround patches the room from the console, or over the [hub](hub.md), without touching the program. It has a name on it, a reason and an end, and it is undone completely.

In the console: **Tools → Devices → Run without it → Work around a device now…** What can be prepared beforehand is in [run without it](run-without-it.md); both use the same engine, so its rules and limits hold here too.

## What it can do

- **Stand-in**: a copy of a simulator answers on the device's COM port or TCP address
- **Spare address**: the program's TCP connections go to another device
- **Held signals**: digital and analog signals stay at a value
- **Tell people**: sources that aren't available, and what to do meanwhile

It needs the Simulator permission, a reason and a time from a quarter of an hour to 14 days. It is refused in a slot somebody else locked, during a room check, and next to another workaround for the same device. When the device is seen to answer it asks again first. The activity feed has who did what and why.

Whoever operates the room can end it. Only someone with the Simulator permission can give it another end, because nobody approved a longest time.

## While it is on

The console's banner, the alert, the room status and the hub's [health board](fleet-health.md) say so, with until when. It survives a program reload and a restart of OpenVP.

**End it now** undoes it: the program talks to the device itself again, and held signals get the last value the program gave them.

## Reminders

An alert (kind **A room is running with a temporary workaround**) goes out a day before the end and again an hour before. Each one only counts when it is at most half of the whole time; a shorter workaround has one ten minutes before the end, and one under 20 minutes has none. Another end starts them again.

They are sent even when the first alert was acknowledged. They go through the alert rules, so quiet hours hold them back, and one that was held back isn't sent later. After OpenVP was off, only the nearest reminder is sent.

## It may hide a real fault

A check that passes with a stand-in says nothing about the device. So while a workaround is on:

| | |
|---|---|
| Room checks and their history | Amber at best. The page lists the checks that this holds back. A failure is still red |
| Test suites over MCP | The tests keep their results, but the run says `workaround`, the text says "PASSED WITH A WORKAROUND", and the kept report isn't a pass |
| Suites in a [fleet run](fleet-runs.md) | "Not tested", not "Good" |
| Known-good versions | A version isn't marked good |
| Afterwards | A check that passed meanwhile stays amber until it runs again |

`openvp test` on the command line runs its own OpenVP and has no workarounds. OpenVP doesn't work out which test needs which device, so one workaround holds back every check in the slot.

## REST and MCP

`POST /api/slots/{n}/workarounds`: `device`, `hours`, `why`, and `kind`, `target`, `simulator`, `spare`, `holds`, `hiddenSources`, `guidance`, `endWhenBack`, `evenIfAnswering` as in [run without it](run-without-it.md#permissions-rest-and-mcp), where ending and extending are too. In `GET /api/slots/{n}/run-without`, `active[].ending` is set once a reminder went out, and `checksHeldBack` names the checks.

Over MCP, `run_without` with `action` `fix`. The slot must be marked "Allow AI testing (MCP)" when OpenVP requires that, and always over the hub.
