# Test suites

A test suite is a JSON file (`*.openvp-test.json`) that lives with the program's source. It says what to press and what the program should do in answer. The same file runs three ways:

- from the command line, headless, for CI: `openvp test Room.openvp-test.json` (and `openvp mutate` finds out [what a suite misses](mutation-testing.md))
- from an AI assistant over MCP: `run_test_suite` (and `validate_test_suite` to check it first)
- from your own code: `OpenVP.Core.Testing.TestSuiteRunner.RunAsync(suite, slot)`

One file can hold the settings for CI and for the real room: see [One suite, two places](suite-environments.md).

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
| `{ "expectTrue": "<condition>" }` | `timeoutMs` (2000) | Wait until a condition on signals is true, written as for a watch: `"Room_On=1 && Volume <= 50%"` |
| `{ "expectSteady": 2000 }` | | Watch for this many ms: fail if the program stops, throws an exception, has a signal that oscillates or doesn't get through its work |
| `{ "panelLink": "03" }` | `online` (true) | Connect a test panel to an IP ID, or let it drop off (`false`), so the program sees it come and go |
| `{ "expectHealthy": "program" }` | `ipIds`, `timeoutMs` (2000) | Look at what OpenVP knows and send nothing: `program` (it runs), `panels` with `"ipIds": "03, 04"` (they are online), `devices` (every [watched device](device-watch.md) answers) or `faults` (no device [reports a fault](error-codes.md)). When nobody can tell, for example because a simulator answers, the test is skipped and says why |
| `{ "restart": true }` | | Reload the program from its file and start it |
| `{ "replay": "<recording>" }` | `fast` (true), `includeEisc` (true), `timeoutSeconds` (120) | Replay a [recording](../README.md#record-and-replay) and fail on any difference. The recording is an id or name in the slot, or a `.json` file relative to the suite |
| `{ "expectPortTx": "<port>", "text": "…" }` | `regex` (false), `ignoreCase` (false), `timeoutMs` (2000) | Wait until the program sends the text on a COM port (`COM-01`, `IP-ID-11/Slot-08/COM-01`) or socket (`socket:3`) since the test started. Escapes `\r \n \xNN` work. A second `expectPortTx` on the same port only looks at what was sent after the first one matched |
| `{ "expectPortRx": "<port>", "text": "…" }` | `regex` (false), `ignoreCase` (false), `timeoutMs` (2000), `maxReplyMs`, `real` (false) | Wait until the device replies with the text since the test started, or since the port's last `expectPortTx` or `expectPortRx` match. `maxReplyMs` limits the time after the command; `real` doesn't count simulators, the COM terminal or `sendPortRx`. The notes give the reply time and where it came from. See [expect-port-rx.md](expect-port-rx.md) |
| `{ "sendPortRx": "<port>", "text": "…" }` | `settleMs` (100) | Give the program text on a COM port as if the device sent it (a reply, or an unsolicited message). Needs the Simulator permission |
| `{ "injectFault": "<simulator>", "kind": "…" }` | `delayMs`, `jitterMs`, `percent`, `seed`, `mode`, `text`, `durationMs` | Make a [simulator](../README.md#device-simulators) misbehave (`offline`, `delay`, `drop`, `garbage`, `disconnect`, `refuse_connections`), or take an EISC down (`"eisc:XX"`, kind `down`). Faults stay until `clearFaults` or `durationMs`, also between tests |
| `{ "clearFaults": "<simulator>" }` | `kind` | Remove faults from a simulator, bring `"eisc:XX"` back up, or `"all"` for everything in the slot |
| `{ "setClock": "fast", "scale": 10 }` | `scale`, `dateTime` | Run the slot's [clock](../README.md#virtual-clock) faster (`fast`), set the date and time (`date`, with `dateTime`), both (`set`), or go back to real time (`reset`). Not reset between tests |
| `{ "advanceClock": 90000 }` | `settleMs` (200) | Jump the clock ahead by this many ms, firing due timers in order: skip a warm-up instead of waiting |
| `{ "snapshotState": "<name>" }` | | Save the slot's running state (inputs, signals, NVRAM and User files, simulator state) in memory. Needs the Snapshot permission |
| `{ "capture": "<signal>", "as": "before" }` | | Remember what a signal is now, as [`${before}`](#remembering-a-value-capture), for the rest of the test and its teardown |
| `{ "pressPanel": "<label>" }` | `page`, `ipId`, `item`, `holdMs` (100), `settleMs` (50) | Press and release a control of the [loaded panel project](#testing-the-real-panel) by its label or id (`p1.3`), like a touch. `item` presses a list item (1-based) |
| `{ "setPanel": "<label>", "value": … }` | `page`, `ipId`, `settleMs` (50) | Send a value from a panel slider (`0`-`65535` or `"50%"`) or text entry (text) |
| `{ "expectPanel": "<label>", "on": true }` | `page`, `ipId`, `on`, `level`, `text`, `textContains`, `visible`, `timeoutMs` (2000) | Wait until the panel control shows every field given (feedback, level as a number or `"50%"`, text, visibility); fail saying what it shows instead |
| `{ "expectPanelPage": "<page>" }` | `ipId`, `timeoutMs` (2000) | Wait until a page (its page join high) or subpage (its visibility join high) shows; fail naming what shows instead |
| `{ "screenshot": "<caption>" }` | `ipId`, `page` | Take a picture of the panel for the [report](evidence-reports.md). It checks nothing and never fails; where no picture can be taken the result has a note |
| `{ "restoreState": "<name>" }` | `mode` (`live`), `settleMs` (300) | Put the slot back to a state saved with `snapshotState` or the `snapshot_state` tool. `mode: "reload"` restarts the program with the saved files first, for programs that keep state in toggles or variables. Needs the Simulator permission |

A **control** is what `list_controls` shows: a control id (`IPID03.d10`), its label, or a signal name (`toggle_press`). For `expect`, a control's feedback signal is checked. **Values** are `true`/`false` (or `1`/`0`) for digital, `0`-`65535` or `"50%"` for analog, and text for serial.

## Shorter suites: variables, blocks, rows and tags

```jsonc
{
  "name": "Boardroom",
  "vars": { "warmUp": 8000 },                       // used as ${warmUp}
  "tests": [
    {
      "name": "Source ${source}",                   // three tests: Source HDMI 1, Source HDMI 2, Source PC
      "tags": ["sources", "night"],
      "rows": [
        { "source": "HDMI 1", "input": 1 },
        { "source": "HDMI 2", "input": 2 },
        { "source": "PC",     "input": 3 }
      ],
      "steps": [
        { "press": "${source}" },
        { "expect": "projector_input_fb", "value": "${input}", "timeoutMs": "${warmUp}" }
      ]
    },
    {
      "name": "Mute works every time",
      "steps": [
        { "capture": "Volume", "as": "before" },
        { "repeat": 5, "steps": [
          { "press": "Mute" }, { "expect": "mute_fb", "value": true },
          { "press": "Mute" }, { "expect": "mute_fb", "value": false } ] },
        { "forEach": ["Mic 1", "Mic 2"], "as": "mic", "steps": [ { "press": "${mic} Mute" } ] }
      ],
      "teardown": [ { "set": "Volume", "value": "${before}" } ]
    }
  ]
}
```

A suite that uses none of `vars`, `rows`, `repeat`, `forEach` and `capture` runs exactly as before, and a `${` in it is only text.

**Variables.** `"vars"` (text, numbers, true/false) can stand in the suite and in a test; the test's win. A variable can use the ones before it. `${name}` works in every value of a step, inside a text too, and in the name of a test with rows. A value that is only `"${name}"` keeps its type, so a number stays a number. A property's name can't come from a variable. A name nothing sets is a mistake, not an empty text. Write `$${` for the characters `${`. `setup` and the suite's `teardown` see the suite's variables, not a test's.

**Blocks.** `{ "repeat": 5, "steps": [...] }` does its steps 5 times; with `"as": "n"`, `${n}` is the round, from 1. `{ "forEach": [...], "as": "mic", "steps": [...] }` does them for every item; when the items are objects, use `${mic.name}`. Blocks can hold blocks, up to 5 deep. The first step that fails still ends the test. Steps are numbered as they run; for a step from a block the report also says where it is in the file: `step 3, mic = Mic 2, step 1`.

**Rows.** A test with `"rows"` runs once per row, each a test with its own result, setup, teardown and JUnit test case. Every row has the same columns, which are variables in the steps and the teardown. Without `${column}` in the name, the values are added to it: `Volume [to=10]`.

**Tags.** `"tags"` on a test, or on the suite for all its tests. Choose with `--tag night --exclude-tag loud` on the command line, `tags` and `excludeTags` in `run_test_suite`, or in a [room check](room-checks.md). A test is taken when it has any of the first and none of the second; case doesn't matter. In a live suite and in a room check, leaving out a tag that no test has is refused: a misspelt one would run what you meant to keep out.

**Limits.** Filled in, a suite has at most 10,000 steps, 1,000 tests and 8 MB of text.

### Remembering a value: capture

`{ "capture": "Volume", "as": "before" }` keeps what the signal is at that moment. A capture in a test is for that test and its teardown. One in `setup` is made again before each test; the suite's teardown gets the one made before the first test, which is how the room was.

What a program says is data, so a captured value can only be something a step sends or compares: `value` of `set`, `setPanel` and `expect`; `on`, `level`, `text` and `textContains` of `expectPanel`; `text` of `expectPortTx` and `expectPortRx` (without `regex`). It can't name a control, a file, a recording or a number of times. If the test stops before the capture, a teardown step that needs the value fails and the run says the room may not be back to normal.

### In a live suite

Everything is filled in when the file is read, so permissions, `allow`, `limits` and `neverPress` are held against the steps that would really run, every time round and every row. A captured value isn't known by then: the step is checked for the control first, and for the value just before it is sent. Putting back a volume that was over the limit is therefore refused, and reported as a failed teardown.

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

## Putting things back: teardown

`"teardown"` steps put the room back the way it was. A test can have its own, run after that test; the suite can have one, run once after everything:

```jsonc
{
  "tests": [
    { "name": "Projector", "steps": [ { "press": "Projector On" }, { "expect": "projector_fb", "value": true } ],
      "teardown": [ { "press": "Projector Off" } ] }
  ],
  "teardown": [ { "press": "Room Off" }, { "expect": "room_on_fb", "value": false } ],
  "teardownTimeoutSeconds": 60
}
```

Teardown runs however the test ended: passed, failed, errored, out of time, cancelled or aborted. It has its own time (`teardownTimeoutSeconds`, default 30, for each teardown), so a run that ran out of time still gets it. Every teardown step is tried, even after one failed. A step that ignores being stopped is left behind after 2 seconds, and nothing it sends later gets through. Only a test that never started, or a suite of which no test started, has no teardown.

A teardown that fails is reported apart from the tests, because it means something else: **the room may not be back to normal**. The tests keep their own results, but the run doesn't pass, the text report ends with a warning, JUnit gets an extra test case with an error, and the slot's log gets an Error line.

Teardown can't run if OpenVP itself is stopped or killed during a run.

## Testing a real room: live suites

A `"live"` block says the suite runs against a real room, usually at night. It changes what the runner is willing to do:

```jsonc
{
  "name": "Boardroom, every night",
  "live": {
    "requireIdleMinutes": 30,
    "limits": { "Volume": "40%" },
    "neverPress": [ "*Evacuate*", "Building Lights Off" ]
  },
  "tests": [ ... ],
  "teardown": [ { "press": "Room Off" } ]
}
```

| Property | Default | |
|---|---|---|
| `requireIdleMinutes` | 0 | Only start when no panel in the slot was touched for this long. After OpenVP starts it counts from that moment, because it can't know what happened before |
| `abortOnTouch` | true | When a person touches a panel during the run, stop at once, run the teardown and report **ABORTED** |
| `limits` | none | The highest value the run may send to an analog control: `0`-`65535` or `"40%"` |
| `neverPress` | none | Controls the run never sends anything to |
| `retries` | 1 | A failed test is tried again this many times (0 to 5), after its teardown. If it then passes it is **flaky**: PASS, with the earlier failure in the report. Errors aren't retried, nor is a test whose teardown failed |
| `allow` | none | Steps to allow although they aren't safe in a real room, by kind |

**Limits and neverPress** take a name (a control id, label or signal from `list_controls`, a control of the loaded panel project, a CH5 contract name, or a join like `IPID03.d10`), a pattern with `*` and `?`, or a `/regular expression/`. They hold for the control, not for the spelling: a limit on the panel's `Volume` slider also holds for a `set` on the signal it is wired to, a replayed recording that moves it, a restored state, and the teardown. A test is checked whole before its first step, so one that would be refused halfway isn't started; it is an ERROR that says why. A second check sits where values enter the program. A plain name that matches nothing in the slot stops the run before it starts, because a misspelt `"Evacuate"` would protect nothing.

What they can't do: they look at what the suite *sends*, not at what the program makes of it. Holding `Volume Up` can go past a limit on the volume slider, and a `Good Night` button can do what an `Evacuate` button does. Put such buttons in `neverPress`. OpenVP follows the wiring of SIMPL Windows and compiled programs from a panel join to its signal; it can't see inside a SIMPL# program, so there give the panel control or the join.

**Refused steps.** `restart`, `injectFault`, `setClock`, `advanceClock`, `sendPortRx`, `restoreState` with `mode: "reload"`, a suite's `"panels"`, and any step kind OpenVP doesn't know are refused in a live suite unless `allow` names them (`"allow": ["restart"]`, `"allow": ["panels"]`). In `setup` or the suite's teardown they stop the whole run.

**What counts as a touch.** Any changed value from a connected panel (browser or CIP), also one it sends by itself, such as a proximity sensor or a slider level after reconnecting; and a press made with the panel tools over MCP. Not the suite's own presses or replays, signals forced in the debugger, EISC traffic, or what a DM-NVX or simulated device reports. OpenVP can't see a touch that sends no join, such as a page flip inside the panel, or somebody using the room without the panel.

One live run at a time has the slot to itself: another suite in the same slot has to wait.

`validate_test_suite` against the loaded program shows what a live run would refuse, without sending anything.

Live suites run with `run_test_suite` over MCP, and as a saved [room check](room-checks.md) by hand or on a schedule. `run_test_suite` won't load a program for one (`loadProgram`): it tests what is running. `openvp test` starts a processor of its own, which can't know when a panel was last touched, so there a suite with `requireIdleMinutes` always ends as ABORTED.

## Results

Each test is **PASS**, **FAIL** (the program didn't do what a step expected), **ERROR** (a step couldn't run: a bad value, a missing recording, a timeout of the whole run, a step a live suite refuses), **SKIPPED**, or **ABORTED** (a [live run](#testing-a-real-room-live-suites) that found the room in use, or was stopped by a touch: it couldn't test, which isn't a failure). A failed test names the step (setup or test, its number and text), the message, expected and actual values, the log lines written during the test and any exceptions.

```
Suite: mixed  (slot 1, OpenVP SIMPL sample)
  PASS    Toggle turns on and off  (612 ms)
  FAIL    Sources interlock  (2391 ms)
          at test step 5 (expect): {"expect":"source1_fb","value":false,"timeoutMs":500}
          source1_fb is true, expected false (waited 500 ms).
          expected: false   actual: true

FAILED: 1 passed, 1 failed, 0 errors in 3.0 s
```

In JUnit XML an aborted test is `<skipped>` with the reason, and a flaky one passes with a `<flakyFailure>` for each failed attempt (tools that don't know it show a pass). A test that failed every attempt has the earlier ones as `<rerunFailure>`. Tags are `<property name="tag">` in the test case.

A test that passes one night and fails the next is found over the kept runs of a [room check](room-checks.md#flaky-tests). `openvp test` and `run_test_suite` keep no runs, so there only the retries of a live suite show a flaky test.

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
| `--env <name>` | `sim` (default) or `live`, for a suite with [`environments`](suite-environments.md) |
| `--slot <n>` | The slot. Default: `slot` in the suite, else 1 |
| `--filter <text>` | Only tests whose name contains this |
| `--tag <tag>` | Only tests with this tag; repeat it, or use commas, for any of several |
| `--exclude-tag <tag>` | Leave out tests with this tag |
| `--junit <file>` | Also write JUnit XML, which most CI systems show as test results |
| `--report <file>` | Also write a [report](evidence-reports.md) for people: one HTML file with every step, to print and sign |
| `--timeout <s>` | Give up after this many seconds (default 600) |
| `--data <dir>` | Keep the data folder here instead of a temporary one |
| `--verbose` | Print the program's log as it runs |

Exit code: **0** every test passed, **1** a test failed or errored, **2** the suite couldn't run (a missing file, a suite with mistakes, a program that won't load), **3** a live suite couldn't test because the room was in use.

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
    // A live suite refuses a kind it doesn't know until its "allow" names it.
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
