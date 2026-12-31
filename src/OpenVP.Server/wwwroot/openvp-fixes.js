// What fixed what (docs/fix-memory.md) on the Fix a problem, Report a problem and Service desk pages. Needs openvp-ops.js and openvp-auth.js.
"use strict";
const openvpFixes = (() => {
  let lists = null;
  const choices = async () => lists ??= await api("/api/fixes/choices");
  const label = (list, id) => list.find(x => x.id === id)?.label ?? id;
  // The counts as a sentence each: here, and at other sites when that is shared. Nothing when nobody has seen it.
  const before = b => !b || !(b.here || b.elsewhere) ? "" : `<div class="note" role="note" style="border-color:var(--line);background:var(--well);font-size:inherit"><b>Before now</b>${[b.here, b.elsewhere].filter(Boolean).map(x => `<div>${esc(x.text)}</div>`).join("")}${(b.wordsElsewhere || []).slice(0, 3).map(w => `<div class="muted">“${esc(w.text)}”${w.site ? `, ${esc(w.site)}` : ""}</div>`).join("")}</div>`;
  const options = (list, none) => `<option value="">${none}</option>` + list.map(x => `<option value="${esc(x.id)}">${esc(x.label)}</option>`).join("");

  // The questions about cause and fix, for any form. read() gives { cause, fix, words, worked }.
  async function fields(box) {
    const c = await choices();
    box.innerHTML = `<label>What was the cause?<select data-f="cause">${options(c.causes, "Leave it out")}</select></label>
      <label>What fixed it?<select data-f="fix">${options(c.fixes, "Leave it out")}</select></label>
      <label>In your own words, without names, addresses and passwords (may stay empty)<textarea data-f="words" maxlength="300" rows="2" style="font:inherit"></textarea></label>
      <label class="inline" data-w hidden><input type="checkbox" data-f="worked" checked> It worked</label>`;
    const f = k => box.querySelector(`[data-f=${k}]`);
    f("fix").onchange = () => { box.querySelector("[data-w]").hidden = !f("fix").value; };
    return () => ({ cause: f("cause").value || null, fix: f("fix").value || null, words: f("words").value.trim() || null, worked: f("fix").value ? f("worked").checked : null });
  }
  const said = r => r.cause || r.fix || r.words;

  // o: { title, text, ok, symptom: true to ask what people noticed, save(result) }. save may throw; the message shows and the dialog stays.
  async function dialog(o) {
    const d = document.createElement("dialog"), q = s => d.querySelector(s), c = await choices(); d.setAttribute("aria-labelledby", "fx-h");
    d.innerHTML = `<form method="dialog" class="stack" autocomplete="off"><h2 id="fx-h">${esc(o.title)}</h2>${o.text ? `<div class="muted" style="font-size:13px;overflow-wrap:anywhere">${esc(o.text)}</div>` : ""}
      ${o.symptom ? `<label>What did people notice?<select data-s required>${options(c.symptoms, "Choose")}</select></label>` : ""}<div class="stack" data-box></div>
      <div class="err" role="alert"></div><div class="row"><button type="button" data-no>Cancel</button><button class="primary">${esc(o.ok || "Save")}</button></div></form>`;
    const read = await fields(q("[data-box]"));
    q("[data-no]").onclick = () => d.close(); d.onclose = () => d.remove();
    q("form").onsubmit = async e => { e.preventDefault(); const b = q("button.primary"); b.disabled = true; try { await o.save({ ...read(), ...(o.symptom ? { symptom: q("[data-s]").value } : {}) }); d.close(); } catch (x) { q(".err").textContent = x.message; } b.disabled = false; };
    document.body.append(d); d.showModal();
  }

  const RESULT = e => e.worked === true ? pill("ok", "worked") : e.worked === false ? pill("warn", "didn't help") : pill("", "not written down");
  const FROM = { playbook: "a playbook", report: "a reported problem", ticket: "a ticket", desk: "the service desk", visit: "a visit", note: "a note" };
  async function tab(box, rooms) {
    const c = await choices();
    box.innerHTML = `<p class="muted" style="margin:0">What went wrong before and what fixed it. OpenVP learns it when a playbook is gone through to its end, when a report is closed and when a ticket is resolved, and you can write it down yourself. The numbers are plain counts.</p>
      <form class="card stack" id="fx-find"><div class="form"><label>What people noticed<select id="fx-sym">${options(c.symptoms, "Anything")}</select></label><label>Kind of device<input id="fx-kind" maxlength="100" placeholder="projector"></label><label>Model<input id="fx-model" maxlength="100"></label></div>
        <div class="bar"><button class="primary">Look</button><span class="sp"></span><label class="inline" style="flex-direction:row;align-items:center">Room <select id="fx-room">${rooms}</select></label><button type="button" id="fx-add" data-perm="AlertAck">Write one down</button></div></form><div id="fx-list" class="stack"></div>`;
    const load = async () => {
      const q = new URLSearchParams(); for (const [k, id] of [["symptom", "#fx-sym"], ["kind", "#fx-kind"], ["model", "#fx-model"]]) if ($(id).value.trim()) q.set(k, $(id).value.trim());
      const r = await api("/api/fixes?" + q);
      $("#fx-list").innerHTML = (r.problem ? `<div class="note">${esc(r.problem)}</div>` : "") + before(r.before) + (r.before && !r.before.here && !r.before.elsewhere ? `<p class="muted">This hasn't been seen before.</p>` : "")
        + r.entries.map(e => `<div class="card"><div><b>${esc(e.symptom ? label(c.symptoms, e.symptom) : [e.maker, e.model || e.deviceKind].filter(Boolean).join(" ") || "A failed check or alert")}</b> ${RESULT(e)}</div>
          <div style="overflow-wrap:anywhere">${[e.causeText && "Cause: " + e.causeText, e.fixText && "Fix: " + e.fixText + (e.fix === "playbook-steps" && e.playbook ? ` (${e.playbook.title})` : ""), e.words].filter(Boolean).map(esc).join("<br>")}</div>
          <div class="muted">${esc([when(e.time), "slot " + e.slot, [e.maker, e.model].filter(Boolean).join(" "), "from " + (FROM[e.source] || e.source), e.by].filter(Boolean).join(" · "))}</div>${openvpAuth.can("AlertAck") ? `<div class="bar"><button class="small" data-del="${esc(e.id)}" data-slot="${Number(e.slot)}">It's a mistake…</button></div>` : ""}</div>`).join("") + (r.total > r.entries.length ? `<p class="muted">The last ${r.entries.length} of ${r.total}.</p>` : "")
        || `<p class="muted">Nothing yet.</p>`;
      for (const b of $$("#fx-list [data-del]")) b.onclick = async () => { if (!await confirmBox("Take this one back?", "It isn't counted any more. This can't be undone.", "Take it back", true)) return; try { await api(`/api/slots/${b.dataset.slot}/fixes/${encodeURIComponent(b.dataset.del)}`, "DELETE"); await load(); } catch (e) { fail(e.message); } };
    };
    $("#fx-find").onsubmit = e => { e.preventDefault(); load().catch(x => fail(x.message)); };
    $("#fx-add").onclick = () => dialog({ title: "What fixed it?", symptom: true, save: async r => { await api(`/api/slots/${Number($("#fx-room").value)}/fixes`, "POST", { ...r, deviceKind: $("#fx-kind").value.trim() || null, model: $("#fx-model").value.trim() || null }); flash(); await load(); } }).catch(e => fail(e.message));
    openvpAuth.apply(); return load();
  }

  // The switches on the Hub page.
  async function sharing(box) {
    const s = await api("/api/fixes/sharing");
    box.innerHTML = `<h2>What fixed what, shared with other sites</h2><p class="muted">OpenVP counts what fixed what in your rooms. Switched on, the hub gets these counts by symptom, kind of device, maker and model, and you see the counts of the other sites that share. Rooms, people, times and addresses are never sent. A maker or model with a room's or this site's name in it is left out.</p>
      <div class="stack"><label class="inline"><input type="checkbox" data-k="on"${s.on ? " checked" : ""}> Share the counts</label><label class="inline"><input type="checkbox" data-k="words"${s.words ? " checked" : ""}${s.on ? "" : " disabled"}> Also what people wrote about a fix. Addresses and keys are taken out, but nothing can take out everything</label>
      <label class="inline"><input type="checkbox" data-k="name"${s.name ? " checked" : ""}${s.on ? "" : " disabled"}> The other sites see that those words are from this site</label></div>
      <p class="muted">${!s.on ? "Off. Nothing is sent." : s.otherSites == null ? "On. The hub hasn't sent what others know yet." : `On. ${s.otherSites} other ${s.otherSites === 1 ? "site shares" : "sites share"}.`}</p>${s.preview ? `<details><summary>What is sent now</summary><pre class="mono" style="white-space:pre-wrap;overflow-wrap:anywhere">${esc(JSON.stringify(s.preview, null, 1))}</pre></details>` : ""}`;
    for (const i of box.querySelectorAll("[data-k]")) i.onchange = async () => { try { await api("/api/fixes/sharing", "PUT", { [i.dataset.k]: i.checked }); flash(); } catch (e) { fail(e.message); } sharing(box).catch(() => { }); };
  }
  return { before, fields, dialog, tab, sharing, said };
})();
