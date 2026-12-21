# AgOpenWeb

> **Active passive guidance branch for D-T25** · [feature/passive-guidance](https://github.com/D-T25/AgOpenWeb/tree/feature/passive-guidance)
>
> Use this branch for new passive guidance work. Earlier passive and Twol branches are retained for reference.
> The default branch is still `develop`. The badges below describe the upstream project.
>
> [Setup and receiver requirements](Docs/PASSIVE_GUIDANCE_README.md) · [Validation results](Docs/PASSIVE_GUIDANCE_README.md#tests-and-current-validation) · [Run the test course](Tests/AgOpenWeb.VehicleToolScenarios.Tests/README.md#passive-guidance-course)
>
> Experimental. Predictive drawbar corrections and calibration are simulator-only. Field validation is pending.

[![CI](https://github.com/AgOpenGPS-Official/AgOpenWeb/actions/workflows/build-and-release.yml/badge.svg?branch=develop)](https://github.com/AgOpenGPS-Official/AgOpenWeb/actions/workflows/build-and-release.yml)
[![Translation status](https://hosted.weblate.org/widget/agopengps/agopenweb/svg-badge.svg)](https://hosted.weblate.org/projects/agopengps/agopenweb/)

[![Beta build](https://img.shields.io/github/release-date-pre/AgOpenGPS-Official/AgOpenWeb?label=beta%20build&style=for-the-badge&color=brightgreen)](https://github.com/AgOpenGPS-Official/AgOpenWeb/releases/tag/beta)

> **🛠️ Contributing? Read [the rules for a pull request](CONTRIBUTING.md#before-you-open-a-pull-request) first.**
> A change starts as an issue the maintainers have accepted. The PR delivers the whole change and its own tests, and the author fixes what review finds.
> After Release 1, every PR also carries the report of a clean harness round, run in the author's fork. A PR without one is not reviewed.

> **⬇️ Download the [Beta build](https://github.com/AgOpenGPS-Official/AgOpenWeb/releases/tag/beta). It is rebuilt from `develop` as fixes land and has all the latest fixes. Please install it, and check the problem still happens on it, before you open an issue.**

Cross-platform agricultural GPS guidance — a rewrite of [AgOpenGPS](https://github.com/farmerbriantee/AgOpenGPS) using HTML/JS, .NET 10, and C#. The UI is a web page served up by the backend host and shown in each platform's own web view.

## Download & run

Get the [**Beta**](../../releases/tag/beta) build. It is rebuilt from `develop` on demand and
daily when there are changes, and it is the build to use and report issues against. Everything is a self-contained app (no .NET install needed). Pick the set that matches how you'll run it — in
every mode the host also serves `http://<host>:5174` on the LAN, so cab phones/tablets connect
in a browser.

**🖥️ Desktop** — a window with the guidance UI (host runs in-process):

| OS | Download | Run |
|---|---|---|
| Windows x64 | `agopenweb-win-x64.zip` | run `AgOpenWeb.Desktop.exe` |
| macOS (Apple silicon) | `agopenweb-macos-arm64.dmg` | drag to Applications, launch |
| Linux x64 / arm64 | `agopenweb-launcher-linux-<arch>.tar.gz` | `./run.sh` |

**🛰️ Headless** (Linux + Windows) — no window; UI in a browser at `http://<host>:5174`, auto-starts
on boot (for an in-cab mini-PC / SBC):

| OS | Download | Install |
|---|---|---|
| Linux x64 / arm64 | `agopenweb-linux-<arch>.tar.gz` | `sudo ./install.sh --from app` (systemd) |
| Windows x64 | `agopenweb-win-x64.zip` | `install-service.cmd` → Run as administrator (Windows Service) |

**📱 Mobile** — all-in-one (host + UI on the device):

| Device | Download | Install |
|---|---|---|
| Android | `agopenweb-android.apk` | sideload |

Each download's bundled `README` lists the prerequisites (e.g. the WebView2 Runtime on Windows,
WebKitGTK on Linux).

## Platforms

- Windows x64
- macOS x64 / ARM64
- Linux x64 / ARM64
- Android
- iOS (sideload)

## Tech stack

- **UI:** HTML/JS web client with CanvasKit (Skia WebAssembly); shown in WebView2 / WKWebView / WebKitGTK on desktop (Photino.NET), WKWebView on iOS, WebView on Android
- **Control brain:** `MainViewModel` with CommunityToolkit.Mvvm, driven by the web client
- **Runtime:** .NET 10
- **Architecture:** shared backend on every platform; the platform projects are thin web-view shells
- **Testing:** NUnit, NSubstitute

## Experimental passive implement guidance

This branch includes passive implement draft correction for straight AB and supported
saved curved passes. Implement GPS has a separate UDP 9990 listener. Set the
drill-side AiO to **Module role → Implement**; Renato's v4.5 Teensy firmware sends its GPS
stream there. The tractor GPS ports remain dedicated to tractor guidance. This follows the
separate-port approach in [Renato's PR 484](https://github.com/renatorgr/AgOpenWeb/pull/484).
For two RTK receivers on that network, enable **Network IO → Broadcast corrections** so both
receivers get RTCM. The feature is off by default and has not been validated on a tractor or
drill.

See [the passive guidance README](Docs/PASSIVE_GUIDANCE_README.md) for GPS setup, settings,
operating gates, tests, known limits, and licensing notes. For receiver-specific setup, see
[GPS_RECEIVERS.md](Docs/GPS_RECEIVERS.md).

## Building from source

Prerequisites: .NET 10 SDK

```bash
# Desktop (Windows/macOS/Linux)
dotnet build Platforms/AgOpenWeb.Desktop
dotnet run --project Platforms/AgOpenWeb.Desktop

# Android
dotnet build Platforms/AgOpenWeb.Android

# Run tests
dotnet test
```

See [BUILD.md](BUILD.md) for platform-specific setup, and `deploy/{linux,windows,macos}/` for the
packaging scripts that produce the release bundles above.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the architecture overview, feature list, and how to get
started.

To help translate the UI, no code is needed: join in on [Weblate](https://hosted.weblate.org/projects/agopengps/agopenweb/). See [Docs/TRANSLATIONS.md](Docs/TRANSLATIONS.md).

## License

[Apache License 2.0](LICENSE.md)
