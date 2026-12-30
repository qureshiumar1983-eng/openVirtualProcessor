// "Follow one press" on the Flight recorder page (docs/press-timeline.md): records the next press, lists the presses in a capture, and draws one as a sequence
// diagram with the same steps as a list below it. Uses the page's helpers (openvp-ops.js) and its slot.
const pressView = (() => {
  const P = p => `/api/slots/${slot}/presses${p}`;
  const NS = "http://www.w3.org/2000/svg";
  let trace = null, timer = 0, turn = 0, waiting = false, asked = 0;
  const ms = t => t < 1000 ? `${Math.round(t)} ms` : `${(t / 1000).toFixed(2)} s`;
  const shown = s => String(s ?? "").replace(/[\x00-\x1f\x7f-\x9f\u2028\u2029]/g, ch => ch === "\r" ? "\\r" : ch === "\n" ? "\\n" : ch === "\t" ? "\\t" : "\\x" + ch.charCodeAt(0).toString(16).padStart(2, "0"));
  const cut = (s, n) => s.length > n ? s.slice(0, n - 1) + "…" : s;

  function item(p) {
    const b = document.createElement("button");
    b.className = "small"; b.dataset.perm = "Debug"; b.title = p.summary; b.onclick = () => open(p.id);
    b.innerHTML = `${esc(String(p.time).slice(11, 19))} ${esc(p.text)} ${p.reacted ? "" : pill("warn", "no reaction")}`;
    return b;
  }

  async function load() {
    clearTimeout(timer);
    const mine = ++turn;
    let st;
    try { st = await api(P("")); } catch (e) { if (mine === turn) { $("#pr-state").textContent = e.message; timer = setTimeout(load, 15000); } return; }
    if (mine !== turn) return;
    const busy = st.state !== "idle";
    $("#pr-go").textContent = busy ? "Stop" : "Record the next press"; $("#pr-go").classList.toggle("primary", !busy);
    $("#pr-go").dataset.busy = busy ? "1" : "";
    $("#pr-state").textContent = st.state === "waiting" ? `Now touch the panel. Waiting until ${String(st.until).slice(11, 19)}.` : st.state === "following" ? "Got it. Following what it does…" : st.last || "";
    const list = $("#pr-list"); list.replaceChildren(...st.presses.map(item));
    if (waiting && !busy) { waiting = false; if (!st.last && st.presses[0]) open(st.presses[0].id); }
    openvpAuth.apply();
    timer = setTimeout(load, busy ? 700 : 15000);
  }

  $("#pr-go").onclick = async () => {
    try {
      if ($("#pr-go").dataset.busy) await api(P("/record"), "DELETE");
      else { await api(P("/record"), "POST", { followSeconds: Number($("#pr-follow").value) }); waiting = true; }
    } catch (e) { fail(e.message); }
    load();
  };

  // The presses in the capture that is open.
  async function capture(id) {
    const box = $("#cap-presses"), n = ++asked; box.replaceChildren();
    if (!id) return;
    let r;
    try { r = await api(`/api/slots/${slot}/flight/${encodeURIComponent(id)}/presses`); } catch { return; }
    if (n !== asked) return;
    const h = document.createElement("span"); h.className = "muted";
    h.textContent = r.presses.length ? "Follow a press:" : "No panel was touched in this capture.";
    box.append(h, ...r.presses.slice(-30).map(item));
  }

  async function open(id) {
    const from = slot; let t;
    try { t = await api(P(`/${encodeURIComponent(id)}`)); } catch (e) { fail(e.message); return; }
    if (from !== slot) return;
    trace = t; $("#press").hidden = false;
    $("#press-title").textContent = `${t.press.text} · ${t.press.panel}`;
    $("#press-sum").textContent = `${when(t.press.time)}. ${t.press.summary}`;
    $("#press-notes").innerHTML = t.notes.map(n => `<div class="note" style="margin-bottom:6px">${esc(n)}</div>`).join("");
    draw(); steps();
    $("#press").scrollIntoView({ block: "start" });
  }
  function close() { trace = null; $("#press").hidden = true; }
  $("#press-close").onclick = close;

  function el(name, attrs, text) { const e = document.createElementNS(NS, name); for (const k in attrs) e.setAttribute(k, attrs[k]); if (text != null) e.textContent = text; return e; }

  function draw() {
    const box = $("#press-svg"), left = 74, gap = 190, top = 44, rowH = 40, rows = trace.rows, lanes = trace.lanes;
    const x = Object.fromEntries(lanes.map((l, i) => [l.id, left + 50 + i * gap])), w = left + 50 + (lanes.length - 1) * gap + 330, h = top + rows.length * rowH + 16;
    const svg = el("svg", { width: w, height: h, viewBox: `0 0 ${w} ${h}`, role: "img", "aria-label": "Sequence diagram of the press. The same steps are listed below it." });
    const defs = el("defs", {});
    for (const [id, cls] of [["pr-a", "sure"], ["pr-b", "maybe"]]) { const m = el("marker", { id, viewBox: "0 0 10 10", refX: 9, refY: 5, markerWidth: 7, markerHeight: 7, orient: "auto-start-reverse" }); m.append(el("path", { d: "M0 0 L10 5 L0 10 z", class: "head " + cls })); defs.append(m); }
    svg.append(defs);
    for (const l of lanes) {
      svg.append(el("line", { x1: x[l.id], x2: x[l.id], y1: top - 12, y2: h - 6, class: "lane" }));
      const name = el("text", { x: x[l.id], y: 20, "text-anchor": "middle", class: "name" }, cut(shown(l.name), 24)); name.append(el("title", {}, shown(l.name))); svg.append(name);
    }
    rows.forEach((r, i) => {
      const y = top + i * rowH + 26, a = x[r.from], b = x[r.to], cls = r.certain ? "sure" : "maybe", g = el("g", {});
      g.append(el("title", {}, `${r.text}${r.data ? ` "${shown(r.data)}"` : ""}\n${r.why}`));
      g.append(el("text", { x: 4, y: y + 4, class: "time" }, "+" + ms(r.t)));
      const line = a === b ? el("circle", { cx: a, cy: y, r: 5, class: "dot " + cls }) : el("line", { x1: a, x2: b + (b > a ? -1 : 1), y1: y, y2: y, class: "arrow " + cls, "marker-end": `url(#${r.certain ? "pr-a" : "pr-b"})` });
      g.append(line);
      g.append(el("text", { x: a === b ? a + 12 : Math.min(a, b) + 8, y: a === b ? y + 4 : y - 6, class: "what" }, cut(`${r.certain ? "" : "likely: "}${r.text}${r.data ? ` "${shown(r.data)}"` : ""}`, 58)));
      svg.append(g);
    });
    box.replaceChildren(svg);
  }

  function steps() {
    const name = Object.fromEntries(trace.lanes.map(l => [l.id, l.name]));
    $("#press-steps").innerHTML = trace.rows.map(r => {
      const sig = r.steps.map(i => trace.steps[i]).filter(s => s.signal);
      return `<li><span class="t">+${esc(ms(r.t))}</span><span>${r.certain ? "" : pill("warn", "likely")}</span><span class="w"><b>${esc(shown(r.from === r.to ? name[r.from] : `${name[r.from]} → ${name[r.to]}`))}</b> ${esc(shown(r.text))}${r.data ? ` <span class="v">${esc(shown(r.data))}</span>` : ""}
        <details><summary class="why">How this is known</summary><div class="why">${esc(r.why)}</div>${sig.length ? `<pre>${sig.map(s => esc(`+${ms(s.t)}  ${shown(s.signal)}${s.data ? ` "${shown(s.data)}"` : ""}${s.symbol ? `  (${shown(s.symbol)})` : ""}${s.certain ? "" : "  likely"}`)).join("\n")}</pre>` : ""}</details></span></li>`;
    }).join("");
  }

  const copy = async (query, what) => {
    try { await navigator.clipboard.writeText(await api(P(`/${encodeURIComponent(trace.press.id)}?${query}`))); flash(what); } catch (e) { fail(e.status ? e.message : "Couldn't copy to the clipboard."); }
  };
  $("#press-mermaid").onclick = () => { const d = $("#press-data").checked; copy(`format=mermaid&data=${d}`, d ? "Copied. It can contain passwords." : "Copied"); };
  $("#press-text").onclick = () => { const d = $("#press-data").checked; copy(`format=text&signals=true&data=${d}`, d ? "Copied. It can contain passwords." : "Copied"); };

  return { load, capture, open, slotChanged() { waiting = false; close(); load(); } };
})();
