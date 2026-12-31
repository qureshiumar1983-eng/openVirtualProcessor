// "Is it the network?" (docs/network-check.md): one dialog for the Devices and Fix a problem pages. openvpNetCheck(slot, {kind, target} or {device}, done).
// Names and evidence come from devices and people, so everything is escaped.
(() => {
  const esc = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  document.head.insertAdjacentHTML("beforeend", `<style>
    #nc-dlg { width:min(620px, calc(100vw - 24px)); max-height:92dvh; overflow:auto; background:var(--card); color:var(--text); border:1px solid var(--line); border-radius:10px; padding:16px; }
    #nc-dlg > div { display:flex; flex-direction:column; gap:10px; overflow-wrap:anywhere; } #nc-dlg h2 { margin:0; font-size:17px; } #nc-dlg ul { margin:4px 0 0; padding-left:20px; }
    #nc-dlg .v { align-self:flex-start; padding:3px 12px; border-radius:20px; font-weight:600; background:var(--chip); color:var(--text2); }
    #nc-dlg .v.likely-network, #nc-dlg .v.likely-device { background:var(--warn-bg); color:var(--warn-fg); } #nc-dlg .v.fine { background:var(--ok-bg); color:var(--ok-fg); }
    #nc-dlg textarea { width:100%; font:12px/1.45 ui-monospace, Menlo, Consolas, monospace; } #nc-dlg .r { display:flex; gap:8px; justify-content:flex-end; flex-wrap:wrap; }
  </style>`);
  document.body.insertAdjacentHTML("beforeend", `<dialog id="nc-dlg" aria-labelledby="nc-t"><div><h2 id="nc-t" tabindex="-1">Is it the network?</h2><div id="nc-out" role="status"></div><div class="r"><button type="button" id="nc-copy" hidden>Copy the text for IT</button><button type="button" id="nc-close">Close</button></div></div></dialog>`);
  const at = id => document.getElementById(id), dlg = at("nc-dlg");
  let turn = 0, after = null;
  at("nc-close").onclick = () => dlg.close();
  dlg.addEventListener("close", () => { turn++; const f = after; after = null; f?.(); });
  at("nc-copy").onclick = async () => {
    const t = at("nc-text");
    try { await navigator.clipboard.writeText(t.value); at("nc-copy").textContent = "Copied"; } catch { t.closest("details").open = true; t.focus(); t.select(); }
  };
  window.openvpNetCheck = async (slot, what, done) => {
    const mine = ++turn; let ok = false;
    at("nc-out").innerHTML = "Checking. This takes up to ten seconds…"; at("nc-copy").hidden = true; at("nc-copy").textContent = "Copy the text for IT"; after = null;
    if (!dlg.open) dlg.showModal();
    try {
      const r = await fetch(`/api/slots/${slot}/network-check`, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(what) });
      if (openvpAuth.check(r)) throw new Error("Log in first.");
      const d = await r.json(); if (mine !== turn) return;
      if (!r.ok) throw new Error(d.error || r.statusText);
      ok = true;
      at("nc-out").innerHTML = `<div style="display:flex;flex-direction:column;gap:10px"><b>${esc(d.name)}</b><span class="v ${esc(d.verdict)}">${esc(d.verdictText)}</span><div>${esc(d.text)}</div><div>${esc(d.advice)}</div>
        <details open><summary>What OpenVP saw</summary><ul>${d.evidence.map(x => `<li>${esc(x)}</li>`).join("")}</ul></details>
        <details${d.verdict === "likely-network" ? " open" : ""}><summary>Text for IT</summary><textarea id="nc-text" rows="12" readonly aria-label="Text for IT">${esc(d.textForIt)}</textarea></details></div>`;
      at("nc-copy").hidden = d.verdict === "fine";
      after = done || null;
    } catch (e) { if (mine === turn) at("nc-out").textContent = e.message; }
    return ok;
  };
})();
