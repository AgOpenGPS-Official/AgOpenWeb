# The add-on interface: data in, questions out, AgOpenWeb's data untouched

Status: idea, after Release 1 (an enhancement). Started from Richard's proposal "what add-ons need
beyond a card" (27 December 2026) and the AgShareLive plan (#518).

## 1. What it is for

An add-on today has a card and the PGNs (`Docs/ADD_ON_CARDS.md`, "The boundary"). Some add-ons need
three things more, all generic:

1. **Show its data on AgOpenWeb's map**, beside AgOpenWeb's own: another machine's coverage, a
   prescription or as-applied map, hazards, the other machines.
2. **Ask the operator something and get the answer**, in AgOpenWeb's own UI, seen with the card
   drawer closed: "Tank empty: open the refill page?" Yes / No.
3. **Offer a change to the open field** (a guidance line another machine moved), which AgOpenWeb
   checks, shows and applies only on the operator's word, without the field being closed.

And one to read: **which field and job are open**, and when they are saved or closed.

The boundary holds throughout: the add-on's logic and UI stay in the add-on; AgOpenWeb's data is
changed only by AgOpenWeb; everything that comes in is checked and refused if bad; nothing an add-on
does reaches guidance, steering, sections or the coverage AgOpenWeb records.

## 2. The carrier: files in folders with one owner each

Every exchange is a small file. Each folder has **one writer**:

```
<data root>/addons/
  state.json                       AgOpenWeb writes: the open field, job, session; saved, closed
  <addon-id>/
    addon.json                     the add-on writes (its installer): id, name, version, contact
    in/                            the add-on writes, AgOpenWeb reads
      questions/<id>.json
      layers/<name>.json           a layer not tied to a field
    out/                           AgOpenWeb writes, the add-on reads
      answers/<id>.json
      refused/<file>.txt           why AgOpenWeb refused a file
<field folder>/addons/<addon-id>/
  layers/<name>.geojson            vector layer for this field
  layers/<name>/                   a value layer in the coverage tile format (§3)
  staged/                          an offered change to this field (§5)
  out/staged-result.json           AgOpenWeb: applied, declined, refused (and why)
```

Why files:
- **No new channel, nothing to wait on.** AgOpenWeb reads when it chooses, on a worker, off the
  control path; an add-on that hangs or dies leaves files that are old, nothing more.
- **It is how fields already move** (`FIELD_FILE_FORMATS.md`), and the same validation (the readers
  used for the field and for imports) serves.
- **Ownership is visible in the path.** The add-on never writes outside its `in/`, its field
  `layers/` and `staged/`; AgOpenWeb never writes in them, only in `out/` and `state.json`.
- **"Next to coverage"**: a field layer sits in the field folder, beside `jobs/`, in the same
  coordinates (WGS84 for vectors, the field's plane grid for tiles), so it lines up with no
  conversion of its own.

Writers use temp file and rename, as AgOpenWeb does. Each file has `schemaVersion`; a version
AgOpenWeb does not know is refused and said so in `out/refused/`.

**Where the carrier does not reach.** On Android and iOS another app cannot write into AgOpenWeb's
data folder. The documents are made carrier-independent so that a later carrier (a local HTTP
endpoint that accepts the same documents and stores them in the same folders after the same checks)
can be added when an Android add-on needs it. A hardware add-on (an ESP32) keeps the PGNs; a small
service on the host (the HAT has one) can turn its data into files.

## 3. Layers: the add-on's data on the map

Two kinds, both **display only**:

| Kind | File | For |
|---|---|---|
| Vector | GeoJSON (WGS84) of points, lines, polygons, each with a `label` and a `style` from AgOpenWeb's list | hazards, other machines' lines, sample points, other vehicles |
| Value | Tiles in the coverage tile format on the field's grid, one value per cell, with a legend (value ranges to colours from AgOpenWeb's ramps) | another machine's coverage, prescription and as-applied maps, yield |

The rules:
- **AgOpenWeb draws it, the add-on describes it.** The style is chosen from a short list (colour from
  AgOpenWeb's palette, solid / dashed, fill opacity capped); no add-on code, image or font reaches
  the page. AgOpenWeb's own drawing stays on top: the guidance line, the vehicle, the U-turn path,
  the boundary and alarms are never covered. An add-on layer goes between the background and
  AgOpenWeb's coverage, or just above the coverage at reduced opacity; never above guidance.
- **The operator owns the view.** Each layer can be shown or hidden in the layers menu, named with the
  add-on's name, so it is always clear whose data it is. A new layer starts hidden until the operator
  has turned that add-on's layers on once.
- **Never in AgOpenWeb's work.** A layer changes no coverage, statistic, section decision, U-turn or
  guidance. Section control from another machine's coverage (#518, PR F) is a separate decision,
  outside this interface.
- **Limits.** Size per file and per add-on (features, vertices, tiles), read at most every few
  seconds and only when the file changed; converted once into the scene's fixed arrays
  (`strokeFixedPtsSk`) and sent only when it changes, never in the 10 Hz loop. The hot-path budgets
  hold with the largest allowed layer loaded (a test).

## 4. Notices and questions

A question is one file in `in/questions/`:

```json
{ "schemaVersion": 1, "id": "refill-3", "kind": "question",
  "text": "Tank empty. Open the refill page?", "choices": ["yes", "no"],
  "expiresSeconds": 120, "level": "info" }
```

- `kind`: `notice` (one OK) or `question` (`yes` / `no`). Nothing else at first: no free text, no
  lists, no links. Text is plain, at most 200 characters; AgOpenWeb shows it as text, never HTML.
  `text` may carry translations (`{"en": …, "nl": …}`); AgOpenWeb picks the operator's language.
- **AgOpenWeb shows it in its own UI**, with the add-on's name, on every screen, the drawer open or
  closed. It is not modal and never covers the guidance strip, the steer and section buttons or an
  alarm; while a U-turn is being driven it waits until the turn has landed.
- **Only the screen holding control answers**; observers see it. The answer is written to
  `out/answers/<id>.json`: `yes`, `no`, `expired` or `dismissed`, with the time.
- `level` is `info` or `warning`. No add-on raises an alarm: alarms, sounds that override sound-off
  and anything that stops the work are AgOpenWeb's own.
- **Limits:** one open question per add-on, a few per minute; more is refused and reported.
- **A Yes is the add-on's.** It tells the add-on what the operator chose; it changes nothing in
  AgOpenWeb. Text written by an add-on is never the authority to change AgOpenWeb's data: a change
  to the field goes through §5, where AgOpenWeb asks in its own words.

## 5. Offering a change to the open field

The add-on puts the new version of a part of the field in `<field>/addons/<id>/staged/`, in the
format of `field.geojson` (only the features it changes, matched by `id`), with a short reason.

AgOpenWeb, on a worker, when the file appears or changes:
1. **Reads and checks it** with the field reader: format, the field's origin, coordinates in range,
   the size limits. Refused → `out/staged-result.json` says why; nothing else happens.
2. **Works out what changes**, part by part: this track moved by so much, this flag added.
3. **Shows it**: the new version drawn over the old (dashed), and asks in **its own words**:
   "AgShareLive offers a change: track 'Kant Sloot' moved 0.4 m. Apply?" Yes / No / Show.
4. **On Yes** applies it through the same path as an operator's own edit (the field session), keeps
   the old version (`backup/`), and saves. On No, nothing. The result goes to `out/`.

What may change, in steps:
- **First:** tracks that are not the active one, and flags.
- **The active track:** never while AutoSteer is engaged on it or a U-turn is driven. Recommended:
  the question is asked, and a Yes is applied when AutoSteer is next off; the question says so.
- **Later, on their own decision:** boundary and headland (they move the turn line, sections, lift
  and the planner's turns: a bigger change, and every U-turn plan for the field is rebuilt).
- **Never:** coverage, jobs' records, the origin, settings and profiles.

This is #518's PR D (the staging folder), extended from "checked on open" to "checked while open".

## 6. state.json: the open field

AgOpenWeb writes `addons/state.json` on open, save and close only (never per tick): app version,
the open field's folder and name, the job, the field session number, `savedAt`, `closedAt`. It is
the "open field state" of Richard's proposal, without reading AgOpenWeb's internal feed.

## 7. Watching from elsewhere

AgOpenWeb already lets anyone watch: an observer gets the whole UI and changes nothing (#397).
Watching from outside the machine network (#518) is the same observer, reached through a relay or a
VPN. AgOpenWeb needs no viewer of its own. A relay connects as an ordinary observer, passes the
frames through without reading them, drops everything the page sends back, and serves the web
client of the same host and version.

**The bandwidth is the relay's problem, not AgOpenWeb's.** AgOpenWeb does no compression,
downsampling or re-encoding for a watcher: each would be work per watcher on the tablet, beside the
control loop and the map, so a watcher in an office could take resources from the work in the
field. Compression, batching, dropping ticks and holding the coverage seed in the cloud to send it
once to several watchers are done by the relay, on its own CPU or in the cloud. A relay on the same
device (Android, the HAT) runs below AgOpenWeb's priority, as every add-on there does.

The one change AgOpenWeb could make is less work, not more: **an observer may ask for fewer ticks**
(2 Hz instead of 10). The host skips sends to that client and encodes nothing extra; a watcher's
live stream drops about fivefold. Only if a relay asks for it.

What AgOpenWeb does add is the cab's side (#518, PR B): the driver sees "N watching", the operator
decides whether remote watching is allowed, and a relay says at connect that it is one. That holds for
any observer.

A program that wants AgOpenWeb's data (a fleet status: position, field, working or not) does not decode
the web client's frames: they are not an interface and change with the page (§10).

## 8. Off means off

- An add-on is used only after the operator turns it on (Settings → Add-ons lists the folders found,
  with the name from `addon.json`). Off: its folders are not read, its layers are not drawn, its
  questions are not shown.
- The whole interface is behind a feature switch (`addons`), off by default, like the cards.
- A refused file is reported once per file to the operator (a toast naming the add-on) and in the log
  (`[Addon] <id>: <file> refused: <why>`), as settings files are (`SettingRefusalReporter`); the bug
  report lists the add-ons and their last refusals, never their data.

## 9. Where it goes in the code

A service of its own (`Services/Addons/`: `AddonRegistry`, `AddonFolderReader`, `AddonLayerReader`,
`AddonQuestions`, `StagedFieldChanges`), built by DI, its thread stated; the field's part in the field
session's open and close steps. The view model only forwards the operator's answers. A projector and a
frame of their own for layers and questions; `js/addons.js` draws and asks. Nothing in the GPS cycle
or the control tick. Tests: each reader against damaged, huge and hostile files; the budgets with the
largest layer; a harness scenario with a misbehaving add-on (garbage, floods of questions, a staged
change during a turn): AgOpenWeb works the same.

## 10. Richard's questions, and the answers this design gives

| Question | Answer here |
|---|---|
| Live loading of staged changes, limited to what the driver confirms? | Yes (§5), asked in AgOpenWeb's own words |
| Which parts live? | Tracks (not the active one) and flags first; boundary and headland later, on their own |
| The active line? | Not while AutoSteer is engaged on it or in a turn; a Yes applies it when AutoSteer is next off |
| A generic add-on notice, with what limits? | Yes (§4): notice or yes/no, plain text ≤ 200 characters, one open per add-on, never modal, never over guidance or alarms, no alarms of their own |

## 11. Open for the maintainers

- **Data for programs.** Watching is settled (§7: observers, relayed). A program that reads
  AgOpenWeb's live data (#518's fleet status) needs something other than the web client's frames.
  Proposed: a read-only add-on feed of its own (`/addon/v1`): a small documented set (position,
  heading, speed, AutoSteer, sections, the active line, cross-track error) at 1–2 Hz and events (field
  opened, saved, closed; job; a U-turn begun and landed); nothing accepted from the add-on; a slow
  client dropped, never waited on; off by default, localhost unless the operator allows the LAN;
  changed only by adding. It would also replace `state.json` (§6) and reach Android, where files do
  not. Not decided.
- **Android and iOS:** whether to add the local HTTP carrier (§2), and when.
- **The active line:** "when AutoSteer is next off", or at the next pass once the planner can say
  safely when that is.
- **Value layers:** the legend's form, and whether a hardware add-on may feed one through a PGN
  (a value painted where the machine is: a rate controller's as-applied rate).
