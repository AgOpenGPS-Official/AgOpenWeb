# Guided tours

A guided tour walks the operator through a task in the real UI: it dims the screen except for the
next control, says what to do, waits until the operator has actually done it, and moves on to the
next control, panel or dialog. Tours live entirely in the web client; the host knows nothing about
them.

## Files

| File | Holds |
|---|---|
| `Shared/AgOpenWeb.RemoteServer/wwwroot/js/tour.js` | `TOURS` (tour definitions), `startTour`, `endTour`, `tourFrame`, the overlay logic and Help-panel listeners |
| `Shared/AgOpenWeb.RemoteServer/wwwroot/css/tour.css` | The fixed overlay, dim shields, highlight ring and step card |
| `Shared/AgOpenWeb.RemoteServer/wwwroot/index.html` | The `#tour` overlay markup, the Help panel's tour buttons (`.tour-start`), the script and style links |
| `Shared/AgOpenWeb.RemoteServer/wwwroot/js/frame.js` | Calls `tourFrame()` every frame (overlay block) |
| `Docs/WEB_CLIENT.md` | File and stylesheet tables |
| `Shared/AgOpenWeb.RemoteServer/wwwroot/i18n/en.json` | Generated strings for every `tr('…')` in `tour.js` |

## How a tour runs

1. The operator picks a tour in **Help → Guided Tours**. The Help panel closes and `startTour(id)`
   checks the tour's `needs()` guard (showing its message as a toast if it fails), closes any stale
   dialog / AB flyout / draw flow, shows `#tour`, and displays step 1.
2. `tourFrame()` runs every frame from the frame loop while the tour is active:
   - re-checks `needs()` (ends the tour if the precondition is lost);
   - checks the current step's `until(run)`, and advances when it is true;
   - updates notes (tap-outside nudge, observer warning, `stalled(run)` message);
   - positions the four dim shields, the highlight ring and the step card around the target.
3. A step with `until` advances only when the page's own state says the action happened. A step
   without `until` is informational and shows a **Next** button (its label can be set with
   `nextLabel`); the last step's Next ends the tour.
4. The tour ends on the last step's Next/Done, **Skip**, **Escape**, or a fatal condition (missing
   target, failed `needs()`, or a `stalled()` callback that calls `endTour()`).

The overlay is `position: fixed; inset: 0; z-index: 75`: above dialogs (50) and host prompts (60),
below the on-screen keyboard (90), and zoomed like the other body children (`tourLayout` divides
`zoomRect()` results by `uiZoom`). Button steps block taps outside the highlighted control (the
shields capture them and the card warns "Tap the highlighted button"). Map steps use
`passThrough: true`: the dim shields let pointer events through and the ring is hidden, so map
taps, pan and zoom keep working.

If the target is missing, hidden, or entirely off screen for 2.5 s, the tour stops with
`Tour stopped: the control to use was not found`. If another screen holds control
(`!iHoldControl`), `until` steps show "Another screen has control — this tour needs the operator"
without blocking the overlay; `passThrough` and informational steps still work.

## Adding a tour

1. **Define it in `TOURS`** in `js/tour.js`. The key is the tour id (used by the Help button);
   each entry has an optional `needs()` and a `steps` array. Start from the existing `ab-line`
   tour and keep each step tied to real client state (see the reference and rules below).
2. **Add a Help button** in `index.html` in the `#help` panel, under the **Guided Tours** label:
   ```html
   <button class="fo-btn tour-start" data-tour="your-tour-id">What the tour teaches</button>
   ```
   `tour.js` wires every `#help .tour-start` button by `data-tour`; no extra JS is needed.
3. **Make start clean.** `startTour` already closes any open dialog, AB flyout, and draw flow,
   because stale state could otherwise satisfy step 1 on the first frame (or leave a dialog over
   the tour). If the new tour relies on other open panels or modes, clear those there too (or
   make its first `until` check the result of the operator's press rather than existing state).
4. **Translate the strings.** Wrap every title, text, toast note and label in `tr('…')`, then run
   `python Tools/i18n-extract.py` and commit the updated `wwwroot/i18n/en.json`. CI checks with
   `--check`.
5. **Build and test** in the running app (see below). No unit test is required unless the tour
   logic changes shared behaviour; the UI verification is the test.

### Tour definition

| Field | Type | Meaning |
|---|---|---|
| `needs` | `() => string` | Optional. Called before starting and every frame. Return `''` when the tour can run, or a translated reason to toast (the tour ends if it was running). Example: `scene.hasField ? '' : tr('Open a field first')`. |
| `steps` | array | One entry per screen of the tour, in order. |

### Step fields

| Field | Type | Meaning |
|---|---|---|
| `target` | CSS selector or `() => Element` | The control (or element) to highlight. Resolved every frame, so it can be a dynamic target. Use an existing stable `id` or data attribute. |
| `title` | string | Card heading, `tr('…')`. |
| `text` | string | Card body, `tr('…')`. Say exactly what to tap or do, and what will happen next. |
| `until` | `(run) => boolean` | Optional. Checked every frame; when true the tour advances. Omit for an informational step (Next button appears). Never simulate the control's click/send the command from `until`; wait for the operator's real input. |
| `enter` | `(run) => void` | Optional. Runs when the step is shown. Use `run` to store per-step state (for example the active track names before the action, and counters for failure detection). |
| `stalled` | `(run) => string` | Optional. Called every frame while the step is active (after the nudge/observer notes). Return a translated note, or `''`. Can call `endTour()` and `showToast(...)` for unrecoverable refusals. Remember `tourFrame` checks `tourRun` after this call. |
| `passThrough` | boolean | Map steps: hide the ring and let pointer events reach the map (taps, pan, zoom). |
| `place` | `'top'` or `'left'` | Optional card placement. Default is below the target, flipping above if needed. `top` pins the card near the top (`y = 58`) — use it for map steps. `left` puts the card beside the target if there is room — use it for right-edge controls such as the right nav. |
| `nextLabel` | string | Optional label for the Next button on an informational step (default `Next`; the last step commonly uses `Done`). |

`run` is the active tour's state object. The engine owns `enteredAt`, `missingSince`,
`nullSince`, `nudgeUntil`; steps may attach their own fields (initialize them in `enter`). For
tracks, `tracksList()` returns `scene.trackList`.

## Rules that keep tours reliable

- **Advance on real app state, never a timer or synthetic click.** `until` should read state the
  real control produces: DOM classes (`#bn-flyout-ab.open`, `#dialoghost.open`), client flow
  variables (`abFlow`, `drawPts`, `driveStep`), or the resulting model (`scene.trackList`).
  Search `wwwroot/js/` for the control's id and see what its handler changes. The tour sends no
  commands and clicks nothing.
- **Ignore state that could already be true before the press.** If a flag can be set by a
  previous attempt, snapshot the "before" state in `enter` and compare, or reset it in
  `startTour`. For example, the AB tour snapshots active track names before point B and waits
  for a *new* active track, not just any active track.
- **Handle success, refusal and cancellation.** A host refusal may leave the flow with a toast
  and no new line (for example A and B less than 1 m apart). Use `stalled` to detect that the
  flow ended without the expected result, stop the tour with `endTour()`, and tell the operator
  why with `showToast(tr('…'))`, instead of leaving the card pointing at a closed toolbar.
- **Targets must be visible at 1280×800.** The reference tablet size is 1280×800 CSS pixels;
  button labels must have room. An off-screen or hidden target is treated as missing and stops
  the tour after 2.5 s. Check tight layouts (flyouts, right nav) at that size.
- **Dialog and flyout targets.** Highlight the real control inside the dialog/flyout
  (`#dlg-quickab [data-qab="driveAB"]`, `#bn-quickab`), not the dialog backdrop. The overlay's
  z-index sits above dialogs, so the spotlight and card stay visible and usable.
- **Map steps.** Use `target: '#ck'` (the map canvas), `passThrough: true`, and `place: 'top'`;
  watch client state for the result (`drawPts.length`, a new active track). Taps on the map are
  the operator's, not the tour's.
- **No new host work for a tour.** Every watched state must already exist in the page
  (`scene`, `tick`, `config`, DOM classes). Only reach for a host/contract change if the UI
  genuinely doesn't expose the state yet; that is a separate feature change.
- **Respect control authority.** A browser without control sees the observer note on `until`
  steps; don't hide or bypass it. The host re-checks every command anyway.
- **Script scope.** `tour.js` is a classic script loaded before `frame.js`; it shares globals
  with the other scripts. Load-time code may only use elements/earlier files, so DOM lookups
  happen at load and functions called later may use any client global. Guard optional globals
  with `typeof` if a tour's callbacks could run before another file's state exists.

## Checking a tour

1. **Syntax and repo checks**
   ```powershell
   node --check Shared/AgOpenWeb.RemoteServer/wwwroot/js/tour.js
   python Tools/i18n-extract.py --check
   python Tools/license-headers.py --check
   git diff --check
   ```
   New files need the Apache-2.0 header; static assets are embedded resources, so rebuild the
   Desktop head after editing `wwwroot` before testing it over the server.
2. **Build and run the Desktop head**
   ```powershell
   dotnet build Platforms/AgOpenWeb.Desktop/AgOpenWeb.Desktop.csproj -v:q --nologo
   $env:AGOPENWEB_DATA = "C:\Users\andre\AppData\Local\Temp\opencode\tourdata"
   Start-Process "Platforms/AgOpenWeb.Desktop/bin/Debug/net10.0/AgOpenWeb.Desktop.exe" `
     -ArgumentList "--headless"
   ```
   Kill any older instance first; open `http://localhost:5174`. Fields live under
   `<AGOPENWEB_DATA>\AgOpenWeb\Fields` (the test data folder contains `TestField`).
3. **Walk the tour in a browser at 1280×800.** Open the field, then **File menu → Help → tour
   button**. Check:
   - every step's ring sits on the intended control and the card does not cover it;
   - the real action advances only after the action actually happens (no auto-skip);
   - map steps pass taps/pan/zoom through; button steps block taps outside and show the nudge;
   - **Skip**, **Escape**, and the final **Done** close the tour and leave the UI usable;
   - a second browser without control shows the observer note (if the tour has `until` steps);
   - failure paths: a host refusal stops the tour with a clear message (for the AB tour: set A and
     B at the same spot, under 1 m apart);
   - restarting from stale state (dialog/flyout left open) starts at step 1, not midway;
   - the browser console has no load/runtime errors and no failed requests.
4. **Clean up** by closing the browser session and stopping the headless process when done.

## Current tours

| Id | Help label | Steps |
|---|---|---|
| `ab-line` | Create a straight AB line | Open AB menu → Quick AB → Drive AB → Set Point A → Drive to Point B → "Your line is active" (Done). Requires an open field. |
