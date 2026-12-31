"use strict";
// Something else instead of a broken device (docs/route-around.md): switching back (playbooks.html), and what an integrator confirmed (devices.html).

// Where the room uses something else now, with a button to go back. The person sees exactly what is switched first. Uses $, api, esc and fail of the page.
async function openvpSwitchBack(box, n, done) {
  let d;
  const turn = box._turn = (box._turn || 0) + 1;
  try { d = n ? await api(`/api/slots/${n}/alternatives`) : null; } catch (e) { d = null; }
  if (box._turn !== turn) return;
  const l = d?.switchBack || [], list = x => x.length ? `<ul style="margin:0;padding-left:20px">${x.map(t => `<li>${esc(t)}</li>`).join("")}</ul>` : "";
  box.hidden = !l.length;
  box.innerHTML = l.map((b, i) => `<div class="card" style="display:flex;flex-direction:column;gap:10px;overflow-wrap:anywhere"><b>${esc(b.text)}</b><div class="muted">${esc(b.by)} switched to it ${esc(new Date(b.at).toLocaleString())}.</div>
    ${list(b.notes)}<div><button data-back="${i}">Switch back…</button></div>
    <div data-sure="${i}" hidden><p style="margin:0 0 6px">${esc(b.question)}</p>${list(b.steps)}${b.whyNot ? `<div class="note">${esc(b.whyNot)}</div>` : `<div class="big" style="margin-top:10px"><button class="primary" data-go="${i}">${b.steps.length ? "Yes, switch back" : "Yes, it's over"}</button></div>`}</div></div>`).join("");
  for (const b of box.querySelectorAll("[data-back]")) b.onclick = () => { box.querySelector(`[data-sure="${b.dataset.back}"]`).hidden = false; b.hidden = true; box.querySelector(`[data-go="${b.dataset.back}"]`)?.focus(); };
  for (const b of box.querySelectorAll("[data-go]")) b.onclick = async () => {
    const x = l[b.dataset.go]; b.disabled = true; b.textContent = "Working on it…";
    try { const r = await api(`/api/slots/${n}/alternatives/switch-back/${encodeURIComponent(x.id)}`, "POST", { plan: x.plan }); await openvpSwitchBack(box, n, done); done(r); }
    catch (e) { fail(e.message); openvpSwitchBack(box, n, done); }
  };
}

// Devices, Run without it. Uses $, S, slot, api, esc, ask, say and setRows of devices.html.
if (document.getElementById("pane-without")) {
  $("#pane-without").insertAdjacentHTML("beforeend", `<style>#pane-without > * { flex:none; } #ra-list .card, #ra-sugs .card { display:flex; flex-direction:column; gap:6px; margin-bottom:10px; overflow-wrap:anywhere; }</style>
    <h2 style="font-size:15px;margin:14px 0 0">Use something else instead</h2>
    <div class="bar"><button id="ra-new" class="primary" data-perm="LoadProgram">Add an alternative…</button>
      <span class="muted">Another display, microphone or source for when one is broken. Fix a problem then offers it, and a person agrees before anything is switched. <a href="help.html#route-around" target="openvp-help">Help</a></span></div>
    <div id="ra-err" class="note" role="status" hidden></div><div id="ra-list"></div>
    <div id="ra-empty" class="muted card" hidden></div>
    <details id="ra-sugs-d" hidden><summary>Suggestions</summary><p class="muted">From devices of the same kind in the room model. None is offered to anybody until you confirm it.</p><div id="ra-sugs"></div></details>`);
  const dlg = document.createElement("dialog"); dlg.id = "ra-dlg";
  dlg.innerHTML = `<form method="dialog"><b id="ra-title"></b>
    <label>When this device is broken<select id="ra-device" required></select></label>
    <label>Use this instead, as people call it<input id="ra-name" maxlength="40" required placeholder="Side display" autocomplete="off"></label>
    <label>Which device is that? OpenVP then doesn't offer it when it isn't answering either<select id="ra-uses"></select></label>
    <div><b>Switch, in this order</b></div><div id="ra-steps" style="display:flex;flex-direction:column;gap:6px"></div>
    <fieldset id="ra-src-f" style="border:1px solid var(--line);border-radius:8px;margin:0;padding:8px 10px;min-width:0"><legend>Sources that need the broken device</legend><div class="muted">With one ticked, this is only offered while that source is selected. Leave all empty for a display or microphone.</div><div id="ra-src"></div></fieldset>
    <label>What people should know (may be empty)<input id="ra-guide" maxlength="500" autocomplete="off"></label>
    <label>Mark the room for (hours)<input id="ra-hours" type="number" min="0.25" max="336" step="any" required></label>
    <div class="muted">Saving confirms it, with your name. Try it once in the room.</div>
    <div id="ra-dlg-err" class="err" role="alert"></div>
    <div class="row"><button type="button" data-close>Cancel</button><button class="primary" id="ra-ok">Save and confirm</button></div></form>`;
  document.body.append(dlg); dlg.querySelector("[data-close]").onclick = () => dlg.close();
  let ra = null, edit = null;
  const nameOf = id => ra.devices.find(d => d.id === id)?.name || id;
  const same = (a, b) => a.action === b.action && (a.target || "room") === (b.target || "room") && (a.value || null) === (b.value || null);
  const stepText = s => ra.choices.find(c => same(c, s))?.text || `${s.target === "room" ? "Room" : nameOf(s.target)}: ${s.action}${s.value ? " " + s.value : ""}`;
  const card = (a, i, buttons, more = "") => `<div class="card" data-i="${i}"><div class="bar"><b>${esc(nameOf(a.device))} broken: ${esc(a.name)}</b><span class="sp"></span>${buttons}</div>
    <ol style="margin:0;padding-left:20px">${a.steps.map(s => `<li>${esc(stepText(s))}</li>`).join("")}</ol>${a.whileSources.length ? `<div>While ${esc(a.whileSources.join(" or "))} is selected</div>` : ""}${a.guidance ? `<div>People are told: ${esc(a.guidance)}</div>` : ""}${more}</div>`;
  window.openvpRoutes = async () => {
    const n = slot; let d;
    try { d = await api(S("/alternatives")); } catch (e) { if (n === slot) { $("#ra-err").textContent = e.message; $("#ra-err").hidden = false; } return; }
    if (n !== slot) return;
    ra = d; $("#ra-err").textContent = d.loadError || ""; $("#ra-err").hidden = !d.loadError; $("#ra-new").disabled = d.devices.length === 0;
    $("#ra-empty").hidden = d.alternatives.length > 0; $("#ra-empty").textContent = d.devices.length ? "Nothing is confirmed for this slot yet." : "This needs devices that are confirmed in the slot's room model.";
    setRows("#ra-list", d.alternatives.map((x, i) => card(x.alternative, i, `<button class="small" data-act="edit" data-perm="LoadProgram">Edit…</button><button class="small danger" data-act="del" data-perm="LoadProgram">Delete</button>`,
      `${x.problem ? `<div class="err">Not offered: ${esc(x.problem)}</div>` : ""}${x.alternative.confirmedBy ? `<small class="muted">Confirmed by ${esc(x.alternative.confirmedBy)} on ${esc(new Date(x.alternative.confirmedAt).toLocaleDateString())}.</small>` : ""}`)).join(""));
    $("#ra-sugs-d").hidden = !d.suggestions.length;
    setRows("#ra-sugs", d.suggestions.map((a, i) => card(a, i, `<button class="small" data-act="use" data-perm="LoadProgram">Look at it…</button>`)).join(""));
    openvpAuth.apply($("#pane-without"));
  };
  function open(a, id) {
    edit = id; $("#ra-title").textContent = id ? "Change an alternative" : "Use something else instead"; $("#ra-dlg-err").textContent = ra.whyNotConfirm || ""; $("#ra-ok").disabled = !!ra.whyNotConfirm;
    a ??= { device: ra.devices[0].id, name: "", uses: null, steps: [], whileSources: [], guidance: "", hours: 8 };
    const options = (on, none) => (none ? `<option value="">${none}</option>` : "") + ra.devices.map(d => `<option value="${esc(d.id)}"${d.id === on ? " selected" : ""}>${esc(d.name)}</option>`).join("");
    $("#ra-device").innerHTML = options(a.device); $("#ra-uses").innerHTML = options(a.uses, "None of these"); $("#ra-name").value = a.name;
    const all = [...ra.choices, ...a.steps.filter(s => !ra.choices.some(c => same(c, s))).map(s => ({ ...s, text: stepText(s) }))];
    $("#ra-steps").innerHTML = [0, 1, 2, 3].map(i => `<select aria-label="Step ${i + 1}"><option value="">${i ? "Nothing more" : "Choose what to switch"}</option>${all.map(c => `<option value="${esc(JSON.stringify({ action: c.action, target: c.target, value: c.value }))}"${a.steps[i] && same(c, a.steps[i]) ? " selected" : ""}>${esc(c.text)}</option>`).join("")}</select>`).join("");
    const names = [...new Set([...ra.sources, ...a.whileSources])]; $("#ra-src-f").hidden = !names.length;
    $("#ra-src").innerHTML = names.map(s => `<label class="inline"><input type="checkbox" value="${esc(s)}"${a.whileSources.includes(s) ? " checked" : ""}> ${esc(s)}</label>`).join("");
    $("#ra-guide").value = a.guidance || ""; $("#ra-hours").value = a.hours; dlg.showModal();
  }
  $("#ra-new").onclick = () => ra && open(null, null);
  $("#ra-sugs").addEventListener("click", e => { const a = ra?.suggestions[e.target.closest(".card")?.dataset.i]; if (a && e.target.dataset.act) open(a, null); });
  $("#ra-list").addEventListener("click", async e => {
    const a = ra?.alternatives[e.target.closest(".card")?.dataset.i]?.alternative, act = e.target.dataset.act; if (!a || !act) return;
    if (act === "edit") return open(a, a.id);
    if (!await ask(`Delete “${a.name}” as an alternative for “${nameOf(a.device)}”?`, "Delete")) return;
    try { await api(S(`/alternatives/${encodeURIComponent(a.id)}`), "DELETE"); } catch (err) { say(err.message); }
    openvpRoutes();
  });
  dlg.querySelector("form").onsubmit = async e => {
    e.preventDefault(); $("#ra-ok").disabled = true;
    const body = { device: $("#ra-device").value, name: $("#ra-name").value, uses: $("#ra-uses").value || null, steps: [...dlg.querySelectorAll("#ra-steps select")].map(s => s.value).filter(Boolean).map(v => JSON.parse(v)),
      whileSources: [...dlg.querySelectorAll("#ra-src input:checked")].map(i => i.value), guidance: $("#ra-guide").value, hours: Number($("#ra-hours").value) };
    try { await api(S("/alternatives") + (edit ? "/" + encodeURIComponent(edit) : ""), edit ? "PUT" : "POST", body); dlg.close(); openvpRoutes(); } catch (err) { $("#ra-dlg-err").textContent = err.message; }
    $("#ra-ok").disabled = false;
  };
}
