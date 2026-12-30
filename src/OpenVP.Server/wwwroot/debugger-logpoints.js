// The debugger's Logpoints panel: log lines attached to the running program (docs/logpoints.md). Uses $, api, slot, dock, clock and jsonPost of debugger.html.
const LP = { list: [], shown: "", on: null };
const lpUrl = rest => `/api/slots/${slot}/logpoints${rest || ""}`;
const LP_HINT = {
  signal: "signal name", expression: "Room_On=1 && Proj_Power=0 for 2s", symbol: "type part of a symbol or of a signal it drives", function: "type part of a SIMPL+ handler's name"
};

function lpSay(text, bad) { const m = $("#lp-msg"); m.textContent = text || ""; m.className = "dmsg" + (bad ? " bad" : ""); }

async function loadLogpoints() {
  const my = slot;
  try { const d = await api(lpUrl()); if (my !== slot) return; LP.list = d.logpoints; } catch { return; }
  paintLogpoints();
}

function paintLogpoints() {
  const on = LP.list.filter(p => p.enabled).length;
  $("#lpbadge").hidden = !on; $("#lpbadge").textContent = on;
  if (!dock.open || dock.tab !== "logpoints") return;
  const now = JSON.stringify([LP.list, Math.floor(Date.now() / 60000)]);
  if (now === LP.shown) return;
  LP.shown = now;
  $("#lp-empty").hidden = LP.list.length > 0; $("#lp-table").hidden = $("#lp-clear").hidden = LP.list.length === 0;
  const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
  $("#lp-table tbody").replaceChildren(...LP.list.map(p => {
    const r = el("tr"), what = el("td", "ex"), line = el("td", "ex mono"), hits = el("td", "num", p.hits || ""), off = el("td"), sw = el("td"), rm = el("td");
    if (p.name) what.append(el("b", "", p.name + "  "));
    what.append(el("span", "muted", p.on + " "), el("span", "mono", p.target));
    if (p.problem) { const w = el("div", "", p.problem); w.style.color = "var(--brk)"; what.append(w); }
    line.append(el("div", "", p.text || "(standard line)"));
    if (p.lastLine) line.append(el("div", "muted", `${clock(p.lastHit)}  ${p.lastLine}`));
    if (p.skipped) hits.append(el("div", "muted", `${p.skipped} over the limit`));
    const left = p.until ? Math.max(1, Math.ceil((new Date(p.until) - Date.now()) / 60000)) : 0;
    off.textContent = !p.enabled ? "off" : left > 2880 ? `in ${Math.round(left / 1440)} days` : left > 120 ? `in ${Math.round(left / 60)} h` : `in ${left} min`;
    if (p.until) off.title = new Date(p.until).toLocaleString();
    const cb = el("input"); cb.type = "checkbox"; cb.checked = p.enabled; cb.setAttribute("aria-label", "On"); cb.title = `Switching it on starts its ${p.minutes} minutes again`;
    cb.onchange = () => lpDo(lpUrl("/" + p.id), jsonPost("PUT", { enabled: cb.checked }));
    const del = el("button", "minibtn", "Remove"); del.onclick = () => lpDo(lpUrl("/" + p.id), { method: "DELETE" });
    sw.append(cb); rm.append(del); r.append(what, line, hits, off, sw, rm);
    return r;
  }));
}

async function lpDo(path, init) {
  let ok = true;
  try { await api(path, init); lpSay(""); } catch (e) { lpSay(e.message, true); ok = false; LP.shown = ""; }
  await loadLogpoints();
  return ok;
}

async function addLogpoint() {
  const target = $("#lp-target").value.trim();
  if (!target) return lpSay("Say what to watch first.", true);
  const body = { on: $("#lp-on").value, target, text: $("#lp-text").value, name: $("#lp-name").value, minutes: Number($("#lp-min").value), maxPerMinute: Number($("#lp-max").value) };
  if (await lpDo(lpUrl(), jsonPost("POST", body))) for (const i of ["target", "text", "name"]) $("#lp-" + i).value = "";
}

/** From a signal's right-click menu. */
function logpointFor(name) {
  if (!(dock.open && dock.tab === "logpoints")) openDock("logpoints");
  $("#lp-on").value = "signal"; lpKind(); $("#lp-target").value = name;
  if (!$("#lp-text").value) $("#lp-text").value = `${name} is now {${name}}`;
  $("#lp-text").focus();
}

function lpKind() { $("#lp-target").placeholder = LP_HINT[$("#lp-on").value]; $("#lp-targets").replaceChildren(); clearTimeout(LP.timer); }
function lpSuggest() {
  clearTimeout(LP.timer);
  const on = $("#lp-on").value;
  if (on === "expression") return;
  LP.timer = setTimeout(async () => {
    const search = $("#lp-target").value.trim(), my = slot;
    try {
      const d = await api(lpUrl(`/targets?on=${on}&search=${encodeURIComponent(search)}`));
      if (my !== slot || on !== $("#lp-on").value || search !== $("#lp-target").value.trim()) return;
      $("#lp-targets").replaceChildren(...d.targets.map(t => { const o = document.createElement("option"); o.value = t.target; o.label = t.label ? `${t.target}  (${t.label})` : t.target; return o; }));
    } catch { }
  }, 250);
}

// The page's own script, which defines $, comes after this one.
addEventListener("DOMContentLoaded", () => {
  $("#lp-on").onchange = () => { lpKind(); lpSuggest(); };
  $("#lp-target").oninput = $("#lp-target").onfocus = lpSuggest;
  $("#lp-add").onclick = addLogpoint;
  $("#lp-clear").onclick = () => lpDo(lpUrl(), { method: "DELETE" });
  for (const i of ["target", "text", "name", "min", "max"]) $("#lp-" + i).onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); addLogpoint(); } };
  lpKind();
});
