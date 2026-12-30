# Waiting for whatever comes first

`wait_for_event` lets an AI assistant wait for the first of up to ten things in a slot, in one MCP call, and tells which one it was, when, and what happened just before. It only reads: it needs View and the slot, like `read_log`.

| `on` | Happens when | Options |
|---|---|---|
| `signal` | an expression is true: `Proj_On=1`, `Vol > 50% && !Mute`, `Room_On=1 for 2s` | `match` (needed), `onlyNew` |
| `log` | a line is logged | `match`, `regex`, `level` or worse |
| `exception` | the program throws one that nothing catches | `match`, `regex` |
| `tx`, `rx` | the program sends or receives text on a COM port or socket | `match` (`\r`, `\xNN` work), `regex`, `target`: `COM-01`, `socket:3` or `10.0.0.5:23` |
| `alert` | there is a new alert for the slot, or for OpenVP itself; not one that goes on or clears | `match`, `regex`, `level` or worse |
| `device` | a panel or device at an IP ID connects or disconnects | `target`: the IP ID, `state`: `online` or `offline`, `onlyNew` |
| `page` | a page or subpage of the loaded panel project shows (or, with no `match`, any change) | `match`: name or number, `target`: the panel's IP ID, `onlyNew` |

A device that is connected some other way than by IP ID, such as a projector on a COM port, has no `device` event. Watch it ([device watch](device-watch.md)) and wait for the alert `device.silent`.

## Missing nothing

1. Call it with only the slot. The answer is a `cursor`, at once.
2. Do something: `press_button`, `send_port_rx`.
3. Call it with `since` set to that cursor. Everything after the cursor counts, in the order it happened, even a pulse that was over long ago.
4. Every answer, also after a timeout, has a new `cursor`: go on from there.

```json
{"slot": 1, "since": "9fa2fda8-12-340-1798672500246", "timeoutMs": 10000,
 "conditions": [{"on": "rx", "target": "COM-01", "match": "PWR=1\\r"}, {"on": "signal", "match": "Proj_Fault=1"}, {"on": "exception"}]}
```

- `signal`, `device` and `page` also count when it was already so at the start or at the cursor (`already: true`). To wait for the next time, set `onlyNew`. Use it when you go on from an answer's cursor with the same condition.
- `for 2s` counts the time before the cursor too, so a wait can be split over several calls.
- Text on a port counts when it comes in pieces, also when the cursor falls between two pieces less than 0.2 s apart.
- One piece of text can hold two messages. The cursor is then after both; `first.text` has the whole piece.
- If one event meets several conditions, the others are in `also`.
- `gap` is there when something may have been missed, and says why.

## Limits

A call waits 20 seconds unless told otherwise, at most 120. At most 8 calls wait on one slot. A caller that hangs up ends its wait.

Nothing is recorded until the first call for a slot, and recording stops 15 minutes after the last one; a cursor from before that gives a `gap`. In memory only, per slot: the last 20,000 signal changes (shared with `trace_signals`) and, of each other kind, the last 2000 events or 500,000 characters. One text is cut at 4096 characters.

Loading a program again starts its signals over. A wait goes on through it.

## Being told without asking

A client that speaks MCP 2026-07-28 can keep a `subscriptions/listen` request open for these resources:

- `openvp://alerts`: a new alert (the same list as `list_alerts`)
- `openvp://slot/{n}/exceptions`: a new exception

`server/discover` says so. The client then gets `notifications/resources/updated` with the resource to read, at most one a second for each. The acknowledgement names the ones the account may see. A stream ends after 15 minutes, so that a removed account stops hearing; the client asks again. At most 20 streams at a time.

Older clients can't get these. `/mcp` keeps no sessions, so there is nowhere to send an unasked message, and OpenVP doesn't claim otherwise when they connect. They use `wait_for_event`. Whether an assistant does anything with a notification is up to its client. The [hub](hub.md) passes on `wait_for_event`, not the notifications.
