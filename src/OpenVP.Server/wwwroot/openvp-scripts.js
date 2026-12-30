// The Scripts tab of the console's slot tools (docs/scripts.md). Uses the console's own helpers: $, esc, api, toast, openvpAuth and sel, the selected slot.
"use strict";
{
  const box = $("#scripts-sec"), text = $("#scr-text"), pick = $("#scr-pick"), vers = $("#scr-ver"), out = $("#scr-log");
  const STARTER = `{
  "name": "My script",
  "vars": { "times": 3 },
  "steps": [
    { "for": "i", "from": 1, "to": "\${times}", "do": [
      { "log": "Round \${i}" },
      { "wait": 500 }
    ] }
  ],
  "teardown": []
}
`;
  const STATUS = { running: "Running", done: "Finished", failed: "Failed", error: "Went wrong", stopped: "Stopped" };
  const drafts = new Map();   // slot -> { id, version, saved, text }: what you typed stays when you look at another slot
  let slot = 0, list = [], run = null, after = 0, timer = 0, asked = 0;

  const url = (more = "") => `/api/slots/${slot}/scripts${more}`;
  const send = (more, body, method = "POST") => api(url(more), { method, headers: { "content-type": "application/json" }, body: JSON.stringify(body) });
  const cur = () => drafts.get(slot);
  const dirty = d => d && d.text !== d.saved;
  const shown = () => !box.hidden;

  function problems(title, items, ok) {
    $("#scr-problems").innerHTML = title ? `<div class="${ok ? "muted" : "scr-bad"}"><b>${esc(title)}</b>${items?.length ? `<ul>${items.map(p => `<li>${esc(p.where ? p.where + ": " + p.message : p)}</li>`).join("")}</ul>` : ""}</div>` : "";
  }
  function buttons() {
    const d = cur(), can = openvpAuth.can("Signal"), busy = run?.status === "running";
    $("#scr-save").disabled = !can || (!!d?.id && !dirty(d)); $("#scr-run").disabled = !can || busy; $("#scr-stop").disabled = !can || !busy;
    $("#scr-del").disabled = !can || !d?.id; text.readOnly = !can;
    $("#scr-dirty").textContent = d && dirty(d) ? "not saved" : "";
  }
  function drawList() {
    const d = cur();
    pick.innerHTML = `<option value="">New script</option>` + list.map(s => `<option value="${esc(s.id)}">${esc(s.name)}</option>`).join("");
    pick.value = d?.id ?? "";
    buttons();
  }
  function open(d) { drafts.set(slot, d); text.value = d.text; vers.hidden = !d.versions; vers.innerHTML = (d.versions ?? []).map(v => `<option value="${v.version}">Version ${v.version}, ${esc(new Date(v.saved).toLocaleString())}${v.by ? ", " + esc(v.by) : ""}</option>`).join(""); problems(); drawList(); }
  const fresh = () => ({ id: null, version: 0, saved: STARTER, text: STARTER, versions: null });
  const opened = s => ({ id: s.id, version: s.latest, saved: s.source, text: s.source, versions: s.versions });
  async function choose(id) {
    const n = slot;
    try { const d = id ? opened(await api(url("/" + encodeURIComponent(id)))) : fresh(); if (n === slot) open(d); }
    catch (e) { toast(e.message, { error: true }); }
  }
  const leave = () => !dirty(cur()) || confirm("Leave this script without saving?\n\nWhat you changed is lost.");

  async function load() {
    const n = slot;
    try {
      const r = await api(url());
      if (n !== slot) return;
      list = r.scripts;
      if (!cur()) { if (list.length) await choose(list[0].id); else open(fresh()); } else drawList();
      if (n !== slot) return;
      const last = r.running ?? r.runs[0]?.id;
      if (last && last !== run?.id) follow(last); else if (!last) { run = null; drawRun([]); }
    } catch (e) { toast(e.message, { error: true }); }
  }

  // ---------------- a run
  function follow(id) { clearTimeout(timer); run = { id }; after = 0; out.innerHTML = ""; poll(); }
  function show(r) {
    if (r.slot !== slot) return;
    if (run?.id !== r.run.id) { out.innerHTML = ""; after = 0; }
    run = r.run; after = r.next; drawRun(r.lines);
    clearTimeout(timer);
    if (run.status === "running") timer = setTimeout(poll, 700);
  }
  async function poll() {
    const n = slot, id = run?.id, no = ++asked;
    if (!id) return;
    try { const r = await api(url(`/runs/${encodeURIComponent(id)}?after=${after}`)); if (n === slot && run?.id === id && no === asked) show(r); }
    catch (e) { if (n === slot && e.status !== 404) timer = setTimeout(poll, 4000); }
  }
  function drawRun(lines) {
    const st = $("#scr-status");
    st.textContent = !run?.status ? "" : `${run.name}: ${STATUS[run.status] ?? run.status}${run.where ? " at " + run.where : ""}${run.message && run.status !== "done" ? ". " + run.message : run.where ? ". " + run.message : ""} (${run.steps} steps${run.who ? ", " + run.who : ""})`;
    $("#scr-clean").textContent = run?.cleanUpProblem ? "The room may not be back to normal. The clean-up failed: " + run.cleanUpProblem : "";
    const bottom = out.scrollTop + out.clientHeight >= out.scrollHeight - 8;
    out.insertAdjacentHTML("beforeend", lines.map(l => `<div class="scr-${esc(l.kind)}"><span class="muted">${(l.ms / 1000).toFixed(1)}s ${esc(l.where)}</span> ${esc(l.text)}</div>`).join(""));
    while (out.childElementCount > 500) out.firstElementChild.remove();
    out.hidden = !out.childElementCount;
    if (bottom) out.scrollTop = out.scrollHeight;
    buttons();
  }

  // ---------------- buttons
  const failed = e => e.data?.problems ? problems("The script has problems", e.data.problems) : toast(e.message, { error: true });
  text.oninput = () => { const d = cur(); if (d) d.text = text.value; buttons(); };
  pick.onchange = () => { if (leave()) choose(pick.value); else pick.value = cur()?.id ?? ""; };
  vers.onchange = async () => {
    const d = cur(), n = slot, v = +vers.value;
    if (dirty(d) && !confirm("Put this version in the editor?\n\nWhat you changed is lost.")) return;
    try { const s = await api(url(`/${encodeURIComponent(d.id)}?version=${v}`)); if (n !== slot || cur() !== d) return; d.text = text.value = s.source; problems(v === d.version ? "" : `Version ${v} is in the editor. Save makes it the newest version.`, [], true); buttons(); }
    catch (e) { toast(e.message, { error: true }); }
  };
  $("#scr-check").onclick = async () => {
    try {
      const r = await send("/check", { source: text.value });
      if (!r.valid) return problems("The script has problems", r.problems);
      problems(r.warnings.length ? "No mistakes found, but" : "No problems found.", [...r.warnings, ...(r.about.missing.length ? [`Your account can't run it: it needs ${r.about.missing.join(", ")}.`] : [])], true);
    } catch (e) { failed(e); }
  };
  $("#scr-save").onclick = async () => {
    const d = cur(), n = slot;
    try {
      const r = d.id ? await send("/" + encodeURIComponent(d.id), { source: d.text, expectedVersion: d.version }, "PUT") : await send("", { source: d.text });
      const typed = d.text;   // you may have typed on while it was saved
      drafts.set(n, { ...opened(r.script), text: typed });
      if (n === slot) { const next = cur(); open(next); problems(r.warnings.length ? "Saved, but" : "", r.warnings, true); await load(); }
      toast("Script saved.");
    } catch (e) { failed(e); }
  };
  $("#scr-run").onclick = async () => {
    const d = cur(), n = slot;
    problems();
    try { const r = d.id && !dirty(d) ? await send(`/${encodeURIComponent(d.id)}/run`, {}) : await send("/run", { source: d.text }); if (n === slot) { asked++; show(r); } }
    catch (e) { failed(e); }
  };
  $("#scr-stop").onclick = async () => { try { await send("/stop", {}); poll(); } catch (e) { toast(e.message, { error: true }); } };
  $("#scr-del").onclick = async () => {
    const d = cur(), name = list.find(s => s.id === d.id)?.name ?? "this script";
    if (!confirm(`Delete “${name}” with all its versions?\n\nThis can't be undone.`)) return;
    try { await api(url("/" + encodeURIComponent(d.id)), { method: "DELETE" }); drafts.delete(slot); await load(); toast("Script deleted."); } catch (e) { toast(e.message, { error: true }); }
  };
  text.addEventListener("keydown", e => { if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "s") { e.preventDefault(); if (!$("#scr-save").disabled) $("#scr-save").click(); } });
  addEventListener("beforeunload", e => { if ([...drafts.values()].some(dirty)) e.preventDefault(); });

  // The console calls this when another slot is chosen. Nothing is asked of the server while the tab isn't shown.
  window.resetScripts = () => {
    if (slot === sel || !shown()) return;
    slot = sel; list = []; run = null; after = 0; clearTimeout(timer); out.innerHTML = ""; drawRun([]);
    if (cur()) open(cur()); else text.value = "";
    load();
  };
  $("#wt-scripts").addEventListener("click", () => { if (slot === sel) load(); else resetScripts(); });
  document.addEventListener("openvp-me", buttons);
  resetScripts();
}
