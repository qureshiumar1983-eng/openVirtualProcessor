// Known issues (docs/known-issues.md) on the Room status, Room health, Report a problem and Alerts pages. Needs esc and api from the page.
// What everybody sees: the fault, what to do meanwhile and when it should be fixed.
const issueHtml = i => `<div class="note ki" role="note" style="margin-top:6px;overflow-wrap:anywhere;font-size:inherit"><b>Known issue:</b> ${esc(i.title)}${i.workaround ? `<div><b>Meanwhile:</b> ${esc(i.workaround)}</div>` : ""}<div class="muted" style="font-size:.9em">${esc(i.expected)}</div></div>`;
const ISSUE = { open: ["warn", "showing"], planned: ["info", "planned"], over: ["", "past its end"], closed: ["ok", "closed"] };
let issueSymptoms = null;
// Asks for the words and saves. o: { slot, issue } to change one, { slot, title, symptom, report or alert } for a new one. done() is called after it was saved.
async function issueDialog(o, done) {
  issueSymptoms ??= (await api("/api/known-issues")).symptoms;
  const i = o.issue || { title: (o.title || "").slice(0, 120), symptom: o.symptom, helpPage: true, workaround: "" }, d = document.createElement("dialog"), q = s => d.querySelector(s);
  const local = t => { if (!t) return ""; const x = new Date(t), p = n => String(n).padStart(2, "0"); return `${x.getFullYear()}-${p(x.getMonth() + 1)}-${p(x.getDate())}T${p(x.getHours())}:${p(x.getMinutes())}`; };
  d.setAttribute("aria-labelledby", "ki-h");
  d.innerHTML = `<form method="dialog" class="stack" autocomplete="off"><h2 id="ki-h">${o.issue ? "Change the known issue" : "New known issue"}</h2>
    <div class="muted" style="font-size:12px">Everyone who may see this room reads this. Use plain words, and leave out names, addresses and passwords.</div>
    <label>What is wrong<input data-k="title" maxlength="120" required></label>
    <label>What to do meanwhile<textarea data-k="workaround" maxlength="300" rows="3"></textarea></label>
    <label>What people notice. New reports of the same are added to this one<select data-k="symptom"><option value="">Something else: add none by itself</option>${issueSymptoms.map(s => `<option value="${esc(s.id)}">${esc(s.label)}</option>`).join("")}</select></label>
    <label>Should be fixed by (may stay empty)<input data-k="expected" type="date"></label>
    <label>Show from (empty: now)<input data-k="start" type="datetime-local"></label>
    <label>Show until (empty: until it is closed)<input data-k="end" type="datetime-local"></label>
    <label class="inline" style="flex-direction:row;align-items:center"><input type="checkbox" data-k="autoClose"> Close it when every check of this room has passed again</label>
    <label class="inline" style="flex-direction:row;align-items:center"><input type="checkbox" data-k="helpPage"> Also on the page behind the room's QR code. Anyone with the code can read it</label>
    <div class="err" role="alert"></div><div class="row"><button type="button" data-no>Cancel</button><button class="primary">Save</button></div></form>`;
  const f = k => q(`[data-k=${k}]`), was = { start: o.issue ? local(i.start) : "", end: local(i.end) };
  for (const k of ["title", "workaround", "symptom", "expected"]) f(k).value = i[k] || "";
  for (const k of ["start", "end"]) f(k).value = was[k];
  for (const k of ["autoClose", "helpPage"]) f(k).checked = !!i[k];
  q("[data-no]").onclick = () => d.close();
  d.onclose = () => d.remove();
  q("form").onsubmit = async e => {
    e.preventDefault(); const b = { autoClose: f("autoClose").checked, helpPage: f("helpPage").checked };
    for (const k of ["title", "workaround", "symptom", "expected"]) b[k] = f(k).value;
    for (const k of ["start", "end"]) if (f(k).value !== was[k]) b[k] = f(k).value ? new Date(f(k).value).toISOString() : "";
    if (o.report) b.report = o.report; if (o.alert) b.alert = o.alert;
    try { await api(`/api/slots/${o.slot}/known-issues${o.issue ? "/" + encodeURIComponent(i.id) : ""}`, o.issue ? "PUT" : "POST", b); d.close(); if (done) await done(); } catch (x) { q(".err").textContent = x.message; }
  };
  document.body.append(d); d.showModal();
}
// Closes one, with a note and the reports that were added to it.
function issueClose(i, done) {
  const d = document.createElement("dialog"), n = i.reports.filter(r => r.open).length; d.setAttribute("aria-labelledby", "ki-c");
  d.innerHTML = `<form method="dialog" class="stack"><h2 id="ki-c">Is it fixed?</h2><div style="overflow-wrap:anywhere">“${esc(i.title)}” isn't shown in the room any more.</div><label>What was done (may stay empty)<input maxlength="300"></label>${n ? `<label class="inline" style="flex-direction:row;align-items:center"><input type="checkbox" checked> Also close ${n === 1 ? "the report" : `the ${n} reports`} that belong${n === 1 ? "s" : ""} to it</label>` : ""}<div class="err" role="alert"></div><div class="row"><button type="button" data-no>Cancel</button><button class="primary">Close it</button></div></form>`;
  d.querySelector("[data-no]").onclick = () => d.close(); d.onclose = () => d.remove();
  d.querySelector("form").onsubmit = async e => { e.preventDefault(); try { await api(`/api/slots/${i.slot}/known-issues/${encodeURIComponent(i.id)}/close`, "POST", { note: d.querySelector("input[maxlength]").value, closeReports: !!d.querySelector("[type=checkbox]")?.checked }); d.close(); if (done) await done(); } catch (x) { d.querySelector(".err").textContent = x.message; } };
  document.body.append(d); d.showModal();
}
