// Soak tests and the stability grade, in the Scripts tab (docs/soak-and-grade.md). Uses the console's own helpers: $, esc, api, toast, openvpAuth and sel, the selected slot.
"use strict";
{
  const WORD = { running: "Running", passed: "Passed", failed: "Failed", stopped: "Stopped", error: "Couldn't run" };
  const num = v => v == null ? "–" : Number(v).toLocaleString(undefined, { maximumFractionDigits: 1 });
  const list = (title, items) => items?.length ? `<div>${title}</div><ul>${items.map(i => `<li>${esc(i)}</li>`).join("")}</ul>` : "";
  const faults = l => l?.length ? `<div>What went wrong:</div><ul>${l.map(f => `<li>${esc(f.message)}${f.count > 1 ? ` <b>${esc(f.count)} times</b>` : ""}${f.after ? ` <span class="muted">After: ${esc(f.after)}</span>` : ""}</li>`).join("")}</ul>` : "";
  const mark = ok => ok === true ? `<span class="st-ok">✓ held</span>` : ok === false ? `<span class="scr-bad">✗ not held</span>` : `<span class="muted">not judged</span>`;

  // ---- charts: one measure each, over the program's time
  const CHARTS = [["memoryMb", "Memory after cleaning up, MB"], ["handles", "Handles"], ["threads", "Threads"], ["timers", "Timers"], ["queue", "Events waiting (most)"], ["slowestEventMs", "Slowest event, ms"], ["slowestAnswerMs", "Longest wait at a panel, ms"]];
  const W = 300, H = 90;
  function chart([key, title], samples) {
    const pts = samples.filter(s => s[key] != null);
    if (pts.length < 2) return "";
    const top = Math.max(1, ...pts.map(s => s[key])) * 1.1, end = pts[pts.length - 1].hours || 1;
    const x = s => (s.hours / end * W).toFixed(1), y = s => (H - s[key] / top * H).toFixed(1);
    return `<figure data-key="${key}"><figcaption>${title} <b>${esc(num(pts[pts.length - 1][key]))}</b></figcaption><div class="st-plot">`
      + `<svg viewBox="0 0 ${W} ${H}" preserveAspectRatio="none" role="img" aria-label="${title}: from ${esc(num(pts[0][key]))} to ${esc(num(pts[pts.length - 1][key]))}"><line x1="0" x2="${W}" y1="${H}" y2="${H}"/><line x1="0" x2="${W}" y1="${H / 2}" y2="${H / 2}"/><polyline points="${pts.map(s => `${x(s)},${y(s)}`).join(" ")}"/></svg>`
      + `<i hidden></i><span class="st-tip" hidden></span></div><div class="st-ax"><span>0</span><span>${esc(num(end / 24))} day${num(end / 24) === "1" ? "" : "s"}</span></div></figure>`;
  }
  const table = samples => `<details><summary>The numbers</summary><div class="scroll-x" tabindex="0"><table><thead><tr><th>Hours</th><th>Actions</th>${CHARTS.map(c => `<th>${c[1]}</th>`).join("")}</tr></thead><tbody>${samples.map(s => `<tr><td>${esc(num(s.hours))}</td><td>${esc(num(s.actions))}</td>${CHARTS.map(c => `<td>${esc(num(s[c[0]]))}</td>`).join("")}</tr>`).join("")}</tbody></table></div></details>`;
  function hover(e) {
    const plot = e.target.closest?.(".st-plot"), box = e.currentTarget;
    for (const p of box.querySelectorAll(".st-plot")) if (p !== plot) p.querySelector("i").hidden = p.querySelector(".st-tip").hidden = true;
    if (!plot || !box.samples) return;
    const key = plot.parentElement.dataset.key, pts = box.samples.filter(s => s[key] != null), r = plot.getBoundingClientRect(), end = pts[pts.length - 1].hours || 1;
    const at = (e.clientX - r.left) / r.width * end, s = pts.reduce((a, b) => Math.abs(b.hours - at) < Math.abs(a.hours - at) ? b : a), px = s.hours / end * r.width;
    const line = plot.querySelector("i"), tip = plot.querySelector(".st-tip");
    line.hidden = tip.hidden = false; line.style.left = px + "px";
    tip.textContent = `${num(s[key])} after ${num(s.hours)} h`; tip.style.left = Math.max(0, Math.min(px, r.width - tip.offsetWidth)) + "px";
  }

  // ---- one kind of test: its form, its runs and its result
  function section({ key, title, about, form, ask, options, draw }) {
    const det = document.createElement("details");
    det.id = key + "-det"; det.className = "st-det"; det.dataset.help = key === "soak" ? "soak-test" : "stability-grade";
    det.innerHTML = `<summary>${title}</summary><p class="muted">${about}</p><div class="st-ready" role="status"></div>${form}
      <div class="bar"><button class="st-start primary" title="Restarts the program, tests it and restarts it again">Start</button><button class="st-stop" title="Stop and put the slot back">Stop</button><select class="st-runs" aria-label="${title}: earlier runs" hidden></select></div>
      <div class="st-out"></div>`;
    $("#stab").append(det);
    const q = s => det.querySelector(s), pick = q(".st-runs"), out = q(".st-out");
    let slot = 0, status = null, timer = 0, asked = 0, drawn = "";
    const url = (more = "") => `/api/slots/${slot}/${key}${more}`;
    const visible = () => det.open && !$("#scripts-sec").hidden;
    const buttons = () => {
      q(".st-start").disabled = !["Operate", "Signal", "Simulator"].every(p => openvpAuth.can(p)) || !status?.ready;
      q(".st-stop").disabled = !openvpAuth.can("Operate") || !status?.running;
    };
    function show() {
      q(".st-ready").innerHTML = !status ? "" : list("<b>This slot can't be tested yet:</b>", status.problems) + list("Worth knowing:", status.notes);
      const keep = pick.value;
      pick.innerHTML = (status?.runs ?? []).map(r => `<option value="${esc(r.id)}">${esc(new Date(r.started).toLocaleString())}: ${esc(r.grade ? "grade " + r.grade : WORD[r.status] ?? r.status)}${r.name ? ", " + esc(r.name) : ""}</option>`).join("");
      if ([...pick.options].some(o => o.value === keep)) pick.value = keep;
      pick.hidden = !pick.options.length;
      buttons();
    }
    async function load(id) {
      clearTimeout(timer);
      if (!visible()) return;
      const n = slot, no = ++asked, old = () => n !== slot || no !== asked;
      try {
        const s = await api(url());
        if (old()) return;
        status = s; show();
        if (id) pick.value = id;
        const r = pick.value ? await api(url("/" + encodeURIComponent(pick.value))) : null;
        if (old()) return;
        const now = JSON.stringify(r);
        if (now !== drawn) {
          drawn = now;
          const open = [...out.querySelectorAll("details")].map(d => d.open);
          out.innerHTML = !r ? "" : `<p role="status"><b class="${r.run.status === "failed" || r.run.status === "error" ? "scr-bad" : ""}">${esc(WORD[r.run.status] ?? r.run.status)}</b>. ${esc(r.run.message)}</p>` + draw(r) + (r.notes?.length ? `<ul class="muted">${r.notes.map(x => `<li>${esc(x)}</li>`).join("")}</ul>` : "");
          out.querySelectorAll("details").forEach((d, i) => { d.open = !!open[i]; });
          const c = out.querySelector(".st-charts");
          if (c) { c.samples = r.samples; c.addEventListener("pointermove", hover); c.addEventListener("pointerleave", hover); }
        }
        if (status.running) timer = setTimeout(load, 2000);
      } catch (e) { if (!old()) { q(".st-ready").textContent = e.message; timer = setTimeout(load, 5000); } }
    }
    function choose() {
      if (!visible()) return;
      if (slot !== sel) { slot = sel; status = null; drawn = ""; pick.innerHTML = out.innerHTML = ""; show(); }
      load();
    }
    q(".st-start").onclick = async () => {
      let body;
      try { body = options(det); } catch (e) { toast(e.message, { error: true }); return; }
      if (!confirm(ask + "\n\nIts program is restarted now and again at the end. NVRAM and User files are put back.")) return;
      try { const r = await api(url(), { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) }); await load(r.run.id); }
      catch (e) { toast(e.message, { error: true }); load(); }
    };
    q(".st-stop").onclick = async () => { try { await api(url("/stop"), { method: "POST" }); load(); } catch (e) { toast(e.message, { error: true }); } };
    pick.onchange = () => load();
    det.addEventListener("toggle", choose);
    $("#wt-scripts").addEventListener("click", choose);
    document.addEventListener("openvp-me", buttons);
    const before = window.resetScripts;
    window.resetScripts = () => { before?.(); choose(); };
    return det;
  }

  // ---- stability grade, above the soak test: it is the one to run before a program goes to a room
  section({
    key: "grade", title: "Stability grade", ask: "Grade the program in this slot?",
    about: "Before a program goes to a room: checks the program and its panel wiring, then makes each simulated device fail in turn and looks whether panels keep working and the program recovers. Takes a few minutes.",
    form: "", options: () => ({}),
    draw: r => (r.run.grade ? `<p class="st-grade">Grade <b>${esc(r.run.grade)}</b> <span class="muted">The lowest letter among the rules that weren't held, or A.</span></p>` : "")
      + (r.rules.length ? `<div class="scroll-x" tabindex="0"><table class="st-checks"><thead><tr><th>Rule</th><th>At best, if not held</th><th>Why</th><th></th></tr></thead><tbody>${r.rules.map(x => `<tr><td>${esc(x.rule)}</td><td>${esc(x.costs)}</td><td>${x.reasons.map(esc).join("<br>")}</td><td>${mark(x.ok)}</td></tr>`).join("")}</tbody></table></div>` : "")
      + (r.cases.length ? `<details><summary>The evidence</summary><div class="scroll-x" tabindex="0"><table><thead><tr><th>What was failed</th><th>Actions</th><th>Longest wait at a panel</th><th>Working again after</th><th>What went wrong</th></tr></thead><tbody>${r.cases.map(c => `<tr><td>${esc(c.name)}</td><td>${esc(c.actions)}</td><td>${esc(num(c.slowestAnswerMs))} ms</td><td>${c.device ? c.recoveredAfterSeconds == null ? "not in time" : esc(num(c.recoveredAfterSeconds)) + " s" : ""}</td><td>${[...c.faults.map(f => f.message + (f.count > 1 ? ` (${f.count} times)` : "")), ...c.different].map(esc).join("<br>")}</td></tr>`).join("")}</tbody></table></div></details>` : "")
      + `<p class="muted">Program file ${esc((r.programSha256 ?? "").slice(0, 12))}</p>`
  });

  // ---- soak test
  const FIELDS = [["days", "Days", 3, 0.01, 60, "Days of the program's time"], ["panels", "Panels", 3, 1, 100, "How many people press at once"], ["actionsPerHour", "Actions an hour", 60, 0, 3600, "What each of them does in an hour of the working day"], ["maxMinutes", "At most, minutes", 30, 1, 600, "Real time. After that it judges what it has"]];
  let scenario = Object.fromEntries(FIELDS.map(f => [f[0], f[2]]));
  const soak = section({
    key: "soak", title: "Soak test", ask: "Start a soak test in this slot?",
    about: "Uses the panels as people do, for days in minutes, and watches for memory, handles, threads and timers that keep growing, and for slow events.",
    form: `<div class="bar">${FIELDS.map(f => `<label title="${f[5]}">${f[1]} <input data-f="${f[0]}" type="number" min="${f[3]}" max="${f[4]}" step="any" value="${f[2]}"></label>`).join("")}</div>
      <details><summary>Scenario file</summary><p class="muted">Working hours, drop-outs, controls, rules, limits and the seed. The fields above are part of it.</p>
      <textarea id="soak-json" class="mono" rows="8" spellcheck="false" aria-label="The scenario as JSON"></textarea><div class="bar"><button type="button" id="soak-open">Open…</button><button type="button" id="soak-save">Save as a file</button><input id="soak-file" type="file" accept=".json,application/json" hidden></div></details>`,
    options: () => read(),
    draw: r => (r.checks.length ? `<div class="scroll-x" tabindex="0"><table class="st-checks"><thead><tr><th>Check</th><th>Result</th><th>Limit</th><th></th><th></th></tr></thead><tbody>${r.checks.map(c => `<tr><td>${esc(c.name)}</td><td>${esc(num(c.value))} ${esc(c.unit)}</td><td>${esc(num(c.limit))} ${esc(c.unit)}</td><td>${mark(c.ok)}</td><td>${esc(c.text)}</td></tr>`).join("")}</tbody></table></div>` : "")
      + faults(r.faults) + (r.samples.length > 1 ? `<div class="st-charts">${CHARTS.map(c => chart(c, r.samples)).join("")}</div>${table(r.samples)}` : "")
      + `<p class="muted">${esc(num(r.hoursDone))} h of the program's time, ${esc(num(r.actionsDone))} actions on ${esc(num(r.controls))} controls, seed ${esc(r.scenario.seed)}. <button type="button" class="st-again">Use this scenario again</button></p>`
  });
  const json = $("#soak-json");
  const write = () => { json.value = JSON.stringify(scenario, null, 2); for (const f of FIELDS) soak.querySelector(`[data-f="${f[0]}"]`).value = scenario[f[0]] ?? f[2]; };
  function read() {
    let s;
    try { s = JSON.parse(json.value.trim() || "{}"); } catch (e) { throw new Error("The scenario isn't valid JSON: " + e.message); }
    if (!s || typeof s !== "object" || Array.isArray(s)) throw new Error("The scenario isn't a JSON object.");
    return s;
  }
  write();
  soak.addEventListener("input", e => { const f = e.target.dataset?.f; if (!f) return; try { scenario = read(); } catch { /* the fields win */ } if (e.target.value === "") delete scenario[f]; else scenario[f] = +e.target.value; json.value = JSON.stringify(scenario, null, 2); });
  json.addEventListener("change", () => { try { scenario = read(); write(); } catch (e) { toast(e.message, { error: true }); } });
  $("#soak-open").onclick = () => $("#soak-file").click();
  $("#soak-file").onchange = async e => { const f = e.target.files[0]; e.target.value = ""; if (!f) return; if (f.size > 65536) { toast("That file is too big for a scenario.", { error: true }); return; } json.value = await f.text(); json.dispatchEvent(new Event("change")); };
  $("#soak-save").onclick = () => { const a = document.createElement("a"); a.href = URL.createObjectURL(new Blob([json.value], { type: "application/json" })); a.download = "soak-scenario.json"; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 1000); };
  soak.addEventListener("click", async e => {
    if (!e.target.classList.contains("st-again")) return;
    try { scenario = (await api(`/api/slots/${sel}/soak/${encodeURIComponent(soak.querySelector(".st-runs").value)}`)).scenario; write(); json.closest("details").open = true; } catch (x) { toast(x.message, { error: true }); }
  });
}
