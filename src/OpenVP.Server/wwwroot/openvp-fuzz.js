// Random testing, in the Scripts tab (docs/random-testing.md). Uses the console's own helpers: $, esc, api, toast, openvpAuth and sel, the selected slot.
"use strict";
{
  const det = $("#fuzz-det"), pick = $("#fuzz-runs"), out = $("#fuzz-out");
  const WORD = { running: "Running", passed: "Nothing broke", failed: "Something broke", stopped: "Stopped", error: "Couldn't run" };
  let slot = 0, status = null, shown = null, timer = 0, asked = 0;
  const url = (more = "") => `/api/slots/${slot}/fuzz${more}`;
  const post = (more, body = {}) => api(url(more), { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) });
  const visible = () => det.open && !$("#scripts-sec").hidden;

  function buttons() {
    const may = ["Operate", "Signal", "Simulator"].every(p => openvpAuth.can(p));
    $("#fuzz-start").disabled = !may || !status?.ready; $("#fuzz-stop").disabled = !openvpAuth.can("Operate") || !status?.running;
  }
  function draw() {
    const list = (title, items) => items?.length ? `<div>${title}</div><ul>${items.map(i => `<li>${esc(i)}</li>`).join("")}</ul>` : "";
    $("#fuzz-ready").innerHTML = !status ? "" : list("<b>This slot can't be tested yet:</b>", status.problems) + list("Worth knowing:", status.notes);
    const keep = pick.value;
    pick.innerHTML = (status?.runs ?? []).map(r => `<option value="${esc(r.id)}">${esc(new Date(r.started).toLocaleString())}, seed ${esc(r.seed)}: ${esc(WORD[r.status] ?? r.status)}</option>`).join("");
    if ([...pick.options].some(o => o.value === keep)) pick.value = keep;
    pick.hidden = !pick.options.length;
    buttons();
  }
  function drawRun() {
    if (!shown) { out.innerHTML = ""; return; }
    const r = shown.run, f = shown.failure;
    out.innerHTML = `<p><b class="${r.status === "failed" || r.status === "error" ? "scr-bad" : ""}">${esc(WORD[r.status] ?? r.status)}</b>. ${esc(r.message)}</p>`
      + `<p class="muted">${esc(r.actionsDone)} of ${esc(r.actions)} actions, ${esc(r.programSeconds)} s of the program's time, seed ${esc(r.seed)}</p>`
      + (f?.steps?.length ? `<div>${f.repeatable ? "The shortest way there that was found:" : "What was done before it:"}</div><ol>${f.steps.map(s => `<li>${esc(s)}</li>`).join("")}</ol>${f.moreSteps ? `<p class="muted">and ${esc(f.moreSteps)} more</p>` : ""}` : "")
      + (f?.suite ? `<p><a href="${esc(url(`/${encodeURIComponent(r.id)}/suite`))}" download>Download as a test suite</a></p>` : "")
      + (shown.notes?.length ? `<ul class="muted">${shown.notes.map(n => `<li>${esc(n)}</li>`).join("")}</ul>` : "");
  }
  async function load(id) {
    clearTimeout(timer);
    if (!visible()) return;
    const n = slot, no = ++asked;
    try {
      const s = await api(url());
      if (n !== slot || no !== asked) return;
      status = s; draw();
      if (id) pick.value = id;
      const r = pick.value ? await api(url("/" + encodeURIComponent(pick.value))) : null;
      if (n !== slot || no !== asked) return;
      shown = r; drawRun();
      if (status.running) timer = setTimeout(load, 1000);
    } catch (e) { if (n === slot && no === asked) { $("#fuzz-ready").textContent = e.message; timer = setTimeout(load, 5000); } }
  }
  function choose() {
    if (!visible()) return;
    if (slot !== sel) { slot = sel; status = shown = null; pick.innerHTML = ""; draw(); drawRun(); }
    load();
  }
  $("#fuzz-start").onclick = async () => {
    if (!confirm("Test this slot with random input?\n\nIts program is restarted now and again at the end. NVRAM and User files are put back.")) return;
    const seed = $("#fuzz-seed").value.trim();
    try {
      const r = await post("", { actions: +$("#fuzz-actions").value || 200, seed: seed === "" ? null : +seed, rules: $("#fuzz-rules").value.split("\n").filter(l => l.trim()) });
      await load(r.run.id);
    } catch (e) { toast(e.message, { error: true }); load(); }
  };
  $("#fuzz-stop").onclick = async () => { try { await post("/stop"); load(); } catch (e) { toast(e.message, { error: true }); } };
  pick.onchange = () => load();
  det.addEventListener("toggle", choose);
  $("#wt-scripts").addEventListener("click", choose);
  document.addEventListener("openvp-me", buttons);
  const before = window.resetScripts;
  window.resetScripts = () => { before?.(); choose(); };
}
