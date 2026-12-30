# Last known good

When a slot's program keeps crashing, the [crash policy](../README.md#autostart-and-crash-policy) can restart it or leave it stopped. With this option a slot can do one more thing: go back, once, to the last version of the program that passed its room check.

## The known-good version

Each slot has at most one. The newest mark counts, and a version gets it in one of two ways:

- **A [room check](room-checks.md) goes green** (or a replayed recording does) while exactly that version is loaded. OpenVP keeps when, which check, its result and who started it.
- **A person marks it**, with an optional note.

A green check doesn't mark the version while another check of the slot that is switched on is still red. Red and amber results don't take a mark away.

A check only marks a version when OpenVP can prove which one was loaded. It doesn't mark when:

- the program was loaded from somewhere other than the slot's own copy in `data/uploads`
- its files changed after it was loaded, or another program was loaded during the check
- the files aren't one of the versions OpenVP keeps for the slot

The slot log then says why. The limit on how many versions a slot keeps doesn't delete the known-good version. Deleting it by hand does, and the mark goes with it.

## Going back

Off by default. It is part of the crash policy (`fallBackToKnownGood`) and only works with "restart up to N times in M minutes". When those restarts are used up:

1. OpenVP writes down which version was running, and a snapshot of the slot is saved (program, NVRAM and User files).
2. The known-good version is loaded and started.
3. An alert says so: *Slot 3 went back to version “Boardroom” (1a2b3c4) from 2026-03-04 after 5 crashes*.

Only the program changes. NVRAM and User files stay as the crashing version left them.

The slot stays stopped instead, and the log and the alert say why, when:

- no version is marked, or its files are gone or damaged
- the version that is crashing *is* the known-good one. OpenVP doesn't look for an older one
- OpenVP can't tell which version is crashing
- the slot is locked, by anyone. Unlocking it later doesn't make it go back
- what was running couldn't be saved first

It happens once. If the known-good version crashes too, or doesn't load or start, the slot stays stopped, with no more restarts.

A program that fails to load or start is not a crash, as before. That includes a restart that fails: the slot stays in Error and doesn't go back.

## Afterwards

The alert (**crash.fallback**, a warning) stays up, also after OpenVP restarts, until someone acknowledges it or loads another program into the slot. Restarting the same program or passing a check doesn't clear it. Until then, any crash leaves the slot stopped. After it is acknowledged, the crash policy works as usual again.

To undo it, choose **Undo…** in the message on the console, load the version that crashed again from **Program versions**, or roll back to the snapshot (that also brings back NVRAM and User files). That version is kept, whatever the limit, until another program is loaded. If it crashes its way through the restarts again, that is a new round and the slot goes back again.

A program that was loaded from a path isn't watched for changes any more after the slot went back, or auto-reload would bring the crashing file back. Load it from its path again when it is fixed.

## Console, REST and MCP

- **Slot settings**: the checkbox *Then go back to the known-good version* under the crash policy, with what it would do now beside it.
- **Program versions**: the *known good* badge, **Mark known-good** and **Remove mark**.
- A message above the status board after a slot went back, with **Acknowledge** and **Undo…**.

| Method | Path | Permission | |
|---|---|---|---|
| GET | `/api/slots/{n}/known-good` | View | The mark, whether it would go back or why not, and the last time it did |
| POST | `/api/slots/{n}/known-good` | LoadProgram | Marks `{versionId, note}`, both optional; no id is the loaded version |
| DELETE | `/api/slots/{n}/known-good` | LoadProgram | Removes the mark |
| POST | `/api/slots/{n}/known-good/acknowledge` | AlertAck | Acknowledges that it went back, like the alert's own button |

The switch is `crash.fallBackToKnownGood` in `PUT /api/slots/{n}/settings`. The MCP tools are `get_known_good` and `mark_known_good`; an assistant can't acknowledge, because that is there for a person.

## Where it is kept

In `data/versions/slotNN/knowngood.json`: the mark and the last time the slot went back. A processor export that includes versions contains the file, but an import ignores it, because a check on another processor says nothing about this room.
