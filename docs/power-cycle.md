# Restart a stuck device

Takes the power of a device away for a moment through something that can be switched: an outlet with a network connection, a network port that powers the device, or a relay of the room's program. An integrator writes down how, per device. A person confirms each restart. Then OpenVP looks whether the [watched device](device-watch.md) answers again.

**This hasn't been tried with real outlets or switches**, only against test listeners. OpenVP knows no makers or models: what is sent comes from the manual of your outlet. Test each device while you stand next to it.

In the console: **Tools → Devices → Restart a device** (`/devices.html?slot=1#power`).

## Set it up

1. An Admin lists the **outlet addresses**: an IP address, one with a port, or a network of /16 or smaller. Only private addresses are accepted (10.x, 172.16 to 172.31, 192.168.x, fc00::/7, but not a cloud computer's metadata address), and never this computer, whose own requests OpenVP trusts. The list is empty at first, and then nothing is sent over the network. A name in an action is looked up each time, and every address it stands for has to be on the list. Redirects aren't followed.
2. An integrator **sets up a device**. Off and on each are one of:

| Kind | What it does | Counts as done when |
|---|---|---|
| `http` | One request: method, address, a header, a body | the answer has status 200 to 299 |
| `tcp` | Connects, sends a text, hangs up. No sign-in dialogue | it was sent, or the answer contains the text you expect |
| `signal` | Sets a control or signal of the program, or pulses it | the program has it and is running |

Leave out *on* when the outlet switches the power on by itself ("reboot").

Passwords: write `{password}` where it belongs, or give a user name for an HTTP sign-in (basic or digest). The password is kept in OpenVP's secret store, never in the slot's files, the log or an answer of the API. It belongs to the addresses it was entered for: change one of them and it has to be entered again. Over plain HTTP and TCP it crosses the network unencrypted.

The devices are in `devices/powercycle.json` in the slot's folder, so they go along with snapshots, exports and Git. The list of addresses doesn't. What came from another installation has to be looked at and saved again before it can be used ([confirmations](confirmations.md)).

## What it guards against

- A device marked **do not cycle** is never switched, by anyone.
- A projector gets a warning about its hot lamp, and is never restarted without a person.
- At least 5 minutes between two restarts of one device, and at most 1 to 10 in 24 hours (3 unless you change it). The count is written down before the power goes, so restarting OpenVP doesn't reset it. Nor does a computer clock that is wrong or gets set: how long ago something was is measured without it, and a time in the future counts as now.
- It is refused in a slot somebody else has locked, during a room check, reset, recording or debugging, and, unless you tick a box, while someone may be using the room: its own signal says so, its [calendar](meetings.md) has a meeting now or within 30 minutes, something in it is on, a source is chosen, there is a call, or a panel was touched in the last 15 minutes.
- By itself OpenVP takes no power at all in a room where nothing **confirmed** tells whether somebody is there ([self-healing](self-healing.md#what-holds-it-back) says how to confirm it). A person is only asked.
- Nothing is switched off when the command for *on* couldn't be sent: a wrong address, a missing password, a program that isn't running.
- Power that was taken is given back. If *on* fails, OpenVP raises the alert **A device was switched off and couldn't be switched on again** and goes on trying: often for 30 minutes, then every 10 minutes for as long as it takes. If OpenVP stops meanwhile, it switches the device on before it ends, or when it starts again.
- How to switch the device on is written down with the run (without the password), so this works even when the slot's files were lost or replaced. When nothing says how any more, the alert stays until a person says that the device **has power**.
- A slot whose device may be without power can't be imported into or rolled back to a snapshot. The answer names the device.
- If the answer to *off* got lost, *on* is sent all the same.

Don't put OpenVP's own power, or the network it needs to reach the outlet, on something it switches.

## The record

What was switched is in `power/runs.json` in the data folder, with a second copy in `power/runs.copy.json` that is used when the first can't be read. If neither can, OpenVP doesn't know which devices it left without power: it raises a critical alert and switches nothing. Look whether every device has power, then an Admin chooses **I have looked** in *Restart a device*. Both files are kept, renamed.

## How it ends

`back`: the watched device answers again. `unknown`: it has power, but nothing tells whether it works (no watched device, or a simulator answers in its place). `not-back`: it still doesn't answer. `failed`: switching didn't work. Each is in the activity feed.

## In a playbook

A step can do it: `"do": "power-cycle", "control": "Codec"`, or `"control": "@device"` for the device the fault is about. Its risk is `medium` or `high`, and it can be approved for `technician` and `automatic`, never for `user`. By itself it only runs as [self-healing](self-healing.md) allows.

## Permissions, REST and MCP

| Endpoint | Needs |
|---|---|
| `GET /api/slots/{n}/power-cycle` | View; how devices are switched only with Simulator |
| `POST`, `PUT …/{id}`, `DELETE …/{id}` | Simulator |
| `POST …/{id}/start` with `{ "confirm": true, "evenIfInUse": false }` | Operate |
| `POST …/{id}/on` | Operate |
| `POST …/{id}/has-power` with `{ "confirm": true }`: somebody has seen that it has power, so OpenVP stops trying | Operate |
| `POST /api/power-cycle/looked` with `{ "confirm": true }`: after the record got lost | Admin, all slots |
| `GET`, `PUT /api/power-cycle/allowed` | Admin, all slots |

Setting up and switching take [a person](room-model.md#who-is-a-person): the access key, API tokens and calls through the hub are refused. An AI assistant can read this with the `self_healing` tool and can't change or start any of it, also not as a playbook step.
