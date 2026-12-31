// Photos for playbook steps and room guides (docs/photos.md). Needs openvp-ops.js. A photo is made smaller here first, which also turns it the right way up;
// the server takes out where and when it was taken whatever arrives.
"use strict";
const openvpPhotos = (() => {
  const SIDE = 1600;
  const base = slot => slot ? `/api/slots/${slot}/photos` : "/api/photos";
  const src = (slot, p) => `${base(slot)}/${encodeURIComponent(p.id)}/image?v=${encodeURIComponent(p.version || "")}`;

  async function shrink(file) {
    let pic;
    try { pic = await createImageBitmap(file, { imageOrientation: "from-image" }); } catch { throw new Error("This picture can't be opened here. Use a JPEG, PNG or WebP picture."); }
    const k = Math.min(1, SIDE / Math.max(pic.width, pic.height));
    if (k === 1 && file.type === "image/png" && file.size < 1048576) { pic.close(); return file; }   // a drawing or screenshot stays sharp
    const c = document.createElement("canvas"); c.width = Math.max(1, Math.round(pic.width * k)); c.height = Math.max(1, Math.round(pic.height * k));
    const g = c.getContext("2d"); g.fillStyle = "#fff"; g.fillRect(0, 0, c.width, c.height); g.drawImage(pic, 0, 0, c.width, c.height); pic.close();
    const out = await new Promise(r => c.toBlob(r, "image/jpeg", .85));
    if (!out) throw new Error("This picture couldn't be made smaller."); return out;
  }
  // Has to be called from a click: the browser only opens the camera or the file list then. No answer when the person cancels.
  function pick(camera) {
    return new Promise(res => {
      const i = document.createElement("input"); i.type = "file"; i.accept = "image/jpeg,image/png,image/webp"; if (camera) { i.accept = "image/*"; i.setAttribute("capture", "environment"); }
      i.onchange = () => res(i.files[0] || null); i.oncancel = () => res(null); i.click();
    });
  }
  async function send(slot, id, file, isNew) {
    const r = await fetch(`${base(slot)}/${encodeURIComponent(id)}${isNew ? "?isNew=1" : ""}`, { method: "PUT", headers: { "content-type": "application/octet-stream" }, body: await shrink(file) });
    if (openvpAuth.check(r)) throw new Error("Log in first.");
    const d = await r.json().catch(() => ({})); if (!r.ok) { const e = new Error(d.error || r.statusText); e.status = r.status; throw e; }
    return d;
  }
  // Two buttons that take or choose a picture for one id. On a computer the first opens the same file list.
  const buttons = id => `<button data-shoot="${esc(id)}">Take a photo</button><button data-choose="${esc(id)}">Choose a picture</button>`;
  function wire(box, slot, done, isNew) {
    const go = (b, id, camera) => b.onclick = async () => {
      const f = await pick(camera); if (!f) return;
      b.disabled = true; try { await send(slot, id, f, isNew); flash(); await done(); } catch (e) { fail(e.message); } b.disabled = false;
    };
    for (const b of box.querySelectorAll("[data-shoot]")) go(b, b.dataset.shoot, true);
    for (const b of box.querySelectorAll("[data-choose]")) go(b, b.dataset.choose, false);
  }
  const slug = t => t.toLowerCase().normalize("NFD").replace(/[\u0300-\u036f]/g, "").replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 60);

  // ---- the Photos tab
  function tab(box, rooms) {
    box.innerHTML = `<p class="muted" style="margin:0">Pictures that playbook steps show: which cable, which socket, which button. People without an account can see them on a room's help page, so keep names, passwords and people out of the picture. Where and when a photo was taken is removed.</p>
      <label>Photos for<select id="ph-for"><option value="">Every room</option>${rooms}</select></label>
      <form id="ph-new" class="card stack" data-perm="LoadProgram"><label>Name of a new photo, such as “hdmi-cable”<input id="ph-id" maxlength="64" autocomplete="off" spellcheck="false" placeholder="hdmi-cable"></label>
        <div class="bar"><button type="button" id="ph-shoot" class="primary">Take a photo</button><button type="button" id="ph-choose">Choose a picture</button></div></form>
      <div id="ph-list" class="stack"></div>`;
    const slot = () => Number($("#ph-for").value) || null;
    const may = () => openvpAuth.can("LoadProgram") && (slot() || !openvpAuth.me?.slots);
    async function add(camera) {
      const id = slug($("#ph-id").value); if (!id) { $("#ph-id").focus(); return fail("Give the photo a name first."); }
      const f = await pick(camera); if (!f) return;
      try { await send(slot(), id, f, true); $("#ph-id").value = ""; flash(); await load(); } catch (e) { fail(e.message); }
    }
    $("#ph-new").onsubmit = e => e.preventDefault(); $("#ph-shoot").onclick = () => add(true); $("#ph-choose").onclick = () => add(false);
    async function load() {
      const n = slot(); let d; try { d = await api(base(n)); } catch (e) { return fail(e.message); } if (n !== slot()) return;
      $("#ph-new").hidden = !may();
      const uses = p => p.usedBy.length ? `<ul class="muted">${p.usedBy.map(u => `<li>${esc(u)}</li>`).join("")}</ul>` : `<div class="muted">Not used yet. Put <code>"photo": "${esc(p.id)}"</code> in a step.</div>`;
      $("#ph-list").innerHTML = d.problems.map(p => `<div class="note"><b>${esc(p.file)}</b>: ${esc(p.message)}</div>`).join("")
        + d.missing.map(p => `<div class="card ph"><h2>${esc(p.id)} ${pill("warn", "no photo yet")}</h2>${uses(p)}${may() ? `<div class="bar">${buttons(p.id)}</div>` : ""}</div>`).join("")
        + d.photos.map(p => `<div class="card ph"><img src="${esc(src(n, p))}" alt="${esc(p.caption || p.id)}" loading="lazy" width="${p.width}" height="${p.height}"><h2>${esc(p.id)}</h2>
          ${may() ? `<label>Caption<input data-caption="${esc(p.id)}" maxlength="200" value="${esc(p.caption)}"></label>` : p.caption ? `<div>${esc(p.caption)}</div>` : ""}
          <div class="muted">${p.width} × ${p.height}, ${fmtSize(p.bytes)}, ${esc(when(p.at))}${p.by ? ", " + esc(p.by) : ""}</div>${uses(p)}
          ${may() ? `<div class="bar">${buttons(p.id)}<span class="sp"></span><button class="danger" data-del="${esc(p.id)}">Delete</button></div>` : ""}</div>`).join("")
        || `<p class="muted">No photos yet.</p>`;
      wire($("#ph-list"), n, load, false);
      for (const i of $$("[data-caption]")) i.onchange = async () => { try { await api(`${base(n)}/${encodeURIComponent(i.dataset.caption)}/caption`, "PUT", { caption: i.value }); flash(); } catch (e) { fail(e.message); } };
      for (const b of $$("[data-del]")) b.onclick = async () => {
        const p = d.photos.find(x => x.id === b.dataset.del);
        if (!await confirmBox("Delete this photo?", (p.usedBy.length ? "It is still used: " + p.usedBy.join("; ") + ". " : "") + "This can't be undone.", "Delete", true)) return;
        try { await api(`${base(n)}/${encodeURIComponent(p.id)}?used=1`, "DELETE"); flash("Deleted"); load(); } catch (e) { fail(e.message); }
      };
    }
    $("#ph-for").onchange = load; return load();
  }
  return { base, src, shrink, pick, send, buttons, wire, tab };
})();
