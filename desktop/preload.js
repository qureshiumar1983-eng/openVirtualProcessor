// Runs in the OpenVP console window before the page. A web page only ever gets a picked file's contents; the
// desktop app can also say where the file is on disk, so OpenVP can bring its .sig along and reload the program
// when it changes. The page can also tell the app that the "update available" banner (which the app draws in the
// page, see updater.js) was pressed or closed, ask for a see-through window for the glass theme, and open an http(s)
// link in the default browser. Nothing else is exposed to the page.
const { contextBridge, ipcRenderer, webUtils } = require('electron');

contextBridge.exposeInMainWorld('openvpDesktop', {
  /** Full path of a File from an <input type=file> or a drop, or '' if it has none. */
  pathForFile: file => { try { return webUtils.getPathForFile(file) || ''; } catch { return ''; } },
  /** The update banner was pressed: opens the app's update pop-up (it still asks before updating). */
  updateNow: () => ipcRenderer.send('openvp:update-now'),
  /** The update banner was closed: don't show it again until the app restarts. */
  hideUpdate: () => ipcRenderer.send('openvp:update-hide'),
  /** True where the window itself can be see-through (Windows 11 Acrylic, macOS vibrancy). */
  glassSupported: process.platform === 'win32' || process.platform === 'darwin',
  /** The "iOS glass" theme is on or off: make the window see-through to the apps behind it, or solid again. */
  setGlass: on => ipcRenderer.send('openvp:glass', !!on),
  /** Open an http(s) link in the default web browser (Share link → Open xpanel), even one pointing at this OpenVP. */
  openExternal: url => ipcRenderer.send('openvp:open-external', String(url)),
});
