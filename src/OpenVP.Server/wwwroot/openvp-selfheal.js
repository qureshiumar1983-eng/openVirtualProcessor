"use strict";
// Fix a problem, By itself (docs/self-healing.md): what a slot may fix with nobody there. Part of playbooks.html, which has $, api, esc, ago, pill, flash, fail and confirmBox.
let shTimer = null;
function openvpSelfHeal(pane, rooms) {
  clearTimeout(shTimer);
  pane.innerHTML = `<style>#pane-auto .card { display:flex; flex-direction:column; gap:8px; overflow-wrap:anywhere; } #pane-auto label { display:flex; flex-direction:row; gap:8px; align-items:center; min-height:32px; font-size:14px; color:inherit; } #pane-auto label input { flex:none; margin:0; } #pane-auto input[type=number] { width:76px; } #pane-auto ul { margin:0; padding-left:20px; }</style>
    <div class="stack"><p class="muted" style="margin:0">When an alert is raised, OpenVP can work through a playbook by itself. It is off until you switch it on for a room. After a failure, or at a limit, it stops and calls for a person. <a href="help.html#self-healing" target="openvp-help">Help</a></p>
    <label>Room <select id="sh-slot" style="min-width:0;max-width:100%">${rooms.innerHTML.replaceAll(" selected", "")}</select></label><div id="sh-now" class="stack" role="status" aria-live="polite"></div><div id="sh-set"></div><div id="sh-hist"></div></div>`;
  const q = s => pane.querySelector(s), url = (p = "") => `/api/slots/${Number(q("#sh-slot").value)}/self-healing${p}`;
  q("#sh-slot").value = rooms.value;
  const DO = { press: "presses a button", set: "sets a control", restart: "restarts the program", reconnect: "closes a connection", "power-cycle": "takes a device's power away" };
  const OUT = { fixed: ["ok", "fixed"], stopped: ["err", "stopped"], "dry-run": ["info", "dry run"], left: ["", "not tried"] };

  function drawNow(d) {
    const s = d.settings, on = s.mode !== "off", may = openvpAuth.can("Operate");
    q("#sh-now").innerHTML = (s.offReason ? `<div class="note">OpenVP switched it off. ${esc(s.offReason)} Somebody has to take it over: look at what it may do below, choose it again and save.</div>` : "") + (d.problem ? `<div class="note">${esc(d.problem)}</div>` : "")
      + (d.stopped ? `<div class="card" style="border-color:var(--warn-line);background:var(--warn-box)"><b>It has stopped${on ? "" : ", and is off"}</b><div>${esc(d.stopped.why)} (${esc(ago(d.stopped.at))})</div><div class="muted">Look at the room first.</div>${may ? `<div><button id="sh-resume" class="primary">Start again</button></div>` : ""}</div>` : "")
      + `<div class="card"><b>${on ? s.mode === "on" ? "On" : "Dry run: it only says what it would do" : "Off"}</b><div class="muted">${on ? `Did ${d.lastHour} of ${s.maxPerHour} things in the last hour and ${d.lastDay} of ${s.maxPerDay} in 24 hours. Set by ${esc(s.by || "nobody known")}.` : "Nothing is done by itself in this room."}</div>`
      + d.now.map(x => `<div><b>${esc(x.alert)}</b>: ${x.running ? `${x.dryRun ? "going through" : "working on it with"} “${esc(x.playbook)}”` : "waiting"}${x.waiting ? `. ${esc(x.waiting)}` : ""}</div>`).join("")
      + (on && may && !d.stopped ? `<div><button id="sh-pause" class="danger">Stop it now</button></div>` : "") + `</div>`;
    if (q("#sh-resume")) q("#sh-resume").onclick = () => go("/resume", "It may go on");
    if (q("#sh-pause")) q("#sh-pause").onclick = () => go("/pause", "Stopped");
    q("#sh-hist").innerHTML = d.history.length ? `<h2>What it did</h2>` + d.history.map(h => `<div class="card"><div>${pill(...(OUT[h.outcome] || ["", h.outcome]))} <b>${esc(h.alert)}</b> <span class="muted">${esc(new Date(h.time).toLocaleString())}</span></div><div>${esc(h.text)}</div>${h.steps.length ? `<ul>${h.steps.map(x => `<li>${esc(x)}</li>`).join("")}</ul>` : ""}</div>`).join("") : "";
  }
  function drawSettings(d) {
    const s = d.settings, may = openvpAuth.can("Schedule") && openvpAuth.can("Operate") && openvpAuth.can("Signal"), dis = may ? "" : "disabled";
    const radio = (v, t) => `<label><input type="radio" name="sh-mode" value="${v}" ${s.mode === v ? "checked" : ""} ${dis}> ${t}</label>`, num = (k, t, min, max) => `<label><input type="number" id="sh-${k}" min="${min}" max="${max}" value="${s[k]}" ${dis}> ${t}</label>`;
    q("#sh-set").innerHTML = `<form class="card" id="sh-form"><b>What it may do in this room</b>${radio("off", "Nothing")}${radio("dry-run", "Only say what it would do")}${radio("on", "Fix it")}
      ${num("maxPerHour", "things in an hour, at most", 1, 4)}${num("maxPerDay", "things in 24 hours, at most", 1, 12)}${num("maxPerIncident", "things for one alert, at most", 1, 5)}${num("idleMinutes", "minutes since a panel was touched, before the room counts as free", 5, 720)}
      ${d.cantTell ? `<div class="note">${esc(d.cantTell)} Its other steps can still be done.</div>` : ""}<b>Playbooks it may use</b>${d.playbooks.length ? "" : `<div class="muted">No playbook can fix anything without a person. One needs a kind of alert it is for, and steps with "approvedFor": ["automatic"] (docs/self-healing.md has an example).</div>`}
      ${d.playbooks.map(p => `<div><label><input type="checkbox" data-pb="${esc(p.id)}" data-version="${p.version}" ${p.allowed && !p.changed ? "checked" : ""} ${dis}> <span><b>${esc(p.title)}</b>${p.changed ? ` ${pill("warn", "changed: look at it and tick it again")}` : ""}<br><small class="muted">For: ${esc(p.alertKinds.join(", "))}</small></span></label>
        <ul>${p.steps.map(x => `<li>${esc(x.text)} <span class="muted">(${esc(DO[x.do] || x.do)}${x.control ? ": " + esc(x.control) : ""}, ${esc(x.risk)} risk)</span>${x.mayInUse ? `<label><input type="checkbox" data-step="${esc(x.id)}" data-of="${esc(p.id)}" ${x.inUse ? "checked" : ""} ${dis}> also while the room may be in use</label>` : ""}</li>`).join("")}</ul></div>`).join("")}
      ${may ? `<div><button class="primary">Save</button></div>` : ""}</form>`;
    q("#sh-form").onsubmit = async e => {
      e.preventDefault();
      const mode = q("[name=sh-mode]:checked").value, n = k => Number(q("#sh-" + k).value);
      const playbooks = [...pane.querySelectorAll("[data-pb]:checked")].map(c => ({ id: c.dataset.pb, version: Number(c.dataset.version), inUseSteps: [...pane.querySelectorAll("[data-step]:checked")].filter(x => x.dataset.of === c.dataset.pb).map(x => x.dataset.step) }));
      if (mode === "on" && !await confirmBox("Let OpenVP act in this room by itself?", "It presses real controls and restarts real equipment with nobody there, within these limits.", "Switch it on")) return;
      try { const r = await api(url(), "PUT", { mode, maxPerHour: n("maxPerHour"), maxPerDay: n("maxPerDay"), maxPerIncident: n("maxPerIncident"), idleMinutes: n("idleMinutes"), playbooks }); drawNow(r); drawSettings(r); flash("Saved"); }
      catch (err) { fail(err.message); }
    };
  }
  async function go(what, done) { try { drawNow(await api(url(what), "POST", {})); flash(done); } catch (e) { fail(e.message); } }
  async function load(all) {
    clearTimeout(shTimer);
    if (!Number(q("#sh-slot").value)) return;
    const u = url();
    try { const d = await api(u); if (u !== url()) return; drawNow(d); if (all) drawSettings(d); }
    catch (e) { if (all) q("#sh-now").innerHTML = `<div class="note">${esc(e.message)}</div>`; }
    const again = () => { if (pane.classList.contains("on") && !document.hidden) load(false); else shTimer = setTimeout(again, 5000); };
    shTimer = setTimeout(again, 5000);
  }
  q("#sh-slot").onchange = () => { q("#sh-set").innerHTML = q("#sh-hist").innerHTML = ""; load(true); };
  load(true);
}
