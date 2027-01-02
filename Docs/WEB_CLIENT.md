# The web client

The web client is the whole UI: plain HTML, CSS and JavaScript in
`Shared/AgOpenWeb.RemoteServer/wwwroot`, served by the host and shown by every head's web view
(or any browser on the LAN). There is no framework and no build step: the browser loads the
files as they are in the repo.

```
wwwroot/
├── index.html      the page: every panel's markup, then the scripts in load order
├── css/            the styles, one file per area
├── js/             the client, one file per feature
├── transport.js    the WebSocket and the binary frames (pairs with WireCodec.cs)
├── i18n.js         the translation loader; i18n/<lang>.json the strings
├── vendor/         CanvasKit (Skia in WebAssembly), bundled for offline use
├── icons/, sounds/
└── manifest.webmanifest
```

## The screen it is made for

A 10" tablet in landscape: the reference is the Panasonic Toughpad FZ-G1 (10.1", 1920×1200 at
150% scaling, so 1280×800 CSS pixels). Layout is judged and fixed on that screen and larger
landscape ones; smaller screens, portrait and phones are out of scope. A handheld screen would
want a layout of its own with fewer, larger controls, not this one made smaller. The web client
harness checks the target screen (`Tests/AgOpenWeb.WebClientScenarios.Tests`, S1).

It is used with a finger. A `title` (a tooltip) shows only under a mouse, never on a tablet, so
the words of a button go on the button (an icon with its words under it), and its title only
says more. The boundary menu and its recorder had icons with titles only, and the recorder had
one title for the field's boundary and an obstacle: on a tester's field (20 Nov 2026) obstacles
driven round with the field's button replaced its boundary. They have their words now, and the
recorder's title says which it records, from the host (`MainViewModel.IsRecordingObstacle`, the
Boundary frame's last byte). Test: `BoundaryRecorderPageTests`.

## Where things are

| File | Holds |
|---|---|
| `js/core.js` | The map canvas and its area, the model the transport feeds (`scene`, `tick`, `config`, `statusBar`…), units, render and camera state, the transport wiring, the tool width |
| `js/alerts.js` | Host prompts and failure notices, alert sounds |
| `js/operator-text.js` | A host message of sentences with values (`OperatorText`): each sentence translated, a length in the operator's units |
| `js/skia-setup.js` | Map theme, UI scale, the placement of the corner pad, panels and HUD, the Skia paints |
| `js/map-input.js` | Camera controls (pan, zoom, tilt), map-tap capture, simulator drive keys, configured hotkeys (`HotkeyGate`: every key the page acts on, the hotkeys, the simulator's and the view's, acts only on its own, never in typed text; no screen over the map from a key while moving or steering, #1246) |
| `js/sim-bar.js` | The simulator bar |
| `js/dialogs.js` | The dialog host and its cards: simulator coordinates, the lat/lon line, the shared confirm |
| `js/osk.js` | The on-screen keyboard; the numeric-field filter |
| `js/bars.js` | Unsaved-coverage guard, section bar, bottom nav, the on-screen U-turn / lateral buttons |
| `js/cfg-controls.js` | The config controls every settings panel uses (`cfgGet`, `cfgSend`, `wireCfgControls`, `populateCfgControls`…) |
| `js/tracks.js` | Flags, Ref Nudge, AB line creation, drawing on the map, the tracks manager |
| `js/left-nav.js` | The left nav and its menu panels (`lnOpen`, `lnCloseAll`, chain panels) |
| `js/field-builder.js` | Field Builder (tracks, headland, tram), KML boundary, offset fix |
| `js/settings-panels.js` | Screen & Alerts, vehicle configuration |
| `js/config-panels.js` | Tool configuration, AutoSteer, Smart WAS |
| `js/network.js` | Network IO, NTRIP profiles and settings |
| `js/fields.js` | Field Operations (fields and jobs), AgShare |
| `js/app-menu.js` | The application menu: settings and tools, language, About, bug report |
| `js/wizards.js` | Steer wizard, vehicle and tool picker |
| `js/control.js` | Control authority (operator / observer, #397) and the right nav's actions |
| `js/projection.js` | The screen matrix, `w2s` / `s2w` |
| `js/overlays.js` | The per-frame DOM overlays: light bar text, HUDs, status bar, GPS and field cards, the bars' state, U-turn indicator |
| `js/hud-tools.js` | Lower-right cluster, the clock, charts, the tool panels (roll correction, offset fix, import tracks, recorded path, boundary recording), card dragging |
| `js/card-pane.js` | The card pane (split layout, #456) and its drawer: Closed / Split / Full, the guidance strip |
| `js/vt.js` | The VT painter and VT cards |
| `js/web-cards.js` | Web cards |
| `js/map-draw.js` | Skia map layers: lines and tracks, previews, flags, grid, hitch, vehicle, ground, imagery |
| `js/map-layers.js` | Satellite tiles, coverage, tool footprint, light bar and steer bar |
| `js/tour.js` | Guided tours: the Help panel's steps, the spotlight and the card (`TOURS`); called each frame from `js/frame.js` |
| `js/frame.js` | `renderSkia`, the frame loop and its DOM updates; the start |

The styles follow the same areas: `css/base.css` (safe areas, the map's area, the theme
palette), `map-hud.css`, `panels.css`, `dialogs.css`, `map-side.css`, `cards.css`,
`tool-panels.css`, `tour.css`. `index.html` starts with a contents comment for the markup.

Each file starts with a line saying what it holds. To find where something is handled, search
for the element's `id` or the command id (`transport.send('…`) across `js/`.

## How the scripts load

The files in `js/` are **classic scripts**, listed in `index.html` in load order. They share
one global scope: a top-level `function`, `const` or `let` in one file is visible in all the
others, and from the browser console (`transport`, `config`, `tick`, `iHoldControl`). There are
no ES modules, no `import` and no workers; CI checks that (`CodePathContinuityTests`).

Two rules follow from loading several files in order:

1. **Code that runs while the page loads may only use what earlier files declare.** A function
   *called* later (from a listener, a timer, the frame loop) can live in any file. A function
   declaration may move to an earlier file at any time; moving one later needs a check that
   nothing earlier calls it while loading.
2. **Anything asynchronous starts in `js/frame.js`**, at the end, before the first frame: the
   connection (`transport.start()`), CanvasKit, the frame loop. Between two script files the
   browser may run a callback (a WebSocket message, a timer, a promise), and that callback would
   find later files not loaded yet. In one big file this couldn't happen; at the end of the last
   file it still can't.

The operator's input is such a callback too: a press or a key between two files reached a listener
whose state a later file declares (`editDragIdx is not defined`). So `js/core.js` stops every press
and key on the window, in the capture phase, until `js/frame.js` sets `pageLoaded`
(`InputWaitsForPageTests`). A script before `core.js` must not handle input.

A new file goes in `js/` with a lower-case name, the licence header and its one-line purpose,
and a `<script src="/js/<name>.js">` in `index.html` at its place in the order. CI fails if a
file in `js/` or `css/` isn't loaded by `index.html`, or if `index.html` loads one that
doesn't exist.

## Adding a panel

1. **Markup** in `index.html`, beside the panels it belongs with: a `<div class="ln-panel">` for
   a menu panel (`ln-hdr` header with title and ✕), written in English.
2. **Style** in the `css/` file for that area (`panels.css` for a menu panel). The page has one
   typeface, `system-ui` (the body sets it, buttons and boxes inherit it): give a rule a size and a
   weight, not a font of its own (numbers may use `ui-monospace`, as `.cfg-num`). Text with no font
   of its own was in the browser's serif (Times New Roman) and buttons in its Arial before the body
   set one (Roll Correction, GPS Offset Fix, Recorded Path, the chart titles). Test: `PageFontTests`.
   `.ln-panel`'s max-width and max-height keep a panel on the screen at a bigger UI size, and it
   scrolls: give it no `overflow: hidden` and no max-height of its own. A panel with bars that
   must stay (AutoSteer's title and Set/Act/Err bars) scrolls the part between them (`.as-body`).
   Test: `PanelFitTests`.
3. **Code** in the `js/` file for that feature, or a new one: open it with
   `lnOpen('<id>', '<nav button id>', populate)`, fill it from `config` / `statusBar` / `scene`,
   send changes with `cfgSend('<section>.<key>', value)` (a `config.set`) or
   `transport.send('<command>|<arg>')`.
4. **Host:** a new command is routed in `RemoteServerWiring` (see `CLAUDE.md`, "Adding a web
   command"); new state comes in a frame (`Contracts.cs`, `WireCodec.cs` / `transport.js`).
   A command is one text message, of any length up to 1 MB (`WebSocketHub.MaxCommandBytes`:
   a boundary drawn on the map or a curve's points are tens of kB); a longer one is dropped
   whole and logged.
5. **Text:** `tr('…')` for strings the script builds; then `Tools/i18n-extract.py` and commit
   `en.json` (`Docs/TRANSLATIONS.md`).

Every command needs control: an observer (a browser without control) sees everything and
changes nothing (#397).

## Adding a guided tour

Tours are defined in `TOURS` in `js/tour.js` and started from buttons in the Help panel. How a
tour runs, the step fields, the rules for advancing on real state and the testing checklist are
in [TOURS.md](TOURS.md).

## Checking a change

- `node --check` on the files you changed (CI runs it on all of them).
- `python3 Tools/i18n-extract.py --check` if you added text.
- Run the Desktop head `--headless` and open `http://localhost:5174` (see `CLAUDE.md`,
  "Verifying a change in the running app"); the browser console shows load errors with the file
  and line.
- On a tablet over WiFi if the change touches loading or start-up.
