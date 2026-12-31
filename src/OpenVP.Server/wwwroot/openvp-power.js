"use strict";
// Devices, Restart a device (docs/power-cycle.md): how the power of each device is switched, and doing it. Part of devices.html, which has $, S, api, esc, ask, say and setRows.
$("#pane-power").innerHTML = `<style>#pw-list .card { display:flex; flex-direction:column; gap:6px; margin-bottom:10px; overflow-wrap:anywhere; } #pane-power ul, #pw-dlg ul { margin:0; padding-left:20px; } #pw-dlg fieldset { border:1px solid var(--line); border-radius:8px; display:flex; flex-direction:column; gap:8px; margin:0; padding:8px 10px; min-width:0; }</style>
  <div class="bar"><button id="pw-new" class="primary" data-perm="Simulator">Set up a device…</button><button id="pw-allow" data-perm="Admin">Outlet addresses…</button>
    <span class="muted">Takes the power of a stuck device away for a moment, through an outlet or network port that can be switched. Not tried with real outlets yet: test each one while you stand next to it. <a href="help.html#power-cycle" target="openvp-help">Help</a></span></div>
  <div id="pw-err" class="note" role="status" hidden></div><div id="pw-lost" hidden><button id="pw-looked" class="danger" data-perm="Admin">I have looked: every device has power</button></div><div id="pw-auto" class="muted" hidden></div><div id="pw-list" role="status" aria-live="polite"></div>
  <div id="pw-empty" class="muted card" hidden>No device of this slot is set up for this yet.</div>
  <details id="pw-hist-d" hidden><summary>What was done</summary><div id="pw-hist"></div></details>`;

const pwAct = (p, title) => `<fieldset id="pw-${p}"><b>${title}</b>
  <label>By<select data-f="kind"><option value="http">An HTTP request</option><option value="tcp">A text over TCP</option><option value="signal">A relay or signal of the program</option></select></label>
  <label data-k="http">Method<select data-f="method"><option>GET</option><option>POST</option><option>PUT</option><option>PATCH</option></select></label>
  <label data-k="http">Address<input data-f="url" class="mono" placeholder="http://192.168.1.40/outlet/3/${p}" autocomplete="off"></label>
  <label data-k="http">Header, if one is needed<input data-f="header" class="mono" placeholder="X-Key: {password}" autocomplete="off"></label>
  <label data-k="http" data-m>Content type<input data-f="contentType" class="mono" placeholder="application/json" autocomplete="off"></label>
  <label data-k="http" data-m>Body<textarea data-f="body" class="mono" rows="2"></textarea></label>
  <label data-k="tcp">Address<input data-f="address" class="mono" placeholder="192.168.1.40:23" autocomplete="off"></label>
  <label data-k="tcp">Text to send (\\r and \\n for the ends of lines)<input data-f="text" class="mono" autocomplete="off"></label>
  <label data-k="tcp">The answer has to contain (may be empty)<input data-f="expect" class="mono" autocomplete="off"></label>
  <label data-k="signal">Control or signal<input data-f="signal" class="mono" autocomplete="off"></label>
  <label data-k="signal">Value (0, 1 or pulse)<input data-f="value" class="mono" autocomplete="off"></label></fieldset>`;
const pwDlg = document.createElement("dialog"), pwAsk = document.createElement("dialog"), pwAllow = document.createElement("dialog");
pwDlg.id = "pw-dlg";
pwDlg.innerHTML = `<form method="dialog"><b id="pw-title"></b>
  <label>Device, as people call it<input id="pw-device" maxlength="80" required placeholder="Codec" autocomplete="off"></label>
  <label>The watched device that tells whether it is back (empty: the one with the same name)<input id="pw-watch" maxlength="200" list="pw-watches" autocomplete="off"><datalist id="pw-watches"></datalist></label>
  ${pwAct("off", "Switch it off")}
  <label class="inline"><input type="checkbox" id="pw-self"> The outlet switches it on again by itself</label>
  ${pwAct("on", "Switch it on")}
  <label id="pw-secs-l">Without power for (seconds)<input id="pw-secs" type="number" min="3" max="600" required></label>
  <label>User name, for an HTTP sign-in<input id="pw-user" maxlength="200" autocomplete="off"></label>
  <label>Password<input id="pw-pass" type="password" maxlength="1000" autocomplete="new-password"></label>
  <div class="muted">Write {password} where the password belongs in an address, header, body or text. It is kept apart from the slot's files and only sent to these addresses.</div>
  <label class="inline"><input type="checkbox" id="pw-cert"> Accept a certificate that can't be checked (https)</label>
  <label>Time to answer again (seconds)<input id="pw-check" type="number" min="0" max="900" required></label>
  <label>At most this often in 24 hours<input id="pw-max" type="number" min="1" max="10" required></label>
  <label>What to think of first<input id="pw-caution" maxlength="300" autocomplete="off"></label>
  <label class="inline"><input type="checkbox" id="pw-never"> Do not cycle: never switch this one</label>
  <div class="muted">Saving approves it, with your name. OpenVP must not get its own power, or its network, from this outlet.</div>
  <div id="pw-dlg-err" class="err" role="alert"></div>
  <div class="row"><button type="button" data-close>Cancel</button><button class="primary">Save and approve</button></div></form>`;
pwAsk.innerHTML = `<form method="dialog"><b id="pw-ask-t"></b><div id="pw-ask-w"></div><label class="inline" id="pw-ask-use-l"><input type="checkbox" id="pw-ask-use"> Also if someone may be using the room</label>
  <div id="pw-ask-err" class="err" role="alert"></div><div class="row"><button type="button" data-close>Cancel</button><button class="primary danger">Restart it</button></div></form>`;
pwAllow.innerHTML = `<form method="dialog"><b>Outlet addresses OpenVP may use</b><div class="muted">One per line: 192.168.1.40, 192.168.1.40:80 or 192.168.1.0/28. Only private addresses, never this computer. OpenVP sends switching commands nowhere else.</div>
  <label>Addresses<textarea id="pw-allowed" class="mono" rows="6"></textarea></label><div id="pw-allow-err" class="err" role="alert"></div>
  <div class="row"><button type="button" data-close>Cancel</button><button class="primary">Save</button></div></form>`;
for (const d of [pwDlg, pwAsk, pwAllow]) { document.body.append(d); d.querySelector("[data-close]").onclick = () => d.close(); }

let pw = null, pwEdit = null, pwGo = null;
const pwList = l => l.length ? `<ul>${l.map(x => `<li>${esc(x)}</li>`).join("")}</ul>` : "";
const PW_PHASE = { off: "Switching it off…", waiting: "Without power now…", on: "Switching it on…", checking: "It has power again. Waiting for its answer…" };
async function refreshPower() {
  const n = slot; let d;
  try { d = await api(S("/power-cycle")); } catch (e) { if (n === slot) { $("#pw-err").textContent = e.message; $("#pw-err").hidden = false; } return; }
  if (n !== slot) return;
  pw = d; $("#pw-err").textContent = d.loadError || ""; $("#pw-err").hidden = !d.loadError; $("#pw-empty").hidden = d.devices.length > 0;
  $("#pw-lost").hidden = !d.lost; $("#pw-auto").textContent = d.cantTell || ""; $("#pw-auto").hidden = !d.cantTell || !d.devices.length;
  const owedCard = x => `<div class="card" data-owed="${esc(x.id)}"><div class="bar"><b>${esc(x.device)}</b><span class="sp"></span><button data-act="on" data-perm="Operate">Switch it on</button><button data-act="has" data-perm="Operate">It has power</button></div>
    <div class="err">OpenVP switched it off ${esc(new Date(x.since).toLocaleString())} and hasn't been able to switch it on again. It isn't set up here any more. Look whether it has power.</div></div>`;
  setRows("#pw-list", d.owed.filter(x => !x.listed).map(owedCard).join("") + d.devices.map(x => `<div class="card" data-id="${esc(x.id)}"><div class="bar"><b>${esc(x.device)}</b>${x.doNotCycle ? ` <span class="pill warn">do not cycle</span>` : ""}<span class="sp"></span>
    <button class="primary" data-act="go" data-perm="Operate" ${x.running || x.doNotCycle || x.powerOwed ? "hidden" : ""} ${x.whyNot ? "disabled" : ""}>Restart it…</button>${(x.setup?.on && !x.doNotCycle) || x.powerOwed ? `<button data-act="on" data-perm="Operate" ${x.running && x.running.phase !== "on" ? "hidden" : ""}>Switch it on</button>` : ""}${x.powerOwed ? `<button data-act="has" data-perm="Operate">It has power</button>` : ""}
    <button class="small" data-act="edit" data-perm="Simulator">Edit…</button><button class="small danger" data-act="del" data-perm="Simulator">Delete</button></div>
    ${x.running ? `<div class="note">${esc(PW_PHASE[x.running.phase] || "Working on it…")}</div>` : ""}${x.powerOwed ? `<div class="err">It may still be without power. OpenVP tries to switch it on every 10 minutes. If you have switched it on by hand, choose “It has power”.</div>` : ""}
    ${x.whyNot && !x.running && !x.doNotCycle ? `<div class="muted">${esc(x.whyNot)}</div>` : ""}${x.last ? `<div>${esc(new Date(x.last.started).toLocaleString())}: ${esc(x.last.text || "")}</div>` : ""}
    <small class="muted">${x.onByItself ? "The outlet switches it on by itself" : `${x.offSeconds} s without power`}, at most ${x.maxPerDay} times in 24 hours (${x.lastDay} so far). ${x.imported ? "Came with an import: look at it again and save it." : `Approved by ${esc(x.approvedBy || "nobody known")}.`}</small></div>`).join(""));
  $("#pw-hist-d").hidden = !d.runs.length;
  setRows("#pw-hist", pwList(d.runs.map(r => `${new Date(r.started).toLocaleString()}, ${r.automatic ? "OpenVP by itself" : r.by}: ${r.text || r.device + " is being restarted"}`)));
  openvpAuth.apply($("#pane-power"));
}
$("#pw-list").addEventListener("click", async e => {
  const card = e.target.closest(".card"), x = pw?.devices.find(d => d.id === card?.dataset.id) || pw?.owed.find(d => d.id === card?.dataset.owed), act = e.target.dataset.act; if (!x || !act) return;
  if (act === "has") {
    if (!await ask(`Have you seen that “${x.device}” has power? OpenVP stops trying to switch it on.`, "It has power")) return;
    try { await api(S(`/power-cycle/${encodeURIComponent(x.id)}/has-power`), "POST", { confirm: true }); } catch (err) { say(err.message); }
    return refreshPower();
  }
  if (act === "edit") return pwOpen(x);
  if (act === "go") {
    pwGo = x; $("#pw-ask-t").textContent = `Take the power of “${x.device}” away ${x.onByItself ? "for a moment" : `for ${x.offSeconds} seconds`}?`; $("#pw-ask-w").innerHTML = pwList(x.warnings); $("#pw-ask-err").textContent = "";
    $("#pw-ask-use").checked = false; $("#pw-ask-use-l").hidden = true; return pwAsk.showModal();
  }
  if (act === "del" && !await ask(`Delete how the power of “${x.device}” is switched?`, "Delete")) return;
  if (act === "on" && !await ask(`Switch “${x.device}” on?`, "Switch it on")) return;
  try { await api(S(`/power-cycle/${encodeURIComponent(x.id)}`) + (act === "on" ? "/on" : ""), act === "on" ? "POST" : "DELETE", act === "on" ? {} : undefined); } catch (err) { say(err.message); }
  refreshPower();
});
pwAsk.querySelector("form").onsubmit = async e => {
  e.preventDefault(); const b = pwAsk.querySelector(".primary"); b.disabled = true;
  try { await api(S(`/power-cycle/${encodeURIComponent(pwGo.id)}/start`), "POST", { confirm: true, evenIfInUse: $("#pw-ask-use").checked }); pwAsk.close(); }
  catch (err) { $("#pw-ask-err").textContent = err.message; $("#pw-ask-use-l").hidden = false; }
  b.disabled = false; refreshPower();
};
function pwFields() {
  $("#pw-on").hidden = $("#pw-secs-l").hidden = $("#pw-self").checked;
  for (const f of [$("#pw-off"), $("#pw-on")]) {
    const k = f.querySelector("[data-f=kind]").value, get = f.querySelector("[data-f=method]").value === "GET";
    for (const l of f.querySelectorAll("[data-k]")) l.hidden = l.dataset.k !== k || ("m" in l.dataset && get);
  }
}
pwDlg.addEventListener("change", pwFields);
const pwRead = f => Object.fromEntries([...f.querySelectorAll("[data-k]:not([hidden]) [data-f], [data-f=kind]")].map(i => [i.dataset.f, i.value || null]));
const pwFill = (f, a) => { for (const i of f.querySelectorAll("[data-f]")) i.value = a?.[i.dataset.f] ?? { kind: "http", method: "GET" }[i.dataset.f] ?? ""; };
function pwOpen(x) {
  const s = x?.setup || {}; pwEdit = x?.id ?? null;
  $("#pw-title").textContent = x ? `Restart “${x.device}”` : "Set up a device"; $("#pw-watches").innerHTML = (pw?.watched || []).map(w => `<option value="${esc(w)}">`).join("");
  $("#pw-device").value = x?.device || ""; $("#pw-watch").value = s.watch || ""; pwFill($("#pw-off"), s.off); pwFill($("#pw-on"), s.on); $("#pw-self").checked = !!x && !s.on; $("#pw-secs").value = x?.offSeconds ?? 15;
  $("#pw-user").value = s.username || ""; $("#pw-pass").value = ""; $("#pw-pass").placeholder = s.hasPassword ? "saved; leave empty to keep it" : ""; $("#pw-cert").checked = !!s.anyCertificate;
  $("#pw-check").value = x?.checkSeconds ?? 180; $("#pw-max").value = x?.maxPerDay ?? 3; $("#pw-caution").value = x?.caution || ""; $("#pw-never").checked = !!x?.doNotCycle; $("#pw-dlg-err").textContent = ""; pwFields(); pwDlg.showModal();
}
$("#pw-new").onclick = () => pwOpen(null);
$("#pw-looked").onclick = async () => {
  if (!await ask("Have you looked at every device that OpenVP can restart, in every room, and does each have power?", "Every device has power")) return;
  try { await api("/api/power-cycle/looked", "POST", { confirm: true }); } catch (err) { say(err.message); }
  refreshPower();
};
pwDlg.querySelector("form").onsubmit = async e => {
  e.preventDefault(); const v = s => $(s).value;
  const body = { device: v("#pw-device"), watch: v("#pw-watch") || null, off: pwRead($("#pw-off")), on: $("#pw-self").checked ? null : pwRead($("#pw-on")), offSeconds: Number(v("#pw-secs")), checkSeconds: Number(v("#pw-check")), maxPerDay: Number(v("#pw-max")),
    username: v("#pw-user") || null, password: v("#pw-pass") || null, anyCertificate: $("#pw-cert").checked, caution: v("#pw-caution") || null, doNotCycle: $("#pw-never").checked };
  try { await api(S("/power-cycle") + (pwEdit ? "/" + encodeURIComponent(pwEdit) : ""), pwEdit ? "PUT" : "POST", body); pwDlg.close(); refreshPower(); } catch (err) { $("#pw-dlg-err").textContent = err.message; }
};
$("#pw-allow").onclick = async () => {
  try { $("#pw-allowed").value = (await api("/api/power-cycle/allowed")).allowed.join("\n"); $("#pw-allow-err").textContent = ""; pwAllow.showModal(); } catch (e) { say(e.message); }
};
pwAllow.querySelector("form").onsubmit = async e => {
  e.preventDefault();
  try { await api("/api/power-cycle/allowed", "PUT", { allowed: $("#pw-allowed").value.split("\n") }); pwAllow.close(); } catch (err) { $("#pw-allow-err").textContent = err.message; }
};
