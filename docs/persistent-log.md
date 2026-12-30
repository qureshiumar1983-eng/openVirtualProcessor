# Persistent log

The log in the console and `read_log` is the latest 5,000 lines, in memory, gone after a restart. OpenVP also keeps every line on disk and can search it: by text or regular expression, level, slot and time, over days, and it can say which messages the log is full of. It is on unless you set `OpenVP:LogStore=false`.

- **Console:** the slot's log, **Full page**, then the **History** tab (`log.html?slot=1&tab=history`). **What's noisy** counts messages that differ only in their numbers; click one to see its lines.
- **MCP:** `summarize_log` and `query_log`. Both only need View.
- **REST:** below.

An account or API token that is limited to some slots only finds lines of those slots, and none of OpenVP's own (slot 0), the same as in the live log.

## What is stored, and where

One JSON object per line, in `data/logs/log-YYYYMMDD-N.jsonl`. The date is the UTC day and N is the number of the file's first line.

```json
{"seq":4711,"time":"2026-03-10T14:02:11.52+01:00","slot":2,"level":"Error","message":"Projector timeout","detail":"at …","program":true}
```

- `seq` goes up by one per line and carries on after a restart. `slot` is left out for 0, which is OpenVP itself.
- `program` is there when the program wrote the line itself, not OpenVP.
- A message is cut at 8,192 characters and a detail (stack trace) at 16,384; the end says how much is missing.

## Settings

An Admin can change these at the bottom of the History tab (days and total size) or with `PUT /api/log/settings`. What is set there is saved in `data/log-store.json` and wins over the configuration. A change works at once: files that no longer fit are deleted.

| Configuration | REST | Default | |
|---|---|---|---|
| `OpenVP:LogStore` | | `true` | `false`: nothing is written or searched; the live log still works |
| `OpenVP:LogMaxFileMB` | `maxFileMB` | 10 | A new file starts at this size (and every day). Never more than a quarter of the total |
| `OpenVP:LogMaxTotalMB` | `maxTotalMB` | 200 | The oldest files go when all of them together would pass this |
| `OpenVP:LogRetentionDays` | `retentionDays` | 30 | Older files go, checked every hour |
| `OpenVP:LogQueueLimit` | `queueLimit` | 10,000 | Lines that may wait to be written (and at most 16 million characters) |

A line waits at most 250 ms so several go in one write; errors go at once. After the disk refused a write, OpenVP tries again every 5 seconds. Values out of range are reported at start-up and not used.

These settings are about this computer's disk, so exports, backups and Git sync leave them out.

The newest file always stays, even when it is older than `RetentionDays`. Delete it by hand if it has to go.

## Logging never waits for the disk

A slot only puts the line in a queue in memory; a thread of its own writes it. If the disk is full or too slow and the queue fills up, new lines are dropped and counted. When it works again, the log itself says how many are missing (a Warning in slot 0). The lines still show in the live log. If OpenVP is killed, or the power fails, the last moments may be missing; a line cut off halfway is skipped when reading.

## Searching

| | |
|---|---|
| `GET /api/log/search` | One page of lines: `{entries, nextCursor, more, partial, unreadable}` |
| `GET /api/log/summary` | The most frequent messages: `{lines, groups, otherLines, oldest, newest, partial, unreadable}` |
| `GET /api/log/status` | The settings, the oldest day, and whether lines are missing. Sizes and counts cover every slot, so an account limited to some slots doesn't get them; the folder and the disk's error text are for Admins |
| `PUT /api/log/settings` | Admin. Any of the settings above |

Search and summary take the same filters: `text`, `regex`, `matchCase`, `level`, `slot` (`slot=1,2` or repeated; 0 is OpenVP itself), `from`, `to`, `program` (only what the program wrote) and `limit`. Search also takes `order` (`newest` or `oldest`) and `cursor`. A mistake is a 400 that says what is wrong.

- **Text** ignores case and looks in the message and the detail. A **regular expression** is stopped if it takes longer than 250 ms on one line.
- **Level** is that level or worse: Info, Notice, Warning, Error.
- **From** and **to** are `15m`, `2h`, `3d` (ago) or an ISO time.
- **Limit** is 1 to 1000 (100 lines, or 20 messages in a summary, when left out).
- **Cursor**: give `nextCursor` with the same filters for the next page. New lines don't shift the pages. Oldest first there is always a cursor, so you can come back later for only the new lines.
- A search stops after 5 seconds and gives what it found, marked *partial*, with a cursor to go on. A summary that stops counted only the newest lines, back to `oldest`.

A summary groups lines that differ only in their numbers, addresses and hex ids, such as `Retry # to #:# failed`, with the count, the first and last time and an example. In a log with more than 5,000 different messages, ones seen once may be left out of the groups; they are still in the total.

## Passwords in the log

OpenVP stores log lines **as they were logged**. It has always shown them that way in the console and to `read_log`, and anyone who may view a slot can read its log. If a program prints a device password, the password is now also **in the files on disk**, for as long as they are kept. OpenVP doesn't look for passwords or blank them out, because it can't do that reliably. So:

- On Linux and macOS only the account OpenVP runs as can read the files (`0600`) and the folder. On Windows they have the permissions of the data folder.
- Treat `data/logs` like a password file when you copy or send it. Backups, exports and Git sync don't include it.
- If a program prints secrets, fix the program, then delete the files in `data/logs`. OpenVP starts a new one (stop OpenVP first on Windows).
