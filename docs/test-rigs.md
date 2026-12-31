# Test rigs

A test rig is one JSON file with everything a test needs in a slot. OpenVP sets it up in one go, and afterwards puts back what was there before.

```jsonc
{
  "openvpRig": 1,                                   // the format; this makes it a rig
  "name": "Boardroom, display offline",
  "program": { "file": "Boardroom.lpz" },           // or { "version": "3f2a9c01d4e7" }: a kept program version
  "roomId": "BOARDROOM-TEST",
  "ipTable": [ { "ipId": "03", "answersAt": "0A" } ],
  "panels": [ { "ipId": "0A", "file": "Boardroom.vtz", "online": true } ],
  "simulators": [
    { "name": "Display", "kind": "tcp", "profile": "display" },
    { "name": "Amp", "kind": "com", "com": "COM-01", "state": { "vol": "20" }, "rules": [ { "match": "VOL?", "reply": "VOL=${vol}\\r" } ] }
  ],
  "redirects": [ { "from": "192.168.1.50:23", "to": "sim:Display" } ],
  "clock": { "speed": 10, "dateTime": "2030-06-21T05:30:00" },
  "state": { "files": [], "inputs": [ { "ipId": "03", "kind": "d", "join": 12, "value": "1" } ] },
  "faults": [ { "simulator": "Display", "kind": "offline" } ],
  "watches": [ { "expression": "Power_fb=1", "name": "Power on" } ],
  "deviceWatches": [ { "name": "Display", "kind": "tcp", "target": "192.168.1.50:23" } ]
}
```

**A section that is left out leaves that part of the slot alone. One that is there replaces it**, so `"simulators": []` means none. An unknown property is a mistake, so a typo doesn't pass unnoticed. A rig names no slot.

| Section | |
|---|---|
| `program` | `version`, `file` (next to the rig, or a full path), or neither: the slot's own program, loaded again. `start: false` only loads it. A `.sig` and the sidecar files next to a program come along |
| `ipTable` | IP IDs the program should have; one that is missing is a warning. `answersAt` is where panels connect to it |
| `panels` | Panel projects by the IP ID panels connect to. Without `file` the project that is loaded there stays. `online` makes the program see a panel connected, until the program is loaded again |
| `simulators` | As in the slot's `simulators.json`, told apart by name. A `profile` with no rules brings the profile's |
| `redirects` | `to` is `sim:Name` or `host:port` |
| `clock` | Real time unless given. Set before the program starts |
| `state` | `{ "snapshot": "idle" }` for a [state snapshot](mcp-console.md) of the slot, or `files` (`nvram/…`, `user/…`, `nvram.json`, base64), `inputs` and `signals`. `files` is all there is: `[]` starts with empty folders. Files are there before the program starts, inputs and signals are set once it runs |
| `faults` | `offline`, `delay`, `drop`, `garbage`, `refuse_connections` with the values of `inject_fault`, and `durationMs`. They are on when the program starts |

## Setting up and taking down

Setting up stops the program, copies the slot to `data/rigs/slotNN`, puts the rig in place and starts its program. If a part fails, such as a simulator's port in use or a program that won't load, the slot is put back and the error says why. Whatever only doesn't fit is a warning.

Taking down brings back the program, NVRAM and User files, simulators with their values and faults, redirects, IP table, panel projects, watches, Room ID and clock. The program starts afresh if it was running: what it had only in memory is gone. If someone loaded another program meanwhile, it is saved as a snapshot first. The copy survives a restart of OpenVP; the rig's own clock, faults and connected panels don't.

**The program starts for real.** An address with no redirect and a COM port with no simulator still reach the real device.

One rig is up per slot. `replace` puts another in its place; what comes back in the end is still what was there before the first.

## Where

- **Devices > Test rig**: choose the files, see what will change, set up, take down, save the slot as a rig.
- **Command line**: `openvp test suite.openvp-test.json --rig room.openvp-rig.json` sets the rig up, then runs the suite. Without a suite it only checks that the rig can be set up (exit code 0 or 2). `--program` wins over the rig's program, which wins over the suite's.
- **MCP**: `test_rig` with action `status`, `plan`, `build`, `take_down` or `export`. Building and taking down need a slot marked "Allow AI testing (MCP)", always.
- **REST**, under `/api/slots/{n}`:

| | |
|---|---|
| `GET /rig` | What is up |
| `POST /rig/plan` | What would change. `{"rig": {…}, "replace": false}`, `{"path": "…"}` on the OpenVP computer, or a form with the rig as `rig` and its files |
| `POST /rig` | Set it up (same body) |
| `DELETE /rig` | Take it down; `?keep=true` keeps the slot and forgets what was there |
| `GET /rig/export?name=&state=true` | The slot as a rig, with notes on what the file lacks |

Changing anything needs LoadProgram and an unlocked slot, and for their sections Simulator, Signal (clock, inputs, connected panels), Files and Debug (watches). Files on the OpenVP computer can only be named by a request made on it.

## Limits

An export names the program by its version, which only that OpenVP has, and doesn't hold panel projects. With `state` it has the NVRAM and User files as they are, so it can hold passwords. Faults on links between slots, integrations and error tables aren't part of a rig.

## In code

`OpenVP.Core.Rigs`: `TestRig.Parse`, `ToJson` and `Needs`; `RigBuilder.Plan`, `Build`, `TakeDown`, `Current`, `Export` and `Forget`. `IRigFiles` says where files come from (`DiskRigFiles`, `SentRigFiles`). On the server use `RigApi`, which also holds the slot's upload lock.
