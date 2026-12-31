# Photos

Pictures that [playbook](playbooks.md) steps and [room guides](room-guide.md) show: which cable, which socket, which button. In the console: **Monitor → Fix a problem → Photos**, or the photos under a playbook in its editor. On a phone, **Take a photo** opens the camera, also over plain http.

A photo has a name (1 to 64 lower-case letters, digits and dashes), and a step asks for it with `"photo": "hdmi-cable"`. It is either for **every room** or for **one room**. A room shows its own photo before a shared one with the same name, so one playbook can show each room's own cable box. The page lists which steps use a photo, and which photos a step asks for that nobody has taken yet.

## What is kept

The page makes a photo smaller first (1600 pixels at most) and turns it the right way up. Whatever arrives, the server looks at the content, not the name, and keeps only the parts of a JPEG, PNG or WebP that draw the picture. The place and time, the camera, previews, comments, colour profiles, the film of a "live" photo and anything behind the end of the file are left out. The picture isn't decoded or looked at: a name, a password or a face **in** the picture stays there.

Not accepted: SVG, GIF, HEIC, moving pictures, a file that isn't complete.

## Who sees them

Everyone who may see the slot, and for a shared photo everyone who is signed in. Someone with a room's [QR code](room-help.md) gets the photo of the step they are at, those in the guide if it is shown there, and no other, whatever name they try.

## REST

`/api/photos` for every room, `/api/slots/{n}/photos` for one.

| Request | Needs | |
|---|---|---|
| `GET …/photos` | View | The photos with `usedBy`, those that are `missing`, and files that aren't used (`problems`) |
| `GET /api/slots/{n}/photos/{id}` | View | The photo this room shows for the id |
| `GET …/photos/{id}/image` | View | The picture. For a slot: its own, else the shared one |
| `PUT …/photos/{id}` | LoadProgram | The body is the picture. Replaces one with this id; `?isNew=1` refuses that with 409 |
| `PUT …/photos/{id}/caption` | LoadProgram | `{"caption": "The blue cable"}` |
| `DELETE …/photos/{id}` | LoadProgram | 409 while it is used, unless `?used=1` |

A photo that the page behind a QR code can show (in a guide that is shown there, a care task that is there, or a playbook while a room has a code) is only added, changed or deleted by [a person](room-model.md#who-is-a-person).

A shared photo takes an account for all slots; a room's own follows the slot lock. Over MCP, `list_playbooks` names the photos and the missing ones; there is no tool to add one.

## Limits and storage

A picture can be 5 MB, 24 million pixels and 8000 on a side; there can be 100 photos and 40 MB for every room, and the same for each slot. They are kept in `data/photos` and in `photos` in the slot's folder: `<id>.img` and `<id>.json` (caption, when, by whom). A file that isn't as OpenVP writes it is named on the page and never shown.

An export and a backup hold up to 200 MB of photos, the shared ones first; the import preview says how many didn't fit. Importing replaces photos with the same name and leaves the others. They aren't in Git or in a slot's snapshots.
