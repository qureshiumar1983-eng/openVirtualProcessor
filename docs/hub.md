# OpenVP Hub

One MCP address for many OpenVP sites. Each site opens an outbound connection to the hub, an AI assistant connects to the hub only, and every tool call says which site it is for.

```
Claude ──https──► OpenVP Hub (/mcp) ◄──wss, opened by the site── OpenVP at site 1
                                    ◄──wss, opened by the site── OpenVP at site 2 … N
```

- [Why](#why) · [Setting it up](#setting-it-up) · [What the assistant sees](#what-the-assistant-sees) · [Who may do what](#who-may-do-what) · [How it works](#how-it-works) · [Settings](#settings) · [Limits](#limits) · [Acceptance tests](#acceptance-tests)

## Why

Each OpenVP serves its own MCP at `/mcp`. With 100 processors in 100 buildings that would mean 100 addresses reachable from the internet, 100 keys, and about 70 tools for each one in the assistant's context. The hub makes it one address, one sign-in per person and one set of tools.

Goals:

1. No port forwarding, fixed address or VPN at a site: only an outbound connection on 443.
2. The site is named on **every** call (`fleet_run` takes a list of them). There is no "connect to site X" that stays selected, because a forgotten selection presses buttons in the wrong building.
3. A site decides what the hub may do there. The hub can only narrow that, never widen it.
4. A new site can only read until someone at that site allows more.

Not in this version: relaying MCP prompts and resources, touch panels or the web console through the hub, and running several hubs as one.

## Setting it up

### 1. Run the hub

The hub is the same program as OpenVP, started with `hub`:

```bash
openvp hub --urls=http://127.0.0.1:8090 --Hub:PublicUrl=https://hub.example.com
# or, with the OpenVP image:
docker run -d --name openvp-hub --no-healthcheck -v openvp-hub:/app/hub-data -p 127.0.0.1:8090:8090 openvp:latest \
  hub --urls=http://0.0.0.0:8090 --Hub:PublicUrl=https://hub.example.com
```

(`--no-healthcheck` because the image's own check is for a processor. The hub answers `/healthz`.)

Put it behind something that provides HTTPS and passes WebSockets (Caddy, nginx, a cloud load balancer) and set `Hub:PublicUrl` to the address people use. Run **one** copy: sites hold a connection to it, so two copies behind a load balancer would each see only some of the sites. Back up `hub-data`.

The first start makes an admin key, prints it and saves it in `hub-data/admin-key.txt`. Open the hub's address in a browser and sign in with it.

### 2. Add a site

On the hub: **Sites**, **Add site**, give it a name (`Torys – 6th floor`). You get a code that works once, for 24 hours.

On that site's OpenVP: **Hub** (`/hub.html`), enter the hub's address and the code, choose what the hub may do, and **Connect**.

### 3. Add a person

On the hub: **People**, **Add person**: a name, their access, and which sites. You get their token once.

- **Claude Code:** `claude mcp add --transport http openvp-hub https://hub.example.com/mcp --header "Authorization: Bearer <token>"`
- **Claude on the web, desktop or phone:** add a custom connector with the address `https://hub.example.com/mcp`. A sign-in page asks for the token.

## What the assistant sees

- `list_sites`: every site this person may use, with online or last seen, the OpenVP version, the access they have there, and the programs in its slots.
- `get_fleet_health`: every room at every site this person may use, worst first ([Fleet health board](fleet-health.md)).
- `fleet_run`: a fresh health read, a room check or a test suite at many sites in one call ([Fleet runs](fleet-runs.md)).
- Every OpenVP tool, with a required `site` added: `read_log(site: "torys-6th-floor", slot: 1)`. `site` is the id or the exact name from `list_sites`. A near miss is an error, never a guess.
- Each answer starts with the site it came from.

The CIP device probe tools are left out: they need Admin at the site, which the hub never has. A read-only person is only offered tools that change nothing.

If the connection drops during a call, the answer says the site **may already have done it**, and to check before repeating. The hub never retries a call by itself.

## Who may do what

A call must pass all of these. The first two are checked by the hub and the rest by the site, whatever the hub says.

| Check | Where it is set |
|---|---|
| The person may use this site | Hub, People |
| A read-only person can't call a tool that changes something | Hub, People |
| The lower of the person's access and the site's limit: `read-only`, `operator`, `technician` or `programmer` | Site, Hub page (read-only until changed). Never `admin` |
| The slot is one the site shares with the hub | Site, Hub page (all, or a list) |
| To change anything in a room, the slot is ticked **Allow AI testing (MCP)** | Site, slot settings. Always required for the hub, even with `OpenVP:McpRequireTestSlot` off. Not for what only writes something down: the service desk, notes on reports, known issues, care tasks and what fixed a problem |
| The slot isn't locked | Site, as for everyone |

`technician` is for the [service desk](service-desk.md): assign, note and close, acknowledge alerts, tick off care tasks. It can load nothing.

`programmer` lets a person load programs, which is running code on that machine. Give it with care.

Every call is in the hub's audit log (who, site, tool, slot, result; not the arguments). The reads of a [fleet run](fleet-runs.md) are one line per site. Changes are also in the site's activity feed and audit log with the person's name.

## How it works

### Enrolling

`POST /site/enroll` `{code, instance, version}` returns `{siteId, name, key}`. The key is 256 random bits. The hub keeps its SHA-256 only; the site keeps it in its secret store. The key is tied to the site's instance id (`data/instance-id.txt`), so a copied data folder is noticed if the id differs. A new code for an existing site replaces its key when used. Deleting a site ends its connection at once.

The site refuses a hub address that isn't `https`, except on the same computer.

### The link

`GET /site/link` upgraded to a WebSocket, `Authorization: Bearer <key>`. JSON text frames, version 1:

| Frame | From | Fields |
|---|---|---|
| `hello` | site | `v`, `instance`, `version`, `scope`, `levels` (the access levels it knows), `slots`, `programs` |
| `welcome` | hub | `name` |
| `status` | site | `scope`, `levels`, `slots`, `programs`; every 20 s |
| `ok` | hub | answers `status` |
| `health` | site | `body`: a [health summary](fleet-health.md#what-a-site-sends) of the shared slots; when it changed, and every 5 minutes |
| `call` | hub | `id`, `user`, `scope`, `tool`, `body` (the arguments) |
| `result` | site | `id`, and `body` (the MCP tool result) or `error` |
| `cancel` | hub | `id`; the person gave up or the time ran out |

- **Dead links:** either end that hears nothing for 70 s closes the connection.
- **Reconnecting:** after 1 s, doubling to 60 s, with jitter so 100 sites don't return at the same moment. A refused key is tried again every 5 minutes.
- **One link per site:** a newer connection from the same installation replaces the older one.
- **Versions:** the frames carry tool names and JSON, not MCP messages, so the hub and the sites can run different OpenVP versions. A tool an older site doesn't have is a plain error. An access level the other end doesn't know gives less, never more: a site refuses a call with one, so the hub asks a site from before `technician` with `operator` instead, and a hub from before it shows such a site as read-only.

### At the site

The site runs a relayed call by calling its own `/mcp` with a one-time ticket that stands for that person with the reduced access. So the same permission checks, locks, activity entries and tools apply as for any other MCP client; nothing is implemented twice.

### Trust

- The tool list and descriptions come from the hub's own code, never from a site. A tampered site can't change what the assistant is told about other sites.
- A site's **answers** are data from that site (logs, program text). The instructions tell the assistant to treat them as data.
- The hub is a high-value target: whoever controls it has, at each site, what that site allows. That is why sites default to read-only and slots must be ticked.

### Signing in from Claude

`/mcp` accepts a person's token as a bearer token, or an OAuth 2.1 access token from the hub itself (authorization code with PKCE S256, dynamic client registration, rotating refresh tokens). The person proves who they are by entering their hub token on the hub's page. Redirects are only allowed to `claude.ai`, `claude.com` and this computer (any port), plus `Hub:OAuthRedirectHosts`. Access tokens last 1 hour, refresh tokens 30 days. Removing a person or making them a new token ends all their sign-ins.

## Settings

| Setting | Default | |
|---|---|---|
| `Hub:DataDirectory` | `hub-data` | Sites, people, sign-ins, audit log, admin key, last health reports |
| `Hub:PublicUrl` | from the request | The https address people and sites use. Set it for any real hub |
| `Hub:AdminKey` | made on first start | The admin key |
| `Hub:TrustProxy` | `false` | Take the caller's address from `X-Forwarded-For` (its last entry). Only when a proxy you run is in front |
| `Hub:CallTimeoutSeconds` | `300` | Longest a relayed call may take |
| `Hub:OAuthRedirectHosts` | | More hosts OAuth may send people back to, comma-separated |

At a site there is nothing to configure in a file: the Hub page, or `GET`/`PUT`/`DELETE /api/hub-link` and `POST /api/hub-link/enroll` (Admin) for a scripted roll-out.

## Limits

- 500 sites and 200 people.
- 8 calls at a time per site; more are refused with a message to try again.
- 32 MB per message, so a program sent with `upload_program` through the hub can be about 20 MB. Larger ones can use `load_program_from_url`.

## Acceptance tests

1. Two sites enroll and both show in `list_sites`; a call reaches only the named one.
2. A code works once and not after it expires; a deleted site is cut off and can't return.
3. A new site refuses changes; after its limit is raised and the slot is ticked, the same call works; an unticked slot still refuses.
4. The person's access and the site's limit combine to the lower one, also if the hub claims more.
5. A person limited to some sites can't see or call the others.
6. When the hub restarts, sites reconnect by themselves. A call cut off half-way says it may have been done.
7. The MCP SDK's own client works against the hub, and an OAuth sign-in gives a working token.
