// Update check for the Windows desktop app.
//
// Every push to the production branch publishes a GitHub release (see .github/workflows/windows-app.yml) with
// OpenVP-Setup-<version>.exe, the installer, and OpenVP.exe, the old single-file portable build, kept for a while
// so portable copies can find their way to the installer. This asks GitHub's public API for the latest release, a
// few seconds after start and then every few hours. If it's newer than this app, a banner at the bottom of the
// console window says so; pressing it (or Help > Check for updates) opens a pop-up that offers to update.
//
// How it updates depends on how this copy runs:
//   - Installed (by OpenVP-Setup): "Download and install" downloads the new installer, checks its size and SHA-256,
//     stops the server, quits, and runs the installer silently (/S --updated --force-run). The installer replaces
//     the files once the app has closed (it closes it if needed) and starts the new version.
//   - Portable OpenVP.exe, or an unpacked build (dist\win-unpacked): "Install" downloads the installer, quits and
//     runs it with its normal pages, so the person chooses the options (Start with Windows) once. Settings and
//     programs live in %APPDATA%\OpenVP either way, so the installed app carries on where this one stopped.
//   - macOS, Linux, or a release without an installer: the pop-up opens the release page.
//
// Free: the releases API needs no account or token (GitHub allows 60 unauthenticated requests an hour per IP;
// this makes a few a day). Nothing runs in dev mode (`npm start`).
const { app, dialog, ipcMain, net, shell } = require('electron');
const crypto = require('crypto');
const fs = require('fs');
const path = require('path');
const { Readable } = require('stream');
const { pipeline } = require('stream/promises');
const { spawn } = require('child_process');

const REPO = 'qureshiumar1983-eng/openVirtualProcessor';
const LATEST_API = `https://api.github.com/repos/${REPO}/releases/latest`;
const RELEASES_PAGE = `https://github.com/${REPO}/releases/latest`;
const SETUP_ASSET = /^OpenVP-Setup-.*\.exe$/i;
const FIRST_CHECK_MS = 15 * 1000;
const CHECK_EVERY_MS = 6 * 60 * 60 * 1000;

let opts = null;          // { getWindow, isConsoleUrl, beforeRestart }
let busy = false;         // a check, prompt or download is in progress
let timer = null;
let pending = null;       // { latest, current }: a newer release the banner is offering
let hiddenTag = null;     // the release whose banner was closed (until the app restarts)

const settingsPath = () => path.join(app.getPath('userData'), 'update.json');
const updatesDir = () => path.join(app.getPath('userData'), 'updates');
function loadSettings() {
  try { return JSON.parse(fs.readFileSync(settingsPath(), 'utf8')); } catch { return {}; }
}
function saveSettings(s) {
  try { fs.writeFileSync(settingsPath(), JSON.stringify(s, null, 2)); } catch { }
}

/** "v0.1.15" -> [0, 1, 15]. Returns null if it isn't a version number. */
function parseVersion(v) {
  const m = /^v?(\d+)\.(\d+)\.(\d+)/.exec(String(v || '').trim());
  return m ? m.slice(1).map(Number) : null;
}
function isNewer(latest, current) {
  const a = parseVersion(latest), b = parseVersion(current);
  if (!a || !b) return false;
  for (let i = 0; i < 3; i++) if (a[i] !== b[i]) return a[i] > b[i];
  return false;
}

/**
 * How this copy runs: 'installed' (by OpenVP-Setup, which leaves its uninstaller next to the exe), 'portable'
 * (electron-builder's portable launcher sets PORTABLE_EXECUTABLE_FILE), 'unpacked' (any other Windows build) or
 * 'other' (macOS, Linux).
 */
function installKind() {
  if (process.platform !== 'win32') return 'other';
  if (process.env.PORTABLE_EXECUTABLE_FILE) return 'portable';
  const dir = path.dirname(process.execPath);
  return fs.existsSync(path.join(dir, `Uninstall ${app.getName()}.exe`)) || fs.existsSync(path.join(dir, 'Uninstall OpenVP.exe'))
    ? 'installed' : 'unpacked';
}

async function fetchLatest() {
  const res = await net.fetch(LATEST_API, {
    headers: { Accept: 'application/vnd.github+json', 'User-Agent': 'OpenVP-desktop-updater' },
  });
  if (!res.ok) throw new Error(`GitHub answered ${res.status}`);
  const rel = await res.json();
  const setup = (rel.assets || []).find(a => SETUP_ASSET.test(a.name));
  return { tag: rel.tag_name, name: rel.name || rel.tag_name, notes: rel.body || '', url: rel.html_url, setup };
}

/**
 * Checks for a newer release. `manual` (a user asked) also reports "you're up to date" and errors, and shows a
 * version the user chose to skip.
 */
async function check(manual = false) {
  if (!app.isPackaged) {
    if (manual) dialog.showMessageBox(win(), { type: 'info', title: 'OpenVP', message: 'Updates are checked only in the packaged app, not in dev mode.' });
    return;
  }
  if (busy) return;
  busy = true;
  try {
    let latest;
    try { latest = await fetchLatest(); }
    catch (e) {
      if (manual) dialog.showMessageBox(win(), { type: 'warning', title: 'OpenVP', message: "Couldn't check for updates.", detail: e.message });
      return;
    }
    const current = app.getVersion();
    if (!isNewer(latest.tag, current)) {
      pending = null; hideBanner();
      if (manual) dialog.showMessageBox(win(), { type: 'info', title: 'OpenVP', message: `You have the latest version (v${current}).` });
      return;
    }
    const settings = loadSettings();
    if (!manual && settings.skipVersion === latest.tag) return;
    pending = { latest, current };
    if (manual) await prompt(latest, current, settings);
    else showBanner();
  } finally {
    busy = false;
  }
}

function win() {
  const w = opts && opts.getWindow();
  return w && !w.isDestroyed() ? w : undefined;
}

async function prompt(latest, current, settings) {
  const kind = installKind();
  const how = !latest.setup || kind === 'other' ? 'page' : kind === 'installed' ? 'update' : 'switch';
  const notes = latest.notes.replace(/\*\*/g, '').trim();
  const detail = {
    update: 'Download and install downloads it, closes OpenVP and installs it, which stops the programs that are running for a few seconds. OpenVP starts again by itself.',
    switch: 'OpenVP now installs like other Windows apps (Start menu, uninstaller, updates in one click). Install downloads the installer, closes OpenVP and opens the installer. Your settings and programs carry over.' +
      (kind === 'portable' ? `\n\nAfterwards you can delete this copy (${process.env.PORTABLE_EXECUTABLE_FILE}).` : ''),
    page: 'This opens the download page.',
  }[how];
  const { response } = await dialog.showMessageBox(win(), {
    type: 'info',
    title: 'OpenVP update',
    message: `A new version of OpenVP is available: ${latest.tag}`,
    detail: `You have v${current}.\n\n${notes}\n\n${detail}`,
    buttons: [{ update: 'Download and install', switch: 'Install', page: 'Download' }[how], 'Later', 'Skip this version'],
    defaultId: 0,
    cancelId: 1,
    noLink: true,
  });
  if (response === 2) { saveSettings({ ...settings, skipVersion: latest.tag }); pending = null; hideBanner(); return; }
  if (response !== 0) return;
  if (how === 'page') { shell.openExternal(latest.url || RELEASES_PAGE); return; }
  await downloadAndInstall(latest, how === 'update');
}

const BANNER_ID = 'openvp-update-banner';

/** Runs in the console page: draws the banner. Styles are set from script, so a page's CSP can't block them. */
function bannerScript(id, tag, current) {
  const api = window.openvpDesktop;
  if (!api || !api.updateNow || !document.body) return;
  const old = document.getElementById(id);
  if (old) old.remove();
  const bar = document.createElement('div');
  bar.id = id;
  bar.setAttribute('role', 'status');
  bar.style.cssText = 'position:fixed;left:50%;bottom:14px;transform:translateX(-50%);z-index:2147483647;display:flex;' +
    'align-items:center;gap:10px;max-width:calc(100vw - 28px);box-sizing:border-box;padding:8px 8px 8px 14px;' +
    'border-radius:8px;background:#1f6feb;color:#fff;font:13px/1.3 system-ui,"Segoe UI",sans-serif;' +
    'box-shadow:0 4px 16px rgba(0,0,0,.4)';
  const text = document.createElement('span');
  text.textContent = `OpenVP ${tag} is available (you have v${current}).`;
  const go = document.createElement('button');
  go.type = 'button';
  go.textContent = 'Download and install…';
  go.style.cssText = 'cursor:pointer;border:0;border-radius:5px;padding:5px 12px;background:#fff;color:#0b3d91;font:inherit;font-weight:600';
  go.addEventListener('click', () => api.updateNow());
  const close = document.createElement('button');
  close.type = 'button';
  close.textContent = '\u00d7';
  close.title = 'Hide until OpenVP is restarted';
  close.setAttribute('aria-label', close.title);
  close.style.cssText = 'cursor:pointer;border:0;background:transparent;color:#fff;font:inherit;font-size:18px;line-height:1;padding:2px 6px';
  close.addEventListener('click', () => { bar.remove(); api.hideUpdate(); });
  bar.append(text, go, close);
  document.body.appendChild(bar);
}

/** Console pages only (the loading screen and error pages have nothing to press). */
function bannerTarget() {
  const w = win();
  if (!w) return null;
  const url = w.webContents.getURL();
  return opts.isConsoleUrl && !opts.isConsoleUrl(url) ? null : w.webContents;
}

function showBanner() {
  if (!pending || hiddenTag === pending.latest.tag) return;
  const wc = bannerTarget();
  if (!wc) return;
  const args = [BANNER_ID, pending.latest.tag, pending.current].map(a => JSON.stringify(a)).join(',');
  wc.executeJavaScript(`(${bannerScript})(${args})`, true).catch(() => { });
}

function hideBanner() {
  const wc = bannerTarget();
  if (wc) wc.executeJavaScript(`(() => { const b = document.getElementById(${JSON.stringify(BANNER_ID)}); if (b) b.remove(); })()`, true).catch(() => { });
}

/** The banner was pressed: the same pop-up as Help > Check for updates, with the notes and the choices. */
async function bannerPressed() {
  if (!pending || busy) return;
  busy = true;
  try { await prompt(pending.latest, pending.current, loadSettings()); }
  finally { busy = false; }
}

async function download(asset, dest, onProgress) {
  const res = await net.fetch(asset.browser_download_url, { headers: { 'User-Agent': 'OpenVP-desktop-updater' } });
  if (!res.ok || !res.body) throw new Error(`Download failed (${res.status})`);
  const total = asset.size || Number(res.headers.get('content-length')) || 0;
  const hash = crypto.createHash('sha256');
  let got = 0;
  const body = Readable.fromWeb(res.body);
  body.on('data', chunk => { got += chunk.length; hash.update(chunk); if (total) onProgress(got / total); });
  await pipeline(body, fs.createWriteStream(dest));
  if (asset.size && got !== asset.size) throw new Error(`The download is incomplete (${got} of ${asset.size} bytes).`);
  const digest = typeof asset.digest === 'string' && asset.digest.startsWith('sha256:') ? asset.digest.slice(7) : null;
  if (digest && hash.digest('hex') !== digest.toLowerCase()) throw new Error("The download doesn't match the release (SHA-256 differs).");
}

/**
 * Downloads the installer and restarts into it: silently for an installed copy (the installer starts the new
 * version when it's done), with its pages for a portable or unpacked copy that is switching to the installer.
 */
async function downloadAndInstall(latest, silent) {
  const w = win();
  const progress = p => { if (w && !w.isDestroyed()) w.setProgressBar(p); };
  const dest = path.join(updatesDir(), latest.setup.name);
  try {
    fs.mkdirSync(updatesDir(), { recursive: true });
    progress(0.01);
    await download(latest.setup, dest, progress);
  } catch (e) {
    try { fs.rmSync(dest, { force: true }); } catch { }
    progress(-1);
    dialog.showMessageBox(win(), { type: 'error', title: 'OpenVP update', message: "The update couldn't be downloaded.", detail: e.message });
    return;
  }
  progress(-1);
  saveSettings({ ...loadSettings(), installing: { tag: latest.tag, at: Date.now() } });
  await opts.beforeRestart(() => runInstaller(dest, silent));
}

/**
 * Starts the installer once this app has gone. A portable copy's launcher (this app's parent process) stays
 * open for a while after the app quits, cleaning up the files it unpacked; the installer would see it as a
 * running OpenVP and ask to close it, so PowerShell waits for it first. The path goes in through the
 * environment, so odd characters in it can't break the command.
 */
function runInstaller(setup, silent) {
  const args = silent ? ['/S', '--updated', '--force-run'] : [];
  if (installKind() !== 'portable') { spawn(setup, args, { detached: true, stdio: 'ignore' }).unref(); return; }
  const cmd = `Wait-Process -Id ${Number(process.ppid)} -Timeout 120 -ErrorAction SilentlyContinue; Start-Process -FilePath $env:OPENVP_SETUP`;
  spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-WindowStyle', 'Hidden', '-Command', cmd], {
    detached: true, stdio: 'ignore', windowsHide: true, env: { ...process.env, OPENVP_SETUP: setup },
  }).unref();
}

/** After an update restarted the app: if it's still the old version, says so (the installer failed or was cancelled). */
function reportLastInstall() {
  const settings = loadSettings();
  const last = settings.installing;
  if (!last) return;
  delete settings.installing;
  saveSettings(settings);
  if (Date.now() - (last.at || 0) > 24 * 60 * 60 * 1000 || !isNewer(last.tag, app.getVersion())) return;
  setTimeout(() => dialog.showMessageBox(win(), { type: 'warning', title: 'OpenVP update',
    message: `OpenVP ${last.tag} wasn't installed: this is still v${app.getVersion()}.`,
    detail: 'The installer was closed or failed. Try Help > Check for updates again, or download the installer from the releases page.' }), 3000);
}

/** Deletes downloaded installers once they've been used, and what the old portable updater left behind. */
function cleanUp() {
  if (!loadSettings().installing) { try { fs.rmSync(updatesDir(), { recursive: true, force: true }); } catch { } }
  const exe = process.env.PORTABLE_EXECUTABLE_FILE;
  if (exe) for (const f of [exe + '.old', path.join(path.dirname(exe), 'OpenVP.exe.download')]) { try { fs.rmSync(f, { force: true }); } catch { } }
}

/**
 * Starts checking. `getWindow` returns the window to attach pop-ups and the banner to; `isConsoleUrl(url)` says
 * whether a page is OpenVP's console (the banner is shown only there); `beforeRestart(launch)` stops the
 * server, calls `launch()` (which starts the installer) and quits.
 */
function start(options) {
  if (!app.isPackaged || timer) return;
  opts = options;
  reportLastInstall();
  cleanUp();
  // Only the main window's own page may ask; the banner is redrawn after each page change.
  const fromWindow = e => { const w = win(); return !!w && e.sender === w.webContents; };
  ipcMain.on('openvp:update-now', e => { if (fromWindow(e)) bannerPressed(); });
  ipcMain.on('openvp:update-hide', e => { if (fromWindow(e) && pending) hiddenTag = pending.latest.tag; });
  const w = win();
  if (w) w.webContents.on('did-finish-load', showBanner);
  setTimeout(() => check(false), FIRST_CHECK_MS);
  timer = setInterval(() => check(false), CHECK_EVERY_MS);
}

module.exports = { start, check, isNewer, parseVersion, bannerScript, installKind };
