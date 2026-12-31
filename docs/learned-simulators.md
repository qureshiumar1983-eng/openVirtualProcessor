# Learned simulators

A simulator for the device you have, made from what it really said. OpenVP pairs each command the program sent with the answer that came back, turns what varies into rules, and shows what every rule rests on. You look it over, change it and switch it on. It knows no maker's protocol and learns only what the traffic shows.

In the console: **Devices > Simulators > Learn from traffic…**

## Where the traffic comes from

| | |
|---|---|
| A COM port or connection of the running program | COM ports keep their last 2000 pieces. Connections keep whole texts only while somebody has the Devices page open (or an assistant looks), so leave it open and use the room first |
| A [flight recorder](flight-recorder.md) capture | Reading one needs the Debug permission |
| A log you paste | One message per line: a time if there is one, `TX` or `RX` (or an arrow, "sent", "received"), then the text. Escapes, `<CR>` and hex bytes work, and so does what the COM terminal saves |

The more the room was used, the better: every source, volume up and down, on and off, and a question after each.

## What it finds

- **Commands and answers**, also when an answer comes in pieces, or several commands went out before the first answer.
- **Numbers.** `VOL 20` and `VOL 35` with answers of the same form become one rule, `VOL (\d+)\r`. A number that never varied stays as it is.
- **What the device remembers.** When `VOL?` gets different answers, the value becomes state, and OpenVP looks for the commands that change it: to a number in the command, to a fixed value (`PWR ON`), or by a step (`VOL UP`). Each channel has its own value when the command names one; only channels that were seen are answered.
- **Reply time**, the usual one. **Polling**: commands that come at an even pace. **Messages it sends by itself**, if they come evenly, and the greeting on a new connection.

Every rule has *sure*, *likely* or *check this*, how often it was seen, and examples. Commands that got no answer are listed, not made up.

## How good is it?

The rules are first made from the first 70% of the commands and tried on the rest. The score is how many answers were the same to the letter; one with another value in it counts as wrong. The simulator you get is then made from everything. With too little traffic there is no score, and it says so.

A high score says that the simulator does what the device did in this traffic, not that it knows the whole device.

## Passwords

What follows a password prompt, a word like `password=` or a login command is replaced, also where the same text comes back later. The simulator then accepts any password. **A password that nothing announces can't be recognised**, so look through the texts before you share a simulator.

## What it can't do

- Binary commands are learned as they were, byte by byte: no numbers, no checksums.
- One command that changes several values, a toggle, or an answer that depends on another value isn't worked out. The score shows it.
- Values that change on their own, like a temperature, keep their first value.

## REST and MCP

| | | |
|---|---|---|
| `GET /api/slots/{n}/simulators/learn` | View | the ports and captures with traffic |
| `POST /api/slots/{n}/simulators/learn` | Simulator | `port`, `captureId` (also needs Debug) or `log`, and `name`: the proposal in `simulator`, with `rules`, `heldBack`, `exchanges` and `notes`. Nothing is saved |

To save it, send `simulator` to `POST /api/slots/{n}/simulators`. It is switched off until somebody switches it on; for a connection, also add a [redirect](../README.md#device-simulators) from the device's address.

Over MCP, `learn_simulator` gives the same, with a summary of all exchanges. Give the assistant the device's protocol document: it can write rules from that and call the tool again with `rules` to test them on the same traffic.

In code: `SimLearner.Learn(TrafficLog)` and `SimLearner.Test(simulator, TrafficLog)` in `OpenVP.Core.Learning`.
