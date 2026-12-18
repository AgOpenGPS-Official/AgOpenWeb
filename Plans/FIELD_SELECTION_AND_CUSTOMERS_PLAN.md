# Field Selection screen, minimap, and ISOXML Customer / Farm per field

**Status:** Agreed, not started; Sprint 6. Proposed 2026-11-01, revised after the maintainer's review. Nothing is built.
**Hierarchy:** customer → farm → field, as in ISOXML (`CTR`, `FRM`). A field carries both
`customerId` and `farmId`, each optional, as a `PFD` carries `E` and `F` independently (an FMIS
exports fields with a customer and no farm). The UI defaults the customer from the farm when a
farm is picked. This plan stands on its own and does not depend on any cloud service.
**Terms:** *customer* throughout, never *client*: in this codebase a client is a connected
browser (`ControlAuthority`, the observer rules).
**Prompted by:** the Fields and Jobs dialog is crowded, and a contractor who works for several
farms or customers cannot record or filter on who a field belongs to.
**Builds on:** [Completed/FIELDS_AND_JOBS_PLAN.md](Completed/FIELDS_AND_JOBS_PLAN.md) (Field/Job
split), [JOB_FINISH_LOCK_IMPLEMENT_PLAN.md](JOB_FINISH_LOCK_IMPLEMENT_PLAN.md) (job snapshots,
locked jobs). Format consumers: [Docs/FIELD_FILE_FORMATS.md](../Docs/FIELD_FILE_FORMATS.md).

## Problem

1. **One dialog does too much.** `fieldsandjobs` (`js/fields.js` `renderFieldsAndJobs`, `index.html`
   `#fj-*`) shows the field list, field actions, the job list, the new-job form, and four
   creation buttons (New, From Existing, ISO-XML, KML) at once. Picking a field is mixed up with
   working on a job.
2. **You cannot see which field you are picking.** The list shows name, distance and area only.
   Fields with similar names look alike.
3. **There is no Rename.** The only field actions are Open Only and Delete.
4. **No owner on a field.** ISOXML (ISO 11783-10) has Customer (`CTR`) and Farm (`FRM`), and a
   Partfield (`PFD`) refers to both (`PFD` attributes `E` CustomerIdRef, `F` FarmIdRef). We read
   the `PFD` on import and drop the references, and write a `PFD` with neither on export
   (`IsoXmlExporter.AddPartfield`). A contractor with 80 fields for 6 customers has one flat list.

## Decisions to approve

1. **Two steps, not one dialog.** *Field Selection* (choose and manage a field) → *Jobs* (as
   today, for the chosen field). No wizard: both are plain screens with a Back arrow. **This
   replaces decision 1 of `JOB_FINISH_LOCK_IMPLEMENT_PLAN.md`** (the screen stays single), as
   that plan replaces decision 3 of the Fields and Jobs plan: picking a field and working on a
   job are not mixed and matched the way vehicles and implements are, and each gets the room it
   needs.
2. **Customers and Farms are a shared list, referenced by id from the field.** Entered once,
   picked per field. Not typed into every field.
3. **One feature, one PR; data first inside it.** After Release 1 a feature arrives whole in one PR
   (`CONTRIBUTION_GATE_PLAN.md`, rule 2), so its harness round and its review cover all of it. The
   work is built data-first inside the branch: phase 1 adds the ISOXML values (model, storage,
   import, export, wire, tests, docs) with no new screens, phase 2 builds both screens. Phase 1 is
   not merged on its own; it changes nothing the user sees. The PR comes with a clean harness
   round, as the gate plan describes.
4. **No owner means absent, never a placeholder.** A field with no `customerId` / `farmId` has
   none; the UI shows the built-in *No Customer* / *No Farm* entries for it, and they are filter
   choices only. They are never written to `field.geojson` or `job.json`, so there is no
   first-save rule and no placeholder id in a format other programs read. Existing fields need no
   migration and stay assignable to a real customer and farm at any time.
5. **Jobs snapshot the customer and farm** when they start, as the implement plan does for the
   implement. A finished job keeps the names it was done for even if the field changes owner.

## Phase 1: Customer / Farm data (no UI)

### Model (`Shared/AgOpenWeb.Models`)

Names follow ISOXML so import and export are a straight mapping. Only what a contractor needs;
the rest of the `CTR`/`FRM` attributes can follow.

```
Customer  { Id (GUID), LastName*, FirstName, Street, PostalCode, City, Country,
            Phone, Email, Notes }
Farm      { Id (GUID), Designator*, Street, PostalCode, City, Country, CustomerId? }
```

`*` required. `LastName` holds a company name too (ISOXML has no separate company field). A farm
may belong to a customer (`FRM` attribute `I`, CustomerIdRef), or stand alone.

### Built-in *No Customer* / *No Farm*

- Two fixed entries, shown translated (`tr('No Customer')`, `tr('No Farm')`), always available in
  the UI, never stored in `customers.json` and never written to any file; not editable or
  deletable. They stand for a field's missing `customerId` / `farmId`.
- They are real filter choices in Field Selection, so "fields without a customer" is one click.
- A real customer or farm can be assigned later and removed again (the property is dropped).
  A customer or farm that fields refer to (by `customerId` or `farmId`) **cannot be deleted**:
  move or reassign those fields first.
  The delete button is disabled with the field count ("Used by 4 fields"), and the host checks
  again (every field on disk, open or closed) and refuses with a message. A customer whose farms
  hold fields is blocked the same way; a customer with only unused farms asks first and deletes
  them with it. Jobs keep their own copy of the names, so they never block a delete.
- ISOXML: a field without an owner writes no `CTR`/`FRM` and no `PFD` reference, and a `PFD`
  imported without references gives a field without owner properties.

### Storage

- **Registry:** one `customers.json` (camelCase, invariant culture), a file beside the profiles
  (as `NtripProfiles` and `Tools`, under `AppDataRoot.Documents`), not in `AppSettings`. It sits
  behind a new `ICustomerRegistryService` (CRUD, same shape as `IVehicleProfileService` /
  `INtripProfileService`).
- **On the field:** `field.geojson` `metadata` gains `customerId`, `farmId` and, as copies,
  `customerName` and `farmName`, each written only when set. The names are a copy so a copied
  field folder is readable alone, without the registry (kept, as the job snapshot does). The
  registry wins when both are present.
- **On opening** a field whose ids are not in the registry (copied from another machine), the
  entities are added from the copied names. No dialog.
- **On the job:** `job.json` gets the same four properties, written when the job starts (only
  those set) and not changed afterwards. `schemaVersion` stays 1 (no installed base).
- Unknown metadata properties are already preserved by the field writer; keep that.

### ISOXML

- **Import** (`MainViewModel.Commands.Fields.cs`, `ConfirmIsoXmlImportDialog`): read `CTR` and
  `FRM` from `TASKDATA.XML`, follow the `PFD`'s `E`/`F` references, and match into the registry
  by name (case-insensitive; farm also by customer) or add. Never overwrite an existing entry's
  details. Today only the first `PFD` is imported (`SelectSingleNode("//PFD")`); several `PFD`s
  are a follow-up (see Not in this plan).
- **Export** (`IsoXmlExporter`): write `CTR` and `FRM` for the field's customer and farm and set
  the Partfield's `CustomerIdRef` / `FarmIdRef` (each only when set). ISOXML ids (`CTR1`,
  `FRM1`) are assigned at export; our GUIDs stay internal. Fields with neither export as today.
- The pinned `Dev4Agriculture.ISO11783.ISOXML` 0.23.1.1 has `ISOCustomer` and `ISOFarm` with
  every `CTR` / `FRM` attribute, so no hand-written attributes are needed.

### Wire and wiring

- `FieldEntryDto` gains `CustomerId`, `FarmId`, `LastOpened` (the client needs them to list and
  filter without a second request). `LastOpened` is the `lastOpenedAt` of the field's newest job:
  no new property and no write on open. A field with no job has none and sorts last by it (so
  opening a field only, without a job, is not counted).
- New `Customers` frame: customers and farms, sent on connect and when the registry changes.
  Encode in `WireCodec`, decode in `transport.js` in the same order.
- New commands (all need control): `customer.save`, `customer.delete`, `farm.save`, `farm.delete`,
  `field.setOwner|field \t customerId \t farmId` (an empty id drops that property; moving a farm
  to another customer is `farm.save`). `customer.delete` and `farm.delete` are
  refused while any field uses the customer or farm (see the built-ins section); only an unused
  one is deleted, after a browser confirm as in `field.deleteField`.
  `field.setOwner` works on a closed field (writes `field.geojson` metadata) and on the open one.

### Tests and docs

- `Services.Tests`: registry CRUD and persistence; ISOXML round trip (export, re-import, same
  customer/farm, no duplicates on a second import); import with unresolved reference; import
  without `CTR`/`FRM`; a `PFD` with a customer and no farm keeps its customer; a field without
  owner data has none, is not changed by opening or saving (no built-in id reaches a file);
  assigning a real customer to such a field and removing it again; opening a field with unknown
  ids adds them; job snapshot is not changed by
  a later `field.setOwner`; deleting a customer or farm is refused while any field (open or
  closed) uses it, allowed once it is unused, and a customer with only unused farms deletes them too.
- `Docs/FIELD_FILE_FORMATS.md`: new `metadata` properties (section 3) and `job.json` properties
  (section 4), and a note that readers ignore properties they do not know (already the rule there). Update in the same PR as the code.
- `Tools/i18n-extract.py` is not needed in phase 1 (no UI text).

**Phase 1 is done, inside the branch, when:** an ISOXML file with customers and farms imports with the right owner on each
field, the export of that field carries them again, and none of this changes what the user sees.

## Phase 2: Field Selection and Jobs screens (one change)

### Field Selection

```
┌ Field Selection ───────────────────────────────────── ✕ ┐
│ [search…]   Customer ▾   Farm ▾   Sort: name ▾    [＋ ▾] │
│ ┌──────────────────────┐ ┌────────────────────────────┐ │
│ │ North 40      12.3 ha│ │        ┌────────┐          │ │
│ │ Mill Road      8.1 ha│ │  mini  │ boundary│          │ │
│ │ ▶ Van Dijk – Oost ...│ │  map   └────────┘          │ │
│ │ ...                  │ │ Customer: Van Dijk BV  ✎   │ │
│ │                      │ │ Farm: Oost             ✎   │ │
│ │                      │ │ 12.3 ha · 1.4 km · 3 jobs  │ │
│ │                      │ │ [Rename] [Copy] [Delete]   │ │
│ └──────────────────────┘ │ [        Select field     ]│ │
│                          └────────────────────────────┘ │
└──────────────────────────────────────────────────────────┘
```

- **List:** search by field, customer or farm; Customer and Farm filters (a Farm filter narrows
  to the chosen customer); sort by name, distance, last opened. The list is one flat list, so a
  user who ignores customers sees what they see today.
- **＋ menu** holds the four creation paths (New, From Existing, From ISO-XML, From KML). Their
  panels are unchanged; only the entry moves. New field and the importers gain an optional
  Customer / Farm picker (importers pre-fill it from the file).
- **Detail:** minimap, owner (edit opens a small panel to pick, or add, a customer and farm),
  area, distance, last opened, job count.
- **Actions:** **Rename**, **Copy** (= From Existing with this field as source), **Delete**,
  **Select field**. Select goes to Jobs.
- **Rename (new):** field must be closed. Renames the folder, `metadata.name`, and
  `fieldName` in each `job.json`; rejects empty names, characters illegal in a folder name, and a
  name already taken. What holds a field name, and so changes: the last-opened field in persistent state, and
  `fieldName` in each `job.json` (which already falls back to the folder name when missing). The
  coverage manifest and `agshare.txt` hold no name. Needs tests like `field.deleteField`.
- **Minimap:** the outer boundary, inner boundaries and headland, drawn on a small 2D canvas,
  fitted and north-up, in the field's colours. No CanvasKit instance for it. Data comes from a
  new `field.preview|name` request answered by its own `FieldPreview` frame (simplified polygons,
  at most ~200 points each, plane metres from the origin) so the `FieldOps` frame stays small
  with many fields. Cached per field in the client; `field.preview` changes nothing, so it goes
  in `ObserverIds`. A field without a boundary shows its origin and "No boundary yet".

### Jobs

The current right-hand side of the dialog, as its own screen for the chosen field:
- Header: field name, customer · farm, small minimap, **Back** to Field Selection.
- Job list, new-job form (work type, notes, task name, Date/Time), Resume, Delete, as now.
- **Open Field Only** stays here as a secondary action.
- Job status column and the locked-job behaviour arrive with the
  [Finish/Lock plan](JOB_FINISH_LOCK_IMPLEMENT_PLAN.md) and slot in unchanged.
- Start New Job writes the customer/farm snapshot (phase 1).
- **Resume Job** and **Resume Last Job** in the Field Operations menu stay as they are.
- Main menu: *Fields and Jobs* is renamed *Field Selection*; the old one-dialog layout and
  its `#fj-*` CSS are removed, not kept behind a setting.

### Platform and layout

All of this is `Shared/` (web client and RemoteServer); no head changes. Check the screens in a
split card pane (`--sal`/`--sar`, see `CLAUDE.md`) and at tablet size in landscape, the usual cab
screen. Observers see the screen and change nothing.

### Strings

All UI text in English with `tr('…')`, then `Tools/i18n-extract.py`; CI runs `--check` and
`i18n-limits.py`, so the labels (Rename, Select field, Customer, Farm, …) must fit the layout in
the longest translation.

## Order of work and size

| Step | Content | Rough size |
|---|---|---|
| 1 | Models, `ICustomerRegistryService`, `field.geojson`/`job.json` properties, tests | small |
| 2 | ISOXML import + export of `CTR`/`FRM`/`PFD` refs, round-trip tests | medium |
| 3 | `Customers` frame, DTO fields, commands, `Docs/FIELD_FILE_FORMATS.md` | small |
| 4 | Field Selection + Jobs screens, minimap, Rename, owner pickers, strings | large |

Steps 1–4 are **one PR**, built in this order inside the branch (rule 2 of
`CONTRIBUTION_GATE_PLAN.md`: a feature arrives whole). Steps 1–3 are not merged on their own:
they change nothing the user sees. The PR carries a clean harness round.

## Not in this plan

- Other ISOXML master data: Workers (`WKR`), Products (`PDT`), crop types, and writing a Task
  (`TSK`) per job. A job-to-`TSK` export is the natural next step and uses the snapshot made here.
- Per-customer settings (default implement, NTRIP profile). Possible later through the same id.
- Any other program reading the owner. The new properties are in `field.geojson`, documented in
  `Docs/FIELD_FILE_FORMATS.md`; nothing else is done for them here.
- Billing, invoices, reports per customer.
- Importing several `PFD`s from one ISOXML file with a picker (a follow-up, see above).

## Decided with the maintainer

These were the open questions; the answers are folded into the plan above.

1. **Storage of the registry:** a file beside the profiles (`customers.json`, as `NtripProfiles`
   and `Tools` under `AppDataRoot.Documents`), not `AppSettings`.
2. **Copy of names in `field.geojson`:** kept. A copied folder stays readable, and it matches the
   job snapshot.
3. **ISOXML files with several `PFD`:** a follow-up. If customers are the point, a picker for
   which fields to import is the natural next piece; phase 1 keeps importing the first `PFD`.
4. **Minimap:** boundary only for v1 (the satellite image is a later nicety); `field.preview`
   goes in `ObserverIds`.
5. **Fields count:** plain DOM rows handle a few hundred fields; no virtual scrolling.
