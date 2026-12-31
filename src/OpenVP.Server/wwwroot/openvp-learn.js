// "Learn from traffic…" on the Devices page: proposes a simulator from recorded traffic (docs/learned-simulators.md).
// Uses the page's own $, esc, api, S, refreshSims and openEdit. Everything shown comes from devices, so all of it is escaped.
(() => {
  document.body.insertAdjacentHTML("beforeend", `
<dialog id="ln-dlg" class="wide" aria-labelledby="ln-title"><form method="dialog" id="ln-form">
  <b id="ln-title">Learn a simulator from traffic</b>
  <div class="muted">OpenVP pairs what the program sent with what the device answered and proposes rules. Look them over before you use them. Nothing is attached by itself.</div>
  <label>Traffic<select id="ln-src"></select></label>
  <div id="ln-paste" hidden style="display:flex;flex-direction:column;gap:8px">
    <label>Log, a message per line<textarea id="ln-log" rows="7" spellcheck="false" placeholder="10:15:02.120 TX PWR?\\r&#10;10:15:02.180 RX PWR=1\\r"></textarea></label>
    <label>COM port or address it is about (may be empty)<input id="ln-port" autocomplete="off" placeholder="COM-01 or 192.168.1.50:23"></label>
  </div>
  <div class="bar"><button type="button" id="ln-go" class="primary">Learn</button> <span id="ln-hint" class="muted"></span></div>
  <div id="ln-err" class="err" role="alert"></div>
  <div id="ln-out" style="display:flex;flex-direction:column;gap:8px"></div>
  <div class="row"><button type="button" id="ln-close">Close</button><button type="button" id="ln-add" class="primary" hidden>Add, switched off, and edit…</button></div>
</form></dialog>`);
  const PILL = { high: "ok", medium: "warn", low: "err" }, WORD = { high: "sure", medium: "likely", low: "check this" };
  let found = null;
  $("#ln-paste").style.display = "none";

  $("#sim-learn").onclick = async () => {
    found = null; $("#ln-out").innerHTML = ""; $("#ln-err").textContent = ""; $("#ln-add").hidden = true;
    let d; try { d = await api(S("/simulators/learn")); } catch (e) { say(e.message); return; }
    const kind = p => p.kind === "com" ? "COM port" : p.kind.toUpperCase();
    $("#ln-src").innerHTML = d.ports.map(p => `<option value="port:${esc(p.port)}">${kind(p)} ${esc(p.port)}: ${p.sent} sent, ${p.received} received</option>`).join("")
      + d.captures.map(c => `<option value="cap:${esc(c.id)}">Flight recorder, ${esc(new Date(c.triggeredAt).toLocaleString())}: ${esc(c.reason.slice(0, 80))}</option>`).join("")
      + `<option value="paste">A log I paste…</option>`;
    $("#ln-src").onchange(); $("#ln-dlg").showModal();
  };
  $("#ln-src").onchange = () => {
    const v = $("#ln-src").value, paste = v === "paste";
    $("#ln-paste").hidden = !paste; $("#ln-paste").style.display = paste ? "flex" : "none";
    $("#ln-hint").textContent = v.startsWith("port:") && !/COM/i.test(v) ? "Connections keep whole texts only while this page is open: leave it open and use the room for a while first." : v.startsWith("port:") ? "The more the room was used, the better: every source, volume up and down, on and off." : "";
  };
  $("#ln-close").onclick = () => $("#ln-dlg").close();

  $("#ln-go").onclick = async () => {
    const v = $("#ln-src").value, body = v === "paste" ? { log: $("#ln-log").value, port: $("#ln-port").value.trim() || null } : v.startsWith("cap:") ? { captureId: v.slice(4), port: $("#ln-which")?.value || null } : { port: v.slice(5) };
    $("#ln-err").textContent = ""; $("#ln-go").disabled = true;
    try { found = await api(S("/simulators/learn"), "POST", body); draw(v); }
    catch (e) { found = null; $("#ln-out").innerHTML = ""; $("#ln-add").hidden = true; $("#ln-err").textContent = e.message; }
    $("#ln-go").disabled = false;
  };

  function draw(src) {
    const f = found, h = f.heldBack;
    const which = src.startsWith("cap:") && f.ports.length > 1 ? `<label>Port in the capture<select id="ln-which">${f.ports.map(p => `<option value="${esc(p.port)}" ${p.port === f.port ? "selected" : ""}>${esc(p.port)} (${p.sent} sent, ${p.received} received)</option>`).join("")}</select></label>` : "";
    const misses = h && h.misses.length ? `<details><summary>What it got wrong (${h.tested - h.right})</summary>${h.misses.map(m => `<div class="mono">${esc(m.sent)} → ${esc(m.device)}<br><span class="muted">simulator: ${m.simulator ? esc(m.simulator) : "no answer"}</span></div>`).join("")}</details>` : "";
    $("#ln-out").innerHTML = `${which}
      <div class="card"><b>${h ? `${h.percent}% right on traffic it hadn't seen` : "Not tried"}</b><div class="muted">${esc(f.heldBackNote)}${h && h.newCommands ? ` ${h.newCommands} of them were commands that hadn't come up before.` : ""}</div>${misses}</div>
      ${f.redirect ? `<div class="muted">The program connects to ${esc(f.redirect)}. For the simulator to answer, switch it on and add a redirect from that address to it, on the Redirects tab.</div>` : ""}
      ${f.notes.length ? `<ul class="muted" style="margin:0;padding-left:18px">${f.notes.map(n => `<li>${esc(n)}</li>`).join("")}</ul>` : ""}
      <b>${f.rules.length} ${f.rules.length === 1 ? "rule" : "rules"}</b>
      ${f.rules.map((r, i) => `<div class="card" style="overflow-wrap:anywhere"><span class="pill ${PILL[r.confidence]}">${WORD[r.confidence]}</span>${r.everySeconds ? ` <span class="pill">asked every ${r.everySeconds} s</span>` : ""}
        <span class="mono">${esc(r.match)} → ${esc(f.simulator.rules[i].reply) || "(no answer)"}</span><div class="muted">${esc(r.why)}</div>
        <details><summary>Seen</summary>${r.examples.map(x => `<div class="mono">${esc(x)}</div>`).join("")}</details></div>`).join("")}`;
    if ($("#ln-which")) $("#ln-which").onchange = () => $("#ln-go").click();
    $("#ln-add").hidden = false;
  }

  $("#ln-add").onclick = async () => {
    try {
      const s = await api(S("/simulators"), "POST", found.simulator);
      $("#ln-dlg").close(); await refreshSims(); openEdit(s);
    } catch (e) { $("#ln-err").textContent = e.message; }
  };
})();
