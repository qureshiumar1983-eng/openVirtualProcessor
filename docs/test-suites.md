# Test suites

A test suite is a JSON file (`*.openvp-test.json`) that lives with the program's source. It says what to press and what the program should do in answer. The same file runs three ways:

- from the command line, headless, for CI: `openvp test Room.openvp-test.json`
- from an AI assistant over MCP: `run_test_suite` (and `validate_test_suite` to check it first)
- from your own code: `OpenVP.Core.Testing.TestSuiteRunner.RunAsync(suite, slot)`

The format is checked by [test-suite.schema.json](test-suite.schema.json); point an editor at it with `"$schema"` for completion.

## The file

```jsonc
{
  "$schema": "../../docs/test-suite.schema.json",
  "name": "SIMPL Windows sample",
  "program": "SampleProgram.smw",      // relative to this file; optional
  "slot": 1,                           // optional, default 1
  "panels": [                          // optional: panel projects to load first, for the panel steps
    { "ipId": "03", "path": "Room.vtz" }
  ],
  "setup": [ { "restart": true } ],    // run before every test
  "tests": [
    {
      "name": "Toggle turns on and off",
      "steps": [
        { "press": "toggle_press" },
        { "expect": "toggle_fb", "value": true },
        { "press": "toggle_press" },
        { "expect": "toggle_fb", "value": false }
      ]
    }
  ]
}
```

Comments (`//`) and trailing commas are allowed. Test names must be unique. `"skip": true` (or a reason as text) skips a test.

Each test runs the `setup` steps, then its own steps, in order, and stops at its first failed step. With `{ "restart": true }` in setup every test starts from a freshly loaded program, so tests don't depend on each other or on their order.

A step is one object. Its kind is the one property named after a step kind; the other properties are its options. Any step may also have `"name"` and `"comment"`, which are ignored.

| Step | Options | What it does |
|---|---|---|
| `{ "press": "<control>" }` | `holdMs` (100), `settleMs` (50) | Press and release a button |
| `{ "set": "<control>", "value": … }` | `settleMs` (50) | Set a slider, text field or digital and leave it there |
| `{ "wait": 500 }` | | Wait a fixed time in ms. Prefer `expect`, which waits only as long as needed |
| `{ "expect": "<signal>", "value": … }` | `timeoutMs` (2000) | Wait until the signal has the value; fail with the actual value when time runs out |
| `{ "expectLog": "<text>" }` | `level`, `timeoutMs` (1000) | Wait for a log line containing the text (ignoring case), or matching `/regex/`, written since the test started. `level` means that level or worse |
| `{ "expectNoExceptions": true }` | | Fail if the program threw an exception nothing caught since the test started |
| `{ "restart": true }` | | Reload the program from its file and start it |
| `{ "replay": "<recording>" }` | `fast` (true), `includeEisc` (true), `timeoutSeconds` (120) | Replay a [recording](../README.md#record-and-replay) and fail on any difference. The recording is an id or name in the slot, or a `.json` file relative to the suite |
| `{ "expectPortTx": "<port>", "text": "…" }` | `regex` (false), `ignoreCase` (false), `timeoutMs` (2000) | Wait until the program sends the text on a COM port (`COM-01`, `IP-ID-11/Slot-08/COM-01`) or socket (`socket:3`) since the test started. Escapes `\r \n \xNN` work. A second `expectPortTx` on the same port only looks at what was sent after the first one matched |
| `{ "sendPortRx": "<port>", "text": "…" }` | `settleMs` (100) | Give the program text on a COM port as if the device sent it (a reply, or an unsolicited message). Needs the Simulator permission |
| `{ "injectFault": "<simulator>", "kind": "…" }` | `delayMs`, `jitterMs`, `percent`, `seed`, `mode`, `text`, `durationMs` | Make a [simulator](../README.md#device-simulators) misbehave (`offline`, `delay`, `drop`, `garbage`, `disconnect`, `refuse_connections`), or take an EISC down (`"eisc:XX"`, kind `down`). Faults stay until `clearFaults` or `durationMs`, also between tests |
| `{ "clearFaults": "<simulator>" }` | `kind` | Remove faults from a simulator, bring `"eisc:XX"` back up, or `"all"` for everything in the slot |
| `{ "setClock": "fast", "scale": 10 }` | `scale`, `dateTime` | Run the slot's [clock](../README.md#virtual-clock) faster (`fast`), set the date and time (`date`, with `dateTime`), both (`set`), or go back to real time (`reset`). Not reset between tests |
| `{ "advanceClock": 90000 }` | `settleMs` (200) | Jump the clock ahead by this many ms, firing due timers in order: skip a warm-up instead of waiting |
| `{ "snapshotState": "<name>" }` | | Save the slot's running state (inputs, signals, NVRAM and User files, simulator state) in memory. Needs the Snapshot permission |
| `{ "pressPanel": "<label>" }` | `page`, `ipId`, `item`, `holdMs` (100), `settleMs` (50) | Press and release a control of the [loaded panel project](#testing-the-real-panel) by its label or id (`p1.3`), like a touch. `item` presses a list item (1-based) |
| `{ "setPanel": "<label>", "value": … }` | `page`, `ipId`, `settleMs` (50) | Send a value from a panel slider (`0`-`65535` or `"50%"`) or text entry (text) |
| `{ "expectPanel": "<label>", "on": true }` | `page`, `ipId`, `on`, `level`, `text`, `textContains`, `visible`, `timeoutMs` (2000) | Wait until the panel control shows every field given (feedback, level as a number or `"50%"`, text, visibility); fail saying what it shows instead |
| `{ "expectPanelPage": "<page>" }` | `ipId`, `timeoutMs` (2000) | Wait until a page (its page join high) or subpage (its visibility join high) shows; fail naming what shows instead |
| `{ "restoreState": "<name>" }` | `mode` (`live`), `settleMs` (300) | Put the slot back to a state saved with `snapshotState` or the `snapshot_state` tool. `mode: "reload"` restarts the program with the saved files first, for programs that keep state in toggles or variables. Needs the Simulator permission |

A **control** is what `list_controls` shows: a control id (`IPID03.d10`), its label, or a signal name (`toggle_press`). For `expect`, a control's feedback signal is checked. **Values** are `true`/`false` (or `1`/`0`) for digital, `0`-`65535` or `"50%"` for analog, and text for serial.

## Testing the real panel

`press` and `expect` work on the signals of the program. The panel steps work on the panel project as the designer drew it (a `.vtz`, `.c3p` or `.openvp-sg.json` loaded for an IP ID), so a suite reads like a walkthrough of the touch panel and catches a button wired to the wrong join. A control is its label (`"Projector On"`) or id (`p1.2`), as `list_panel_controls` shows; `page` narrows the search when a label is on several pages, and `ipId` picks the panel when the slot has more than one. A press goes to the program's device at that IP ID, as a touch would.

`"panels"` loads the projects into the slot before any test runs (paths relative to the suite file), so the suite runs the same from `openvp test`, `run_test_suite` (which then needs the LoadProgram permission and a client on the OpenVP computer) or your own code. Without it, the steps use whatever panel project is loaded for the slot already.

```jsonc
{
  "name": "Room panel",
  "program": "bin/Release/net8.0/SmartObjectProgram.dll",
  "panels": [ { "ipId": "03", "path": "SmartObjectPanel.openvp-sg.json" } ],
  "setup": [ { "restart": true } ],
  "tests": [
    { "name": "Projector", "steps": [
      { "pressPanel": "Projector On" },
      { "expectPanel": "Projector On", "on": true } ] },
    { "name": "Sources and back", "steps": [
      { "pressPanel": "Sources" },
      { "expectPanelPage": "Sources" },
      { "pressPanel": "Home", "page": "Sources" },
      { "expectPanelPage": "Home" } ] },
    { "name": "Volume", "steps": [
      { "setPanel": "Volume", "value": "50%" },
      { "expectPanel": "Volume", "level": "50%" } ] }
  ]
}
```

A failure says what the panel shows: `p1.2 button "Projector On" shows on=false (expected true) (waited 2000 ms).` When the project is loaded at validation time (`validate_test_suite` against the slot), unknown labels and pages, and checks a control can't show (`on` for a button without feedback), are reported before anything runs, with the labels that look alike; otherwise they are checked when the step runs. The full walkthrough of the sample panel is [samples/SmartObjectProgram/SmartObjectProgram.openvp-test.json](../samples/SmartObjectProgram/SmartObjectProgram.openvp-test.json).

## Results

Each test is **PASS**, **FAIL** (the program didn't do what a step expected), **ERROR** (a step couldn't run: a bad value, a missing recording, a timeout of the whole run) or **SKIPPED**. A failed test names the step (setup or test, its number and text), the message, expected and actual values, the log lines written during the test and any exceptions.

```
Suite: mixed  (slot 1, OpenVP SIMPL sample)
  PASS    Toggle turns on and off  (612 ms)
  FAIL    Sources interlock  (2391 ms)
          at test step 5 (expect): {"expect":"source1_fb","value":false,"timeoutMs":500}
          source1_fb is true, expected false (waited 500 ms).
          expected: false   actual: true

FAILED: 1 passed, 1 failed, 0 errors in 3.0 s
```

## Running from the command line

```bash
openvp test samples/SimplWindows/SampleProgram.openvp-test.json
openvp test tests/Room.openvp-test.json --program bin/Room.cpz --slot 1 --junit results.xml
# from a source checkout:
dotnet run --project src/OpenVP.Server -- test tests/Room.openvp-test.json --program bin/Room.cpz
```

The program runs in a processor inside the command, with a temporary data folder and nothing listening (no web console, CIP or panels). The program's files are copied there first, so its own folder is never written to.

| Option | |
|---|---|
| `--program <file>` | The program to test. Default: `program` in the suite |
| `--slot <n>` | The slot. Default: `slot` in the suite, else 1 |
| `--filter <text>` | Only tests whose name contains this |
| `--junit <file>` | Also write JUnit XML, which most CI systems show as test results |
| `--timeout <s>` | Give up after this many seconds (default 600) |
| `--data <dir>` | Keep the data folder here instead of a temporary one |
| `--verbose` | Print the program's log as it runs |

Exit code: **0** every test passed, **1** a test failed or errored, **2** the suite couldn't run (a missing file, a suite with mistakes, a program that won't load).

### GitHub Actions

```yaml
name: Program tests
on: [push, pull_request]
jobs:
  test:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with: { dotnet-version: '8.0.x' }
      # OpenVP from source; or download a release and run `openvp test ...` instead.
      - run: git clone --depth 1 https://github.com/qureshiumar1983-eng/openVirtualProcessor.git openvp
      - run: dotnet run --project openvp/src/OpenVP.Server -c Release -- test tests/Room.openvp-test.json --program bin/Room.cpz --junit results.xml
      - uses: actions/upload-artifact@v4
        if: always()
        with: { name: test-results, path: results.xml }
```

## Writing suites with an AI assistant

Ask the assistant to test a behaviour by hand first (`press_button`, `wait_for_signal`), then to write what it checked as a suite: *"save what you just tested as tests/Room.openvp-test.json"*. `validate_test_suite` checks the file against the loaded program (unknown controls, signals, recordings, mistyped options) without pressing anything; `run_test_suite` runs it. For a regression baseline, `start_recording`, press through the scenario, `stop_recording`, and add a `{ "replay": "<id>" }` step (download the recording to keep it with the suite as a file).

## Adding a step kind

Step kinds live in a registry, `OpenVP.Core.Testing.TestStepRegistry`. Register one at start-up and every suite, the validator, the MCP tools and the CLI know it:

```csharp
TestStepRegistry.Default.Register(new TestStepKind
{
    Name = "expectPortTx",                         // the JSON property that marks the step
    Description = "Wait until a COM port sends this text: { \"expectPortTx\": \"PWR ON\\r\", \"port\": 1 }",
    Options = new[] { "port", "timeoutMs" },       // other properties; anything else is reported by the validator
    Permission = Perm.Simulator,                   // checked by run_test_suite, on top of Signal; null for none
    Validate = c => c.Args.Int("port", 1, 1, 99),  // optional; c.Problem("...") reports; c.Slot is null without a program
    Run = async c =>
    {
        var text = c.Args.MainText("text to expect");
        // ... look at c.Slot, wait with c.Cancel ...
        c.Fail("COM 1 sent nothing", expected: text, actual: null);   // FAIL; any other exception is ERROR
    }
});
```

`c.Args` reads the step's properties with plain errors for wrong types (`MainText`, `MainInt`, `String`, `Int`, `Bool`), `c.Resolve(name)` finds a control the same way the MCP tools do, `c.TestStarted` is when the test began, `c.Notes` adds lines to the result, and `c.FilePath(path)` resolves a file relative to the suite (refused for callers that aren't on the OpenVP computer).
