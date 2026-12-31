# Test picture

`/testpicture.html?slot=1` shows colour bars, a grey scale, a white edge and a running clock. Open it on a computer that is connected to the room's display. If the bars reach the display, the display and the way to it from that computer work. The clock shows that the picture isn't frozen, the edge that nothing is cut off.

The [playbooks](playbooks.md) *No picture on the display* and *A laptop won't share its screen* use it for a technician:

1. The technician opens the page on the computer, and chooses at the bottom which source **this computer is**.
2. OpenVP sees that the page is open and visible, and offers to switch the room to that source.
3. It asks what is on the display, and puts the answer next to what the room reports.

| On the display | And | So the fault is |
|---|---|---|
| Bars | what should be shown still isn't there | the source that shows nothing |
| Damaged bars | | a cable, adapter or extender |
| No bars | the display reports it is off | the display's power or control |
| No bars | the room reports another source | the switching |
| No bars | bars with the computer connected directly | between the computer and the display |
| No bars | none with a direct connection either | the display or that input |

## What it needs

- **Switching to it** needs a [room model](room-model.md) in which a person confirmed the source or input command. The choices on the page come from there. It is a playbook action (`"do": "show"`): only after a person agrees, with the permission to set signals, and never in a locked slot. If two pages are open with different sources, OpenVP doesn't choose. Without all this the technician chooses the source on the touch panel.
- **Seeing that it is open** needs someone signed in on that computer who may see the slot. The picture itself shows without signing in; the playbook then asks instead.
- The computer has to reach OpenVP over the network. The page isn't served through Internet access.

## Limits

- OpenVP knows that the page is visible on the computer, never that it is on the display. Only the person knows that.
- It stops counting as open 10 seconds after the page is closed, hidden or its computer went to sleep. At most 8 pages count per slot. Nothing is stored.
- There is no test tone. A room model has no highest safe volume, so OpenVP can't promise that a tone would be quiet enough.
- The steps for people without a technician's account, also on the [room help page](room-help.md), don't use the test picture.
