// The next step for a room that isn't OK, on the Room status and Room health pages (docs/next-step.md). Needs openvp-ops.js and its #cf-dlg.
// r is a room of GET /api/status/rooms; r.next is only there for accounts that may run checks.
function nextHtml(r) {
  const n = r.next, k = r.recheck, lines = l => l.map(t => `<li>${esc(t)}</li>`).join("");
  if (!n && !k) return "";
  let h = k ? `<div class="nx-state ${esc(k.status || "")}" role="status">${k.stage === "done" ? "" : "⏳ "}${esc(k.text)}${k.stage === "done" ? ` <span class="muted">${esc(ago(k.time))}</span>` : ""}</div>` : "";
  if (n) h += `<div class="nx-do"><b>Next step:</b> ${esc(n.text)}</div>`
    + (n.because.length ? `<ul class="nx-why">${lines(n.because)}</ul>` : "")
    + (n.also.length ? `<div class="muted">Also:</div><ul class="nx-why">${lines(n.also)}</ul>` : "");
  return `<div class="nx">${h}<div class="nx-acts"></div></div>`;
}
// Adds the buttons to what nextHtml made. check: also "Check now" (the Room health page has its own).
function nextButtons(el, r, reload, check = true) {
  const box = el.querySelector(".nx-acts"), n = r.next;
  if (!box) return;
  const add = (label, title, fn, cls = "") => { const b = document.createElement("button"); b.type = "button"; b.className = cls; b.textContent = label; b.title = title; b.onclick = async () => { b.disabled = true; try { await fn(); } catch (e) { fail(e.message); } b.disabled = false; }; box.append(b); };
  if (n?.guide) add("Start guided fix", `${n.guide.title}: one step at a time. Nothing is pressed until you agree`, async () => {
    const s = await api(`/api/slots/${r.slot}/playbooks/sessions`, "POST", { playbookId: n.guide.id, situation: n.guide.facts });
    location.href = `playbooks.html?slot=${r.slot}&session=${encodeURIComponent(s.id)}`;
  }, "primary");
  if (!check) return;
  if (r.checking) add("Stop", "Stop the check. Its clean-up steps still run", async () => { await api(`/api/slots/${r.slot}/checks/cancel`, "POST", {}); await reload(); });
  else if (n?.canCheck) add("Check now", "Runs what failed last time first, then the whole check", () => checkRoom(r.slot, r.name, n.first, n.unattended, reload));
  else if (n?.whyNot) box.insertAdjacentHTML("beforeend", `<span class="muted">${esc(n.whyNot)}</span>`);
}
async function checkRoom(slot, name, first, unattended, reload) {
  const text = (first.length ? `First again what failed last time:\n${first.map(t => "- " + t).join("\n")}\nThen the whole check.` : "Runs the whole check.") + "\n\nIt really works the room: things may turn on and off."
    + (unattended ? " It doesn't look whether someone is in the room, so make sure nobody is using it." : "");
  if (!await confirmBox(`Check ${name} now?`, text, "Check now")) return;
  await api(`/api/slots/${slot}/checks/run?failedFirst=true`, "POST", {}); await reload();
}
