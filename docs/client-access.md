# Access for a client's IT team

A client's IT team wants to know how their rooms are, without calling you, and without a way to break anything. Give them the role **Client**, or their AI assistant a token of the scope **client**. They can ask in plain words: "How are our rooms?", "What is wrong in the boardroom?", "People there have no picture, what can they try?"

## What they see

Only their own rooms, and of those:

- the name, and whether it is OK, has a problem or wasn't checked, as on the [room status](room-status.md) page
- what the room is doing now, as far as a person confirmed it in the [room model](room-model.md)
- known faults, with what to do
- [problems that were reported](problem-reports.md): when, what was said, and whether it is dealt with
- what to do next, or the likely cause of what somebody says is wrong, with things to try in the room from the [playbook](playbooks.md) that fits

They don't see signals, programs, logs, files, addresses or settings, who reported or closed something, your notes, or who locked a room and why.

OpenVP replaces what looks like an address or a signal name in its own sentences. The names you give rooms, devices, inputs and tests, the steps you write for users in playbooks, and what people typed in a report are shown (the last with addresses and signal names replaced). Write them for the client.

## What they can't do

Nothing in a room can be changed with this role: no presses, no checks, no restarts, no fixes, and no reports either. Every other call and page of the API refuses it, also those that are open to others without a sign-in, such as panels and public metrics. It has no telnet or SSH console. A person can change their own password; that is all.

It doesn't close what is open to everybody. By default anyone on the network can use the browser panels without signing in. If the client's network reaches OpenVP, set `OpenVP:PanelsRequireKey` to `true`. Shared panel links and room QR codes also keep working for whoever has them.

## Set it up for a person

1. **Security → Users → Add user…**, role **Client**.
2. Tick that client's rooms. (**All slots** would show them every room, also other clients'.)
3. They sign in at `/login.html` and get the Room status page. **More about this room** has the rest.

With single sign-on, map the client's group to `client`. If somebody is in several groups, the highest role wins, and Client is the lowest. After their first sign-in they see no room until you tick their slots under Users.

## Set it up for an AI assistant

1. **Security → API tokens → New token…**, scope **client**, only that client's slots, and an expiry.
2. In the assistant, add an MCP server of the type *streamable HTTP* with the address `https://your-openvp/mcp` and the header `Authorization: Bearer ovp_…`. For a client that is set up with a JSON file it looks like this; the names of the fields differ between programs:

```json
{ "mcpServers": { "rooms": { "type": "http", "url": "https://your-openvp/mcp", "headers": { "Authorization": "Bearer ovp_..." } } } }
```

The assistant then has two tools, `list_rooms` and `get_room`, and no others, no prompts and no resources. Use HTTPS, or the token can be read on the network. `/mcp` isn't on the internet tunnel, so the assistant has to reach OpenVP over your network or a VPN. An assistant that runs in somebody's cloud can't.

Revoke the token on the same page to end the access. On the OpenVP computer itself no login may be needed; a token that is sent always counts instead, and a revoked or expired client token is refused there. Don't let a client use that computer all the same.

What the assistant's maker does with what it reads is between the client and them.

## REST

| Endpoint | Needs | |
|---|---|---|
| `GET /api/status/rooms` | Rooms | the rooms. This role gets `client: true` and no next steps in the list |
| `GET /api/slots/{n}/about?problem=&device=&want=` | Rooms | one room: `now`, `faults`, `reports`, `guidance`. `problem` is one of `problems` in the answer. When `guidance` has a `question`, ask again with its `id` as the parameter and a choice's `id` as the value |
| `POST /api/me/password` | Rooms | a signed-in person's own password |
| `POST /mcp` | Rooms | with only the two tools for this role |

`Rooms` is a permission of its own. Every role that can view has it too; Client has nothing else, so an endpoint is closed to it unless somebody gives that endpoint `Rooms` in `PolicyTable`.

## Good to know

- An older OpenVP doesn't know this role. If you go back to one, it refuses to start on `data/security/users.json` or `tokens.json` while a client user or token is in it, instead of taking them for something else. Delete them first (a revoked token too: remove it from the list).
- The [hub](hub.md) doesn't offer this role: its people are read-only or more.
