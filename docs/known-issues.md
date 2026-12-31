# Known issues

A fault that will take a while to repair can be shown in the room itself: what is broken, what to do meanwhile, and when it should be fixed. People then stop reporting it. OpenVP only shows the words; nothing in the room changes, and a room doesn't become green or red because of it.

## Where it shows

- **Room status** and **Room health**, under the room, also for a [client's IT team](client-access.md)
- **Report a problem**, above the choices
- the [page behind the room's QR code](room-help.md), if **Also on the page behind the room's QR code** is ticked
- `get_room_health` with `plain` over MCP

A room is on the status pages when it has a program or a room check.

## Making one

**Known issue…** is on a report under **Report a problem → Reports**, on an active alert, and on each room under **Monitor → Room health**. It takes the words of the report or the alert; read them before you save, because everyone who may see the room reads them. On the QR page and for a client's IT team, addresses and what looks like a signal name are replaced with "device".

| | |
|---|---|
| What is wrong | up to 120 characters |
| What to do meanwhile | up to 300 characters |
| What people notice | the symptom. New reports of the same symptom are added to the issue |
| Should be fixed by | a day. Once it has passed, the pages say that it takes longer |
| Show from, show until | for planned work, or something that ends by itself |
| Close it when every check of this room has passed again | off unless you tick it |

A room has at most 10 open or planned ones. The last 50 are kept.

## Reports of a known issue

A new report, or a thumbs down, with the same symptom is added to the issue. It is still saved with everything a [report](problem-reports.md) has. Its alert is only information (`info`), so the usual rules, which start at warnings, don't send it. The person is told that it is known. A report without a symptom, or with another one, is a normal report, so a second fault isn't hidden. Two different faults with the same symptom can't be told apart: look through the added reports before you close the issue.

## The end

- **Fixed…** closes it, with a note, and its reports too if you leave that ticked.
- At **Show until** it isn't shown any more, whether it is fixed or not.
- With closing by itself, it closes when the room is green and every [room check](room-checks.md) that is turned on has started and passed after the issue was opened. A check only proves what it tests, so this suits a fault that one of the checks finds. A room running with a [workaround](workarounds.md) is never green. The reports stay open.

**Open again** brings back a closed one.

## REST and MCP

| | | Needs |
|---|---|---|
| GET `/api/known-issues` | every room you may see, and the symptoms to choose from | View |
| GET `/api/slots/{n}/known-issues` | one room: `now` as people see it, and all `issues` with their reports | View |
| POST `/api/slots/{n}/known-issues`, PUT `.../{id}` | `title`, `workaround`, `symptom`, `expected` (`2026-03-31`), `start`, `end` (`2026-03-31T08:00`), `autoClose`, `helpPage`; a new one also `report` or `alert` with an id. With PUT, what you leave out stays and `""` takes it away | AlertAck |
| POST `.../{id}/close` | `{"note": "New lamp", "closeReports": true}` | AlertAck |
| POST `.../{id}/reopen` | | AlertAck |
| PUT, DELETE `.../{id}/reports/{report}` | adds a report, or takes it out | AlertAck |

Only [a person](room-model.md#who-is-a-person) can put one on the QR page, or change one that is there: the access key, an API token and an assistant are refused. They work in a locked slot, because nothing in the room changes.

Over MCP, `known_issues` lists, saves, closes and reopens them, under the test-slot rule.

They are kept in `data/history/known-issues/issues.json`, only in an export that includes history, and never in Git.
