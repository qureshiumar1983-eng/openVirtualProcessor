# OpenVP — open-source virtual control processor

OpenVP runs control programs on any Linux, Windows or macOS machine, like Crestron's VC-4 does, but it's open source and needs no license server. It runs both kinds of program:

- **SIMPL# Pro programs**: the compiled `.cpz` archive or the program `.dll`
- **SIMPL Windows programs**: the compiled `.lpz` (no source needed), or the `.smw` source file

You get up to 10 program slots, browser panels and (experimental) real touch panels over CIP, EISC links between slots, a per-slot console, and a web debugger where each slot's signals stay separate.

> **Status: early (0.1).** The sample programs in this repo run end to end and are covered by tests. Real-world programs will hit APIs and symbols that aren't implemented yet. The tool tells you exactly which ones (see [Compatibility](#compatibility)), and filling them in is the main work ahead. The features for [looking after live rooms](#looking-after-live-rooms) are new, and have been tested with automated tests, test programs and simulated devices, not in real rooms.

> **Not affiliated with Crestron.** Crestron, SIMPL, SIMPL#, VC-4 and related names are trademarks of Crestron Electronics, Inc. OpenVP is an independent, clean-room implementation and contains no Crestron code, firmware or SDK files. Read your Crestron license agreements before using this with their software. This isn't legal advice.

## Quick start

Requires the [.NET 8 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/qureshiumar1983-eng/openVirtualProcessor.git
cd openVirtualProcessor
dotnet run --project src/OpenVP.Server
```

Open **http://localhost:8080**. New here? Click **Try the demo** (on the Welcome screen, in the console or in the search box, `Ctrl+K`): it loads the two sample programs into slots 1 and 2, starts them and opens a test panel; press button 10 on it and watch the other slot answer. From another machine you'll be asked for the access key, which the server prints when it starts (see [Security](#security)). Pick a slot, choose a `.cpz`, `.dll`, `.lpz` or `.smw` file, and OpenVP tells you whether it will run (green *Will run*, amber *Will partly run*, red *Won't run*, with the reasons). Then click **Load & start**; the verdict is advice and never blocks the load. Click **open test panel** next to a device to get a browser panel at that IP ID. Every page has a **Help** link that explains what each button on it does. The first time, a short welcome screen explains what OpenVP is and what to do first; finish or skip it and it stays away for everyone. Reopen it from **Help**.

### Desktop app (Windows)

**The Windows app** is OpenVP as a desktop app (Electron): no .NET needed, no console window. Install it with **`OpenVP-Setup-<version>.exe`**. It installs for your Windows user only (in `%LOCALAPPDATA%\Programs\OpenVP`, no admin rights needed; the installer also offers to install for everyone on the PC) and adds Start menu and desktop shortcuts and an uninstaller. The last page has a **Start OpenVP when Windows starts** box, unticked by default; you can change it later under **Settings → Start OpenVP when Windows starts**. Open it and the web console opens in its own window. Test panels and the debugger open in their own windows too. OpenVP's pages are in the app's menu bar: **Panels** (test panel, generated panel, emulate, rack), **Tools** (devices, integrations, schedules, backups, push, templates, examples and plugin pages), **Monitor** (metrics, alerts with the active count in the menu's name, compatibility), **Admin** (security, labs) and **Help**; in a browser the same menus are drop-downs at the top of the console. Closing the main window stops OpenVP. Your data and the log (`openvp.log`) are kept in `%APPDATA%\OpenVP`; shared-panel links are in `%APPDATA%\OpenVP\data\shares.json` and a downloaded `cloudflared` in `%APPDATA%\OpenVP\data\tools`. The internet tunnel is stopped when the app quits. The first time it runs, Windows may ask whether to let it through the firewall; allow it if you want panels or other machines to connect.

**Loading from your computer.** In the desktop app, **Load & start** loads the program from where it is on disk rather than uploading a copy, so the files that belong with it come along without picking them: the `.sig` with the same name (or the only `.sig` in that folder), the `.lpz` behind a `.smw`, and sidecars such as `.openvp.json`. Tick **Reload when the file changes** and the slot reloads by itself whenever the program or its `.sig` changes, for example every time you compile in SIMPL Windows. A running program starts again and a stopped one stays stopped. In a browser on the OpenVP computer itself, **Load from path…** does the same from a typed path. From other machines you still upload the files.

Download the latest from the [Releases](https://github.com/qureshiumar1983-eng/openVirtualProcessor/releases) page: every push to `production` builds a new installer, checks that it installs, starts, updates itself and uninstalls, and publishes it there. Each release also has **`OpenVP.exe`**, the older single-file portable version (nothing to install). It is kept for now so portable copies can switch: when it finds an update, it offers to install OpenVP properly instead.

**Updates.** OpenVP checks that Releases page when it starts and every 6 hours (it uses GitHub's free public API, no account needed). When there's a newer version a banner at the bottom of the window says so; press **Download and install…** on it and a pop-up offers **Download and install**, **Later** or **Skip this version** (the **×** hides the banner until OpenVP is restarted). Download and install downloads the new installer, checks it against the release's SHA-256, closes OpenVP and runs the installer silently. The installer replaces the files and starts the new version. That stops your running programs for a few seconds; your settings and Start with Windows choice are kept. The portable `OpenVP.exe` offers **Install** instead: it closes and opens the installer, and the installed app picks up the same settings and programs (they're in `%APPDATA%\OpenVP` either way), after which you can delete the portable file. To check right away, press Alt and choose **Help → Check for updates…**.

**Working on OpenVP** (needs the .NET 8 SDK and Node.js): double-click **`Start OpenVP.bat`**, or run `npm install` once and then `npm start` in `desktop/`. That opens the app on your source code: edits to the web pages (`src/OpenVP.Server/wwwroot`) show up in the window straight away, and C# changes rebuild and restart the server automatically (about 10–15 seconds) and the window reloads. To build the app on your PC, run **`publish-desktop.bat`** (or `npm run build` in `desktop/`); it writes the installer `desktop\dist\OpenVP-Setup-<version>.exe` and the portable `desktop\dist\OpenVP.exe`.

### Linux and macOS packages

The **Packages** workflow (`.github/workflows/packages.yml`) builds these on every push to the `production` branch or when started by hand under Actions > Packages (they are kept as artifacts of the run), and when a tag like `v0.2.0` is pushed (they are attached to that tag's release, not marked *Latest*). Pushes to `main` do not build anything; merge `main` into `production` to build. The **Windows app** workflow also runs on every push to `production` and publishes the installer and `OpenVP.exe` as the *Latest* release. Everything is self-contained: no .NET install needed.

| What | Files |
| --- | --- |
| Server, Linux | `openvp_VERSION_amd64.deb`, `openvp-VERSION-1.x86_64.rpm`, `openvp-server-VERSION-linux-x64.tar.gz`, and the same for `arm64` (`aarch64`) |
| Server, macOS | `openvp-server-VERSION-osx-arm64.tar.gz`, `openvp-server-VERSION-osx-x64.tar.gz` |
| Desktop app, Linux (x64) | `OpenVP-VERSION-x86_64.AppImage`, `OpenVP-Desktop-VERSION-amd64.deb` |
| Desktop app, macOS | `OpenVP-VERSION-arm64.dmg`, `OpenVP-VERSION-x64.dmg` |

**Linux server (`.deb` / `.rpm`).** `sudo apt install ./openvp_*.deb` or `sudo dnf install ./openvp-*.rpm`. It installs the server in `/usr/lib/openvp` (with `/usr/bin/openvp`) and a systemd service, `openvp`, that runs as its own `openvp` user and restarts if it fails. The service is **enabled but not started** by the install, so you can set it up first:

```bash
sudo systemctl start openvp          # then open http://localhost:8080
systemctl status openvp              # state
journalctl -u openvp -f              # log
sudo systemctl restart openvp        # after changing settings
```

The access key is printed in the log the first time (`journalctl -u openvp | grep -i "access key"`) and kept in `/var/lib/openvp/apikey.txt`. **Settings** go in `/etc/openvp/openvp.env` (`OpenVP__Slots=10`, `OpenVP__TelnetEnabled=true`, `Urls=http://127.0.0.1:8080`, see the comments in the file); it is a config file, so an upgrade keeps your edits. **Data** (programs, slot files, users and tokens, backups) is in `/var/lib/openvp`, owned by `openvp`, mode 0750. **Upgrading** with a newer package keeps the data and settings and restarts the service only if it was running. **Removing** the package stops and disables the service but keeps `/var/lib/openvp`, `/etc/openvp` and the user, because they hold your programs; to delete them as well: `sudo rm -rf /var/lib/openvp /etc/openvp && sudo userdel openvp`. The unit is hardened (`NoNewPrivileges`, `ProtectSystem=strict`, `ProtectHome`, `PrivateTmp`, `PrivateDevices`, kernel and cgroup protection, only the data folder is writable, and only the capability to listen on ports below 1024, for the SSH console on port 22 if you turn it on). It needs `libicu`, OpenSSL and `ca-certificates`, which the package depends on. The package version is the release tag; the server's own version (in `/api/info`) is set from it too. The packages are made with [nfpm](https://nfpm.goreleaser.com) (MIT) from `packaging/linux/`; to make them yourself, publish the server (`dotnet publish src/OpenVP.Server -c Release -r linux-x64 --self-contained true -o /tmp/openvp`), then `packaging/linux/install-nfpm.sh /tmp/nfpm && NFPM=/tmp/nfpm/nfpm packaging/linux/build.sh 0.2.0 linux-x64 /tmp/openvp /tmp/out`. `packaging/linux/test-scripts.sh` checks the install, upgrade and removal scripts with stubbed commands.

**`.tar.gz` (Linux and macOS).** Unpack, then run `./openvp/openvp`; the data folder is `data/` in the folder you run it from, and `--OpenVP:DataDirectory=/some/path` moves it. A macOS download carries the quarantine flag, so the first run is refused; clear it with `xattr -dr com.apple.quarantine openvp`.

**Desktop app on Linux and macOS.** The same Electron app as the Windows one, with the server inside it; it works at `http://localhost:8080` with no login, like `OpenVP.exe`. Data and `openvp.log` are in `~/.config/OpenVP` (Linux) or `~/Library/Application Support/OpenVP` (macOS). On Linux make the AppImage executable and run it (`chmod +x OpenVP-*.AppImage && ./OpenVP-*.AppImage`; it needs `libicu` on the computer, and FUSE or `--appimage-extract-and-run`), or install the `.deb`. The built-in update check does not replace the file on Linux and macOS: it tells you a newer version exists and opens the download page. The **macOS `.dmg` is not signed** unless signing secrets are set on the repository, so macOS says the app is damaged or from an unidentified developer: right-click the app and choose Open, or run `xattr -cr /Applications/OpenVP.app`. To sign, add these under Settings > Secrets and variables > Actions; none is required, and the build never fails for lack of them: `MAC_CERTIFICATE_P12` (a Developer ID Application certificate as a base64 `.p12`) with `MAC_CERTIFICATE_PASSWORD` to sign, and also `APPLE_ID`, `APPLE_APP_SPECIFIC_PASSWORD` and `APPLE_TEAM_ID` to notarize. (A GitHub Actions `if:` cannot read a secret directly, so the workflow turns each set of secrets into a true/false value first and the signing steps ask that.) To build locally: publish the server for your platform into `desktop/server` (`dotnet publish src/OpenVP.Server -c Release -r osx-arm64 --self-contained true -o desktop/server`), then in `desktop/` run `npm ci && npm run dist:linux` or `npm run dist:mac -- --arm64 -c.mac.identity=null`.

Or with Docker:

```bash
docker build -t openvp .
docker run -p 8080:8080 -p 41794:41794 -p 49200:49200 -v $PWD/data:/app/data openvp
```

The container prints its access key at startup (`docker logs <container>`), and it's saved in `data/apikey.txt`. To choose your own, add `-e OpenVP__ApiKey=your-long-random-key`. For a long-running install use Docker Compose or the Helm chart, see [Deploying with Docker Compose and Helm](#deploying-with-docker-compose-and-helm).

### Try the samples

The **Try the demo** button does this for you. The built samples ship with the server (in `samples/` next to it, in `OpenVP.exe` and Docker too), so it needs no build and asks before replacing anything already in slots 1 or 2. To do it by hand:

```bash
dotnet build samples/SampleProgram          # a small SIMPL# Pro program
# then in the web console:
#   slot 1  ← samples/SampleProgram/bin/Debug/net8.0/SampleProgram.dll
#   slot 2  ← samples/SimplWindows/SampleProgram.smw  (also select SampleProgram.openvp.json)
```

Both register a panel at IP ID 03 and an EISC at IP ID 10 on 127.0.0.2. Press digital 10 on slot 1's panel and slot 2's panel lights up digital 10, and the reverse. That's a SIMPL# program and a SIMPL Windows program talking through the processor.

### Templates

**Tools → Templates** in the console's top bar (also in the search box) downloads two starter projects. Their files are in [`templates/`](templates) in this repo; the server builds the zips from them when you ask.

- **SIMPL# Pro starter** (`OpenVP-SimplSharp-Starter.zip`): `StarterProgram.csproj`, `ControlSystem.cs` (a touch panel at IP ID 03 and an EISC at IP ID 10, with comments on what each press does), a README and `lib/` with `SimplSharpPro.dll` and `OpenVP.Core.dll`. Unzip it, run `dotnet build` in `StarterProgram/` (needs the .NET 8 SDK), then load `bin/Debug/net8.0/StarterProgram.dll` into a slot. It builds against OpenVP's own copy of the SIMPL# Pro API under Crestron's assembly name (the same stub the sample program uses, see `samples/RefStub`), so the compiled program refers to `SimplSharpPro` as one built with Crestron's SDK does, and nothing in `lib/` is Crestron code. To build the same source for a real processor, point the two `<Reference>` lines in the project at Crestron's SDK. It comes with a [test suite](#test-suites) and a room check that pass on it.
- **CH5 / HTML panel starter** (`OpenVP-Ch5-Panel-Starter.ch5z`): `index.html`, `app.js` and `style.css` with buttons (digital joins 1, 2, 3 and 10), a slider (analog join 1) and text feedback (serial joins 2 and 10) on numeric joins, using `openvp-crcomlib.js`. Upload it for an IP ID (**Upload .ch5z…** in the IP table) and **Share…** it, see [Sharing a panel](#sharing-a-panel). It also works as a plain page: unzip it and open `index.html?host=localhost:8080&ipid=03&slot=1`, and it loads the join library from the console. It matches the SIMPL# starter (digital 1 lamp, analog 1 echo, serial 1 in upper case on serial 2) but any program works; change the joins.

## How it works

```
             ┌──────────────── OpenVP.Server (web console, REST, WebSockets) ───────────────┐
 browser ──► │  /ws/panel  ─┐                                         ┌─ /ws/trace (debugger)│
 CH5 page    │              ▼                                         │                      │
 touch panel │  CIP :41794 ─► JoinDevice (IP table, per slot) ◄──────►│  Processor           │
             │                    ▲            ▲                      │   slots 1–10         │
             │       SIMPL# runtime│            │SIMPL Windows runtime │   IntersystemBus     │
             │   (your .dll + API shim)      (.smw interpreter)        │   (EISC links)       │
             └────────────────────────────────────────────────────────────────────────────────┘
```

| Project | What it does |
|---|---|
| `OpenVP.Core` | Slots, IP table, join devices, per-slot event thread, log, trace, EISC bus |
| `OpenVP.SimplSharp` | Clean-room implementation of the SIMPL# / SIMPL# Pro API (`Crestron.SimplSharp.*` namespaces) |
| `src/Facades/*` | Empty assemblies named like Crestron's (`SimplSharpPro.dll`…) that forward every type to the shim |
| `OpenVP.SimplSharpHost` | Loads a program into its own unloadable load context, pointing its plain .NET file and network calls at OpenVP; compatibility scanner |
| `OpenVP.Simpl` | `.smw` parser and interpreter, symbol survey |
| `OpenVP.Lpz` | `.lpz` reader and runtime, and the logic symbol library both engines share (`LogicSymbolCatalog`) |
| `OpenVP.Panels` | Browser panel WebSocket protocol and the CIP server |
| `OpenVP.Server` | The app: web console, REST API, debugger stream, autoload |
| `templates/` | Files of the two starter projects (SIMPL# Pro, CH5 panel), shipped with the server and zipped on request |

### SIMPL# programs

A compiled program references Crestron's assembly names. Each slot gets its own .NET load context in which those names resolve to **facades** that forward to OpenVP's API. The program itself is never changed. Every program event (panel presses, `CTimer` callbacks, socket data) runs on that slot's own thread, one at a time.

Before running, OpenVP reads the metadata of the program and of every other `.dll` beside it, without running anything, and lists what won't work. Click **Compatibility** in the console, or check the log. It checks each call the way the runtime binds it: a member counts only if it has exactly the parameter types, return type, static or instance, and generic arity the program was compiled against, so a property of the wrong type or an event with another delegate type is caught before it fails. It lists:

- Crestron types and members OpenVP's API doesn't have yet (`MISSING TYPE`, `MISSING MEMBER Crestron.SimplSharpPro.ComPort.SetComPortSpec(...) : int`).
- **.NET Framework APIs that aren't in .NET 8** (`MISSING .NET API`). Programs are built for .NET Framework 4.7.2, and OpenVP runs them on .NET 8, which dropped a few things (Remoting, `AppDomain` creation, much of `System.Web`). A call to one fails with `MissingMethodException` or `TypeLoadException` when it runs.
- **Assemblies that can't be found** (`MISSING ASSEMBLY`): neither in the program's folder, nor Crestron's (served by OpenVP), nor part of .NET 8. WCF's `System.ServiceModel` is one.

A general-purpose library the program ships (Newtonsoft.Json and the like, anything that doesn't use Crestron's API) is checked too, but what it references is only noted in the log: such libraries are usually built to cope when an API isn't there.

The check can't see numeric values: an enum OpenVP numbers differently from Crestron's SDK compiles fine and only shows up as wrong behaviour. Those are fixed as programs reveal them (see below).

Implemented so far: `CrestronControlSystem`, `InitializeSystem`, program status events, `CrestronConsole` (print, console commands), `ErrorLog`, `CTimer`, `CrestronInvoke`, `CrestronThread.Thread`, `CCriticalSection`/`CMutex`/`CEvent`, `InitialParametersClass`, `TCPClient`, `ComPort` (`ControlSystem.ComPorts[1..8]`, virtual: see [COM terminal](#com-terminal)), `IROutputPort` (`ControlSystem.IROutputPorts[1..8]`, virtual), `BasicTriList` with all six sig collections and `SigChange`, touch panel and XPanel classes with **smart objects**, `BaseEvent`, **DM-NVX endpoints**, **DM / HD-MD matrix switchers**, **DM-RMC-SCALER-C** and **GLS-PART-CN** (all simulated), and local EISC (`ThreeSeriesTcpIpEthernetIntersystemCommunications`).

- **Smart objects.** `panel.SmartObjects[id]` gives a smart object with its own six sig collections and `SigChange` (`SmartObjectEventArgs.SmartObjectArgs` is the object). OpenVP doesn't read `.sgd` files: an object is made the first time the program asks for it, so CH5 contract components and Smart Graphics lists work without one. Their joins travel to the panel tagged with the object ID, as over CIP, and presses from the panel arrive on the object's `SigChange`, not the panel's.
- **AirMedia AM-3200 and AM-3100** (`Am3200`, `Am3100`) the **DM NAX** 8ZSA, 4ZSP and AUD-IO (`DmNax8Zsa`, `DmNax4Zsp`, `DmNaxAudIoCommercial`), the **CEN-ODT-C-POE** occupancy sensor (`CenOdtCPoe`) and **Crestron Connected displays** (`CrestronConnectedDisplayV2`) are simulated on the joins and events a real processor uses, observed with the CIP device probe ([docs/devices](docs/devices)). A setting is answered on its matching feedback; set anything else (HDMI sync, a presenter, a zone's signal) in the IP table. A real unit that signs on at the IP ID takes over. **Crestron Flex** rooms (`UcEngineFlexTeams`, `UcEngineFlexZoom`) have their reserved-join extenders and wait for a real unit. New devices come from a sweep: see [tools/DeviceGen](tools/DeviceGen/README.md).
- **DM-NVX endpoints** (`DmNvxE30`, `DmNvxE202g`, `DmNvxD30`, `DmNvx350`/`351`/`352`/`360`/`363`/`384`/`385`, from `Crestron.SimplSharpPro.DM`) are simulated until a real one connects. Once registered, an endpoint is listed in the IP table at its IP ID and comes online. It answers like the hardware: a transmitter reports a stream URL in `Control.ServerUrlFeedback` (`rtsp://nvx-ipid-11.openvp.invalid:554/live.sdp`), a receiver shows the stream it's given in `Control.ServerUrl`, and `VideoSource` (with `ActiveVideoSourceFeedback`), `AudioSource` (with `ActiveAudioSourceFeedback`), `DeviceMode` (the 3xx models only; encoders stay transmitters and decoders receivers), `Name`, `Start()`/`Stop()` and `AudioMute()`/`AudioUnmute()` report back; `DeviceReadyFeedback` is on. The IP table shows requests and feedback as the joins a 4-series processor uses for a DM-NVX-360, observed with the CIP device probe ([docs/devices/dm-nvx-joins.md](docs/devices/dm-nvx-joins.md)): serial 1 the stream URL, serial 2 the status text, serial 4 the multicast address, serial 101 the name, analog 1 the device mode, analog 51/52 the video source and the active one, analog 61/62 the audio source and the active one, digital 1/2 Start/Stop (methods go out as a pulse), digital 4 device ready, digital 6/7 mute/unmute. Sending a value from a test panel or the debugger at that IP ID changes the feedback, as a device would, and raises `BaseEvent` (OpenVP's own event IDs, chosen by the join: `DeviceModeChangeEventId` for a1, `VideoSourceChangeEventId` for a51, `StreamChangeEventId` for s1 and s4, `FeedbackChangeEventId` for anything else). `HdmiIn[n]` (two inputs on the 35x/36x/38x, one on an E30, none on a D30) reports `SyncDetectedFeedback` on a component join: no source is plugged in until you set `c04.d1` for HDMI 1 (in the debugger, `IPID11.out.c04.d1`), which raises `HdmiInputSyncEventId` with the input number in `Index`. HDMI 2 uses `c05.d1`, which is a guess: its component ID was never observed. **A real NVX** that signs on over CIP at the IP ID takes over: its component joins are decoded, the simulation stops answering and its "Simulated NVX" connection leaves, so the program gets the device's own feedback, and `OnlineStatusChange` when it goes offline. The endpoint's COM port (`ComPorts[1]`) is a virtual port named `IP-ID-21/COM-01` in the COM terminal and for simulators.
- **DM, HD-MD and HD-PS switchers** (all `Switch`) route on the joins and events a real processor uses, observed in the sweep ([docs/devices](docs/devices)). Set `Outputs[n].VideoOut` to an input (null clears it); it applies at once and `VideoOutFeedback` reports it. `VideoEnter`/`AudioEnter`/`USBEnter` are accepted. Setting an output's route in the IP table acts like a front-panel switch. A real switcher that signs on at the IP ID takes over.
  - **HD-MD** (`HdMd4x24kzE`, `HdMd4x44kzE`, `HdMd8x44kzE`, `HdMd8x84kzE`) and **HD-PS622** (`HdPs622`): analog n is output n's route, and a change raises `DMSystemChange` with `VideoOutFeedbackEventId` (186) and the output in `Index`, not `DMOutputChange`. A source is `SyncDetectedFeedback` on the input's port. They have no separate audio or USB routes: the processor sends nothing for them. The HD-MD8X4 wasn't swept; its map is derived from the HD-MD8X8's by a rule that gives the HD-MD4X4 exactly.
  - **DM-MD frames** (`DmMd8x8`, `DmMd16x16`, `DmMd32x32`, and their `Cpu3` and `Cpu3rps`): analog 10+n is output n's video route, 30+n audio, 50+n USB, 67+n input n's USB route, digital n input n's video (`VideoDetectedFeedback`), serial n and 20+n the names. A route raises `DMOutputChange`. Audio follows video unless `EnableAudioBreakaway` is on. There are no cards: every input and output just works, and a program that creates card objects (`Dmc4kzHd` ...) doesn't load. The joins are a DM-MD8X8-CPU3's; the 16x16 is assumed to use the same, and the 32x32 uses OpenVP's own.
- **DM transmitters and receivers** (`DmTx4kz302C`, `DmRmc4kzScalerC`, `DmRmcScalerC`) work standalone at an IP ID or on a switcher port (`new DmRmc4kzScalerC(sw.Outputs[3])`, which turns on that output's `EndpointOnlineFeedback`). Their COM, IR and relay ports come with them; the COM port is named `IP-ID-31/COM-01`, or `DM-0A-OUT-03/COM-01` on output 3 of the switcher at IP ID 0A. The DM-RMC-SCALER-C wasn't swept: it uses the 4KZ model's joins.
- **HD-WP-4K-401-C** window processor (`HdWp4k401C`): layouts, `SetVideoSource(window, source)` and overlays report back.
- **GLS-PART-CN** (`Crestron.SimplSharpPro.GeneralIO`) shows in the IP table at its Cresnet ID (unless an IP device uses that ID; it then runs without a row). It starts enabled with the partition sensed (closed). Digital join 1 closes (1) or opens (0) the partition, raising `BaseEvent` (with OpenVP's own event IDs, not the SDK's); `Enable`, `Sensitivity` (1-10), `IncreaseSensitivity()` and `DecreaseSensitivity()` report back.
- Processor and endpoint COM ports are `CrestronDevice`s, as on a processor: `Register()` answers `DeviceAlreadyRegistered` for a port that's already registered, and `DeviceRegistrationFailureReason` says why a registration failed.
- **IR ports.** `IROutputPorts[n]` registers, loads drivers from the slot's folders (`/user/box.ir`) and logs each command (`IR port 1: 'CH+' pressed for 200 ms`); nothing is sent. Crestron's binary `.ir` files aren't read, so with one every command counts as available and `AvailableIRCmds` is empty. A plain-text driver (one command per line) lists its commands, and only those are available.
- **Enum values** programs compare with match what compiled programs use: `Register()` returns `Success` = 2, and `ComPort.eComBaudRates` are flags (9600 = 256, 19200 = 1024, 115200 = 65536).
- **Plain .NET file and network calls.** Many programs skip Crestron's wrappers and call `System.IO.File.ReadAllText("/user/room.json")`, `new StreamReader(...)`, `XDocument.Load(...)`, `new TcpClient().Connect("10.0.0.5", 1710)`, `UdpClient.Send(...)`, `Socket.Connect(...)` or `HttpClient.GetStringAsync(...)` directly. As OpenVP loads a program it points each such call at a small wrapper (added to the program in memory; the files on disk are untouched) that passes the path, address or URL through OpenVP first: processor paths (`/user/...`, `\NVRAM\...`, `/html/...`) open the slot's folders as they do through `Crestron.SimplSharp.CrestronIO`, and the slot's [network redirects](#network-redirects) apply, so a program that talks to a Q-SYS core or a display over its own sockets can be pointed at a simulator. A relative path, `Directory.GetCurrentDirectory()` and `\simpl\appNN` (this slot's number) are the program's own folder, as on a processor. Listing a processor folder (`Directory.GetFiles("\user\libs\")`) returns processor paths joined the way .NET on the processor joins them, so a program that compares them with its own strings finds its files. Any other path (a host path, a network share) and any address without a redirect is passed on unchanged. Which arguments to map is read from the real .NET method's parameter names and types, so every overload of these classes is covered, and so are `System.IO` and `System.Xml` classes generally (`FileInfo`, `FileStream`, `StreamWriter`, `XmlDocument`, `ZipFile`...). The log says how many calls were pointed at OpenVP in each assembly. Without it, `/user/x` on Windows is `C:\user\x`, outside OpenVP's data folder. Set the environment variable `OPENVP_REWRITE_SYSTEM_CALLS=0` to load programs exactly as compiled.
- **.NET Framework libraries** a program ships (Newtonsoft.Json's `net45` build, for one) get `System.Security.Permissions`, which they need on .NET 8.
- **Plugins a program loads itself.** `Assembly.Load(bytes)`, `Assembly.LoadFrom(path)` and `LoadFile` (drivers a program downloads, for one) load into a small context of the program's slot, where Crestron's names and the program's own libraries resolve, and their file and network calls are pointed at OpenVP like the program's. `Assembly.Location`, `AppDomain.CurrentDomain.BaseDirectory` and `AppContext.BaseDirectory` are the program's folder.
- **Packages .NET 8 already has.** A .NET Framework program often ships `System.Memory`, `System.Text.Json`, `System.Buffers` and the like; the runtime's own copy is used whenever it is at least the version asked for, so there is one `Span<T>`, not two.
- **Self-updating programs.** `CrestronConsole.SendControlSystemCommand` runs processor console commands for the program. `PROGLOAD` (and `PROGRESET`, `STOPPROG`) for its own slot runs once the call has returned, and a `PROGLOAD` without `-F:` loads a `.cpz` the program copied into its folder (`\simpl\appNN\update.cpz`), keeping it as the slot's upload so a restart loads it again.
- **Newtonsoft contract resolvers.** `JsonSerializerSettings.ContractResolver` with `CamelCasePropertyNamesContractResolver`, `DefaultContractResolver` and its naming strategies (camel, snake and kebab case) are honoured by Crestron's JSON library.

### SIMPL Windows programs

OpenVP reads the `.smw` source, not the compiled `.lpz`, so nothing of Crestron's runtime is decompiled. The file is a list of blocks: `Sm` symbols point at `Sg` signals by handle (`I1=4` = input pin 1 is wired to signal 4), and pins are grouped digital, analog, serial (`n1I`, `n2I`, `n3I`). When a signal changes, every symbol listening to it runs and its outputs drive further signals until the logic settles. The `1` signal goes high at start, as it does on a processor.

**Logic symbols** come from one library shared with compiled programs, so a symbol behaves the same whether you load the `.smw` or the `.lpz`. [docs/symbols.md](docs/symbols.md) lists all of them with their SmC code, compiled type and how sure we are of each: *compiled* symbols were checked against real compiled programs and their source; *inferred* ones were seen compiled in real programs, with behavior worked out from how those programs wire them (mostly inside macros whose source isn't available); *documented* ones were written from the SIMPL symbol descriptions and still need a real program to confirm their pins. All 96 compiled programs in our private test set of real programs load and run (they belong to their owners, so they aren't in this repo); only three compiled types in them (107, 113, 261, 37 records in all) are still unidentified. **Load the `.smw` together with its compiled `.lpz` and `.sig`** (select all three, or put them side by side) and OpenVP runs user macros (`.umc`/`.cmc`) and SIMPL+ modules from the compiled program, which the `.smw` alone can't: their source files aren't part of it. In fact every logic symbol then runs from its compiled record, with the compiler's pin order and parameter units, and signal kinds come from the `.sig`; devices, panel children, ports and crosspoints still run from the `.smw`. Each `.smw` symbol is matched to its compiled records by its position under the Logic folder, and only used if every program-level signal those records touch is wired to that symbol, so a `.smw` edited after the compile never picks up the wrong logic (those symbols run natively, or are reported unsupported). On those programs, a `.smw` run this way ends up with the same signal values as the `.lpz` run, apart from timing (clocks, start-up pulses) and network devices. Symbols disabled in SIMPL Windows (`OpF=0`) are left out, as the compiler does. Without the `.lpz`, macros and SIMPL+ aren't run, and a few symbols read their pins in the wrong order (Multiple One Shots, Set/Reset Latch, Toggle), so prefer loading all three. In a `.smw`, parameters are converted the way the compiler does: times to 1/100 s, `\x0D`-style escapes in strings decoded. Device symbols (panels, XPanels, EISC) map their pins to joins. Only devices on the processor's Ethernet slot get an IP ID (taken from the hardware tree in the file). What hangs off a panel is mapped too: Smart Graphics objects and Contract Editor components (their joins travel with the object ID, `P1`), and reserved-join extenders such as button toolbars, app control and hard buttons, at the join bases read off those compiled programs (`src/OpenVP.Simpl/ExtenderJoins.cs`). Crosspoint routing (Equipment, Control and Connect) runs as in compiled programs, and COM and IR port symbols are logged and handed to the port bridge like compiled ports (below). Other sub-devices (DM/NVX inputs and outputs, card slots) and processor hardware (relays, I/O, system control) aren't mapped yet; any that are wired are listed once in the log and in [docs/unsupported.md](docs/unsupported.md).

**Two things the format doesn't make clear, so you may need to help:**

1. **Symbol codes.** Symbols are identified by a numeric `SmC` code, and Crestron doesn't publish the list. OpenVP matches by the symbol's library name ("AND", "Interlock"…), then by the codes it knows. To teach it codes, add `MyProgram.symbols.json` next to the program (or `data/symbols.json` for all programs): `{ "1234": "AND", "1240": "Interlock" }`. Compiled programs have the same problem with primitive types; name a type with `MyProgram.primitives.json` (or `data/primitives.json`): `{ "301": "NAND" }`. Names must match [docs/symbols.md](docs/symbols.md); unknown ones are reported in the slot log.
2. **IP IDs.** Where an IP ID can't be found in the file, set it in `MyProgram.openvp.json`, keyed by symbol handle: `{ "ipids": { "21": "03" } }`.

The fastest way to close these gaps is real programs. **Symbol survey** reads any number of them and works out the codes for you:

```bash
dotnet run --project tools/SymbolSurvey -- path/to/programs --out survey
```

It lists every symbol the programs use and whether OpenVP runs it. For each compiled `.lpz` that comes with its source (archived inside, or a `.smw` of the same name next to it) and its `.sig`, it pairs each compiled record with the source symbol that drives the same signal. That identifies the symbol's SmC code and compiled type in one go, and it flags any conflict with what OpenVP already believes. With `--out` it writes `symbols.json` and `primitives.json`, ready to drop into `data/`. The quickest test program: one of each symbol from the SIMPL Windows logic library, each output on a named signal, compiled with the source archived.

### IR and COM ports

A virtual processor has no IR emitters or serial ports, so compiled programs' IR ports and COM ports (including those of DM-NVX encoders and decoders) don't talk to hardware. They still run honestly: every IR command (a rising trigger on an IR driver symbol) and every COM transmission is written once to the slot log, e.g. `IR IPID 31 port 1: DRV.CBL.1.KEYPAD.1 (cmd 0)` or `COM IPID 11 port 1 TX (7): "PWR ON\x0D"`, and the signals involved show in the debugger trace. To feed a program a COM reply, use the [COM terminal](#com-terminal) (or force the port's receive signal in the debugger); it is logged as `RX`. IR ports on the control processor itself read `IR processor slot 6 port 1`. Programs loaded from `.smw` source behave the same; their ports are named after the parent symbol and port number (`CP4 COM/COM-01`), and an IR command is identified by its position in the driver and its name (`IR processor port 2: MUTE (cmd 1)`). `comports.json` applies to compiled programs only.

To reach a real serial device through a serial device server, add `comports.json` to the program folder (or `data/`) mapping a port to `host:port`, e.g. `{ "IP-ID-11/Slot-08/COM-01": "192.168.1.50:4999" }`. Code that can reach real ports (say, NVX endpoints) can implement `IPortBridge` and set `LpzRuntime.PortBridgeFactory`; nothing ships that speaks to NVX hardware yet.

### Device simulators

A **simulator** is a fake device that answers a program's COM port or TCP/UDP connection with canned replies, so you can test a program with no hardware. Open **Tools → Devices** in the console's top bar (or `/devices.html?slot=N`); the **Simulators** tab lists them for the selected slot.

- **Generic profiles.** **New simulator…** starts from one of four profiles: a *generic projector* (power on/off/query, input select, lamp hours: `PWR ON\r`, `PWR?\r`, `INPUT HDMI1\r`, `LAMP?\r`), a *generic display* (power, input, volume, mute), a *generic DSP* (volume and mute on the named levels `Program`, `Mic1`, `Mic2` and `Aux`: `SET Mic1 VOL 70\r`, `GET Aux MUTE\r`) and a *generic video switcher* (4x4: `ROUTE 2 3\r`, `ROUTE? 3\r`, `STATUS\r`). They are made-up, plain-text protocols of the command-space-value-carriage-return kind that small AV devices commonly use. **They are not any manufacturer's protocol**; copy one and edit its rules to match your device's documentation.
- **Attaching.** A simulator attaches to a **COM port** of the program (the same names as `comports.json`: `IP-ID-11/Slot-08/COM-01`, or just `COM-01` for a SIMPL# program's processor port; the box offers the ports the running program has opened), or it **listens on a local TCP or UDP port** (127.0.0.1 only; 0 picks a free one) that the program connects to. To make a program that connects to a real device's address (say `192.168.1.50:23`) talk to a simulator without changing the program, add a [network redirect](#network-redirects).
- **State, live.** A simulator keeps its state (power, input, level, ...) and the **Simulators** tab shows it, updating as the program talks to it. Click a value to change it; **Reset state** puts the starting values back. State is kept while OpenVP runs and the starting values are saved with the simulator.
- **Rules.** **Edit rules…** is a rule editor: *when received* matches `PWR ON\r` (literal, or a regular expression, optionally ignoring case), *reply* `PWR=1\r` *after* 50 ms, and *set state* `power=1`. Matching is against what has arrived so far, so a command split across packets or two commands in one packet both work; the matched text is used up. Of several rules matching, the one whose match starts first wins, then the first in the list. Escapes in rules and replies are `\r \n \t \0 \\` and `\xNN`. In a reply, **`{1}`** is a regular expression capture group, **`{name}`** is a state value (and `{vol:D3}` formats a number: `D3` zero-pads, `X2` is hex); in a *set state* value, `{vol}+5` is worked out (`+`, `-`, `*` on whole numbers), and names can use captures too (`{1}.vol` sets `Mic1.vol` when group 1 is `Mic1`). **Try** on a simulator sends a message to a copy of it with its current state and shows what would be sent and after how long, without touching the real state or the program.
- **On its own.** A simulator can send **timed messages** (every N ms while it runs, to everyone connected) and **connect messages** (when a TCP/UDP client talks to it for the first time, or when the program opens the COM port).
- **Faults.** To test that a program retries, times out and shows "offline", a simulator can be made to misbehave (MCP `inject_fault`): `offline` (no replies, what it is sent is ignored; a TCP simulator also drops new connections), `delay` (extra ms on every reply, with optional random jitter), `drop` (a percentage of replies, with a seed to drop the same ones each run), `garbage` (replace, corrupt or truncate replies), `disconnect` (close the TCP/UDP clients now, once; a SIMPL# `TCPClient` sees `BROKEN_REMOTELY`) and `refuse_connections` (a TCP simulator stops listening and listens again on the same port when cleared). An EISC's links can be taken `down` too: its links to other slots and any [remote EISC](#remote-eisc) link on it go offline and carry no joins, and both sides resync when it comes back. A fault can clear itself after a set time; `clear_faults` removes them, and **Reset state** clears a simulator's faults. Faults are not saved. The Simulators tab shows active faults as red badges, and `GET /api/slots/{n}/simulators` lists them in `faults`.
- **Learned from a real device.** **Learn from traffic…** proposes a simulator from what a real device answered (live traffic, a flight recorder capture or a pasted log), says what each rule rests on and scores the rules on traffic that was held back. You review it before it is switched on. See [docs/learned-simulators.md](docs/learned-simulators.md).
- **Saved per slot.** Simulators, network redirects and the [IP ID remap](#ip-id-remap) are saved in the slot's folder (`data/program01/devices/`: `simulators.json`, `redirects.json`, `ipremap.json`) and included in the slot's snapshots, so rolling back restores them with the program. They are kept when a program is unloaded. At most 20 simulators per slot. The engine is `SimEngine` in `OpenVP.Core`, with unit tests.

### COM terminal

The **COM terminal** tab shows, for any COM port the program has opened in the selected slot, what the **program sent (TX)** and what it **received (RX)**, live, with a timestamp and where RX came from (a simulator, this terminal, or a serial device server). Switch between **ASCII** (control characters as `\x0D`-style escapes, `\r`, `\n`) and **hex**; **Follow** keeps the newest line in view; **Clear** empties it; **Save session…** writes what is shown to a text file. Under it, type text and **Send as RX**: the program receives it on that port as if the device had sent it (escapes `\r \n \x0D` work, and the `+ \r` and `+ \n` boxes add a terminator). That replaces forcing the receive signal by hand in the debugger. It lists every COM port the program uses once it runs (compiled `.lpz`, `.smw` and SIMPL# `ComPort`); the last 2,000 lines of each port are kept in memory. IR ports aren't listed (they carry commands, not text and are in the slot log).

A SIMPL# program gets virtual COM ports `ControlSystem.ComPorts[1]`…`[8]` (`NumberOfComPorts` is 8): `Register()`, `SetComPortSpec(...)` (the spec or the 8-argument form; the settings are logged, e.g. `9600 8N1 RS-232`, and the text is sent as is), `Send(string)` and the `SerialDataReceived` event, which delivers text on the slot's thread. A DM-NVX endpoint's COM port works the same way once the endpoint is registered.

### SIMPL# network and web APIs

What a SIMPL# program can use of the networking APIs, written for OpenVP from the public API and tested on loopback (no Crestron code):

| API | What works | Not yet, or different |
|---|---|---|
| `TCPServer`, `SecureTCPServer` | Several clients with 1-based indexes, `WaitForConnection` (blocking, with a callback, `...Always`), `ReceiveData` and `SendData` per client (sync and async), the maximum number of clients (`SOCKET_MAX_CONNECTIONS_REACHED` while full, extra connections closed), the constructor's address limiting who may connect, `SocketStatusChange` for connects, local disconnects and clients that leave (also when the program isn't reading), `Stop`, `DisconnectAll`. The secure server uses a self-signed certificate made at start-up. | Setting your own server certificate or private key; client certificates. Link-loss events. |
| `TCPClient`, `SecureTCPClient` | Sync and async connect, send, receive, status events (`WAITING`, `CONNECTED`, `CONNECT_FAILED`, `DNS_FAILED`, `BROKEN_LOCALLY`, `BROKEN_REMOTELY`), connect timeout, local port. `SecureTCPClient` accepts any server certificate (a device's is usually self-signed). | Redirects don't apply to `SecureTCPClient` (a simulator doesn't speak TLS). |
| `UDPServer` | `EnableUDPServer` (address and port, or address with local and remote port), `SendData` to the remote or to an address, `ReceiveData` and `ReceiveDataAsync`, sender address and port, `ServerStatus`. | |
| `Net.Http.HttpClient`, `Net.Https.HttpsClient` | `Dispatch` and `DispatchAsync` (`PROCESS_BUSY` while one runs, callbacks on the slot thread), request and response headers, string, byte and stream bodies, every method, `Timeout` for the whole answer, `Abort`, `KeepAlive` (connection reuse), `AllowAutoRedirect`, Basic authentication up front and Digest/NTLM on challenge, chunked answers, the response charset, `HostName`/`Port` for relative URLs. `PeerVerification` and `HostVerification` check an HTTPS certificate's chain and name (both off until set, so a device's self-signed certificate works). A network [redirect](#network-redirects) applies to plain HTTP requests. | Client certificates (`SetClientCertificate`), proxies, cookies, request streaming (the body is held in memory). |
| `WebScripting.HttpCwsServer` (CWS) | Routes with `{param}`, `{*rest}` and `{opt?}`, `RouteData.Values`, a server-wide handler or `ReceivedRequestEvent`, request path, method, query string, headers, body and client address, response status, description, content type, headers, `Write`, `OutputStream`, `Redirect`. See below. | Authentication is the console's, not `HttpCwsServer`'s own; web sockets. |
| `Ssh.SshClient` | Password, keyboard-interactive and public-key login (RSA and ECDSA keys from PEM or unencrypted OpenSSH files, passphrase on PKCS#8), `RunCommand`/`CreateCommand` with `Result`, `Error` and `ExitStatus`, `CreateShellStream` with `Expect`, `ReadLine`, `Write`, `Closed`, several channels on one connection, `KeepAliveInterval`, host key reporting (`HostKeyReceived`). | `SftpClient`, `ScpClient`, port forwarding, Ed25519 keys and passphrase-protected OpenSSH keys, key re-exchange, server host-key checking against a known-hosts list (your handler decides). |

**Web scripting (CWS) over the console.** A program's `HttpCwsServer("api")` is served by OpenVP's own web server at `/cws/{slot}/api/...` (a processor serves it at `/cws/api/...`; OpenVP runs ten programs, so the slot comes first; `Request.Path` still reads `/cws/api/...` as on a processor). It is protected by the console's [permissions](#users-and-roles): calling it needs the **Signal** permission on that slot (so a Viewer can't, an Operator or Technician can, and a user limited to other slots can't), an API token of scope Operator or above, or the access key. Pages on other sites can't call it from a browser. For a program whose web API is meant to be open (a room's own control page, a simple integration), tick **Web API (CWS) is public** in the slot's settings (or `PUT /api/slots/{n}/settings` with `{"cwsPublic": true}`, which needs LoadProgram): then anyone who can reach the console can call that slot's CWS server **with no sign-in**, from any site. Turn it on only on a network you trust, and not for a program that does more than you would let a stranger on that network do. With no users set up, everything works as before: this computer needs no key, other machines need the access key, unless the slot is public. CWS is never served on the internet tunnel port, which serves only shared panels (`/s/{token}`). The old separate listener on port 8082 (`OPENVP_CWS_PORT`) is gone.

### Sockets

The **Sockets** tab lists every socket the selected slot's program opens, client and server: SIMPL# `TCPClient`, `TCPServer` (the listener and each connection), `UDPServer`, `SecureTCPClient`, `SecureTCPServer`, and SIMPL+ TCP client, TCP server and UDP sockets. For each: kind, local and remote endpoint (and where a redirect sent it), state (connected, listening, closed, closed by remote, connect failed), bytes in and out, and when it was opened and closed. The last 200 closed sockets are kept. Click a row to see its traffic like the COM terminal (ASCII or hex, timestamps, save). It costs next to nothing when nobody looks: bytes are always counted, but the text is kept in full only while a Sockets view has polled in the last 30 seconds; otherwise only the last 30 short pieces are held per socket.

### Network redirects

A **redirect** says: when the program connects to *this address*, connect to *that one* instead. Add one in the **Redirects** tab: *Program connects to* is `host:port` (or just `host` for any port; `*` matches any host), *Send it to* is a simulator (`sim:ID`, whose local port is looked up when the program connects) or another `host:port`, and it can be limited to TCP or UDP and switched off without deleting it. The most specific entry wins (a port beats any port, a named host beats `*`). The redirect is applied where the program's socket is opened, in the SIMPL# `TCPClient` (and `UDPServer` sends), in a SIMPL# program's own .NET `TcpClient`, `UdpClient`, `Socket` and `HttpClient` calls (see [plain .NET calls](#simpl-programs)), and in SIMPL+ TCP client and UDP sockets, so it works for any program with no change; the log says `Network redirect: 192.168.1.50:23 goes to 127.0.0.1:44765`, and the Sockets tab shows both addresses. `SecureTCPClient` isn't redirected (a simulator doesn't speak TLS). The map is per slot, in `redirects.json`.

### Panels

- **Browser / CH5:** `ws://host:8080/ws/panel?ipid=03&slot=1`, JSON `{"t":"b","j":1,"v":true}` (`b` digital, `n` analog, `s` serial). `wwwroot/openvp-crcomlib.js` gives a page `CrComLib.publishEvent` / `subscribeState` for numeric join names, so simple CH5 projects can point at OpenVP. `panel.html` is a ready-made test panel.
- **Real panels over CIP (experimental):** listener on TCP 41794. CIP isn't publicly documented; the framing follows community write-ups and is unit tested against itself, **not yet against real hardware**. The shipped `appsettings.json` sets `OpenVP:CipLogPackets=true`, which logs every packet; compare with a Wireshark capture of a panel talking to a real processor. All encodings live in `Cip` in `CipServer.cs`. **Smart Graphics** (subpage reference lists, button lists, tab lists) are carried over CIP too, in both directions: item presses, analog and serial values from the panel, and visibility, enable, feedback and text back to it, including in the full update a panel asks for when it connects. Smart objects are identified by a 4-byte object ID inside the normal data packets. This is also experimental and untested on hardware: with packet logging on, any data sub-type OpenVP doesn't understand is logged once with its bytes.
- **Crestron Virtual Panel and the HTML5 Web XPanel (experimental):** these CH5 clients don't use port 41794. They open a secure WebSocket to the processor on TCP **49200** and speak the same CIP inside it, one packet per message, and may first ask for a token over HTTPS on port **443** (`/cws/websocket/getWebSocketToken`). OpenVP listens on both: in Crestron Virtual Panel type the OpenVP computer's address as the host and the program's IP ID, leave the token empty, and for a slot other than the lowest one with that IP ID use the slot's [Room ID](#room-id) where the client has that field. The listener presents the console's HTTPS certificate if there is one, otherwise a self-signed one it makes itself (`data/security/certs/webxpanel.pfx`), as a processor with `ssl self` does; a connection that doesn't start with TLS is served as plain `ws://` on the same port. OpenVP hands a token to anyone who asks and never checks it, so like CIP on 41794 **anyone who can reach port 49200 can drive a panel**: keep it on a trusted network. Settings: `OpenVP:WebXPanelEnabled` (default `true`), `OpenVP:WebXPanelPort` (`49200`) and `OpenVP:WebXPanelTokenPort` (`443`, `0` for none; it is skipped when the console itself uses that port, and a port that can't be opened, such as 443 without the right to listen below 1024 on Linux, is only reported at start-up). The layout follows a public community client ([siegeld/pycrestron](https://github.com/siegeld/pycrestron)) and is tested against OpenVP's own WebSocket client. It is confirmed working with **Crestron Virtual Panel** 1.0001.0089 running a CH5 project (connects, shows its pages and sends presses); the HTML5 Web XPanel in a browser hasn't been tried. Virtual Panel opens `wss://host:49200/` (after asking for a token on 443 when one isn't typed in) and accepts the self-signed certificate. Guessing what it wants from its log got as far as the sign-on and no further, so, at the project owner's decision, the rest was read from Crestron's own WebXPanel library (`@crestron/ch5-webxpanel` 2.8.0, the version inside the project being run), for what it expects on the wire only; no code was copied. That is an exception to how the rest of OpenVP was written: this one exchange is not clean-room. What it needs: its sign-on (`0x26`) answered with `0x27`, never the `0x02` an XPanel wants; in that answer a result of `00`, the supported-features byte, and the "licensing supported" flag, without which it stays connected and never asks for a join; no `0x0C` unless it was told to authenticate; and after the joins it asked for, an end-of-update query (`03 1C`), before which it holds back every press. `GET /api/cip/trace` (open `http://localhost:8080/api/cip/trace` on the OpenVP computer; Admins only) returns the last panel connections and CIP packets as plain text, apart from the slot logs and with packet logging on or off: every event and the first 400 packets of each connection. That, with the app's own log, is what to report. To see what happens: slot 1's log shows every request and WebSocket a client opens on these ports (`[Panel] WebXPanel: …`), a failed TLS handshake, and with packet logging on every packet, which is what to report if it doesn't come online.

A panel can connect before its program loads. It binds to the IP ID and comes online when the program registers it.

#### Emulate: run a panel project without a panel

**Panels → Emulate** in the console's top bar (or `emulate.html`; **emulate…** in an IP ID's details) opens an uploaded project in your browser as if it were a touch panel. Choose the project, the slot to run it against and the IP ID to run it as (it need not be the one it was uploaded for), pick a screen size (phone, tablet, 1024 × 600, 1280 × 800, 1920 × 1080 or fit), and click **Open**. The page under it shows whether that IP ID has a client connected. **Upload project…** keeps a `.ch5z` (CH5) or a `.vtz`, `.c3p`, `.xml` or `.json` (smart graphics, below) for the slot and IP ID typed (needs the Programmer role); **Remove** deletes it. CH5 projects are served from `/emulate/{projectSlot}/{projectIpId}/as/{slot}/{ipId}/` with the target set in the page and the shim added; the panel's WebSocket is the normal `/ws/panel`, so everything counts as a panel client in the IP table.

#### Smart graphics in the browser (`.vtz`, `.c3p`)

Crestron's two project formats aren't public. OpenVP reads an archive by looking for pages, subpages and objects with names, positions, sizes and join numbers in its XML or JSON files, and draws buttons (press, feedback, text), text and text entry, sliders, gauges, lists, images and boxes, with pages and subpages as tabs. Everything it can't draw is listed on the emulator page and in the panel (a binary `.vtp` inside a `.vtz` can't be decoded at all; video, web views, SVG and the like are skipped), and a placeholder marks the spot of each skipped object. Page-flip joins of pages, visibility joins of subpages and visibility and enable joins of objects are read when the export names them recognisably (`PageFlipJoin`, `SubpageJoin`, `VisibilityJoin`, `EnableJoin` and the like): the browser panel switches page when the program drives a page join high, draws a subpage over the page while its join is high, and hides or greys out objects. A button's own page-flip action (one a panel does without the program) isn't read, so only the program's joins change pages. Only the parsed model and the images that are used are kept (`data/panels/slotNN/ipidXX.sg/`), never the archive. OpenVP's own `.openvp-sg.json` format is also read. No Crestron project files were available while this was written, so it is tested against hand-made XML and JSON, **not against real `.vtz` or `.c3p` files**.

#### Generated panel

**Generated panel ↗** (`autopanel.html?slot=2`) draws a panel from the selected slot's signals: digital signals become buttons with feedback (held while pressed), analog ones sliders with a read-out, serial ones a text box with the current text. Labels come from the signal names (the `.sig` names for SIMPL Windows programs), and controls are grouped by device (the IP ID for SIMPL# panels, the device a SIMPL Windows signal is wired to) and then by a shared name prefix (`Lobby_Light_On` goes under *Lobby*). The search box (press `/`) filters by label, name or group. Controls drive signals the way the debugger does, by name, and update live from the program. A SIMPL# program doesn't list its joins, so only the ones it has touched appear; **+ join** (in edit mode, on an IP ID group) adds more.

**Saved layouts.** **Edit layout** lets you drag controls on a 12-column grid, drag the corner to resize, ✎ to relabel, ✕ to hide (and *show hidden* to bring them back), and rename or hide whole groups. **Save** / **Save as…** keeps the layout on the server per slot (`data/layouts/slotNN/NAME.json`, up to 100 per slot; saving needs the Programmer role, loading only View); the layout remembers which program it was made for and says so when the slot runs another. **Export** downloads it as JSON; **Import…** loads a JSON file (applied on screen until you save). `?layout=NAME` opens a layout directly. Layouts follow control ids, so controls that no longer exist are ignored. Editing is off at phone width.

#### Kiosk mode

Add `kiosk=1` to a panel page (`panel.html`, `autopanel.html`, an emulated panel, a shared link or a CH5 project that loads `openvp-crcomlib.js`) and it fills the screen with no menus: the page's chrome is hidden, full screen is requested on the first tap, the screen is kept awake with the Wake Lock API where the browser has it (it needs `https` or `localhost`), text selection and the context menu are off, and a panel that was offline for over a minute reloads when it is back. The WebSocket reconnects by itself (1 to 10 seconds, with jitter, and straight away when the tab becomes visible or the network returns). The setting is remembered in the browser, so a reload stays in kiosk mode. **Exit:** tap the top-left corner five times within three seconds; add `kioskpin=1234` to the address to ask for that PIN first (it is in the address, so it stops accidents, not people). `kiosk=0` leaves it. In the desktop app, `OpenVP.exe --kiosk` opens the generated panel full screen with no frame, menu or tray, and `--kiosk=panel.html?ipid=03&slot=1` opens that page instead (only pages of the local server); the exit gesture gives the window back. The desktop option has not been run on a real display.

#### Latency

Every browser panel shows a small round-trip indicator (`panel.html`; add `latency=1` to any page that loads the shim, including CH5 projects). The server pings each browser panel every 5 seconds and measures the round trip itself (`latencySource` is `server ping`; a page too old to answer falls back to the time it measures itself, `client ping`). For CIP panels the round trip of the connect handshake (WhoAreYou out, connect request back) is recorded. Setting `OpenVP:CipHeartbeatProbe=true` also has the server send its own CIP heartbeat request every 10 seconds and time the answer; it is off by default because it is **untested against real panels**. The last 30 measurements, with min, average and max, show in the rack view and in each client's row of the IP table (`latencyMs`, `latencySource`).

#### Rack view

**Rack ↗** (`rack.html`) draws the processor as a rack: a unit per slot (colour, program, state), the devices in its IP table as tiles (online or offline, the clients connected, the worst round trip), dashed tiles for EISCs, and a list of the EISC links between slots. Click a tile for its clients (transport, address, join counts, latency with a trend line). It refreshes every 2 seconds from `GET /api/rack`.

### Sharing a panel

To let someone else use a panel, click **Share…** on an IP ID in the IP table. OpenVP makes a link for that slot and IP ID. Send it, and the person opens it in their browser (a phone works well; the box also shows a QR code) and controls the program straight away. For someone outside your network, turn on [Internet access](#internet-access-tunnel) first.

- **What the link opens.** `/s/{token}` opens the panel for that slot and IP ID, and nothing else. The slot and IP ID are stored with the link, never taken from the address, so changing the address can't reach another one. The person can press joins on that IP ID and see its feedback. They can't open the console, the API, the debugger or trace streams, the files, other slots or other IP IDs. Their browser talks to OpenVP over a WebSocket at `/s/{token}/ws`, which does the same job as `/ws/panel` but only for that link.
- **The link.** The token is 192 random bits. A link has a label (only you see it), an optional **PIN** (4 to 8 digits), and an expiry of 1 hour, 1 day, 1 week or never. The console shows when it was created and last used and how many people have it open now. Links are kept in `data/shares.json` (readable only by its owner on Linux and macOS, like `apikey.txt`).
- **PIN.** Only a salted hash is stored (PBKDF2-SHA256), so a PIN can't be shown again; make a new link to change it. After a correct PIN the browser keeps a cookie for that link only (HttpOnly, SameSite=Strict, limited to `/s/{token}`). Wrong tries are limited: 5 wrong PINs from one address lock that address out of that link for 5 minutes, and 20 wrong PINs from all addresses together lock the link for 5 minutes.
- **Revoke and expiry.** **Revoke** (in **Shared panels**) deletes the link. Anyone connected is disconnected within a few seconds and their page shows "This link has expired or was revoked". The same happens when a link expires.
- **Which address goes in the link.** The address the console was opened with. If that is `localhost`, which means nothing to anyone else, the box offers this computer's network addresses instead. A link on a network address only works for people on that network. With [Internet access](#internet-access-tunnel) on, links use the tunnel's public address instead.
- **Test panel or CH5.** With no CH5 project for the IP ID, the link opens OpenVP's own test panel with the slot and IP ID fixed (no pickers). With a CH5 project, it opens that.

**CH5 (HTML5) panels.** Upload a CH5 project archive (`.ch5z`, which is a zip) for an IP ID with **Upload .ch5z…** in the IP table's details (or in the Share box), or `POST /api/slots/{n}/panels/{ipid}/ch5`. It is unpacked to `data/panels/slotNN/ipidXX/` and served to link holders under `/s/{token}/app/`. The archive must contain an `index.html` (at the top, or inside one folder). A `.ch5z` made by Crestron's archiver, which holds the project as a `NAME.ch5` zip beside a manifest, is unwrapped (any zip inside is tried, whatever its name), and a refusal lists the files the archive holds. Paths that would escape the folder (`../`, absolute paths, drive letters) are refused, an archive over 100 MB, 300 MB unpacked or 10,000 files is refused, and nothing is installed if any entry is bad. OpenVP ships no Crestron files.

What works with CH5, and what doesn't:

- OpenVP adds its `openvp-crcomlib.js` to every HTML page of the project, before the project's own scripts, and sets it up for that link. Pages that call the global `CrComLib.publishEvent(type, join, value)` and `CrComLib.subscribeState(type, join, callback)` with numeric join names (`"1"`, `"27"`, types `b`, `n`, `s`) work: presses reach the program, feedback comes back.
- Projects normally bundle Crestron's own CrComLib. OpenVP pins `window.CrComLib` to its own version, so when the bundle loads and assigns `window.CrComLib` the assignment is ignored and the page keeps talking to OpenVP. A script that declares it with `let` or `const` at the top level would still fail.
- **Components and contract names (basic).** If a page uses `ch5-button`, `ch5-toggle`, `ch5-slider`, `ch5-label` / `ch5-text`, `ch5-textinput`, `ch5-select`, `ch5-list` or `ch5-image` and nothing has defined them, OpenVP defines small versions that read the usual attributes (`sendeventonclick`, `receivestateselected`, `receivestatelabel`, `receivestatevalue`, `receivestatesize`, `receivestateurl`, and so on). Signal names can be join numbers, typed joins (`d12`, `a3`, `s7`), smart-object joins (`so4.d1`) or **contract names**: put an `openvp-contract.json` next to `index.html` (see the header of `openvp-crcomlib.js` for the format) or a Contract Editor export named `contract.cse2j` (read as far as its layout is known: joins numbered from 1 per type and direction in file order, which you should check), and `Room1.Light.Press`, `Rooms[2].Volume.Set` and the like map to joins. A name with no mapping is ignored with one console warning. The full list of what is and isn't covered is in [docs/unsupported.md](docs/unsupported.md). The mapping logic has unit tests (`tests/js/crcomlib.test.js`); none of it has been tried against Crestron CH5 Studio output.
- **Projects with Crestron's own WebXPanel library** (most projects made for a browser or for Crestron Virtual Panel; OpenVP looks for `getWebSocketToken` in the project's scripts). The library connects to the processor by itself: it asks `https://HOST/cws/websocket/getWebSocketToken` for a token and opens `wss://HOST:49200` from a worker, with the IP ID written in the project. In a browser both fail on OpenVP's self-signed certificate. For these projects OpenVP leaves the project's CrComLib and components alone and puts a small script in front of the page's own: the token is answered in the page, and the library's WebSocket is opened to OpenVP's own address instead (`/ws/panel?…&cip=1`, or `/s/{token}/ws?cip=1` on a shared link), where the same CIP is spoken. The slot and IP ID are the ones the page was opened for (the link's, or the emulator's *run as*); the IP ID and Room ID in the project are ignored. Kiosk mode and the latency indicator, which come with OpenVP's own CrComLib, are not there for these projects. The server side is tested with OpenVP's own client; the script in the page has **not been run against a real project in a browser yet**.
- **Not covered:** the rest of the CH5 library (subpage reference lists, modal dialogs, video, keypads, themes), a bundle's own components when they talk to their own copy of CrComLib instead of `window.CrComLib`, and the library's own connection code.
- Classic VT Pro-e XPanels are not CH5. They connect over CIP.
- To run a CH5 project in **Crestron Virtual Panel** or as an HTML5 Web XPanel instead of uploading it here, point it at OpenVP: see *Crestron Virtual Panel and the HTML5 Web XPanel* under [Panels](#panels).

### Internet access (tunnel)

To let someone outside your network open a shared panel, turn on **Internet access** at the top of the console. OpenVP runs [`cloudflared`](https://github.com/cloudflare/cloudflared) as a Cloudflare "quick tunnel" (`cloudflared tunnel --url http://127.0.0.1:8085 --no-autoupdate`), which is free and needs no account. The console shows the public `https://….trycloudflare.com` address, the status (starting, on, error, off) and a **Stop** button. While it is on, share links use that address (so the QR code works from anywhere). Turning it off kills `cloudflared`, and all outside access stops. It is off at every start unless you set `OpenVP:TunnelAutoStart=true`. A quick tunnel's address changes every time it starts, so a link you copied earlier points at the old address (the link itself is still valid): copy it again from **Shared panels**.

**The tunnel only exposes shared panels.** It does not point at the console's port.

- OpenVP opens a second listener on `127.0.0.1:8085` (`OpenVP:TunnelPort`) and `cloudflared` is pointed only at that. Nothing on the console's port (8080) is reachable through the tunnel.
- Every request that arrives on the tunnel port is treated as remote, whatever its address or `Host` header. (`cloudflared` connects from 127.0.0.1, which would otherwise look local.) None of them gets the "local machine needs no key" exception.
- The tunnel port serves only `/s/{token}…`: the share page, its WebSocket, its CH5 files and the one script they need, all under the link's own address. Everything else (the console, `/api/*`, `/ws/trace`, `/ws/metrics`, `/ws/panel`, the debugger, help and metrics pages) is a plain 404, even with the right access key.
- `/s/{token}…` needs the link's token (and the PIN, if the link has one). A request to the console's own port that carries `Cf-Connecting-IP`, `Cf-Ray` or `CF-Visitor`, as well as `X-Forwarded-For`, `Forwarded` or `X-Real-IP`, is never treated as local either.
- If the tunnel port is the same as the console's port, or is already in use, Internet access is switched off (the console says why) rather than risk it.

**Where `cloudflared` comes from.** OpenVP uses `OpenVP:CloudflaredPath` if that is set, else `cloudflared` on the PATH, else the copy it downloaded earlier into `data/tools`. If there is none, the first time you turn Internet access on, the console asks. Only if you click **Download cloudflared and start** does OpenVP download Cloudflare's official build for your system from `https://github.com/cloudflare/cloudflared/releases/latest/download/…` (over HTTPS) into `data/tools`. On macOS Cloudflare publishes a `.tgz`, which OpenVP unpacks. There is no signature check beyond HTTPS from GitHub, so install `cloudflared` yourself and set `OpenVP:CloudflaredPath` if you want to control that.

**Limits.**

- Classic VT Pro-e XPanels and the Crestron apps connect over CIP (TCP 41794), which cannot go through this tunnel. They need port 41794 reachable directly (same network, VPN or a port forward). CIP support is experimental and untested with real XPanels. The tunnel is for browser panels and CH5 projects.
- Quick tunnels have no uptime guarantee and are subject to Cloudflare's terms. For something permanent, run your own named tunnel or reverse proxy in front of the tunnel port.
- On Windows and in the desktop app, `cloudflared` is stopped when OpenVP stops. If the OpenVP process is killed outright on Linux or macOS (`kill -9`), `cloudflared` can be left running; it is harmless (it can only reach the tunnel port) but stop it yourself.

### Room ID

Each slot has a **Room ID**, like the Virtual Control Room ID of a VC-4 program. It defaults to `SLOT01`, `SLOT02`, and so on; change it with `PUT /api/slots/{n}/room` (1-64 letters, digits, `_`, `-` or `.`; unique across slots, not case-sensitive). It is saved in `slot.json` in the slot's folder and is what a program reads from `InitialParametersClass.RoomId` and `RoomName`. Browser panels can connect with `/ws/panel?ipid=03&room=ROOM2` and are routed to the slot with that Room ID (an unknown Room ID gets a 404). Panels connecting over CIP (touch panels, XPanels, the Crestron apps) work the same way: put the slot's Room ID in the panel's **Room ID** field and it binds to that slot, so two slots running the same program can both have a panel at IP ID 03. An unknown Room ID is refused, and the slot 1 log says which Room ID was asked for and which ones exist. A panel with no Room ID routes by IP ID alone and binds to the lowest slot that has it; the log warns when two slots register the same IP ID. The Room ID sign-on was worked out from what a Crestron XPanel sends, and is confirmed with an XPanel only; it hasn't been tried with a touch panel or compared with a real VC-4. A panel that uses a handshake OpenVP doesn't know isn't connected, and the slot 1 log shows the packet it sent (`sent packet type .. before signing on`).

### Console features

- **Drop anywhere.** Drop a `.cpz`, `.dll`, `.lpz` or `.smw` (with its `.sig` and sidecars) anywhere on the console; a box names the slot, shows whether the program will run, and loads it into the selected slot when you click **Load & start**. In the desktop app it loads from disk like **Load & start**. Dropping on the Files list still uploads files there.
- **Will it run?** When you choose or drop a file, OpenVP reads it without loading it: *Will run* (green), *Will partly run, N things aren't supported yet* (amber, with the list) or *Won't run* (red, with the reason: not a program, damaged, a `.dll` with no `CrestronControlSystem`…). It loads the file into a throwaway one-slot processor that is never started, so nothing runs and your slots are untouched, and it uses the same compatibility code as the **Compatibility** button. Advice only: loading is never blocked. `POST /api/check`.
- **Program summary.** One plain sentence under the program name, in the readiness check and in the Status board tile's tooltip: *SIMPL Windows · 3 touch panels (IP IDs 03, 04, 05), 2 EISCs, 4 COM ports, 1 IR port, 12 SIMPL+ modules, 2 user macros, 1,284 signals.* It counts what the runtime already knows: devices by IP ID (touch panels, EISCs, others), COM and IR ports, SIMPL+ modules, user macros (from a compiled `.lpz`) and signals. A SIMPL# program makes its devices when it starts, so before that the summary names the device types it uses. `GET /api/slots/{n}/summary`.
- **Try the demo.** Loads the SIMPL# sample into slot 1 and the SIMPL Windows sample into slot 2, linked over EISC, starts them, opens slot 1's test panel and says what to press (digital 10) and what you will see. It asks first if slots 1 or 2 already have programs (their programs are snapshotted before they are replaced).
- **Help on any control.** Hover a button or box and click the small **?** that appears, or hold `Shift` and click it, press `F1` on it, or long-press it on a touch screen: the help window opens at that control's section (`help.html#anchor`; controls are tied to anchors with `data-help`). The search box (`Ctrl+K`) also finds help topics.
- **Activity.** A processor-wide feed of who did what and when, newest first: loads, unloads, start, stop and restart, roll backs and snapshots, recordings, share links made, opened and revoked, CH5 uploads, Internet access on and off, settings changes, crash-policy actions, auto-reloads and start-up restores. *Who* is **this computer**, an address, **share link …** or **auto**; a user name will be added when OpenVP has accounts. The last 5,000 entries are kept in `activity.jsonl` in the data folder (JSON lines). The console shows it in **Activity** (filter by slot) and the Metrics page shows the latest. `GET /api/activity?slot=&limit=`.
- **Recent.** The last 10 programs loaded (`data/recent/`). A path load is remembered by its path; an upload by name, with its files kept (up to 100 MB each, 400 MB in all). **Recent ▾** loads one into the selected slot.
- **Search and shortcuts.** `Ctrl+K` / `Cmd+K` opens a fuzzy search over every action, and signal names from every loaded slot. Keys (never while typing in a box): `1`–`9`, `0` select a slot, `S` start, `X` stop, `R` restart, `U` unload, `D` debugger, `P` paths, `M` metrics, `N` snapshot, `L` log filter, `F` find a signal in all slots, `T` theme, `?` lists them. The debugger lists its F-keys and star, note, why and watches keys with `?`. See [Log](#log).
- **Settings save themselves.** Slot settings save as you change them (a "Saved" mark shows). Only the Room ID is edited in a dialog.
- **Theme.** Pick one from the theme menu on every page (iOS, Android, Rack, Control room, Scope, the original light and dark, and two fun ones, **Princess** and **Anime**), remembered per browser. The debugger waveform and the Paths map stay dark.
- **Slot name and colour.** Saved in the slot's `slot.json`; shown on the board, the slot table, page titles and the debugger and metrics headers.
- **Bulk actions.** Tick slots on the board or table, then Start, Stop, Restart or Unload them together (`POST /api/slots/bulk`). Stop, Restart and Unload ask once.
- **Phone.** Sections collapse, a slot picker stays at the top, touch targets are bigger and tables become cards; no sideways scroll at 390 px.
- **Undo.** Unload, deleting a file, folder, snapshot or recording, saving an edit in the [file editor](#file-editor), changing a Room ID and revoking a share show an Undo message for 10 seconds. Unload takes a snapshot first. A saved file edit also shows Undo. Deleted files, snapshots and recordings, and the earlier content of an edited file, wait in `data/trash` for 24 hours. A revoked link comes back (same token, PIN and expiry) if undone within 10 minutes; that is kept in memory only.

### Autostart and crash policy

Each slot remembers its program in `slot.json` (`program`: the uploaded copy, or the path of a file loaded from disk, plus whether it was running and whether auto-reload was on). When OpenVP starts it restores the slots in **start order** (lowest first, ties by slot number; default is the slot number), each after its **delay** in seconds, in the background. Slots with **autostart** off stay empty; `OpenVP:Autoload` entries always load and win over the remembered program. What was restored is in the slot log; a program that can't be restored puts only that slot in Error. Unload forgets the program; stopping OpenVP does not.

The **crash policy** is per slot: stay stopped (default), restart, or restart up to N times in M minutes and then stay stopped. A crash is a running program that faults: an unhandled exception in an event handler (only if "Unhandled exception = crash" is on; otherwise it is only logged), or one event running for longer than "Stuck after" seconds (0 = never). A program that fails to load or start is not a crash, so a broken program is never restarted in a loop, and plain restart stops after 10 restarts in a minute. Each action is logged and shown on the slot's board tile. Restarting a stuck slot waits for its stuck thread, up to about 35 s.

**Last known good.** With *restart up to N times* you can also tick **Then go back to the known-good version**: when the restarts are used up, the slot loads, once, the version that last passed a [room check](docs/room-checks.md) or that you marked, and says so until someone acknowledges it. Off by default. See [docs/last-known-good.md](docs/last-known-good.md).

### Status board

The row of tiles at the top of the console shows every slot at a glance: program, state, panels online, events per second, and a red **problem** badge (hover it to read the problem) when the slot is in Error or the Metrics page would list a problem for it. Click a tile to select that slot. A slot that reloads when its file changes shows an **auto-reload** badge. The board refreshes every 2 seconds.

### IP table

The **IP table** on the console's main page shows the selected slot's IP IDs, one row for each connected client. Each row starts with who the client is, then its address, IP ID, type, status, how long it has been connected, and how many joins went each way. An IP ID with nobody connected shows when it was last seen. Click a row to see everything known about that client and IP ID. The table refreshes every 2 seconds. The `ipt` console command prints the same list. **Remap IP ID…** in the detail changes the number panels use, see [IP ID remap](#ip-id-remap).

How OpenVP works out who a client is:

- **Without credentials, automatically:** it uses the remote address and port, and reverse DNS for the hostname. A client on the OpenVP machine itself is named after this computer. For CIP clients it also sends **Crestron autodiscovery** (UDP 41794). Crestron hardware answers with its hostname, model, firmware and MAC, so a row reads e.g. *Crestron touch panel (TSW-1070)*. XPanel and the Crestron apps don't answer, so a CIP client with no reply is listed as *Software client (XPanel or Crestron app?)* under its computer's hostname. The CIP connect request bytes are kept as well, to help tell client types apart later. Autodiscovery is **experimental**, like CIP: it follows community write-ups and hasn't been tested on every device. **Re-identify** runs these checks again.
- **Browser and CH5 panels:** browser and OS come from the User-Agent, and pages using `openvp-crcomlib.js` also report their screen size, platform, language, time zone and round-trip time.
- **EISC:** the row names the slot and program on the other end of the link.
- **Log in & read…** (optional): type the device's SSH username and password. OpenVP runs only read-only console commands (`hostname`, `ver`, `uptime`, `ipconfig`, `ipt`, `time`), shows what they return, and fills in hostname, model, firmware and MAC from them. The credentials are used for that one login and are never stored or logged.

Metrics for each client: connected since, last message, messages and bytes in and out, joins in and out, heartbeats (and the interval between them for CIP), round-trip time (browser panels), packets waiting to be sent (CIP) and errors. For each IP ID: registered, last online and offline, connections since registered, inputs received and feedback sent.

### IP ID remap

**Remap IP ID…** in the IP table's detail makes panels reach a program's IP ID at a different number, without recompiling: "the program's IP ID 03 should answer at 0A". Panels (browser, CH5, shared links, CIP touch panels and XPanels) connect to the **public** ID, `0A`, and drive the program's own `03`; the program still sees `03` and registers it as usual. The IP table shows `03` with `at 0A` under it, the detail says which number panels use, and the `ipt` console command prints `IPID 03 (at 0A)`. The test panel, **Share…** links and CH5 uploads use the number panels connect to (the public one).

- Once an ID is remapped, panels connecting to its old number reach nothing (they get a placeholder device that drives no program) until the remap is undone. Two IDs can swap (03 to 0A and 0A to 03).
- A public ID can't be one the program registers itself and hasn't remapped, can't be used twice in a slot, and goes from 01 to FE.
- It is applied where a panel finds its device (`DeviceDirectory`, the one place the WebSocket panels, share links and CIP all use), so it works for SIMPL# programs, `.lpz` and `.smw` alike. A panel that connects before the program registers waits under the program's own ID, as always. Recordings, the debugger and EISC links use the program's own IDs. A share link made before a remap keeps its old number: make a new one.
- Saved per slot in `devices/ipremap.json`, and in snapshots.

### Program files: NVRAM and User

Each slot has its own file system, like a program on a processor: an **NVRAM** folder and the built-in **User** folder. Use them for config files your program reads at startup (room lists, IP tables, JSON settings).

In the console, the **Files** section for the selected slot lets you switch between NVRAM and User, create folders, upload files (or a whole folder, or drag them in), download, rename and delete. The path shown on the right (for example `\USER\config`) is what the program uses.

Programs see the folders under their usual processor paths:

| The program opens | On disk |
|---|---|
| `\NVRAM\settings.json`, `/nvram/settings.json` | `data/program01/nvram/settings.json` |
| `\USER\config\rooms.json`, `/user/config/rooms.json` | `data/program01/user/config/rooms.json` |
| `Path.Combine(Directory.GetApplicationRootDirectory(), "user", "x.json")` | `data/program01/user/x.json` |
| `\App\boot.bt` (a compiled program's own `boot.bt`, written by OpenVP on every load) | `data/program01/app/boot.bt` |

**The program's `boot.bt`.** On a VC-4 a compiled program's `boot.bt` sits in `\App\` under its root folder, and Crestron's `FusionSystemInfo` library reads the compile date and `.smw` file name from it. Modules that tell a new program from a reload (such as the NewOld "new or old program" module, which Password v1.1 uses to load its default password) compare those with NVRAM. OpenVP writes the `.lpz`'s `boot.bt` there each time it loads a program with SIMPL+ modules, so a recompiled program reads its new date and those modules load their defaults as they do on a processor.

**Program folders.** On a processor, SIMPL+ `MakeProgramFilename("\NVRAM\config.txt")` gives each program its own folder: `\NVRAM\{Program ID Tag}\config.txt`, using the Program ID Tag from the SIMPL Windows program header. OpenVP does the same, and SIMPL# `InitialParametersClass.ProgramIDTag` returns the same tag. For a `.smw` the tag is the header's `PIT`; for a `.lpz` it is `FriendlyName` in `boot.bt` (or `PIT` in the archived `.smw`). A program without a tag falls back to its `.smw` file name. (The header's `PgmNm` is the Programmer field, so it isn't used.) When a program is loaded, the Files section shows that folder's name with a button to create or open it, so your config file goes in the right place.

**Missing config files.** When a program looks for a file or folder in NVRAM or User that isn't there (it checks `File.Exists`, opens a file to read, lists a folder, or SIMPL+ `FileOpen`s without creating), OpenVP tells you where it belongs. The slot log says once which folder to create and where to put the file, both as the program sees it and on disk:

```
The program looked for \USER\config\rooms.json but it isn't there. Create the folder \USER\config\ and put rooms.json in it, in the web console (Files, User tab) or on disk at data/program01/user/config.
```

The Files section lists everything still missing, each with a button to create its folder (and any folders above it) or open it, ready for you to upload the file. An entry goes away once the file is there. Opening a file to read no longer creates an empty folder along the way; writing still creates whatever folders it needs.

The folder names match whatever case the program uses (`\USER`, `/user` and `\User` are the same folder, on Linux too). This works for SIMPL# (`Crestron.SimplSharp.CrestronIO`) and SIMPL+ file functions. A program can't reach outside its slot's folder. The files stay when you load a new program into the slot.

### File editor

**Edit** on a text file in the Files section opens it in an in-browser editor: a plain textarea with line numbers (no editor library, nothing from a CDN). It opens `.json`, `.xml`, `.txt`, `.csv`, `.tsv`, `.ini`, `.cfg`, `.conf`, `.usp`, `.smw` and similar text types up to **2 MB**; programs and binary files (any file with a zero byte in it) are refused. The engine is `TextFileEditor` in `OpenVP.Core`, with unit tests.

- **Validation.** JSON and XML are checked as you type and again on save, and the status line names the line and the problem (`Line 3: ',' is an invalid start of a value`), with that line number in red. A save of invalid JSON or XML is refused with the line; **Save anyway** overrides it. XML with a DTD is refused, so no entity can read a file from the computer.
- **Undo.** Every save first copies the old content into the trash (`data/trash`, 24 hours), and the Saved message offers **Undo** for 10 seconds, which puts the earlier content back over the new one.
- **Changed on disk.** The editor remembers a hash of what it opened. If the file changes on disk meanwhile (the program rewrote it, someone uploaded a new one), a yellow bar says so within a few seconds and offers **Reload from disk** or **Keep my version**; and a save over a changed file is refused with **Save anyway**. A file deleted meanwhile is the same.
- **Line endings and encoding.** A file with CRLF line endings keeps them, a UTF-8 byte order mark is kept, and a file that isn't valid UTF-8 is read and written as Latin-1.

Edits, uploads, renames and deletes in Files are written to [Activity](#console-features) (and so to [Git-backed config](#git-backed-config)).

### Snapshots and roll back

Before OpenVP loads a program into a slot that already has one, it saves a **snapshot** of the slot: the program files plus its NVRAM and User folders. The **History** section of the console lists them, newest first, with the time, program, reason (`before load`, `before roll back` or `manual`) and size. Each slot keeps the last 10; older ones are deleted. **Snapshot now** saves one on demand. A snapshot never blocks a load: if it can't be saved, the slot log says so and the load carries on, and a file that can't be read is skipped and noted.

**Roll back** puts the slot back as it was: the running program is unloaded, the program files, NVRAM and User folders are replaced with the snapshot's, and the program is loaded again (and started, if it was running). The current state is saved first as a `before roll back` snapshot, so a roll back can be undone. Rolling back stops "reload when the file changes" for the slot. The Room ID (`slot.json`) isn't saved or restored. Snapshots are in `data/snapshots/slotNN/`.

### State snapshots

The snapshots above are of program files. A **state snapshot** is of what a running program has: every device input join (what panels and EISCs last sent), every named signal value, the NVRAM and User files (plus `nvram.json`, where SIMPL Windows keeps permanent values) and each device simulator's state. They are taken and restored through [MCP](#testing-with-an-ai-assistant-mcp) (`snapshot_state`, `restore_state`), so an assistant can put a room back to a known point before each test. They are kept in memory until OpenVP restarts; with `save` they are also written to `data/programNN/state/<name>.json` and found again after a restart.

A restore says exactly what it put back and lists the signals that still differ. **live** (the default) keeps the program running: files are written back (and files added since removed), simulator state is set, each device input is driven back to its saved value as a panel would, and the named signals that still differ are forced. A forced signal doesn't change a logic symbol's own memory (a toggle, interlock or counter) or SIMPL+ and SIMPL# variables, so the next press can act on the old memory. **reload** restarts the program from its file with the saved files in place (including `nvram.json`), then sets simulator state and re-drives the inputs: everything the program builds from its files and inputs comes back consistently, and what it keeps only in memory starts from its start-up values. Taking one needs the Snapshot permission; restoring needs Signal (and Operate for reload, Files and Simulator for those parts).

### Backups and export

**Tools → Backups** in the console's top bar (or `/backup.html`) has three tabs. The logic is in `OpenVP.Core.Ops` (`ProcessorExporter`, `ProcessorImporter`, `BackupService`), with unit tests and tests against real servers.

**Export processor** downloads one `.openvp` file: a zip with a `manifest.json` (format name, format version, when, which computer, a summary of every slot) and, for every slot, its program files (`slots/NN/program`), `slot.json`, NVRAM and User folders, device simulators, redirects and IP ID remap, integrations (`devices/integrations.json`), watches (`debug.json`), recordings and bookmarks; and the processor-wide settings: integrations, alerts (channels, rules, thresholds and the report schedule), schedules, push targets, backup and version settings, symbol and primitive maps, the console and mDNS options as they are configured, and the recent programs list (paths only, no copies).

| Included | When |
|---|---|
| Programs, NVRAM and User, slot settings, simulators, integrations, recordings, bookmarks, watches, processor settings, room checks, playbooks, error tables | Always |
| History: uptime and metrics files, the activity feed, alert history, saved traces | Tick **Include history** |
| Snapshots and kept program versions | Tick **Include snapshots and program versions** |
| Secrets (email, MQTT and webhook passwords and signing secrets, auth headers of outgoing webhooks, share-link and incoming-webhook tokens, push-target keys) | Tick **Include secrets** and type an export password |
| The access key | **Never** |

Secrets are only ever written inside `secrets.enc`: the secret store's values, share links and incoming webhooks, and the unredacted integration files, encrypted with **AES-256-GCM** under a key derived from your password by **PBKDF2-SHA256 (210,000 iterations, random salt)**, with the header authenticated too. A password has to be at least 8 characters; nothing can recover a lost one. Left out, none of them are in the file at all (the exporter also cuts webhook secrets and `Authorization`-like headers out of any `integrations.json` it copies, including those inside snapshots).

**Import processor.** Choosing a file shows a preview and changes nothing: who made it and when, the format version, each slot (its program, name, files, whether it starts, and what the slot holds now, which it will replace), the processor settings in the file, and whether it has secrets (type the password and the box says whether it is right). You choose all or some slots, and whether to **replace the processor settings**. Then, for each slot, OpenVP:

1. unpacks everything chosen into a staging folder first, checking as it goes. A bad file is refused before anything live is touched: a different format version (`wrong-version`), an entry name that would land outside the data folder (`..`, absolute paths, drive letters: zip-slip, `unsafe-path`), more than 100,000 entries, one file over 2 GB or more than 8 GB unpacked, a ratio that looks like a zip bomb, or a duplicate name (`too-big`, `bad-archive`). The byte counts are checked on what is actually read, not on what the header claims;
2. takes a **snapshot** of the slot (`before import`), stops its program, and swaps in the files;
3. restores the slot's settings, remembering the program as an uploaded copy (a path on the other computer means nothing here). A Room ID another slot already holds isn't used;
4. loads the program and **starts it as the slot's autostart setting and its state when exported say**: autostart on and running when exported loads and starts it; autostart on and stopped loads it stopped; autostart off restores the files and settings but leaves the slot unloaded, as after a restart;
5. keeps the program as a [version](#versions-and-diff) (`import`).

Replacing processor settings copies the old files to `data/tmp/settings-before-import-<time>` first. Console and mDNS options are configuration (command line, environment, `appsettings.json`), not data, so they are saved as `imported-options.json` for you to read and are not applied. A wrong password stops the whole import before anything changes. Snapshots, versions and history in the file are only added if you tick **restore history**, and they are added to, never replacing the snapshot just taken.

**Daily backups.** The **Backups** tab backs the whole processor up in the same export format at a time you choose (this computer's time zone, daily; on by default at 03:00), plus **Back up now**, into `data/backups` or any folder you type, such as a mounted network share. They are named `openvp-backup-yyyyMMdd-HHmmss.openvp` (UTC) and kept for N days (default 14); older ones are deleted after each backup, and the newest is always kept. A backup is written to a `.partial` file and renamed when done. If OpenVP wasn't running at the daily time, the backup runs **once when it starts**. The settings (`data/backups.json`) can also tick history, snapshots and secrets; with secrets, the password is kept in the secret store (`backup.password`) and every backup's secrets are encrypted with it. **If a backup fails** (folder not writable, share gone, disk full) a Critical `backup.failed` [alert](#alerts) is raised through your rules and the activity feed, and the next good backup clears it. **Restore…** opens the same preview as an import, so you choose the slots and settings; **Download** and **Delete** do what they say.

### Versions and diff

Every program loaded into a slot is kept as a **version** in `data/versions/slotNN/`: the program and the files that came with it (`.sig`, `.openvp.json`, the `.lpz` behind a `.smw`), by any route: upload, load from a path, auto-reload, roll back, import, a push from another machine, or loading an older version. A version has the program name, file, SHA-256 over the names and contents of its files (its id is the first 12 digits), size, when it was first and last loaded, how many times, how and by whom (`upload`, `path`, `auto-reload`, `roll back`, `import`, `push`, `version`, `schedule`, `demo`, `recent`) and an optional note you add. **The same files loaded again are the same version** (matched by hash): it only gets a new load time and count, so reloading on every compile doesn't fill the disk. Each slot keeps its newest **N** versions (default 30, **1 to 1000** on the page); older ones and their files are deleted, never the one loaded last. A bundle over 400 MB isn't kept.

**Versions…** in the History section (or `/versions.html?slot=N`) lists them. **Load this version** loads and starts it after a snapshot of what is there; **Download** gives the program, or a zip when it comes with other files; **Note…** adds a note; **Push…** sends it to other machines (see [Push](#push-to-other-machines)); **Delete** forgets one (not the loaded one).

**Compare…** reads two programs, or a version and the program loaded now, **without starting anything** (it loads a copy into a throwaway one-slot processor that is never started, the way [Will it run?](#console-features) does) and writes a report: devices and IP IDs added, removed or changed; signals added, removed or changed kind; for a SIMPL Windows `.smw`, the **symbols** by name and type (added, removed, or changed in parameters or in the signals wired to them: *Serial Send — parameters "Hello from SIMPL" to "Hello again"*, *AND — wiring: outputs no longer both_pressed, now both_pressed_v2*); SIMPL+ modules and, for a compiled program, its IP table; and which files changed. A compiled `.lpz` has no symbol list, and a SIMPL# program creates its devices and signals when it runs, so those are compared by what they do have, with a note saying so. `POST /api/slots/{n}/versions/diff` returns the report as JSON and as text (`ProgramDiff` in `OpenVP.Core`, `ProgramProfiler` in the server).

**Find what broke.** When a room check, test suite or recording used to pass and fails now, OpenVP tries the kept versions, halving the range each time, and shows what changed in the first one that fails. See [docs/version-bisect.md](docs/version-bisect.md).

**Run side by side…** gives two versions the same check, suite or recording and lists what they do differently: signals, text sent to ports, panel joins and pages. Both of these run in throwaway processors with copies of the slot's files and simulators; the room isn't touched. See [docs/side-by-side.md](docs/side-by-side.md).

### Schedules

**Schedules ↗** runs an action at a time, per slot or for the processor: restart a slot (load its program again and start it), start, stop, load a program version into a slot, load a program file from this computer (only when set up from this computer), set a signal to a value, pulse a digital signal, run a [room check](docs/room-checks.md) or replay a recording and compare it, or run a backup. The engine (`Scheduler`, `CronExpression` in `OpenVP.Core.Ops`) has unit tests including daylight saving changes and downtime.

- **When.** Once (a date and time), every day at a time, certain days of the week at a time, or advanced: a five-field cron expression (`minute hour day-of-month month day-of-week`, with lists `1,15`, ranges `mon-fri`, steps `*/10`, names, `@daily` and friends; as in cron, if both day fields are restricted a day matches when either does). The page shows the next few run times as you type, and each schedule's **next run**, **last run** and result, with a **Run now** button, an on/off switch and a history of the last 500 runs (`data/schedules.json`, `data/schedules-history.jsonl`).
- **Time zone and daylight saving.** Times are the processor's local time zone (the container's `TZ`, shown at the top of the page). When the clocks go **forward**, a time that doesn't exist (02:30 on the night 02:00 becomes 03:00) runs once, just after the gap. When they go **back**, a time that happens twice (01:30) runs the first time only, except a schedule whose hour field is a wildcard (`0 * * * *`, `*/15 * * * *`), which keeps running every hour or quarter hour through the repeated hour.
- **Runs missed while OpenVP wasn't running** (stopped, or the computer asleep): by default a missed run is **skipped** and the history says so ("OpenVP wasn't running at 03:00, so this run was skipped"), because restarting a slot at 10:00 for a 03:00 job is usually worse than missing it. Tick *run once if OpenVP wasn't running* on a schedule and it runs **once, when OpenVP starts**, if the missed time was within the last 24 hours (labelled "missed" in the history); several missed times count as one. A run counts as missed when it is more than two minutes late. Turning a schedule back on doesn't catch up. The daily backup always runs once when missed.
- A schedule that is still running when its next time comes is skipped for that time. A failed run (a slot with no program, an unknown signal, a path that isn't there) is a Warning `schedule.failed` [alert](#alerts) for that schedule, cleared by its next good run. Runs go to the activity feed as **auto**.

### Virtual clock

Each slot has its own clock. Until it is changed it is the computer's clock, and timers wait exactly as long as they are told. Through [MCP](#testing-with-an-ai-assistant-mcp) a test can change it: `set_clock` with a **scale** runs it faster (at 10, a 90 s projector warm-up delay takes 9 s; 0.1 to 1000, and timers already waiting speed up too), with a **dateTime** sets the date and time the program sees (to test time-of-day logic), and `reset` goes back to real time. `advance_clock` jumps ahead at once and fires every timer that comes due on the way, in order, letting the program run each one before the next (a delay that ends starts a one-shot, which fires too if it falls inside the jump). The clock stays set across program reloads until it is reset; `get_clock` shows it.

What follows the clock: SIMPL Windows and compiled-program logic timers (Delay, One Shots, Pulse Stretcher, Debounce, Oscillator, Stepper, ramps and every other symbol timer) and the Clock Driver; SIMPL+ `WAIT` (and pause, resume, retime), `Delay`, `Pulse`, `GetTicks` and the date and time functions; SIMPL# `CTimer`, `CrestronEnvironment.GetLocalTime`, `GetTickCount`, `Sleep` and `CrestronThread.Thread.Sleep`; and device simulator reply delays and timed messages. What doesn't: plain .NET calls inside SIMPL# code (`DateTime.Now`, `Stopwatch`, `Thread.Sleep`, `Task.Delay`, `System.Threading.Timer`), network timeouts, [schedules](#schedules) and recordings. Setting the clock needs the Signal permission.

### Push to other machines

**Push ↗** (`/targets.html`) keeps a list of **targets**: other OpenVP servers, each an address (`http://192.168.1.20:8080`) and its access key **or an [API token](#api-tokens) made on that machine**: a `programmer` token is enough to push a program version, a whole export needs `admin`. The key is saved in the secret store (`target.<id>.key`), never in `targets.json` and never shown again. It uses the other machine's own REST API: `POST /api/slots/{n}/program` to load a program, `POST /api/import` to import an export. **Test** connects, checks it is OpenVP and that the key or token is accepted, and warns if a token's scope is too small to push. A slot that is [locked](#slot-lock-and-presence) on the other machine refuses the push (423) and says why.

- **A program version** (the loaded one or any kept version) is sent to the slot numbers you choose on each target, which stops the program there, snapshots it, loads the new one and starts it (or not). **A whole-processor export** (the slots you tick, optionally with the processor settings and secrets under a password) is imported there like an [import](#backups-and-export).
- **Many targets at once.** Targets run in parallel; the page shows each one's state and each slot's result as it goes (`queued`, `running`, `ok`, `failed` with the reason), and one failing (wrong key, unreachable, an older OpenVP without the endpoint) doesn't stop the others. A pushed program is a `push` version on the target.
- **TLS.** For an `https` target the certificate is verified: valid, trusted and matching the host name. For a self-signed certificate, **Fetch certificate** shows its fingerprint (SHA-256); typing or accepting it **pins that one certificate**: only a certificate with exactly that fingerprint is accepted for the target, whatever the chain says, and any other is refused. Plain `http` works but is marked in the form: the key and programs are not encrypted.
- Tested against second OpenVP servers started in the test process, including one serving https with a self-signed certificate (`PushTests`).

**Staged deploy** puts a program in several rooms on other OpenVP servers, one after the other, at a quiet time: snapshot, load, the room's own checks, and back to what it had if they fail. A room that can't be tested pauses it for you. See [docs/safe-deploy.md](docs/safe-deploy.md).

### Git-backed config

Optional. **Backups ↗ → Git-backed config** points OpenVP at a folder on this computer (outside the data folder; **Create repository** makes it and runs `git init`). It uses the `git` command line; if `git` isn't installed, the page says so and the feature stays off. After each change (a program load, settings, file edits and uploads: anything that is written to the activity feed except start, stop, restart, backups and the like), OpenVP writes a text-friendly copy of the configuration into the repository and commits it, with the **activity entry as the commit message**:

- `slots/NN/slot.json`, `slots/NN/devices/` (simulators, redirects, IP ID remap, integrations), `slots/NN/debug.json`, the text files in `slots/NN/nvram` and `slots/NN/user`, and the program files in `slots/NN/program` (up to a size you set, 50 MB by default);
- `processor/`: the integration, alert, schedule, push-target, backup and version settings and the symbol maps.

**Debounced:** the first change is committed about 3 seconds later, and never more than one commit every **30 seconds**; changes in between are gathered into one commit (subject: the last change plus "and N more changes", with all of them listed in the body). A commit that would change nothing isn't made. Files removed from the data folder leave the repository on the next commit.

**Never committed:** the access key; the secret store; share links and incoming-webhook tokens; push-target keys; webhook signing secrets and auth headers (cut out of `integrations.json`); binary NVRAM files; files whose name looks like a secret (`password`, `token`, `.key`, `.pem` ...); and any text file that contains a saved secret or the access key. **Commit now** says what was skipped and why. Optionally set a **remote** and **Push after each commit** (or **Push now**): it pushes `HEAD` to `origin` in the background using your own git authentication (SSH keys or a credential helper); OpenVP never asks for or stores a git password. The unit tests check the whole history for every secret (`GitSyncTests`).

### Record and replay

Use a recording as a regression test for a slot: record what a person does to a room, load a new program version, replay it, and get PASS or FAIL for whether the program still answers the same way. In the console, the **Recordings** section of the selected slot has **● Record** / **■ Stop**, and a list with **Replay**, **Replay fast**, **Result**, **Download**, **Rename**, **Delete** and **Upload**.

**What is recorded**, with its time since the start:

- **Inputs** from devices: digital presses, analog levels and serial text from browser panels and CIP panels (source `panel`), and what arrives over an EISC link from another slot (source `eisc`). Each has the IP ID, join and value.
- **Forces** from the debugger: set, clear, pulse, toggle and values, all of which go through `POST /api/slots/{n}/signals` (the debugger window and the Paths view use only that; nothing arrives over `/ws/trace`). A force is recorded once, as a force, even when it works by sending a device input.
- **Feedback** the program sends to each device, as a change of join and value, so there is something to compare. Devices that register after recording started (or again after a reload) are followed too.
- Each device's feedback when recording started and when it stopped.

A recording is saved as JSON in `data/recordings/slotNN/<id>.json` with its name (by default the program name and time), the program name and file at the time, its length and counts. A replay needs a running program; only one recording or replay runs per slot at a time, and either ends cleanly, keeping what it has, if the program is unloaded or replaced. Recordings are only as repeatable as the room: start recording from a state you can get back to, such as right after loading, because a replay sends the inputs and nothing else. Before a replay, every input join the recording uses is set back to what it held when recording started (a level left at 40000 by the last session would otherwise swallow the recorded 40000); the report notes which. What the program itself remembers can't be reset: toggles, interlocks and counters keep their state, so for a program that holds state, load it fresh before recording and again before each replay. A replay warns when the starting feedback differs from when you recorded, or when the first recorded input to a join equals the value the device already holds (an unchanged value is not an input).

**Replay timing.** *Replay* sends each input after the same gap as recorded, so timers and delays in the program behave as before. *Replay fast* shortens any gap longer than 1 s to 1 s and keeps shorter ones exactly. Feedback is expected at the same distance after the input before it as it had in the recording: a lamp that came on 2 s after a press is expected 2 s after the press, fast or not, because the program's timers run in real time. A program with long delays between inputs can therefore differ in fast mode; use the original timing for it. The replay ends 500 ms after the last expected feedback.

**How the comparison works.** Each recorded feedback change (device, join, value, time) must have a replay change to the same join and value within ±500 ms of where it is expected, and each replay change matches only one.

| Result | Meaning | Effect |
|---|---|---|
| matched | The value arrived in the window | |
| different | The join changed in the window, but to another value | FAIL |
| missing | Nothing arrived in the window | FAIL |
| extra | The replay changed a join the recording didn't, or at another time | warning |
| final state | A device ends with a different value for a join than the recording did (a join already listed as different or missing isn't listed again) | FAIL |
| input | A recorded input or force couldn't be sent: its IP ID isn't registered, or the signal name is unknown | FAIL |
| starting state | Feedback differs from when recording started, or an input wouldn't register | warning |

Extra feedback is only a warning, unless the device also ends in a different state. The windows are wide on purpose, so a program that flips a join back and forth within half a second can match by accident; the final state check still catches a different outcome. The report lists each difference with the IP ID, join, expected value, actual value and the time in the recording where it was expected, and the last 5 reports of each recording are kept.

**EISC.** Inputs that come in over an EISC from another slot are recorded as `eisc` inputs. On replay, *include EISC inputs* (on by default) sends them again, so the slot can be tested alone. If the other slot is running and drives that EISC itself, turn it off, or the inputs arrive twice (a value that is already there is not sent on, but timing can differ); the report notes which you chose. Feedback the slot sends out over its own EISC is compared like any other, and on a real replay it also reaches the other slot, which may react to it.

Download a recording to keep it with a project, and Upload it into any slot (it gets a new ID); the IP IDs and signal names must match the program. Nothing else may press, force or drive the slot's panels during a replay, or the result will show it.

### Test suites

A test suite is a JSON file (`*.openvp-test.json`) kept with the program's source: what to press, and what the program should do in answer. It runs from the command line for CI, and over MCP with `run_test_suite`, so a test an AI assistant worked out once can run after every change without it.

```jsonc
{
  "name": "Room",
  "program": "bin/Room.cpz",              // relative to the suite file
  "setup": [ { "restart": true } ],       // before every test: a freshly loaded program
  "tests": [
    { "name": "Power on", "steps": [
      { "press": "Power On" },
      { "expect": "power_fb", "value": true, "timeoutMs": 2000 },
      { "expectNoExceptions": true } ] }
  ]
}
```

Each step is one object named by its kind: `press`, `set`, `wait`, `expect` (wait for a value, like `wait_for_signal`), `expectLog` (text or `/regex/`), `expectNoExceptions`, `expectHealthy`, `capture` (remember a value), `restart`, `replay` (a [recording](#record-and-replay) by id, name or file), and steps that reach past the panel: `expectPortTx`, [`expectPortRx`](docs/expect-port-rx.md) and `sendPortRx` (what the program sends to a device, what the device answers, and a made-up reply), `injectFault` and `clearFaults` ([simulator](#device-simulators) and EISC faults), `setClock` and `advanceClock` (the [virtual clock](#virtual-clock)), `snapshotState` and `restoreState` ([state snapshots](#state-snapshots)). Controls are the ids, labels or signal names `list_controls` shows. A test stops at its first failed step and is PASS, FAIL or ERROR, with the step, expected and actual values, and the log lines and exceptions from that test. [docs/test-suites.md](docs/test-suites.md) has every step and option, a worked example against the samples and how to add a step kind; [docs/test-suite.schema.json](docs/test-suite.schema.json) is the schema. `samples/SimplWindows/SampleProgram.openvp-test.json` is an example.

Suites can also walk the real touch panel: `pressPanel`, `setPanel`, `expectPanel` (on/off, level, text, visible), `expectPanelPage` and `screenshot` (a picture for the report) press and read the loaded [panel project](#panels) by the labels the designer gave its controls, and a suite's `"panels": [{"ipId": "03", "path": "Room.vtz"}]` loads the project before the tests, so `openvp test` covers the panel too. See [Testing the real panel](docs/test-suites.md#testing-the-real-panel) and `samples/SmartObjectProgram/SmartObjectProgram.openvp-test.json`.

```bash
openvp test tests/Room.openvp-test.json --program bin/Room.cpz --slot 1 --junit results.xml
# from a source checkout: dotnet run --project src/OpenVP.Server -- test ...
```

`openvp test` loads the program into a processor inside the command, with a temporary data folder and no web server, ports or panels, runs the suite, prints a summary and writes JUnit XML with `--junit`. Other options: `--filter <text>` (tests whose name contains it), `--tag` and `--exclude-tag`, `--env sim|live`, `--rig <file>`, `--report <file>` (a [report to sign](docs/evidence-reports.md)), `--timeout <s>`, `--data <dir>`, `--verbose` (print the program's log). It exits 0 when every test passed, 1 when one failed, 2 when the suite couldn't run (a missing file, a mistake in the suite, a program that won't load) and 3 when a live suite couldn't test because the room was in use. It starts its own processor, so a suite with `requireIdleMinutes` always ends with 3 here.

- **Shorter suites**: variables, `repeat` and `forEach` blocks, a test per row of a table, and tags. See [docs/test-suites.md](docs/test-suites.md#shorter-suites-variables-blocks-rows-and-tags).
- **One file for CI and the room**: `"environments"` holds the simulators and clock for `openvp test` and the rules for a real room. Examples for GitHub Actions and Azure Pipelines are in [docs/suite-environments.md](docs/suite-environments.md).
- **Test rigs**: one JSON file with a slot's whole test setup (program, IP table, panels, simulators, redirects, clock, faults). Set it up in one go; taking it down brings back what was there. See [docs/test-rigs.md](docs/test-rigs.md).
- **Random testing**, `openvp fuzz Room.cpz --rule "never A && B"`: presses, broken replies and devices that drop off, checked against your rules, with what breaks boiled down to a short suite. Only with simulators. See [docs/random-testing.md](docs/random-testing.md).
- **Soak test and stability grade**, `openvp soak` and `openvp grade`: days of use in minutes, measured against limits, and a letter from A to F for how the program copes when each simulated device fails. See [docs/soak-and-grade.md](docs/soak-and-grade.md).
- **What does a test miss?**, `openvp mutate`: makes small changes in copies of a SIMPL Windows program and lists the ones no test noticed. SIMPL# programs aren't supported. See [docs/mutation-testing.md](docs/mutation-testing.md).
- **Scripts**: small programs of the same steps with variables, branches, loops and functions, run on the processor from the console's **Scripts** tab or over MCP. They can't reach files, the network or other code. See [docs/scripts.md](docs/scripts.md).

### Testing with an AI assistant (MCP)

OpenVP is an [MCP](https://modelcontextprotocol.io) server at `/mcp`, so an AI assistant such as Claude Code or Claude Desktop can test a program the way a person at a touch panel would. It can load a freshly built program, press each button on its panel, set sliders and text, and check what the program did. With Claude Code on the computer OpenVP runs on:

```bash
claude mcp add --transport http openvp http://localhost:8080/mcp
```

Then ask, for example, *"load bin/Room.cpz into slot 1, press every button on panel 03 and tell me which ones do nothing"*, or *"press Source 2 and check the projector input feedback comes on within 2 seconds"*. From another computer, add `--header "Authorization: Bearer <access key or API token>"`. Use your server's port if it isn't 8080. `load_program` takes a path on the OpenVP computer, so it only works when the assistant runs there; from anywhere else (an assistant in the cloud, on your laptop) it uses `upload_program` or `load_program_from_url`.

| Tool | What it does |
|---|---|
| `list_slots`, `get_slot` | What's loaded in each slot, its state and its panels |
| `load_program` | Load a `.cpz`, `.dll`, `.lpz` or `.smw` from a path on the OpenVP computer (only when the assistant runs on that computer) |
| `upload_program` | Load a program sent in the call (base64), with its `.sig`, `.openvp.json` sidecar, the `.lpz` behind a `.smw`, extra DLLs and `.pdb`. Works from any computer; same path as the console's upload (snapshot, Undo, version, activity entry). Up to 64 MB for all files together |
| `load_program_from_url` | Download a program, or a `.zip` of its files, from an http(s) address (a GitHub release asset, a CI artifact) and load it the same way. Takes an optional bearer token, which goes to that address only and is never logged |
| `check_compatibility` | The *Will run* / *Will partly run* / *Won't run* verdict and reasons the console shows before loading, for a program sent as base64, a URL or a path, without loading it |
| `get_unsupported` | What the program in a slot uses that OpenVP doesn't implement yet, with the slot's compatibility report |
| `control_slot` | Start, stop or restart a slot (restart gives a clean start between test runs) |
| `list_controls` | Every button, slider and text field on the slot's [generated panel](#panels), with the signal each drives and the one its feedback comes from |
| `press_button` | Press and release a button, wait for the program to settle, and report the feedback before and after, every signal that changed in order (brief pulses included), log lines and exceptions |
| `set_value` | Set a slider, text field or held digital, with the same report |
| `wait_for_signal` | Wait until a signal has a value: a test assertion with pass/fail and the actual value |
| `test_all_buttons` | Smoke test: press every button (or those matching a search, such as `IPID03`) and list the ones that did nothing visible, logged an error or threw |
| `wait_for_event` | Wait for the [first of several things](docs/wait-for-event.md): a signal expression, a log line, an exception, port text, an alert, a panel connecting or changing page. With a cursor, nothing between two calls is missed |
| `read_signals`, `read_log`, `get_exceptions`, `run_console_command` | Look closer |
| `query_log`, `summarize_log` | Search the [log on disk](docs/persistent-log.md), days back and across restarts · the messages it is full of, most frequent first |
| `list_recordings`, `replay_recording` | Run a [recording](#record-and-replay) as a regression test and get PASS or FAIL with the differences |
| `inject_fault` | Make a [simulator](#device-simulators) misbehave (`offline`, `delay`, `drop`, `garbage`, `disconnect`, `refuse_connections`) or take an EISC's links `down`, optionally for a set time, to test that the program copes |
| `clear_faults`, `list_faults` | Remove injected faults (one, a target's, or all in a slot) and list the active ones with each slot's simulators |
| `start_coverage`, `get_coverage`, `stop_coverage` | [Test coverage](#coverage): which buttons were never pressed, which feedback and signals never changed and, for SIMPL Windows programs, which logic symbols never ran, each with what to press to reach it. With a smart-graphics panel project loaded, `panelUi` adds the real panel's controls nobody touched (by any source), feedback that never changed and pages never shown, by page (section `panel`) |
| `explain_signal` | Why a signal has its value: the symbol that drives it, its inputs now and which of them are the reason (*the AND is low because input 2 is low*), walked back a few symbols, plus the chain of changes from the trace. For SIMPL# it gives the join and who last set it |
| `trace_signals` | The signal changes since a mark or in the last N ms, with times, values and the symbol behind each. Every call returns a new mark, so *what changed since my mark?* is one call. Recording starts on first use and stops after 15 minutes without a call |
| `diff_state` | Save a named checkpoint of every signal's value and diff against it later (or two checkpoints): changed, appeared, disappeared. Kept in memory, 20 per slot |
| `find_signals` | Search signal names, debugger notes and (SIMPL Windows) symbol names and comments; each signal comes with the symbols that drive it and read it |
| `panel_screenshot` | A PNG of the panel as a person sees it (the uploaded smart-graphics or CH5 project, else the generated panel), with its feedback, and the panel as text. Needs Chrome, Edge or Chromium on the OpenVP computer (found by itself, or set `OpenVP:ScreenshotBrowser` to its path; `off` to never use one); without one you get the text and why. The browser gets a fresh profile and the caller's own sign-in |
| `load_panel`, `list_panels`, `remove_panel` | Load the real touch-panel project for an IP ID ([smart graphics](#panels) `.vtz`/`.c3p`/`.xml`/`.json`/`.openvp-sg.json`, or a CH5 `.ch5z`) from a full path, base64 or a URL; list what's loaded per slot (with whether the program has a device at that IP ID and it's online); remove one. Loading replaces any project of either kind at that IP ID. Needs LoadProgram |
| `list_panel_controls` | The loaded smart-graphics project's pages (with their page-flip or visibility join and whether each shows now) and every control by id (`p1.2`) and the label the designer gave it, with position, joins, whether it can be pressed or set, and what it shows now. Filter by page, search or `touchableOnly` |
| `get_panel_control` | One control by id or label in full: live state, and for each join its direction, what it does, the program signal behind it and its value (SIMPL#: every join; SIMPL Windows: digital joins) |
| `press_panel_button`, `set_panel_control` | Press a button (down, hold, release) or set a slider (`0`-`65535` or `50%`) or text entry on the real panel, by label. Reports the control before and after, `panelChanges` (what a person would see change: feedback, levels, text, pages and subpages shown or hidden), every signal change, log lines and exceptions. Warns, or refuses with `strict`, when a person couldn't touch it now (its page isn't showing, or it is hidden or disabled) |
| `get_panel_page`, `wait_for_panel_page` | What the panel shows now (the page whose page-flip join is high, the visible subpages, the controls on screen with their state); wait until a page or subpage shows, and say which shows instead on timeout |
| `check_panel_wiring` | Compare the loaded smart-graphics panel project with the program, join by join: dead controls (presses or values the program never reads), missing feedback (feedback, level, text, visibility, enable or page joins it never drives), program joins no panel object uses, smart-object ID mismatches, and near-miss hints (*off by one?*). `confidence` is high for SIMPL Windows and `.lpz` (read from the wiring), medium for SIMPL# (a scan of the program's code plus the feedback it has set so far) |
| `debug_control`, `set_breakpoints`, `debug_watches`, `read_history_at` | [The debugger](docs/mcp-stepping.md): pause, step, look back and resume; stop at signals or conditions; watches; every value at an earlier moment. The program runs again by itself when the assistant goes quiet |
| `logpoints`, `inspect_program`, `follow_press` | [Log lines](docs/logpoints.md) on a running program · its [variables and the source line](docs/source-view.md) that set a signal (no line breakpoints) · [one press](docs/press-timeline.md) from finger to feedback |
| `flight_recorder_status`, `set_flight_recorder`, `capture_flight`, `read_flight_capture`, `delete_flight_capture` | The [flight recorder](docs/flight-recorder.md): the minutes before something went wrong |
| `start_recording`, `stop_recording` | Record presses and the feedback they cause as a baseline for later replays |
| `run_test_suite`, `validate_test_suite` | Run a saved [test suite](#test-suites) (inline JSON or a file on the OpenVP computer) and get PASS, FAIL or ERROR per test, or check one without running it |
| `test_rig`, `random_test`, `stability_test`, `mutate_suite` | [Test rigs](docs/test-rigs.md) · [random testing](docs/random-testing.md) · [soak test and stability grade](docs/soak-and-grade.md) · [what a suite misses](docs/mutation-testing.md) |
| `bisect_versions`, `run_side_by_side`, `reproduce_failure` | Away from the room: [the version that broke a test](docs/version-bisect.md) · [two versions compared](docs/side-by-side.md) · [a failed room check played again](docs/reproduce.md) |
| `list_scripts`, `save_script`, `run_script`, `script_status`, `list_triggers`, `save_trigger` | [Scripts](docs/scripts.md), and [triggers](docs/triggers.md) that act when something happens. A person switches on a trigger that acts on the room |
| `list_ports` | The COM ports, IR ports and sockets the program has open, and where each goes (a simulator, a redirect, a serial device server, or nowhere), with the current traffic `mark` |
| `read_port_traffic` | What the program sent (TX) and received (RX) on a COM port or socket, or all of them, with `\r`/`\xNN` escapes and optional hex, since a `mark` or a time |
| `send_port_rx` | Give the program text on a COM port as if the device sent it (like the [COM terminal](#com-terminal)'s *Send as RX*), and report what the program did |
| `expect_port_tx` | Wait until the program sends a literal or regular expression on a port: a test assertion with pass/fail, the match, and what was sent instead |
| `expect_port_rx` | Wait until [the device answers](docs/expect-port-rx.md): pass/fail, the reply time, and whether a real device or a simulator sent it |
| `list_simulators`, `create_simulator`, `update_simulator`, `delete_simulator` | [Device simulators](#device-simulators): from a built-in profile or with rules given as JSON |
| `attach_simulator`, `detach_simulator` | Attach a simulator to a COM port or a local TCP/UDP listener, or switch it off and keep it |
| `get_simulator_state`, `set_simulator_state`, `reset_simulator` | A simulator's live state and recent activity; change it, or put the starting values back |
| `learn_simulator` | Propose a [simulator from recorded traffic](docs/learned-simulators.md), or test rules on that traffic |
| `list_redirects`, `add_redirect`, `remove_redirect` | [Network redirects](#network-redirects), so a program that connects to a device's address reaches a simulator |
| `list_watched_devices`, `watch_device`, `unwatch_device` | [Watched devices](docs/device-watch.md): whether each one answers the program |
| `list_device_faults`, `device_fault_history`, `decode_port_errors`, `stop_decoding_port`, `list_error_tables`, `get_error_table`, `try_error_table`, `save_error_table` | [Device error codes](docs/error-codes.md) in plain words, and the tables behind them |
| `check_device_network`, `plan_device_swap` | [Is it the device or the network?](docs/network-check.md) · what a [replaced device](docs/device-swap.md) changes (a plan; a person does the swap) |
| `snapshot_state`, `restore_state`, `list_state_snapshots`, `delete_state_snapshot` | Save the running state of a slot under a name and put it back before each test ([state snapshots](#state-snapshots)) |
| `get_clock`, `set_clock`, `advance_clock` | Run the slot's [clock](#virtual-clock) faster, set the date it reports, or jump ahead firing every timer due on the way |
| `list_cip_probes`, `start_cip_probe`, `read_cip_probe`, `send_cip_probe_join`, `stop_cip_probe` | Admin, Labs. The [CIP device probe](#cip-device-probe): sign on to a real Crestron processor as a device, read the joins its program sends, answer with feedback joins |

And for looking after rooms ([what each is for](#looking-after-live-rooms)):

| Tool | What it does |
|---|---|
| `get_room_health` | [How each room is](docs/room-checks.md): green, amber or red with the reason. Also `plain` words with the next step, `historyDays`, `commissioning`, `trends` and `setup` |
| `get_health_run`, `list_room_checks`, `save_room_check`, `delete_room_check`, `run_room_check`, `cancel_room_check` | Results, and the room checks themselves |
| `get_room_state`, `get_room_model`, `propose_room_model`, `check_room_model`, `save_room_model`, `plan_room_action` | [What the room is doing](docs/room-model.md), and the model behind it. Only a person can confirm a model |
| `service_desk`, `list_problem_reports`, `update_problem_report`, `room_tickets`, `known_issues`, `fix_memory` | [One queue](docs/service-desk.md) of what needs somebody, and what it is made of |
| `troubleshoot_room`, `apply_room_fix`, `reset_room`, `run_without` | [What is wrong](docs/troubleshooter.md), and what can be done now, each after a person's yes |
| `find_playbooks`, `list_playbooks`, `get_playbook`, `check_playbook`, `save_playbook`, `start_playbook`, `playbook_step`, `get_playbook_session` | [Fix playbooks](docs/playbooks.md): find one, write one, walk somebody through it |
| `care_tasks`, `room_assets`, `room_paperwork`, `room_guide`, `room_meetings` | [Upkeep](docs/care-tasks.md), [what is installed](docs/asset-records.md), [reports](docs/paperwork.md), the [guide](docs/room-guide.md) for guests, and [free rooms](docs/meetings.md) |
| `self_healing` | What OpenVP [fixes by itself](docs/self-healing.md). Reads only |
| `get_known_good`, `mark_known_good`, `get_deploys`, `deploy_program` | [Known-good versions](docs/last-known-good.md) · [staged deploys](docs/safe-deploy.md) |
| `get_metrics`, `list_alerts`, `acknowledge_alert`, `program_versions`, `read_slot_files`, `write_slot_file`, `list_schedules`, `backups`, `get_support_bundle` | [The rest of the console](docs/mcp-console.md) |
| `list_rooms`, `get_room` | The only two tools of a [client's IT team](docs/client-access.md) |

**Testing device control.** Every device tool returns `mark`, a number that grows with every piece of COM and socket traffic in OpenVP. Keep it before a press and pass it as `sinceMark`, so only what came after counts: *"list_ports, press Source 2, expect_port_tx `INPUT HDMI2\r` on COM-01 since the mark, then wait for the input feedback"*. Simulators and redirects made over MCP are the same as ones made in the console (saved per slot, in snapshots, listed in the activity feed marked `(MCP)`). Managing them, and `send_port_rx`, need the Simulator permission, like their REST twins; `send_port_rx` also respects a [slot lock](#slot-lock-and-presence).

**Testing the real panel.** When the touch-panel project a room uses is loaded (`load_panel`, or **Panels** in the console), the assistant can work from the panel a person sees instead of the program's signals: *"press Projector On on the Home page, then check the Sources page opens when I press Sources"*. `list_panel_controls` and `get_panel_page` show it by page and label, `press_panel_button` and `set_panel_control` touch it exactly as a connected panel would (the program's handlers run as for a real finger), and [test suites](#test-suites) can do the same with `pressPanel`, `setPanel`, `expectPanel` and `expectPanelPage`. CH5 projects are web apps whose buttons can't be listed; for those, use `list_controls` and `press_button` with that IP ID's joins.

**Presses are real.** Whatever the program drives (serial ports, relays, IR, other slots over EISC) reacts, as if someone pressed the button on a panel. Point the assistant at a test slot, not one running a live room; a [locked](#slot-lock-and-presence) slot refuses presses and loads.

**Test slots.** On an OpenVP that runs live rooms, set `OpenVP:McpRequireTestSlot=true`. Then an assistant can only change slots you've marked as safe: tick **Allow AI testing (MCP)** in the slot's settings (or `PUT /api/slots/{n}/settings` with `{"mcpTesting": true}`, which needs LoadProgram, like the other slot settings). On any other slot, every tool that changes something (press, set, load, start, stop, restart, replay, console commands) is refused with a message telling the assistant to ask you to tick the box; reading signals, the log, controls and exceptions still works. No MCP tool can tick it. `list_slots` shows each slot's `aiTesting`. The box is saved in `slot.json`, so it survives restarts and goes into backups and exports. A [locked](#slot-lock-and-presence) slot still refuses changes even when it's marked. The setting is off by default, so existing setups work as before.

**Prompts and resources.** OpenVP also offers whole jobs as MCP prompts (in Claude Code they appear as slash commands). For rooms: `diagnose_room` (someone says it doesn't work), `morning_review` (are the rooms ready for today?), `commission_room` (what is missing before handover), `investigate_overnight` (what went wrong while nobody watched) and `write_room_check`. For testing: `smoke_test_slot`, `regression_check`, `test_button`, `investigate_failure`, `write_test_suite` (explore a program and write a saved [test suite](#test-suites) for it), `test_failure_handling` (make a device misbehave and check the program copes), `walk_the_panel` (visit every page and subpage of the loaded panel project, touch every control as a person would, skipping dangerous ones and putting state back, and report per page what works, has no feedback or does nothing, with suggested fixes) and `panel_test_plan` (read the panel and its wiring and propose a page-by-page test suite without pressing anything). Each returns a short plan that names the tools to use. See [docs/mcp-testing.md](docs/mcp-testing.md). Read-only resources a client can attach to a conversation: `openvp://guide` (how the tools fit together), `openvp://alerts`, `openvp://slots`, and per slot `openvp://slot/{n}`, `/log`, `/signals`, `/controls` and `/exceptions`; `openvp://slot/{n}/panels` (the panel projects loaded, by IP ID, with their pages and joins) and `openvp://slot/{n}/panel/{ipId}` (one panel project as text: every page and control by its label, with what it shows now). They show what the matching tools show, with the same permissions and slot limits. A client that can subscribe is [told of new alerts and exceptions](docs/wait-for-event.md).

**Sign-in and permissions** are the same as the [REST API](#rest-api). Each tool checks what its REST twin needs: reading needs View, pressing needs Signal, start and stop need Operate, loading and `check_compatibility` need LoadProgram, and so on. A read-only [API token](#api-tokens) can look but not press; a token limited to some slots sees only those. Everything an assistant changes is in the activity feed and the audit log like any other change, and presses, starts, stops, restarts, uploads and URL loads are marked `(MCP)`. Pages on other sites can't call `/mcp`. To turn it off: `OpenVP:McpEnabled=false`.

**Many sites.** To reach OpenVPs in many buildings from one address, run an **OpenVP Hub** (`openvp hub`) and connect each OpenVP to it on its Hub page (`/hub.html`). Each site opens the connection itself, every tool takes the `site` it is for, a new site is read-only until someone there allows more, and only slots ticked **Allow AI testing (MCP)** can be changed. See **[docs/hub.md](docs/hub.md)**. The hub has four tools of its own: `list_sites`, `get_fleet_health` ([every room of every site](docs/fleet-health.md), worst first), `get_fleet_desk` (all [service desks](docs/service-desk.md) as one queue) and `fleet_run` ([one health read, room check or suite](docs/fleet-runs.md) at many sites; a site that is offline is unknown, never good).

For unit tests of the C# in a SIMPL# program, the assistant runs the project's own tests as usual (`dotnet test`). The MCP tools test the program running in OpenVP, from the panel's side.

### Debugger

Click **Open debugger** in the console (or go to `/debugger.html?slot=N`; add `&signal=NAME` to open it on a signal). It's laid out like the classic SIMPL Debugger:

- **Signal list** (left): every signal in the slot with its live value. Search, filter by type, and tick **T** to choose which signals go to the trace. Click a column header to sort.
- **Trace** (right): one row per change with time, signal, value and what caused it. **Stream** (F5) pauses and resumes it, **Clear** empties it, **Save…** writes it to a text file. You can trace all signals or only the ticked ones.
- **Display options**: time as absolute, relative or delta; analogs as decimal (`500d`), hex (`01F4h`) or percent; serials as ASCII with `\x0D`-style escapes, or hex.
- **Step-through** (for logic wave problems): turn on **⏸ Step** and the slot's logic pauses on every signal change, right after the new value is set and before anything wired to that signal reacts. **Next** (F10) lets that one change through and stops at the next; **Run** (F8) turns stepping off. Set **Break on** to *marked signals* and tick the **⏸** column (or press F9 on the selected signal) to pause only on the signals you care about; everything else runs through. The bar under the toolbar shows where it's paused, and that signal is highlighted in both lists. **Back** (F7) shows an earlier step: every signal's value as it was then (values that have changed since are dotted), with that change highlighted in both lists. The program itself stays paused where it is; logic can't be run backwards. **Next** walks forward through those steps to the live one, then carries on stepping the program. The history covers the steps this debugger window has seen. Forcing a signal while paused queues it until you step on. Stopping or unloading the slot releases the pause.
- **Forcing signals**: right-click a signal for Set / Clear / Pulse / Toggle (digital) or to enter a value, double-click a digital to toggle it, or use the **Force** bar at the bottom. Analog values can be typed as `500`, `1F4h` or `50%`, and serial values can include `\x0D`, `\r` or `\n`.
- **Zoning in**: rows glow when their signal changes; sort by *recently changed* or *most changes*, or show *active only*. Search takes several terms, `*` wildcards, `/regex/`, `d:` `a:` `s:` for type, `=1` / `>500` value tests and `-term` to exclude (the **?** next to the box lists them). Save sets of signals as **group tabs**, or switch to **tree** to see signals by device and module. In the trace, **follow** shows only the selected signal (or it and its neighbours), and **this burst only** shows one press and everything it caused.
- **Cause and effect**: each trace row says which symbol produced the change (**via**), and is indented by how many hops it is from the press, panel event or force that started it; rows from the same burst share a shade. Right-click a signal for **what drives this** / **what this drives**.
- **Waveform**: a logic-analyzer view of the ticked (**T**) signals under the panes. Wheel to zoom, drag to pan, click to set a marker and read Δt.
- **Paths** (`/paths.html?slot=N&signal=NAME`, or right-click → *Show paths from here*): a map of everything a signal can reach, one column per hop, with feedback loops drawn as magenta arcs. When the program runs, the route each change actually takes lights up and fades like a trail; signals that change again in the same burst get a ring and a count, and ones that oscillate turn red. Slow motion (¼×, 1/10×) and **Replay last burst** make fast bursts watchable. Double-click a digital to press it from the map. Works for SIMPL Windows and compiled programs (not SIMPL#). The API behind it is in [docs/debugger-paths.md](docs/debugger-paths.md).

- **Watches**: an expression over signals, such as `Room_On=1 && Proj_Power=0`, `Vol>50000` or `Src_Name contains "HDMI"`, with an optional `for 2s`. The server checks watches on every change, so they work with the debugger closed and are saved per slot (`debug.json` in the slot's folder). When one becomes true it appears in the **Watches** panel with its time, writes a Warning (with the values) to the slot log, and can pause stepping at that change. Digital signals are 1 or 0; analog values can be `500`, `1F4h` or `50%`; `contains`, `startswith` and `endswith` ignore case, `=` on text is exact; `and`, `or`, `not` and parentheses work; a signal on its own is true when it is high, non-zero or not empty; `[Name with spaces]` quotes a name. The parser is written by hand in `OpenVP.Core` (`SignalExpression`) and evaluates nothing as code; a malformed expression is refused with a message that says where.
- **Conditional breakpoints**: **Conditions** next to *Break on* takes the same expressions (`Vol > 500`, `Err contains "ERR"`). The program pauses at a change to a signal the expression reads when the expression is true at that step, and the paused bar says which condition stopped it.
- **Bookmarks and notes**: star signals (the ★ column, `S`; they are in the **★ Starred** tab) and add a note to any signal (`N`). They are saved on the server per *program name* (`data/bookmarks/`), so they survive reloads, a move to another slot and a restart. A note shows after the signal name and in its tooltip.
- **Traces**: **Traces** saves the shown trace under a name (up to 50 per slot, in `data/traces/`), exports it as CSV or JSON with every field (time, signal, kind, value, source, symbol, cause, depth, chain), imports such a file back, shows a saved trace in the Trace pane, and compares two saved traces side by side: signals are lined up by value (so one extra change doesn't shift the rest) and times are measured from each trace's first change; the report lists changes only one trace has, steps with a different value, and timing differences beyond a tolerance (50 ms by default). Typical use: before and after a program edit.
- **Waveform**: analog signals draw as a stepped line graph on a 0-65535 scale with a percent axis, and serial signals as markers labelled with the new text.
- **Why is it this value?** (right-click, or `Y`): walks back from a signal through the changes that caused it, using the program's wiring and the slot's recent trace (kept while a debugger window is open, the last 20,000 changes), to the input, force, timer or start-up behind it, and writes it out with times: *fb is 1 because fb went high at 10:02:03.120 (driven by AND S21), because mid went high ..., because press was pressed at 10:02:03.118 on IP ID 03 from panel 192.168.1.20*. Works for `.smw` and `.lpz` programs. For SIMPL# it says what is known: the join, when it was set, whether by the program or a device, and from which address.
- **Never changed**: lists signals that have not changed since the program started or since a **Reset**, to find logic nothing uses. It tracks only while switched on, so it costs nothing otherwise.
- **Alerts**: with **Detect races and oscillation** on, a signal that changes more than N times in one burst (default 6; SIMPL# programs have no bursts) or a digital signal that flips N times in M ms (default 20 in 1000 ms) writes a Warning to the slot log, shows a ⚠ badge on the debugger and on the slot's tile on the Status board, and is listed under **Alerts**. Thresholds are per slot. It is off by default, because it needs every change traced.

- **Source** panel: the variables of a running SIMPL# program or compiled SIMPL+ module, and which source line last set a signal you choose, without stopping it. There are no line breakpoints; those take a .NET debugger. See [docs/source-view.md](docs/source-view.md).
- **Logpoints**: attach a log line with live values to a running program, without recompiling or stopping it. See [docs/logpoints.md](docs/logpoints.md).
- **Follow one press**: the logic, what went to the devices, their answers and what changed on the panel, as one diagram. What is only known from its timing is marked *likely*. See [docs/press-timeline.md](docs/press-timeline.md).
- **An AI assistant can step too.** The window shows who holds the slot, with a **Take over** button, and the program runs again by itself when the assistant goes quiet. See [docs/mcp-stepping.md](docs/mcp-stepping.md).

A slot pays for none of this unless it is switched on: with no watch, condition, detector, tracking or open debugger, `ProgramSlot.TraceWanted` stays false and the runtimes take the untraced path.

Each window shows only its own slot, so you can open one per slot and two people can debug two programs on the same processor at once. For SIMPL# slots the signals are device joins, named like `IPID03.out.d1` (panel press) and `IPID03.in.s5` (feedback).

### Coverage

Coverage answers *"which parts of this program did my testing never exercise?"*. Start it on a slot, test the program (by hand on a panel, with the MCP tools, or by replaying a [recording](#record-and-replay)), then read the report:

- **Summary**: the share of signals that changed, of buttons, sliders and text fields on the [generated panel](#generated-panel) that were pressed or set, of feedback that changed, and of digitals seen both high and low.
- **Never pressed**: each control nobody pressed or set, with the id to pass to `press_button` or `set_value`.
- **Feedback never changed** and **signals never changed**, and **digitals one way** (went high but never low, or the reverse).
- **SIMPL Windows programs** (`.smw`, `.lpz`): each logic symbol counts as *evaluated* once one of its inputs changed, and as covered once one of its outputs changed. The report lists symbols that never ran and symbols that ran but never changed an output, grouped by the folder or macro they sit in, with their inputs, what drives each input, and the panel controls upstream to press to reach them. It also lists inputs to the logic that nothing ever drove. Symbols with only constant inputs act once at program start and aren't counted.
- **SIMPL# programs**: coverage is per signal and panel join, not per line of code. OpenVP only knows the joins the program or a panel has used, so a join nobody has touched yet isn't listed.

Counters per signal: changes, writes, first and last change time, high and low seen, and how many different values an analog or serial took (up to 64). Coverage listens to the same change stream as the debugger, so it costs nothing while off and about what an open debugger costs while on. It keeps counting across a program restart (the report says so); start again with *reset* for a clean count.

From an AI assistant: `start_coverage`, `get_coverage` (filter with `section`, `search` and `max`) and `stop_coverage`. Over REST: see `/api/slots/{n}/coverage` in the [REST API](#rest-api) table. Starting and stopping need the Signal permission and are refused on a [locked](#slot-lock-and-presence) slot; reading needs View.

### Log

The console's **Log** (and the same log on its own page, `/log.html?slot=N`) has a button per level (Error, Warning, Notice, Info) that shows how many lines there are and hides or shows them, a search box, colour by level, **Pause**, **Copy** and **Download** (the lines shown). Signal names, SIMPL# join names (`IPID03.out.d1`), IP IDs, slot numbers and file paths in a line are links: a signal opens that slot's debugger with the search set, the row selected and scrolled into view (a debugger window already open for the slot, named `openvp-debugger-N`, is told by `postMessage`; otherwise the page opens with `?signal=NAME`); an IP ID jumps to the IP table, a slot number selects the slot, `\USER\...` and `\NVRAM\...` paths show that folder in Files, and other paths are copied. The slot's last 1,000 lines are loaded; the page keeps 2,000.

**SIMPL# exceptions.** When a SIMPL# program throws and nothing catches it (in an event handler, a `CTimer`, a `CrestronThread` or `CrestronInvoke`), the log gets an Error with the exception's type, message and what was running, and an expandable entry holding the full stack trace. The slot also keeps the last 100 in an **Exceptions** list (under the log, and a tab on the full-page log) with the stack frames. Frames show file and line when the program's `.pdb` is found: OpenVP copies the `.pdb` along when loading a `.dll` (or a `.pdb` next to a `.cpz`; one inside the `.cpz` is extracted with it) and loads it with the assembly. It has to be a portable PDB, which is what `dotnet build` writes; the old Windows (full) PDB format can't be read, and the log says so.

**SIMPL+ source view.** **SIMPL+ source ↗** (on the console's Log section, the full-page log and the debugger; `splus.html?slot=N`) lists the program's compiled SIMPL+ modules and shows the source with a small built-in highlighter (keywords, types, `#` directives, events, strings, comments, numbers) and line numbers. The source is looked for in two places: next to the program (pick the `.usp` files along with it when you load it; `.usl`, `.inc` and `.h` includes too) and in the source archive inside a compiled `.lpz`. A compiled module is matched to its `.usp` by name (`S2_Volume.dll` to `Volume.usp`). A stack frame in the Exceptions list that points into one of those files is a link to that line (`splus.html?slot=N&file=Volume.usp&line=42`; a line number in the page is a link too). `GET /api/slots/{n}/splus` lists modules and files and `GET /api/slots/{n}/splus/source?name=Volume.usp` returns one file; both need **View**, like the program files download, only ever serve files from that list (a name, never a path, up to 1 MB, no links), and are not on the internet tunnel port. The highlighter has unit tests (`tests/js/splus.test.js`).

**Support bundle.** **Support bundle…** on the Log section (or in the palette) downloads a zip of the slot's log (text and JSON), the recent trace if a debugger was open on the slot, the compatibility report, program summary, metrics snapshot, slot settings, activity for the slot, exceptions, watches and monitor settings, and the OpenVP version, OS and .NET. It never contains the access key, and leaves out the program binaries, NVRAM and User files unless you tick **Include the program files**.

**Log history.** The log is also kept on disk (`data/logs`, 30 days or 200 MB by default). **Full page → History** searches it across restarts, and **What's noisy** counts messages that differ only in their numbers. Whatever a program prints, passwords included, is then on disk too; `OpenVP:LogStore=false` keeps the log in memory only. See [docs/persistent-log.md](docs/persistent-log.md).

**Find a signal in all slots.** The box in the top bar (`F`, and the command palette) finds signals by name across every loaded slot and opens that slot's debugger on the one you pick.

### Metrics

Click **Metrics ↗** in the console header (or go to `/metrics.html`) for a live view that refreshes every second:

- **CPU, memory, threads and thread pool** for the OpenVP process, each with a five-minute graph.
- **Per slot:** events per second, how busy the slot thread is, events waiting in its queue, what it's running right now, the longest single event so far, and how many timers, threads and background jobs the program has.
- **Problems** are listed at the top:
  - **Stuck:** the slot thread has been inside one event for 5 s or more. Nothing else in that slot can run until it returns. The event is named, for example `CTimer ControlSystem.OnPoll`.
  - **Orphaned thread:** a thread a program started (`CrestronThread`, SIMPL+ Function Main) is still running after that program was unloaded or replaced.
  - **Long-running background work:** a `CrestronInvoke` callback or SIMPL+ event handler has been running for 30 s or more.
  - **Backlog:** 1000 or more events are queued for a slot, or background work is waiting for thread-pool threads.

The same numbers are available from the slot console: `cpuload`, `ramfree`, `taskstat` (threads and what the slot thread is doing) and `metrics` (all of it). From scripts, use `GET /api/metrics` or the `/ws/metrics` WebSocket. The page's **History** and **Uptime** tabs are described in [Uptime and history](#uptime-and-history).

### Alerts

**Monitor → Alerts** in the console's top bar (or `/alerts.html`) turns events into notifications. A badge on the **Monitor** menu and the Alerts item counts what is wrong now. The engine is in `OpenVP.Core.Alerts` (`AlertEngine`) with unit tests; sending happens on other threads, each channel with its own bounded queue (100), so a slow mail server never holds up a program or another channel.

**Events** it raises alerts for:

| Kind | When | Severity |
|---|---|---|
| `slot.fault` | A slot goes to Error (a fault, or a program that failed to start); clears when the slot leaves Error | Critical |
| `slot.stuck` | The slot thread has been inside one event for 5 s or more (the Metrics page's "Stuck") | Critical |
| `slot.backlog` | 1000 or more events queued for a slot; clears below 500 | Warning |
| `crash.restart` / `crash.giveup` | The [crash policy](#autostart-and-crash-policy) restarted a program, or left it stopped (clears when it runs again) | Warning / Critical |
| `crash.fallback` | A slot went back to its [known-good version](docs/last-known-good.md), or couldn't; stays until acknowledged or another program is loaded | Warning |
| `device.offline` | A panel or device that was online has been offline for more than N seconds (default 60) in a running slot; clears when it comes back | Warning |
| `device.silent` | A [watched device](docs/device-watch.md) stopped answering the program | Warning (settable per watch) |
| `oscillation` | The [oscillation detector](#debugger) fired | Warning |
| `watch` | A [watch expression](#debugger) became true | Warning |
| `restore.failed` | A program couldn't be brought back at start-up | Critical |
| `tunnel.stopped` | The internet tunnel stopped by itself (not when you turn it off) | Warning |
| `disk.low` | Less than 1000 MB (settable) free on the drive of the data folder; Critical below a quarter of that | Warning |
| `threshold` | A [threshold](#thresholds) was crossed | Warning / Critical |
| `backup.failed` | A [backup](#backups-and-export) couldn't be written; clears with the next good backup | Critical |
| `schedule.failed` | A [scheduled action](#schedules) failed; clears with that schedule's next good run | Warning |
| `check.failed` · `ticket.open` | A [room check](docs/room-checks.md) failed · a room keeps failing and has a [ticket](docs/tickets.md) | Warning |
| `device.fault` · `problem.reported` | A device reported an [error](docs/error-codes.md) · somebody [reported a problem](docs/problem-reports.md) | As the error table says / Warning |
| `early.warning` | Something is clearly [worse than usual](docs/early-warnings.md) | Warning |
| `workaround` · `selfheal.stopped` | A room runs with a [workaround](docs/workarounds.md) · OpenVP [stopped fixing](docs/self-healing.md) a room by itself | Warning · see its page |
| `power.owed` | A device was [switched off](docs/power-cycle.md) and couldn't be switched on again | Critical |
| `care.overdue` · `wear.limit` · `warranty.ending` | A [care task](docs/care-tasks.md) is overdue · a device reached its [service life](docs/history-and-wear.md) · a [warranty](docs/asset-records.md) ends | Warning |

**Channels.** Add as many as you like, each with a **Test** button that sends one message, once, and shows what happened:

- **Email (SMTP):** server, port, security (STARTTLS, implicit TLS or none), optional user name and password, from, and one or more recipients. Each message has a plain-text and an HTML part. Sent with [MailKit](https://github.com/jstedfast/MailKit) 4.13.0 (MIT; it brings MimeKit and BouncyCastle.Cryptography, both MIT).
- **Microsoft Teams:** an incoming webhook address (a Workflows "Post to a channel when a webhook request is received" webhook, or a classic Incoming Webhook connector). It gets an Adaptive Card: a coloured title bar, the message, a table of facts and an "Open console" button.
- **Slack:** an incoming webhook address. It gets Block Kit blocks (header, message, fields, context, button) in an attachment with a colour bar.
- **ntfy:** a server (default `https://ntfy.sh`), a topic and an optional access token. Published as JSON with a priority (critical is 5), emoji tags and a click link.
- **Generic webhook:** a JSON `POST` with `event` (`alert.raised`, `alert.reminder`, `alert.resolved`, `alert.test` or `report`), `kind`, `severity`, `slot`, `room`, `program`, `title`, `message`, `count` and `facts`, signed exactly like [outgoing webhooks](#webhooks) (`X-OpenVP-Timestamp`, `X-OpenVP-Signature`). It uses the same sender, so retries behave the same: a request that gets no answer in 15 s, fails to connect, or is answered 5xx, 408 or 429 is tried again after 1 s, 5 s and 30 s.
- **Desktop:** the stream behind desktop and browser notifications (below). One exists out of the box.

Passwords, tokens, signing secrets and the Teams and Slack addresses (the address is the credential) are kept in `data/integrations/secrets.json` like the MQTT password (DPAPI on Windows, an owner-only file elsewhere) and never sent back by the API or page; the settings are in `data/alerts/config.json`.

**Rules** say which alerts go to which channels. A rule lists alert kinds and slots (empty means all), a minimum severity, its channels, optional **quiet hours** (local time, may wrap midnight; Critical alerts can still go out), its own repeat time, and whether to send a message when the alert clears. An alert goes once to every channel named by every rule it matches. A new install has one rule: Warning and worse to the desktop.

**De-duplication and rate limiting.** The same alert (the same key, such as `slot.stuck:3`) is sent at most once per **15 minutes** per rule (changeable globally and per rule; 0 sends every time). This also holds across an alert that clears and comes back, so a flapping signal can't flood a channel. An alert that gets worse (Warning to Critical) is sent at once. One-off events (a watch firing) inside the window are grouped into one history entry with a count. When an alert clears, a **resolved** message goes to the channels that heard about it, and only to those.

**History and acknowledge/mute.** The Alerts tab lists what is happening now and the last 500 alerts (`data/alerts/state.json`), each with every channel's delivery status: `sent`, `failed` (with the reason and number of tries), `queued`, or `suppressed` (with why: repeat limit, quiet hours, muted, acknowledged). **Acknowledge** stops repeat messages for an alert that is going on (the resolved message still goes and the tray stops counting it). **Mute…** silences that alert and later ones with the same key for 1 hour to 7 days, or until unmuted. What was active when OpenVP stopped starts the next run as ended; the sources check again.

**Desktop notifications.** The server streams alerts at `GET /api/alerts/stream` (server-sent events: `status` with the counts and colour, then an `alert` event for each raise, resolve and test; a keep-alive comment every 15 s). In the **desktop app** the main process listens (`desktop/alerts-stream.js`, so it works even when the window is closed to the tray and nothing is added to `preload.js`) and shows native notifications (Critical ones stay until dismissed where the OS allows; clicking one opens the Alerts page). A **tray icon** shows the status colour (green all clear, amber warnings, red critical, grey when the server can't be reached) with a menu: Open console, Alerts, Metrics, Show desktop notifications, **Keep running in the tray when the window is closed** (off by default; otherwise closing the window quits as before) and Quit. These two settings are kept in `desktop.json` in the app's data folder. In a **browser**, tick *Show browser notifications* on the Alerts tab to use the Web Notifications API: the browser asks permission once, and notifications show only while a console page is open in that browser.

### Uptime and history

OpenVP records state changes in `data/history/uptime-yyyyMMdd.jsonl` (one file per UTC day, one JSON line per event, each day starting with a checkpoint of every state, 90 days kept; a heartbeat each minute shows OpenVP was running). It records each slot's state, each device's online/offline, and OpenVP starting and stopping. The **Uptime** tab of the Metrics page (`/metrics.html#uptime`) shows availability for 24 hours, 7, 30 or 90 days with a timeline bar for each slot and device (point at a segment for its time and percentage), the time down and the number of drops.

- A slot is **up** while Running and **down** while it holds a program that isn't running (stopped, faulted, or OpenVP itself not running, from the last heartbeat to the next start). Empty slots aren't counted.
- A panel or device is **up** while connected and **down** while registered and not connected, only while its slot is running. A device that has never connected since OpenVP started isn't counted until it first does.
- Time before OpenVP began recording isn't counted; the page says since when it has data.

**Offline heat map** (same tab): a row for each device that dropped and a column for each hour of the day (all days of the range added up) or each day, in your browser's time zone; the cell colour is the minutes offline, and hovering gives the device, the hour or day, the minutes and the drops. That shows which panels drop and when (for example every day around 14:00).

**Metrics history** (the **History** tab, `/metrics.html#history`): the live once-a-second path is unchanged. A second sampler also keeps the last 5 minutes second by second in memory, **1-minute averages for 7 days** and **15-minute averages for 90 days** on disk as compact JSON lines (`data/history/metrics-1m-yyyyMMdd.jsonl`, `metrics-15m-yyyyMM.jsonl`, UTC). No database is used (a plain-file ring was enough, so there is no SQLite package). Each point holds the average and the highest value, so a short spike isn't averaged away (shown as the faint line). A range picker (5 min, 1 h, 24 h, 7 d, 30 d, 90 d) drives graphs of CPU, memory, slot busy percent, queue length, events per second, longest event and devices offline, with a slot picker for the per-slot graphs, a read-out when you point at a graph, and your [threshold](#thresholds) levels as dashed lines. Ranges up to 7 days use the 1-minute points, longer ones the 15-minute points, and more than 600 points are merged into wider steps. Files older than the retention are deleted. All of this (alerts, history, thresholds, reports) is switched off with `OpenVP:Alerts=false`.

### Thresholds

**Thresholds** (Alerts tab) raise an alert when a number stays at or above a **warning** or **critical** level for N seconds, and end it when the number has stayed below for 5 seconds (so a value hovering at the line doesn't flap). Measures: process CPU %, memory MB, slot thread busy % (each slot, or one), events waiting for a slot, longest event running now (ms; the event the slot thread is in at this moment, so a handler that never returns keeps climbing), events per second, and devices offline (all, or one slot's). Each has a warning and a critical level (either may be left empty). A threshold alert is kind `threshold` and goes out through your rules, with the usual de-duplication and a resolved message. The levels are drawn on the History graphs.

### Reports

A **health report** covers the last 24 hours (daily) or 7 days (weekly) and says, per slot: uptime %, crashes and restarts (from the Activity feed), alerts raised; then the most frequent events, devices that dropped (drops and time offline), peak CPU and memory, and programs loaded or changed (from the Activity feed). On the **Reports** tab choose daily or weekly, the time (this computer's time) and the channels. It goes out once per scheduled time; one missed while OpenVP was off goes out when it starts; turning it on doesn't send for a time already past. Email gets the report as a self-contained HTML page; Teams, Slack, ntfy and webhooks get a short summary (a webhook also gets the HTML). **Send report now** sends it through the ticked channels, **View report** opens the HTML page and **Download HTML** saves it. Sent reports appear in the alert history.

### Integrations

**Tools → Integrations** in the console's top bar (or `/integrations.html`) connects slots to other systems. It has a tab for each of MQTT, Webhooks, OSC, Art-Net and Prometheus, each showing its status (connected or error, when the last message went, counts) and a form to set it up. Signals are chosen from a picker that lists what the slot's loaded program has, the same list the debugger uses. Connection settings (broker, ports) are for all of OpenVP and are saved in `data/integrations/global.json`; which signals a slot uses, and its outgoing webhooks, are saved with the slot in `data/programNN/devices/integrations.json`, so snapshots and roll backs include them. Each change is written to the [Activity](#console-features) feed.

None of these can slow a program down. A slot listens for changes only to the signals you chose (a slot with no integrations is not traced at all), the listener only copies the change into a bounded queue, and the network work happens on other threads. If a broker, a webhook endpoint or an OSC target can't keep up, the oldest changes are dropped and counted, and the program carries on.

#### Bitfocus Companion

`tools/companion-module-openvp` is a [Companion](https://bitfocus.io/companion) module (Companion 3.x module format, MIT). It connects to the server's REST API and `/ws/trace` stream with an [API token](#api-tokens) as a Bearer token (scope `operator` is enough to press and set; `read-only` shows feedback only) and offers actions (press, release and pulse a digital signal, set analog, send serial, start/stop/restart a slot), feedbacks (digital signal high, analog compare, slot running or in a state) and variables (slot state and program, and the signals you list). The message building and parsing have node tests (`npm test` in that folder). It has been checked against a real OpenVP server with a script, but **not run inside Companion**; nothing is published. See its README.

#### MQTT bridge

Connects to a broker (host, port, TLS, user name and password, client id, base topic) and publishes the signals you choose. The client is [MQTTnet](https://github.com/dotnet/MQTTnet) 4.3.7.1207 (MIT, no other dependencies).

| Topic | |
|---|---|
| `<base>/status` | `online`, or `offline` (the broker publishes it if OpenVP disappears; OpenVP publishes it itself when it stops cleanly). Retained |
| `<base>/slotNN/state` | `running`, `stopped`, `loaded`, `empty` or `error`. Retained |
| `<base>/slotNN/<signal>` | The signal's value, published whenever it changes (and again after a reconnect or when the program starts). Retained. Digital is `1` or `0`, analog a number 0-65535, serial the text |
| `<base>/slotNN/<signal>/set` | Write here to set the signal (only for signals with **Set** ticked) |

The base topic defaults to `openvp/<computer name>`. In a topic a signal's name keeps letters, digits and `_ . -`; every other character becomes `_` (and a clash gets `_2`, `_3`). What `/set` accepts: a digital signal `1`, `0`, `true`, `false`, `on`, `off` or `pulse` (high then low); an analog signal a number (clamped to 0-65535) or a percentage like `50%`; a serial signal any text. Retained messages on a `/set` topic are ignored, so a stale command isn't replayed at every reconnect.

```bash
mosquitto_sub -h broker -t 'openvp/mypc/#' -v
mosquitto_pub -h broker -t 'openvp/mypc/slot01/Room_On/set' -m 1
mosquitto_pub -h broker -t 'openvp/mypc/slot01/Volume/set' -m '50%'
```

**Home Assistant.** Turn on *Home Assistant discovery* and tick **Home Assistant** on a signal, and OpenVP publishes a retained discovery message to `homeassistant/<component>/openvp_<host>/slotNN_<signal>/config`: a **switch** for a digital signal (a binary sensor if it can't be set), a **number** (0-65535) for an analog one (a sensor if it can't be set) and a **sensor** with the text for a serial one. They are grouped under one device per slot and use `<base>/status` for availability. Un-ticking a signal removes its entity.

The password is kept apart from the other settings, in `data/integrations/secrets.json`: encrypted with Windows DPAPI for your user on Windows, and elsewhere stored as it is in a file readable only by its owner (like `apikey.txt`). The API and the page never send it back; a settings request that leaves `password` out keeps it.

#### Webhooks

*Outgoing.* A webhook fires when its signal changes, or when its condition becomes true. A condition uses the watch language of [debugger watches](#debugger) (`Room_On=1 && Proj_Power=0 for 2s`) and fires once each time it turns true. OpenVP sends `POST` with a JSON body:

```json
{"event":"signal.change","time":"2025-03-04T10:15:30.1234567+00:00","slot":1,"room":"SLOT01","program":"Boardroom","webhook":"Lights",
 "signal":"Room_On","kind":"digital","value":true}
```

A condition sends `"event":"expression.true"`, `"expression"` and `"values"` (the signals it reads) instead. Headers you add are sent too. With a signing secret, each request has `X-OpenVP-Timestamp` (Unix seconds) and `X-OpenVP-Signature: sha256=<hex>`, the HMAC-SHA256 of `timestamp + "." + body` with your secret as the key, so the receiver can check who sent it and reject old requests. `X-OpenVP-Event` and `X-OpenVP-Delivery` (a running number) are sent as well. A request that gets no answer in 10 s, fails to connect, or is answered 5xx, 408 or 429 is tried again after 1 s, 5 s and 30 s; any other answer is final. Each webhook has its own queue of 200, so a dead endpoint only delays itself. The **Delivery log** (and `GET /api/webhooks/deliveries`) lists the last 500 deliveries with result, tries and time, and **Test** sends a sample event once.

*Incoming.* `POST /hooks/<token>` sets a signal in one slot:

```bash
curl -X POST http://host:8080/hooks/TOKEN -d '{"signal":"Room_On","value":1}'
curl -X POST http://host:8080/hooks/TOKEN -d '{"pulse":"Doorbell"}'
```

`value` is a number, `true`/`false` or text, read like MQTT's `/set`. Make a hook in the page (or `POST /api/hooks`); it has a label, a slot, and optionally a list of signals it may set (the rest get 403). The token is 192 random bits. It works **without the access key**, because the token is the credential, so treat the address like a password. It is for one slot only (a `slot` in the body is ignored), can be switched off or revoked (it stops working at once), and is **not available through the internet tunnel**. Limits: 20 requests per second per token (a burst of 40) answered `429` with `Retry-After`, a 4 KB body, and 10 wrong tokens a minute per address before that address gets `429` for the rest of the minute. Hooks are kept in `data/integrations/hooks.json` (owner-only, and not in snapshots, so rolling back never brings a revoked token back).

#### REST per signal

For scripts, one URL per signal (same access key as the rest of the API; the name must be URL-encoded):

```bash
KEY=$(cat data/apikey.txt)
curl -H "Authorization: Bearer $KEY" http://host:8080/api/slots/1/signals/Room_On
# {"slot":1,"name":"Room_On","kind":"digital","value":true}
curl -X PUT  -H "Authorization: Bearer $KEY" http://host:8080/api/slots/1/signals/Volume -d '50%'
curl -X PUT  -H "Authorization: Bearer $KEY" http://host:8080/api/slots/1/signals/Source_Name -d '"HDMI 1"'
curl -X PUT  -H "Authorization: Bearer $KEY" http://host:8080/api/slots/1/signals/Room_On -d '{"value":1}'
curl -X POST -H "Authorization: Bearer $KEY" http://host:8080/api/slots/1/signals/Doorbell/pulse
curl -N      -H "Authorization: Bearer $KEY" http://host:8080/api/slots/1/signals/Volume/stream
```

`PUT` takes `1`, `true`, `"text"`, `{"value": ...}`, or plain text such as `50%` and `pulse`. The stream is [server-sent events](https://html.spec.whatwg.org/multipage/server-sent-events.html): first an `event: value` with the current value, then an `event: change` for each change, each `data:` a JSON `{"slot","name","kind","value","time"}`, with a `: keepalive` comment every 15 s. At most 100 streams are open at once.

#### OSC

Open Sound Control over UDP. In **Listen on UDP port** (0 is off, the default) OpenVP receives `/openvp/slotNN/<signal> <value>` and sets the signals that slot ticks **Receive** (nothing else can be set from OSC). A digital signal takes an int (non-zero is high), a float (above 0.5 is high), `T` or `F`, or no value at all or `/pulse` on the end of the address to pulse it. An analog signal takes an int 0-65535, or a float from 0 to 1 as a fraction of full scale (so TouchOSC faders work). A serial signal takes a string. In **Send to** (host and port) each change of a signal ticked **Send** goes out as one message to the same address: digital and analog as an int, serial as a string. The encoder and decoder (`OscCodec`, in `OpenVP.Core`) follow the OSC 1.0 specification, including bundles, and are tested against its example bytes. OSC has no authentication: only listen on a network you trust.

#### Art-Net

Maps analog signals to DMX channels. Each mapping has a universe (0-32767, the 15-bit port address), a channel (1-512) and a width: **8-bit** scales 0-65535 to 0-255, **16-bit** puts the high byte on the channel and the low byte on the next. A digital signal is 0 or 255. OpenVP sends one ArtDMX packet per universe in use at **Frames per second** (1-44, default 30), steadily, whether or not anything changed, to a node's address or a broadcast address. With **Also receive ArtDMX**, OpenVP listens on UDP 6454 and sets signals whose mapping ticks **Receive** when their channel changes (a byte `b` is `b * 257`). `ArtNetCodec` follows the Art-Net 4 ArtDMX layout and is tested against its bytes. Art-Net has no authentication either.

#### Prometheus and Grafana

`GET /metrics` returns the [Prometheus text format](https://prometheus.io/docs/instrumenting/exposition_formats/). It needs a credential (the access key or a token as `Authorization: Bearer ...`, any signed-in user, or no login from this computer), unless you set `OpenVP:MetricsPublic=true`; it is **never** served on the internet tunnel's port. It has:

| Metric | |
|---|---|
| `openvp_process_cpu_percent`, `_resident_memory_bytes`, `_private_memory_bytes`, `_managed_heap_bytes`, `_threads`; `openvp_threadpool_*`; `openvp_gc_collections_total{generation}`; `openvp_uptime_seconds`; `openvp_info{version}` | The OpenVP process |
| `openvp_slot_info{slot,room,name,program,kind}`, `openvp_slot_state{slot,state}`, `openvp_slot_running{slot}` | What each slot holds and whether it runs |
| `openvp_slot_events_per_second`, `_events_total`, `_busy_percent`, `_queue_depth`, `_longest_event_seconds`, `_current_event_seconds`, `_timers`, `_stuck`, `_warnings`, `_alerts` (all `{slot}`) | How busy a slot is, and its problems |
| `openvp_slot_devices`, `_devices_online`, `_panel_connections` (`{slot}`); `openvp_devices_online`, `openvp_panel_connections` | Devices and panel connections |
| `openvp_slot_crashes_total`, `openvp_slot_restarts_total` (`{slot}`); `openvp_alerts` | Crash policy activity and alerts |
| `openvp_mqtt_connected`, `openvp_mqtt_messages_{published,received,dropped}_total`; `openvp_webhook_deliveries_total{result}`, `_dropped_total`, `_pending`; `openvp_osc_messages_{received,sent}_total`; `openvp_artnet_packets_{sent,received}_total` | The integrations |

To scrape it, add to `prometheus.yml`:

```yaml
scrape_configs:
  - job_name: openvp
    scrape_interval: 15s
    metrics_path: /metrics
    static_configs:
      - targets: ["openvp-host:8080"]
    authorization:
      credentials_file: /etc/prometheus/openvp.key   # the access key; leave out with OpenVP:MetricsPublic=true
```

The Grafana dashboard is [`tools/grafana/openvp-dashboard.json`](tools/grafana/openvp-dashboard.json): in Grafana choose Dashboards, New, Import, upload it and pick your Prometheus data source. It shows slots running, devices online, alerts, CPU and memory, a table of slots, per-slot events per second, busy percent, queue depth, devices, crashes and restarts, and the MQTT, webhook, OSC and Art-Net counters, with `job`, `instance` and `slot` variables.

### Telnet and SSH console

A text console that behaves like a processor's, reachable over **telnet (port 41795)** and **SSH (port 22)**. Both are **off by default**. Turn them on with `OpenVP:TelnetEnabled=true` and `OpenVP:SshEnabled=true` (ports `OpenVP:TelnetPort`, default 41795, and `OpenVP:SshPort`, default 22; on Linux and macOS a port below 1024 needs privileges, so the log says so if it can't listen). **When enabled a listener binds to all interfaces and the log says so** (`Telnet console listening on all interfaces, port 41795`).

```
telnet host 41795        # Password: the OpenVP access key
ssh admin@host           # any user name; the password is the access key
ssh admin@host ver       # one command, no shell
```

- **Login.** With no users, the password is the OpenVP [access key](#security) and the user name is ignored. Once [users](#users-and-roles) exist, telnet asks for a **user name** and password (SSH takes them as the login), and the same roles and slot limits apply: a Viewer can look (`slots`, `ipt`, `signals`, `taskstat`), a Technician can also `startprog`/`stopprog`/`progreset`, a Programmer can `progload` and run a program's own commands, and a locked slot refuses `stopprog`, `progreset` and `progload`. The access key still works as the password with any user name (an Admin). The authenticator is a small interface (`IConsoleAuth`). Every console login, good or bad, goes in the [audit log](#audit-log). With neither a key nor a user the console doesn't start at all: it won't be open to anyone. SSH takes password logins only (no keys, no port forwarding, no subsystems).
- **Commands.** `help`, `ver`, `info`, `hostname`, `uptime`, `time`, `slots`, `ipt [-p:N]`, `progreset -p:N` (load the slot's program again and start it), `progload -p:N [-f:file]` (the slot's remembered program, or a file in its upload folder), `stopprog -p:N`, `startprog -p:N`, `cpuload`, `ramfree`, `taskstat` (`-p:N` for a slot), `progcomments -p:N`, `signals -p:N`, `use N`, `prog N command` and `exit`. Anything else is tried as a console command the program registered (`CrestronConsole.AddNewConsoleCommand`, `RunConsoleCommand`, as in the web console), in the slot named with `-p:N`, the one chosen with `use N`, or the first slot that has a command of that name. `help` lists the program's own commands too.
- **Limits.** At most 5 sessions at a time (`OpenVP:ConsoleMaxConnections`) and 3 from one address; idle sessions close after 15 minutes. **Wrong passwords are limited**: each wrong one waits 1.5 s, 3 wrong end the session, 5 wrong from one address in 5 minutes lock that address out for 5 minutes (even for the right password), and 30 from all addresses together lock everyone out for 5 minutes.
- **SSH library.** [FxSsh](https://github.com/Aimeast/FxSsh) (MIT, no dependencies) from NuGet. Its host key is made on first start and kept in `data/ssh_host_key.pem` (owner-only on Linux and macOS); keep the file so clients don't see host key warnings. Telnet is plain text and so are the passwords typed into it: use it on a trusted network, or use SSH.

### Discovery

**Discover** (Devices ↗, **Discover** tab; `POST /api/discovery`) scans the computer's own subnets for devices, **only when you click it**, gently: at most 48 connections at a time, half a second each, 30 seconds overall, and a /24 at most. It uses:

- **Crestron autodiscovery**: the UDP 41794 broadcast the IP table already uses (`ClientIdentifier`), which gives hostname, model, firmware and MAC from Crestron hardware.
- **mDNS / Bonjour**: a browse for common AV and network services (`_http._tcp`, `_airplay._tcp`, `_googlecast._tcp`, `_raop._tcp`, `_pjlink._tcp`, `_ndi._tcp`, Dante `_netaudio-*`, `_ssh._tcp`, ...), which gives names and services.
- **Ping and the ARP table**, then a quick **TCP connect** to the control ports 23, 80, 443, 41794, 41795, 1515 and 4352 (PJLink) on the hosts that answered.

Each result shows address, name, model and firmware (from Crestron replies), MAC (when known), open ports and how it was found. **Add as simulator target** makes a [network redirect](#network-redirects) from the device's address to a simulator (an existing one, or a new TCP simulator from a profile); **Use in network redirect** opens the redirect box with the address filled in. This computer is left out. A scan on a network with nothing to find ends in a few seconds. Where ping isn't allowed or multicast is blocked, the scan says so and uses what it can.

### openvp.local (mDNS)

OpenVP advertises itself over mDNS so phones and PCs on the LAN can find it: `http://openvp.local:8080` and `http://<hostname>.local:8080` resolve to this computer, and a service browser lists **"OpenVP on <hostname>"** as an `_http._tcp` service on the console's port. It is a small responder written for this one job (no extra package; the ready-made mDNS libraries on NuGet are old and pull in several dependencies). `OpenVP:Mdns` turns it on or off: the default is **on** when running from source or in the desktop app and **off inside a container** unless the container uses host networking (set `OpenVP__Mdns=true` with `--network host`; on a bridge network multicast doesn't reach the LAN). `OpenVP:MdnsName` changes `openvp` to another name. If multicast isn't available (no network, a sandbox, blocked by the firewall) it logs `mDNS is off: ...` and carries on; OpenVP is still reachable by IP address. It doesn't check whether another machine already uses the name `openvp.local`; use the host name if two OpenVP computers share a network. Windows may need the firewall to allow UDP 5353 the first time.

## Looking after live rooms

What OpenVP does for a room after the program is loaded: notice that something is wrong, help the person who is there, and keep a record.

> **Not proven in real rooms yet.** All of this has been tested with automated tests, test programs and simulated devices only. Restarting a device by its power has never been tried with a real outlet, and the ConnectWise ticket body is an example nobody has run. Try each feature in a room you can stand in before you rely on it.

A few rules hold everywhere. What nobody could test is *unknown*, never good. A [locked](#slot-lock-and-presence) slot is left alone. Anything that acts on a room by itself is off until a person switches it on, and shows in the activity feed.

### For the people in the room

- **Room help page by QR code.** A sticker opens a page for that one room: how it is, step-by-step help, and a way to report a problem, without signing in. See [docs/room-help.md](docs/room-help.md).
- **Report a problem.** One button, on a page or the touch panel, keeps what the room was doing, the faults OpenVP knew about and the minutes before. See [docs/problem-reports.md](docs/problem-reports.md).
- **What is wrong?** Choose "There's no picture" and OpenVP looks for the cause, shows its evidence and offers at most one fix, which a person has to agree to. It says so when it can't tell. See [docs/troubleshooter.md](docs/troubleshooter.md).
- **Route around it.** When a display, microphone or source stops answering, use the other one the room has, if an integrator confirmed it. See [docs/route-around.md](docs/route-around.md).
- **Start a room fresh.** One button turns everything off, restarts the program, waits for the devices and says whether the room is ready. See [docs/room-reset.md](docs/room-reset.md).
- **A phone as the touch panel.** When a touch panel goes offline, the room's page can offer the same CH5 panel on a phone. See [docs/backup-panel.md](docs/backup-panel.md).
- **Live help.** Somebody in the room lets support use its touch panels for a while, with a code they read out, and can end it at once. See [docs/live-help.md](docs/live-help.md).
- **How-to guide.** A short guide for guests, in the words of the panel's own buttons, with pictures. See [docs/room-guide.md](docs/room-guide.md).
- **Rate this room.** Good or Not good, without names; Not good makes a report. See [docs/room-ratings.md](docs/room-ratings.md).
- **Known issues.** What is broken, what to do meanwhile and when it will be fixed, on the room's own pages, so it isn't reported ten times. See [docs/known-issues.md](docs/known-issues.md).

### For contractors and integrators

**Know how the rooms are**

- **Room health.** A [test suite](#test-suites) kept in the slot as a *room check* runs at night and makes the room green, amber (nobody knows) or red. Quiet checks only look; full ones may press, keep to a quiet window and stop when someone touches a panel. See [docs/room-checks.md](docs/room-checks.md).
- **Room check templates.** Pick huddle room, boardroom, divisible room or classroom, and get a check made from the room model, with a list of what it doesn't test. See [docs/room-check-templates.md](docs/room-check-templates.md).
- **Room status and the morning message.** The same in everyday words, for a phone, a wall or your alert channels. See [docs/room-status.md](docs/room-status.md).
- **Next step and Check now.** What to do about each room that isn't OK, and a quick test after the repair. See [docs/next-step.md](docs/next-step.md).
- **Room model.** What a slot's signals mean, suggested by OpenVP and confirmed by a person. It is what lets OpenVP say "the display is on HDMI 2", and most features here build on it. See [docs/room-model.md](docs/room-model.md).
- **Watched devices.** An alert when a device stops answering the program. OpenVP only listens; it never sends anything itself. See [docs/device-watch.md](docs/device-watch.md).
- **Device error codes.** The errors devices already report, in plain words. PJLink class 1 is built in; other codes you enter from the manual. See [docs/error-codes.md](docs/error-codes.md).
- **Early warnings.** "Replies slowed from 40 ms to 900 ms", before it fails. See [docs/early-warnings.md](docs/early-warnings.md).
- **History and wear.** Uptime, hours on, power cycles and faults per device, with gaps shown as gaps. See [docs/history-and-wear.md](docs/history-and-wear.md).
- **Heads-up before a meeting.** From the room's calendar: tells you when a room with a problem is about to be used, and which rooms are free. See [docs/meetings.md](docs/meetings.md).
- **Setup audit.** Which rooms lack a backup, an alert that reaches somebody, or a nightly check. See [docs/setup-audit.md](docs/setup-audit.md).

**Fix them**

- **Service desk.** One queue of reports, tickets, red rooms and faults, with evidence and the playbook that fits. See [docs/service-desk.md](docs/service-desk.md).
- **Fix playbooks.** Step-by-step ways to fix a known fault, for the person in the room, the technician and the programmer, with your own [photos](docs/photos.md) and a [test picture](docs/test-picture.md) to tell display, cable and computer apart. See [docs/playbooks.md](docs/playbooks.md).
- **Fix memory.** "Seen 14 times on this model: 12 fixed by a power cycle", as plain counts. See [docs/fix-memory.md](docs/fix-memory.md).
- **AV or IT?** Compares a silent device with its neighbours, says which is likelier, and writes the message to IT. See [docs/network-check.md](docs/network-check.md).
- **Restart a stuck device** through a switched outlet, a network port or a relay that you set up, when a person confirms. See [docs/power-cycle.md](docs/power-cycle.md).
- **Run without it.** Modes you prepare for when a device breaks, or a [workaround on the spot](docs/workarounds.md). They end by themselves and keep the room from being called good. See [docs/run-without-it.md](docs/run-without-it.md).
- **Swap a device.** Points the program at a new address, can be undone, and says beforehand when the program itself has to change. See [docs/device-swap.md](docs/device-swap.md).
- **Self-healing with limits.** Works through a playbook by itself when an alert comes, only where a person allowed it, with a dry run first. See [docs/self-healing.md](docs/self-healing.md).
- **Tickets with evidence.** A room that keeps failing gets one ticket, through your alert channels or a signed webhook. See [docs/tickets.md](docs/tickets.md).

**Hand them over and keep them up**

- **Commissioning gate.** The list a room must complete before handover. OpenVP proves most of it; a person confirms the rest and signs. See [docs/commissioning.md](docs/commissioning.md).
- **Reports to sign.** Any run of a check or suite as one HTML file, with each step, the evidence and room for signatures. See [docs/evidence-reports.md](docs/evidence-reports.md).
- **Paperwork.** A handover pack and a monthly service report, made only from what was recorded; what nobody knows says so. See [docs/paperwork.md](docs/paperwork.md).
- **Asset records and care tasks.** What is installed, with firmware and warranty, and what has to be done again and again. See [docs/asset-records.md](docs/asset-records.md) and [docs/care-tasks.md](docs/care-tasks.md).
- **Site visit.** A technician's checklist on the phone that also works without a connection and ends in a report. See [docs/site-visits.md](docs/site-visits.md).
- **Access for a client's IT team.** They see their own rooms in plain words, and can change nothing. See [docs/client-access.md](docs/client-access.md).
- **Many sites.** The hub shows every room of every site, and all service desks as one queue. See [docs/fleet-health.md](docs/fleet-health.md).

### For programmers

- **Flight recorder.** Keeps the last five minutes of a slot in memory and saves them on a crash, an error, a watch or when you ask. Captures can hold passwords, so reading one needs the Programmer role. See [docs/flight-recorder.md](docs/flight-recorder.md).
- **Play a failure again.** A room check that failed at night runs again away from the room, with simulators that answer as the devices did, here or on your computer (`openvp repro`). See [docs/reproduce.md](docs/reproduce.md).
- **Triggers.** When an expression comes true, a program crashes or a device goes silent: save a capture or snapshot, write a note, or run a [script](docs/scripts.md). Off until you switch one on. See [docs/triggers.md](docs/triggers.md).
- **Log history, logpoints, source view and one press from finger to feedback**: see [Log](#log) and [Debugger](#debugger).
- **Which version broke it, and what does a new one do differently?** See [Versions and diff](#versions-and-diff).
- **Last known good and staged deploy**: see [Autostart and crash policy](#autostart-and-crash-policy) and [Push to other machines](#push-to-other-machines).
- **Before it goes to a room**: random tests, soak tests, a stability grade and what your suite misses, under [Test suites](#test-suites).

## Compatibility

Every time a program loads, anything in it OpenVP doesn't support yet goes into **[`docs/unsupported.md`](docs/unsupported.md)**: SIMPL symbols, sub-devices and hardware, compiled primitive types, SIMPL+ modules that can't run, and SIMPL# types, members and assemblies. Each row counts how many programs needed it, so the top of each kind is what to build next. Only symbol names are written, never program names.

- **Running from a source checkout** (`dotnet run`, `Start OpenVP.bat`): the server writes straight to `docs/unsupported.md` in the repo. Run your programs, then commit and push the file so everyone gets the list.
- **Running `OpenVP.exe` or Docker**: it's `unsupported.md` in the data folder (`%APPDATA%\OpenVP` for the desktop app), also downloadable from `GET /api/unsupported`. Paste its table rows at the end of `docs/unsupported.md` in the repo (or replace the file if the repo's is empty) and commit; the next run from source merges duplicate rows and re-sorts the table.
- **Compiled types OpenVP has no name for** (`type 257`) are named from the program's own source when it is there: the `.smw` and `.sig` archived inside the `.lpz` (SIMPL Windows puts them there unless told not to) or sitting next to it. The row then reads like `Ethernet Device Information (with Control Subnet) (SmC 4104), named from the program's source; pins wired: in 1 digital; out 4 digital, 26 serial`, and so do the readiness card and an issue report. Signal names stay out of those; the slot's **Compatibility** button (and **Inspect .lpz**) lists them per pin, on your machine only. Without the source the row says `unidentified`.
- **When you implement something**, delete its row. If a program still needs it, it comes back on the next run.

The per-slot view is still there: the log lists what each program is missing, and **Compatibility** in the console (`GET /api/slots/{n}/compat`) shows it for the loaded program.

### Compatibility dashboard and the one-click report

**Compatibility ↗** (`/compat.html`, `GET /api/compat`, View) shows what OpenVP can run, in three tabs:

- **Loaded programs**: one card per slot with its verdict (*will run*, *partly runs*, *won't run*), how many of its primitive types, Crestron types or symbols are supported, partial or unsupported, the count per category, and each problem found.
- **Ever logged**: everything in `unsupported.md`, grouped as primitives, SIMPL# APIs, SIMPL+ modules and panel features, with how many program loads hit it. A SIMPL# member missing from a type OpenVP otherwise has counts as *partial*; everything else the log holds is *unsupported*.
- **Panel features**: the panel part of [`docs/unsupported.md`](docs/unsupported.md) as a table of supported, partial and unsupported (CrComLib, CH5 components, smart graphics, emulate, kiosk, latency).

**Report…** (from a program card or from the ticked rows) builds a prefilled GitHub new-issue address for `github.com/qureshiumar1983-eng/openVirtualProcessor/issues/new`. **Nothing is sent by OpenVP.** It shows the exact title and text in a box you can edit, flags anything you type that looks private, and **Open on GitHub…** opens the address in *your* browser; you read it there and press Submit yourself. The text holds the OpenVP version, the operating system family and architecture, the program type, and the names of the unsupported symbols, types and APIs. It never holds program contents or program names, folders (only file names stay), IP or MAC addresses, e-mail addresses, web addresses, keys, tokens, passwords, or the user or computer name; anything in the list that looks like one is replaced before you see it. A long list is cut to keep the address under about 7,000 characters, with a line saying how many were left out. `POST /api/report/draft` (items are looked up on the server by kind and name, so a client can't make it say something else) and `POST /api/report/url` (fits your edited text) only compose text and need View.

### Examples

**Examples ↗** (`/examples.html`, `GET /api/examples`) lists the small original programs shipped in `examples/programs/` (and the SIMPL# sample built with the server): a source select with interlock, power toggle and volume, logic gates, an EISC pair (A and B) and the SIMPL# sample. Pick a slot and **Load into slot N** (`POST /api/examples/{id}/load` with `{"slot":N,"replace":false}`, Programmer). A slot that already has a program answers 409 until you confirm the replace, and a [locked](#slot-lock-and-presence) slot answers 423. To add one, drop a folder in `examples/programs/<id>/` with the program files and an `example.json` (`id` equal to the folder name, `name`, `description`, `kind`, `files`, optional `panel` and `tryIt`). `OpenVP:ExamplesDirectory` points at another folder.

## Labs

**Labs ↗** (`/labs.html`) lists experimental features with a switch each, stored in `data/labs.json`. Everyone can read the page (`GET /api/labs`, View); only an Admin can switch a feature (`PUT /api/labs/{id}` with `{"enabled":true}`). All are **off by default**, each says what it does and carries a "may change" warning, and none changes anything while it is off. With no users configured, this computer is the Admin, so the desktop app works as before.

| Feature | id | What it does |
|---|---|---|
| Remote EISC | `remote-eisc` | [Link an EISC to an EISC on another OpenVP](#remote-eisc) |
| Plugins | `plugins` | [Load plugins](#plugins) from `data/plugins/` |
| CIP heartbeat probe | `cip-heartbeat-probe` | Live CIP round-trip measurement (same as the older `OpenVP:CipHeartbeatProbe=true`, which still works) |
| CIP device probe | `cip-device-probe` | [Sign on to a real processor as a device](#cip-device-probe) and record how its program drives it |

A deployment can fix a switch in the configuration instead: `OpenVP:Labs:<id>=true` (or `false`) overrides the file and locks the switch on the page, and `OpenVP:CipHeartbeatProbe=true` keeps switching the probe on, so existing setups behave exactly as before.

### Remote EISC

Joins flow both ways between an EISC on this OpenVP and an EISC on another OpenVP machine. (EISCs in two slots of one OpenVP already link by themselves on `127.0.0.2`.) Details and a worked example are in [docs/remote-eisc.md](docs/remote-eisc.md).

- On the **other** machine: switch on Remote EISC in Labs, load a program with an EISC, and make an [API token](#api-tokens) with the scope **`eisc-link`**. That scope can open the link WebSocket (`/ws/eisc`, permission `Eisc`) and nothing else: it can't read or set any other signal, list slots or call any other endpoint. It can be limited to a slot like any token. An Admin token or the access key works too.
- On **this** machine: switch on Remote EISC, add the other machine under [Push targets](#push-to-other-machines) with that token as its key (https certificate pinning works the same), then **Remote EISC** (`/eisc.html`): name, this machine's slot and EISC IP ID, the target, and its slot and EISC IP ID. This machine opens the WebSocket; the other side needs no link of its own and shows the connection under **Incoming**.
- **State** is shown on the page, in the [rack view](#panels) (state and latency per link) and in the IP table (a *Remote EISC* client with latency and join counts). A link is *connected*, *reconnecting* (wait 1 s, doubling to 30 s, with jitter), *waiting for the EISC* (no EISC with that IP ID in the slot yet, for example the program isn't loaded), *off*, or a *problem* with the reason (refused token, wrong IP ID, a link to itself).
- **Resync**: every connection starts with a full copy of each side's joins both ways, so a reconnect brings both programs up to date. A reloaded program is followed: the link ends and reconnects to the new EISC.
- **Loops**: a value that arrives is only ever applied as an input, never sent back by the link. A serial that equals the one that just arrived is not returned for 150 ms, and a join that changes more than 200 times a second in either direction is paused for 3 seconds with a warning in the slot log, so two programs that feed each other can't flood the network.
- Each end identifies itself with an instance id (`data/instance-id.txt`), so linking an OpenVP to itself is refused.
- `GET/POST /api/eisc-links`, `PUT/DELETE /api/eisc-links/{id}` are Admin. Deleting a push target removes its links. Plain `http` carries the token and every join unencrypted; use https across networks you don't trust.

### CIP device probe

The reverse of OpenVP's CIP server: OpenVP connects **out** to a real Crestron processor (CP4, RMC4, …) over plain CIP and signs on as a **device** at an IP ID, the way a real device such as a DM-NVX does. A program on that processor that declares a device at that IP ID then drives it, so you can map a device's join layout by watching your own processor drive it, without the device and without decompiling anything. Everything is Admin only, and nothing connects while the Labs switch is off.

- **CIP device probe** (`/cipprobe.html`, linked from Labs): the processor's address, the port (41794), the IP ID and the sign-on form (**long**, frame `0x01`, or **short**, frame `0x0A`). A probe is *registered* (the processor accepted the sign-on), *connecting*, *refused*, *ended* (the processor closed the connection) or *failed* (couldn't connect, with the reason).
- **Records**: every join the processor sends (`d3`, `a2`, `s1`, `so5.d1` with its value), every feedback join sent back, and every frame or sub-packet OpenVP doesn't recognise, as hex. Those unknowns are the clues to the device handshake, which is **provisional**: how a real device identifies itself to the processor beyond the panel-style sign-on is not known yet. **Command joins** lists each join the processor has driven with its latest value. Each probe keeps its last 50,000 records; up to 8 probes are kept, and **Export JSON** saves one.
- **Send feedback**: a digital, analog or serial join (optionally on a smart object) to the processor, as the device would. It reaches the real program, so use a test program, not a live system.
- Plain CIP only: run the processor unsecured (no secure CIP / TLS). Switching the feature off in Labs disconnects and removes every probe.
- `GET/POST /api/cip-probes`, `GET/DELETE /api/cip-probes/{id}` and `POST /api/cip-probes/{id}/joins` are Admin. The [MCP](#testing-with-an-ai-assistant-mcp) tools `start_cip_probe`, `read_cip_probe`, `send_cip_probe_join`, `stop_cip_probe` and `list_cip_probes` do the same, so an assistant can walk through a device's joins one change at a time.

### Plugins

Drop a folder in `data/plugins/<name>/` with a `plugin.json` and either a .NET assembly implementing `IOpenVpPlugin` (from `OpenVP.Core`), a JavaScript page in `ui/`, or both. The **Plugins** page (`/plugins.html`) lists each plugin's name, version, author and the permissions it asks for. **A plugin is off until an Admin enables it there** (`POST /api/plugin-admin/{name}/enable` with the approved permissions, Admin), and only while Plugins is on in Labs. A plugin whose update asks for more permissions stays off until it is enabled again.

- **Hooks** (all run on the plugin's own thread, one at a time, never on a slot or request thread): `Initialize`, `OnStarted`, `OnStopped`, `OnSignalChanged` for the slots it subscribed to. A plugin can add **console commands** (web console and telnet/SSH) and **REST routes** under `/api/plugins/<name>/` (GET needs View, other methods Operate), and a JavaScript plugin's page is served at `/api/plugins/<name>/ui/` and adds an item to the console's **Tools** menu.
- **Isolation**: a plugin that throws, uses a permission it didn't declare, or doesn't answer in 10 seconds is unloaded and disabled with the reason on the page and in the activity feed; the processor keeps running and the plugin stays off after a restart.
- **This is not a sandbox.** Plugin code runs inside OpenVP with all of its rights; the permissions (`signals.read`, `signals.write`, `console`, `routes`, `ui`) describe what OpenVP's plugin API gives it. Only enable plugins you trust. Plugin pages run in the console with your permissions.
- An example is in [`examples/plugins/hello`](examples/plugins/hello): `dotnet build examples/plugins/hello -c Release -o data/plugins/hello`. See [docs/plugins.md](docs/plugins.md).

## Security

A SIMPL# program is .NET code that runs inside the OpenVP process, so anyone who can upload a program can run code on the machine. The web console, the REST API, the debugger streams and the telnet/SSH console are protected, and **the server checks every request itself**: the buttons a page dims are a convenience, never the protection. How you sign in, in the order you will probably use them:

| Credential | What it is | What it can do |
|---|---|---|
| **Access key** | One secret in `data/apikey.txt` (or `OpenVP:ApiKey`). Always valid. | Everything (Admin). The bootstrap and scripting credential. |
| **API token** | A named secret made on the Security page, with a scope, optional slots and an optional expiry. | What its scope allows. |
| **User** | A name and password, with a role. | What the role allows. |
| **Single sign-on** | A person signed in by your OpenID Connect provider. | What their mapped role allows. |
| **This computer** | A request from localhost with no login. | Everything, unless you turn it off (below). |

**While no user exists, nothing changes**: the access key, and no login from this computer, exactly as before. The desktop app opens `http://localhost:8080` and works with no login.

### Access key

- If `OpenVP:ApiKey` isn't set, a random key is generated on first start, saved in `data/apikey.txt` (readable only by its owner) and printed to the console.
- In a browser, open `http://host:8080/?key=KEY` once, or type the key into the login box. You get an HttpOnly, SameSite=Strict cookie.
- From scripts, send `Authorization: Bearer KEY` or `X-OpenVP-Key: KEY`.
- `OpenVP:ApiKey=off` turns the key off. Only do that on a network you trust completely; once a user exists, "off" no longer opens anything.
- What only a person may decide takes a user who signed in, or somebody at the OpenVP computer: confirming a room model, what a room's QR page shows and allows, backup panels, live help, self-healing, approving how a device's power is switched, writing to meeting organizers, and switching on a trigger that acts. The access key, API tokens, MCP and the hub are refused. If you only use the key, make yourself a user on the Security page.
- Wrong keys are limited: 5 wrong tries from one address, and that address waits 5 minutes (even with the right key).
- Requests from a web page on another site are refused (403) even when the browser has the cookie, and even from localhost. So a malicious page open in your browser can't upload a program or drive the debugger stream.

### Users and roles

Add users on the **Security** page (the console's header, Admins only). Passwords are hashed with PBKDF2-SHA256 (210,000 iterations, a random salt each) and never kept in clear. A user has a role and, optionally, a list of slots they are limited to.

| Role | Can |
|---|---|
| **Admin** | Everything, including users, tokens, HTTPS, single sign-on, the audit log, export and import, backups, push targets, git, alert setup, the internet tunnel and global integrations. |
| **Programmer** | Load, unload and roll back programs, the debugger (stepping, watches, traces, forcing signals), files, recordings, snapshots, simulators, COM ports and redirects, a slot's integrations and incoming hooks, schedules, console commands, plus everything a Technician can. |
| **Technician** | Start, stop and restart, panels and signals, the IP table, shared panel links, acknowledging and muting alerts, locking a slot, and viewing everything. |
| **Viewer** | Read-only: it can read everything that isn't a secret (slots, signals, logs, metrics, files and program downloads, the activity feed), and changes nothing. It doesn't see share-link tokens, incoming-hook tokens, push targets or any key. |
| **Client** | For a client's IT team: only how their rooms are, in plain words. Changes nothing. See [docs/client-access.md](docs/client-access.md). |

- A user limited to slots sees and changes only those: other slots return 403, lists leave them out, and the debugger stream of another slot won't open. Things that reach every slot (schedules, incoming hooks, whole-processor settings) are closed to a limited user.
- Settings of the whole server take an Admin with every slot. Nobody can give an account or token more slots or permissions than they have.
- **Confirmations stay where they were given.** They are signed per installation, so an import brings the items but not the yes, and a saved secret only goes to the address it was entered for. See [docs/confirmations.md](docs/confirmations.md).
- Triggers, schedules, deploys and self-healing stop when the account that set them up is removed or loses the rights they need. Someone with the rights can take them over.
- **Sessions** are a random 256-bit id in an HttpOnly, `SameSite=Strict` cookie (`Secure` on https), kept on the server only as a hash. A session ends after 60 idle minutes or 12 hours after sign-in, whichever is first (Security, Settings). Changing your password ends your other sessions; so does an Admin resetting, disabling or deleting you.
- **Lock-out.** 5 wrong passwords in a row lock that account for 15 minutes, even for the right password; an Admin can unlock it at once. Wrong tries are also limited per address. A wrong user name and a wrong password look the same.
- **Change your own password** with *Password…* in the console's header. Admins reset others' on the Users tab. There is no e-mail reset, because OpenVP sends none: an Admin or the access key resets a forgotten password. If every Admin is lost, the access key still works; deleting `data/security/users.json` returns OpenVP to the no-users mode.
- **Every endpoint and WebSocket has a permission** in one central table (`PolicyTable.cs`), and a test lists every registered endpoint and fails if one has no line or isn't explicitly public. A route with no line is Admin-only.
- The telnet/SSH console asks for a user name once users exist, and applies the same roles and slot limits. The access key still works as the password, with any user name.

### API tokens

Make one on the Security page (Admins). Choose a **scope**, optionally the slots it may use and when it expires:

| Scope | Can |
|---|---|
| `read-only` | Read what isn't a secret. |
| `operator` | Read, start/stop/restart, set and pulse signals. |
| `programmer` | Operator plus load programs, the debugger, files, recordings, snapshots, simulators, integrations, schedules. |
| `admin` | Everything, like the access key. |
| `eisc-link` | Only opens the [remote EISC](#remote-eisc) link WebSocket (`/ws/eisc`), for the other end of a link. Nothing else. |
| `client` | The same as the Client role; an AI assistant with it gets two tools. |

The token (`ovp_…`) is shown once; OpenVP keeps a SHA-256 hash. Send it as `Authorization: Bearer ovp_…` or `X-OpenVP-Key: ovp_…`. The list shows each token's last use, address and status; **Revoke** stops it at once. [Push targets](#push-to-other-machines) accept a token in place of the access key: a `programmer` token is enough to push a program, a whole export needs `admin`.

### Requests from this computer (localhost)

Requests from the same machine to `localhost` don't need a login, unless `OpenVP:LocalRequiresKey=true`. This exception never applies to requests that arrive through a reverse proxy (with `X-Forwarded-For`, `Forwarded`, `X-Real-IP`, `Cf-Connecting-IP`, `Cf-Ray` or `CF-Visitor` headers), to anything on the internet tunnel's port, or to a host name other than localhost (which also stops DNS rebinding).

**Once users exist the exemption stays on by default** (Security, Settings: *Requests from this computer need no login*), so the desktop app keeps working. The trade-off: anyone at this computer, or running a program on it, is an Admin. On a shared or remote machine turn it off; then this computer signs in like everyone else, and the desktop app's alert stream and window need the access key or a login.

### HTTPS

Security, HTTPS tab:

- **Make a self-signed certificate**: one click. It covers this computer's name, `name.local`, `openvp.local`, `localhost`, `127.0.0.1` and every LAN address, is valid for two years, and the page shows its SHA-256 fingerprint. Download the `.cer` to trust it on another machine.
- **Upload your own**: a `.pfx`/`.p12` (with its password) or a PEM certificate and key.
- **Let's Encrypt (optional, off unless you click Get certificate)**: ACME HTTP-01 with the [Certes](https://github.com/fszlin/certes) library (MIT). It needs a public host name that points at this machine, and **port 80 must reach OpenVP** (forward 80 to its http port, e.g. 8080); Let's Encrypt fetches `/.well-known/acme-challenge/…` from there. Renewal runs 30 days before expiry if you tick it. This part has not been tested against the real Let's Encrypt service. Package: `Certes` 4.1.0 (MIT; it brings `BouncyCastle.Cryptography` 2.7.0, MIT, which MailKit already uses).
- Then **Serve the console over HTTPS** on a port (default 8443). The HTTPS port is opened when OpenVP starts, so turning it on or changing the port needs a restart; **replacing the certificate needs none**: the next connection gets the new one. The private key is kept in `data/security/certs/server.pfx` (owner-only on Linux and macOS).
- *Redirect http to https* sends browsers opening a **page** over http from another machine to https. It never redirects this computer (the desktop app keeps using `http://localhost`), the API, WebSockets, webhooks, `/healthz`, `/metrics`, shared panels or CIP, whose clients may not follow a redirect.
- Shared-panel links and QR codes use `https://` once HTTPS is on. Session cookies get `Secure` on https.

### Single sign-on (OpenID Connect)

Off by default. Security, Single sign-on: authority URL, client id and secret, scopes, the claim that holds groups/roles, a **claim to role** mapping (the highest match wins; a default role for people who match none, or refuse them) and allowed e-mail domains. Register OpenVP at your provider as a web app using the authorization-code flow with the redirect address the page shows (`https://your-host/signin-oidc`). It uses Microsoft's `Microsoft.AspNetCore.Authentication.OpenIdConnect` with PKCE. A person who signs in gets an ordinary OpenVP session and is listed under Users (role and slots re-read at each sign-in). You need a local Admin first, so the provider is never the only way in; local users and the access key keep working. The client secret is in the secret store and is never returned. The flow is tested against a small in-process OIDC provider; it has not been run against Entra, Okta, Keycloak or Google. Packages: `Microsoft.AspNetCore.Authentication.OpenIdConnect` 8.0.11 (MIT; it brings `Microsoft.IdentityModel.*` 7.1.2, MIT).

### Audit log

`data/audit/audit.jsonl`: an append-only record of sign-ins and failures, sign-outs, lock-outs, token create/revoke/first use each day, user and role changes, password changes, permission denials, program loads and auto-reloads, forced signals, file edits, exports, imports, shared-link and hook changes, slot locks, HTTPS and single-sign-on changes and settings changes. Each entry has the user (a name, `token CI`, `access key`, or `auto`), the source address and the time. Every entry carries the SHA-256 of the line before it; **Verify chain** (Audit page, Admins) walks every file and says where it first breaks: an edited, removed or reordered line, or a cut-off end (`head.json` remembers the newest). The file rotates at 5 MB or 90 days (Settings), the newest 40 are kept, and the chain runs on across files. Filter by who, what, slot, text and date, or download CSV. It shows tampering; it cannot stop someone who can rewrite the whole folder, so copy the newest hash elsewhere if that matters. The console's Activity list shows the same actions with the user filled in.

### Slot lock and presence

*Lock slot…* on the console (Technician and up) says "live event, don't touch", with a reason and an optional expiry. While locked, only an Admin or the one who locked it can load, unload, stop, restart, force or pulse signals, edit or upload files, roll back, load a version, replay a recording, and **schedules skip it** (recorded as skipped, not failed). **Imports skip it** unless an Admin sends `overrideLock`. A program **pushed in** by another OpenVP is refused (423), and **auto-reload pauses**, says so in the slot log, and loads the change when the lock ends. Panels, shared links, reading and the debugger stay available; start isn't blocked, and crash restarts and start-up restores still happen. The Status board tile shows *locked*.

**Presence**: every open debugger or console log view registers on the same WebSocket it already uses. Status board tiles and the debugger header show who has a slot open (initials; the user name, or the address for the access key and localhost). Before forcing a signal, stepping, reloading, stopping or loading, OpenVP warns if someone else has that slot's debugger open ("Sam is debugging this slot").

### Public endpoints

Everything under `/api` needs a credential except: `GET /api/info`, `POST /api/login`, `POST /api/logout`, `GET /api/login/oidc` and `/api/login/oidc/done` (the start and end of single sign-on). Also open: `GET /healthz` (answers `ok`, nothing else), `POST /hooks/{token}` (the token in the address is the credential: 192 random bits, one per hook, scoped to one slot and optionally its signals, revocable, rate limited, wrong guesses limited per address), the shared-panel pages `/s/{token}…` (the token, and the PIN if set, is the credential), `GET /.well-known/acme-challenge/{token}` (answers only while a Let's Encrypt request is running), and the static pages and scripts (they hold no data). `GET /metrics` needs a credential unless `OpenVP:MetricsPublic=true`. A program's CWS server at `/cws/{slot}/...` needs Signal unless that slot is set public. `/ws/panel` and CIP (41794) are open because panels can only press joins; `OpenVP:PanelsRequireKey=true` protects `/ws/panel` (it then needs the Signal permission). CIP has no way to send a key, so keep port 41794 on a trusted network. The list is checked by a test.

### Shared links, hooks and the tunnel

- **Shared panel links** (`/s/{token}`) don't need a login: the secret token in the link is the credential. A link is for one slot and IP ID and can only press joins there. Treat it like a password: anyone who has it (and the PIN, if there is one) can use that panel until it expires or you revoke it. Links, tokens and hashed PINs are in `data/shares.json`, owner-only. Pages under `/s/` send `Referrer-Policy: no-referrer`. A CH5 project you upload is your own code running in the link holder's browser, on the same address as the console, so only upload projects you trust (it needs the LoadProgram permission).
- **Internet access (tunnel)** exposes only shared panels, through a separate listener that serves nothing but `/s/{token}…` (not `/hooks`, not `/metrics`, not the login or the API); see [Internet access (tunnel)](#internet-access-tunnel). Nothing on the tunnel port is ever local, whatever its address or `Host`.
- **Webhooks and the rest.** `POST /hooks/{token}` is not served on the tunnel port. The MQTT password is stored apart (DPAPI on Windows, an owner-only file elsewhere) and never returned. OSC and Art-Net listeners have no authentication and are off by default; each only sets signals you have ticked **Receive** for.
- **Everything else is behind a credential**: simulators, the COM terminal, sockets, redirects, the IP ID remap and discovery. Simulators listen on 127.0.0.1 only. The telnet and SSH consoles are **off by default**; when enabled they listen on all interfaces, need a login (the access key or a user), cap sessions and limit wrong passwords (see [Telnet and SSH console](#telnet-and-ssh-console)), and don't start if there is neither a key nor a user.

### Secrets, export and push

- **Exported secrets.** A [processor export](#backups-and-export) leaves out the access key, every saved password and signing secret, share links and push-target keys unless you tick *Include secrets*, and then they are only in `secrets.enc`, encrypted (AES-256-GCM, PBKDF2-SHA256 210,000 iterations) with your export password. That includes the single-sign-on client secret. **Users, API tokens, sessions, the audit log and the HTTPS private key are never exported** and never go to git; they stay in `data/security` and `data/audit`. Importing a file replaces slots and can replace settings, so only import files you trust; it refuses names that would write outside the data folder and archives that unpack to too much.
- **Push targets.** A [target's](#push-to-other-machines) key (the access key or a token) lets this OpenVP load programs (which are .NET code) onto the other machine, so it is kept in the secret store and the target list needs Admin. An `http` target sends that key and the programs unencrypted: use `https`, and for a self-signed certificate pin its fingerprint. Scheduled actions that load a program from a path can only be created from the OpenVP computer itself, like loading from a path.

Traffic is plain HTTP unless you turn on HTTPS above (or put OpenVP behind a reverse proxy that adds it). Through the internet tunnel, Cloudflare provides HTTPS between the visitor and Cloudflare.

## Deploying with Docker Compose and Helm

**Docker Compose** (`deploy/docker-compose.yml`):

```bash
cd deploy
cp .env.example .env              # set OPENVP_API_KEY (or leave it empty: the key is made on first start and printed in the log)
docker compose up -d --build
docker compose logs openvp        # the access key, if you didn't set one
```

It builds the repository's `Dockerfile` and publishes ports **8080** (web console and REST API) and **41794** (CIP; experimental). The telnet (41795) and SSH (22) ports are in the file, commented out, because those consoles are off unless you set `OpenVP__TelnetEnabled` / `OpenVP__SshEnabled`. Data is the `openvp-data` volume at `/app/data` (programs, NVRAM and User files, settings, `data/backups`, the access key). It has `restart: unless-stopped` and a **healthcheck**: `dotnet openvp.dll --healthcheck` asks the server's own port for `/healthz` (an unauthenticated `ok`) and exits 0 or 1, because the image has no `curl`. `OPENVP_API_KEY` goes to `OpenVP__ApiKey`; `TZ` sets the time zone for [schedules](#schedules) and daily backups. A commented `network_mode: host` option is there for **mDNS (`openvp.local`) and device discovery**, which a bridge network can't do (Linux only; remove `ports:` and set `OpenVP__Mdns` to `true`). `docker compose config` checks the file. The image includes `git` for [Git-backed config](#git-backed-config) (`--build-arg WITH_GIT=false` leaves it out) and the `samples/` and `templates/` folders, which the project file copies into the publish output, so **Try the demo** and **Templates** work in the container.

**Helm** (`deploy/helm/openvp`; `helm lint` and `helm template` are clean):

```bash
docker build -t registry.example.com/openvp:0.1.0 . && docker push registry.example.com/openvp:0.1.0
helm install openvp ./deploy/helm/openvp \
  --set image.repository=registry.example.com/openvp --set image.tag=0.1.0 \
  --set apiKey="$(openssl rand -base64 24)"
kubectl port-forward svc/openvp-openvp 8080:8080     # then open http://localhost:8080
```

- **Deployment** with one replica and the `Recreate` strategy (one pod owns the data), a **PersistentVolumeClaim** for `/app/data` (`persistence.*`; kept on `helm uninstall` unless `keepOnUninstall: false`), liveness, readiness and startup **probes on `/api/info`**, resources, and every OpenVP setting you are likely to need as a value (`openvp.slots`, `localRequiresKey`, `metricsPublic`, `timeZone`, ...; anything else through `extraEnv`).
- **Service** (`ClusterIP`, port 8080) for the console. A second **Service for CIP**, off by default (`devices.enabled`), is a **LoadBalancer** (or NodePort) on TCP 41794 for real touch panels, with the telnet and SSH ports added when you enable those consoles.
- An optional **Ingress** (`ingress.enabled`, with class, annotations, hosts and TLS) for the web console. It carries WebSockets (the debugger, panels), so set long proxy timeouts and a large body size for uploads; the values file has the nginx annotations.
- A **Secret** for the access key: from `apiKey`, from your own `existingSecret`, or a random one made the first time and kept on upgrades. `values.yaml` documents every value.

`/healthz` is on the console port and needs no key; the Helm probes use the older `/api/info`, which also needs none.

**HTTPS in a container.** Make or upload the certificate on the Security page, tick *Serve the console over HTTPS*, publish the port you chose (8443 by default; add `- "8443:8443"` under `ports:` in Compose, or `service.extraPorts`-style in your chart), and restart the container once: the certificate lives in the data volume. The healthcheck keeps using plain http on the console port, which stays open.

## Configuration

`src/OpenVP.Server/appsettings.json`, or command-line overrides like `--OpenVP:CipPort=41795`:

| Setting | Default | |
|---|---|---|
| `OpenVP:DataDirectory` | `data` | Uploads and per-slot program folders |
| `OpenVP:Slots` | `10` | Number of program slots |
| `OpenVP:SlotSpinMicroseconds` | `0` | After a slot's queue runs dry, its thread keeps polling for this many µs (max 10,000) before it sleeps, which skips the ~60 µs wake-up for the next event. Costs CPU while idle (see `docs/performance-plan.md`); leave at 0 unless a device streams tight request/response traffic |
| `OpenVP:CipEnabled` / `CipPort` | `true` / `41794` | CIP listener |
| `OpenVP:McpEnabled` | `true` | The [MCP server](#testing-with-an-ai-assistant-mcp) at `/mcp` for AI assistants (same sign-in and permissions as the REST API) |
| `OpenVP:McpRequireTestSlot` | `false` | MCP tools may only change (press, set, load, start, stop, replay, console) slots ticked **Allow AI testing (MCP)** in their settings; reading still works everywhere. Turn it on for any OpenVP that runs live rooms. See [test slots](#testing-with-an-ai-assistant-mcp) |
| `OpenVP:McpUploadMaxMB` | `64` | Most an MCP `upload_program` or `load_program_from_url` may bring, all files together, in MB (1-512) |
| `OpenVP:McpUrlLoad` | `public` | Where MCP `load_program_from_url` may download from. `public`: internet addresses only. `any`: also this computer and private networks (a CI server on your LAN). `off`: no URL loading. Link-local and cloud metadata addresses (`169.254.0.0/16`, `fe80::/10`) are always refused. The address is checked on every connection, redirects included; downloads don't go through a proxy |
| `OpenVP:CipLogPackets` | `false` (code default); `true` in the shipped `appsettings.json` | Hex-log CIP traffic. The shipped file turns it on while CIP is being validated against real panels; set it to `false` to stop |
| `OpenVP:CipHeartbeatProbe` | `false` | Also send a CIP heartbeat request to each connected panel every 10 s and time the answer, for a live round trip in the rack view. Untested against real panels. Also a [Labs](#labs) switch; this key keeps working and switches it on |
| `OpenVP:Labs:<id>` | | `true` or `false` fixes a [Labs](#labs) feature on or off (`remote-eisc`, `plugins`, `cip-heartbeat-probe`, `cip-device-probe`) and locks its switch. Without it the switch on the Labs page decides (all off) |
| `OpenVP:ExamplesDirectory` | `examples` next to the server | Where the [example programs](#examples) are read from |
| `OpenVP:ApiKey` | (generated) | Access key for the console and API; `off` disables it. See [Security](#security) |
| `OpenVP:LocalRequiresKey` | `false` | Require the key (or a login) from localhost too, even before any user exists. With users, the exemption is also a setting on the Security page (on by default; see [Security](#requests-from-this-computer-localhost)) |
| `OpenVP:PanelsRequireKey` | `false` | Require a login or the key for browser panels (`/ws/panel`); they then need the Signal permission |
| `OpenVP:OidcAllowHttp` | `false` | Allow a single-sign-on provider at an `http://` address (testing only; providers should be https) |
| `OpenVP:UnsupportedLog` | `docs/unsupported.md` in a source checkout, else `unsupported.md` in the data folder | Where the list of unsupported symbols is kept (see [Compatibility](#compatibility)); `off` keeps it in memory only |
| `OpenVP:MetricsPublic` | `false` | `true` lets `GET /metrics` (Prometheus) be read without the access key. It is never served on the tunnel port. See [Prometheus and Grafana](#prometheus-and-grafana) |
| `OpenVP:TunnelPort` | `8085` | Port of the second listener (on 127.0.0.1 only) that the internet tunnel points at. `0` switches Internet access off. Must differ from the console's port |
| `OpenVP:CloudflaredPath` | | Path to `cloudflared`. If empty, OpenVP looks on the PATH, then in `data/tools` |
| `OpenVP:TunnelAutoStart` | `false` | Start the tunnel when OpenVP starts (only if `cloudflared` is already installed; it never downloads by itself) |
| `OpenVP:TelnetEnabled` / `TelnetPort` | `false` / `41795` | Telnet console (see [Telnet and SSH console](#telnet-and-ssh-console)). Off by default; when on it listens on all interfaces and logins need the access key |
| `OpenVP:SshEnabled` / `SshPort` | `false` / `22` | SSH console. Off by default; same rules. Host key in `data/ssh_host_key.pem` |
| `OpenVP:ConsoleMaxConnections` | `5` | Telnet and SSH sessions open at once (3 per address) |
| `OpenVP:Mdns` | on, except in a container | Advertise `openvp.local` and an `_http._tcp` service over mDNS (see [openvp.local](#openvplocal-mdns)). In Docker it is off unless you set it (use host networking) |
| `OpenVP:MdnsName` | `openvp` | The extra host name to answer for (`<name>.local`) |
| `OpenVP:Alerts` | `true` | `false` turns off the alert engine, uptime and metrics history, thresholds and reports (the pages then say so). Settings and history are in `data/alerts` and `data/history`; see [Alerts](#alerts) |
| `OpenVP:LogStore` | `true` | Keep the [log on disk](docs/persistent-log.md) in `data/logs`. Its limits: `OpenVP:LogMaxFileMB` (`10`), `OpenVP:LogMaxTotalMB` (`200`), `OpenVP:LogRetentionDays` (`30`), `OpenVP:LogQueueLimit` (`10000`); the console's Log settings win over these |
| `OpenVP:BackupPanelAfterSeconds` | `30` | How long a panel is offline before a [phone](docs/backup-panel.md) is offered in its place |
| `OpenVP:CalendarPrivateAddresses` | `false` | `true` lets a room's [calendar](docs/meetings.md) be read from this computer or a private network. Link-local and cloud metadata addresses are always refused |
| `OpenVP:Autoload:slot1` | | Program file to load into slot 1 at startup. Wins over the slot's remembered program (see [Autostart](#autostart-and-crash-policy)) |
| `Urls` | `http://0.0.0.0:8080` | Web console address. HTTPS is added by the Security page (port 8443 by default) |
| `--healthcheck` | | A command-line flag, not a setting: `openvp --healthcheck` asks the console port of the OpenVP already running (same `Urls`) for `/healthz` and exits 0 or 1. For containers, see [Deploying](#deploying-with-docker-compose-and-helm) |

Users, sessions, API tokens, slot locks, HTTPS and single-sign-on settings are set on the Security page and kept under `data/security/` (`users.json`, `sessions.json`, `tokens.json`, `slotlocks.json`, `settings.json`, `certs/server.pfx`; owner-only on Linux and macOS), and the audit log is `data/audit/`. A damaged `users.json`, `tokens.json` or `settings.json` stops OpenVP starting, because carrying on without it would switch that protection off. None of it is exported or committed to git.

The backups, schedules, push targets, git sync and program versions are set on their pages and saved in the data folder: `backups.json`, `schedules.json` (and `schedules-history.jsonl`), `targets.json` (the keys are in `integrations/secrets.json`), `git.json`, `versions/` (the kept programs and `settings.json`), `backups/` (the default backup folder) and `tmp/` (uploads waiting to be imported, which are cleared at start-up).

## REST API

Every endpoint needs a credential except the [public ones](#public-endpoints) (see [Security](#security)): the access key, an [API token](#api-tokens) or a signed-in user. Send `Authorization: Bearer KEY-OR-TOKEN` (or `X-OpenVP-Key`), for example `curl -H "Authorization: Bearer $(cat data/apikey.txt)" http://host:8080/api/slots`. **401** means no valid credential; **403** means a valid one that may not do this (or may not use that slot); **423** means the slot is [locked](#slot-lock-and-presence). An unknown slot number returns 404. The permission each endpoint needs is in `src/OpenVP.Server/PolicyTable.cs`.

| Method | Path | |
|---|---|---|
| GET | `/api/slots` | All slots with state and devices |
| POST | `/api/slots/{n}/program` | Multipart `file` (+ sidecar files, and `start=false`, and `how=push` for a program sent by another OpenVP); loads and starts |
| POST | `/api/slots/{n}/program/path` | `{"path": "C:\\…\\Room.lpz", "watch": true, "start": true, "files": []}`: load a file on the OpenVP computer with its `.sig` and sidecars, and reload it when it changes. Only from that computer (403 otherwise) |
| DELETE | `/api/slots/{n}/watch` | Stop reloading the slot when its file changes |
| POST | `/api/slots/{n}/start` · `stop` · `restart` | Start (a slot in Error is loaded again) · stop · load again from its file and start |
| POST | `/api/slots/{n}/unload` | Unloads; returns the slot plus `undo: {snapshot, start}` (a snapshot taken first; restore it with `{"start": ...}` to undo) |
| POST | `/api/slots/bulk` | `{"slots":[1,2],"action":"start"}` (or `stop`, `restart`, `unload`)`; one result per slot (`ok`, `error`, `undo`) |
| PUT | `/api/slots/{n}/settings` | Any of `name`, `color` (`#3b82f6`), `autostart`, `startOrder`, `startDelaySeconds`, `cwsPublic` (let anyone call the slot's [CWS server](#simpl-network-and-web-apis) with no sign-in), `mcpTesting` (let an AI assistant change the slot over [MCP](#testing-with-an-ai-assistant-mcp) when `OpenVP:McpRequireTestSlot` is on) and `crash` (`mode` of `stop`, `restart` or `limited`, plus `maxRestarts`, `windowMinutes`, `stuckSeconds`, `faultOnUnhandled`); saved in `slot.json`. `null` clears name, colour and start order |
| GET · DELETE | `/api/recent` · `/api/recent/{id}` | The last 10 programs loaded · remove one |
| POST | `/api/slots/{n}/program/recent/{id}` | Load a recent program into the slot (from its path, local only, or from the kept copy) |
| GET | `/api/trash` | What can still be undone (kept 24 hours) |
| POST | `/api/trash/{id}/restore` | Put a deleted file, folder, snapshot or recording back (409 if something is in the way). File, snapshot and recording DELETEs return `undo` with this id |
| POST | `/api/shares/{id}/undo` | Bring back a link revoked in the last 10 minutes, with the same token |
| PUT | `/api/slots/{n}/room` | `{"roomId":"ROOM2"}` sets the slot's Room ID (saved in `slot.json`); returns the slot, or 400 if the ID is invalid or another slot has it |
| GET / POST | `/api/slots/{n}/signals` | List; set with `{"name":"...","value":1}` |
| GET / POST | `/api/slots/{n}/step` | Step-through state; change with `{"enabled":true,"onlyBreakSignals":true,"breakSignals":["sig"],"conditions":["Vol > 500"]}` (a condition that doesn't parse is a 400). A paused step carries `reason` when a watch or condition stopped it |
| POST | `/api/slots/{n}/step/next` · `step/run` | Release the paused change · turn stepping off |
| GET · PUT | `/api/slots/{n}/watches` | The slot's watches with their state (`idle`, `waiting`, `true`, `error`, `off`), hit counts and recent hits · replace them with `{"watches":[{"expression":"Room_On=1 for 2s","pauseStep":false,"enabled":true,"name":"..."}]}` (400 with the reason if one doesn't parse). Saved in the slot's `debug.json` |
| POST · DELETE | `/api/slots/{n}/watches/check` · `watches/hits` | Check an expression without saving it (`{"expression":"..."}`; says which signals aren't in the program) · clear the hit list |
| GET · PUT | `/api/slots/{n}/monitor` | Oscillation detector and never-changed settings (`oscillation`, `maxChangesPerBurst`, `oscillationChanges`, `oscillationWindowMs`, `trackChanges`), whether it is listening, and the recent alerts · change any of them |
| DELETE | `/api/slots/{n}/monitor/alerts` | Forget the alerts |
| GET · POST | `/api/slots/{n}/never-changed` · `never-changed/reset` | Signals that haven't changed since tracking was reset (`tracking`, `since`, `total`, `signals`) · set the reset point to now |
| GET | `/api/slots/{n}/coverage` | The [coverage](#coverage) report (`summary`, `neverPressed`, `feedbackNeverChanged`, `signalsNeverChanged`, `digitalsOneWay`, `symbolsNeverEvaluated`, `symbolsOutputsNeverChanged`, `inputsNeverDriven`, `symbolGroups`, `counts`, `notes`). Query: `section` (all, summary, controls, signals, symbols), `search`, `max` (default 200), `includeCovered` |
| POST | `/api/slots/{n}/coverage/start` · `coverage/stop` | Start coverage (body `{"reset": true}` clears earlier counts) · stop it; both return the summary. Need Signal |
| GET | `/api/slots/{n}/bookmarks` | `{program, starred, notes}` for the loaded program's name |
| PUT | `/api/slots/{n}/bookmarks/star` · `bookmarks/note` | `{"signal":"Vol","starred":true}` · `{"signal":"Vol","note":"max 50000"}` (empty note removes it) |
| GET · POST | `/api/slots/{n}/traces` | List saved traces · save one: the body is a trace as JSON or CSV (the debugger posts what it shows), `?name=` names it. A file from the export is accepted as is |
| GET · PUT · DELETE | `/api/slots/{n}/traces/{id}` | A saved trace as JSON (`?format=csv` for CSV) · `{"name":"..."}` renames it · delete it |
| POST | `/api/slots/{n}/traces/compare` | `{"a":id,"b":id,"toleranceMs":50}`: changes only in one trace (`onlyA`, `onlyB`), steps with another `value`, and `timing` differences beyond the tolerance, with counts |
| POST | `/api/slots/{n}/trace/export?format=csv\|json` | Turns a posted trace (JSON or CSV) into a download with every field: time, signal, kind, value, source, symbol, cause, depth, chain |
| GET | `/api/slots/{n}/why?signal=NAME` | Why the signal has its value: `summary`, `steps` (kind, signal, value, time, text, symbol, cause), `complete` and a `note`. Reads the slot's recent trace, which is kept while a debugger window is open on it |
| GET · DELETE | `/api/slots/{n}/exceptions` | Unhandled exceptions the SIMPL# program threw (type, message, source, stack, frames with file and line when the `.pdb` was loaded) · clear them |
| GET | `/api/slots/{n}/support-bundle?includeProgram=true` | A zip for support: log, recent trace, compatibility report, summary, metrics, settings, activity, exceptions, watches, version and OS. No access key; no program, NVRAM or User files unless `includeProgram=true` |
| GET | `/api/search/signals?q=vol&max=50` | Signals whose name contains every word of `q`, across all loaded slots: `slot`, `program`, `signal`, `kind`, `value` |
| POST | `/api/slots/{n}/console` | `{"command":"ipt"}` |
| GET · POST | `/api/slots/{n}/simulators` | The generic `profiles`, the slot's `simulators` (state, rules, status, recent activity) and the COM `ports` the program has opened · add one: `{"profile":"projector","name":"Lobby","kind":"com","com":"COM-01"}` (or `"kind":"tcp"`/`"udp"` with `"port"`), or a full definition with `rules`, `unsolicited`, `onConnect`, `initialState` (400 with the reason if a pattern doesn't compile) |
| PUT · DELETE | `/api/slots/{n}/simulators/{id}` | Change a simulator (any of the fields; `"resetState":true`) · remove it |
| POST | `/api/slots/{n}/simulators/{id}/state` · `try` | `{"key":"power","value":"1"}` or `{"reset":true}` · `{"text":"PWR?\\r"}` runs a message on a copy and returns the `replies` with their `delayMs` |
| GET | `/api/slots/{n}/ports` · `ports/traffic?key=COM-01&after=SEQ` | The COM ports the program opened (`open`, bytes, the attached `simulator`) · their traffic: `entries` of `seq`, `time`, `dir` (`tx` is from the program, `rx` to it), `text` (Latin-1) and `origin` |
| POST | `/api/slots/{n}/ports/send` · `ports/clear` | `{"key":"COM-01","text":"PWR=1\\r"}` gives the program RX (escapes decoded, `"raw":true` to skip that; 409 if the program isn't running) · empty a port's view |
| GET | `/api/slots/{n}/sockets` · `sockets/{id}/traffic?after=SEQ` | Every socket the program opened (kind, role, local, remote, `redirectedTo`, state, bytes, opened, closed); calling either marks sockets as watched for 30 s · one socket's traffic |
| GET · POST | `/api/slots/{n}/redirects` | The slot's network redirects (and the simulators they can point at) · add `{"from":"192.168.1.50:23","to":"sim:ID","proto":"any","note":""}` |
| PUT · DELETE | `/api/slots/{n}/redirects/{id}` | Change (including `"enabled":false`) · remove |
| GET · PUT | `/api/slots/{n}/ipremap` | The remap and the registered IP IDs with their public IDs · `{"program":"03","public":"0A"}` |
| DELETE | `/api/slots/{n}/ipremap/{ipid}` | Panels connect to the program's own number again |
| GET · POST · DELETE | `/api/discovery` | The last scan (`running`, `stage`, `subnets`, `devices`, `notes`) · start a scan (409 if one is running) · stop it |
| GET | `/api/consoles` | Telnet, SSH and mDNS: enabled, listening, port, sessions open |
| GET | `/api/slots/{n}/iptable` | IP IDs with each connected client: address, hostname, model, firmware, counters, details; `publicIpId` and `remapped` when the IP ID is [remapped](#ip-id-remap) |
| POST | `/api/slots/{n}/iptable/{ipid}/identify` | Run reverse DNS and Crestron autodiscovery again |
| POST | `/api/slots/{n}/iptable/{ipid}/clients/{id}/login` | `{"username":"...","password":"...","port":22}`; SSH in and run read-only commands (credentials not stored) |
| GET | `/api/slots/{n}/compat` | Compatibility report |
| GET | `/api/slots/{n}/summary` | `{loaded, program, kind, summary}`: the loaded program in one sentence (`summary.text`) and as numbers (`panels`, `eiscs`, `otherDevices`, `comPorts`, `irPorts`, `splusModules`, `userMacros`, `signals`). The same `summary` is in each slot of `/api/slots` |
| POST | `/api/check` | "Will it run?" without loading. Multipart `file` (the program) plus its `.sig` and sidecar files; returns `{file, kind, verdict, headline, reason, problems, summary}` where `verdict` is `will-run`, `partly` (with `problems`: `kind`, `name`, `detail`) or `wont-run` (with `reason`). Loads nothing |
| POST | `/api/check/path` | The same for a file on the OpenVP computer: `{"path": "C:\\…\\Room.lpz", "files": []}` (the `.sig` and sidecars next to it come along). Only from that computer (403 otherwise) |
| GET | `/api/activity?slot=&limit=` | Who did what and when, newest first (`time`, `action`, `text`, `slot`, `who`, `user`, `detail`); `slot` keeps one slot's entries, `limit` is 200 by default and at most 5,000 |
| GET · POST | `/api/demo` | `{available, occupied}` · load the demo into slots 1 and 2 and start it; `{"replace": true}` is needed if a slot already has a program (409 otherwise) |
| GET | `/api/templates` · `/api/templates/{id}` | The starter projects · download one: `simpl-sharp` (a `.zip`) or `ch5-panel` (a `.ch5z`) |
| GET | `/api/slots/{n}/files?root=user&path=config` | List a folder in the slot's NVRAM (`root=nvram`) or User (`root=user`) folder |
| GET | `/api/slots/{n}/files/missing` | Files and folders the program looked for and didn't find, with the folder each belongs in (also in the `missing` field of the folder listing) |
| POST | `/api/slots/{n}/files?root=user&path=config` | Multipart upload into that folder; a file name can include sub-folders (`rooms/r1.xml`) |
| POST | `/api/slots/{n}/files/folder` · `files/rename` | `{"root":"user","path":"config","name":"rooms"}` creates `config/rooms` · renames `path` to `name` |
| GET | `/api/slots/{n}/files/download?root=user&path=config/rooms.json` | Download a file |
| DELETE | `/api/slots/{n}/files?root=user&path=config` | Delete a file, or a folder and everything in it |
| GET / POST | `/api/slots/{n}/snapshots` | List the slot's snapshots, newest first (id, time, program, file, reason, size) · save one now |
| POST | `/api/slots/{n}/snapshots/{id}/restore` | Optional `{"start":true}` or `false` to override whether it starts. Roll back: saves the current state first, replaces the program files, NVRAM and User with the snapshot's, loads the program, and starts it if it was running. Returns the slot, or 404 for an unknown id |
| DELETE | `/api/slots/{n}/snapshots/{id}` | Delete a snapshot |
| GET | `/api/slots/{n}/versions` | The slot's [program versions](#versions-and-diff), newest load first: `id`, `name`, `file`, `hash`, `size`, `files`, `kind`, `firstLoaded`, `loadedAt`, `loads`, `how`, `who`, `lastHow`, `lastWho`, `note`, `available`, `current`; also `keep` and the `current` version id |
| PUT · DELETE | `/api/slots/{n}/versions/{id}` | `{"note":"..."}` sets or clears the note (500 characters) · forget a version and delete its files (409 for the loaded one) |
| POST | `/api/slots/{n}/versions/{id}/load` | `{"start":true}`: load the version (after a snapshot); returns the slot, or 404 if its files are gone |
| GET | `/api/slots/{n}/versions/{id}/download` | The program file, or a zip when the version has several files |
| POST | `/api/slots/{n}/versions/diff` | `{"a":"loaded"\|"<version id>","b":"...","aSlot":2,"bSlot":3}` (the slots default to `{n}`): the comparison as `sections` (`title`, `added`, `removed`, `changed`, `items` of `name`, `change`, `detail`), `summary`, `notes`, `identical` and a plain `text` report. Starts nothing |
| GET · PUT | `/api/versions/settings` | `{"keep":30}`: how many versions each slot keeps (1-1000) |
| GET | `/api/slots/{n}/files/text?root=user&path=config/rooms.json` | Open a text file for editing (up to 2 MB): `text` (always `\n` line breaks), `tag`, `kind` (`json`, `xml`, `text`), `size`, `modified`, `newline`, `encoding`. 413 over the limit, 400 for binary or a file type that isn't text |
| PUT | `/api/slots/{n}/files/text?root=user&path=...` | `{"text":"...","tag":"<tag from the read>","force":false,"allowInvalid":false}`: save, keeping the earlier content in the trash. `undo` in the answer is a trash id for `POST /api/trash/{id}/restore`. 409 `{"conflict":true}` if the file changed on disk since `tag` (send `force` to overwrite), 400 `{"invalid":true,"line":3,"column":7}` for bad JSON or XML (send `allowInvalid` to save anyway) |
| POST | `/api/slots/{n}/files/validate` | `{"name":"a.json","text":"..."}`: `{ok, line, column, error}` without saving |
| POST | `/api/export` | `{"history":false,"snapshots":false,"secrets":false,"password":"...","slots":[1,2]}`: the [export](#backups-and-export) as a download (`.openvp`). `secrets` needs a `password` of 8+ characters (400 otherwise) |
| POST | `/api/import/preview` | Multipart `file` (and `password`), or JSON `{"previewId":"...","password":"..."}` for a file already uploaded: what is in it (`slots`, `settings`, `hasSecrets`, `passwordOk`, `warnings`, ...) and a `previewId`. The file waits 30 minutes. Changes nothing. 400 `code` is `bad-archive`, `unsafe-path` or `wrong-version`, 413 `too-big` |
| POST | `/api/import` | JSON `{"previewId":"...","slots":[1,2],"replaceSettings":false,"restoreSecrets":false,"password":"...","restoreHistory":false}`, or multipart `file` plus the same fields (what a push sends): imports, returning `slots` (`slot`, `ok`, `loaded`, `started`, `message`), `settingsReplaced`, `secretsRestored` and `warnings`. 422 `code` `wrong-password` or `need-password` changes nothing. A slot's snapshot is taken first |
| GET · DELETE | `/api/backups` · `/api/backups/{id}` | Backup `settings`, the `folder`, `next`, `last` and the `backups` · delete one |
| PUT | `/api/backups/settings` | Any of `enabled`, `time` (`03:00`), `keepDays`, `folder` (null for `data/backups`), `includeHistory`, `includeSnapshots`, `includeSecrets` with `password` |
| POST | `/api/backups/run` | Back up now (500 with the reason, and a `backup.failed` alert, if it fails) |
| GET · POST | `/api/backups/{id}/download` · `.../preview` | The file · put it in the import preview (then `POST /api/import` with `"how":"restore"`) |
| GET · POST | `/api/schedules` | The [schedules](#schedules) (`mode`, `time`, `days`, `cron`, `at`, `runMissed`, `action`, `nextRun`, `lastRun`, `lastOk`, ...) with `zone`, `now` and the `history` · add one: `{"name":"Nightly","mode":"daily","time":"03:30","action":{"type":"restart","slot":1}}`. `mode` is `once` (`at`: `2026-01-05T09:00`), `daily`, `weekly` (`days`: 0 is Sunday) or `cron`. `action.type` is `restart`, `start`, `stop`, `loadVersion` (`versionId`), `loadPath` (`path`; only from this computer), `setSignal` (`signal`, `value`), `pulse` or `backup` |
| PUT · DELETE | `/api/schedules/{id}` | Replace (send everything, `enabled` too) · delete |
| POST | `/api/schedules/{id}/run` · `/api/schedules/preview` | Run now · the next five times of a schedule as typed, without saving it |
| GET · POST | `/api/targets` | [Push targets](#push-to-other-machines) (`name`, `url`, `fingerprint`, `hasKey`, `lastOk`, ...) · add `{"name":"B","url":"http://host:8080","key":"...","fingerprint":null}` |
| PUT · DELETE | `/api/targets/{id}` | Change (`key` is kept if left out, removed by `""`) · remove it and its key |
| POST | `/api/targets/{id}/test` · `/api/targets/certificate` | Connect and check the key · `{"url":"https://..."}`: the certificate that address presents (`fingerprint`, `subject`, `notAfter`, `trusted`) |
| GET · POST | `/api/push` · `/api/push/{id}` | Recent pushes and one's progress (`targets` with `state`, `message` and per-slot results; `done`) · start one: `{"what":"version","slot":1,"version":"loaded"\|"<id>","start":true,"targets":[{"id":"...","slots":[1,2]}]}` or `{"what":"export","targets":["id"],"slots":[1],"replaceSettings":false,"secrets":false,"password":"..."}` |
| GET · PUT | `/api/git` | The [git config](#git-backed-config) status: `available`, `version`, `settings`, `isRepo`, `last`, `error`, `commits` · change `enabled`, `repo`, `remote`, `push`, `branch`, `includePrograms`, `maxProgramMb` |
| POST | `/api/git/init` · `/api/git/commit` · `/api/git/push` | `{"repo":"/path"}` make the repository · `{"message":"..."}` commit now (`skipped` lists what was left out) · push now |
| GET | `/healthz` | `ok`, with no access key (not on the tunnel port). For container health checks |
| GET | `/api/slots/{n}/recording/status` | What the slot is doing: `mode` (`idle`, `recording`, `replaying`), recording elapsed time and counts, replay progress and, once finished, its report. The console polls it |
| POST | `/api/slots/{n}/recording/start` · `recording/stop` | Start recording · stop and save it, with an optional `{"name":"..."}` (409 if busy or there's no program) |
| GET / POST | `/api/slots/{n}/recordings` | List the slot's recordings (name, program, length, counts, last result) · upload one as multipart `file` (and optional `name`); it gets a new id |
| GET / PUT / DELETE | `/api/slots/{n}/recordings/{id}` | The recording as JSON · `{"name":"..."}` renames it · delete it with its reports. Ids are the ones the list returns; anything else is a 404 |
| GET | `/api/slots/{n}/recordings/{id}/download` | The recording as a file |
| POST | `/api/slots/{n}/recordings/{id}/replay` | `{"fast":false,"includeEisc":true}`: replay it in the background (409 if the slot is busy or the program isn't running) |
| POST | `/api/slots/{n}/replay/cancel` | Cancel the replay under way |
| GET | `/api/slots/{n}/recordings/{id}/report` · `reports` | The latest replay report (404 if it has never been replayed) · the last 5 |
| GET | `/api/unsupported` | Everything programs used that isn't supported yet, as the Markdown file (`?format=json` for JSON). See [Compatibility](#compatibility) |
| GET | `/api/log?slot=n&max=500` · `/api/devices` | The slot's recent log lines (`time`, `level`, `message`, and `detail` for an exception's stack trace) · every IP ID. `/ws/trace?slot=n` streams them (`trace=0` for log lines only) |
| GET | `/api/metrics` | CPU, memory, threads and per-slot activity; `?history=false` leaves out the five-minute history. `/ws/metrics` sends the same once a second |
| GET | `/api/alerts?limit=` | `status` (`critical`, `warning`, `info`, `acknowledged`, `muted`, `color`), the `active` alerts, the `history` (newest first, each with its `deliveries`), `muted` keys and the number of stream `listeners`. Severities are words (`info`, `warning`, `critical`) |
| POST | `/api/alerts/{id}/ack` · `mute` · `unmute` | Acknowledge · mute (`{"minutes":60}`, or `{}` until unmuted) · unmute |
| GET · PUT | `/api/alerts/config` | `settings`, `channels` (no secrets, only `hasPassword`, `hasToken`, `hasSecret`, `hasUrl`), `rules`, `thresholds`, `report`, and the lists of `kinds` and `metrics`. A PUT takes any of `settings`, `rules`, `thresholds`, `report` (400 says what is wrong) |
| POST · PUT · DELETE | `/api/alerts/channels` · `/{id}` | Add · change (`password`, `token`, `secret` and `url` for Teams and Slack are kept if left out, removed by `""`) · remove (also from the rules) |
| POST | `/api/alerts/channels/{id}/test` | Send a test message once and return the delivery |
| GET | `/api/alerts/stream` | Server-sent events: `status`, then `alert` for each raise, resolve and test (see [Alerts](#alerts)). Not on the tunnel port |
| GET | `/api/alerts/status` · `/api/alerts/thresholds` | The counts and colour · the enabled thresholds (for graph lines) |
| GET | `/api/uptime?range=24h\|7d\|30d\|90d&buckets=96` | Availability for each slot and device: `availability`, `upSeconds`, `downSeconds`, `drops`, `buckets` (timeline, -1 for no data), `outages` |
| GET | `/api/uptime/heatmap?range=7d&mode=hour\|day&offset=minutes` | Offline minutes and drops per device by hour of the day or by day; `offset` is the viewer's offset from UTC |
| GET | `/api/metrics/history?range=5m\|1h\|24h\|7d\|30d\|90d` | Averages and peaks for the process and each slot |
| GET | `/api/reports/preview?period=daily\|weekly[&download=1]` · `/api/reports/data` | The health report as an HTML page (or a download) · as JSON |
| POST | `/api/reports/send` | `{"period":"daily","channels":["id"]}` (the schedule's channels if left out); returns the history entry with each channel's result |
| GET | `/metrics` | Prometheus text format (see [Prometheus and Grafana](#prometheus-and-grafana)). Needs the access key unless `OpenVP:MetricsPublic=true`; not on the tunnel port |
| GET · PUT | `/api/slots/{n}/signals/{name}` | One signal: `{slot, name, kind, value}` · set it from `1`, `true`, `"text"`, `{"value": 1}`, or plain `50%` / `pulse` (400 for a value that doesn't fit, 404 for an unknown signal, 409 with no program). The name must be URL-encoded |
| POST | `/api/slots/{n}/signals/{name}/pulse` | Pulse a digital signal (high, then low) |
| GET | `/api/slots/{n}/signals/{name}/stream` | Server-sent events: `event: value` with the current value, then `event: change` for each change (see [REST per signal](#rest-per-signal)) |
| GET | `/api/integrations` | Status of all five: MQTT (with `status`), webhooks, hooks, OSC, Art-Net, Prometheus |
| GET · PUT | `/api/integrations/mqtt` | Broker settings (`enabled`, `host`, `port`, `tls`, `username`, `clientId`, `baseTopic`, `homeAssistant`, `discoveryPrefix`) with `hasPassword`, `effectiveBase` and `status`. The PUT takes any of them plus `password` (kept if left out) or `clearPassword`; the password is never returned |
| GET · PUT | `/api/integrations/osc` · `/api/integrations/artnet` | `{listenPort, targetHost, targetPort}` · `{enabled, target, port, rateHz, listen}`, each with its `status` |
| GET | `/api/integrations/prometheus` | `{path, public, keyRequired, scrapes, lastScrape}` |
| GET · PUT | `/api/slots/{n}/integrations` | The slot's `mqtt`, `osc`, `artnet` signal lists and `webhooks` (a webhook is `{id, name, url, headers, secret, signal or expression, enabled}`; a secret is never returned, only `hasSecret`, and is kept when left out of a PUT, removed by `""`). A PUT replaces just the sections it contains; 400 says what is wrong |
| POST | `/api/slots/{n}/webhooks/{id}/test` | Send a sample event once and return the delivery |
| GET | `/api/webhooks/deliveries?slot=&max=` | The delivery log, newest first |
| GET · POST | `/api/hooks` | Incoming webhooks (`id`, `token`, `path`, `label`, `slot`, `allow`, `enabled`, `count`, `lastUsed`) · make one: `{"slot":1,"label":"Doorbell","allow":["Doorbell"]}` |
| PUT · DELETE | `/api/hooks/{id}` | Change `label`, `allow` or `enabled` · revoke (the token stops working at once) |
| any | `/cws/{n}` · `/cws/{n}/{path}` | A SIMPL# program's web-scripting (CWS) server, as the program defines it. **Needs the Signal permission on slot n, unless the slot's `cwsPublic` is on (then no sign-in); not on the tunnel port.** 404 when no server serves the path, 503 when the slot isn't running |
| POST | `/hooks/{token}` | **No access key; not on the tunnel port.** `{"signal":"Room_On","value":1}` or `{"pulse":"Button1"}`; 403 if the hook doesn't allow the signal, 404 for an unknown token, 429 when rate limited |
| GET | `/api/welcome` · POST `/api/welcome/dismiss` | `{"show":true}` until someone finishes or skips the first-run welcome screen; dismiss remembers that for everyone (kept in `data/welcome.json`) |
| GET / POST | `/api/shares` | List the active share links (id, token, `path` (`/s/{token}`), label, slot, IP ID, `kind` `ch5` or `test`, `hasPin`, created, expires, last used, `connected`) · create one with `{"slot":2,"ipId":"03","label":"Client","pin":"482913","expires":"1d"}` (`pin` optional, 4-8 digits; `expires` is `1h`, `1d`, `1w` or `never`) |
| DELETE | `/api/shares/{id}` | Revoke a link; open connections close within a few seconds |
| GET | `/api/panels` | The uploaded CH5 projects (slot, IP ID, name, files, size) |
| GET | `/api/panels/sg` | The stored smart-graphics projects (slot, IP ID, name, format, pages, objects) |
| GET · POST · DELETE | `/api/slots/{n}/panels/{ipid}/sg` | A smart-graphics project's parsed model with its report of what was left out · upload a `.vtz`, `.c3p`, `.xml` or `.json` as multipart `file` (Programmer; 400 with the reason if unreadable) · remove it |
| GET | `/api/slots/{n}/panels/{ipid}/sg/assets/{name}` | An image kept from the project (`imgN.png` and so on, from the model) |
| GET | `/emulate/{slot}/{ipId}/as/{targetSlot}/{targetIpId}/…` | A stored CH5 project served for the emulator, with the shim and the target slot and IP ID added to its pages (View) |
| GET | `/api/slots/{n}/autopanel` | The generated panel: groups of controls (`id`, `label`, `kind`, `driveName`, `feedbackName`, `value`), `controlCount`, `truncated` |
| GET | `/api/slots/{n}/layouts` · `/layouts/{name}` | Saved panel layouts of the slot (name, program, saved time, control count) · one layout as JSON |
| PUT · DELETE | `/api/slots/{n}/layouts/{name}` | Save a layout (`controls` keyed by control id with `x`, `y`, `w`, `h`, `label`, `hidden`; `groups`; `extras`; checked and clamped; Programmer) · delete it |
| GET | `/api/rack` | The rack view's data: slots, their devices with clients (transport, address, latency, history), EISC links, remote EISC links (`remoteEisc`: state and latency, no addresses), CIP status |
| GET · PUT | `/api/labs` · `/api/labs/{id}` | The [Labs](#labs) features with `enabled`, `warning`, `forcedBy` · Admin: `{"enabled":true}` |
| GET · POST | `/api/eisc-links` | Admin. [Remote EISC](#remote-eisc) links with their live `status`, incoming links and push targets · add `{"name","targetId","localSlot","localIpId","remoteSlot","remoteIpId","enabled"}` |
| PUT · DELETE | `/api/eisc-links/{id}` | Admin. Change · remove a link |
| GET · PUT · DELETE | `/api/hub-link` | Admin. The [hub](docs/hub.md) link: its state and settings · change any of `{"enabled","scope","slots"}` (`slots` null for all) · leave the hub |
| POST | `/api/hub-link/enroll` | Admin. Join a hub: `{"url","code","scope","slots"}` |
| GET · POST | `/api/cip-probes` | Admin. The [CIP device probes](#cip-device-probe) and whether the Labs switch is on · start one: `{"host","port","ipId","signOn":"long"\|"short","waitSeconds"}` (409 while off) |
| GET · DELETE | `/api/cip-probes/{id}` | Admin. A probe's records after `?since=` (at most `?max=`, default 500), its command joins and log · disconnect and remove it |
| POST | `/api/cip-probes/{id}/joins` | Admin. Send a feedback join: `{"kind":"digital","join":3,"value":true}` (or `"join":"so5.a2"`; `smartObject` optional) |
| WS | `/ws/eisc?slot=N&ipid=XX` | The link socket the other OpenVP connects to. Needs scope `eisc-link` (or Admin); 404 while Remote EISC is off in Labs; 403 outside the token's slots; 409 if the IP ID isn't an EISC |
| GET | `/api/plugins` | [Plugins](#plugins) found, with permissions asked, status, commands, routes, recent log |
| POST | `/api/plugin-admin/{name}/enable` · `disable` | Admin. `{"permissions":[...]}` must list every permission the plugin asks for |
| ANY | `/api/plugins/{name}/{path}` · `/api/plugins/{name}/ui/{file}` | A running plugin's own routes (GET: View, others: Operate) and its page |
| GET | `/api/compat` | The [compatibility dashboard](#compatibility-dashboard-and-the-one-click-report): programs, everything logged by category, panel features, counts |
| POST | `/api/report/draft` · `/api/report/url` | Compose the issue text from `{"slot":N}` or `{"items":[{"kind","name"}]}` · fit edited `{"title","body"}` into a GitHub address and flag private-looking text. Nothing is sent |
| GET · POST | `/api/examples` · `/api/examples/{id}/load` | The [examples](#examples) · Programmer: `{"slot":N,"replace":false}` |
| POST / DELETE | `/api/slots/{n}/panels/{ipid}/ch5` | Upload a `.ch5z` as multipart `file` (replaces any project there; 400 with the reason if it is refused) · remove the project |
| GET | `/api/network` | This computer's LAN addresses, for building a link someone else can reach |
| GET | `/api/tunnel` | Internet access: `state` (`off`, `downloading`, `starting`, `on`, `error`), `url`, `message`, `needsDownload`, `available`, recent `cloudflared` output |
| POST | `/api/tunnel/start` · `tunnel/stop` | Start the tunnel (`{"download":true}` also allows downloading `cloudflared` if it isn't installed; without it you get `needsDownload`) · stop it and kill `cloudflared` |
| GET / WS | `/s/{token}` · `/s/{token}/ws` · `/s/{token}/app/…` · `/s/{token}/status` | What a link holder uses (no access key; the token and PIN are the credential). `410` once the link has expired or been revoked. `POST /s/{token}/pin` checks a PIN |
| GET | `/api/info` | No login needed. Version, slot count, `auth` (a login is needed), `authenticated`, `users` (any exist), `me` (`name`, `kind`, `role` or `scope`, `perms`, `slots`), `oidc`, `localExempt` and `https` |
| POST | `/api/login` · `/api/logout` | `{"key":"..."}` (the access key) or `{"user":"...","password":"..."}`; sets or clears the login cookie. 401 wrong, 429 locked or too many tries |
| POST | `/api/me/password` | `{"current":"...","new":"..."}`: change your own password (your other sessions end) |
| GET | `/api/login/oidc?next=/` · `/api/login/oidc/done` | Start and finish a [single sign-on](#single-sign-on-openid-connect) login (the provider calls back `/signin-oidc`) |
| GET · POST | `/api/users` | Admin. The users with `role`, `slots`, `source`, `locked`, `lastLogin` · add `{"name":"sam","password":"…","role":"programmer","slots":[1,2]}` (`slots` empty or missing is all) |
| PUT · DELETE | `/api/users/{id}` | Admin. Change `role`, `slots`, `disabled`, `display` (400/409 if it would leave no Admin) · delete |
| POST | `/api/users/{id}/password` · `unlock` · `signout` | Admin. Set a new password · clear a lock-out · end every session of the user |
| GET · POST | `/api/tokens` | Admin. The [tokens](#api-tokens) (`scope`, `slots`, `expires`, `lastUsed`, `status`; never the value) · make one `{"name":"CI","scope":"programmer","slots":[1],"expiresInDays":30}`; the answer has the `token` once |
| DELETE | `/api/tokens/{id}` | Admin. Revoke (or, for one already revoked or expired, remove it from the list) |
| GET · PUT | `/api/security` | Admin. `localExemption`, `sessionIdleMinutes`, `sessionAbsoluteHours`, `lockoutAttempts`, `lockoutMinutes`, `auditMaxMegabytes`, `auditMaxDays` and counts |
| GET · PUT | `/api/https` | Admin. Certificate details and listening state (`restartNeeded`) · `{"enabled":true,"port":8443,"redirect":false}` |
| POST | `/api/https/self-signed` · `upload` · `acme` · GET `/api/https/certificate` | Admin. `{"host":"openvp.example"}` makes a certificate · multipart `file` (.pfx, or PEM with `key`) and `password` · `{"domain":"…","email":"…","staging":false,"enabled":true}` asks Let's Encrypt · the public certificate (`.cer`; any signed-in user) |
| GET · PUT | `/api/oidc` | Admin. The [single sign-on](#single-sign-on-openid-connect) settings (`authority`, `clientId`, `hasSecret`, `scopes`, `roleClaim`, `mappings`, `defaultRole`, `allowedDomains`) · change them (`clientSecret` is kept if left out) |
| GET | `/api/audit?user=&action=&q=&slot=&from=&to=&limit=` | Admin. [Audit log](#audit-log) entries, newest first, with the `head` hash |
| POST | `/api/audit/verify` · GET `/api/audit/download` | Admin. Check the hash chain (`ok`, `entries`, `files`, `message`, `file`, `line`) · the same filters as CSV |
| GET | `/api/locks` · `/api/presence` | The [locked slots](#slot-lock-and-presence) · who has each slot open (`name`, `initials`, `kind` `debugging` or `viewing`, `me`) |
| POST · DELETE | `/api/slots/{n}/lock` | Technician and up. `{"reason":"Live event","hours":4}` (or `"expires"`) locks the slot (409 if someone else has) · unlock (403 unless you made it or are an Admin) |
| GET | `/.well-known/acme-challenge/{token}` | No login. Answers a Let's Encrypt check while a certificate is being requested |

The features under [Looking after live rooms](#looking-after-live-rooms), the log on disk, scripts, triggers, test rigs, random and mutation testing, soak tests, version search, side by side and staged deploys list their endpoints and permissions on their own pages in [`docs/`](docs).

## Development

```bash
dotnet build
dotnet run --project tests/OpenVP.Tests          # dependency-free test runner
./tools/regen-facades.sh                         # after adding public types to OpenVP.SimplSharp
```

If a program fails with "needs Crestron assemblies OpenVP has no facade for: X", add `X` to `tools/facade-names.txt` and run the script.

## Roadmap

- More SIMPL# API: `SftpClient`/`ScpClient`, CWS web sockets
- The rest of the SIMPL logic library, and confirming the *documented* symbols' pins and codes with the symbol survey (see [docs/symbols.md](docs/symbols.md))
- Confirm IP ID storage from real `.smw` files
- Validate CIP against real touch panels; remote EISC has only been tested between two OpenVP servers (Labs), not against a real processor or a real EISC
- Try the features for [live rooms](#looking-after-live-rooms) in real rooms with real devices
- Try the [CIP device probe](#cip-device-probe) against a real processor: confirm the device sign-on, work out any handshake frames it records, and map a first device (DM-NVX) one join at a time
- **Run compiled SIMPL Windows programs (`.lpz`) directly** so every program works, with or without its source. Progress:
  - [x] Read the package, IP table, compiled logic (`.bin`) and signal names (`.sig`). Checked against 101 real programs; see [docs/lpz-format.md](docs/lpz-format.md)
  - [x] **Inspect .lpz** in the web console: what's in a program and how much of it OpenVP can run
  - [x] Map compiled primitives to SIMPL symbols (matched across 36 programs that ship their source)
  - [x] Run compiled logic: 36 primitive types so far, plus IP devices (panels, EISC, DM/NVX joins) and permanent strings. **Load a `.lpz` like any other program**
  - [ ] Remaining primitives (Truth Table, Analog RAM, Analog Scaler, Analog to Serial, crosspoint routing, …)
  - [x] Run compiled SIMPL+ modules (.NET) through a clean-room `SplusObjects` / `SplusLibrary`: events, PUSH/RELEASE/CHANGE, WAIT, DELAY, MakeString, parameters, files, sockets. On a 230-module production program every module loads
  - [ ] Confirm behavior against a real processor (side-by-side signal traces)

## Contributing

Contributions are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md) and the [code of conduct](CODE_OF_CONDUCT.md). Please report security problems privately as described in [SECURITY.md](SECURITY.md).

## License

MIT. See [LICENSE](LICENSE). The desktop app bundles Electron and other open-source packages under their own licenses.
