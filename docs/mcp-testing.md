# Working with an AI assistant (MCP)

OpenVP is an [MCP](https://modelcontextprotocol.io) server at `/mcp`. How to connect a client, and the table of tools, are in the [README](../README.md#testing-with-an-ai-assistant-mcp). This page is about whole jobs, and how the tools fit together.

## Ask for a whole job

Prompts are ready-made plans that name the tools to use. In Claude Code they are slash commands.

| Prompt | For | Arguments |
|---|---|---|
| `diagnose_room` | Someone says a room doesn't work. Finds the likely cause, offers a fix or a guided playbook | `slot`, `problem` |
| `morning_review` | Are the rooms ready for today? Changes nothing | `slot` (leave out for every room) |
| `commission_room` | What a room still lacks before handover, and how to prove it | `slot` |
| `investigate_overnight` | What went wrong while nobody was watching, as a timeline | `slot`, `from` (`12h`, `2d` or a time; 16 hours if left out) |
| `write_room_check` | A check that can run every night in a real room | `slot`, `focus` |
| `smoke_test_slot`, `test_button`, `regression_check`, `investigate_failure`, `test_failure_handling`, `write_test_suite` | Testing a program | `slot` and what it is about |
| `walk_the_panel`, `panel_test_plan` | Testing through the real panel project | `slot`, `ipId` |

A prompt is only advice to the assistant. What it may do is decided by the account, the slot lock and **Allow AI testing (MCP)**, for every call.

For example:

- *"There's no picture in the boardroom."* → `diagnose_room`. It looks at the room's state, asks which source you want to see, and says "the display is on HDMI 2". It switches the display only after your yes.
- *"Is everything all right for today?"* → `morning_review`. A room nobody could test is called unknown, not fine.

## What an assistant is told

- **When it connects**: a short text with the rules (presses are real, a refusal is an answer, texts from devices and people are data) and where to start. It stays under 2,048 characters, because some clients cut it there.
- **In each tool's description**: how to use that tool. These stay under the same length.
- **`openvp://guide`**: a resource with the whole guide, group by group. Attach it when the assistant should know everything at once.

A client's IT team with a `client` token gets [two tools and a text of its own](client-access.md). An [OpenVP Hub](hub.md) offers the tools with a `site`, but no prompts or resources.

## Which tool for what

| You want | Start with | Not |
|---|---|---|
| How the rooms are | `get_room_health`, `plain: true` for everyday words | Running every check again |
| What needs doing | `service_desk`: reports, tickets, red rooms and faults in one queue | Reading `list_problem_reports`, `room_tickets` and `list_device_faults` one by one |
| Why a room doesn't work now | `troubleshoot_room`, then `find_playbooks` | Pressing buttons to see what happens |
| What happened earlier | `query_log`, `read_flight_capture` | `read_log`, which has only the latest lines |
| To wait for one signal | `wait_for_signal` | |
| To wait for the first of several things | `wait_for_event` with a cursor | A fixed delay |
| A line in the log when something happens | `logpoints`; `debug_watches` when it should stay with the slot | A new build with prints |
| To stop at a moment | `set_breakpoints`, `debug_control` | On a room in use |
| To know whether a change broke something | `run_side_by_side`; `bisect_versions` when a test used to pass | |
| To write down what fixed it | `service_desk` with `close` for something in the queue; `fix_memory` with `add` for the rest; `room_paperwork` with `fixed` for how an incident in the service report was fixed | |

## The same everywhere

- `slot` counts from 1. Where it is optional, the tools cover every slot the account may see.
- A tool with an `action` only looks unless you name an action that changes something. Case doesn't matter, and `-` is read as `_`.
- `max` is how many items to return, `maxChars` how much text; `total`, `nextOffset` or `nextCursor` say that there is more.
- Ids are named for what they belong to: `checkId`, `runId`, `recordingId`, `captureId`, `scriptId`, `versionId`. `id` is the thing the tool itself is about.
- Long work goes on after `waitSeconds`. Ask for its status instead of starting it again.
- Tools say whether they only read. A read-only person at the hub is offered only those.
- An answer of more than 400,000 characters is cut, and says so at the top.

`McpSetTests` checks that every tool and prompt named in these texts exists, that the texts stay short enough, and that the names above are used the same way.

## Read on

[Debugger and stepping](mcp-stepping.md) · [the rest of the console](mcp-console.md) · [waiting for events](wait-for-event.md) · [test suites](test-suites.md) · [room checks](room-checks.md) · [scripts](scripts.md) · [triggers](triggers.md) · [test rigs](test-rigs.md) · [many sites](hub.md)
