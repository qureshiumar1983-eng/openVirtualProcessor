# One suite, two places

The same [test suite](test-suites.md) can run against simulators in CI and against the real room. The file says what is different, in `"environments"`:

```jsonc
{
  "name": "Projector",
  "program": "Projector.smw",
  "environments": {
    "sim": {                                          // openvp test, by default
      "simulators": [ { "name": "Projector", "profile": "projector", "com": "COM-01" },
                      { "name": "Display", "kind": "tcp", "profile": "display" } ],
      "redirects": [ { "from": "192.168.1.50:23", "to": "sim:Display" } ],
      "clock": { "speed": 10 },
      "faults": []
    },
    "live": {                                         // a room check, or run_test_suite
      "requireIdleMinutes": 30,
      "limits": { "Volume": "40%" },
      "neverPress": [ "*Evacuate*" ]
    }
  },
  "tests": [ … ]
}
```

A complete one is in [examples/suites/projector](../examples/suites/projector/Projector.openvp-test.json).

| | `sim` | `live` |
|---|---|---|
| Runs with | `openvp test file` | a [room check](room-checks.md), `run_test_suite`, a [fleet run](fleet-runs.md), or `openvp test file --env live` |
| Settings | `simulators`, `redirects`, `clock` and `faults`, written as in a [test rig](test-rigs.md) | everything a [`"live"` block](test-suites.md#testing-a-real-room-live-suites) can have |
| Devices | only the simulators | the real ones |
| `"real": true` of [`expectPortRx`](expect-port-rx.md) | isn't looked at; the notes say so | counts |

Either can be left out; the suite then runs only in the other place. A suite can't have both `"live"` by itself and `"environments"`. One without `"environments"` works as before.

## The two can't be mixed up

- A file that is read is **live**, with all its rules, unless something asks for `sim`. Only `openvp test` and OpenVP's throwaway processors (version search, side by side, mutation testing) do.
- `sim` runs only in a processor that is cut off from the network and from COM ports. An address without a simulator is refused at once; it never reaches the real device ([what the barrier is](version-bisect.md#what-the-barrier-is)). In a room, `sim` is refused before anything is pressed, and its simulators, redirects and clock are never put in.
- `openvp test` never picks `live` by itself. A file with only `live` ends with exit code 2 until you say `--env live`.
- What `sim` leaves out isn't there: no `simulators` means none. Its simulators always get free ports, and a connection to the port in the file is sent on.

`--rig` takes the place of the suite's own `sim` settings and is cut off in the same way. With `--env live` a rig is refused. A program with code that can't be kept off the network isn't run in `sim`; the result is an error that says so.

`--env live` starts the program inside the command and lets it reach the devices, while the room's own processor may be controlling them too. It can't know when a panel was last touched, so `requireIdleMinutes` ends it with exit code 3. For a room in use, run the file in the OpenVP that runs the room.

## Will it run in both?

`validate_test_suite` answers for each place in `environments`: `canRun`, and `why` not. `openvp test` prints the same as a note and goes on.

- In `sim`: a fault for a simulator that isn't there, a recording by name instead of a `.json` file, a state snapshot no step takes.
- `live`: steps that aren't safe in a room (`restart`, `advanceClock`, `sendPortRx`…) without `allow`, `panels`, and, with a program loaded, what `limits` and `neverPress` would refuse.

The validator can't know what a device or simulator will answer.

If only some tests are for one place, give them a tag. `openvp test --exclude-tag room` leaves them out in CI, and a room check has the same choice. `run_test_suite` checks the whole file first, so there every test must be allowed live.

Results say where they come from: *with simulators* or *live* in the text, an `environment` property in JUnit, and a sentence in the [report](evidence-reports.md). A pass with simulators says nothing about the room's equipment.

## GitHub Actions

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
      - run: git clone --depth 1 https://github.com/qureshiumar1983-eng/openVirtualProcessor.git ../openvp
      - run: dotnet run --project ../openvp/src/OpenVP.Server -c Release -- test tests/Room.openvp-test.json --env sim --junit results.xml
      - uses: actions/upload-artifact@v4
        if: always()
        with: { name: test-results, path: results.xml }
```

## Azure Pipelines

```yaml
trigger: [ main ]
pool: { vmImage: ubuntu-latest }
steps:
  - task: UseDotNet@2
    inputs: { packageType: sdk, version: '8.0.x' }
  - script: git clone --depth 1 https://github.com/qureshiumar1983-eng/openVirtualProcessor.git $(Agent.TempDirectory)/openvp
    displayName: Get OpenVP
  - script: >
      dotnet run --project $(Agent.TempDirectory)/openvp/src/OpenVP.Server -c Release --
      test tests/Room.openvp-test.json --env sim --junit $(Build.ArtifactStagingDirectory)/results.xml
    displayName: Test the program
  - task: PublishTestResults@2
    condition: always()
    inputs: { testResultsFormat: JUnit, testResultsFiles: '$(Build.ArtifactStagingDirectory)/results.xml' }
```

Both take the program from `"program"` in the suite; `--program` names another.

## In code

`TestSuite.Parse` gives the suite in `live` if it has that; `suite.In("sim")` changes it. For `sim`, make a `new Processor(folder, slots) { Isolated = true }` and call `SuiteEnvironments.SetUp` before loading the program. `TestSuiteValidator.ValidateFile` answers for both places, `Validate` for the one the suite is in.
