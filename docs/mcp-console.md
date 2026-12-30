# The rest of the console over MCP

An AI assistant can read what the web console shows about load, alerts, program history, files, schedules and backups. Each tool needs the same permission as the REST endpoint that does the same job, and an account limited to some slots only gets those slots.

| Tool | What it does | Permission |
|---|---|---|
| `get_metrics` | `view=now`: CPU, memory, threads, each slot's load and warnings. `view=history`: the same over `range`, at most 60 points. `view=uptime`: how long slots and devices were up, drops, latest outages | View |
| `list_alerts` | Active alerts and the latest earlier ones | View |
| `acknowledge_alert` | Marks one alert as seen | AlertAck |
| `program_versions` | What was loaded in a slot and when; with `a` and `b`, what differs between two versions (`loaded` is the program loaded now) | View |
| `read_slot_files` | Lists or reads NVRAM (`root=nvram`), User files (`user`) and the program's SIMPL+ source (`splus`) | View |
| `write_slot_file` | Saves a text file in NVRAM or User files | Files |
| `list_schedules` | Schedules, next times and latest runs | View |
| `backups` | `action=list`, or `action=run` to make one now | Admin |
| `get_support_bundle` | Lists the files of a slot's support bundle, or reads one | Debug |

Slot settings are read with `get_slot`.

## Limits

- Text comes in parts of 20,000 characters (`maxChars`, at most 100,000). Ask for the next part with `offset` = `nextOffset`.
- The console's file limits apply: text files up to 2 MB, SIMPL+ source up to 1 MB, nothing outside the NVRAM and User folders. Lists stop at 500 items and say how many there are.
- `write_slot_file` replaces a file only with the `tag` from reading it. If the file changed since, nothing is saved. The earlier content stays in the trash for 24 hours.
- `write_slot_file` is refused in a locked slot. It and `acknowledge_alert` follow the "Allow AI testing (MCP)" rule: with `OpenVP:McpRequireTestSlot`, and always through the hub, the slot must be marked.
- Writes, acknowledgements, backups and bundles are in the activity feed, marked "(MCP)".
- With `OpenVP:Alerts=false` there are no alerts, uptime or metrics history.

## Not over MCP

Users, tokens, keys, alert channels, changing slot settings (including the AI testing box), changing schedules, muting alerts, restoring or downloading backups, and deleting files. Do these in the console. The support bundle never holds program, NVRAM or User files here; add them when you download the zip in the console.

NVRAM files, logs and traces can hold device passwords, and anyone with View can read NVRAM, in the console as over MCP. The tools tell the assistant not to repeat passwords, but that is a request, not a lock.
