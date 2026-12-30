# Evidence reports

A report turns one run of a room check or a test suite into a single HTML file to keep, print and sign: at commissioning, after a change, or when somebody asks whether the room was tested.

## Getting one

| From | How |
|---|---|
| Room health | **Results… → Report** for a run of a check, or **Reports…** for everything that ran in the room, also suites an assistant ran |
| The command line | `openvp test Room.openvp-test.json --program Room.cpz --report report.html` |
| MCP | `run_test_suite`, `run_room_check` and `get_health_run` return `report`, the address of the file on this OpenVP |
| REST | `GET /api/slots/{n}/reports` lists them, `GET /api/slots/{n}/reports/{id}` downloads one. Both need View on the slot |

## What is in it

- the verdict (passed, failed, or not tested to the end) and why
- the room, the program with its file name and SHA-256, OpenVP's version, when it ran and who ran it
- every test, those that didn't pass first, with each step: what was done, what was expected, what came back and how long it took
- how fast devices replied (`expectPortRx`), and whether a reply came from a real device or a simulator
- for a test that didn't pass: its last log lines, the errors the program threw and the last 100 signal changes
- pictures of the panel, where the suite has `screenshot` steps
- the clean-up steps, and a warning when one failed
- **Tested by** and **Accepted by** with name, date and signature, and notes

The file has no scripts and loads nothing from anywhere. Type the names in before printing, or sign on paper. A browser doesn't save what is typed in the file, so print it to PDF to keep a signed copy. The signature is a line to sign on, not a digital signature: the file can be changed by whoever has it.

## Pictures

`{ "screenshot": "After power on", "page": "Main" }` takes a picture of the slot's panel project, or of the generated panel when there is none; `ipId` picks one of several. The step checks nothing and never fails. When no picture can be taken, the test has a note saying why:

- OpenVP needs Chrome, Edge or Chromium on its computer (the same as `panel_screenshot`)
- a room check opens the panel as the OpenVP computer itself, so it can't when that computer has to sign in too, and it doesn't take pictures of CH5 projects. A suite run over MCP uses the caller's sign-in and can do both
- `openvp test` has no panel to show

A run keeps at most 12 pictures and 8 MB of them.

## Passwords

Before a report is kept, OpenVP takes out what its bug reports take out: passwords and keys written as `password=…`, addresses, e-mail addresses, the names of the computer and its user, and folders of file paths. It also hides the values of controls and signals whose name says they are secret (password, passcode, PIN, token, …) wherever those values turn up.

It can't recognize a password in other text, such as a login sent to a device, nor anything that can be read in a picture. Read a report before you send it to anyone.

## Where they are kept

In `data/reports/slotNN/`, readable only by the account OpenVP runs as (on Windows, the permissions of the data folder). Each slot keeps its newest 50 and at most 100 MB; download the ones you need for longer. Exports and Git don't include them. A room check from which only the result is left still gives a report, without steps; so does a replay. A file is at most 16 MB. What doesn't fit is left out, and the report says so.

## For developers

`HtmlReport` (`src/OpenVP.Core/Reports/HtmlReport.cs`) writes such files for any feature. It takes plain text only and escapes it, stays within a size, and always has room for the sign-off:

```csharp
var html = new HtmlReport("Site visit", "Boardroom, 4 March 2026")
    .Verdict(ReportTone.Good, "Ready", "Everything on the list was done.")
    .Facts(("Program", "Boardroom"), ("Visited by", "Sam"))
    .Heading("Devices")
    .Table(["Device", "State"], devices.Select(d => (IReadOnlyList<ReportCell>)[d.Name, new("Online", Badge: ReportTone.Good)]))
    .Picture(png, "The rack")
    .SignOff("The work was done as described.", "Engineer", "Customer")
    .Build();
```

`EvidenceReport.Of(...)` makes the evidence of a run, `ReportStore` keeps it, and `SecretWords.Clean` takes passwords out of text. Clean a text before you give it to `HtmlReport`, which only escapes.
