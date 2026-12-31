# Setup audit

What isn't set up yet, in every room with a program and for OpenVP itself: the most important first, why it matters, and how to set it up. There is no score.

**Monitor → Room health → Setup.** It only looks at what is there. It tests nothing and changes nothing.

## What it looks for

| | Matters | Counts as set up when |
|---|---|---|
| Disk space | a lot | more is free than the low-disk alert's limit (1 GB when that is off) |
| Daily backup | a lot | it is on, and the last one worked and is less than two days old |
| Alerts reach somebody | a lot | somebody is told when the program stops or keeps crashing, a watched device stops answering or a check fails, and the last message that way arrived. The OpenVP computer's own screen doesn't count |
| Certificate | a lot | https is off, or its certificate is good for three weeks or more |
| A check runs by itself | some | a schedule runs a [room check](room-checks.md) that is on |
| The last checks passed | some | the room is green. Only listed when there is a check |
| Crash policy | some | a crashed program is started again |
| Known-good version | some | the loaded version is the [known-good](last-known-good.md) one |
| Watched devices | some | at least one [device is watched](device-watch.md) |
| Runs for somebody | some | every trigger, schedule, self-healing and deploy knows for whom it runs. Those from before OpenVP kept that go on, whoever has left: look at each and save it again, and it runs for you |
| Room model | a little | there is a [room model](room-model.md) and a person confirmed all of it |
| Flight recorder | a little | it is [on](flight-recorder.md) |

The first ones are the same checks as in the [commissioning](commissioning.md) list. **Can't tell** means just that: it isn't known to be missing.

## One click

Where nothing in the room reacts, a button sets it up after you confirm: the flight recorder, starting a crashed program again (3 times in 10 minutes), the daily backup, a backup now, and a quiet check every night. Each is the ordinary setting, needs the same permission as on its own page, and is in the activity feed. Everything else has a link: who gets alerts, what a room model means and which version is good are for a person to say.

## OpenVP's own version

A site doesn't look on the internet for a newer OpenVP, so it can't say whether it is up to date; the page shows which one runs. The hub compares its sites and lists those behind the newest one it knows.

## On the hub

The [fleet health board](fleet-health.md) has **What isn't set up**: each thing with the number of rooms or sites that lack it and where, and **Setup incomplete** to show only those rooms. A site sends only names such as `nightly-check`; the words are the hub's own, and names it doesn't know are dropped. Sites that are offline, or whose OpenVP is too old to say, are counted as not known. A site looks again at most once a minute.

## REST and MCP

`GET /api/health/setup` (View; only the slots you may see). Over MCP, `get_room_health` with `setup: true`; on the hub, `get_fleet_health` has `setup`, and `only: setup`.
