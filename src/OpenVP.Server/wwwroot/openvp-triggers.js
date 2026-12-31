// Triggers, under the script editor in the console's slot tools (docs/triggers.md). Uses the console's own helpers: $, esc, api, toast, openvpAuth and sel, the selected slot.
"use strict";
{
  const box = $("#trg"), pane = $("#scripts-sec");
  const WHEN = { expression: "an expression becomes true", exception: "the program throws an exception", crash: "the program crashes", deviceSilent: "a watched device stops answering", deviceFault: "a device reports a fault", alert: "there is an alert about this slot" };
  const STATE = { off: "Off", expired: "Ended", on: "On", waiting: "Waiting", running: "Running" };
  const OUTCOME = { done: "Done", failed: "Failed", skipped: "Nothing done" };
  let slot = 0, data = null, scripts = [], asked = 0;

  document.head.insertAdjacentHTML("beforeend", `<style>
    #trg { border-top:1px solid var(--line); margin-top:16px; padding-top:12px; }
    #trg h3 { margin:0; font-size:15px; } #trg form b { font-size:13px; } #trg h4 { margin:14px 0 4px; font-size:13px; }
    #trg .trg-row { display:flex; flex-wrap:wrap; gap:4px 10px; align-items:center; padding:8px 0; border-bottom:1px solid var(--line); }
    #trg .trg-what { flex:1 1 260px; min-width:0; overflow-wrap:anywhere; font-size:13px; } #trg .trg-bad { color:var(--err-fg, #c33); }
    #trg form { display:grid; gap:10px; max-width:640px; padding:12px 0; } #trg form label { display:grid; gap:3px; font-size:13px; } #trg form label.trg-tick { display:flex; gap:8px; align-items:center; }
    #trg form input:not([type=checkbox]), #trg form select { width:100%; box-sizing:border-box; min-width:0; } #trg .trg-nums { display:grid; grid-template-columns:repeat(auto-fit, minmax(170px, 1fr)); gap:10px; }
    #trg [hidden] { display:none !important; }
  </style>`);
  box.innerHTML = `<div class="bar"><h3>Triggers</h3><span class="muted">When this happens, do that, even when nobody is here.</span><span style="flex:1"></span><button id="trg-add">Add trigger</button></div>
    <div id="trg-problem" class="trg-bad"></div><div id="trg-list"></div>
    <form id="trg-form" hidden>
      <label>Name <input name="name" maxlength="80" required></label>
      <label>When <select name="type">${Object.entries(WHEN).map(([k, v]) => `<option value="${k}">${v}</option>`).join("")}</select></label>
      <label data-for="expression">Expression <input name="expression" class="mono" maxlength="500" placeholder="Room_On=1 && Lamp_fb=0 for 5s"></label>
      <label data-for="exception crash alert">Only with this text in it (optional) <input name="contains" maxlength="200"></label>
      <label data-for="deviceSilent deviceFault">Only this device, by its full name (optional) <input name="device" maxlength="200"></label>
      <label data-for="deviceFault">Only this fault code (optional) <input name="code" maxlength="200"></label>
      <label data-for="alert">Only these kinds of alert, with commas between them (optional) <input name="kinds" placeholder="slot.stuck, device.offline"></label>
      <div><b>Do</b>
        <label class="trg-tick"><input type="checkbox" name="flight"> Save a flight capture</label>
        <label class="trg-tick"><input type="checkbox" name="snapshot"> Take a snapshot of the slot</label>
        <label class="trg-tick"><input type="checkbox" name="note"> Write a note in the log</label>
        <label data-tick="note">Note <input name="text" maxlength="300"></label>
        <label class="trg-tick"><input type="checkbox" name="script"> Run a script</label>
        <label data-tick="script">Script <select name="scriptId"></select><span class="muted">If it changes things in the room it needs a <code>live</code> block.</span></label>
      </div>
      <div class="trg-nums">
        <label>Wait before acting (seconds) <input type="number" name="debounceSeconds" min="0" max="3600" required></label>
        <label>Pause after a run (seconds) <input type="number" name="cooldownSeconds" min="5" max="86400" required></label>
        <label>Runs an hour, at most <input type="number" name="maxPerHour" min="1" max="60" required></label>
        <label>Ends on (optional) <input type="datetime-local" name="expires"></label>
      </div>
      <label class="trg-tick"><input type="checkbox" name="enabled"> On</label>
      <div id="trg-error" class="trg-bad" role="alert"></div>
      <div class="bar"><button class="primary">Save trigger</button><button type="button" id="trg-cancel">Cancel</button></div>
    </form>
    <div id="trg-past"></div>`;
  const form = $("#trg-form"), f = form.elements;
  let editing = null;

  const url = (id = "") => `/api/slots/${slot}/triggers${id ? "/" + encodeURIComponent(id) : ""}`;
  const send = (id, body, method) => api(url(id), { method, headers: { "content-type": "application/json" }, body: body && JSON.stringify(body) });
  const when = t => t ? new Date(t).toLocaleString() : "";
  const doing = a => a.type === "script" ? `run the script “${scripts.find(s => s.id === a.scriptId)?.name ?? "(deleted)"}”` : a.type === "flight" ? "save a flight capture" : a.type === "snapshot" ? "take a snapshot" : `write “${a.text}” in the log`;

  function draw() {
    const can = openvpAuth.can("Schedule");
    $("#trg-add").disabled = !can || data.triggers.length >= data.max;
    $("#trg-problem").textContent = data.problem ?? "";
    $("#trg-list").innerHTML = data.triggers.map(t => `<div class="trg-row" data-id="${esc(t.id)}">
      <span class="pill ${t.state === "off" || t.state === "expired" ? "off" : "ok"}">${esc(STATE[t.state] ?? t.state)}</span>
      <div class="trg-what"><b>${esc(t.name)}</b><br>When ${esc(t.whenText)}: ${esc(t.then.map(doing).join(", "))}.
        ${t.offReason ? `<div class="trg-bad">Switched off by OpenVP. ${esc(t.offReason)} Look at it before you switch it on; then it runs for you.</div>` : ""}${t.problem ? `<div class="trg-bad">${esc(t.problem)}</div>` : ""}
        <div class="muted">${t.lastRun ? "Last run " + esc(when(t.lastRun)) : "Hasn't run yet"}${t.expires ? ", ends " + esc(when(t.expires)) : ""}. Saved by ${esc(t.by || "someone")}.</div></div>
      <button data-do="toggle" ${can ? "" : "disabled"}>${t.enabled ? "Switch off" : "Switch on"}</button><button data-do="edit" ${can ? "" : "disabled"}>Edit</button><button data-do="delete" ${can ? "" : "disabled"}>Delete</button></div>`).join("")
      || `<div class="muted" style="padding:6px 0">No triggers in this slot.</div>`;
    $("#trg-past").innerHTML = data.history.length ? `<h4>What happened</h4>` + data.history.slice(0, 30).map(h => `<div class="trg-row"><span class="pill ${h.outcome === "done" ? "pass" : h.outcome === "failed" ? "fail" : "off"}">${esc(OUTCOME[h.outcome] ?? h.outcome)}</span>
      <div class="trg-what"><b>${esc(h.name)}</b> <span class="muted">${esc(when(h.last ?? h.time))}${h.count > 1 ? `, ${esc(h.count)} times` : ""}</span><br>${esc(h.event)}<br><span class="muted">${esc(h.results.join(" "))}</span></div></div>`).join("") : "";
  }

  async function load() {
    const n = slot, no = ++asked;
    try {
      const [d, s] = await Promise.all([api(url()), api(`/api/slots/${n}/scripts`)]);
      if (n !== slot || no !== asked) return;
      const text = JSON.stringify([d, s.scripts.map(x => [x.id, x.name])]);
      if (data && load.last === text) return;   // nothing new: leave the buttons under the pointer alone
      load.last = text; data = d; scripts = s.scripts; draw();
    } catch (e) { if (!data) $("#trg-problem").textContent = e.message; }
  }

  function fields() {
    for (const e of form.querySelectorAll("[data-for]")) e.hidden = !e.dataset.for.split(" ").includes(f.type.value);
    for (const e of form.querySelectorAll("[data-tick]")) e.hidden = !f[e.dataset.tick].checked;
  }
  function edit(t) {
    editing = t?.id ?? null;
    form.reset();
    const has = type => t?.then.find(a => a.type === type);
    f.name.value = t?.name ?? ""; f.type.value = t?.when.type ?? "expression";
    for (const k of ["expression", "contains", "device", "code"]) f[k].value = t?.when[k] ?? "";
    f.kinds.value = (t?.when.kinds ?? []).join(", ");
    for (const k of ["flight", "snapshot", "note", "script"]) f[k].checked = !!has(k);
    f.text.value = has("note")?.text ?? "";
    f.scriptId.innerHTML = `<option value="">Choose…</option>` + scripts.map(s => `<option value="${esc(s.id)}">${esc(s.name)}</option>`).join("");
    f.scriptId.value = has("script")?.scriptId ?? "";
    f.debounceSeconds.value = t?.debounceSeconds ?? 0; f.cooldownSeconds.value = t?.cooldownSeconds ?? 60; f.maxPerHour.value = t?.maxPerHour ?? 6;
    if (t?.expires) { const d = new Date(t.expires); f.expires.value = new Date(d - d.getTimezoneOffset() * 60000).toISOString().slice(0, 16); }
    f.enabled.checked = !!t?.enabled;
    $("#trg-error").textContent = ""; fields(); form.hidden = false; f.name.focus();
  }
  form.onchange = fields;
  $("#trg-cancel").onclick = () => { form.hidden = true; };
  $("#trg-add").onclick = () => edit(null);
  form.onsubmit = async e => {
    e.preventDefault();
    const type = f.type.value, n = slot;
    const w = { type };
    for (const k of ["expression", "contains", "device", "code"]) if (!f[k].closest("label").hidden && f[k].value.trim()) w[k] = f[k].value;
    if (type === "alert") w.kinds = f.kinds.value.split(",").map(s => s.trim()).filter(Boolean);
    const then = [];   // the capture first: it is about what just happened
    for (const k of ["flight", "snapshot"]) if (f[k].checked) then.push({ type: k });
    if (f.note.checked) then.push({ type: "note", text: f.text.value });
    if (f.script.checked) then.push({ type: "script", scriptId: f.scriptId.value });
    const body = { name: f.name.value, when: w, then, debounceSeconds: +f.debounceSeconds.value, cooldownSeconds: +f.cooldownSeconds.value, maxPerHour: +f.maxPerHour.value, expires: f.expires.value ? new Date(f.expires.value).toISOString() : "", enabled: f.enabled.checked };
    try { await send(editing, body, editing ? "PUT" : "POST"); if (n === slot) { form.hidden = true; load(); } }
    catch (x) { $("#trg-error").textContent = x.message; }
  };
  $("#trg-list").onclick = async e => {
    const b = e.target.closest("button"), t = b && data.triggers.find(x => x.id === b.closest("[data-id]").dataset.id);
    if (!t) return;
    if (b.dataset.do === "edit") return edit(t);
    try {
      if (b.dataset.do === "delete") { if (!confirm(`Delete the trigger “${t.name}”?`)) return; await send(t.id, null, "DELETE"); if (editing === t.id) form.hidden = true; }
      else {
        if (!t.enabled && t.actsOnRoom && !confirm(`Switch on “${t.name}”?\n\nIts script changes things in the room by itself, also when nobody is watching.`)) return;
        await send(t.id, { enabled: !t.enabled }, "PUT");
      }
      load();
    } catch (x) { toast(x.message, { error: true }); }
  };

  const visible = () => !pane.hidden && !document.hidden && !$("#workspace").classList.contains("collapsed");
  window.resetTriggers = () => { slot = sel; data = null; load.last = ""; form.hidden = true; for (const id of ["#trg-list", "#trg-past"]) $(id).innerHTML = ""; $("#trg-problem").textContent = ""; $("#trg-add").disabled = true; if (visible()) load(); };
  resetTriggers();
  $("#wt-scripts").addEventListener("click", () => load());
  setInterval(() => { if (visible()) load(); }, 4000);
}
