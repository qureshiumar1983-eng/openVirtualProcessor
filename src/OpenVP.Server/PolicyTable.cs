namespace OpenVP.Server;

/// <summary>The line-per-endpoint permission map (see <see cref="EndpointPolicy"/>). Add a line here for every endpoint you register.</summary>
public static class PolicyTable
{
    public const string Text = """
        # No sign-in: sign-in itself, health, shared panels and incoming webhooks (their own token is the credential), the tunnel-safe pages.
        public GET /api/info
        public POST /api/login
        public GET /api/login/oidc
        public GET /.well-known/acme-challenge/{token}
        public GET /api/login/oidc/done
        public POST /api/logout
        public GET /healthz
        public * /hooks/{token}
        public POST /hooks/{token}
        public GET /s/{token}
        public GET /s/{token}/app
        public GET /s/{token}/app/{**path}
        public GET /s/{token}/openvp-crcomlib.js
        public POST /s/{token}/pin
        public GET /s/{token}/status
        public * /s/{token}/ws
        # A room's help page: the token opens that one room and the few calls of the page (RoomHelpService).
        public GET /r/{token}
        public GET /r/{token}/now
        public POST /r/{token}/{section}/{action}
        public GET /r/{token}/photo/{id}

        # Browser panels: open unless OpenVP:PanelsRequireKey, then they need Signal.
        panel * /ws/panel

        # The other end of a remote EISC link: an API token of scope eisc-link (or an Admin), and only when Remote EISC is on in Labs.
        Eisc * /ws/eisc

        # A SIMPL# program's web-scripting (CWS) server, at /cws/{slot}/...: needs Signal on that slot, unless the slot's "CWS is public" setting is on. Never on the tunnel port.
        cws * /cws/{n:int}
        cws * /cws/{n:int}/{**path}

        # MCP for AI assistants (OpenVP:McpEnabled): sign-in as for the API; each tool then checks the permission, slot and lock its REST twin needs (see Mcp/OpenVpTools).
        # A client's IT team (Rooms) gets a profile of its own there, with two tools (Mcp/ClientTools.cs).
        Rooms POST /mcp/

        # Prometheus: open with OpenVP:MetricsPublic, else View.
        metrics GET /metrics

        # Read-only: lists, status, logs, files, versions, traces, metrics, and the debugger and metrics streams.
        View GET /api/activity
        View GET /api/alerts
        View GET /api/alerts/config
        View GET /api/alerts/status
        View GET /api/alerts/stream
        View GET /api/alerts/thresholds
        View GET /api/consoles
        View GET /api/demo
        View GET /api/devices
        View GET /api/discovery
        View GET /api/https/certificate
        View GET /api/compat
        View GET /api/examples
        View GET /api/integrations
        View GET /api/integrations/artnet
        View GET /api/integrations/mqtt
        View GET /api/integrations/osc
        View GET /api/integrations/prometheus
        View GET /api/locks
        View GET /api/labs
        View GET /api/log
        View GET /api/log/search
        View GET /api/log/summary
        View GET /api/log/status
        Admin PUT /api/log/settings +all
        Admin GET /api/cip/trace +all
        Rooms POST /api/me/password
        View GET /api/metrics
        View GET /api/metrics/history
        View GET /api/network
        View GET /api/panels
        View GET /api/plugins
        View * /api/plugins/{name}/{**path}
        View GET /api/panels/sg
        View GET /api/rack
        View GET /emulate/{ps:int}/{pi}/as/{ts:int}/{ti}
        View GET /emulate/{ps:int}/{pi}/as/{ts:int}/{ti}/{**path}
        View GET /api/slots/{n:int}/autopanel
        View GET /api/slots/{n:int}/layouts
        View GET /api/slots/{n:int}/layouts/{name}
        View GET /api/slots/{n:int}/panels/{ipid}/sg
        View GET /api/slots/{n:int}/panels/{ipid}/sg/assets/{name}
        View GET /api/presence
        View GET /api/recent
        View POST /api/report/bug
        View POST /api/report/draft
        View POST /api/report/url
        View GET /api/reports/data
        View GET /api/reports/preview
        View GET /api/schedules
        View POST /api/schedules/preview
        View GET /api/search/signals
        View GET /api/slots
        View GET /api/slots/{n:int}/
        View GET /api/slots/{n:int}/bookmarks
        View GET /api/slots/{n:int}/compat
        View GET /api/slots/{n:int}/coverage
        View GET /api/slots/{n:int}/exceptions
        View GET /api/slots/{n:int}/files
        View GET /api/slots/{n:int}/files/download
        View GET /api/slots/{n:int}/files/missing
        View GET /api/slots/{n:int}/files/text
        View POST /api/slots/{n:int}/files/validate
        View GET /api/slots/{n:int}/graph
        View GET /api/slots/{n:int}/ipremap
        View GET /api/slots/{n:int}/iptable
        View GET /api/slots/{n:int}/monitor
        View GET /api/slots/{n:int}/never-changed
        View GET /api/slots/{n:int}/wiring
        View GET /api/slots/{n:int}/ports
        View GET /api/slots/{n:int}/ports/traffic
        View GET /api/slots/{n:int}/recording/status
        View GET /api/slots/{n:int}/recordings
        View GET /api/slots/{n:int}/recordings/{id}
        View GET /api/slots/{n:int}/recordings/{id}/download
        View GET /api/slots/{n:int}/recordings/{id}/report
        View GET /api/slots/{n:int}/recordings/{id}/reports
        View GET /api/slots/{n:int}/redirects
        View GET /api/slots/{n:int}/signals
        View GET /api/slots/{n:int}/signals/{name}
        View GET /api/slots/{n:int}/signals/{name}/stream
        View GET /api/slots/{n:int}/simulators
        View GET /api/slots/{n:int}/simulators/learn
        View GET /api/slots/{n:int}/splus
        View GET /api/slots/{n:int}/splus/source
        View GET /api/slots/{n:int}/snapshots
        View GET /api/slots/{n:int}/sockets
        View GET /api/slots/{n:int}/sockets/{id:long}/traffic
        View GET /api/slots/{n:int}/step
        View GET /api/slots/{n:int}/summary
        View GET /api/slots/{n:int}/traces
        View GET /api/slots/{n:int}/traces/{id}
        View GET /api/slots/{n:int}/known-good
        View GET /api/slots/{n:int}/versions
        View GET /api/slots/{n:int}/versions/bisect
        View POST /api/slots/{n:int}/versions/diff
        View GET /api/slots/{n:int}/versions/side-by-side
        View GET /api/slots/{n:int}/mutation-test
        View GET /api/slots/{n:int}/versions/{id}/download
        View GET /api/slots/{n:int}/watches
        View GET /api/slots/{n:int}/why
        View GET /api/templates
        View GET /api/templates/{id}
        View GET /api/trash
        View GET /api/tunnel
        View GET /api/unsupported
        View GET /api/uptime
        View GET /api/uptime/heatmap
        View GET /api/versions/settings
        View GET /api/welcome
        View POST /api/welcome/dismiss
        View * /ws/metrics
        View * /ws/trace

        # Room checks. Saving and running one also need what its steps need (RoomCheckEndpoints); a run judges the slot lock itself, so the result says so.
        View GET /api/health/rooms
        View GET /api/health/rooms/days
        View GET /api/checks/settings
        # History and wear of the rooms. Setting a counter touches nothing in the room.
        View GET /api/health/wear
        View GET /api/slots/{n:int}/wear
        View GET /api/slots/{n:int}/wear/export
        LoadProgram PUT /api/slots/{n:int}/wear/{device} +lock
        # A thumbs up or down: like a problem report, anyone who sees the room may give one, and it is limited (RoomRatingService).
        View POST /api/slots/{n:int}/ratings
        # Care tasks. Nothing here touches the room, so a locked slot doesn't stop them. Ticking one off ends a reminder, as acknowledging does.
        View GET /api/health/care
        View GET /api/slots/{n:int}/care
        Schedule POST /api/slots/{n:int}/care
        Schedule PUT /api/slots/{n:int}/care/{id}
        Schedule DELETE /api/slots/{n:int}/care/{id}
        AlertAck POST /api/slots/{n:int}/care/{id}/done
        Schedule DELETE /api/slots/{n:int}/care/done/{id}
        # Known issues: words on the room's pages, nothing in the room. The QR page also takes a person (KnownIssueEndpoints).
        View GET /api/known-issues
        View GET /api/slots/{n:int}/known-issues
        AlertAck POST /api/slots/{n:int}/known-issues
        AlertAck PUT /api/slots/{n:int}/known-issues/{id}
        AlertAck POST /api/slots/{n:int}/known-issues/{id}/close
        AlertAck POST /api/slots/{n:int}/known-issues/{id}/reopen
        AlertAck PUT /api/slots/{n:int}/known-issues/{id}/reports/{report}
        AlertAck DELETE /api/slots/{n:int}/known-issues/{id}/reports/{report}
        # Heads-up before a meeting. The settings are about every room and the people to tell; a calendar's address is a secret and is never read back. Nothing here touches the room.
        View GET /api/meetings
        Admin GET /api/meetings/settings +all
        Admin PUT /api/meetings/settings +all
        Admin PUT /api/slots/{n:int}/calendar
        Admin DELETE /api/slots/{n:int}/calendar
        Admin POST /api/slots/{n:int}/calendar/file
        Admin POST /api/slots/{n:int}/calendar/refresh
        # Asset records. Nothing here touches the room, so a locked slot doesn't stop them.
        View GET /api/health/assets
        View GET /api/health/assets/export
        View GET /api/slots/{n:int}/assets
        View GET /api/slots/{n:int}/assets/export
        Schedule POST /api/slots/{n:int}/assets
        Schedule POST /api/slots/{n:int}/assets/import
        Schedule PUT /api/slots/{n:int}/assets/{id}
        Schedule DELETE /api/slots/{n:int}/assets/{id}
        # Paperwork. Nothing here touches the room. The settings and sending are about every room.
        View GET /api/health/paperwork
        View GET /api/health/paperwork/service
        View GET /api/slots/{n:int}/paperwork
        View GET /api/slots/{n:int}/paperwork/handover
        View GET /api/slots/{n:int}/paperwork/service
        Schedule PUT /api/slots/{n:int}/paperwork/contacts
        AlertAck PUT /api/slots/{n:int}/paperwork/incidents/{id}
        Admin GET /api/paperwork/settings +all
        Admin PUT /api/paperwork/settings +all
        Admin POST /api/paperwork/send +all
        # What fixed what. Writing it down changes nothing in the room; what leaves for other sites is an Admin's choice.
        View GET /api/fixes
        View GET /api/fixes/choices
        Admin GET /api/fixes/sharing +all
        Admin PUT /api/fixes/sharing +all
        AlertAck POST /api/slots/{n:int}/fixes
        AlertAck DELETE /api/slots/{n:int}/fixes/{id}
        # The service desk: a view of reports, tickets, checks and faults. Nothing in the room changes.
        View GET /api/desk
        View GET /api/slots/{n:int}/desk/{id}
        AlertAck POST /api/slots/{n:int}/desk/{id}/assign
        AlertAck POST /api/slots/{n:int}/desk/{id}/note
        AlertAck POST /api/slots/{n:int}/desk/{id}/close
        # Site visits. One can be about several slots, so VisitEndpoints checks them: with a slot the caller may not use, the visit isn't there. A playbook's actions and a check's steps need their own permissions.
        AlertAck GET /api/visits
        AlertAck POST /api/visits
        AlertAck GET /api/visits/{id}
        AlertAck PUT /api/visits/{id}
        Admin DELETE /api/visits/{id}
        AlertAck POST /api/visits/{id}/refresh
        AlertAck POST /api/visits/{id}/finish
        AlertAck GET /api/visits/{id}/report
        AlertAck POST /api/visits/{id}/steps
        AlertAck POST /api/visits/{id}/steps/{step}/done
        AlertAck POST /api/visits/{id}/steps/{step}/skip
        AlertAck POST /api/visits/{id}/steps/{step}/playbook
        AlertAck POST /api/visits/{id}/steps/{step}/check
        AlertAck PUT /api/visits/{id}/photos/{photo}
        AlertAck DELETE /api/visits/{id}/photos/{photo}
        AlertAck GET /api/visits/{id}/photos/{photo}/image
        # Tickets of rooms that keep failing. Nothing here touches the room. The settings hold an address and keys, and are about every slot.
        View GET /api/tickets
        View GET /api/slots/{n:int}/tickets/{id}
        AlertAck POST /api/slots/{n:int}/tickets/{id}/send
        Admin GET /api/tickets/settings +all
        Admin PUT /api/tickets/settings +all
        Admin GET /api/tickets/preview +all
        Admin POST /api/tickets/test +all
        # Early warnings. Saying "this is usual now" touches nothing in the room.
        View GET /api/health/trends
        View GET /api/slots/{n:int}/trends
        Schedule POST /api/slots/{n:int}/trends/accept
        Schedule POST /api/health/trends/accept +all
        # Setup audit: only looks. Its one-click fixes are the endpoints of the settings themselves.
        View GET /api/health/setup
        # Commissioning. Nothing here touches the room. Deciding and signing also take a person (CommissioningEndpoints).
        View GET /api/health/commissioning
        View GET /api/slots/{n:int}/commissioning
        View GET /api/slots/{n:int}/commissioning/report
        LoadProgram POST /api/slots/{n:int}/commissioning/start +lock
        LoadProgram POST /api/slots/{n:int}/commissioning/stop +lock
        LoadProgram PUT /api/slots/{n:int}/commissioning/settings +lock
        LoadProgram PUT /api/slots/{n:int}/commissioning/items/{item} +lock
        LoadProgram DELETE /api/slots/{n:int}/commissioning/items/{item} +lock
        LoadProgram POST /api/slots/{n:int}/commissioning/sign +lock
        # The room status in plain words, and its morning message (about every room, so RoomStatusEndpoints refuses an account limited to some slots).
        # A client's IT team has only Rooms: these two, its own password and /mcp. Never give Rooms to anything that acts or shows more than plain words.
        Rooms GET /api/status/rooms
        Rooms GET /api/slots/{n:int}/about
        View GET /api/slots/{n:int}/backup-panels
        # Live help: the consent is given in the room (its QR page), so whoever may see the room can be let in with the code it reads out. Ending it is for them, or for who may Share.
        View GET /api/live-help
        View POST /api/slots/{n:int}/live-help +lock
        View DELETE /api/slots/{n:int}/live-help
        Admin GET /api/status/settings +all
        Admin PUT /api/status/settings +all
        Admin GET /api/status/preview +all
        Admin POST /api/status/send +all
        Admin PUT /api/checks/settings +all
        View GET /api/slots/{n:int}/checks
        View GET /api/slots/{n:int}/checks/{id}
        View GET /api/slots/{n:int}/checks/quiet-suite
        View GET /api/slots/{n:int}/checks/templates
        View GET /api/slots/{n:int}/checks/templates/{type}
        View GET /api/slots/{n:int}/checks/history
        View GET /api/slots/{n:int}/checks/history/{run}
        View GET /api/slots/{n:int}/reports
        View GET /api/slots/{n:int}/reports/{id}
        Schedule POST /api/slots/{n:int}/checks
        Schedule PUT /api/slots/{n:int}/checks/{id}
        Schedule DELETE /api/slots/{n:int}/checks/{id}
        Signal POST /api/slots/{n:int}/checks/run
        Signal POST /api/slots/{n:int}/checks/cancel
        Signal POST /api/slots/{n:int}/checks/{id}/run

        # Playing a failed check again, away from the room. The files hold device traffic and saved files, so they need Debug, as captures do; a replay also needs it and what the suite's steps need (ReproApi).
        View GET /api/slots/{n:int}/repro
        Debug GET /api/slots/{n:int}/repro/{run}
        Debug GET /api/slots/{n:int}/repro/{run}/download
        Debug GET /api/slots/{n:int}/repro/replay/test
        LoadProgram POST /api/slots/{n:int}/repro/replay
        LoadProgram DELETE /api/slots/{n:int}/repro/replay

        # Room model. Plan and proposal change nothing. Confirming also takes a person: RoomEndpoints refuses tokens, the access key and hub calls.
        View GET /api/slots/{n:int}/room-model
        View GET /api/slots/{n:int}/room-model/check
        View GET /api/slots/{n:int}/room-model/proposal
        View GET /api/slots/{n:int}/room-model/state
        View POST /api/slots/{n:int}/room-model/plan
        LoadProgram PUT /api/slots/{n:int}/room-model +lock
        LoadProgram DELETE /api/slots/{n:int}/room-model +lock
        LoadProgram POST /api/slots/{n:int}/room-model/proposal +lock
        LoadProgram POST /api/slots/{n:int}/room-model/confirm +lock
        LoadProgram POST /api/slots/{n:int}/room-model/unconfirm +lock

        # Fix playbooks. Sessions need only View: the engine checks Signal or Operate, the slot and its lock before each action, and reading along in a locked room must work.
        View GET /api/playbooks
        View GET /api/playbooks/{id}
        View POST /api/playbooks/check
        LoadProgram PUT /api/playbooks/{id} +all
        LoadProgram DELETE /api/playbooks/{id} +all
        View POST /api/slots/{n:int}/playbooks/match
        View GET /api/slots/{n:int}/playbooks/sessions
        View POST /api/slots/{n:int}/playbooks/sessions
        View GET /api/slots/{n:int}/playbooks/sessions/{sid}
        View POST /api/slots/{n:int}/playbooks/sessions/{sid}/continue
        View POST /api/slots/{n:int}/playbooks/sessions/{sid}/answer
        View POST /api/slots/{n:int}/playbooks/sessions/{sid}/decline
        View POST /api/slots/{n:int}/playbooks/sessions/{sid}/stop
        # Photos for playbook steps and room guides. They touch nothing in the room.
        View GET /api/photos
        View GET /api/photos/{id}/image
        LoadProgram PUT /api/photos/{id} +all
        LoadProgram PUT /api/photos/{id}/caption +all
        LoadProgram DELETE /api/photos/{id} +all
        View GET /api/slots/{n:int}/photos
        View GET /api/slots/{n:int}/photos/{id}
        View GET /api/slots/{n:int}/photos/{id}/image
        LoadProgram PUT /api/slots/{n:int}/photos/{id} +lock
        LoadProgram PUT /api/slots/{n:int}/photos/{id}/caption +lock
        LoadProgram DELETE /api/slots/{n:int}/photos/{id} +lock
        # The room's how-to guide. Making one opens the panel as the browser does. Turning it on for strangers also takes a person (GuideEndpoints).
        View GET /api/slots/{n:int}/guide
        View GET /api/slots/{n:int}/guide/print
        LoadProgram POST /api/slots/{n:int}/guide +lock
        LoadProgram PUT /api/slots/{n:int}/guide +lock
        LoadProgram DELETE /api/slots/{n:int}/guide +lock
        Share PUT /api/slots/{n:int}/guide/shown
        # The test picture page saying that it is open: nothing in the room changes; switching to it is a playbook action.
        View POST /api/slots/{n:int}/test-picture
        # Symptom troubleshooter. Looking changes nothing; the offered fix presses or sets one confirmed control.
        View POST /api/slots/{n:int}/troubleshoot
        Signal POST /api/slots/{n:int}/troubleshoot/fix +lock

        # Scripts. Saving, deleting and running one also need what its steps need (ScriptEndpoints); a run asks the slot lock again before each step. Stopping always works.
        View GET /api/slots/{n:int}/scripts
        View GET /api/slots/{n:int}/scripts/{id}
        View GET /api/slots/{n:int}/scripts/runs/{run}
        View POST /api/slots/{n:int}/scripts/check
        Signal POST /api/slots/{n:int}/scripts
        Signal PUT /api/slots/{n:int}/scripts/{id}
        Signal DELETE /api/slots/{n:int}/scripts/{id}
        Signal POST /api/slots/{n:int}/scripts/run +lock
        Signal POST /api/slots/{n:int}/scripts/{id}/run +lock
        Signal POST /api/slots/{n:int}/scripts/stop

        # Triggers. Saving one also needs what its actions need (TriggerService); a script it starts asks the slot lock before each step. Switching off always works.
        View GET /api/slots/{n:int}/triggers
        Schedule POST /api/slots/{n:int}/triggers
        Schedule PUT /api/slots/{n:int}/triggers/{id}
        Schedule DELETE /api/slots/{n:int}/triggers/{id}

        # Random testing. Starting one also needs Signal and Simulator (FuzzEndpoints), and a slot marked for testing with no path to a real device (SlotSafety).
        View GET /api/slots/{n:int}/fuzz
        View GET /api/slots/{n:int}/fuzz/{id}
        View GET /api/slots/{n:int}/fuzz/{id}/suite
        Operate POST /api/slots/{n:int}/fuzz +lock
        Operate POST /api/slots/{n:int}/fuzz/stop

        # Soak tests and the stability grade: the same slots and permissions (StabilityEndpoints).
        View GET /api/slots/{n:int}/soak
        View GET /api/slots/{n:int}/soak/{id}
        Operate POST /api/slots/{n:int}/soak +lock
        Operate POST /api/slots/{n:int}/soak/stop
        View GET /api/slots/{n:int}/grade
        View GET /api/slots/{n:int}/grade/{id}
        Operate POST /api/slots/{n:int}/grade +lock
        Operate POST /api/slots/{n:int}/grade/stop

        # Set or pulse signals (a panel, the debugger force, the REST API).
        Signal POST /api/slots/{n:int}/signals +lock
        Signal PUT /api/slots/{n:int}/signals/{name} +lock
        Signal POST /api/slots/{n:int}/signals/{name}/pulse +lock
        Signal POST /api/slots/{n:int}/coverage/start +lock
        Signal POST /api/slots/{n:int}/coverage/stop +lock

        # Start, stop and restart a slot.
        Operate POST /api/slots/bulk
        Operate POST /api/slots/{n:int}/restart +lock
        Operate POST /api/slots/{n:int}/start
        Operate POST /api/slots/{n:int}/stop +lock

        # IP table identify and read-only logins; network discovery.
        IpTable DELETE /api/discovery
        IpTable POST /api/discovery
        IpTable POST /api/slots/{n:int}/iptable/{ipid}/clients/{cid}/login
        IpTable POST /api/slots/{n:int}/iptable/{ipid}/identify

        # Shared-panel links.
        Share GET /api/shares
        Share POST /api/shares
        Share DELETE /api/shares/{id}
        Share POST /api/shares/{id}/undo
        Share GET /api/slots/{n:int}/help-page
        Share POST /api/slots/{n:int}/help-page
        Share PUT /api/slots/{n:int}/help-page
        Share DELETE /api/slots/{n:int}/help-page
        # A phone as the touch panel that is offline: allowing it takes a Programmer (and a person), using it what a panel does.
        LoadProgram PUT /api/slots/{n:int}/backup-panels/{ipid}
        Signal POST /api/slots/{n:int}/backup-panels/{ipid}/open +lock
        Signal DELETE /api/slots/{n:int}/backup-panels/{ipid}/open

        # Acknowledge and mute alerts.
        AlertAck POST /api/alerts/{id}/ack
        AlertAck POST /api/alerts/{id}/mute
        AlertAck POST /api/alerts/{id}/unmute
        AlertAck POST /api/slots/{n:int}/known-good/acknowledge

        # Lock and unlock a slot.
        LockSlot DELETE /api/slots/{n:int}/lock
        LockSlot POST /api/slots/{n:int}/lock

        # Load, unload, roll back and check programs; slot settings; CH5 projects.
        LoadProgram POST /api/check
        LoadProgram POST /api/check/path
        LoadProgram POST /api/demo +all
        LoadProgram POST /api/examples/{id}/load
        LoadProgram POST /api/inspect
        LoadProgram DELETE /api/recent/{id}
        LoadProgram DELETE /api/slots/{n:int}/panels/{ipid}/ch5
        LoadProgram POST /api/slots/{n:int}/panels/{ipid}/ch5
        LoadProgram POST /api/slots/{n:int}/panels/{ipid}/sg
        LoadProgram DELETE /api/slots/{n:int}/panels/{ipid}/sg
        LoadProgram PUT /api/slots/{n:int}/layouts/{name}
        LoadProgram DELETE /api/slots/{n:int}/layouts/{name}
        LoadProgram POST /api/slots/{n:int}/program +lock
        LoadProgram POST /api/slots/{n:int}/program/path +lock
        LoadProgram POST /api/slots/{n:int}/program/recent/{id} +lock
        LoadProgram PUT /api/slots/{n:int}/room
        LoadProgram PUT /api/slots/{n:int}/settings
        LoadProgram POST /api/slots/{n:int}/snapshots/{id}/restore +lock
        LoadProgram POST /api/slots/{n:int}/unload +lock
        LoadProgram DELETE /api/slots/{n:int}/known-good
        LoadProgram POST /api/slots/{n:int}/known-good
        LoadProgram POST /api/slots/{n:int}/versions/bisect
        LoadProgram DELETE /api/slots/{n:int}/versions/bisect
        LoadProgram POST /api/slots/{n:int}/versions/side-by-side
        LoadProgram DELETE /api/slots/{n:int}/versions/side-by-side
        LoadProgram POST /api/slots/{n:int}/mutation-test
        LoadProgram DELETE /api/slots/{n:int}/mutation-test
        LoadProgram DELETE /api/slots/{n:int}/versions/{id}
        LoadProgram PUT /api/slots/{n:int}/versions/{id}
        LoadProgram POST /api/slots/{n:int}/versions/{id}/load +lock
        LoadProgram DELETE /api/slots/{n:int}/watch

        # Stepping, watches, monitors, traces, bookmarks, exceptions, support bundle.
        Debug PUT /api/slots/{n:int}/bookmarks/note
        Debug PUT /api/slots/{n:int}/bookmarks/star
        Debug DELETE /api/slots/{n:int}/exceptions
        Debug PUT /api/slots/{n:int}/monitor
        Debug DELETE /api/slots/{n:int}/monitor/alerts
        Debug POST /api/slots/{n:int}/never-changed/reset
        Debug POST /api/slots/{n:int}/step
        Debug POST /api/slots/{n:int}/step/next
        Debug POST /api/slots/{n:int}/step/run
        Debug GET /api/slots/{n:int}/support-bundle
        Debug POST /api/slots/{n:int}/trace/export
        Debug POST /api/slots/{n:int}/traces
        Debug POST /api/slots/{n:int}/traces/compare
        Debug DELETE /api/slots/{n:int}/traces/{id}
        Debug PUT /api/slots/{n:int}/traces/{id}
        Debug PUT /api/slots/{n:int}/watches
        Debug POST /api/slots/{n:int}/watches/check
        Debug DELETE /api/slots/{n:int}/watches/hits

        # Logpoints: log lines attached to a running program. They change nothing in it.
        View GET /api/slots/{n:int}/logpoints
        View GET /api/slots/{n:int}/logpoints/targets
        Debug POST /api/slots/{n:int}/logpoints
        Debug PUT /api/slots/{n:int}/logpoints/{id}
        Debug DELETE /api/slots/{n:int}/logpoints
        Debug DELETE /api/slots/{n:int}/logpoints/{id}

        # Looking into a running program. A program's variables can hold more than its signals show, so reading them needs Debug too.
        Debug GET /api/slots/{n:int}/objects
        Debug GET /api/slots/{n:int}/set-by
        Debug POST /api/slots/{n:int}/set-by
        Debug DELETE /api/slots/{n:int}/set-by

        # Flight recorder. A viewer sees whether it is on and the list; a capture itself can hold passwords from serial traffic, so reading one needs Debug.
        View GET /api/slots/{n:int}/flight
        Debug PUT /api/slots/{n:int}/flight/settings
        Debug POST /api/slots/{n:int}/flight/trigger
        Debug GET /api/slots/{n:int}/flight/{id}
        Debug GET /api/slots/{n:int}/flight/{id}/text
        Debug GET /api/slots/{n:int}/flight/{id}/download
        Debug DELETE /api/slots/{n:int}/flight/{id}

        # One press followed through the program, live or from a capture: the same rules, because the steps hold device traffic.
        View GET /api/slots/{n:int}/presses
        Debug POST /api/slots/{n:int}/presses/record
        Debug DELETE /api/slots/{n:int}/presses/record
        Debug GET /api/slots/{n:int}/presses/{id}
        Debug GET /api/slots/{n:int}/flight/{id}/presses

        # Reported problems. Anyone who can see a room may say that something is wrong in it: that touches no signal, and is limited per slot (ProblemReportService).
        View GET /api/problems
        View GET /api/slots/{n:int}/problems
        View POST /api/slots/{n:int}/problems
        View GET /api/slots/{n:int}/problems/{id}
        AlertAck POST /api/slots/{n:int}/problems/{id}/note
        AlertAck POST /api/slots/{n:int}/problems/{id}/close
        AlertAck POST /api/slots/{n:int}/problems/{id}/reopen
        LoadProgram PUT /api/slots/{n:int}/problem-button
        LoadProgram DELETE /api/slots/{n:int}/problem-button

        # Start a room fresh. Only View here: RoomResetService wants Operate, or a signed-in person in a room where an integrator allowed that.
        View GET /api/slots/{n:int}/room-reset
        View POST /api/slots/{n:int}/room-reset +lock
        View POST /api/slots/{n:int}/room-reset/stop
        LoadProgram PUT /api/slots/{n:int}/room-reset/settings +lock

        # Run without it: switching an approved mode on or off is for whoever operates the room; what the modes do is for whoever may set simulators and redirects.
        View GET /api/slots/{n:int}/run-without
        Simulator POST /api/slots/{n:int}/run-without
        Simulator PUT /api/slots/{n:int}/run-without/{id}
        Simulator DELETE /api/slots/{n:int}/run-without/{id}
        Operate POST /api/slots/{n:int}/run-without/{id}/start +lock
        Simulator POST /api/slots/{n:int}/workarounds +lock
        Operate POST /api/slots/{n:int}/workarounds/{id}/end +lock
        Operate POST /api/slots/{n:int}/workarounds/{id}/extend +lock

        # AV or IT: a check connects to a device the slot uses, so it needs what a network search needs, and an unlocked slot.
        View GET /api/slots/{n:int}/network-check
        IpTable POST /api/slots/{n:int}/network-check +lock

        # Swap assistant: it makes redirects and IP ID remaps, so it needs what those need, and an unlocked slot. The candidates come from the last network search.
        # Something else to use instead of a broken device. Confirming one also takes a person (RoomEndpoints.WhyNotConfirm). Switching to it is /troubleshoot/fix.
        View GET /api/slots/{n:int}/alternatives
        LoadProgram POST /api/slots/{n:int}/alternatives +lock
        LoadProgram PUT /api/slots/{n:int}/alternatives/{id} +lock
        LoadProgram DELETE /api/slots/{n:int}/alternatives/{id} +lock
        Signal POST /api/slots/{n:int}/alternatives/switch-back/{id} +lock
        View GET /api/slots/{n:int}/swaps
        View POST /api/slots/{n:int}/swaps/plan
        Simulator GET /api/slots/{n:int}/swaps/candidates
        Simulator POST /api/slots/{n:int}/swaps +lock
        Simulator POST /api/slots/{n:int}/swaps/{id}/undo +lock

        # Restart a stuck device by its power. An Admin says which outlet addresses may be used, an integrator how each device is switched; a person who operates the room does it.
        Admin GET /api/power-cycle/allowed +all
        Admin PUT /api/power-cycle/allowed +all
        View GET /api/slots/{n:int}/power-cycle
        Simulator POST /api/slots/{n:int}/power-cycle
        Simulator PUT /api/slots/{n:int}/power-cycle/{id}
        Simulator DELETE /api/slots/{n:int}/power-cycle/{id}
        Operate POST /api/slots/{n:int}/power-cycle/{id}/start +lock
        Operate POST /api/slots/{n:int}/power-cycle/{id}/on +lock
        Operate POST /api/slots/{n:int}/power-cycle/{id}/has-power
        Admin POST /api/power-cycle/looked +all

        # Self-healing: what a slot may fix by itself. A person switches it on (never a token or an MCP tool); whoever operates the room can stop it and start it again.
        View GET /api/slots/{n:int}/self-healing
        Schedule PUT /api/slots/{n:int}/self-healing
        Operate POST /api/slots/{n:int}/self-healing/pause
        Operate POST /api/slots/{n:int}/self-healing/resume

        # NVRAM and User files; restoring from the trash.
        Files DELETE /api/slots/{n:int}/files +lock
        Files POST /api/slots/{n:int}/files +lock
        Files POST /api/slots/{n:int}/files/folder +lock
        Files POST /api/slots/{n:int}/files/rename +lock
        Files PUT /api/slots/{n:int}/files/text +lock
        Files POST /api/trash/{id}/restore

        # Record and replay.
        Recording POST /api/slots/{n:int}/recording/start
        Recording POST /api/slots/{n:int}/recording/stop
        Recording POST /api/slots/{n:int}/recordings
        Recording DELETE /api/slots/{n:int}/recordings/{id}
        Recording PUT /api/slots/{n:int}/recordings/{id}
        Recording POST /api/slots/{n:int}/recordings/{id}/replay +lock
        Recording POST /api/slots/{n:int}/replay/cancel

        # Take and delete snapshots.
        Snapshot POST /api/slots/{n:int}/snapshots
        Snapshot DELETE /api/slots/{n:int}/snapshots/{id}

        # Device simulators, COM ports, redirects, IP ID remap.
        Simulator PUT /api/slots/{n:int}/ipremap
        Simulator DELETE /api/slots/{n:int}/ipremap/{ipid}
        Simulator POST /api/slots/{n:int}/ports/clear
        Simulator POST /api/slots/{n:int}/ports/send
        Simulator POST /api/slots/{n:int}/redirects
        Simulator DELETE /api/slots/{n:int}/redirects/{id}
        Simulator PUT /api/slots/{n:int}/redirects/{id}
        Simulator POST /api/slots/{n:int}/simulators
        # Proposes a simulator from traffic, saves nothing. From a flight recorder capture it also needs Debug (SimLearning).
        Simulator POST /api/slots/{n:int}/simulators/learn
        Simulator DELETE /api/slots/{n:int}/simulators/{id}
        Simulator PUT /api/slots/{n:int}/simulators/{id}
        Simulator POST /api/slots/{n:int}/simulators/{id}/state
        Simulator POST /api/slots/{n:int}/simulators/{id}/try

        # Test rigs: a slot's whole test setup in one file. What its sections need on top of this is checked where it is set up.
        View GET /api/slots/{n:int}/rig
        View GET /api/slots/{n:int}/rig/export
        LoadProgram POST /api/slots/{n:int}/rig/plan
        LoadProgram POST /api/slots/{n:int}/rig +lock
        LoadProgram DELETE /api/slots/{n:int}/rig +lock

        # Watched devices: alerts when a device stops answering the program.
        View GET /api/slots/{n:int}/watched-devices
        View GET /api/slots/{n:int}/watched-devices/suggestions
        View GET /api/slots/{n:int}/watched-devices/{id}/reply-times
        Simulator POST /api/slots/{n:int}/watched-devices
        Simulator PUT /api/slots/{n:int}/watched-devices/{id}
        Simulator DELETE /api/slots/{n:int}/watched-devices/{id}

        # Device error replies: decoder tables (shared by every slot), the devices they are used for, and their faults.
        View GET /api/error-tables
        View GET /api/error-tables/{id}
        View POST /api/error-tables/check
        View POST /api/error-tables/try
        Admin POST /api/error-tables +all
        Admin PUT /api/error-tables/{id} +all
        Admin DELETE /api/error-tables/{id} +all
        View GET /api/device-faults
        View GET /api/slots/{n:int}/error-devices
        View GET /api/slots/{n:int}/error-devices/{id}/history
        Simulator POST /api/slots/{n:int}/error-devices
        Simulator PUT /api/slots/{n:int}/error-devices/{id}
        Simulator DELETE /api/slots/{n:int}/error-devices/{id}
        Signal POST /api/slots/{n:int}/error-devices/{id}/clear

        # A slot's integrations and incoming webhooks.
        Integration GET /api/hooks +all
        Integration POST /api/hooks +all
        Integration DELETE /api/hooks/{id} +all
        Integration PUT /api/hooks/{id} +all
        Integration GET /api/slots/{n:int}/integrations
        Integration PUT /api/slots/{n:int}/integrations
        Integration POST /api/slots/{n:int}/webhooks/{id}/test
        Integration GET /api/webhooks/deliveries +all

        # Run a console command in a slot.
        Console POST /api/slots/{n:int}/console

        # Create, change and run schedules.
        Schedule POST /api/schedules +all
        Schedule DELETE /api/schedules/{id} +all
        Schedule PUT /api/schedules/{id} +all
        Schedule POST /api/schedules/{id}/run +all

        # Staged deploys: they use the targets' saved keys, so like a push they need Admin. What they may do on a target is up to that key.
        Admin GET /api/deploys +all
        Admin POST /api/deploys +all
        Admin POST /api/deploys/plan +all
        Admin GET /api/deploys/{id} +all
        Admin POST /api/deploys/{id}/pause +all
        Admin POST /api/deploys/{id}/resume +all
        Admin POST /api/deploys/{id}/cancel +all

        # Users, tokens, security, HTTPS, single sign-on, audit log, export and import, backups, push, git, alerts setup, tunnel, global integrations.
        Admin POST /api/alerts/channels +all
        Admin DELETE /api/alerts/channels/{id} +all
        Admin PUT /api/alerts/channels/{id} +all
        Admin POST /api/alerts/channels/{id}/test +all
        Admin PUT /api/alerts/config +all
        Admin GET /api/audit +all
        Admin GET /api/audit/download +all
        Admin POST /api/audit/verify +all
        Admin GET /api/backups +all
        Admin POST /api/backups/run +all
        Admin PUT /api/backups/settings +all
        Admin DELETE /api/backups/{id} +all
        Admin GET /api/backups/{id}/download +all
        Admin POST /api/backups/{id}/preview +all
        Admin POST /api/export +all
        Admin GET /api/eisc-links +all
        Admin POST /api/eisc-links +all
        Admin PUT /api/eisc-links/{id} +all
        Admin DELETE /api/eisc-links/{id} +all
        Admin PUT /api/labs/{id} +all
        Admin GET /api/hub-link +all
        Admin PUT /api/hub-link +all
        Admin DELETE /api/hub-link +all
        Admin POST /api/hub-link/enroll +all
        Admin GET /api/cip-probes +all
        Admin POST /api/cip-probes +all
        Admin GET /api/cip-probes/{id} +all
        Admin POST /api/cip-probes/{id}/joins +all
        Admin DELETE /api/cip-probes/{id} +all
        Admin POST /api/plugin-admin/{name}/enable +all
        Admin POST /api/plugin-admin/{name}/disable +all
        Admin GET /api/git +all
        Admin PUT /api/git +all
        Admin POST /api/git/commit +all
        Admin POST /api/git/init +all
        Admin POST /api/git/push +all
        Admin GET /api/https +all
        Admin PUT /api/https +all
        Admin POST /api/https/acme +all
        Admin POST /api/https/self-signed +all
        Admin POST /api/https/upload +all
        Admin POST /api/import +all
        Admin POST /api/import/preview +all
        Admin DELETE /api/import/{id} +all
        Admin PUT /api/integrations/artnet +all
        Admin PUT /api/integrations/mqtt +all
        Admin PUT /api/integrations/osc +all
        Admin GET /api/oidc +all
        Admin PUT /api/oidc +all
        Admin GET /api/push +all
        Admin POST /api/push +all
        Admin GET /api/push/{id} +all
        Admin POST /api/reports/send +all
        Admin GET /api/security +all
        Admin PUT /api/security +all
        Admin GET /api/targets +all
        Admin POST /api/targets +all
        Admin POST /api/targets/certificate +all
        Admin DELETE /api/targets/{id} +all
        Admin PUT /api/targets/{id} +all
        Admin POST /api/targets/{id}/test +all
        Admin GET /api/tokens +all
        Admin POST /api/tokens +all
        Admin DELETE /api/tokens/{id} +all
        Admin POST /api/tunnel/start +all
        Admin POST /api/tunnel/stop +all
        Admin GET /api/users +all
        Admin POST /api/users +all
        Admin DELETE /api/users/{id} +all
        Admin PUT /api/users/{id} +all
        Admin POST /api/users/{id}/password +all
        Admin POST /api/users/{id}/signout +all
        Admin POST /api/users/{id}/unlock +all
        Admin PUT /api/versions/settings +all
        Admin GET /api/tokens/{id}/runs +all
        Admin GET /api/users/{id}/runs +all

        """;
}
