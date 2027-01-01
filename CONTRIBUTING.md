# Contributing to AgOpenWeb

Thank you for your interest in contributing to AgOpenWeb! This document lists features that need implementation and provides guidance for contributors.

## Getting Started

1. Fork the repository
2. Clone your fork locally
3. Build the project following instructions in `CLAUDE.md`
4. Open an issue for the change, or comment on an existing one, and wait for the maintainers to accept it
5. Create a feature branch off `develop` and implement
6. Submit a pull request targeting the `develop` branch, following the rules below

## Before you open a pull request

Most of the code that reaches this project is written with AI coding agents. Not every author checks what their agent wrote, and the CI checks don't find most of the bugs that get through. The harnesses do: they drive the app and compare what it does with and without the change. A bug a PR brings in is that PR's to fix. So **a PR is a complete package: the change, its tests and the proof it was tested.** These rules apply to everyone. The maintainers' own PRs need no harness round (rule 3): they follow the nightly harness runs and fix what those find in their work. Everything else applies to them too.

1. **An accepted issue first.** A feature or a change of behaviour starts as an issue that the maintainers have accepted, with its scope. A PR without one is not reviewed. The work on an accepted issue is its author's: the comment that comes with the `accepted` label asks them for the PR. A PR opened before these rules were posted (21 December 2026) doesn't need one: what it is for has already been settled in its review.
2. **The whole feature in one PR.** There's no size limit. A feature isn't delivered in pieces, so it can be tested and reviewed as a whole.
3. **A clean harness round, in the PR** (from the first sprint after Release 1; not for the maintainers' PRs). Run the harness round in your own fork. The round runs your branch merged into develop side by side with develop itself, and confirms any finding that appears only with your change. Fix what it finds. The round adds the signed report it produces as the PR's last commit. A required check verifies the report: its signature, that the round's tooling is develop's, that it tested your branch merged into develop, that it is less than 2 days old, and that it has no new findings. A PR without a passing check is not reviewed. How to run a round, read its result and fix what it finds: [Docs/HARNESS_ROUND.md](Docs/HARNESS_ROUND.md). The eleven harnesses it runs are described in [Docs/HARNESSES.md](Docs/HARNESSES.md).
4. **The PR brings its own tests.** A fix has a unit test that fails on `develop` and passes with the fix. A feature has unit tests, plus a scenario in the harness for its area ([Docs/HARNESSES.md](Docs/HARNESSES.md)) that drives it, so every later round keeps it working.
5. **The architecture rules hold.** `ArchitectureTests`, the MainViewModel surface test and the hot-path budgets fail a PR on their own. Don't raise a budget to make a PR pass. The rules are in [Docs/ARCHITECTURE.md](Docs/ARCHITECTURE.md) and below.
6. **The author answers for the PR.** Findings and review comments go back to the author, who fixes them. The maintainers don't fix a contributor's PR.
7. **Only AgOpenWeb's own code.** A change to another project (SharpIsoTerm, AgIsoStack++, a module's firmware) goes to that project, through its own issues and pull requests. AgOpenWeb takes its libraries only as their released packages: never a patch file, a script that patches a checkout, or code behind a compile switch that CI doesn't build. Once the change is in a release, an AgOpenWeb issue can propose using it. An add-on is another project too: its logic and UI stay in its own card and use only AgOpenWeb's public interfaces ([Docs/ADD_ON_CARDS.md](Docs/ADD_ON_CARDS.md#the-boundary-between-an-add-on-and-agopenweb)).
8. **A change to the navigation brings its walk report** (from now on, everyone's PRs). The navigation is the U-turn planner, guidance, tracks and the GPS cycle: `Shared/AgOpenWeb.Services/YouTurn/`, `Services/Track/`, `Services/Pipeline/`, `Models/Guidance/` and `Models/Track/`. A PR that changes any of them carries the report of the planner's corpus walks, run by its author: `develop` against the PR, with every difference explained in the PR. A new rule break or fault stops the PR. The maintainers read the report; they don't run the walks for you. How to run them and what the report holds: [Docs/HARNESS_ROUND.md](Docs/HARNESS_ROUND.md#a-walk-report-for-a-change-to-the-navigation).

What the maintainers do: accept or decline the issue before any code is written and review a PR whose check has passed. The review asks whether the change is wanted, whether it's in scope and whether it's built to these rules.

**Until Release 1** only defect fixes are merged. Enhancements are labelled `enhancement` and wait for the sprints after the release ([Plans/SPRINTS_AFTER_R1_PLAN.md](Plans/SPRINTS_AFTER_R1_PLAN.md)). Each open PR is reviewed when its sprint starts, as a complete package from that day.

## Branch Strategy

- **`master`** - Stable releases only
- **`develop`** - Active development branch, PR target for all new work
- **Feature branches** - Create `feature/your-feature` off `develop` for each issue

## Key Documents

- **[Docs/ARCHITECTURE.md](Docs/ARCHITECTURE.md)** - Full architecture documentation: service communication, state management, domain models, data flow diagrams
- **[CLAUDE.md](CLAUDE.md)** - Build commands, key files reference, common development tasks

**CLAUDE.md is kept by the maintainers.** It is the working context of their Claude Code sessions, so a PR from anyone else must not change it (CI fails one that does). Put what a reader needs in the code's comments, the docs or the PR description; keep notes for your own sessions in `CLAUDE.local.md`, which git ignores.
- **[PGN.md](PGN.md)** - UDP packet protocol for hardware communication

## Architecture Overview

- **Shared code**: Located in `Shared/` folder
  - `AgOpenWeb.Models/` - Data models
  - `AgOpenWeb.Services/` - Business logic
  - `AgOpenWeb.ViewModels/` - `MainViewModel`, the headless control brain
  - `AgOpenWeb.RemoteServer/` - Embedded web server + the web client (`wwwroot`): the only UI
  - `AgOpenWeb.RemoteWiring/` - Boots the backend; routes web commands to the ViewModel

- **Platform code**: Located in `Platforms/`, a thin web-view shell each
  - `AgOpenWeb.Desktop/` - Windows/macOS/Linux (Photino.NET window, or headless daemon)
  - `AgOpenWeb.iOS/` - iOS/iPadOS (WKWebView)
  - `AgOpenWeb.Android/` - Android (WebView + foreground service)

### Cross-Platform Parity Rule

**All code MUST go in `Shared/` unless it requires platform-specific APIs.** This is a hard architectural requirement, not a preference. Putting code in a single platform folder means the other platforms lose that feature.

**What goes in `Shared/`:** the web client (`wwwroot`), the view model, services, models, the web command wiring, UI strings.

**What goes in `Platforms/`:** the process entry point, the web-view shell (startup, keep-screen-on, external links), DI container setup, and platform services (battery, data root, imagery capture process).

**Example violations fixed in #187-192** (in the native-UI days, but the rule is the same): status bar indicators that existed only on Desktop, localization init that ran only on Desktop, a flag placement banner only on Desktop, screenshot capture duplicated across all three platforms.

## MVVM Discipline

AgOpenWeb follows strict MVVM layering. An earlier refactor cleaned up significant violations of this pattern — regressions are not welcome.

> **Pipeline computes, ViewModel coordinates, View binds.**

### What goes where

- **Services / pipeline** (`AgOpenWeb.Services/`): all domain computation. Geometry, guidance math, coordinate conversion, coverage painting, section logic, pathing, state machines. These are the units under test.
- **Models** (`AgOpenWeb.Models/`): data shapes. `*WorkingState` POCOs, `*State : ObservableObject` mirrors, records, DTOs, geometry primitives. Behavior is limited to pure helpers (e.g., `GeometryMath`).
- **ViewModels** (`AgOpenWeb.ViewModels/`): orchestration only. Expose bindable properties, wire commands to services, translate user intent into intents/service calls. ViewModels are thin.
- **Web client** (`AgOpenWeb.RemoteServer/wwwroot/`): presentation. It receives state frames and sends `id|arg` commands; it never computes guidance.

### Rules

1. **No domain computation in the ViewModel.** If you find yourself writing geometry, distance math, pathing, or multi-step business logic inside a `*ViewModel.cs`, stop — move it to a service and call the service from the VM. The VM's job is to coordinate, not to compute.
2. **No domain logic in the web client.** The client (`wwwroot/js/`) renders what the host sends and sends commands back. Don't recompute guidance, coverage or geometry in the browser.
3. **Commands stay thin.** A command delegate should read as *"ask service X to do Y, optionally push an intent, optionally show a prompt."* If it's longer than that, the body belongs in a service method.
4. **No direct `State.*` mutation from commands for pipeline-owned state.** Push an intent through `IPipelineIntents` — see the Threading Model section. UI-only state (dialog visibility, panel position) is fine to mutate directly.
5. **No ViewModel references from services.** Services expose interfaces, raise events, or return results. The ViewModel subscribes/consumes. Dependency flows one direction.

### Why this matters

Services are unit-testable without a dispatcher, a view, or a mocked VM. Once computation leaks into the VM, that testability is gone and the VM becomes a 3000-line god object — the exact problem the earlier refactor fixed. Keep the layers clean.

## Threading Model

AgOpenWeb uses a strict one-way data flow driven by a dedicated background cycle worker. This is a hard architectural requirement, not a convention — violating it reintroduces the AgOpenGPS/WinForms failure mode where domain logic races on the UI thread.

![Threading model](Plans/Completed/threading_model.svg)

See [`Plans/Completed/threading_model_overview.svg`](Plans/Completed/threading_model_overview.svg) for the full picture (current → phases → target in one frame) and [`Plans/Completed/THREADING_MIGRATION_PLAN.md`](Plans/Completed/THREADING_MIGRATION_PLAN.md) for the historical migration plan (now complete).

### The invariant (non-negotiable)

> **Per-cycle GPS pipeline work runs on a dedicated cycle worker** (`Task.Run` per tick, with single-cycle-in-flight back-pressure via `Interlocked`). It does **not** run on the UI dispatcher, and it does **not** run on any I/O thread — UDP receive, NMEA parse, file watcher. I/O threads parse, hand off, and return immediately.

Only the cycle-worker failure mode is survivable: back-pressure drops the *next* tick, the current cycle completes uninterrupted, I/O and UI keep running. Running cycle work on the UI dispatcher drops frames during turns (violating the 24 FPS floor); running it on the UDP receive thread stalls packet ingestion and can lose fixes.

### Two state types per domain

- **`*WorkingState`** — plain POCO/record. Owned by the cycle worker. Mutated freely on the background thread. No `ObservableObject`, no `PropertyChanged`, no UI awareness. Single-writer.
- **`*State : ObservableObject`** — the UI-bound type. A one-way mirror. **The only writer is `ApplyGpsCycleResult` on the UI thread.** No service writes to it directly.

### Data flow

**Cycle → UI (snapshots):** Cycle worker mutates `*WorkingState` during a tick → builds an immutable `GpsCycleResult` snapshot at end of tick → posts to the UI dispatcher → `ApplyGpsCycleResult` writes the snapshot fields onto `State.*`, firing `PropertyChanged` and updating bindings.

**UI → Cycle (intents):** UI command writes to a thread-safe intent field/queue (`IPipelineIntents`) → cycle worker drains intents at the start of each tick → reacts on that tick → result appears in the UI on the same cycle's snapshot.

### Three rules, no exceptions

1. **Cycle worker never touches `*State : ObservableObject`.** Only `*WorkingState`.
2. **ViewModel never mutates `*State` from a service callback.** Only `ApplyGpsCycleResult`.
3. **UI commands push intents, they don't reach into cycle-worker state.**

### Common patterns to follow

- Adding a new domain state: create a `FooWorkingState` POCO, extend `GpsCycleResult` with a `Foo` snapshot record, mirror it in `ApplyGpsCycleResult`.
- Adding a new UI command that changes pipeline behavior: define a method on `IPipelineIntents`, push from the command, drain at the start of the cycle.
- Adding a new service that reads GPS/position: take `*WorkingState` as a parameter, don't inject `ApplicationState`. A service that needs field facts off the UI thread gets them pushed from the ViewModel as plain values (the pipeline's `SetLocalPlane` / `SetBoundary` / `SetHeadlandOn`, section control's `SetFieldContext`); a one-off read on the UI thread hands over a capture (`RuntimeStateCapture` for the bug-report dump).
- Avoid writing to `State.YouTurn`, `State.Guidance`, `State.Vehicle`, `State.Section` from anywhere except `ApplyGpsCycleResult`.

## Persisted numeric / date strings

Anything that lands on disk or on a wire (file I/O, NMEA / PGN packets,
NTRIP HTTP, AgShare uploads, ISO-XML, UDP) **must** format and parse
numbers and dates with `CultureInfo.InvariantCulture`. Without it,
`(42.0308).ToString("F8")` produces `"42,03080000"` in fi-FI / sv-SE /
de-DE / ..., which can break GPS NMEA parsing, PGN packet construction,
saved field metadata, or any other code that round-trips strings
between machines or processes.

The `CA1305` analyzer (`Specify IFormatProvider`) fences this. It is
enabled solution-wide as a **warning** for visibility, and promoted to
**error** in the persistence- and wire-format-shaped paths via
`.editorconfig` globs (`Services/Fields/`, `Services/AgShare/`,
`Services/IsoXml/`, `Services/Tram/`, `Services/Pipeline/`,
`Services/AutoSteer/PgnBuilder.cs`, `Services/NmeaParser*.cs`,
`Services/NtripClientService.cs`, `Services/FieldPlaneFileService.cs`,
`Simulators/**/Modules/`).

If you add a new persistence sink, either drop it under one of those
folders or extend the `.editorconfig` glob list. UI display code is
free to use `CurrentCulture` (be explicit about it though — pin one
or the other, never the implicit default).

## What Needs Doing

Open work is tracked on the [AgOpenWeb project board](https://github.com/orgs/AgOpenGPS-Official/projects/16). Pick a card, comment on the linked issue to claim it, and wait for the maintainers to accept it before you start. Then open your PR against `develop`, following [the rules above](#before-you-open-a-pull-request).

## Translations

UI strings live in `Shared/AgOpenWeb.RemoteServer/wwwroot/i18n/en.json` (generated) and one JSON file per language, translated on the shared [AgOpenGPS Weblate project](https://hosted.weblate.org/engage/agopengps/) once the component is set up. Please don't hand-edit language files in PRs. How to add strings, and the Weblate settings, are in [Docs/TRANSLATIONS.md](Docs/TRANSLATIONS.md).

## How to Implement a Button Feature

1. **Add the button** in `Shared/AgOpenWeb.RemoteServer/wwwroot/index.html` (or build it in the feature's script in `wwwroot/js/`), written in English; its style goes in that area's file in `wwwroot/css/`. Which file holds what, and how the scripts load, is in [Docs/WEB_CLIENT.md](Docs/WEB_CLIENT.md).

2. **Send a command** from the feature's script:
   ```js
   document.getElementById('my-feature').addEventListener('pointerdown', e => {
     e.stopPropagation(); transport.send('mything.do');
   });
   ```

3. **Route it** in `Shared/AgOpenWeb.RemoteWiring/RemoteServerWiring.cs` to a ViewModel command or method (a `config.set` key goes in `RemoteServerWiring.Helpers.cs`). Every command needs control: a browser without it is an observer that sees everything and changes nothing. Only a request that changes no setting, data or machine state may go in `ObserverIds` (`RemoteServerWiring.Helpers.cs`).

4. **Show new state** by adding it to the DTO in `RemoteServer/Contracts.cs`, filling it in `SceneProjector`, encoding it in `WireCodec.cs` and decoding it in the same order in `wwwroot/transport.js`, then rendering it in the feature's script.

5. **Strings:** run `Tools/i18n-extract.py` so `en.json` includes any new text (CI checks this).

## Licence headers

AgOpenWeb is licensed under the Apache License 2.0 ([LICENSE.md](LICENSE.md)). Every `.cs`, `.js`, `.py` and `.sh` file starts with this header, in the file's comment syntax (after the `#!` line in a script):

```csharp
// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
```

Don't copy the header from a file nearby, and don't add another licence's notice. `Tools/license-headers.py` adds the header to new files; CI runs it with `--check` and fails on a missing or changed header, or on another licence named in a source file or document. Code under a different licence (such as `wwwroot/vendor`) needs a maintainer's agreement first.

## Questions?

Open an issue on GitHub or reach out to the maintainers.
