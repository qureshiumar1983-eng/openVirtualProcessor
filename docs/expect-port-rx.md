# Checking a device's reply: expectPortRx

`expectPortTx` in a [test suite](test-suites.md) proves the program **sent** a command. `expectPortRx` proves the device **answered** it: it waits for a reply on a COM port or socket, says how long the reply took, and says whether it came from a real device.

It works in every suite, from the command line, `run_test_suite` or your own code. The MCP tool `expect_port_rx` does the same for an AI assistant, one reply at a time: `sinceMark` leaves out older replies and `replyToMark` (the `matchMark` from `expect_port_tx`) measures from that command.

```jsonc
{ "name": "Projector turns on", "steps": [
  { "press": "Projector On" },
  { "expectPortTx": "COM-01", "text": "PWR ON\\r" },
  { "expectPortRx": "COM-01", "text": "PWR=1\\r", "maxReplyMs": 500, "real": true } ] }
```

| Option | Default | |
|---|---|---|
| `text` | (required) | The reply. Escapes `\r \n \xNN` work |
| `regex` | `false` | `text` is a .NET regular expression |
| `ignoreCase` | `false` | Ignore upper and lower case |
| `timeoutMs` | 2000, or `maxReplyMs` if that is longer | How long to wait for the reply |
| `maxReplyMs` | | Fail if the reply took longer than this |
| `real` | `false` | Count only text from a real device connection |

The port is written as for `expectPortTx`: `COM-01`, `IP-ID-11/Slot-08/COM-01` or `socket:3`. The text is found also when it arrives in several pieces.

## Which replies count

Only what arrived since the test started (its setup steps included), and after:

- the last `expectPortRx` match on the port, so one reply can't pass twice
- the command the last `expectPortTx` on the port matched, so an old reply with the same text can't pass for the answer to a new command

A piece of traffic that held a match is used up as a whole. If a device sends two replies at once (`ACK\rPWR=1\r` in one packet), check both with one regular expression, not with two steps. `expectPortRx` doesn't use up anything `expectPortTx` looks for.

## Reply time

The time runs from the command that the last `expectPortTx` matched to the last piece of the reply. Without an `expectPortTx` since the last reply, it runs from the last thing the program sent on the port before the reply. Programs that poll should therefore have an `expectPortTx` first. The time is real time, also when `setClock` makes the slot's clock run faster.

It is always in the test's notes, with or without `maxReplyMs`:

```
note: COM-01 received PWR=1\r 48 ms after PWR ON\r, from the real device.
```

If `maxReplyMs` is given and the program had sent nothing before the reply, the step fails: there is nothing to measure from.

## Real or made up

A reply can come from a device, or from OpenVP itself. The note says which:

| From | Counts with `"real": true` |
|---|---|
| A socket to a device, or a client that connected to the program | yes |
| A COM port's serial device server (`comports.json`) or port bridge | yes |
| A [device simulator](../README.md#device-simulators) of any slot, on a COM port or a socket, also through a network redirect | no |
| `sendPortRx`, the `send_port_rx` tool, the COM terminal | no |

In the `sim` [environment](suite-environments.md) of a suite, `real` isn't looked at, so the same step works with simulators and in the room.

OpenVP knows its own simulators. A stand-in it doesn't know, such as another vendor's emulator on your network or on this computer, counts as real.

## When it fails

The failure says what came instead:

```
Projector COM 1 didn't receive PWR=1\r (waited 2000 ms).
expected: "PWR=1\r"   actual: "ERR 3\r (from sendPortRx)"
```

or `(nothing received on this port)`, or `(the port isn't open)`. With `"real": true`, a matching reply that was made up is named: *received PWR=1\r, but from a simulator, and only a real device's reply counts here*. A late reply says how late: *812 ms after PWR ON\r, more than the 500 ms allowed*.

## Sockets

OpenVP keeps only the last 30 pieces of a socket's traffic, 256 characters each, until something looks at sockets. The first `expectPortTx` or `expectPortRx` on a socket in a suite switches that to the full text, which stays on for 30 seconds after the last look. For a long first reply, put an `expectPortTx` for the command before it.

## In code

`OpenVP.Core.PortExpect.WaitAsync(slot.Io, source, new PortExpectation { ... })` does the waiting and matching for both directions. `PortTraffic.Find` gives the source.
