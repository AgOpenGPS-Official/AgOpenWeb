# AgOpenWeb — Linux

One bundle (`agopenweb-linux-x64.tar.gz`, or `-arm64`), two ways to run it:

- **The desktop app** (the default): one window that starts the guidance host **and** shows
  the guidance UI on this PC in an embedded WebView, as on Windows and macOS.
- **A service** (for a box in the cab with no screen of its own, a mini-PC or an SBC): the
  same host as a systemd daemon, with no window. Operators use a browser (a tablet, or a
  local chromium kiosk at `http://localhost:5174`).

Either way the host serves `http://<this-pc-ip>:5174` on the LAN, so tablets and phones connect
in a browser. It's self-contained: no .NET install needed.

A Pi with the AOW HAT gets its own bundle, `agopenweb-hat-linux-arm64.tar.gz`
(`package.sh --hat`, [`hat/README.md`](hat/README.md)): the service only, built without the
launcher.

## The desktop app

```bash
tar xzf agopenweb-linux-x64.tar.gz && cd agopenweb-linux-x64
./run.sh           # run in place
./install.sh       # or: add an application-menu entry (per-user, no sudo)
```

A maximized window opens, starts the in-process host, and fills itself with the web UI once
the host is up. `./install.sh --uninstall` removes the menu entry and the installed copy (your
field data under `~/Documents/AgOpenWeb` is left untouched).

### Requirements

The embedded WebView renders through a **system WebKit**, so that (and a few GUI libraries)
must be present. Install them with your package manager (names vary by distro). On
Debian/Ubuntu:

```bash
sudo apt-get install \
  libwebkit2gtk-4.1-0 libsoup-3.0-0 \   # embedded WebView (WebKitGTK backend)
  libicu-dev \                          # .NET globalization (ICU) — host won't start without it
  libfontconfig1 libgl1                 # SkiaSharp (boundary-imagery compositing)
```

- **WebView backend.** The launcher window is Photino.NET over **WebKitGTK**
  (`libwebkit2gtk-4.1`, which pulls `libsoup-3.0`). If the window opens but stays blank, the
  WebKit runtime is missing. The service does not need it.
- **ICU** is a hard `.NET` dependency: without `libicu` the host won't start at all. The
  versioned package name differs by release (`libicu76`, `libicu72`, …); `libicu-dev` pulls
  the current one.
- **libfontconfig1 + libgl1** back SkiaSharp's boundary-imagery compositing. Missing them
  leaves the aerial background blank but the host still runs.

A start failure (missing WebKit, port in use, …) is written to
`/tmp/agopenweb-launcher-error.log`.

### Notes

- **Closing the window stops the host** and saves your config + field state first.
- Field data, vehicles, tools and config live under `~/Documents/AgOpenWeb`, so they survive
  replacing the program folder on update.
- The window hosts the backend **in-process**; there is no separate service. The same exe is
  the cross-platform app: `app/AgOpenWeb.Desktop --headless` runs it as a display-less daemon,
  `--launcher` forces the in-window WebView launcher. The UI is always the web app — there is
  no native UI.

## The service

From a terminal, in the extracted bundle:

```bash
sudo ./install.sh --service
```

This installs the bundle's `app/` to `/opt/agopenweb`, creates the `agopenweb` service user
(in `dialout` + `can` for serial/CAN device access), installs the libraries it needs (ICU,
libfontconfig, libGL; not WebKit) and installs + enables `agopenweb.service`. The host
auto-starts on boot. Background and rationale:
[`Plans/Ideas/DEPLOYMENT_PATTERNS.md`](../../Plans/Ideas/DEPLOYMENT_PATTERNS.md).

`install.sh --service` hands everything after it to `install-service.sh`. From a checkout
with the .NET 10 SDK that script also publishes the build itself
(`sudo deploy/linux/install-service.sh`, `--arch arm64` for a 64-bit ARM SBC); `--no-build`
reinstalls the unit only.

### Operate

```bash
journalctl -u agopenweb -f          # live logs
systemctl status agopenweb          # state + last lines
systemctl restart agopenweb         # restart
sudo ./uninstall-service.sh         # remove (keeps field data)
sudo ./uninstall-service.sh --purge # remove everything incl. /home/agopenweb
```

Browse to `http://<box-ip>:5174`.

### What the unit gives you

- **`Type=notify` + `WatchdogSec=30`** — the host signals readiness (systemd marks
  the unit started only once the browser endpoint is live) and pets a hardware
  watchdog via `sd_notify` (`SystemdWatchdogService`); a wedged host is killed and
  restarted.
- **`Restart=always`** — the brain comes back after a crash.
- **No wait for the network** — the host starts without one (it would cost ~16 s of boot
  on Wi-Fi); modules are found and NTRIP connects once a network comes up (#385).
- **journald logging**, dedicated unprivileged user, and moderate hardening
  (tighten per site — see comments in `agopenweb.service`).

### Paths

| Path | Contents |
|------|----------|
| `/opt/agopenweb` | published program (self-contained) — REPLACED on every update |
| `/home/agopenweb/AgOpenWeb` | field data + profiles + config (`AGOPENWEB_DATA`) — kept across updates |
| `/etc/systemd/system/agopenweb.service` | the unit |

Updates only ever touch `/opt/agopenweb` (with a `/opt/agopenweb.old` backup). All
operator data lives under `/home/agopenweb` (the `agopenweb` service user's home,
via the `AGOPENWEB_DATA` env var the unit sets), so fields/tools/vehicles/config survive
every install. The data home is **world-readable but daemon-write-only**
(`0755` + `UMask=0022`): any login user can `cd /home/agopenweb/AgOpenWeb` to
browse or back up the fields, but only the service can modify them (no accidental
corruption while it runs). To run the host by hand outside systemd against the same data,
set `AGOPENWEB_DATA=/home/agopenweb`. To put data elsewhere (home dir, USB/SSD, NFS),
point `AGOPENWEB_DATA` at it.

### Notes

- **ICU (libicu) is required.** .NET's globalization needs it and it is NOT bundled in
  the self-contained publish, nor shipped by default on minimal images (Armbian / Debian
  Trixie, etc.). Without it the host won't start at all (`System.Globalization` throws on
  load). The service installer apt-installs the right `libicuNN` (resolved per Debian release, e.g.
  `libicu76` on Trixie), falling back to `libicu-dev`. On a non-apt distro install libicu
  manually (or `libicu-dev` / `icu-devtools` both pull it in).
- The build is **not trimmed** — the steer wizard projects step ViewModels by
  reflection, which trimming would break. Self-contained-untrimmed is ~160 MB
  (bundles the .NET runtime; the launcher's Photino native library rides along but is
  never loaded by the service). The debug symbols (`.pdb`) are kept: a crash in the log
  then names the file and the line.
- A local kiosk display is a separate concern: install a minimal X/Wayland +
  `chromium --kiosk http://localhost:5174` as its own unit. The AgOpenWeb host
  itself needs no display.
- **Boundary imagery** (drawing a field boundary on the satellite map) composites
  Bing tiles with SkiaSharp host-side, whose native lib links `libfontconfig` +
  `libGL`. The service installer apt-installs them; on a non-apt distro install them manually.
  If they're missing the host stays up (capture is crash-isolated) but the background
  is blank. Imagery also needs the board to reach `virtualearth.net` (internet).
