// The debugger's Source panel: the values a running program's objects hold, and which line set a signal (docs/source-view.md).
// Uses $, api, slot, dock, clock, jsonPost and openDock of debugger.html. Everything shown comes from the program: textContent only.
const SRC = { open: new Map(), root: null, shown: "", list: [], timer: 0, gen: 0 };
const srcUrl = rest => `/api/slots/${slot}/${rest}`;
const srcEl = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
const srcAt = h => h.file ? (h.exact === false ? "near " : "") + h.file + (h.line ? ":" + h.line : "") : "";
function srcSay(id, text, bad) { const m = $(id); m.textContent = text || ""; m.className = "dmsg" + (bad ? " bad" : ""); }

// ---- variables: open holds what each opened path showed last, so a refresh keeps the tree as it is
const srcRead = (path, from) => api(srcUrl(`objects?path=${encodeURIComponent(path)}&from=${from || 0}`));

async function loadObjects() {
  const my = slot, gen = ++SRC.gen, paths = [...SRC.open.keys()].slice(0, 60);
  const stale = () => my !== slot || gen !== SRC.gen;
  try {
    const root = await srcRead("");
    if (stale()) return;
    for (const p of paths) {
      let node = null;
      try { node = await srcRead(p, SRC.open.get(p)?.from); } catch { }
      if (stale()) return;
      if (SRC.open.has(p)) { if (node) SRC.open.set(p, node); else SRC.open.delete(p); }
    }
    SRC.root = root; srcSay("#src-msg", "");
  } catch (e) { if (stale()) return; SRC.root = null; srcSay("#src-msg", e.message); }
  paintObjects();
}

function paintObjects() {
  const box = $("#src-tree"), rows = [];
  const add = (n, level) => {
    const opened = n.path && SRC.open.get(n.path), r = srcEl("div", "srow"), name = srcEl(n.path ? "button" : "span", "sname mono", (n.path ? (opened ? "▾ " : "▸ ") : "") + n.name);
    r.style.paddingLeft = level * 16 + (n.path ? 0 : 14) + "px";
    if (n.path) { name.type = "button"; name.setAttribute("aria-expanded", String(!!opened)); name.onclick = () => srcToggle(n.path); }
    const v = n.kind === "null" ? "null" : n.kind === "unread" ? "not read" : n.value ?? (n.count != null ? `${n.count} item${n.count === 1 ? "" : "s"}` : "");
    r.append(name, srcEl("span", "sval mono" + (n.kind === "value" ? "" : " muted"), v), srcEl("span", "stype muted", n.type || ""));
    if (n.note) r.append(srcEl("span", "muted", n.note));
    rows.push(r);
    if (!opened) return;
    for (const c of opened.children || []) add(c, level + 1);
    const pages = srcEl("div", "srow"); pages.style.paddingLeft = (level + 1) * 16 + 14 + "px";
    if (opened.from > 0) { const b = srcEl("button", "minibtn", "Earlier"); b.onclick = () => srcPage(n.path, Math.max(0, opened.from - 100)); pages.append(b); }
    if (opened.more) { const b = srcEl("button", "minibtn", "More"); b.onclick = () => srcPage(n.path, opened.from + opened.children.length); pages.append(b); }
    if (opened.note && opened.note !== n.note) pages.append(srcEl("span", "muted", opened.note));
    if (!(opened.children || []).length) pages.append(srcEl("span", "muted", "Nothing in it that can be shown."));
    if (pages.childNodes.length) rows.push(pages);
  };
  for (const n of SRC.root?.children || []) add(n, 0);
  const focus = document.activeElement && box.contains(document.activeElement) ? [...box.querySelectorAll("button")].indexOf(document.activeElement) : -1;
  box.replaceChildren(...rows);
  if (focus >= 0) box.querySelectorAll("button")[focus]?.focus();
}

async function srcToggle(path) {
  if (SRC.open.has(path)) { for (const p of [...SRC.open.keys()]) if (p === path || p.startsWith(path + "/")) SRC.open.delete(p); SRC.gen++; paintObjects(); return; }
  await srcPage(path, 0);
}
async function srcPage(path, from) {
  const my = slot;
  try { const n = await srcRead(path, from); if (my !== slot) return; SRC.open.set(path, n); srcSay("#src-msg", ""); } catch (e) { if (my !== slot) return; srcSay("#src-msg", e.message, true); }
  paintObjects();
}

// ---- which line set it
async function loadSetBy() {
  const my = slot;
  try {
    const d = await api(srcUrl("set-by"));
    if (my !== slot) return;
    SRC.list = d.signals;
    const c = d.cost;
    $("#sb-cost").textContent = c.looked ? `Looked ${c.looked} time${c.looked === 1 ? "" : "s"}, on the program's own thread: ${(c.averageUs / 1000).toFixed(2)} ms each, ${(c.longestUs / 1000).toFixed(2)} ms at most, ${c.totalMs} ms in all.` : "";
  } catch { return; }
  paintSetBy();
}

function paintSetBy() {
  const now = JSON.stringify([slot, SRC.list, Math.floor(Date.now() / 60000)]);
  if (now === SRC.shown) return;
  SRC.shown = now;
  $("#sb-clear").hidden = $("#sb-table").hidden = !SRC.list.length;
  $("#sb-table tbody").replaceChildren(...SRC.list.flatMap(s => {
    const left = s.until ? Math.max(1, Math.ceil((new Date(s.until) - Date.now()) / 60000)) : 0;
    const again = srcEl("button", "minibtn", s.on ? "Longer" : "Look again"), del = srcEl("button", "minibtn", "Remove");
    again.onclick = () => setByDo("POST", s.signal); del.onclick = () => setByDo("DELETE", s.signal);
    const first = srcEl("td", "ex mono", s.signal), act = srcEl("td"); act.append(again, " ", del);
    first.append(srcEl("div", "muted", `${s.on ? `on for ${left} min` : "off"} · set ${s.sets} time${s.sets === 1 ? "" : "s"}${s.skipped ? `, ${s.skipped} not looked at (too many at once)` : ""}`));
    const where = srcEl("td", "ex");
    if (!s.hits.length) where.append(srcEl("span", "muted", s.on ? "Not set yet since you started looking." : "Not set while you were looking."));
    s.hits.slice(0, 5).forEach((h, i) => {
      const d = srcEl("div", i ? "muted" : "");
      d.append(srcEl("span", "mono", `${clock(h.time)}  = ${h.value}  `));
      const at = srcAt(h);
      if (at && h.splusSource) { const a = srcEl("a", "mono", at); a.href = `splus.html?slot=${slot}&file=${encodeURIComponent(h.splusSource)}&line=${h.line || 1}`; d.append(a); }
      else if (at) d.append(srcEl("b", "mono", at));
      else d.append(srcEl("span", "", h.what));
      if (h.method) d.append(srcEl("span", "mono", "  " + h.method));
      if (h.callers.length) d.title = "Called from\n" + h.callers.map(c => `${c.method}  ${srcAt(c)}`).join("\n");
      where.append(d);
      if (!i && h.callers.length) where.append(srcEl("div", "muted", "called from " + h.callers.slice(0, 2).map(c => `${c.method} ${srcAt(c)}`.trim()).join(", from ")));
      if (!i && h.exact === false) where.append(srcEl("div", "muted", "A Release build: the line can be a few off. A Debug build gives the exact one."));
      if (!i && h.by === "code" && h.method && !h.file) where.append(srcEl("div", "muted", "No file and line: load the program with its portable .pdb."));
    });
    const r = srcEl("tr"); r.append(first, where, act);
    return [r];
  }));
}

async function setByDo(method, signal) {
  try {
    if (method === "POST") await api(srcUrl("set-by"), jsonPost("POST", { signal, minutes: Number($("#sb-min").value) }));
    else await api(srcUrl("set-by" + (signal ? "?signal=" + encodeURIComponent(signal) : "")), { method: "DELETE" });
    srcSay("#sb-msg", "");
  } catch (e) { srcSay("#sb-msg", e.message, true); return false; }
  SRC.shown = ""; await loadSetBy();
  return true;
}

/** From a signal's right-click menu. */
function setByFor(name) {
  if (!(dock.open && dock.tab === "source")) openDock("source");
  setByDo("POST", name);
}
async function addSetBy() {
  const name = $("#sb-sig").value.trim();
  if (!name) return srcSay("#sb-msg", "Type a signal's name first.", true);
  if (await setByDo("POST", name)) $("#sb-sig").value = "";
}

function resetSource() { SRC.open.clear(); SRC.root = null; SRC.gen++; SRC.list = []; SRC.shown = ""; paintObjects(); paintSetBy(); $("#sb-cost").textContent = ""; }
function loadSource() { loadObjects(); SRC.shown = ""; loadSetBy(); }
function pollSource(tick) {
  if (!dock.open || dock.tab !== "source") return;
  loadSetBy();
  if ($("#src-auto").checked && tick % 2 === 0) loadObjects();
}

// The page's own script, which defines $, comes after this one.
addEventListener("DOMContentLoaded", () => {
  $("#src-read").onclick = loadObjects;
  $("#sb-add").onclick = addSetBy;
  $("#sb-clear").onclick = () => setByDo("DELETE");
  $("#sb-sig").onkeydown = e => { if (e.key === "Enter") { e.preventDefault(); addSetBy(); } };
});
