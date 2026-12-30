# Error codes in plain words

A projector says `ERR 04`. Somebody then has to find the manual to learn that the filter is clogged. With a decoder table OpenVP reads the reply itself and shows "Filter clogged. Clean the filter.", says who can do that, and raises an alert until the device says it is fine again.

**The console and MCP can't use it yet.** This is the engine (`OpenVP.Core.ErrorCodes`). Until the server is wired to it, nothing is decoded.

OpenVP only listens to what the device already answers to the program. It never asks a device anything. If the program never asks for the error status, there is nothing to decode.

## Where the codes come from

**From your device's manual.** Enter them yourself, and put the manual and page in `notes`. OpenVP has no codes for any manufacturer's own protocol: a guessed code would send somebody up a ladder for nothing. Two tables come with it, and can be copied but not changed:

- **PJLink class 1** (`pjlink-class1`), the public standard many projectors speak: the six error status digits (fan, lamp, temperature, cover, filter, other) and the replies ERR1 to ERR4 and ERRA. A 0 digit means "no error" or "this projector can't tell". The digits only arrive if the program sends `%1ERST ?`.
- **OpenVP's generic simulators** (`generic-simulators`): their `ERR`, for trying things out.

## A table

The codes below are made up. Your tables are kept together in `data/error-tables.json` (`{ "tables": [ … ] }`), and every slot can use them.

```json
{
  "id": "example-projector",
  "name": "Example projector",
  "deviceKind": "projector",
  "maker": "Example",
  "model": "X1, X2",
  "notes": "User manual rev. C, page 61",
  "terminators": ["\\r"],
  "clearedBy": [{ "match": "ERR 00" }],
  "rules": [
    {
      "code": "ERR 04", "match": "ERR 04",
      "title": "Filter clogged", "meaning": "Too little air gets through.", "action": "Clean the filter.",
      "audience": "user", "severity": "warning"
    },
    {
      "code": "LAMP {1}", "match": "^LAMP(\\d) FAIL$", "regex": true,
      "title": "Lamp {1} failed", "action": "Replace lamp {1}.",
      "audience": "technician", "severity": "critical",
      "clearedBy": [{ "match": "^LAMP(\\d) OK$", "regex": true }]
    }
  ]
}
```

- **match**: the whole reply, or with `regex` a .NET regular expression. `ignoreCase` is off unless you set it. Blanks and line ends around the reply don't count. In a literal, `\r \n \t \0 \\ \xNN` work (in a JSON file the backslash is doubled).
- **{1}** is what the first group of the regular expression caught. It works in the code, title, meaning and action.
- **fallback**: use this rule only when no other fits, for "any other error number". Otherwise every rule that fits counts, so one reply can report two faults.
- **clearedBy** in a rule: the replies that mean *this* fault is gone. If the expression catches something, only faults that caught the same text go: `LAMP2 OK` doesn't clear lamp 1. For the whole table: replies that mean "no fault at all".
- With no `clearedBy` anywhere the reply is a **one-off**: it is noted, but never shown as an active fault, because nothing would ever end it.
- **audience** is `user` or `technician` (the default). **severity** is `info`, `warning` (the default) or `critical`. **alert**: `false` lists the fault without an alert.
- **terminators** end a reply; there can be several, and without the field they are `\r` and `\n`. An empty list means every piece that arrives is a whole reply. A single port can have its own.

A table is checked before it is saved, and you get everything that is wrong at once. Up to 200 tables, 500 rules each.

**Try it** decodes text you paste, also with a table you haven't saved, and touches nothing live. It shows what each reply means, what it clears, and what would be active at the end.

## Choosing a table for a device

In a slot, choose the COM port (`IP-ID-11/Slot-08/COM-01`, or `COM-01` if only one port has that name) or the address the program connects to (`192.168.1.50:4352`, or only the host for any port), and a table. A port or address has one table. This is saved in `devices/errortables.json` in the slot's folder, so snapshots include it. A slot with nothing chosen isn't followed at all.

A reply may arrive in pieces, and one piece may hold several replies; connections aren't mixed. Text typed in the COM terminal, sent over MCP or by a test suite isn't decoded, because the device didn't say it. A device simulator on a COM port is, and the alert says it was a simulator.

## Faults and alerts

- The same code is the same fault: repeats are counted, not listed again. Per device, up to 100 active faults and the last 200 there were.
- A new fault raises an alert of the kind `device.fault`, resolved when the device says the fault is gone. An alert stays at least 30 seconds, so a fault that comes and goes doesn't flood the history. A one-off is raised at most once a minute.
- The rule that comes with OpenVP sends warnings and worse, so `info` faults are only listed.
- Stopping the program doesn't end a fault: the filter is still clogged. If a device never says a fault is gone, clear it by hand. It comes back if the device reports it again.
- Changing the table, or the port, starts that device afresh.
- Faults are kept in memory. After OpenVP restarts they show again when the device reports them again. The alert history stays.

## When nothing shows

- *Text arrives, but no whole reply*: the terminators are wrong.
- *The regular expression takes too long*: a rule that ran into the 100 ms limit three times is left out until the table is saved again or OpenVP restarts. The other rules go on.
- Replies longer than 4,096 characters are skipped and counted. If a port receives faster than it can be decoded, text is dropped and counted; the program itself is never held up.
- Only traffic OpenVP can see is decoded: the ports and sockets on the slot's Devices page.
