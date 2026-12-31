// The room's how-to guide on the Room model page (docs/room-guide.md). Needs openvp-ops.js and openvp-photos.js.
"use strict";
const openvpGuide = (() => {
  let slot = 0, data = null, box = null;
  const url = (p = "") => `/api/slots/${slot}/guide${p}`;
  const may = () => openvpAuth.can("LoadProgram");
  const dirty = () => !!box?.querySelector("[data-dirty]");

  async function load(n) {
    slot = n; box = $("#guide");
    try { const d = await api(url()); if (n === slot) draw(d); } catch (e) { box.innerHTML = ""; fail(e.message); }
  }
  function draw(d) {
    data = d; const g = d.guide;
    const intro = `<h2>How to use the room ${!g ? "" : g.shown ? pill("ok", "on the QR page") : pill("", "not on the QR page")} ${d.outdated.length ? pill("warn", "outdated") : ""}</h2>
      <p class="muted">A short guide for the people in this room, written from what is confirmed above, with pictures of the touch panel.</p>${d.problem ? `<div class="note">${esc(d.problem)}</div>` : ""}`;
    if (!g) { box.innerHTML = intro + `<div class="bar"><button class="primary" id="g-make" data-perm="LoadProgram">Make the guide</button></div>`; wire(); return; }
    box.innerHTML = intro
      + (d.outdated.length ? `<div class="note">${d.outdated.map(esc).join(" ")} Make it again: what you changed yourself stays.</div>` : "")
      + (g.pictureProblem ? `<div class="note">Not every picture could be taken: ${esc(g.pictureProblem)} You can add photos yourself.</div>` : "")
      + `<div class="bar"><button id="g-make" data-perm="LoadProgram" class="${d.outdated.length ? "primary" : ""}">Make it again</button><a class="btn" href="${url("/print")}" target="_blank" rel="noopener">Open to read or print</a><span class="sp"></span><button id="g-del" class="danger" data-perm="LoadProgram">Delete the guide…</button></div>
        <label class="inline g-show"><input type="checkbox" id="g-shown" ${g.shown ? "checked" : ""} data-perm="Share"> Show it on the page behind the room's QR code</label>
        <div class="muted">Anyone with the code can read it then, without signing in. Look at the pictures first: they show the panel as it was at that moment.</div>`
      + g.parts.map(part).join("")
      + `<div class="muted">Made ${esc(when(g.madeAt))} by ${esc(g.madeBy)}${g.programName ? ` for ${esc(g.programName)}` : ""}.${g.editedAt ? ` Changed ${esc(when(g.editedAt))} by ${esc(g.editedBy)}.` : ""}</div>`;
    wire();
  }
  function part(p) {
    const e = may(), pic = p.picture ? `<img src="${esc(openvpPhotos.src(slot, p.picture))}" alt="${esc(p.picture.caption || p.title)}" width="${p.picture.width}" height="${p.picture.height}" loading="lazy">` : "";
    const state = p.hidden ? pill("", "left out") : !p.visible ? pill("", "empty, left out") : p.ownText != null ? pill("info", "your text") : "";
    if (!e) return p.visible ? `<section class="g-part"><h3>${esc(p.title)}</h3><p style="white-space:pre-line">${esc(p.text)}</p>${pic}</section>` : "";
    return `<section class="g-part" data-part="${esc(p.id)}"><div class="stack">
        <label>Title ${state}<input data-k="title" maxlength="100" value="${esc(p.title)}"></label>
        <label>What to do<textarea data-k="text" rows="${Math.max(2, Math.min(8, p.text.split("\n").length + 1))}" maxlength="3000">${esc(p.text)}</textarea></label>
        ${p.note ? `<div class="muted">${esc(p.note)}</div>` : ""}
        ${p.autoChanged ? `<div class="note">The room has changed since you wrote this. OpenVP would write now: <span style="white-space:pre-line">${esc(p.auto || "(nothing)")}</span></div>` : ""}
        ${pic}
        <div class="bar"><button data-save class="primary">Save</button>${p.ownText != null || p.ownTitle != null ? `<button data-auto>Use OpenVP's text</button>` : ""}<button data-hide>${p.hidden ? "Put it back" : "Leave it out"}</button><span class="sp"></span>
          <button data-photo="1">Take a photo</button><button data-photo="0">Choose a picture</button>${p.photo ? `<button data-nopic>No picture</button>` : ""}${p.photoChoice != null ? `<button data-panel>Use the panel's picture</button>` : ""}</div></div></section>`;
  }
  const put = async parts => { try { draw(await api(url(), "PUT", { revision: data.guide.revision, parts })); flash(); } catch (e) { if (e.status === 409) await load(slot); fail(e.message); } };
  // Buttons that redraw the guide would lose what is typed in another part.
  const clean = async () => !dirty() || await confirmBox("Go on without saving?", "What you typed in the guide and didn't save is lost.", "Go on", true);
  function wire() {
    openvpAuth.apply();
    const on = (s, f) => { const b = box.querySelector(s); if (b) b.onclick = f; };
    on("#g-make", async e => {
      if (!await clean()) return;
      const b = e.target, was = b.textContent; b.disabled = true; b.textContent = "Taking pictures of the panel…";
      try { draw(await api(url(), "POST")); flash("Made"); } catch (x) { fail(x.message); b.disabled = false; b.textContent = was; }
    });
    on("#g-del", async () => { if (await confirmBox("Delete the guide?", "Your texts go too. This can't be undone.", "Delete", true)) try { draw(await api(url(), "DELETE")); flash("Deleted"); } catch (x) { fail(x.message); } });
    const s = box.querySelector("#g-shown"); if (s) s.onchange = async () => { const v = s.checked; if (!await clean()) { s.checked = !v; return; } try { draw(await api(url("/shown"), "PUT", { shown: v })); flash(); } catch (x) { s.checked = !v; fail(x.message); } };
    for (const el of box.querySelectorAll("[data-part]")) {
      const id = el.dataset.part, p = data.guide.parts.find(x => x.id === id), field = k => el.querySelector(`[data-k=${k}]`).value;
      const one = (s, f) => { for (const b of el.querySelectorAll(s)) b.onclick = () => f(b); };
      for (const i of el.querySelectorAll("[data-k]")) i.oninput = () => { el.dataset.dirty = "1"; };
      const others = async () => ![...box.querySelectorAll("[data-dirty]")].some(x => x !== el) || await clean();
      one("[data-save]", async () => { if (await others()) put([{ id, title: field("title"), text: field("text") }]); });
      one("[data-auto]", async () => { if (await clean()) put([{ id, title: null, text: null }]); });
      one("[data-hide]", async () => { if (await clean()) put([{ id, hidden: !p.hidden }]); });
      one("[data-nopic]", async () => { if (await clean()) put([{ id, photo: "" }]); });
      one("[data-panel]", async () => { if (await clean()) put([{ id, photo: null }]); });
      one("[data-photo]", async b => {
        const own = `guide-${id}`, f = await openvpPhotos.pick(b.dataset.photo === "1"); if (!f || !await clean()) return;
        try { await openvpPhotos.send(slot, own, f); } catch (x) { return fail(x.message); }
        if (p.photoChoice === own) { await load(slot); flash(); } else put([{ id, photo: own }]);
      });
    }
  }
  addEventListener("beforeunload", e => { if (dirty()) e.preventDefault(); });
  return { load };
})();
