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
`-HostKey SHA256:...` to skip that. A full run takes about an hour. Useful options:

| Option | |
|---|---|
| `-Class`, `-IpId`, `-Slot` | Any SDK device class with a `(uint ipId, CrestronControlSystem)` constructor, its IP ID (hex), the program slot. |
| `-Limit 12` | Only the first 12 tests of each sweep: a quick check that everything works. |
| `-Phases commands` / `feedback` | Run one sweep only. |
| `-Digital`, `-Analog`, `-Serial` | Feedback joins to send (default 1-120 and 200-220; serial 1-120). |
| `-SignOn long` / `short` | Force a sign-on form (default: long, then short if refused). |
| `-SkipBuild`, `-SkipLoad` | Reuse the program already built or already loaded. |
| `-ApiKey` | OpenVP Admin key, if this PC isn't localhost to OpenVP. |

## Output

`runs/<date>-<class>/`:

- `joinmap.json`: processor → device joins (property, join, type, value set → value on the wire), frames the probe
  could not decode (hex), properties that sent nothing, device → processor joins (which property changed in the
  program), joins that changed nothing, and any frame not caused by a command.
- `report.md`: the same as tables. Regenerate it with `New-CipProbeReport.ps1 -JoinMap <path>`.
- `raw/` (not committed): the probe export, the program's full log, every test with what was recorded, the session log.

## How it works

1. `ProbeTestProgram` (SIMPL# Pro, .NET Framework 4.7.2) reads `/user/probe-sweep.txt` (`class=`, `ipid=`), declares and
   registers the device, finds its components by reflection, hooks every event and, on each one, prints every feedback
   value that changed. Console commands: `psinfo`, `pslist`, `psset`, `pscall`, `psdump`, `pslog`. It never calls
   `Reboot`, `Dispose` or registration methods.
2. Command sweep: for each entry of `pslist` the script sets two values (or every enum value, up to 12) or calls the
   method, then waits until the probe has been quiet for two polls and records what arrived.
3. Feedback sweep: each join is sent with a value that identifies it (analog 1000 + join, serial `fb<join>`, digital
   true then false), and the program's log is read until it is quiet, so late events are still matched to the right join.

The test program uses only the SDK's public API. Nothing from Crestron documentation or assemblies is copied here.
