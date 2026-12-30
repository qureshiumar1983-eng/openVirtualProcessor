# Persistent log

The slot log used to live only in memory: the last 5,000 lines, gone after a restart. The log store keeps every line on disk and can search it: by text or regular expression, level, slot and time, over days, and it can say which messages the log is full of.

**The console and MCP can't use it yet.** This is the engine (`OpenVP.Core.Logs.LogStore`). Until the server is wired to it, nothing is written, and `read_log` and the console still show the lines in memory.

## What is stored, and where

One JSON object per line, in `data/logs/log-YYYYMMDD-N.jsonl`. The date is the UTC day and N is the number of the file's first line.

```json
{"seq":4711,"time":"2026-03-10T14:02:11.52+01:00","slot":2,"level":"Error","message":"Projector timeout","detail":"at …","program":true}
```

- `seq` goes up by one per line and carries on after a restart. `slot` is left out for 0, which is OpenVP itself.
- `program` is there when the program wrote the line itself, not OpenVP.
- A message is cut at 8,192 characters and a detail (stack trace) at 16,384; the end says how much is missing.

## Settings

`LogStoreOptions`, which can change while it runs:

| Option | Default | |
|---|---|---|
| `MaxFileBytes` | 10 MB | A new file starts at this size (and every day). Never more than a quarter of `MaxTotalBytes` |
| `MaxTotalBytes` | 200 MB | The oldest files go when all of them together would pass this |
| `RetentionDays` | 30 | Older files go, checked every hour |
| `QueueLimit` | 10,000 | Lines that may wait to be written (and at most 16 million characters) |
| `WriteDelay` | 250 ms | How long a line may wait so several go in one write. Errors go at once |
| `RetryDelay` | 5 s | How long to wait after the disk refused a write |

The newest file always stays, even when it is older than `RetentionDays`. Delete it by hand if it has to go.

## Logging never waits for the disk

A slot only puts the line in a queue in memory; a thread of its own writes it. If the disk is full or too slow and the queue fills up, new lines are dropped and counted. When it works again, the log itself says how many are missing (a Warning in slot 0). The lines still show in the live log. If OpenVP is killed, or the power fails, the last moments may be missing; a line cut off halfway is skipped when reading.

## Searching

`Search` gives one page, newest first unless you ask for oldest first, including lines that aren't on disk yet.

- **Text** ignores case and looks in the message and the detail. As a **regular expression** it is stopped if it takes longer than 250 ms on one line.
- **Level** is that level or worse: Info, Notice, Warning, Error.
- **From** and **to** are times. `LogQuery.ParseTime` reads `15m`, `2h`, `3d` (ago) or an ISO time.
- **Cursor**: each page gives the cursor for the next one. New lines don't shift the pages. Oldest first there is always a cursor, so you can come back later for only the new lines.
- A search stops after 5 seconds (settable) and gives what it found, marked *partial*, with a cursor to go on.

`Summarize` takes the same filters and groups lines that differ only in their numbers, addresses and hex ids: `Retry # to #:# failed`, with the count, the first and last time and an example. The most frequent come first. In a log with more than 5,000 different messages, ones seen once may be left out of the groups; they are still in the total.

## Passwords in the log

OpenVP stores log lines **as they were logged**. It has always shown them that way in the console and to `read_log`, and anyone who may view a slot can read its log. If a program prints a device password, the password is now also **in the files on disk**, for as long as they are kept. OpenVP doesn't look for passwords or blank them out, because it can't do that reliably. So:

- On Linux and macOS only the account OpenVP runs as can read the files (`0600`) and the folder. On Windows they have the permissions of the data folder.
- Treat `data/logs` like a password file when you copy or send it. Backups, exports and Git sync don't include it.
- If a program prints secrets, fix the program, then delete the files in `data/logs`. OpenVP starts a new one (stop OpenVP first on Windows).
