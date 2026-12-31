// "Play it again" in the results on the Room health page: a failed check, away from the room (docs/reproduce.md).
// Uses the page's own $, esc, api, act, pill, when, fail and downloadBlob. Texts come from programs and devices, so all are escaped.
const openvpRepro = (() => {
  const V = { same: ["ok", "Failed the same way"], different: ["warn", "Failed differently"], passes: ["warn", "Doesn't fail here"], unknown: ["", "Couldn't be tried"] };
  let timer = 0;
  // The buttons beside a failed result, when it can be played again.
  async function kept(slot) { try { return new Set((await api(`/api/slots/${slot}/repro`)).runs.map(r => r.id)); } catch { return new Set(); } }
  function button(el, slot, run) { act(el, "Play it again…", "Try this failure again away from the room, or take it to another computer", () => open(slot, run), "Debug"); }

  function open(slot, run) {
    $("#res-title").textContent = run ? "Play this failure again" : "Play a failure from a file"; $("#res-back").hidden = true;
    $("#res-body").innerHTML = `<p>OpenVP runs the same program in a processor of its own, with the saved files and the date of that moment and simulators that answer as the devices did. The room isn't touched.</p>
      <p class="note">The file holds the program, its saved files and the device traffic. Known passwords were replaced, but others may be in it: look through it before you give it to anyone.</p>
      ${run ? "" : `<label>File from this or another OpenVP (.openvp-repro.json). Its program will run on this computer, so only open files you trust.<input type="file" id="rp-file" accept=".json"></label>`}
      <div id="rp-btns"></div><div id="rp-out" aria-live="polite"></div>`;
    const b = $("#rp-btns");
    act(b, "Play it here", "Nothing in the slot changes", () => start(slot, run), "LoadProgram", "primary");
    if (run) {
      act(b, "Download the file", "With the program, for another computer: openvp repro FILE", () => get(`/api/slots/${slot}/repro/${encodeURIComponent(run)}/download`, "failure.openvp-repro.json"), "Debug");
      act(b, "Without the program", "The same file, smaller, for someone who has the program", () => get(`/api/slots/${slot}/repro/${encodeURIComponent(run)}/download?program=false`, "failure.openvp-repro.json"), "Debug");
    }
    if (!$("#res-dlg").open) $("#res-dlg").showModal();
  }
  async function get(url, name) { try { await downloadBlob(await api(url, "GET", undefined, true), name); } catch (e) { say(e.message); } }
  const say = m => { const o = $("#rp-out"); if (o) o.innerHTML = `<div class="err">${esc(m)}</div>`; };

  async function start(slot, run) {
    let body = { run };
    if (!run) { const f = $("#rp-file").files[0]; if (!f) return say("Choose a file first."); body = new FormData(); body.append("file", f); }
    try { await api(`/api/slots/${slot}/repro/replay`, "POST", body); follow(slot); } catch (e) { say(e.message); }
  }
  async function follow(slot) {
    clearTimeout(timer);
    const o = $("#rp-out"); if (!o || !$("#res-dlg").open) return;
    let r; try { r = (await api(`/api/slots/${slot}/repro`)).replay; } catch (e) { return say(e.message); }
    if (!r.finished) {
      o.innerHTML = `<p class="muted">${esc(r.doing)}</p>`;
      act(o, "Stop", "Stop playing it", async () => { try { await api(`/api/slots/${slot}/repro/replay`, "DELETE"); } catch { } }, "LoadProgram");
      timer = setTimeout(() => follow(slot), 1000); return;
    }
    if (r.error) return say(r.error);
    const x = r.result, notes = x.notes.length ? `<ul class="muted">${x.notes.map(n => `<li>${esc(n)}</li>`).join("")}</ul>` : "";
    o.innerHTML = `<div class="test">${pill(...V[x.verdict])} <div>${esc(x.headline)}</div>${x.verdict === "same" && x.freshStart ? `<div class="muted">From a program that had just started.</div>` : ""}${notes}</div>`;
    act(o, "Save as a test", "A test suite, a test rig with the simulators, and the program, in one zip", () => get(`/api/slots/${slot}/repro/replay/test`, "openvp-test.zip"), "Debug");
  }
  return { kept, button, open };
})();
