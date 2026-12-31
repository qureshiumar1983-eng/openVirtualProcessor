# Follow one press

Answers "I press it and nothing happens" and "why does it take so long?". One press of a panel, followed through everything it did, in one ordered view: the press, the program's logic, the text sent out of a COM port or socket, the device's answer, the feedback, and what changed on the panel. Each press has one ID, and is drawn as a sequence diagram with the same steps as a list below it.

## Using it

Open **Monitor → Flight recorder** and look for **Follow one press**.

- **Record the next press**, then touch the panel within a minute. It follows that press for 5 seconds (2 to 30 on the page) and shows it. It only listens, works with the flight recorder off, and stops by itself. The last 10 presses of a slot are kept in memory until OpenVP stops, never on disk.
- In a saved **capture**, each press in it is listed. Those the program didn't react to are marked.

**Copy as Mermaid** gives the diagram as text, **Copy as text** the steps with their signals. Both leave out what was sent, received and shown unless you tick the box, because it can hold passwords.

## Certain or likely

A full line is certain. A dashed one marked **likely** is only tied to the press by when it happened, and so is everything that follows from it.

| What | Known from | |
|---|---|---|
| The program took the press | the join's wiring, or the panel the runtime names as the source | certain |
| Logic in a SIMPL Windows or compiled program | the cause the runtime records with each change ([debugger-paths.md](debugger-paths.md)) | certain |
| Text sent from such a program | the same text was set on a signal just before | certain |
| Something changed on the panel | the changed signal is wired to that join | certain |
| Logic that acts after a delay | one of its inputs changed because of the press | likely |
| A device's answer | it came back on the same connection within 5 s | likely |
| Log lines, errors and text sent any other way | within 0.4 s of the step before | likely |
| Everything in a SIMPL# program after the press | the same: its code doesn't say why it does something | likely |

Left out: signals and texts that were already changing by themselves in the 30 seconds before the press (polling, clocks), and, once another control is used, everything that only time ties to this press.

A capture is read with the wiring of the program in the slot if that is still the same file. If not, only what the capture itself says is used, and a note says so.

## Limits

- 500 steps and 150 arrows a press. A press in a capture is followed for 10 seconds, or to the end of the capture.
- IR commands show for SIMPL# programs only; relays show as the signals that drive them.
- In a capture, a press on a device whose type doesn't look like a panel is taken for the device's own status and not listed.
- Panel labels need the panel's project loaded; otherwise controls are named by number.

## REST and MCP

Under `/api/slots/{n}`:

| | Needs | |
|---|---|---|
| `GET /presses` | View | whether it is waiting, and the last recorded presses |
| `POST /presses/record` `{"ipId":"03","waitSeconds":60,"followSeconds":5}` | Debug | wait for the next press; everything is optional |
| `DELETE /presses/record` | Debug | stop waiting |
| `GET /flight/{id}/presses` | Debug | the presses in a capture |
| `GET /presses/{id}?format=json\|text\|mermaid&data=&signals=` | Debug | one press, recorded or from a capture. `text` has what was sent unless `data=false`; `mermaid` only with `data=true` |

The MCP tool `follow_press` does the same with an `action`: `record`, `read` (with `waitMs`), `list` (with `captureId`) and `cancel`. Recording needs a slot marked for AI testing when that is required; reading doesn't.
