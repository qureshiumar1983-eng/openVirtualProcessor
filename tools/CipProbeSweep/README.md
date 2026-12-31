# CIP probe sweep

Maps a Crestron device's joins without anyone driving it: a 4-series processor runs a test program that declares the
device, OpenVP's [CIP device probe](../../README.md#cip-device-probe) signs on as that device, and a script sets every
property, sends every feedback join and records what happens on both sides.

The result is `joinmap.json`, a small file meant to be read (by a person or an assistant) and used to write or check
OpenVP's simulation of the device, plus a `report.md` generated from it.

## What you need

- A 4-series processor you can overwrite (the slot's program is replaced), reachable over SSH and plain CIP (TCP 41794).
- OpenVP running on this PC (default `http://localhost:8080`). The script switches on the Labs feature `cip-device-probe` if it is off.
- PuTTY's `plink`, `pscp` and `psftp` on PATH, and the .NET SDK (the test program builds against the Crestron SDK NuGet package).

## Run it

```powershell
.\tools\CipProbeSweep\Invoke-CipProbeSweep.ps1 -Processor 192.168.2.168 -Class DmNvx360 -IpId 11
```

It asks for the processor's SSH login (not stored) and, the first time, to confirm the processor's SSH host key; pass
`-HostKey SHA256:...` to skip that. A full run of a DM-NVX takes one to two hours. Useful options:

| Option | |
|---|---|
| `-Class`, `-IpId`, `-Slot` | Any SDK device class with a `(uint ipId, CrestronControlSystem)` constructor, its IP ID (hex), the program slot. |
| `-Limit 12` | Only the first 12 tests of each sweep: a quick check that everything works. |
| `-Phases commands` / `feedback` | Run one sweep only. |
| `-Digital`, `-Analog`, `-Serial` | The device's own feedback joins to send (default 1-120 and 200-220; serial 1-120). |
| `-Phases routes` | With `commands`: a switcher's routes without the long feedback sweep. |
| `-Cards Dmc4kzHd:1,Dmc4kzCoHdSingle:1` | Cards for a DM switcher, class:slot. Without them its card slots are empty. |
| `-IrFile driver.ir` | Any Crestron `.ir` driver, to test IR ports with. Without one only one-way serial is tested. |
| `-Depth 3` | How many levels down to look for components (1-6). Switchers need 4. |
| `-Sample 2` | Of a set of inputs, outputs or ports, test the first 2 and the last; routes are tested on every output. 0 (default) tests all. |
| `-CheckOnly` | Sign on, list what the device has, write `check.json` and stop: a minute or two. |
| `-Components c01,c04` | Feedback for these components only (default: every component the command sweep saw, joins 1 to the highest seen + 40, at least 120). |
| `-Passes 3` | How many times analog and serial feedback is sent (see below). |
| `-SignOn long` / `short` | Force a sign-on form (default: long, then short if refused). |
| `-SkipBuild`, `-SkipLoad` | Reuse the program already built or already loaded. |
| `-ApiKey` | OpenVP Admin key, if this PC isn't localhost to OpenVP. |

## Many devices, unattended

`Invoke-CipProbeBatch.ps1` runs the sweep for every device in `devices.json`, one after another.

```powershell
# 1. Does the processor accept a sign-on as each of them? About two minutes a device.
.\tools\CipProbeSweep\Invoke-CipProbeBatch.ps1 -Processor 192.168.2.168 -CheckOnly

# 2. Map the ones that passed, until 7 in the morning. The same command the next night goes on from there.
.\tools\CipProbeSweep\Invoke-CipProbeBatch.ps1 -Processor 192.168.2.168 -Continue -StopAt 07:00
```

- Everything goes in `runs/batch-<date>/`: read `summary.md`; each device has its own folder with `joinmap.json` and `report.md`.
- A device that fails is noted and the rest go on; failed ones get one more try at the end. If the processor stops
  answering, the batch waits ten minutes, then stops, and `-Continue` picks it up.
- `-StopAt` starts no new device after that time. A device already running finishes, which can take hours.
- `-Only Am3200,HdPs622` runs part of the list. `-IrFile` is passed to the devices marked `"ir": true`.
- It keeps Windows awake while it runs. Closing a laptop's lid still puts it to sleep.
- Add a device to `devices.json` with its SDK class; `depth`, `sample`, `cards` and `ir` are the options above.

## Output

`runs/<date>-<class>/`:

- `joinmap.json`: processor → device joins (property, join, type, value set → value on the wire), frames the probe
  could not decode (hex), properties that sent nothing, device → processor joins (which property changed in the
  program), joins that changed nothing, the SDK component behind each component path, and any frame not caused by a
  command. For a switcher, `fromDeviceRoutes`: the input number sent on a join and the input each output then read.
  A component's join is written with its path: `c04.s1` is serial 1 of component 04, `c12.c01.a100` analog 100
  of component 01 inside component 12, `x3E8.d1151` digital 1151 of the component with the four-byte ID 1000.
- `report.md`: the same as tables. Regenerate it with `New-CipProbeReport.ps1 -JoinMap <path>`.
- `raw/` (not committed): the probe export, the program's full log, every test with what was recorded, the session log.

## How it works

1. `ProbeTestProgram` (SIMPL# Pro, .NET Framework 4.7.2) reads `/user/probe-sweep.txt` (`class=`, `ipid=`), declares and
   registers the device, finds its components by reflection, hooks every event and, on each one, prints every feedback
   value that changed. Console commands: `psinfo`, `pslist`, `psset`, `pscall`, `psdump`, `pslog`, `pspage`, `psargs`, `psir`, `psenter`. It never calls
   `Reboot`, `Dispose` or registration methods.
2. Command sweep: for each entry of `pslist` the script sets two values (or every enum value, up to 12) or calls the
   method, then waits until the probe has been quiet for two polls and records what arrived.
3. Feedback sweep, for the device and then each component: analog and serial joins go in batches of 40, each cleared,
   then sent a value no other join in the run gets (analog numbers, serial `fb<n>`), so a change printed late still
   finds its join. Digitals go 16 at a time, true then false; a batch that changed something is retried one join at a
   time. The program also re-reads every value each second, because some values change a moment after their event.

4. Routes, for a switcher: an output's route feedback reads as an input only when the join holds a real input number, so
   the values above never show it. The script sends 1, 2 and 0 on the joins the routes went out on, then looks on every
   other join for any output it hasn't found.

Before it registers the device, the program puts in the cards, calls `Use()` on device extenders (the reserved joins of a
Flex system or a panel) and `Register()` on ports. `raw/notes.txt` says how each went. Feedback sigs whose number
(`Sig.Number`) lies outside the ranges are sent too.

The changes for routes, cards, IR, extenders and methods with arguments were tested against OpenVP and a pretend switcher,
not yet against a real processor.

Things learnt the hard way, kept in the script:

- Events reach the program 1-3 s after the probe sends; the script waits for its log to be quiet for two reads.
- The processor console cuts long replies, so `pslog` returns 20 lines at a time and the script pages through.
- The processor forgets join values when the probe reconnects but the program keeps them, so values are new each run.
- A join cleared and set back to back sometimes shows only the clear: the script waits 1.5 s between the two.
- The processor now and then drops a component update (about one in eight). Analog and serial go three times
  (`-Passes`); in tests that left about one join in fifty missed, so a join listed as changing nothing may be a miss.

The test program uses only the SDK's public API. Nothing from Crestron documentation or assemblies is copied here.
