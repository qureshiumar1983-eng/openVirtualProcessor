# Tickets with evidence

When a room keeps failing its [room checks](room-checks.md), OpenVP can open a ticket: which room, what is wrong in plain words, the evidence, and what to do. It adds to the ticket while the room goes on failing and resolves it when the checks pass again. Off until you turn it on, under **Monitor → Alerts → Tickets**.

OpenVP only looks at results for this. It never runs a check or touches a room because of a ticket.

## When

- **Opened** when one check of a room failed a number of times in a row (2, unless you change it; 1 to 20). A run that couldn't be done (amber) doesn't count either way.
- **Updated** at every further failure, of that check or another one in the room.
- **Resolved** when every check that failed has passed. If a check was switched off or deleted instead, the ticket ends too and says that nobody knows if the room works.
- A room has at most one open ticket. If it fails again after that, it gets a new one, after the same number of failures.

A run an AI assistant started never opens or updates a ticket, because work on a check makes it fail often. If it passes, it does count.

You can't close a ticket in OpenVP. Closing it in your ticket system doesn't tell OpenVP, which goes on sending updates until the check passes.

## Where it goes

**Through your alert channels.** An open ticket is an alert of the kind `ticket.open` (a warning), with the ticket, the evidence and the guided fix. Your [rules](../README.md) decide whether it goes to email, Teams, Slack and the others, and it ends when the ticket is resolved. The failed check still raises its own `check.failed` alert; a rule for only one of the two avoids hearing it twice.

**To a ticket system**, as a JSON request to one address, if you enter one.

- Without a template, each event is a `POST` of the body below.
- What fails is tried again after 10 s, 30 s, 2, 10 and 30 minutes, then every hour, at most 30 times, also after a restart. An answer from 300 to 499 (except 408 and 429) is final: OpenVP says so on the page and in the activity feed, and tries again at the next change, when the settings are saved, or with **Send again**. Redirects aren't followed. The address may be on your own network, but link-local and cloud metadata addresses are refused. OpenVP connects directly, without a proxy.
- Updates go out at most once an hour (0 to 10080 minutes); the newest state is sent. A note from an assistant and the end don't wait.
- The new ticket's number is read from the answer, from the field `id` unless you name another one (`result.number`), and kept with the ticket. Everything after that can use it. A number starts with a letter or digit and has at most 100 letters, digits, `_ . : # -`.
- The headers' values and the signing secret belong to the scheme, host and port they were entered for. After a change of those nothing is sent until you enter them again, or remove them.
- Of an answer OpenVP keeps only the ticket's number, and shows only the status.
- If you change the address, tickets that are open are opened again there, and the old system hears nothing more.

**Duplicates.** OpenVP never opens a second ticket for a room by itself. But when the ticket system made a ticket and its answer got lost, the next try can make another one, unless the receiver looks at `ticket` (also in the header `X-OpenVP-Ticket`), which is the same in every try. If the room recovers before opening was ever confirmed, nothing more is sent; the page shows the last error, so look whether a ticket is there.

### The standard body

```json
{
  "event": "ticket.open",
  "time": "2026-03-04T03:31:10.0000000+00:00",
  "ticket": "5f0c1b2a3d4e",
  "externalId": null,
  "status": "open",
  "title": "Boardroom: The display didn't turn on.",
  "text": "Room: Boardroom (slot 1)\nWhat is wrong: The display didn't turn on.\n...",
  "room": "Boardroom",
  "slot": 1,
  "program": "Boardroom",
  "reason": "The display didn't turn on.",
  "failures": 2,
  "firstFailed": "2026-03-03T03:31:02.0000000+00:00",
  "lastFailed": "2026-03-04T03:31:09.0000000+00:00",
  "checks": [{ "id": "0a1b2c3d4e", "name": "Every night", "kind": "suite" }],
  "evidence": {
    "runs": [{ "id": "a1b2c3d4e5f6", "check": "Every night", "time": "2026-03-04T03:31:09.0000000+00:00", "report": "http://openvp.local:8080/api/slots/1/reports/a1b2c3d4e5f6" }],
    "flightCapture": null,
    "problemReports": []
  },
  "nextStep": "Go through the steps for “The display is dark or has no signal”, then check the room again.",
  "playbook": { "id": "no-picture", "title": "The display is dark or has no signal" },
  "likelyCause": null,
  "resolution": null,
  "host": "AV-SERVER"
}
```

| | |
|---|---|
| `event` | `ticket.open`, `ticket.update`, `ticket.resolve`, or `ticket.test` for the test button |
| `externalId` | your system's number, once it gave one |
| `text` | everything in sentences, for a description or a note |
| `evidence.runs` | the last 20 failed runs. `report` is the [evidence report](evidence-reports.md); opening it takes an account on this OpenVP. It is only a path until the console's address is filled in under **Alerts → Rules → Defaults** |
| `evidence.flightCapture` | the id of a [flight recorder](flight-recorder.md) capture made when the ticket was opened, if the recorder was on for the slot |
| `evidence.problemReports` | ids of open [problem reports](problem-reports.md) from people in the room |
| `nextStep`, `playbook` | the [next step](next-step.md) and the guided fix that fits, if one does |
| `likelyCause` | `text`, `by`, `time`, `aiWritten` (always `true`) and a `label` that says so |
| `resolution` | how it ended, with `ticket.resolve` |

### Signature and headers

With a signing secret every request has `X-OpenVP-Timestamp` and `X-OpenVP-Signature: sha256=` followed by the HMAC-SHA256 of `timestamp + "." + body` as hex, like the other webhooks. You can add up to 10 headers of your own, for example `Authorization`. The address, the secret and the headers' values are kept with OpenVP's other secrets and never shown again. Use `https` for anything outside your own network.

### Templates

If your system wants another body, address or method, write a request for `open`, `update` or `resolve`:

```json
{
  "open": { "method": "POST", "path": "/tickets", "body": { "subject": "{{title}}", "details": "{{text}}" } },
  "update": { "method": "PUT", "path": "/tickets/{{externalId}}", "body": { "details": "{{text}}" } }
}
```

`path` is added to the address. The names you can use in a body are `event`, `ticket`, `externalId`, `status`, `title` (at most 100 characters), `text`, `room`, `slot`, `program`, `reason`, `failures`, `firstFailed`, `lastFailed`, `check`, `report`, `run`, `capture`, `playbook`, `playbookId`, `nextStep`, `likelyCause`, `resolution`, `host` and `time`. A value that is only `"{{slot}}"` becomes a number, or `null` when there is nothing. **Preview** shows the three requests with an invented ticket. **Send a test** really sends the `open` request once, so a real test ticket may appear in your system; OpenVP forgets it.

### ConnectWise: an untested example

[tickets-connectwise-example.json](tickets-connectwise-example.json) shows templates in the shape of ConnectWise PSA's tickets. **It is an example only. It has never been tried with a real ConnectWise system**, and OpenVP has no ConnectWise integration. Check every address, field and header against ConnectWise's own documentation, fill in your board and company, and try it where a wrong ticket does no harm. Its resolve request only adds a note; it doesn't close the ticket.

## A likely cause from an AI assistant

Over MCP, `room_tickets` lists tickets, reads one with its evidence, and can write what the cause probably is. The note is always shown and sent as "Likely cause, written by an AI assistant and not checked by a person", replaces the one before, and goes to the ticket system. What looks like a password or an address is taken out first. It needs the AlertAck permission, follows the rule for [test slots](../README.md#testing-with-an-ai-assistant-mcp), and is in the activity feed. The assistant can't open, resolve or resend a ticket, or see the settings.

## REST

| | Needs | |
|---|---|---|
| `GET /api/tickets?status=&max=` | View | Tickets of the slots you may use. `status` is `open`, `resolved` or `all` (the default) |
| `GET /api/slots/{n}/tickets/{id}` | View | One with its evidence |
| `POST /api/slots/{n}/tickets/{id}/send` | AlertAck | Try again now |
| `GET`, `PUT /api/tickets/settings` | Admin, all slots | `enabled`, `afterFailures`, `slots` (empty: all), `updateMinutes`, `idField`, `requests`, `address`, `secret`, `headers` (`{"Authorization": "..."}`). What you leave out stays; an empty value removes it, and `null` removes a request |
| `GET /api/tickets/preview` | Admin, all slots | The three requests with an invented ticket |
| `POST /api/tickets/test` | Admin, all slots | Sends a test ticket |

## Where it is kept

The settings are in `data/tickets.json` and go along with exports and Git, without the secrets. The tickets are in `data/history/tickets/tickets.json`, the last 500, readable only by the account OpenVP runs as (on Linux and macOS), and only in an export that includes history. If you import history and secrets on a second computer while the first still runs, both send changes to the same tickets; turn tickets off on one of them. If the file is damaged, OpenVP keeps a copy, says so on the page and starts again, and a room that still fails gets a new ticket.
