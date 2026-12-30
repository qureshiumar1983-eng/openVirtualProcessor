// OpenVP desktop app: starts the OpenVP server with no console window, waits for it, and shows the web
// console in an Electron window. Quitting the app stops the server. If an OpenVP server is already running
// on the port (say, one started from the command line), the window just connects to it and leaves it running.
//
// Two modes:
//   - Packaged (installed by OpenVP-Setup, or the portable OpenVP.exe): runs the server bundled in resources/server.
//   - Dev (`npm start`): runs the server from source with `dotnet watch`, serves the web pages straight from
//     src/OpenVP.Server/wwwroot, and reloads the windows when a page changes or the server restarts after a
//     C# change. Needs the .NET 8 SDK.
const { app, BrowserWindow, Menu, Tray, Notification, nativeImage, dialog, shell, powerSaveBlocker, ipcMain } = require('electron');
const { spawn, spawnSync } = require('child_process');
const fs = require('fs');
const http = require('http');
const net = require('net');
const path = require('path');
const updater = require('./updater');
const alertsStream = require('./alerts-stream');
const { makeIcon } = require('./tray-icon');

const PORT = 8080;
const BASE = `http://localhost:${PORT}/`;

const DEV = !app.isPackaged;

// Kiosk: `OpenVP.exe --kiosk` opens the generated panel full screen with no menu, window frame or tray; `--kiosk=panel.html?ipid=03&slot=1`
// (or any other page of the local OpenVP server) opens that instead. The page's hidden exit (five taps in the top-left corner)
// leaves kiosk mode and the window returns to normal. Needs a screen to test, so it has not been run on real hardware.
const KIOSK_PAGE = (() => {
  const a = process.argv.find(x => x === '--kiosk' || x.startsWith('--kiosk='));
  if (!a) return null;
  const v = (a.includes('=') ? a.slice(a.indexOf('=') + 1) : '').trim().replace(/^\/+/, '');
  return v && !/^[a-z][a-z0-9+.-]*:/i.test(v) ? v : 'autopanel.html';   // only a page of this server, never another site
})();
const kioskUrl = () => { const u = new URL(KIOSK_PAGE, BASE); u.searchParams.set('kiosk', '1'); return u.toString(); };
let sleepBlocker = null;
const SERVER_SRC = path.join(__dirname, '..', 'src', 'OpenVP.Server');
const WWWROOT_SRC = path.join(SERVER_SRC, 'wwwroot');

let server = null;        // the server process, if we started it
let quitting = false;
let mainWindow = null;
let tray = null;          // the tray icon, coloured by the alert status
let stream = null;        // the alert stream subscription (see alerts-stream.js)
let alertStatus = null;   // last { critical, warning, ..., color } from the server, or null while not connected

// Settings of the app itself (not of the OpenVP server), kept in userData/desktop.json.
const prefsPath = () => path.join(app.getPath('userData'), 'desktop.json');
// Windows (desktop) notifications for alerts are off until the person turns them on in Settings. They used to be on by default under the key
// `notifications`, which every existing desktop.json has saved as true, so the setting now lives under a new key and the old one is ignored.
const prefs = { desktopNotifications: false, closeToTray: false };
function loadPrefs() {
  try { const p = JSON.parse(fs.readFileSync(prefsPath(), 'utf8')); delete p.notifications; Object.assign(prefs, p); } catch { }
}
function setPref(key, value) { prefs[key] = value; savePrefs(); updateTray(); setMenu(); }
function savePrefs() { try { fs.mkdirSync(path.dirname(prefsPath()), { recursive: true }); fs.writeFileSync(prefsPath(), JSON.stringify(prefs, null, 2)); } catch { } }

if (!app.requestSingleInstanceLock()) {
  app.quit();
} else {
  app.on('second-instance', () => {
    if (mainWindow) { if (mainWindow.isMinimized()) mainWindow.restore(); mainWindow.show(); mainWindow.focus(); }
  });
  if (process.platform === 'win32') app.setAppUserModelId('org.openvp.desktop');   // Windows needs this to show notifications
  app.whenReady().then(start);
}

// Start with Windows: an entry named "OpenVP" in the current user's Run key, the same one the installer's
// "Start OpenVP when Windows starts" box writes (desktop/build/installer.nsh). reg.exe reads and writes it, so
// the app and the installer agree on its name and value whatever Electron's own login-item naming does.
const RUN_KEY = 'HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run';
const APPROVED_KEY = 'HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run';
const canStartWithWindows = () => process.platform === 'win32' && !DEV;
const startupExe = () => process.env.PORTABLE_EXECUTABLE_FILE || process.execPath;
const reg = (...args) => spawnSync('reg.exe', args, { windowsHide: true }).status === 0;
let startsAtLogin = null;   // read once (the menu is rebuilt often), then kept in step with the menu item
function startsWithWindows() {
  if (startsAtLogin === null) startsAtLogin = canStartWithWindows() && reg('query', RUN_KEY, '/v', 'OpenVP');
  return startsAtLogin;
}
function setStartWithWindows(on) {
  if (on) {
    reg('add', RUN_KEY, '/v', 'OpenVP', '/t', 'REG_SZ', '/d', `"${startupExe()}"`, '/f');
    reg('delete', APPROVED_KEY, '/v', 'OpenVP', '/f');   // clears an "off" left by Task Manager's Startup tab
  } else {
    reg('delete', RUN_KEY, '/v', 'OpenVP', '/f');
    reg('delete', APPROVED_KEY, '/v', 'OpenVP', '/f');
  }
  startsAtLogin = null;
  setMenu();
}

const dataDir = () => path.join(app.getPath('userData'), 'data');
const logPath = () => path.join(app.getPath('userData'), 'openvp.log');

function serverExe() {
  return path.join(process.resourcesPath, 'server', process.platform === 'win32' ? 'openvp.exe' : 'openvp');
}

/** Resolves true if something on the port answers like an OpenVP server. */
function isOpenVpRunning() {
  return new Promise(resolve => {
    const req = http.get(BASE + 'api/info', { timeout: 1000 }, res => {
      let body = '';
      res.on('data', d => (body += d));
      res.on('end', () => resolve(res.statusCode === 200 && body.includes('OpenVP')));
    });
    req.on('error', () => resolve(false));
    req.on('timeout', () => { req.destroy(); resolve(false); });
  });
}

function isPortTaken() {
  return new Promise(resolve => {
    const s = net.connect(PORT, '127.0.0.1');
    s.setTimeout(500);
    s.on('connect', () => { s.destroy(); resolve(true); });
    s.on('error', () => resolve(false));
    s.on('timeout', () => { s.destroy(); resolve(false); });
  });
}

function fail(message) {
  dialog.showErrorBox('OpenVP', message);
  quitting = true;
  app.quit();
}

function startServer() {
  fs.mkdirSync(dataDir(), { recursive: true });
  const args = [`--urls=http://0.0.0.0:${PORT}`, `--OpenVP:DataDirectory=${dataDir()}`];
  if (DEV) {
    // dotnet watch rebuilds and restarts the server when C# changes; pages come straight from the source folder.
    server = spawn('dotnet', ['watch', 'run', '--project', SERVER_SRC, '--', ...args, `--webroot=${WWWROOT_SRC}`], {
      cwd: SERVER_SRC,
      windowsHide: true,
      stdio: ['ignore', 'inherit', 'inherit'],
      detached: process.platform !== 'win32',   // own process group, so the whole tree can be stopped
      // No browser refresh: this app reloads its own windows (below), and the refresh add-on that dotnet watch puts
      // into the server stops it from starting on a PC with only the .NET 10 SDK (10.0.4xx): "Could not load
      // ... Microsoft.Extensions.Configuration.Abstractions, Version=10.0.0.0".
      env: { ...process.env, OPENVP_HOST: 'desktop', DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER: '1', DOTNET_WATCH_RESTART_ON_RUDE_EDIT: '1', DOTNET_WATCH_SUPPRESS_BROWSER_REFRESH: '1' },
    });
  } else {
    const exe = serverExe();
    if (!fs.existsSync(exe)) throw new Error(`Can't find the OpenVP server at ${exe}`);
    const log = fs.createWriteStream(logPath());
    server = spawn(exe, args, { cwd: app.getPath('userData'), windowsHide: true, env: { ...process.env, OPENVP_HOST: 'desktop' }, stdio: ['ignore', 'pipe', 'pipe'] });
    server.stdout.pipe(log);
    server.stderr.pipe(log);
  }
  server.on('exit', code => {
    server = null;
    if (!quitting) fail(`The OpenVP server stopped (exit code ${code}).` + (DEV ? '' : `\n\nSee the log for details:\n${logPath()}`));
  });
  server.on('error', e => {
    if (quitting) return;
    fail(DEV ? `Couldn't run "dotnet watch": ${e.message}\n\nDev mode needs the .NET 8 SDK.` : `The OpenVP server didn't start: ${e.message}`);
  });
}

/** Dev mode: reload every window when a page in wwwroot changes, or when the server comes back after a restart. */
function watchForChanges() {
  const reloadAll = () => BrowserWindow.getAllWindows().forEach(w => {
    if (isOpenVpUrl(w.webContents.getURL())) w.webContents.reloadIgnoringCache();
  });
  let timer = null;
  try {
    fs.watch(WWWROOT_SRC, { recursive: true }, () => { clearTimeout(timer); timer = setTimeout(reloadAll, 150); });
  } catch (e) { console.warn('Not watching wwwroot:', e.message); }

  let wasUp = true;
  setInterval(async () => {
    const up = await isOpenVpRunning();
    if (up && !wasUp) reloadAll();
    wasUp = up;
  }, 1000);
}

async function waitUntilReady(ms) {
  const until = Date.now() + ms;
  while (Date.now() < until) {
    if (await isOpenVpRunning()) return true;
    if (quitting) return false;
    await new Promise(r => setTimeout(r, 250));
  }
  return false;
}

const isOpenVpUrl = url => {
  try { const u = new URL(url); return u.protocol === 'http:' && ['localhost', '127.0.0.1'].includes(u.hostname) && +u.port === PORT; }
  catch { return false; }
};

const POPUP_OPTIONS = { width: 1100, height: 800, autoHideMenuBar: true, backgroundColor: '#202020' };
const popups = new Map();   // window.open name -> its window, so a named window (openvp-debugger-2) is reused, as the browser does

/** The handlers every OpenVP window has: pop-ups, and keeping navigation inside OpenVP. */
function wire(win) {
  // Pop-ups on the OpenVP server (test panels, debugger, paths) get their own app window; other links open in
  // the normal browser. The pop-up is made here and the opener's request is denied, not 'allow'ed: with 'allow'
  // Electron puts a same-origin child in the opener's renderer process, so a busy debugger would freeze the
  // paths window. A window we create ourselves gets its own process. (No page uses window.opener or the
  // return value of window.open, which is null for a denied request.)
  win.webContents.setWindowOpenHandler(({ url, frameName }) => {
    if (isOpenVpUrl(url)) { openPopup(url, frameName); return { action: 'deny' }; }
    if (/^(https?|mailto):/.test(url)) shell.openExternal(url);
    return { action: 'deny' };
  });
  win.webContents.on('will-navigate', (e, url) => {
    if (!isOpenVpUrl(url)) { e.preventDefault(); if (/^https?:/.test(url)) shell.openExternal(url); }
  });
}

function openPopup(url, name) {
  const existing = name && popups.get(name);
  if (existing && !existing.isDestroyed()) {
    if (existing.isMinimized()) existing.restore();
    if (existing.webContents.getURL() !== url) existing.loadURL(url);
    existing.focus();
    return;
  }
  const win = new BrowserWindow({ ...POPUP_OPTIONS, title: 'OpenVP', icon: path.join(__dirname, 'build', 'icon.ico'),
    webPreferences: { contextIsolation: true, sandbox: true, preload: path.join(__dirname, 'preload.js') } });
  if (name) { popups.set(name, win); win.on('closed', () => { if (popups.get(name) === win) popups.delete(name); }); }
  wire(win);
  win.loadURL(url);
}

// ---------------------------------------------------------------- see-through windows for the "iOS glass" theme
// With the glass theme the page asks (openvpDesktop.setGlass) for the window itself to be see-through: Windows 11 draws
// its Acrylic material (a blur of the apps and desktop behind the window), macOS its vibrancy. Any other theme, or an
// older Windows, gets the normal solid window back. Only OpenVP's own pages can ask.
const SOLID_BG = '#202020';
function setGlass(win, on) {
  if (!win || win.isDestroyed()) return;
  try {
    if (process.platform === 'win32' && typeof win.setBackgroundMaterial === 'function') {
      win.setBackgroundColor(on ? '#00000000' : SOLID_BG);
      win.setBackgroundMaterial(on ? 'acrylic' : 'none');
    } else if (process.platform === 'darwin') {
      win.setBackgroundColor(on ? '#00000000' : SOLID_BG);
      win.setVibrancy(on ? 'under-window' : null);
    }
  } catch { /* not supported here: the page keeps its own wallpaper */ }
}
ipcMain.on('openvp:glass', (e, on) => {
  if (!isOpenVpUrl(e.senderFrame?.url || e.sender.getURL())) return;
  setGlass(BrowserWindow.fromWebContents(e.sender), !!on);
});
// Share link → Open xpanel: only OpenVP's own pages may ask, and only for http(s) links.
ipcMain.on('openvp:open-external', (e, url) => {
  if (!isOpenVpUrl(e.senderFrame?.url || e.sender.getURL())) return;
  try { const u = new URL(String(url)); if (u.protocol === 'http:' || u.protocol === 'https:') shell.openExternal(u.href); } catch { }
});

function createWindow(width, height) {
  const win = new BrowserWindow({
    width, height,
    ...(KIOSK_PAGE ? { kiosk: true, fullscreen: true, frame: false } : {}),
    title: 'OpenVP',
    backgroundColor: '#202020',
    autoHideMenuBar: !!KIOSK_PAGE,   // the menu bar holds OpenVP's pages, so it stays visible (hidden on a kiosk)
    icon: path.join(__dirname, 'build', 'icon.ico'),
    // The preload lets the console ask where a picked program file is, to load it with its .sig and watch it.
    webPreferences: { contextIsolation: true, sandbox: true, preload: path.join(__dirname, 'preload.js') },
  });
  wire(win);
  if (KIOSK_PAGE) {
    // The page left kiosk mode (its exit gesture): give the window its frame and menu back.
    const left = (_e, url) => { try { if (new URL(url).searchParams.get('kiosk') === '0') { win.setKiosk(false); win.setFullScreen(false); win.setAutoHideMenuBar(false); if (sleepBlocker !== null) { powerSaveBlocker.stop(sleepBlocker); sleepBlocker = null; } } } catch { } };
    win.webContents.on('did-navigate', left);
    win.webContents.on('did-navigate-in-page', left);
  }
  return win;
}

async function start() {
  loadPrefs();
  setMenu();
  if (KIOSK_PAGE) sleepBlocker = powerSaveBlocker.start('prevent-display-sleep');
  mainWindow = createWindow(1280, 860);
  // With "keep running in the tray" on, closing the window only hides it; OpenVP (and its programs) keep running until Quit in the tray menu.
  mainWindow.on('close', e => { if (!quitting && prefs.closeToTray && tray) { e.preventDefault(); mainWindow.hide(); } });
  mainWindow.on('closed', () => { mainWindow = null; app.quit(); });
  createTray();
  mainWindow.loadFile(path.join(__dirname, 'loading.html'));

  if (!(await isOpenVpRunning())) {
    if (await isPortTaken())
      return fail(`Port ${PORT} is already used by another program, so OpenVP can't start.\n\nClose that program and try again.`);
    try { startServer(); } catch (e) { return fail(e.message); }
    // The first dev build can take a while.
    if (!(await waitUntilReady(DEV ? 300000 : 60000))) {
      if (!quitting) fail('The OpenVP server didn\'t start.' + (DEV ? '' : `\n\nSee the log for details:\n${logPath()}`));
      return;
    }
  }
  if (!mainWindow) return;
  mainWindow.loadURL(KIOSK_PAGE ? kioskUrl() : BASE);
  startAlerts();
  refreshPlugins();
  setInterval(refreshPlugins, 60000);   // a plugin enabled or turned off on the Plugins page shows up within a minute
  if (DEV) watchForChanges();
  else if (KIOSK_PAGE) { /* no update banner or pop-ups on a kiosk screen */ }
  else updater.start({ getWindow: () => mainWindow, isConsoleUrl: isOpenVpUrl, beforeRestart: restartInto });
}

// ---------------------------------------------------------------- alerts: tray icon and desktop notifications

function showMainWindow() {
  if (!mainWindow) return;
  if (mainWindow.isMinimized()) mainWindow.restore();
  mainWindow.show();
  mainWindow.focus();
}

const statusText = () => {
  if (!alertStatus) return 'OpenVP: not connected';
  const { critical = 0, warning = 0 } = alertStatus;
  if (!critical && !warning) return 'OpenVP: all clear';
  return 'OpenVP: ' + [critical && `${critical} critical`, warning && `${warning} warning${warning > 1 ? 's' : ''}`].filter(Boolean).join(', ');
};

function updateTray() {
  if (!tray) return;
  const color = alertStatus ? alertStatus.color : 'grey';
  tray.setImage(nativeImage.createFromBuffer(makeIcon(color)));
  tray.setToolTip(statusText());
  tray.setContextMenu(Menu.buildFromTemplate([
    { label: statusText(), enabled: false },
    { type: 'separator' },
    { label: 'Open console', click: showMainWindow },
    { label: 'Alerts…', click: () => openPopup(BASE + 'alerts.html', 'openvp-alerts') },
    { label: 'Metrics…', click: () => openPopup(BASE + 'metrics.html', 'openvp-metrics') },
    { type: 'separator' },
    { label: 'Show Windows notifications for alerts', type: 'checkbox', checked: prefs.desktopNotifications, click: i => setPref('desktopNotifications', i.checked) },
    { label: 'Keep running in the tray when the window is closed', type: 'checkbox', checked: prefs.closeToTray, click: i => setPref('closeToTray', i.checked) },
    { type: 'separator' },
    { label: 'Quit OpenVP', click: () => { quitting = true; app.quit(); } },
  ]));
}

function createTray() {
  try {
    tray = new Tray(nativeImage.createFromBuffer(makeIcon('grey')));
    tray.on('click', showMainWindow);
    tray.on('double-click', showMainWindow);
    updateTray();
  } catch (e) { console.warn('No tray icon:', e.message); tray = null; }
}

/** One native notification for an alert the server streamed. Critical ones stay until dismissed where the OS allows. */
function notify(a) {
  if (!prefs.desktopNotifications || !Notification.isSupported()) return;
  const mark = a.event === 'resolved' ? 'Resolved: ' : a.event === 'test' ? 'Test: ' : '';
  const n = new Notification({
    title: `OpenVP · ${mark}${a.title}`,
    body: a.message || '',
    urgency: a.severity === 'critical' && a.event !== 'resolved' ? 'critical' : 'normal',
    timeoutType: a.severity === 'critical' && a.event !== 'resolved' ? 'never' : 'default',
  });
  n.on('click', () => { showMainWindow(); openPopup(BASE + 'alerts.html', 'openvp-alerts'); });
  n.show();
}

function startAlerts() {
  if (stream) return;
  stream = alertsStream.subscribe({
    base: BASE,
    onAlert: notify,
    onStatus: s => { const was = alertStatus; alertStatus = s; updateTray(); if (!was || was.critical !== s.critical || was.warning !== s.warning) setMenu(); },
    onConnection: c => { if (!c) { alertStatus = null; updateTray(); setMenu(); } },
  });
}

/** After an update: stop the server, wait for the port to free up, start the update helper (`launch`) and quit. */
async function restartInto(launch) {
  stopServer();
  for (let i = 0; i < 40 && await isPortTaken(); i++) await new Promise(r => setTimeout(r, 250));
  app.releaseSingleInstanceLock();
  launch();
  app.exit(0);
}

/**
 * The menu bar. Besides the usual File, Edit, View and Window menus it holds OpenVP's pages, grouped as Panels,
 * Tools, Monitor, Admin and Help; the console page hides its own copy of these menus when it runs in the app.
 * Each page item clicks the same link in the console, so it opens for the slot selected there, in the same named
 * window, exactly as the browser version does. Before the console has loaded, the page opens directly.
 */
let pluginPages = [];   // [{ name, menu, url }] for enabled plugins with a page, refreshed from the server

function openPage(selector, href) {
  const win = mainWindow;
  const direct = () => openPopup(new URL(href, BASE).toString(), '');
  if (!win || win.isDestroyed() || !isOpenVpUrl(win.webContents.getURL())) return direct();
  if (win.isMinimized()) win.restore();
  win.show();
  win.webContents.executeJavaScript(`(() => { const el = document.querySelector(${JSON.stringify(selector)}); if (!el) return false; el.click(); return true; })()`, true)
    .then(ok => { if (!ok) direct(); }, direct);
}

async function refreshPlugins() {
  try {
    const r = await fetch(new URL('/api/plugins', BASE));
    if (!r.ok) return;
    const d = await r.json();
    const next = (d.plugins || []).filter(p => p.enabled && p.hasUi && p.menu)
      .map(p => ({ name: p.name, menu: p.menu, url: new URL(`/api/plugins/${encodeURIComponent(p.name)}/ui/${encodeURI(p.uiPage || '')}`, BASE).toString() }));
    if (JSON.stringify(next) !== JSON.stringify(pluginPages)) { pluginPages = next; setMenu(); }
  } catch { }
}

function setMenu() {
  const page = (label, selector, href) => ({ label, click: () => openPage(selector, href) });
  const alerts = alertStatus ? (alertStatus.critical || 0) + (alertStatus.warning || 0) : 0;
  const template = [
    ...(process.platform === 'darwin' ? [{ role: 'appMenu' }] : []),
    { role: 'fileMenu' },
    { role: 'editMenu' },
    { role: 'viewMenu' },
    { label: 'Panels', submenu: [
      page('Test panel', '#nav-panel', 'panel.html'),
      page('Generated panel', '#autopanel-link', 'autopanel.html'),
      page('Emulate', '#nav-emulate', 'emulate.html'),
      page('Rack', '#nav-rack', 'rack.html'),
    ] },
    { label: 'Tools', submenu: [
      page('Devices', '#devices-link', 'devices.html'),
      page('Integrations', '#integrations-link', 'integrations.html'),
      page('Schedules', '#nav-schedules', 'schedules.html'),
      page('Backups', '#backup-link', 'backup.html'),
      page('Push to other machines', '#nav-push', 'targets.html'),
      page('Hub', '#nav-hub', 'hub.html'),
      { type: 'separator' },
      page('Templates…', '#tpl-open', '/'),
      page('Examples', '#nav-examples', 'examples.html'),
      ...(pluginPages.length ? [{ type: 'separator' }, ...pluginPages.map(p => ({ label: p.menu, click: () => openPopup(p.url, 'openvp-plugin-' + p.name) }))] : []),
    ] },
    { label: alerts ? `Monitor (${alerts > 99 ? '99+' : alerts})` : 'Monitor', submenu: [
      page('Metrics', '#nav-metrics', 'metrics.html'),
      page(alerts ? `Alerts (${alertStatus.critical} critical, ${alertStatus.warning} warning)` : 'Alerts', '#alerts-link', 'alerts.html'),
      page('Compatibility', '#nav-compat', 'compat.html'),
    ] },
    { label: 'Settings', submenu: [
      { label: 'Show Windows notifications for alerts', type: 'checkbox', checked: prefs.desktopNotifications,
        toolTip: 'Pop up a notification when an alert is raised or resolved. Off by default; alerts still show on the tray icon and the Alerts page.',
        click: i => setPref('desktopNotifications', i.checked) },
      { label: 'Keep running in the tray when the window is closed', type: 'checkbox', checked: prefs.closeToTray,
        click: i => setPref('closeToTray', i.checked) },
      ...(canStartWithWindows() ? [{ label: 'Start OpenVP when Windows starts', type: 'checkbox', checked: startsWithWindows(),
        click: i => setStartWithWindows(i.checked) }] : []),
      { type: 'separator' },
      { label: 'Send a test notification', enabled: prefs.desktopNotifications && Notification.isSupported(),
        click: () => notify({ event: 'test', title: 'Notifications are on', message: 'OpenVP will show alerts like this one.', severity: 'info' }) },
    ] },
    { label: 'Admin', submenu: [
      page('Security', '#security-link', 'security.html'),
      page('Labs', '#nav-labs', 'labs.html'),
    ] },
    { role: 'windowMenu' },
    { role: 'help', submenu: [
      page('OpenVP help', '#nav-help', 'help.html#console'),
      page('Keyboard shortcuts', '#keys-open', '/'),
      page('Welcome screen', '#welcome-link', '/'),
      { type: 'separator' },
      page('Report a bug…', '#nav-bug', 'bug.html'),
      { type: 'separator' },
      { label: 'Check for updates…', click: () => updater.check(true) },
      { label: 'Download the latest version', click: () => shell.openExternal('https://github.com/qureshiumar1983-eng/openVirtualProcessor/releases/latest') },
      { label: 'All releases', click: () => shell.openExternal('https://github.com/qureshiumar1983-eng/openVirtualProcessor/releases') },
      { type: 'separator' },
      { label: `OpenVP v${app.getVersion()}`, enabled: false },
    ] },
  ];
  Menu.setApplicationMenu(Menu.buildFromTemplate(template));
}

function stopServer() {
  quitting = true;
  if (!server) return;
  const s = server;
  server = null;
  try {
    // dotnet watch runs the server as a child process, so stop the whole tree. (This also takes down cloudflared,
    // the internet tunnel, which the server starts as its own child, so no tunnel is left running.)
    if (process.platform === 'win32') spawnSync('taskkill', ['/pid', String(s.pid), '/T', '/F'], { windowsHide: true });
    else if (DEV) process.kill(-s.pid, 'SIGKILL');   // dotnet watch ignores SIGTERM
    else s.kill();
  } catch { }
}

app.on('before-quit', () => { quitting = true; if (stream) stream.stop(); if (tray) { tray.destroy(); tray = null; } stopServer(); });
app.on('window-all-closed', () => app.quit());
process.on('exit', stopServer);
for (const sig of ['SIGINT', 'SIGTERM']) process.on(sig, () => { stopServer(); app.quit(); });
