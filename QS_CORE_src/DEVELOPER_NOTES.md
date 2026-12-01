# QS CORE - Developer Notes

_The all-in-one QS platform (formerly DWG QS Tools / QS Complex). Start it with `QS_CORE.pyw` (no console) or `python dwg_measure_extractor_v6.py`._

Quantity-surveying takeoff tools for AutoCAD plans (Windows). Two applications:

| Part | Entry point | What it does |
|---|---|---|
| **QS CORE (main window)** | `dwg_measure_extractor_v6.py` (launcher `QS_CORE.pyw`) | Main Tkinter app (single file, ~13k lines): DXF/DWG measuring, takeoff tools, themes, progress HUD. Tab **Plaster · Paint · Floor · Ceiling** launches the second app as a separate process. |
| **QS CORE · Walls & Rooms** | `QS_AI_Takeoff/main.py` | Wall plaster/paint takeoff + room boundaries (floor/ceiling polylines) with preview, AutoCAD COM output, Excel export. |

V6 finds the tool at `<folder of V6 script>/QS_AI_Takeoff/main.py` - keep the two side by side.

## Setup
```
py -3.12 -m venv .venv
.venv\Scripts\activate
pip install -r QS_AI_Takeoff\requirements.txt
cd QS_AI_Takeoff
python -m pytest tests -q          # 124 tests, no AutoCAD needed
python main.py                     # QS_AI_Takeoff GUI
python ..\dwg_measure_extractor_v6.py   # V6
```
Tested: Python 3.12.10, Windows 11, AutoCAD 2026 (COM). Exact versions: `requirements-runtime.txt`.
`python tools\make_sample_dxf.py` creates the synthetic test drawing; `python tools\run_sample.py` runs the pipeline headless.

## QS_AI_Takeoff architecture
```
Input  -> scan (DXF via ezdxf | AutoCAD COM | QS_SCAN.lsp JSON)      services/scan_loader, autocad_service, block_expander
Engine -> dedupe -> collinear merge -> wall pairing -> openings       engine/*   (pure geometry, no GUI / COM)
          -> gap closure at openings -> relations -> faces -> rules
Rooms  -> engine/roomline_engine.py (raw wall/column lines -> closed room outlines, shapely)
Output -> Excel (reports/excel_report), AutoCAD COM drawing (services/autocad_com_draw, roomline_cad),
          LISP round trip (autocad/qs_draw|qs_review|qs_export.lsp)
GUI    -> gui/main_window.py notebook; long jobs run on gui/app_state worker thread
```
* `engine/` must stay free of tkinter / win32com - it is what the tests cover.
* Config: `config/project_rules.json` (units, floors, detection tolerances, measurement items),
  `config/layer_mapping.json` (wall / opening layers), `config/ui.json` (theme). Tests use frozen copies in `tests/fixtures` (see `tests/conftest.py`).
* Every geometric decision is rule-based and logged; nothing is silently dropped (duplicates/rejections are reported).
* `gui/theme.py` copies V6's palettes - change both if you touch theming.

## Useful tools
| Script | Purpose |
|---|---|
| `tools/import_graph.py` | Lists modules USED / STALE (static import graph). |
| `tools/stage_detect.py`, `profile_detect.py`, `time_detect.py` | Per-stage timing on a real drawing. |
| `tools/smoke_*.py` | Headless GUI smoke tests. |
| `tools/test_lisp_in_autocad.py`, `test_com_isolated.py` | Need a running AutoCAD. |
| `tools/build_dist.py` | Builds the end-user installer ZIP (offline wheels + Setup.bat). |
| `tools/build_source_zip.py` | Builds this source package (fails on personal paths). |

## Known issues / open work (honest status)
1. **Detection speed on large plans.** Candidate search in `merge_collinear` / `find_wall_candidates` now runs
   in C (`geometry.grid_pairs`, same candidate set as the old SpatialGrid) with a numpy pre-filter - identical
   results, ~40 % faster on a 200k-segment synthetic plan. Wrong layer selection is still the main cost.
2. **Room boundaries -> AutoCAD drawing** (`services/roomline_cad.py`) is implemented but **not yet verified
   against a live AutoCAD**. Detection + preview are tested on synthetic plans (`tools/make_rooms_test.py`).
3. COM `.Layer` assignment on new entities can fail with late binding ("can not be set"); room output sets the
   active layer first. `services/autocad_com_draw.py` (Geometry Review -> Generate) should get the same fix.
4. Quantities are **PROVISIONAL**: deduction rules / thresholds must come from the project BOQ preambles and be
   reconciled against manual takeoff on real drawings.
5. V6 is a monolith; new features go in QS_AI_Takeoff modules rather than into the V6 file.
6. **Fast scan** (`services/fast_scan.py`) runs `qs:scan-file` from `autocad/qs_scan.lsp` inside AutoCAD via
   SendCommand and waits for `<json>.done`; falls back to the COM reader if the LISP never starts.
   Simulated in tests only - verify on a live AutoCAD (SECURELOAD: the app adds its `autocad` folder to
   TRUSTEDPATHS).
7. **Scan speed (2026-10-20).** Root cause of 40+ min scans on the GF hotel plan: `qs_scan.lsp` wrote EVERY block
   definition in full, ignoring the layer filter - Revit door/window families carry 10-15k detail lines each and
   every instance is its own anonymous copy (~3,000 definitions, 30+ MB). Fixed in `qs_scan.lsp`:
   layer filter also inside definitions (`*qs-pats*`, layer 0 always kept), one walk per definition (was 3),
   one pass over the selection (was 3), linear polyline walk (was `nth` = quadratic), linear `qs:esc`,
   no COM in the scan (`entget`/ATTRIB/AcDbBlockRepBTag instead of `vla-`), family skip (a dynamic-block family
   that gave no wanted geometry is not walked again). **Not yet timed end-to-end on the live plan** -
   `accoreconsole` started crashing (AcPal.dll c0000005) on this PC during testing, even with an empty script.
8. **Window scan** - `qs:scan-window` (+ `fast_scan.scan_open_drawing(window=True)`): the user drags a window /
   crossing in AutoCAD; only that area is read. Buttons: Drawing Import `⬚ Select area in AutoCAD`, Room
   Boundaries `⬚ Select area`. Window scans are never written to the `_qs_scan.json` cache.
9. **Preview multi-select** (`gui/roomline_canvas.py`): drag = window (L->R, inside) / crossing (R->L, touched),
   Shift = add, Ctrl = remove; in Keep/Drop mode a drag toggles all rooms in the box.
10. **Layer intelligence** (`engine/layer_intel.py`, `services/drawing_intel.py`): role per layer (WALL, COLUMN,
   DOOR_WINDOW, ANNOTATION, HATCH, GRID...) from geometry (parallel faces 80-450 mm, small closed outlines,
   arc piece size) + name. `✨ Auto-detect walls & columns` uses it. On the GF plan: AR-Walls + ST-Structural
   Columns proposed; AL-Tags (208k arc pieces) correctly classed as annotation.
11. `services/bg_scan.py` - background scan via accoreconsole (AutoCAD stays free, DWG copy, cache by size+mtime).
   Written but **not wired to the GUI** because of item 7's accoreconsole crash on this PC.
## Room boundary closing rules (`engine/roomline_engine.py`)
* End points are classified: *dangling* (touch nothing), *wall end* (touch only a short perpendicular jamb whose
  other end holds the parallel other face), or attached (corner / T - never bridged).
* `opening`: collinear open ends facing each other <= `max_gap_m` (doors, windows; default 3.0 m).
* `side`: an open end followed along its wall line to the first line it meets <= `side_gap_m` (door beside a wall).
* `snap`: dangling end to the nearest line <= `snap_m` (drafting gaps).
* `manual` / removed: user edits from the preview, stored per drawing in `room_boundaries.edits`.
* Faces: lines + closing lines are noded on a fine grid (`set_precision`) and polygonised (exact wall faces;
  ~3x faster than the former buffer/union). Arc pieces (`"arc": true`) are used; polyline chords are not.
## Conventions
* Small modules, type hints, `from __future__ import annotations`.
* Coordinates in drawing units inside the engine; convert with `project.unit_to_m` only for quantities.
* Do not modify / save the user's drawing except for explicit "draw" actions on QS layers.
* Add a test in `tests/` for every engine change; run the full suite before committing.

## UI responsiveness rules (QS CORE)
- Worker threads/processes never touch Tk; they post to `App.q`. `App._poll` drains it for at most ~35 ms per tick, always reschedules (try/finally) and logs errors to the Log tab.
- `_log` is buffered (one Text insert per ~60 ms, Log trimmed to 6000 lines); progress goes through `_pb_set(value, text)`.
- `ResultTable.set` fills rows in time-boxed batches; `DrawingViewer.render` paints in 24 ms batches (zoom/pan keep working while it paints).
- Workbook writers called on the UI thread (`write_simple_workbook`, `write_facade_workbook`, the registers) run on a worker thread via `_off_ui` while the window keeps painting.
- `sys.setswitchinterval(0.001)` lets the UI thread take the GIL back quickly while workers compute; animations back off while a job runs.
- `ProgressHUD` shows every job automatically from `self.pb` + the busy flags (`running`, `labeling`, `prop_scanning`, `_cad_active`, `_hud_jobs`).
- Startup reads nothing: the app opens on Home, the saved list is restored by name only, value lists are read when the Quantities page needs them, the preview loads when its tab is opened. `Load / scan` walks the folder on a worker thread.
- AutoCAD jobs: `acad_app()` (QS CORE) and `fast_scan` (Walls & Rooms) bring AutoCAD to the front before `SendCommand` (AutoCAD only runs outside commands while it has the focus) and tile both windows (Settings > AutoCAD windows: stacked / side by side / off; restored when the job ends). Walls & Rooms writes `QS_AI_Takeoff/logs/scan_last.log` for every AutoCAD scan.

## v5.3 — False ceiling (corridors) in the facade takeoff
- RDIMLAY size layers (`4.20x3.00`, `CORR_4.20x3.00`, `4200x3000` mm) -> `parse_size_layer` gives Length/Height in m.
- Detail sheet: C Layer · F Length · G Height · K False Ceiling H (yellow user input, m or mm; >50 = mm) · L Above Ceiling = F × MAX(0, G − ceiling) · M Net = H + I − J − L.
- Rules!B7 = default ceiling height, Rules!B8 = layer wildcard it applies to (blank K uses the default when the layer matches).
- GUI: Facade Takeoff page -> "Ceiling height" + "For layers" (prefs facade_false_ceiling / facade_false_ceiling_layers).

## v5.4 — One sorted Detail sheet for the facade takeoff
- `Openings & Borders` sheet removed: everything is on **Detail**, sorted by drawing → wall number.
- Lines: `WALL` (totals + subcontractor split) → `Wall part` (each region: layer, RDIMLAY Length × Height, false ceiling input / used / height above / area above) → `Opening` (W × H from area & perimeter, rule, counted) → `Border` (deducted). Orphan openings under `NO WALL`.
- Child lines are grouped (outline level 1) → the 1/2 buttons collapse to WALL lines; totals = SUMIFS on Item = "WALL".
- GUI views: Detail (same grouped layout) · Walls · Summary.

## v5.5 — Facade Detail: flat, one hyperlink number under the other
- No Excel grouping and no WALL header lines. Each number: its Wall line(s) (layer, RDIMLAY L × H, false ceiling) → Opening lines → Border lines → **Total No. X** (bold) with the subcontractor split.
- Every line: Addition (+) / Deduction (−) / Net, so plus and minus read by layer name. Zero shows as "-".
- Openings / borders whose number has no wall → their own block "Total (no wall)" in number order (not in the totals); no number → "(no hyperlink)".
- Hyperlink numbers normalised (`norm_number`: '#12', '12.0', ' 12 ' → '12'; hyperlink description used when the URL is empty).
- Summary lists hyperlink numbers missing from 1..max per drawing; the Log shows them too.

## v5.6 — Every opening is listed; formulas decide
- Z-SUB-IGNORED (ZSUB outline steps) is no longer skipped / excluded: listed as Type "Outline step".
  Counted only when Rules!B9 = 1 (GUI tick "Count outline steps…"); old saved Exclude "Z-SUB-IGNORED" migrated to blank once (t3_excl_v2).
- All Addition / Deduction cells of openings, steps and borders are formulas on Rules (B2 B3 B4 B5 B9); large openings stay listed with 0.

## v5.7 — Facade from AutoCAD Data Extraction + reconciliation
- Button "📥 From Data Extraction (xlsx / csv)…" (`_t3_import_dx`, `read_data_extraction`): header row with Area + Layer
  (Hyperlink, Material, Name, Handle, File Name optional); mm² auto → m² (÷ 1e6, median > 1000).
- Summary: "Not assigned (shares below 100%)" row, so Total = Detail Net Qty when material shares add up to < 100 %.
- Log: regions per layer; missing hyperlink numbers as ranges (`num_ranges`).

## v5.8 — Scan current CAD · Excel output · speed · Factor column
- "🔄 Refresh / Scan current CAD": `com_region_dump` loads LISP_REGDUMP (qs_regdump.lsp, cache) in the open drawing;
  AutoCAD writes every model-space REGION (handle, layer, material ByLayer-resolved, hyperlink URL/description,
  ZPARENT, area, perimeter, normal, bbox centre) + ZLABEL MTEXT to a text file → `parse_region_dump` → `_finish_regions`.
  No DWG conversion; SECURELOAD set to 0 during the read and restored.
- "Excel file" + Browse… (`facade_excel_output`): fixed output file or folder; if the file is open in Excel a dated copy is written.
- Speed: ACIS parsed once per region (`_acis_bodies`), workbook styling cell-by-cell (no ws[row] rescans): 2,150 regions → ~3 s.
- Detail: new "Factor" column - opening factor = IF(area<B2,1,IF(area<B3,B4,0)); Addition = Area × Factor. Column map `FD`.

## v5.9 — Detail = one line per REGION (no group totals)
- `facade_takeoff` builds `ft["rows"]`: every region its own line, sorted drawing → number → walls → openings → steps → borders.
- All Detail formulas are the same on every line and read the line's own Layer / Area:
  Type (from Layer) · Rule · Factor · Area (m²) = Area (mm²) / 1,000,000 · Addition · Deduction · Net · Sub n Qty = Net × %.
- Openings use their own split material (wall material when theirs has none). Bottom TOTAL uses SUBTOTAL (follows filters).

## v6.0 — Opening numbers · CAD preview · layer / material selection
- Numbers for openings / borders: hyperlink → PE_URL XDATA (LISP dump) → ZPARENT wall → NEW geometric match
  (`_finish_regions`: same plane, inside the numbered wall's bounding box, smallest wall wins). Source written in Note
  ("number from: inside wall (geometry)") and logged ("Opening / border numbers from: …").
- Regions carry bmin / bmax (ezdxf: ACIS points; LISP: GetBoundingBox). Openings take their wall's facade.
- `FacadePreview` (Show → "CAD preview"): elevation per drawing + facade, colour by Type / Material / Layer /
  Subcontractor, wheel zoom, drag pan, click = the region's Excel line. Regions left out by the selection: dashed grey.
- "🎯 Select layers / materials for the Excel…": tick lists with counts / m²; Apply → `_t3_compute(first=False)` rewrites
  the same Excel file. RDIMLAY size layers grouped as one entry.

## v6.1 — Openings with unreadable geometry · 3D preview
- Found on "part 5 test app_REN - Copy.dwg" (read with LibreDWG master): every Z-SUB / Z-BORDER region HAS its hyperlink
  (wall 925 → 15 openings + 4 borders, PE_URL 925, ZPARENT 3611). Their ACIS is stored in the AcDs data store (newer
  ASM, created by ZSUB) and the converted-DXF reader threw → the old except-branch dropped number + material.
- `region_takeoff` except-branch now keeps hyperlink / ZLABEL / ZPARENT / material, marks `unmeasured`, Note explains.
- `_t3_extract`: unmeasured regions → `com_region_dump(path=…)` asks AutoCAD (drawing open) and merges by handle.
  Otherwise the Log + Done message say to use 🔄 Scan current CAD.
- FacadePreview: View 3D (default) / Elevation; orbit = Shift+wheel, Shift+drag, right-drag, arrows; tilt = Ctrl+wheel;
  wheel zoom at cursor; drag / middle-drag pan; double-click fit; buttons Fit / Orbit / Tilt / Top / Iso / Front / + / −.
  Openings / borders are drawn on their wall (wall depth), fast thinned redraw while moving.
- "false ceiling layer without RDIMLAY size" note only when the ceiling layer pattern is not "*".

## v6.2 — ASM 232 ACIS (AutoCAD 2026 regions) readable
- Cause of the 0 areas ("area not readable … ParsingError / AttributeError"): regions written by AutoCAD's newer ASM
  (232.x) store the `transform` record as 4 vectors + scale (ezdxf expects one text string) and use tolerant
  `tvertex-vertex` / `tedge-edge` / `tcoedge-coedge` records ezdxf does not know.
- `_ensure_acis_curves` now aliases the tolerant records and patches `SabDataLoader.read_transform`; `_acis_bodies`
  calls it before the first load.
- Verified on "part 5 test app_REN - final.dwg" (AcDs section dumped with a patched LibreDWG): 25,338 / 25,338 SAB
  bodies parse and measure; 1,947 of 1,970 areas equal the AutoCAD DATAEXTRACTION values to 1 mm².

## v6.3 — Scan current CAD: live progress, clear errors · preview fixes
- LISP_REGDUMP rewritten: per-region work in `qsrd:one` under vl-catch-all-apply (bad region → "X" line, run goes on);
  whole run under vl-catch-all-apply (fatal → "ERR" line); always closes with END; progress file `<out>.prog`
  ("done<TAB>total") every 200 regions (write-line output is buffered, so the main file showed nothing → stuck at 2 %).
- `com_region_dump` reads only the file tail + .prog: shows "n / N", raises when the routine never starts (45 s, with
  what to do), when progress stops for 4 min, or on ERR. The message reaches the "No regions were read" box.
- Number fallback uses an x/y grid (24k regions: 60 s → 20 s total). Preview draws only when visible, skips sub-pixel
  regions; "🧊 3D" button next to Show.

## v6.4 — Drawing source on every workflow page · smoother UI
- Home: workspace strip + KPI tiles removed (hero + workflow tiles only).
- `_source_bar` under the title of Quantities / 2D Takeoff / 3D Facade / CAD Tools: ticked count + folder, AutoCAD status
  (🟢 name · unsaved · +n), buttons 📄 File… · 📁 Folder… · ☰ List · 🔗 Use open CAD · ↻.
- `acad_open_docs()` (background thread, never starts AutoCAD / steals focus) → `_cad_probe` on page show (8 s throttle).
  `_use_open_cad`: all / active drawing, offers to Save unsaved ones (`acad_save_docs`), then `_apply_list`.
- Worker → UI callbacks: queue kind "call_ui".
- Freeze fixed: the CAD preview drew 24k polygons with one Tk call each while the Excel writer thread ran → each call
  waited for the GIL (10 s). Now one Tcl script per draw (ids are sequential → row map), fit debounced and deferred while
  a background writer runs. ResultTable fills with one Tcl script per 400 rows (30k rows in 0.5 s), limit 60k rows.
  Worst UI stall on a 24k-region takeoff: 10.4 s → 0.8 s.
- "Facade takeoff - ticked drawings": progress per 200 regions ("Reading regions n / N · drawing").

## v6.5 — PDF Tools · FF&E Take-Off portion
- New nav page "📄 PDF Tools" (home tile replaces Settings; Settings stays in the sidebar). Notebook tab "🛋 FF&E Take-Off".
- Engine = Emad's FFE_TakeOff.py as `qs_ffe_takeoff.py` next to QS CORE (imported on first use; needs pymupdf + pillow).
  Signature in its own window = "@MEmad" bottom-right.
- QS CORE panel: PDFs / folder, item type names (legend titles), reading rules (attach radius, duplicate tol., room far,
  ratio, shared numbers, OCR), numbered PDFs, legend pictures, parallel reading, Excel output → `analyze` +
  `export_results` + `save_session_beside` on a worker thread; summary table per drawing; progress in the HUD.
- "🔍 Review / correct in the full FF&E app…" starts `qs_ffe_takeoff.py <session.ffe>`; the app now opens a session given
  on the command line straight in its review window.
- build_dist copies qs_ffe_takeoff.py; requirements add pymupdf, pillow.

## v6.6 — SURFACE objects in the facade takeoff (ZSURF)
- New LISP `ZSURF` (LISP_ZSURF, ZSURF.lsp): every selected SURFACE (not on Z-SURF-ORIG) is copied and EXPLODEd; planar
  ones give REGIONs (or curves → REGION command). New regions get the surface's layer, true colour, material and
  hyperlink. Keep = Yes moves the original to layer Z-SURF-ORIG (turned off), No deletes it. Curved surfaces are left
  and selected at the end. Prompts: keep [Yes/No], then selection (batch: ALL). One undo mark.
- GUI: ZSUB · ZBORDER · ZLABEL page → "🔁 ZSURF - surfaces → regions" section (keep checkbox + Run).
- Takeoff warnings: `count_surfaces` (file reader) and an "S" line in the AutoCAD region dump → Log + Done message
  "N SURFACE object(s) were NOT counted - run ZSURF".

## v6.7 — Curved surfaces measured by AutoCAD · ZSNUM
- Region dump (Scan current CAD) now also reads every SURFACE (not on Z-SURF-ORIG): area = volume of a thin THICKEN copy
  (t = 1e-4 × box diagonal) ÷ t - works for planar and curved surfaces (error ≈ t / 2R). Temp solid + copy erased, all
  inside one undo mark. Line field 14 = "SURF"; parser marks `surface=True`, normal from the bounding box, Note
  "SURFACE - area measured by AutoCAD". They go through the takeoff as Wall lines (numbers from their hyperlink).
- File reader still cannot measure surfaces → warning points to Scan current CAD.
- ZSNUM (in ZSURF.lsp): hyperlink numbers on surfaces (first number = ZLABEL's next number), order Auto (floor → x → y)
  or Selection. GUI row under ZSURF.

## v6.8 — Room outlines: layer you name + room number in Thickness (Data Extraction)
- `QS_AI_Takeoff/engine/room_output.py` (pure, tested in `tests/test_room_output.py`): layer per room
  (`single` = the name you type, `per_room` = prefix + room name, unnamed rooms -> prefix + room id),
  numbering order (`table`, `rows` = top -> bottom / left -> right by row clustering, `name`, `area`).
- Room Boundaries > *Draw in AutoCAD…* dialog: 1 Layer · 2 Polyline · 3 Properties for Data Extraction
  (room name -> Material, room number -> **Thickness**) · 4 Scope. DATAEXTRACTION lists the number in its
  `Thickness` column; Excel (`Rooms` sheet, sorted by number) and CSV carry the same number + CAD layer.
  Holes (columns inside a room) carry the number of their room.
- After a draw the app offers *Put these polylines on a layer you name*; the Output panel also has
  *Move to layer…* and *Number rooms…* for the polylines of the last draw
  (`services/roomline_cad.move_to_layer`, `set_numbers`).
- V6 *Floor/Ceiling polylines*: dialog option *Room number -> polyline Thickness* (start number, numbered per
  drawing in reading order, `fp_number_rooms`); register column `No. (Thickness)`.
- GUI: palette-icon theme picker (swatches, name in tooltip), Najdi parapet strip under the header,
  KPI cards + bar charts on Dashboard and Room Boundaries, shared `Dialog` / `Tooltip` / `KpiCard` / `BarChart`
  in `gui/widgets.py`.
- **Not yet verified against a live AutoCAD** (no AutoCAD in the build environment): the COM writes of
  `Thickness` / `Layer` use the same `_put` fallback as `Material`. DXF output is covered by the tests.

## v6.9 — 2D Takeoff in ONE tab (QS CORE main window)
- `Rooms & FF&E`, `Plaster · Paint · Floor · Ceiling` and `Text Sum & Count` are merged into one page **📐 2D Takeoff**:
  ① Boundary layers - `📋 List all layers` reads EVERY layer of the first ticked drawing (`fp_layer_inventory`: line
  pieces per layer incl. block contents + role guess); the user ticks them, `✨ Auto-detect` only pre-ticks.
  Ticked names go to `fp_wall_layers` as exact patterns (`fp_layer_pat`).
  ② Drawing accuracy - line tolerance (mm, default 5; the area precision grid is tol/50), drafting gaps (mm),
  opening / door-beside-wall (m), min / max room area. They override the saved preview settings in `qs_floor_rooms`.
  ③ ④ Generate - `_fp_takeoff_dialog` asks Flooring / Ceiling / Walls + heights (wall height can = ceiling height,
  door blocks + w × h deduction), then the layer / style dialog (room name -> Material, number -> Thickness).
  `fp_room_quantities` adds floor, skirting, ceiling, wall gross / doors / net per room; Excel `2D_Takeoff_<kinds>_*.xlsx`.
  Room schedule & FF&E and Text sum & count are folded sections on the same page; the preview window and the wall
  faces takeoff open from buttons there.
- Checked on `tools/make_rooms_test.py`: areas identical at 1 / 5 / 10 mm tolerance and equal to the expected values.

## v7.0 — Room boundaries accuracy (units + opening layers), better 2D / 3D previews
- **Root cause of "too many / wrong rooms"**: `$INSUNITS` lies. The 3 Bedroom Simplex plan is drawn in mm but saved as
  metres -> every tolerance was 1000x too small (269 "rooms"; 18-19 real ones after the fix).
  `engine/units.py: guess_unit_to_m(lines, declared, texts)` scores mm / cm / in / ft / m on three checks: share of
  parallel-line gaps that become 80-450 mm walls, median text height 0.04-0.8 m, plan extent 2 m - 2 km
  (wall gaps alone are ambiguous: 20-50 mm finish / frame double lines look like cm walls). The declared unit is
  replaced only when it fails a check another unit passes.
  Walls & Rooms: `MainWindow._check_units` after every scan (popup once per drawing, `rules.unit_fixes`), also fixes
  `insunits_expected`. V6 2D Takeoff: `_fp_units` in `qs_floor_rooms` / `fp_layer_inventory` (a unit chosen in
  Settings still wins).
- **Opening layers** (`detect_rooms(..., opening_layers=)`, Room Boundaries step 3 "Opening layers (close only)",
  cfg `openings`, default `*DOOR*,*WIN*,*GLAZ*`; Auto-detect adds DOOR_WINDOW layers; a layer ticked as wall AND
  matching an opening pattern is used as opening). Their straight lines close openings but: arc pieces are skipped,
  door leaves drawn open are dropped (`_door_leaf_test`: an end that meets a swing piece and no other line),
  no closing line starts from them, faces / holes outlined only by them are ignored (furniture, frames: info `detail`).
  On the real plan: windows / Revit door frames on `AL-Detail Items` as opening layers -> left terrace found, no
  door-swing triangles, Dirty Kitchen / Lobby / Study / Powder Room separate. `AL-Lines` there holds corner-to-corner
  marks - not an opening layer.
- 2D preview (`gui/plan_view.py`, `gui/roomline_canvas.py`): colour per room, label chips (#number, name, area),
  hover highlight + info chip, opening lines dashed, scale bar + X/Y in metres, F / Home / + / -, background lines in
  one Tcl script.
- 3D facade preview (`FacadePreview`): faces shaded by direction, ground grid + footprint, hover chip with No. /
  type / area / layer / material / net, the clicked region stays highlighted while orbiting.
- Tests: `tests/test_units_openings.py` (79 tests in total).

## v7.1 — One level of navigation (no tabs inside tabs)
- QS CORE main window: every tool of 3D Facade (Union · Regions & labels · Subcontractors · Facade Takeoff) and CAD
  Tools (Labels · Openings · Rename) is its own entry in the left rail, under its section (`App._nav_tools`, painted
  in `_paint_nav`). The tool notebooks use `Flat.TNotebook` (tab layout removed); `_goto` / `nb.select` still work.
- Walls & Rooms: the 11-tab notebook is replaced by a grouped, numbered step list (`MainWindow.STEPS`, `_build_rail`):
  Start · Plaster & paint 1-6 · Floor & ceiling · More. `self.nb` stays (tab-less) so `nb.select(screen)` is unchanged.

## v7.2 — Room number printed as TEXT inside each room
- The number written to the polyline Thickness can also be printed as a TEXT (middle-centre, real height in mm,
  default 250) at the point deepest inside the room (`engine/room_output.label_point`, shapely `polylabel` - stays
  inside L-shaped rooms), on the room's own layer.
- Walls & Rooms: Draw dialog section 3 "Also print the number as text inside each room" + height; `draw_com` /
  `export_dxf` (`number_text`, `text_mm`) return the text handles (`kind: "text"`), so Undo, Move to layer and
  Number rooms (`set_numbers(..., texts)` rewrites TextString) keep text and Thickness in step.
- V6 2D Takeoff (Generate → layer & style dialog): "Print the number as text inside each room  height (mm)"
  (`fp_number_text`, `fp_number_text_mm`); `fp_write_dxf` / `fp_write_com(text_mm=)`.
- Replace mode also erases the old number texts on the layer - only TEXTs that are a bare number, notes stay.
- Tests: 82.

## v7.3 — Fast 3D preview restored · clear idle state · version shown
- **3D facade preview**: the numpy engine (built on a side branch after v6.7, never in v6.8-v7.2) is merged into
  v7.2's preview, and the shading, ground grid, hover chip and kept highlight all stay.
  `_geom` caches the corners as numpy arrays, plus the kind order, wall mask, hyperlink group ids and the face shade
  `sh`. `_pnp` projects all corners at once, cached per view. `_styles` caches the Tcl fill / outline per colour
  scheme and view (the shading only applies in 3D).
  `draw()` culls, depth-sorts (`np.lexsort`) and picks the level of detail as array maths, then sends one Tcl script.
  Wall numbers are emitted in depth order with their wall, so hidden back-wall numbers don't show through.
  Polygons with corners beyond ±15,000 px are clipped by `_clip_poly`.
  `self._rid` (row → its canvas items) feeds `_highlight` / `_tip`, so there is no scan of all items per hover.
  Interaction: pan = `canvas.move("g")`. Wheel in = `canvas.scale("g")`, wheel out = a fast redraw.
  Orbit = the 1,600 biggest regions on screen (`FAST_CAP`), coalesced with `after_idle`. The full picture follows
  150-250 ms after the mouse rests.
  The zoom follows the wheel delta (touch-pads), pinch / Ctrl+wheel = zoom, Alt+wheel = tilt.
  The zoom is clamped to 1/8 … 4000 × Fit.
  Benchmark, 24,320 regions: a drag / zoom step went from ~900 ms (v7.2) to ~25 ms.
- **Footer**:
  - The background Quick Select value-list read shows "Values i / n" and then returns the bar / counter to the idle state.
  - The HUD shows 100 % as soon as it says COMPLETED.
  - The disabled Stop button is grey (it looked active in red).
- `APP_VERSION = "7.3"` is shown in the window title and the footer (next to the signature) - bump it with every shared build.
- `QS_AI_Takeoff/pytest.ini` (`testpaths = tests`): `pytest` from that folder no longer collects the
  AutoCAD-only `tools/test_*.py` scripts. 82 tests pass.
- Unused variables / imports removed (pyflakes). The few left are intentional (availability checks, a dict read).

## v7.4 — PDF Tools: review & preview inside QS CORE (no window inside a window), all themes
- PDF Tools has two rail entries: **FF&E Take-Off** and **🔍 Review & preview** (`_ffe_build_review_tab`).
  After a count the preview opens there by itself (`_ffe_done` → `_ffe_show_review`); "Review & preview the drawings",
  `📂 Open session…` (.ffe) and `📁 Relocate PDFs…` (`F.relocate_sources`) work on the same page. Export Excel from
  the preview = `_ffe_export_review` (worker thread + `save_session_beside`). The separate FF&E program is no longer
  started from QS CORE (it still runs on its own: `python qs_ffe_takeoff.py`).
- `qs_ffe_takeoff.open_review_window(..., parent=<frame>, on_close=)`: built inside the frame; keys bound on the
  toplevel but only act while the review is shown and focus / mouse is on it (`wbind` / `_inside`); Add missing
  items / Markup tools / Legend editor become docked panels (`_Dock`, title bar + ✕) instead of floating windows;
  `win.close()` auto-saves. parent=None = the old stand-alone window, unchanged.
- Themes: V6 `ThemeManager.apply` defines `Bold.TLabel`, `Hint.TLabel`, `Nav.TButton` (the review's styles);
  `_ffe_palette` maps the theme to the review colours (`sheet`, `tag_rev`, `tag_ok`, `tag_info`, `tag_muted`,
  `dock_*`); plain labels / check / radio buttons get the `Card.*` styles (`_skin`); a theme switch rebuilds the
  preview (corrections live in the results).
- The review's bottom bar (Save / Save as / Export / Close) is packed before the plan area - always visible.
- `APP_VERSION = "7.4"`.

## v7.5 — Motion system (premium feel, zero cost to the work)
- One motion language: `MOTION_HOVER` 150 ms, `MOTION_ENTER` 240 ms + `MOTION_STAGGER` 45 ms, `ease_out`
  (≈ CSS cubic-bezier(.2,.7,.2,1)), `ease_back` for the success pop.
- `App._motion_ok()` gates every animation. It needs the Settings "Animations" box ticked and Windows
  "Animation effects" on (`os_reduced_motion()`, SPI_GETCLIENTAREAANIMATION via ctypes, read once).
  It is off while a job runs (`running`, `labeling`, `_cad_active`, `_hud_jobs`), so all the CPU goes to the
  work. When it is off, every state is set at once.
- **Home workflow cards**:
  - Drawn once at rest, tagged `t<i>`. Hover only re-colours and moves that card's own items (`_tile_apply`):
    a 3 px lift, accent border, two-step glow, soft shadow, the bottom bar growing to full width and the
    "LAUNCH →" arrow moving 4 px. One 16 ms timer runs for all the cards (`_tiles_tick`).
  - Hover used to redraw the whole Home page; it is now ~10 ms vs ~26 ms per hover change.
  - Pressed state: the card sinks 2 px with a darker border. A click = press + release on the same card.
  - Keyboard: Tab / arrows / Enter / Space, with a dashed cyan focus ring shown only after a key.
  - Entrance (`_home_entrance`): the cards fade in from the background and rise 10 px, 45 ms apart. It runs on the
    first show and when you come back to Home from another page, never on resize, theme or KPI refresh.
- **Theme switch** (`_set_theme`): the window dims to 88 %, the theme goes on in one pass, then it fades back in
  over 180 ms, so a half-repainted page is never seen. The switch itself is not slower (~170 ms).
- **HUD success**: the status dot pops into a check badge (`ease_back`, 0.32 s) and one light sweep runs along
  the segment bar (0.6 s). The HUD paints at 20 ms only for those 0.6 s.
- Footer fix: the idle counter and bar agree. `_update_sel_label` resets both, unless a result is still on
  screen (HUD busy / done).

## v7.6 — Navisworks Tools · Point Coordinate Spotter add-in
- New rail page **🧭 Navisworks** (`navis`) and a Home card (`TASKS`, `_tile_art("navis")`). A short last row of
  Home cards now spreads over the full width.
- The add-in source ships in `navisworks_addins/PointSpotter/`: C# sources, `build_and_install.bat`, `install.ps1`,
  `uninstall.bat` and the README. Bundled version = `src/Log.cs` `Version` (`pcs_bundled_version`).
  `build_source_zip.py` and `build_dist.py` copy the folder.
- `navis_find_installs()` uses the same search as the add-in's installer: Program Files / `\Autodesk` on each
  fixed drive plus the Uninstall registry keys. A copy only counts if it has `Autodesk.Navisworks.Api.dll`, and
  Freedom is skipped. Each copy shows whether `Plugins\PointSpotter\PointSpotter.dll` is in it, and its date.
- **Install / update** (`_pcs_install`):
  - Refuses while `Roamer.exe` runs (`navis_running`).
  - Copies the add-in to `%LOCALAPPDATA%\QS_CORE\navisworks\PointSpotter` (writable, because the installer
    writes `bin\` and `install_log.txt` beside itself) and starts `build_and_install.bat` with ShellExecute.
    The .bat raises itself to admin.
  - Installs into every Navisworks found, or the one picked in "Install into".
  - Polls `install_log.txt` for `Result: n installed, m failed` / `[ERROR]`, copies the installer lines into the
    Log page and re-detects. If no log appears within 2 min, the admin prompt was declined.
  - Uninstall runs the add-in's `uninstall.bat`.
- **Saved points without Navisworks**:
  - `pcs_sessions()` reads `%APPDATA%\PointSpotter\sessions\*.json` (DataContract JSON: Model, Units, Points).
    `pcs_settings()` reads `settings.txt`.
  - `pcs_out()` repeats the add-in's `SpotterState.Out()`: model units → OutputUnit, then + OffsetX/Y/Z
    calibration. `pcs_label()` = Name or Prefix + 000, and snap counts follow the add-in (Surface / Imported /
    snapped).
  - `write_pcs_workbook()` writes a Points sheet (all models, flat, number format from Decimals) and a Models
    summary. No signature.
  - The table shows the points of one model or all; "Open a .json list…" adds a list saved anywhere.
  - Worker results come back through `self.q` (`call_ui`) via the new `App._bg(work, done)`.
- `APP_VERSION = "7.6"`.

## v7.7 — Slogan: bright, glint and sparks
- "ONE TOOLSET. ONE WORKFLOW." in the header and on the Home banner is built by `_motto_build(where, …)`:
  - a 4-way soft bloom behind the words, and the letters slightly brighter;
  - one text item per letter, so a light glint can sweep across the words: white on dark themes, accent2 on
    light ones. The glint is 0.95 s in every `MOTTO_CYCLE` (6 s).
  - A 4-point spark rides the glint, and 5 sparks twinkle around the words (`MOTTO_TWINKLES`, 0.6 s each).
- One timer (`_motto_tick`) for both places: 30 fps only while something moves, otherwise 250 ms. It only
  re-colours letters whose glint level changed. Average tick ≈ 0.4 ms. Home is skipped while it is not shown.
- Gated by `_motion_ok()` and the app being active: while a job runs, with Windows animation effects off,
  or with Animations unticked, the slogan stays still and bright.
- `APP_VERSION = "7.7"`.

## v7.8 — Slogan: modern / intelligent (replaces the v7.7 sparks)
- `_motto_build(where, …, decode=)` draws the words letter by letter over a hairline "signal" line:
  - **Decode-in**: on the first show of the window and when you come back to Home, each letter cycles through
    code glyphs (`MOTTO_GLYPHS`) and settles left to right (0.12 s + 24 ms per letter, ≈0.7 s), lit in the
    second accent for 50 ms as it lands.
  - **Gradient shimmer**: every `MOTTO_CYCLE` (7 s) a soft accent → accent2 band (cosine profile, 0.22 of the
    width) flows through the words in `MOTTO_SWEEP` (1.6 s, ease-out). On dark themes it's orange → cyan,
    on Light it's blue → violet.
  - **Signal**: a 46 px pulse and a node run along the hairline under the band.
- The stars and twinkles are removed. Same gating (`_motion_ok`, app active) and the same single timer:
  33 ms only while moving, otherwise 250 ms. Average tick ≈ 0.6 ms.
- `APP_VERSION = "7.8"`.

## v7.9 — Core Console jobs on other PCs (SECURELOAD)
- Symptom on a colleague's PC: "Nothing was renamed - AutoCAD Core Console did not confirm the job (exit 0)".
  The job LISP is written to a temp folder, which AutoCAD does not trust. With SECURELOAD = 1 (the default)
  the Core Console silently refuses to `(load)` it, then QSAVEs an unchanged drawing and exits 0.
- `core_console_script(lsp, work)` (used by every Core Console job: rename / recolor, labels, openings) adds
  the temp folder to TRUSTEDPATHS and sets SECURELOAD 0 for the load only, then restores both. They are
  per-user settings and are always put back.
- `run_acad_labels` now goes through `run_acad_lisp` (one runner).
- When a job does not confirm, `console_hint()` says why from the console output:
  - no output = Core Console did not start / not full AutoCAD;
  - untrusted / secureload = blocked by policy;
  - locked / read-only drawing;
  - drawing not valid / newer DWG version;
  - the LISP `error:` line.
  It also shows the last lines. The full output of the last job is kept in
  `%TEMP%\QS_CORE_console_last.txt` for support.
- `APP_VERSION = "7.9"`.

## v8.0 — Quantities run: live progress inside a drawing, real Stop, no empty Excel
- Symptom: a big drawing "loads and does nothing" (Processed 0 for a minute), and Stop then writes an empty
  Excel.
  Cause:
  - one large DWG (e.g. 29 MB, 30k ACIS regions) spends minutes converting, reading and measuring;
  - the UI only showed "Running…";
  - Stop was only checked between objects, so it could not end the conversion;
  - an Excel was written even with 0 finished drawings.
- `process_file(..., progress=)` reports `open` (converting / reading), `read` (from `_open_doc` via
  `timing["prog"]`) and `measure` i / ~N objects every 200 objects. In thread runs `App._fprog` rate-limits
  it into the queue (`fprog`).
  - The tree row and the footer show the stage, the count and the elapsed time, with a note for drawings
    ≥ 15 MB.
  - The bar and % move inside the drawing.
  - `run_pool` waits with a 1 s timeout and sends a `beat` (elapsed) for each running drawing.
- `Converter.to_dxf` uses Popen + poll instead of `subprocess.run`:
  - `conv.stop` (the run's stop event) kills the converter at once;
  - the timeout kills it with a clear message;
  - stderr goes to a file, so a full pipe can't hang it.
  - `__getstate__` drops the Event, so process pools still pickle the converter.
- Stop before any drawing finished → `stopped_empty`: "Stopped - nothing was extracted, no Excel written" and
  no workbook. Partial results are still exported when at least one drawing finished.
- `APP_VERSION = "8.0"`.

## v8.1 — The real cause of the endless "Measuring": ezdxf ACIS lookup was O(n²)
- py-spy on a 25,000-region drawing (real ASM SAB blobs) showed every REGION waiting in
  `ezdxf.sections.acdsdata.AcDsDataSection.find_acis_record`. That function scans ALL the ACIS records of
  the ACDSDATA section to find one entity's data, so the time grows with the square of the region count:
  0 → 5,000 regions took 95 s, 5,000 → 10,000 took 257 s, and the whole drawing would take ~30+ minutes.
- `_patch_acds_index()` (run at import, so spawned workers get it too) replaces it with a handle → record dict.
  It is built once per document and rebuilt when the record count changes (new / deleted ACIS data). It
  returns the same record as before (the first match).
- Same 25k-region drawing, 78 Data Extraction columns: **35 s in total** (read 4 s, measure ~31 s), area
  unchanged. It also speeds up every other place that reads ACIS from a DXF / converted DWG: Facade takeoff
  from file, previews, openings, labels.
- `APP_VERSION = "8.1"`.

## v8.2 — Welcome screen redesign (blueprint intelligence · digital construction)
- `WelcomeSplash` was rewritten. The App-facing API is unchanged: `WelcomeSplash(app, replay=False)`,
  `.step(text)`, `.ready(done_cb)`, `.close()`. Start-up order, the `show_welcome` setting and Settings ›
  "Show it now" are also unchanged.
- **Layout** (1080 × 620 design size, scaled to 80 % of the screen, 0.62-1.2×):
  - left: logo + wordmark, greeting, "ONE TOOLSET. ONE WORKFLOW.", "Takeoff • BOQ • Automation • AI", a short
    description, and **OPEN WORKSPACE →**;
  - right: an isometric podium + tower wireframe on a blueprint grid that fades towards the copy;
  - bottom: version, the real start-up status, a "Show at startup" check and the signature.
  - Greeting: "Welcome back, {user}", or "Welcome to QS CORE" when the user name is missing or generic
    (user / admin / root / owner / PC brand names…).
- **Signature animation** (time-based, ~2.6 s, `ease_out`):
  - grid fade 0-0.45 s;
  - building lines draw in order — hidden edges dashed, then edges, floor lines and mullions — 0.25-1.6 s;
  - dimension lines W / D / H, level marks L01-L10 and two snapped measurement points 1.45-1.95 s;
  - logo 1.55 s, greeting / tagline / text 1.75-2.4 s (8 px rise);
  - button 2.15-2.55 s;
  - then one quiet scan line over the building, every 9 s (none with reduced motion).
  - There are no numbers on the drawing (no made-up quantities), no emoji, helmet, rebar or rotating squares.
  - The clock advances by at most 50 ms per frame, so the main window building behind the splash pauses the
    intro instead of skipping it.
- **Interaction**:
  - a click on the screen or Space/Esc finishes the intro at once; Enter / the button opens the workspace;
  - Tab toggles a dashed cyan focus ring on the button;
  - the button has hover (lighter amber + cyan border) and pressed (darker, text down 1 px) states.
  - Auto-open 5 s after the workspace is ready (8 s when replayed), unless the mouse is moving over the screen.
- **Status** is real: the app's `step()` texts with a pulsing amber dot, then "Workspace ready · DWG engine:
  <name>" (green), or "DWG engine not set up yet (Settings)" (amber). There are no percentages.
- Reduced motion (Windows animation effects off, or Animations unticked) shows the final screen at once.
- Measured: tick 0.8-1.0 ms on average at 1366×768, 1600×900 and 1920×1080; the screen closes in ~0.45 s.
- `APP_VERSION = "8.2"`.

## v8.3 — Scan current CAD: no more "AutoCAD did not start the reading routine"
- Symptom: "No regions were read - AutoCAD did not start the reading routine". QS CORE sends
  `(load "qs_regdump.lsp")` through `SendCommand`, and some PCs never run it: a command still active, a
  dialog open, the LISP blocked by a SECURELOAD / Trusted Locations policy, or the command line not taking input.
- Before sending, `CMDACTIVE` is checked; if a command is running, Esc Esc cancels it.
- **Plan B `com_region_read(doc, s, step, stop)`**: if the routine has not started within 20 s (was: an
  error after 45 s), the queued load is cancelled and the REGIONs are read straight through COM.
  - It uses a selection set with the filter REGION + Model (0 / 410).
  - Per region it reads Handle, Layer, Material (BYLAYER → the layer's material), Hyperlinks(0) URL and
    description (else PE_URL XData), ZPARENT XData, Area, Perimeter, Normal and GetBoundingBox.
  - It writes the same text as QSREGDUMP, so `parse_region_dump` and everything after it are unchanged.
  - SURFACE objects are only counted (S line), because their area needs the THICKEN routine.
  - Progress and ETA show in the footer; Stop works.
  - It is slower than the LISP (every property is a call into AutoCAD) but does not depend on the command line.
- Tested with a mock COM document: R lines, BYLAYER material, hyperlink number, and an opening inheriting the
  wall number through ZPARENT.
- `APP_VERSION = "8.3"`.

## v8.4 — Facade Takeoff: read → choose → export (no automatic Excel)
- Before: every read (Scan current CAD / ticked drawings / Data Extraction) wrote the Excel straight away.
  "Select layers / materials" only became usable afterwards and rewrote that file.
- Now the left panel ends with three numbered steps:
  **① Read the regions** (Scan current CAD · ticked drawings · Data Extraction) → **② Choose what goes to the
  Excel** (🎯 Select layers / materials…, enabled after the read) → **③ Export** (📊 Export Excel, accent).
  - The read fills the table and the CAD preview, and the info line says "not exported yet".
  - Apply in the selection dialog only updates the table and preview. It rewrites the Excel only if one was
    already exported in this session (the button then says "Apply & update the Excel").
  - `_t3_export()`: writes to "Excel file" (a folder → Facade_Takeoff_<date>.xlsx, blank → Save As). If the file
    is open in Excel, a dated copy is written next to it. The summary message is rebuilt from the current
    selection (`_t3_after_export`).
- New option "Export right after reading (skip step ②)" (`facade_auto_export`, default off) keeps the old
  behaviour.
- Tested: after the read no file, the selection (one layer off) leaves the file unwritten, then Export writes one
  file with the selected 100 of 120 regions and the message counts match.
- `APP_VERSION = "8.4"`.

## v8.5 — Shares as Excel formulas · tolerant share parsing · missing numbers explained · smoother material renaming
- **"(no split)" although the material has @**: `parse_split` used to reject a material if one share had no %
  ('Power-65%@Tawazun-0%@Ammar-0' → whole material "(no split)"). It also rejected a missing @
  ('Tawazun-0%Ammar-40%'). It now accepts:
  - a share without % (= that number);
  - a % followed directly by a name (the delimiter is inserted);
  - spaces;
  - any delimiter (`SPLIT_DELIM`, option "Share delimiter" on Facade Takeoff ②, saved as `share_delimiter`).
- **Excel**: Detail has a new last column **Shares (text) ✎**, the normalised split, e.g.
  `Power-0%@Tawazun-40%@Ammar-0%` or `(no split)-100%` (yellow, editable).
  - Every Subcontractor k / Sub k % column is a formula that splits that text at Rules!B10 (the delimiter):
    name = text before the last '-', % = the number after it.
  - Sub k Qty = Net × N(%).
  - Summary SUMIFs read those formula results, so editing a Shares text cell re-splits the line live.
  - Checked with LibreOffice recalculation: names, %, quantities and the Summary are correct, including
    'Al-Rajhi-50%@B-50%' (a dash in the name).
- **Missing hyperlink numbers** (`number_gaps`) are now computed over everything read, not only the selected
  layers / materials. The Summary has two lists:
  - "not found in the drawing (no region carries them - check ZLABEL)";
  - "in the drawing but left out by the layer / material selection".
  The Log says the same.
- **Material renaming (Subcontractor Materials)**:
  - inline editing: Enter / Tab / ↓ save and open the next row's editor, ↑ goes to the previous one, Esc
    cancels, Enter / F2 on a selected row starts editing;
  - refreshing keeps the scroll position and the selection;
  - an empty name goes back to the automatic name.
  - New **From → To** rules (text replacements applied live to every listed name, e.g. `@Ammar-0` →
    `@Ammar-0%`), with Add / Remove; they are saved in the settings (`mat_from_to`). A name you typed
    yourself is not changed by the rules.
- `APP_VERSION = "8.5"`.

## v8.6 — 3D preview: AutoCAD-like navigation, selection with a data card
- Mouse, like AutoCAD:
  - wheel = zoom;
  - **middle drag = pan**, **Shift + middle drag = orbit** (no Tilt / Orbit buttons needed);
  - right drag / Shift + left drag / Shift + wheel = orbit;
  - Ctrl + left drag = pan (touch-pads), Alt + wheel = tilt.
- Selection (`_selset`):
  - left click = one region;
  - left drag → = **window** (completely inside, solid box), ← = **crossing** (touching, dashed box);
  - Ctrl / Shift + click / drag = add / remove;
  - **double-click a region = every region with its hyperlink number** (wall + openings + borders),
    double-click on empty space = fit;
  - Ctrl+A = all, **Esc = clear**, **Ctrl+C = the selected regions as tab-separated lines** for Excel.
  - `_box_pick` tests the projected corners with numpy, the same arrays as the drawing.
- Data card (top-right, `_sel_paint`):
  - one region: No. (and how many regions share it), Type, Layer, Material, Facade, Handle, Area, Rule,
    + / − / net, Split;
  - several: count per type, the number ranges, the top layers, Σ area and + / − / net.
  - The selection stays highlighted while you pan / zoom / orbit; a new takeoff clears it.
- Facade Takeoff ①: the Data Extraction button is now "From an AutoCAD Data Extraction table…", with a note
  saying it is only for when AutoCAD is not available (it reads the DATAEXTRACTION Excel / CSV you exported).
- `APP_VERSION = "8.6"`.

## v8.7 — Ideas from Spotter Takeoff Studio: floors · zones · units check · Checks sheet · take-off review
New code lives in two side modules next to the main file (the V6 file only calls them), both pure Python
and covered by `QS_AI_Takeoff/tests/test_qs_core_quality.py`:
- `qs_quality.py` - floor / discipline from names, units check, zones. `build_dist.py` and
  `build_source_zip.py` copy it (and `qs_spotter.py`) next to QS CORE.
- `qs_spotter.py` - reads a Spotter take-off workbook (Take-off, Checks, Zone x Floor sheets, read-only, cached
  values; the Elements sheet is never loaded).

**Quantities › Floors · zones · units check** (new section under *What to extract*; saved in the config):
- *Floor & discipline from the file / folder name* (on by default):
  - `Arch_L01.dwg` → Level 01, `GF` → Ground Floor, `B1` → Basement 01, `First Floor Plan` → Level 01, `1F`,
    `Roof`, `LG`, `Mezz`; revision tokens (`Rev B1`) are ignored; the folder is used when the name has none.
  - Optional rules first: `*_P1_* = Podium 1; *GF* = Ground Floor`.
  - Discipline from codes in the name (AR, ID, ST, MEP, PL, FP, LS, FC…, or an `A-101` sheet number).
- *Zone layers* (wildcards): closed polylines / circles on those layers are zones, named by the TEXT / MTEXT
  inside (else the layer name, numbered). Each object gets the smallest zone that holds its centre, or
  `(outside zones)`. Objects on the zone layers are left out of the quantities (reference geometry; counted
  in Checks as INFO).
- *Zones drawing* (optional): one key plan for every drawing, same coordinates. Read once per run on the runner
  thread (`load_zones_file`), kept in metres in `s["zones_ext"]`, scaled to each drawing's unit. If none of its
  outlines is on the zone layers, every closed outline is used.
- *Units check* (`Fix when sure + flag` / `Flag only` / `Off`), in `drawing_quality()` before measuring:
  - size of what is drawn = 2 × the 90th percentile of the distance to the median of cheap object locations
    (`sample_points`, no geometry), so up to 10 % stray objects do not matter; `$EXTMIN/$EXTMAX` if too few;
  - believable plan / elevation = 5 m … 5 km;
  - **fixed** only when sure: wider than 50 km (millimetres read as metres), or the header's own
    `$MEASUREMENT` (metric / imperial) disagrees with the declared unit (the hotel plan declared *Inches* but
    drawn in metres); a too-small drawing could be a detail, so it is only **flagged** (Suspect);
  - user override units are never touched. Every decision: Units Source / By File / Log / Checks.
- New Data Extraction columns Floor / Discipline / Zone (category *Location*, not in the column picker: added by
  `_run_columns` when the options are on) and breakdown groups Floor / Discipline / Zone (`GROUP_PROPS`,
  `LOCATION_PROPS`; their sheets are skipped when nothing was found).

**Excel** (`write_workbook`):
- **Checks** (2nd sheet, `write_checks_sheet`): 1. Area and Total length in Data Extraction / By File / By Layer /
  Zone x Floor / Summary with the largest difference and OK / CHECK (all formulas); 2. drawings not processed,
  no objects, units fixed / to check, no floor, objects / area outside every zone (formulas on By File / Data
  Extraction), XREFs not loaded, OFF / FROZEN objects, invalid geometry, zone-layer objects; 3. the list of drawings
  to look at (`quality_issues`).
- **Zone x Floor** (3rd sheet, `write_zone_floor_sheet`): area, length and object count of every zone on every
  floor as SUMIFS / COUNTIFS on Data Extraction, with a *Layer filter* and an *Object type filter* cell
  (wildcards). Layout is fixed (block = group row, header, zones, total; one blank row) because Checks points at
  its grand totals before the sheet is written (`defer=True`).
- Summary row 4 = the warning line (`quality_warnings`) - the KPI rows stay at B5…B15 (Checks reads B11 / B14).
- By File gets Floor, Discipline, Zones, Units Check, Units Check Note at the end (totals columns unchanged).
- Settings sheet lists the new options.
- Drawing list: the Units column shows `⚠ fixed` / `⚠ check`; the Log adds a units line and the floor / zones line.

**Navisworks page**
- The bundled add-in is **Spotter Takeoff Studio v3.58** (`navisworks_addins/PointSpotter`, same folder / DLL name
  so installs and `%APPDATA%\PointSpotter` data carry over) with both floor take-off guide PDFs (Help buttons).
- Tab *Spotter Studio* (renamed) + new tab **Take-off Review** (`_build_spotter_review`): open a take-off Excel
  (recent list in `cfg["spotter_recent"]`), filters (zone, floor, unit, CSI division, search with * ?, only the
  lines to look at), KPI cards, bar chart by division / zone / floor / section / category / material (click a bar
  = filter), the add-in's own Checks, the lines table, and *Export view to Excel* (lines + totals per unit as
  SUMIF formulas + source). Reading runs on `_bg`.
- `APP_VERSION = "8.7"`.

## v8.8 — Optimize (same results, measured on a 150,000-object / 48-zone drawing)
Every change returns identical records / totals (checked object by object against v8.7):
- **Record building** (`process_file › make_rec`): the row tuple is built with `tuple(map(d.get, cols))` (C speed)
  instead of a generator; `object_fields(..., general, per_type)` skips a whole block when none of its columns
  is exported (`GENERAL_FIELDS`, `TYPE_FIELDS`); `_rd` / `_put_xyz` have a float fast path.
  → quantity-only columns **8.7 s → 5.7 s (×1.5)**; all columns ×1.06–1.09.
- **Group totals**: only the groups in use are summed (Floor / Discipline only with floors on, Zone only with
  zones); no throw-away list per object.
- **Zones** (`qs_quality.ZoneIndex`): zones bucketed on a 64 × 64 grid, smallest first → 3× faster lookups,
  same answer as `zone_of` (test). `zones_from_doc` filters by type first and matches each layer name once;
  `sample_points` indexes every n-th object instead of walking them all.
- **Excel writer**: one cached style per (font, fill, format, alignment, border) - keyed by value, never by
  `id()`; `lxml` added to the requirements (openpyxl uses it automatically): 150,000-row export
  **91 s → 71 s**. The rest is openpyxl itself; for very large sets the CSV option stays the fastest.
- **Zone x Floor**: `IF(AND($B$3="*",$B$4="*"), SUMIFS(zone, floor), SUMIFS(zone, floor, layer, type))` - with the
  filters at * (the default) Excel scans 2 columns instead of 4 on every recalculation.
- `APP_VERSION = "8.8"`.

## v8.9 — 2D Takeoff › 〰 Strip Take-off (linear finishes drawn inside blocks)
GRG cornices, skirting, coving, shadow gaps, LED profiles, bulkhead edges… drawn as edge lines, thin hatches or
exploded hatch patterns inside room blocks → clean **orthogonal LWPOLYLINES** on the **inner / outer edge or
centre** of the drawn strip, room **name-number in the Material**, legend for **Select Similar**, Excel per room.
- New modules next to this file (V6 only wires them - see note 5 "V6 is a monolith"):
  - `qs_strip_takeoff.py` - engine, no Tk / COM. `StripParams` holds every variable (mm, auto-scaled by
    `$INSUNITS`); `run(doc, params)` adds the runs / legend / tags to the doc; `write_excel(path, results)`
    (Summary · Rooms · Runs, live SUMIFS, no signature). Also a CLI: `python qs_strip_takeoff.py in.dxf out.dxf --xlsx …`.
  - `qs_strip_page.py` - `StripPageMixin`: the page (`_build_strip_page`), presets (built-in + user, kept in
    the cfg as `strip_presets_json`), `_run_strip` worker (posts `tool_prog` / `tool_done`), `_strip_done`.
- Pipeline per block definition (cached): instances = first insert whose definition holds the strip layer
  (nested strip geometry flattened, any depth, mirror / rotation / scale from `matrix44`) → raster + merge
  (`merge_radius`) → Zhang-Suen skeleton (`skeletonize_np`: numpy port of scikit-image's LUT, identical pixels,
  no new package) → snap to the block's principal directions (no slopes / chamfers) → the two strip edges per
  segment (`strip_width_min/max`, mixed widths per block) → inner = shorter edge path, outer = longer, centre →
  corners by intersection, free ends to the real strip end, T-junction ends snapped, closed loops closed.
- Room labels: name text (TEXT/MTEXT on `name_layers`) inside the run outline (+`label_search`) closest to its
  centre; number = nearest text on `no_layers` matching `no_regex`; Material = `material_template`
  (`{name}-{no}`). Suites tagged in two zones keep one Material (listed in Checks).
- Output: `_STRIP` copy (or overwrite + `_BAK`); DWG written back through ODA, otherwise a `_STRIP.dxf`.
- Wiring in V6: `class App(StripPageMixin, tk.Tk)`; `_build_tools_tab` → `self._build_strip_page(tn)`;
  `_on_tool_done` routes `"strip"`; `btn_strip` in `_busy_tools`; guide text "Strip Take-off". If the two files
  are missing QS CORE still starts and the tab says why.
- Validated on Raffles Diriyah GRG-C01: Level 01 **1,480.33 m** (75 room blocks), Ground **967.11 m**
  (52 rooms, Material TSK-068 …); same floor outer 971.75 m, centre 969.49 m.
- Tests: `QS_AI_Takeoff/tests/test_strip_takeoff.py` (synthetic rotated + mirrored room: inner 13,000 /
  centre 13,050 / outer 13,100 mm, Material, orthogonality, legend swatch, skeleton).
- `APP_VERSION = "8.9"`.

## v8.9 - Windows executable (QS_CORE.exe)
- **Build:** double-click `BUILD_EXE.bat` (uses `.venv` if present, else `py -3.12`, else `python`). It installs PyInstaller +
  `requirements-runtime.txt`, runs `QS_CORE.spec`, and writes `dist\QS_CORE\` + `dist\QS_CORE_v<ver>_win64.zip`.
- **Layout:** `QS_CORE.exe` (QS CORE icon from `config\qs_core.ico`, version info from `APP_VERSION`, no console) ·
  `_internal\` (Python runtime + packages) · `app\` (the .py sources, QS_AI_Takeoff with config/LISP/logs/output, add-ins).
  Keep the three together; copy the whole `QS_CORE` folder (or the zip) to other PCs - no Python needed there.
- **Entry point:** `QS_CORE_exe.py`. The app modules are analysed (so every dependency is bundled) and then removed from the
  archive: they run from `app\` as normal files, so every `__file__`-based path keeps working and config stays writable.
  Bug fixes can be dropped into `app\` without rebuilding, unless they add a new package.
- **Walls & Rooms in the exe:** `_run_qs_pp` starts `QS_CORE.exe --walls-rooms <main.py> ...` instead of `pythonw main.py`.
  Process pools (spawn) work through `multiprocessing.freeze_support()` in the launcher.
- No console: prints/tracebacks go to `app\QS_AI_Takeoff\logs\qs_core_exe.log` / `walls_rooms_exe.log`; a start-up
  crash shows a message box.
- Not bundled (optional imports): `cv2`, `scipy` (FF&E tag OCR extras). Shipped `project_rules.json` has personal paths cleared.
- Logo: header mark top-left (`draw_logo`), title-bar/taskbar icon (`iconbitmap` -> `qs_core.ico`), exe file icon (spec).

## v9.0 — Quantities run: no more out-of-memory crash, ~2x faster first run, ~6x faster repeat
Field report: data extraction slow, memory keeps growing, "ran out of memory", then it starts from the beginning.
Measured on a synthetic 30 MB DXF / 120,000 objects (+ two small drawings), all 82 Data Extraction columns:
- **Cause 1 - memory.** One worker holds a whole drawing: ~16x the DXF size (490 MB for the 30 MB DXF).
  Workers default to *CPU cores − 1* (up to 8), with no regard for drawing size → several large drawings at
  once exhausted the RAM.
- **Cause 2 - "starts from the beginning".** When Windows killed one worker, the process pool broke and
  *every* drawing still running came back as `BrokenProcessPool`. `_runner` then measured all of them again,
  at the same time, in threads **inside the QS CORE window** → the window ran out of memory too.
- **Cause 3 - Excel.** openpyxl writes ~11 µs per cell: the 4.6 million cells of Data Extraction took ~55 s of
  a 90 s run.
- **Cause 4 - export lost.** A control character in a text / attribute (MTEXT codes) raised
  `IllegalCharacterError` while writing the workbook, after every drawing had been measured.

New side modules (pure Python, `tests/test_runsafe.py`, 12 tests); V6 only calls them:
- `qs_runsafe.py`
  - `estimate_need` = 220 MB + 20 × DXF size (the converted DXF from the cache when there is one, else DWG × 5);
    `available_ram` (GlobalMemoryStatusEx / /proc/meminfo / psutil);
  - `MemoryGate`: a drawing starts only when the running estimates + its own fit in
    85 % of (free RAM − 900 MB). The largest drawing alone is always allowed. Drawings run largest first
    (`plan_order`); small drawings fill the gaps.
  - `pool_kwargs`: `max_tasks_per_child=1` when a drawing needs ≥ 1 GB, so each worker returns its memory to
    Windows after one drawing (else 8). A spawned worker costs ~0.5 s.
  - `ResultCache` (`<cache>/results/*.qsr`, 4 GB cap, oldest first): (info, records) per file path + size +
    mtime + `settings_key` (all run settings, set-order independent, + APP_VERSION + converter). A stopped or
    crashed run resumes where it stopped; a repeat run of unchanged drawings skips conversion and measuring.
    Log: "↻ n drawing(s) unchanged … reused"; drawing log line says "reused from the results cache".
    *Clear cache* deletes it too; the cache size label counts it.
- `_runner`:
  - every run (even one drawing) goes through a worker process when Workers > 1, so a crash never takes the
    window down;
  - after a `BrokenProcessPool` the drawings that were running are measured again **one at a time** in a
    fresh single-worker process; one that crashes alone is reported *Failed - Out of memory … (estimated need,
    free)*, and the rest continue in a new pool with half the workers;
  - threads are used only when no process pool can be started at all (old fallback), never for a crashed
    drawing.
- `qs_xlsx_fast.py`: Data Extraction (≥ 5,000 rows) is written by openpyxl with its header only (table, range,
  widths, freeze, styles as before); after `wb.save` `fill_rows` streams the rows into that sheet as
  SpreadsheetML (numbers `%.16g` with the column's style id, inline strings, booleans, empty cells skipped).
  If anything fails, `write_workbook(..., fast=False)` writes the whole workbook the old way.
  Checked: every cell of every sheet (value + number format), tables and frozen panes identical to openpyxl
  on 120,000 rows; LibreOffice opens it and the Checks sheet shows OK.
- `xl_text`: control characters are dropped from text cells (openpyxl path and fast path).

Timings (same machine): fresh run **90 s → 34-42 s**; repeat run **58 s → 9 s**; workbook **70.6 s → 8.2 s**.
Not changed: reading a DXF (ezdxf, ~0.5 s per MB) and measuring - their results are identical.
- `QS_CORE.spec`, `build_dist.py`, `build_source_zip.py` ship the two new modules.
- `APP_VERSION = "9.0"`.
