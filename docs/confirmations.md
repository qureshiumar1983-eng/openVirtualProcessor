# Confirmations and where they count

Some things OpenVP only does because a person here said yes to them. That yes doesn't travel: a file from somewhere else brings the item, not the approval.

| What | Without a yes from here |
|---|---|
| Roles and devices of the [room model](room-model.md) | They are suggestions |
| How a device's power is switched ([restart a device](power-cycle.md)) | Nobody can switch it |
| The modes of [Run without it](run-without-it.md) | They can't be switched on |
| The alternatives of [Route around it](route-around.md) | They aren't offered |
| Who the actions of a [playbook](playbooks.md) are approved for | Nobody may run them |
| [Commissioning](commissioning.md): sign-offs, decisions and what was seen | They are left out |
| A [room guide](room-guide.md) being shown on the help page | It isn't shown |
| The [known-good](last-known-good.md) mark | There is no mark |

Such an item says "Came with an import. Look at it again.", or the like, where it is shown. Confirm or save it, and it counts.

[Triggers](triggers.md) that run a script are off after every import, as before. An import also can't switch on **Allow AI testing**, or calling a slot's web scripts without signing in. If that is on here, it stays on.

## How it works

Each yes is signed: an HMAC-SHA256 over the whole item, with who and when, and its slot. The key is made by each installation, in `data/security/marks.key`, readable only by the account OpenVP runs as. It isn't in exports, backups, Git or support bundles. The signature is checked whenever the file is read, so it doesn't matter how a file got there. One that was changed by hand, or moved to another slot or device, doesn't count either. In a playbook the signature is a comment on the last line, so a playbook edited outside OpenVP has to be saved once in the console.

A backup, export or snapshot that this installation made after the update has its signatures, so restoring it here keeps every confirmation. On another computer, or in a new data folder, they have to be given again.

## The first start after the update

Confirmations from before have no signature. They are signed once, at the first start, in the slots and in their snapshots. This happens only while there is no key, and before anything can be imported. The key is saved last: if that start is interrupted, the next one begins again. From then on nothing is signed without a person. If the key is damaged, a new one is made and nothing is signed with it, so everything has to be confirmed again.

- What a file had already brought in before the update can't be told from what was confirmed here, and is signed too. If you imported a file you don't trust, look through the table above.
- Exports and backups made before the update have no signatures. Restoring one brings the items without their confirmations.
- Whoever can write to the data folder can delete the key, and with it make everything there count. Keep that folder private.

## What an import refuses

Files under `history/` in an export are only accepted at the places an export has them, and share links and incoming webhooks only in the encrypted part. A file with anything else there is refused as a whole, before anything is changed.

## Passwords and keys

A saved secret belongs to the scheme, host and port it was entered for: the headers and signing secret of [tickets](tickets.md), the keys of push targets, the hub's key, the passwords, tokens and signing secrets of alert channels and webhooks, and those for MQTT, outlets and single sign-on. When the address changes, by hand or by an import, the secret isn't sent and has to be entered again. Secrets from before the update belong to the address they were used with at the first start. Alert channels and webhooks don't follow redirects.
