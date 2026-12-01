# Spotter Takeoff Studio

**Draw it · Find it · Filter it · Quantify it**: zones, floors, selection sets and CSI quantities for Navisworks Manage 2023. *(formerly Point Coordinate Spotter)*

Pick points on the model with **real snapping** (endpoint / midpoint / edge). Each point gets a number on the model and a saved viewpoint, and you can export the list to Excel.

**v3.58: Outlines → AutoCAD (rooms, floors, ceilings as polylines)**
- New button **Outlines → AutoCAD** in the take-off window. Tick what to send for this take-off: **Rooms**, **Floors / finishes**, **Ceilings** (with how many each), and / or **the elements selected in Navisworks**.
- Each element's outline in plan (the boundary of its top faces) becomes a closed polyline in the shared coordinates; holes (shafts, courtyards) are separate closed polylines.
- In AutoCAD's Properties: **Global width** = the width you choose, **Elevation** = the element's level, **Thickness** = its height (room height), **Layer** = kind + floor (e.g. `ROOMS-HOTEL_FIRST_FLOOR`), **Hyperlink** = room name + number, with the description: name, number, area, floor, level, height, type, material.
- Optional label in the middle (name + number, area, floor) on a `…-TXT` layer. Progress window with time left and Cancel.

**v3.57: Excel export of a 700,000-element take-off no longer stalls**
- The coverage check grouped the element rows by the Navisworks element object; with 725,000 rows that comparison stalled the export for over 40 minutes before a single row was written. The rows are now grouped by a plain key (file + Revit element ID).

**v3.56: Export Excel shows its progress**
- Export Excel opens a progress window: the sheet being prepared / written, a bar with the %, the time elapsed and **the time left (ETA)**, and **Cancel** (the unfinished file is deleted). Navisworks no longer shows "Not Responding" while a big take-off (700,000+ elements) is written. The separate Elements CSV reports its rows too.

**v3.55: choose the files to take off · faster split**
- **Files to include** (before the run, on a model made of appended files): tick the files to read. **Architecture only (AR + ID)** picks the architecture and interior files: on the Hotel NWD that is 12 of 42 files and about 20 % of the elements, so the whole run is about 5 times faster. The choice is remembered; Checks › part 4 marks the files left out.
- The split takes each element's box from the model index instead of asking Navisworks again, and refreshes the window at most ~6 times a second instead of per element on a zone line.

**v3.54: a full federated take-off fits in memory**
- The run on the Hotel NWD (650,000+ elements in 14 zones) ran Navisworks out of memory at zone 12. Each element row held its own Navisworks object and ~30 texts of its own.
- Now the rows keep their element in Navisworks' native collection (fetched when needed; elements still compare and group correctly), the repeated texts (category, family, type, material, level…) are stored once, and the raw property values are kept only for *Elements: full*.
- Measured on the model: 400,000 element rows take-off in 4.8 min at a steady 0.6-0.9 ms per element, with 265 MB of .NET memory.

**v3.53: tall dialogs fit the screen**
- A dialog taller than the screen (the zone take-off options on a laptop) now opens as a resizable window that fits the screen: the options scroll, and the **Create zones / Run / Cancel** buttons always stay visible at the bottom.

**v3.52: the whole federated model, read safely and fast (tested on the Hotel NWD)**
- **Every element of every appended file is now found**: 780,271 elements in the Hotel NWD (AR 52k, ID 101k, MEP / ST the rest), where earlier versions saw 2,259 - most files gave one phantom "element".
- **No more crashes**: Navisworks' own Search crashes inside some files (access violation in `lcodapi.dll`, on `PL-A00-2000000.nwc`), which no add-in can catch. The appended files are now read by their tree (File › Level › Category › Family › Type › element), never by Search.
- **Model read: 162 s** for the 780,271 elements (was 670 s, then crashing): the elements are kept in Navisworks' native collection instead of 780,000 .NET objects, which slowed every new one.
- **Split on the zone lines**: by a sample of the element's box by default (exact for straight walls, slabs, pipes). Reading the real geometry cost 1-2 s per element and thousands cross the lines on a full model. Tick *Precise split by the real geometry* in the zone options to get it back.
- Measured on the model: quantities 0.65 ms per element, steady over 100,000 elements.

**v3.49: every file of an NWD read by one native search (no crash, no slow walk)**
- Built on v3.47 (v3.48, made elsewhere, expanded each container node with a new recursive search and crashed Navisworks on large NWDs; it is not used).
- An NWD of appended files is now read with **one native search without pruning**, so the search goes past the file / level nodes that carry an *Element* tab and reaches every real element of every file (AR, ID, ST, MEP…). In memory: file / level nodes are dropped, building-sized nodes are dropped, and an element nested in another (a family in a host) is counted with its host, so nothing is counted twice.
- The slow tree walk is only a fallback for files with no Revit elements at all. Stop works during the read.
- The log line `search under the appended files:` gives hits, nodes left out and nested elements; `files seen:` gives each file's count.

**v3.47: phantom file "elements" removed - the real fix for the slow runs and the missing architecture**
- In this NWD, 40 of the 42 appended files were coming back as **one "element" each**: the file's own container node carries an *Element* tab, the search stopped there (PruneBelowMatch) and never reached the file's real content. That one phantom element had the **whole building as its box**, so it fell inside every zone and the split read the entire file's geometry over COM - that was the constant 3-4 minutes per zone, and it also blinded the hidden-elements count.
- Now container / file nodes are never elements: such files are read by the tree walk (their real elements found, hidden ones honoured), and a file / container box is never geometry-read (box sample instead).
- The walk counts the hidden branches it skips: the `files seen:` log line and **Checks › part 4** show "+n hidden parts skipped" per file, and the hidden-elements question also appears when whole files are hidden.

**v3.46: hidden elements can no longer disappear silently**
- **Before every run** the tool counts the model's elements with and without the hidden ones. If a meaningful part is hidden (a hidden AR / ID file empties the architectural quantities without a trace), a question appears: **Yes** = count the hidden too (this run), **No** = leave them out, **Cancel** = stop and unhide first (Selection Tree › right-click › Unhide All).
- **Checks › part 4 › ALL FILES** goes CHECK and says how many hidden elements were left out.

**v3.45: Multi-leader stays on · Move stays on · text wraps**
- **Multi-leader is a latch**: press it once and draw leaders one after another - as soon as one is placed the next begins. Press the button again (it shows **■ ON (Esc)**) or **Esc** to stop.
- **Move stays on too**: select an annotation in the list, press Move, and every click moves it again until Esc or the button. Move is enabled whenever a row is selected.
- **Leader / text notes wrap**: a long text breaks into lines at the box width (typed new lines are kept), instead of one endless line across the view.

**v3.44: Split many times faster · image type (PNG / JPEG…) and DPI**
- **The split no longer reads geometry for elements cut only by the floor planes.** An element fully inside the zone outline in plan is shared **by its height** inside the band - the stated rule, computed directly instead of reading its triangles over COM (which took ~7 s per wall and made each zone take minutes). Only elements crossing the plan outline still get the full geometry split. A 14-zone run drops from ~45 min to a few minutes.
- **Markup › Save image / Print / PDF views**: choose the **image type** (PNG, JPEG, BMP, TIFF) and the **resolution** (96 / 150 / 300 / 600 DPI) in the two new boxes. They apply to Save image, Save images and the PDF pages, and are remembered.
- The log line `files seen:` lists every appended file with the elements it gave (and HIDDEN when it is hidden): the first thing to read when quantities look low.

**v3.43: Stop works mid-zone · faster split · counted-vs-seen check**
- **Stop** now stops inside the zone being read, not only between zones. The finished zones are kept and saved; Run again offers **Resume**.
- **Faster split (the slow part of the take-off)**: small elements (pipe fittings, valves, boxes… anything under 0.6 m each way) are split on their box sample instead of reading their real geometry over COM, which took seconds per element. Big MEP models run many times faster.
- Reading the model tree (files without the Revit *Element* tab) no longer asks every node for its categories: one read per branch.
- **Checks › part 4**: each file now shows **Counted** next to **In the file** (what the tool saw), and an **ALL FILES** row reconciles the whole model: saw N, counted M, the rest is in set *ZZ_Zones › 00 Checks › Not counted*.

**v3.42: Snap floor zones to model levels · model scope check · appended files in an NWD**
- **NWD with appended NWC files** (AR, ID, ST, PL…): files whose elements have no Revit *Element* tab were silently left out when other files had it. They are now read through the model tree.
  - A hidden file is left out with Skip hidden, as before, and the log says so.
  - **Checks › part 4** lists every appended file with its elements. A file with 0 elements says **HIDDEN** (unhide it and run again) or *outside the zones*.
- **Floors between the zones › check the bands**: if zones are not at their own floor's model level (for example the 'First Floor' zones sit at the LEVEL 02 height, one storey too high), a **Snap zones to model levels** button appears.
  - One click moves every zone to its floor's level, matched by name: Basement 02 → Level B2, First → Level 01…
  - Split levels follow the zone's word (North / South / Central). Otherwise the nearest level of that floor is used. Ceiling / RCP-type levels are never used.
  - Zone Z is then read as BOTTOM. The Z column is updated and **Ctrl+Z** undoes it.
- **Excel › Checks (part 4) and the warning line on top**: **MODEL SCOPE** shows when almost none of the elements are architectural (walls, doors, windows, ceilings, floors). Then look at part 4: an AR / ID model with 0 elements is hidden (Skip hidden), placed in other coordinates (outside the zones), or not loaded.

**v3.41: Deep search fixed · Navisworks 2026 · installer skips Exporters**
- **Advanced search › Deep search** no longer crashes Navisworks. The properties are searched in batches of 30 instead of one huge query (every property × 4 spellings).
  - The progress shows batch n / N and the elements found.
  - **Stop** keeps what was found so far.
  - A batch that fails is skipped and logged. The search goes on.
- **Navisworks 2026**: the view image (Markup › Copy view / Save image, Print / PDF views) is found at run time, because `GenerateImage` changed its parameters in 2026. The same build works on 2023 through 2026.
- **Installer**: *Navisworks Exporters* (and any folder without Roamer.exe / ComApi) is skipped. It was reported as "build failed".

**v3.40: Take-off export options always in sight**
- The take-off window's bottom bar now shows the Excel choices next to **Export Excel**. They no longer sit in a popup.
  - **Elements**: full (all), compact, separate CSV or none.
  - **Sheets per CSI division**: one sheet per division, each with its own totals.
- The choices are remembered. Export Excel goes straight to the save dialog.

**v3.39: Markup - multi-leader with its text at once, Move, Send to view; print several views, PDF, copy the view**
- **Multi-leader**: click the arrow tip, then where the text goes, and the text box opens at once. **Ctrl+click** adds more arrow tips before the text position.
- **Move**: select an annotation, then click its new position on the model.
  - A leader moves its text and keeps its arrows on their points. Tick *with arrows* to move the whole leader.
  - A cloud moves as a whole.
- **Send to view**: the camera frames the selected annotation and keeps its viewing direction. Double-clicking a row does the same.
- **Print / PDF views…**: tick the current view and / or saved viewpoints. Each is drawn with its annotations, one page per view, with the view name, model, date and page number on top.
  - **Print (preview)**.
  - **Save PDF…**: one multi-page PDF through *Microsoft Print to PDF*, with no printer dialog.
  - **Save PNGs…**: one image per view.
  - **Copy current view**. The camera comes back to where it was.
- **Copy view** (Markup tab): the current view with its annotations goes to the clipboard, to paste in mail, Word or WhatsApp.

**v3.38: Advanced search - fast, wildcards, capitals never matter, Select on model, Filter list, Save set**
- **Fast**: the word is first matched against the values Quick Find has seen, so only the few properties that can hold it are searched, not every property of every element. Each element found is read on those properties only, by name.
  - **Deep search (every property, slower)** keeps the full search, for a word never seen in the sample.
  - **Stop** keeps what is found so far, and the progress shows while it runs.
- **Wildcards (* ?)**: `*mud*`, `door*`, `2?00x3100` (* = anything, ? = one character, the whole value). Without the option, the word is found anywhere in the value.
- **Capitals never matter**:
  - the search ignores case, and also tries the lower / UPPER / Title spellings for the value types Navisworks compares strictly (identifiers, named values);
  - the final check is done as text, ignoring case.
- **Select on model while ticking**: the ticked rows are selected on the model at once (double-click a row = only that one). There is also a **Select on model** button.
- **Filter list**: narrows the results (text or wildcards). **Tick all / Untick all** act on the rows in view.
- **What is taken** is written under the list: *the ticked rows in view → N elements*. Rows hidden by the filter or unticked are left out of Select on model, the selection set and Quick Find.
- **Save as selection set** inside the window (folder ZZ_QuickFind, a fixed set). **Send to Quick Find** puts them in *Check the selection* (slicers, quantities).

**v3.37: Advanced search in Quick Find; new Markup tab (texts, revision clouds, multi-leaders, Print view)**
- **Advanced search** (Quick Find, full-width button at the top): for elements whose category / material / property you do not know.
  - Type one word. It is searched in **every** property of the elements (category, family, type, material, description, mark, any tab), capitals ignored. Navisworks' own search runs one OR group per known property.
  - The results are grouped by **where** the word was found (*Item › Material = Mud plaster*, *Element › Type = …*), each with its element count. Tick what you need and untick the rest.
  - *Also property names* finds every element that has such a property (e.g. *fire* → every *Fire Rating*).
  - **Select ticked** selects them and fills *Check the selection* (slicers, Quantities → Excel, Save selection set as a fixed set).
  - The properties searched are the ones Quick Find knows. *Load properties* on a selection reads more.
- **Markup** (new tab after Selection Sets): annotations on the model that follow the camera.
  - **Text**: click a point, type the text (several lines allowed).
  - **Cloud**: click the corners around an area, Enter = close the revision cloud.
  - **Multi-leader**: click the arrow tip(s), then the text position, Enter, type the text.
  - Clicks snap like the points (Shift = no snap). Backspace removes the last click, Esc cancels.
  - **Colour, Size, Line width**: for the next one. With *Preview on the selected one*, the selected annotation changes at once.
  - **Visibility**: a Show tick per annotation, Show all / Hide all, *Hide annotations*, *Selected only*.
  - The text is editable in the list (` | ` = new line). Delete removes the selected ones.
  - **Print view…**: print preview of the current view with its annotations (model name and date on top), then Print. **Save image…** saves it as a PNG.
  - Annotations are kept per model in `%APPDATA%\PointSpotter\markups`.

**v3.36: cut elements shared by volume; the bands check offers the other Zone Z reading**
- **Cut elements are shared by VOLUME.** An element crossed by a zone line or a floor plane was shared by the part of its surface inside the zone. The end faces of short, thick elements counted all on one side (a 2 x 2 x 1 m footing cut at 0.5 m: 31.1 % instead of 25 %; a column cut lengthwise: 41.1 % instead of 33.3 %).
  - Now vertical rays on a grid over the element measure the solid inside the zone, and floor planes are found exactly by bisection.
  - Test elements (walls, slabs, columns, beams, ducts, footings): within 0.6 points of the exact share, most exact.
  - Open or broken meshes (odd ray hits) keep the surface share. Elements wholly inside one zone are unchanged (100 %).
- **Floors between the zones: Zone Z = TOP / BOTTOM.** When the floors to check would mostly disappear with the other reading of the zones' Z, the check says so (e.g. *'GROUND LEVEL' zones at 665.7 = model level Level 01 North, the floor above*) and offers a **Use Zone Z = TOP** (or BOTTOM) button. One click recomputes the bands, saves the choice, and shows the check again.

**v3.35: QS Core theme, a cleaner layout at any pane width, sizes that follow the screen scaling**
- **New theme: QS Core**, the look of the QS CORE app: dark charcoal, amber-orange accent, cyan second accent, and a measuring-scale band under the header. It is the first swatch.
- **Every theme has a second accent** (QS Core cyan, Najdi gold, Banking gold…). It is used for the Import Zones list headers (they were always teal), the selected take-off tab and the swatch dot.
- **Layout on a narrow pane** (the default Navisworks width is 420 px):
  - The four tabs stay on **one row** of equal tabs (*All Model Selection Sets* is now *Selection Sets*; the tooltip keeps the full name).
  - The five tiles (Points, Ticked, Snapped, Last snap, Units) share **one row**, and a long value shrinks to fit.
  - A label never ends a line with its box on the next one (*Units* / *Meters*, *Polyline zone width* / *1.00*, *Size*, *Opacity %*, *Line width*…).
  - A row hidden on the current tab no longer leaves an empty gap (the tiles on the Import Zones tab).
- **Sizes follow the screen scaling (125 / 150 %)**: header, tabs, tiles, start button, swatches and number boxes grow with the text, so nothing is cut. The header is laid out from its content instead of fixed pixel positions. Wide windows (take-off, bands check, Place N drawings) never open wider than the screen.
- **Readable colours in every theme**:
  - Text on red buttons (Clear list, Delete selected) is black or white by contrast. It was white on the light red of the dark themes.
  - The @MEmad signature takes the accent that reads best on the header. It disappeared on Najdi's brown header.
  - Bands check: the floors to check get a tint of the theme instead of a fixed peach that was unreadable in dark themes.
  - Take-off window: the tabs are drawn in the theme (Windows draws them white), the division headings stay readable when selected, and no row is highlighted when the window opens.

**v3.34: lighter, faster selection sets, check sets on the model, colour by floor / zone, three fixes**
- **Compact sets** (Import Zones › *Sets* row, on by default):
  - When every element under a tree node (type, family, category, level of a file) is in a zone, the set stores that node instead of all its elements. A whole floor in one zone becomes a few references instead of thousands.
  - This makes sets faster to create and select, and the NWF lighter.
  - Reading a set back (Resume, Sets tab take-off, Update) expands the nodes to their elements again, so the take-off is the same.
  - The gain depends on the zones: a zone that splits every type in two keeps one reference per element.
  - Note: an element added later under such a node (model update) is in the set too.
- **Unchanged sets are left alone**: when a re-run / *Update sets* gives a set the same elements, it is not rewritten (faster, no undo step). The log says how many.
- **Extra sets are optional**:
  - **All zones per floor**: off by default, because the floor folder in the Sets window already selects all its zones.
  - **Cut (shared) sets**: on.
- **Check sets** (`ZZ_Zones / 00 Checks`, floors between the zones):
  - **Not counted (in the zones' area)**: the element's centre is inside a zone in plan and within the zones' heights, but it was counted nowhere.
  - **Partly counted**: part of it lies outside every zone or band.
  - **Found by more than one zone (counted once)**: overlapping zones, or the touching rule.
  - Click a set to see these elements on the model. An empty check set is removed. The status line gives the three counts.
- **Colour by floor / Colour by zone / Reset colours**:
  - Temporary colours (nothing is saved in the model) from the sets of `ZZ_Zones`, one colour per floor folder or per zone.
  - A small legend window lists them, with Reset.
- Fixes:
  - **Overlaps are no longer hidden.** Floors between the zones counts each element once, from the top floor down. Overlapping zones gave the overlap to the first zone, and the Coverage check always showed 100 %. The share each zone found is now kept before that cap:
    - Coverage check: new line *Found by more than one zone*, with the quantity that would have been double counted, and a *Found by zones %* column.
    - Checks sheet: a new row with OK / CHECK.
    - The new check set shows them on the model.
  - **Model levels are kept when the grid-offset step fails.** That step is now inside its own try. Before, any error there dropped every level, and every element became *(no level)*.
  - **The panel is locked while a run reads the model**, so another run cannot start in the middle and share its caches. This covers Run on ticked zones / Update (Stop stays live), the Sets tab take-off and Divide / slice, the Quick Find take-off and a drawn zone's take-off. Labels stay readable.
- Reading a set made of tree nodes (picked in the selection tree) as a take-off now takes its elements, not the node itself.

**v3.33: new name - Spotter Takeoff Studio; Save button next to the themes**
- The add-in is now **Spotter Takeoff Studio**, with the slogan **Draw it · Find it · Filter it · Quantify it**, in the header, the ribbon button and every message.
  - Internal names are kept so nothing saved is lost: `%APPDATA%\PointSpotter`, *ZZ_Zones*, *ZZ_QuickFind*, *ZZ_Point Coordinate Spotter* viewpoints, the install folder.
- **Save** (small, next to the theme swatches): saves the theme and every option as your default ("Saved ✓").
  - Right-click it for **Export settings to a file…** / **Import settings from a file…**, to give the team the same setup.
- The *Floors between the zones* choice (TOP / BOTTOM) and the storey height are now kept in the settings file too (they were lost on restart).

**v3.32: Quick Find slicers + quantities to Excel**
- **Slicers** above the check list, like Excel's: one chip per **Category**, **Level** and **Model**, each with its element count.
  - Click a chip to hide / show its rows; right-click it to show only that one.
  - **Filter** box: text in the category / family : type / level / model (capitals ignored, `*` `?` wildcards).
  - **Reset slicers** shows everything again.
- The check list has a **Level** column (Revit level / base constraint).
- **Quantities (CSI) → Excel**: CSI take-off of the rows in view and ticked. The take-off window opens; *Export Excel* from there.
- **Keep ticked only** and **Save selection set** follow the slicers: after filtering, the set saved is what is in view (a fixed list). With nothing filtered, the live search set is saved as before.

**v3.31: Quick Find - every property shown, titles, capitals ignored**
- **Every property tab and property is listed**:
  - Reading stopped at the first value that is not plain text (GUID, named value, number, date: *Not supported if '!IsDisplayString'*), so the lists were cut short. Every value type is now read as text.
  - The model sample covers the whole model (every Nth element, up to ~8 000), not only its first elements.
- **Property tab and Property can be typed too**: any name works, even one not in the lists.
- **Titles above the boxes**: Join · Property tab · Property · Condition · Value. The first line says *Where*.
- **Capitals never matter**:
  - The fast Navisworks search ignores case (=, contains, starts with, wildcard).
  - When it finds nothing (strict value types), the same conditions are checked element by element as text, ignoring capitals: `*` and `?` in *wildcard* and *=*, numbers read from text like `3.500 m` for > < ≥ ≤.
  - That result is saved as a fixed set (a live search set cannot hold it).

**v3.30: Quick Find tab (select by properties → check → save a selection set)**
- New tab **Quick Find**, between *Import Zones* and *All Model Selection Sets*.
- **1. Find elements by their properties**:
  - One line per condition: *property tab* ▾ (Element, Item, Identity Data…), *property* ▾, *condition* ▾ and *value* ▾.
  - Conditions: =, ≠, contains, does not contain, starts with, wildcard (* ?), >, ≥, <, ≤, is defined, is not defined.
  - The value list holds the values found in the model; you can type any value, and `*` / `?` work.
  - **+ Add criterion** joins the lines with **AND** / **OR** (OR starts a new group).
  - **Load properties** reads the tabs / properties / values from the current selection, or from a sample of each model's elements when nothing is selected.
  - Search in the *Whole model* or the *Current selection*. *Elements only* stops at the Revit element, not its geometry pieces. *Include hidden* also finds hidden elements.
  - **Select** runs the Navisworks search (native, fast) and selects the result.
- **2. Check the selection**: the count per category / family : type / model.
  - Double-click a row to select only those elements.
  - Untick rows and click **Keep ticked only** to trim the selection.
- **3. Save selection set** (bottom corner): saves to the folder **ZZ_QuickFind**; a set with the same name is updated.
  - **Live** (default): a *search set* that keeps the conditions, so it follows the model when it changes.
  - Off, or after a hand trim: a fixed list of the selected elements.

**v3.29: the zone right under / over each zone sets its band; fewer false alarms**
- In a column of overlapping zones, each other floor's level is taken from **the zone of that floor overlapping this one the most**. A part that only grazes it no longer sets the level. Example (hotel, TOP): North first floor 665.7 … 669.5 instead of 667.7 … 669.5 (1.8 m).
- Zones of the same floor are one level only when they cover the same area (at least half).
- The name check ignores sub-levels whose name gives a floor far outside the floors checked (*Lower Level 19 / 60*, *Level 7*, *Level B5* in a B1 … 2nd floor stack). When the floor's own model level is in its band, other names there are not reported.

**v3.28: drawings that declare Inches but are drawn in metres (hotel), units per drawing**
- **The units check is stricter**:
  - The biggest outline must be at least 25 m² (it was 4 m²). A hotel plan declared in *Inches* with a 10 879-unit² zone (7 m² in inches) was accepted as inches, so the zones and their AutoCAD Z came out 39.37 times too small (684 → 17.374).
  - The drawing must also **land on the model in plan**: the units that put the outlines inside the model's plan box are used.
- **Place N drawings**: *Drawing units* is now **Each drawing's own units** by default. Every drawing keeps its own checked units (a set of drawings in Inches and Metres no longer gets one unit for all), and the label lists them. A single unit for all can still be chosen.
- Floor take-off guide (Arabic and English PDF) in the release folder.

**v3.27: each zone stacks on the zones under / over it in plan (plots with other floor heights)**
- *Floors between the zones* works **zone by zone**: a zone's band is set only by the zones that **overlap it in plan** (at least 5 %).
  - Each zone counts down (TOP) or up (BOTTOM) until it meets the next zone of its own column.
  - Plots / buildings with other floor heights (e.g. Level 01 Plot 2 at 665.2, Plot 4 at 668.3) no longer cut each other.
  - Zones of one floor overlapping each other are still one level.
- The bands check shows one row per floor, or one row per band when a floor's zones are at other heights (*First floor (Z-Part 02…)*).
- Levels that are not floors are left out of the checks and of the band ends: ceiling, coordination, stair, landing, top / bottom of, sill, lintel, beam…
- A roof level above an open top floor (or basements below an open lowest floor) is no longer reported as a conflict.
- Floor status: Δ is measured for each element to the level of its own zone, then the median, so plots at other heights do not show as FAILED.

**v3.26: model levels relative to their grid origin**
- Navisworks gives the levels of most Revit models **relative to their grid system's origin**.
  - Example (Branded Residences): AR grid origin Z 664.5 m, so *LEVEL 00 PLOT 2* is -3.1, while the elements are at ~661.
  - The origin Z is now added when that puts the levels inside the model's height range. Grids already in shared coordinates (origin 0) stay as they are.
  - Example: LEVEL 00 → 661.5, LEVEL 01 → 665.2, LEVEL 02 → 669.0.
- The v3.25 measurement (searching for elements that name a level) found nothing on these models and took ~15 s. It is replaced by this check, which takes no time (the models' root boxes).
- So the placing dialog's level Z, the bands check, the Level check and the FAILED / SUSPECT floor status all use the right level heights.

**v3.25: one coordinate system for the floors, closed bands, FAILED / SUSPECT floors (take-off review 2026-11-12)**
- **Model levels in the elements' coordinates**: Navisworks grid levels can be in the model's internal coordinates (GF -2.5) while the elements are in shared ones (~ 657 … 683).
  - The shift is measured on the elements that name each level (Level / Base Constraint, Navisworks search) and added to every level when the levels agree on it.
  - This applies everywhere: the placing dialog's level Z, the floor bands, the Level check and the Floors sheet. The log and the bands dialog give the shift.
- **Closed floor bands**:
  - A single floor imported alone is always one storey (to the next / previous model level, else the storey height of the model, else 4 m). It no longer takes everything above / below it.
  - The lowest / highest floor stays open (foundations / roof) only when it really is the base / top of the model's levels.
- **Band check against the model levels** (before the run): a band holding model levels of another floor (e.g. a *Second Floor* band at 676 … 684 holding *ROOF* and *PARAPET*) is flagged, with the floor's own model level (*Level 02 North 671.5*). A band with no model level is flagged too.
- **Floor status after the take-off** (sheet Checks, part 3, as formulas):
  - FFL, the elements' median bottom Z, Δ to the FFL, and the % of elements on another model level.
  - **FAILED** when Δ > 2 m or over 50 % are on another level; **SUSPECT** over 10 %.
  - Failed / suspect floors are written at the top of the Take-off and Checks sheets.
- **Elements by source model** (Checks, part 4): the elements and main categories per model file (AR / ST / MEP…). A model with no element is marked CHECK (hidden, outside the zones, or not found). The log also gives the elements found per model.
- The Bottom / Top Z of every element comes from the model index, also on take-offs over 300 000 elements.

**v3.24: floors from the top down, split by height, smart selection sets**
- **Top floor first, down to the base**: with *Floors between the zones* the floors run from the highest to the lowest, and each element is counted **once**.
  - What an upper floor (or an earlier zone of the same floor) already counted is not counted again; only the rest of it goes on to the floor below.
  - Elements that only touch a band (a wall top 2 cm into the floor above) are left out, so a floor's set no longer drops into the floor below.
- **Split by height like between zones**: with *Split*, a wall / column / shaft crossing a floor plane is shared by its real geometry (e.g. 70 % / 30 %), and the Counted % / Split check sheets show it. Elements with no readable geometry are now sampled in height too, not only in plan.
- **Smart selection sets** (floors between the zones):
  - `ZZ_Zones / 01 <top floor> / <zone>`: the folders are numbered from the top floor down, and each set holds only the elements counted in that zone and floor.
  - `<zone> - cut (shared)`: the elements shared with another zone / floor, to review.
  - `All zones - <floor>`: the whole floor.
  - Re-running updates the same sets; a renamed zone or a changed floor removes its old set.

**v3.23: floors between the zones - Z at the top or bottom of the floor, band check, Excel formulas**
- **Zone Z = TOP or BOTTOM of its floor** (Zone take-off dialog, under *Floors between the zones*):
  - *Bottom* (as before): a floor goes from its Z **up** to the next floor's Z.
  - *Top*: a floor takes everything from the floor below's Z **up to its own Z**, so the highest floor is no longer empty when its zones are placed at its top. The choice is remembered.
- **One band per floor**: the zones of one floor (Floor column) make one band even at different Z (e.g. 669.5 and 671.5). Before, every distinct Z opened its own band, so a floor could be split into thin bands of 1 - 2 m.
- **Check before the run** (*Floors between the zones: check the bands*): every floor with its zone Z, From / To Z and height. These are flagged:
  - a band not 2 … 10 m high;
  - zones of one floor at different Z;
  - floor names out of order (e.g. *Ground* at -2.5 below *Basement 02* at 657.5).
  - **Back** lets you fix the Z first; **Run** goes on.
- **Excel formulas for tracking and checks**:
  - The new **Checks** sheet (second tab) has, per unit, the totals of Take-off, By floor, Zone x Floor and Elements, the largest difference and OK / CHECK.
  - It also counts the elements over / under 100 %, without a floor and on another model level, and lists the floor bands with a Height formula and its status.
  - **By floor**: the Total column is `SUM` of the floors and the unit totals are `SUMIF`.
  - **Zone x Floor**: the row and column totals are `SUM`.
  - **Take-off** and the division sheets: *Counted %* is a formula, and the division totals are `SUMIF`.
  - Excel recalculates on open, so an edit in a sheet carries through to the checks.

**v3.22: Run on ticked zones starts much faster on big models**
- The elements of the model are found by Navisworks' own search (the top items with the Revit *Element* tab) instead of reading the properties of every node. On big federated models this step went from tens of minutes to seconds / a few minutes. Models without Revit elements are still walked as before.
- The model is read **once** and kept: running again or *Update sets + re-quantify* on the same model starts at once (except with *skip hidden*, which reads again because hidden elements change).
- **Stop works while the model is being read** (before, it waited for the end of the first zone).
- The status line says *Reading the model elements (once for all zones)…*, and the log gives the time taken.

**v3.21: AutoCAD elevation in the placing table**
- **Place N drawings** shows each drawing's **AutoCAD Z** (the polylines' elevation in the drawing, in the reported units). When its zones sit at different elevations, it shows the range (e.g. `4.5 … 5.25`).
- **Place at → AutoCAD Z (drawing elevation)** puts the zones at that elevation, and the **Z (edit)** column shows it. Each zone keeps its own elevation when they differ.
- **Edit the Z** in the table: typing a value switches the row to *Typed Z* and that height is used.
- A model level fills the Z with the level's elevation, and **Use AutoCAD Z for all** puts every row back to its drawing elevation.
- Changing the **Drawing units** updates the AutoCAD Z values.
- After placing, the Z of any zone can still be changed in the **Z (editable)** column of the Import Zones list.

**v3.20: drawings with wrong declared units, layer list fixes, reliable restore**
- **Drawing units are checked**: many DWG templates declare *Inches* while the plan is drawn in metres.
  - When the biggest outline is not a believable zone size (4 m² … 5 km²) in the declared units, the units that fit are used (metres first).
  - The layer list and the placing dialog then start with them, and the layer list says so in orange.
  - Before, a 5 129 m² zone in an "Inches" drawing counted as 3.3 m², so *Ignore outlines smaller than 10 m²* dropped every zone.
- With several drawings at once, every outline uses its own drawing's units.
- The layer list shows the **biggest outline (m²)** per layer. When nothing is left, the message says why (no layer ticked, or every outline is under the minimum, with the biggest size).
- Layers named *…North…* are no longer unticked as annotation (only *north arrow / north point* are).
- **Imported zones come back reliably** when the model is reopened. The model is checked every second, the same model opened from another folder / a copy finds its zones by file name, and the log names the saved file used.

**v3.19: faster take-off and selection sets**
- **The model is walked once per run**, not once per zone: *Run on ticked zones*, *Update sets*, the Sets tab take-off and *Divide / slice* list every element and its box once. Each zone then only tests that list.
- **Each element's properties are read once.** Its property list is taken once, and all lookups (category, family, type, material, level, quantities…) use it. Before, each lookup re-read every property category.
- **An element in several zones / floors / slices is read and classified once** and reused. The **geometry of cut elements** is also kept for the run (up to ~3 million vertices), so the next zone does not export it again.
- **No on-screen selection per set** during a run: selecting hundreds of thousands of items in Navisworks for each set was slow. Single drawn zones are still selected.
- The **sets list is rebuilt once** at the end of a run, not after every set.
- Floor resolution uses the boxes from the run (no second BoundingBox call per element).
- The log (`Log` button / log file) gives the run time: `run on 18 zones: … s`.

**v3.18: much lighter take-off Excel**
- The workbook is written more compactly:
  - **Shared strings**: a text repeated in many cells (category, zone, floor, family…) is stored once.
  - Numbers are written to 9 decimals instead of 17 digits.
  - Cell references are written only where needed, with better compression.
  - Empty text cells are left empty.
  - A 300 000-element test take-off went from **73 MB to 24 MB** (compact Elements sheet).
- **Export options** (asked on *Export Excel*, remembered):
  - **Elements sheet: full** (with the raw property values), **compact** (default, without them), **in a separate CSV file** (`<file>_Elements.csv`: no row limit, fast in Power Query / Power BI; the test workbook was 4 MB) or **none**.
  - **One sheet per CSI division**: on / off (they repeat the Take-off lines).
- Take-off lines no longer list the split % of every cut element in Notes (that alone could make a cell thousands of characters long). Instead: `split: 29 cut, 23.6% – 63.3% inside`, and a new **Inside % of cut elements** column. Each element's own % stays in the Elements sheet.
- The save message shows the file size.

**v3.17: Floor × Zone that matches the milestones, layer = level, coverage check**
- **Floors between the zones**: the **Zone** column is the plan zone (`z-south`), and the floor is in **Floor / Level** (`GF`), even when the zone was renamed `GF - z-south` on import. The **Zone x Floor** sheet is the milestone pivot: rows z-south / z-north / z-center, one column per floor.
- **Revit NWC level from the layer**: the model tree level step also reads `Item > Layer` (in a Revit NWC the layer is the level) and *Layer* nodes above the element. A layer is used only when it names a model level or a floor map name, so DWG layers are never taken for floors.
- New **Coverage check** sheet, to check that every element is counted exactly once:
  - It sums each element's parts over all zones / floors / parts.
  - **More than 100 %** = zones or floor bands overlap (double counting).
  - **Less than 100 %** = part of it is outside every zone / floor band.
  - It lists each such element, where it was counted, and the quantity difference.
- **Elements sheet** adds *Counted in total %* and *Centre Z*.

**v3.16: import several drawings at once (one per floor)**
- **Import DWG / DXF…** takes several files (Ctrl / Shift in the file window). They are read (DWG converted) one after the other, and a drawing that fails or has no outlines is listed and skipped.
- **One layer choice for all** the drawings.
- **One table to place them**: one row per drawing with its **Floor name** and **Place at**: its own drawing Z, a typed Z, or a model level (its elevation fills the Z column). One drawing-units choice for all.
- **Match levels by file name** (also done when the table opens): `Arch_L01.dwg` → Level 01, `GF.dwg` → GF, `Level 02 plan.dwg` → Level 02, `Zones-B1.dwg` → B1. Unmatched drawings stay on their own Z. Check each row before placing.
- With zones already imported: **Add** the drawings, or **Replace** the imported zones.
- The same zone names on two floors become `floor - name`.
- Then **Run on ticked zones › Floors between the zones** (preselected).

**v3.15: one drawing per floor, floors between the zones, level check**
- **Import Zones › Import DWG / DXF…** with zones already imported asks **Add** (another floor) or **Replace**. So you can import one drawing per floor, each with its own outlines.
- The place window has **Floor of these zones** (default: the file name; *On floor* fills in the level name). The import list has a **Floor (editable)** column (several selected rows at once), and Find searches it.
- **Place again** with several floors imported re-places only the floor of the selected row.
- **Run on ticked zones › Floors between the zones**:
  - The Z of the ticked zones are the floor levels. Each zone counts from its own Z **up to the next floor's Z**: that plane is the cut, whatever the model levels say.
  - The lowest floor can also take what is below it (foundations), and the highest everything above it (or one storey).
  - **Slabs** (≤ 1 m high, top within the slab tolerance of a floor Z) go to the floor at their top and are not cut by the floor plane.
  - With **Split**, walls / columns / risers crossing a floor plane are cut there by their real geometry.
  - The Floor column of the take-off is the floor name; the zones keep their own Zone value.
  - Preselected when two or more floors are imported. *Update sets + re-quantify* recomputes the floor bands (after a Z change).
- **Level check** (the model levels as a cross-check of the floor zones):
  - Every element also gets its own model floor (Revit level → model tree → height). **Level check** = *OK*, *Different floor* or *No model level*.
  - It is shown in the Elements sheet (*Model level (check)*, *Level check*) and the take-off (*Level check* column: "n on another model level").
  - A **Level check** sheet groups the differences by floor and model level, with categories and quantities.
  - The **Floors** sheet adds the nearest model level, its elevation and **Δ Z (floor − model)**, orange above 5 cm.
- Faces lying exactly on a floor plane (a wall's top on the next level) now stay with their own element's floor, also in *Divide / slice*. Before, a few % of a wall could go to the floor above.

**v3.14: floors / levels / zones you can trust in the Excel take-off**
- **One floor per element, the same in every sheet and in the window.** It is found in this order, and the take-off says which rule was used:
  1. **Zone / slice floor**: the run named it (*Zone per floor*, *Only these floors*, *Divide by floors*).
  2. **Revit level**: Level / Base Constraint / Reference Level / Schedule Level, also read from the parent node. Names are matched to the model levels loosely: `Level 02` = `LEVEL-2` = `level 2`. A name that is **not** a model level (e.g. `SL-02` from a structural model) is no longer used blindly: the next rule places the element, and the name is listed in the **Floors** sheet.
  3. **Model tree level**: the level / storey node above the element (Revit tree, IFC building storey).
  4. **Height**: the level band its centre (or bottom / top) is in. **Thin slabs go to the level at their top**: a 250 mm slab of Level 02 is no longer counted on Level 01 because its centre is just below Level 02. Foundations below the lowest level go to the lowest level.
  5. Nothing found: **(no level)**, highlighted in orange everywhere, so it can't be missed.
- **Separate location columns**: *Zone*, *Floor / Level*, *Part* (bay / height band / outside the slices) and *Selection Set* are their own columns in the Take-off, division, Split check and Elements sheets (no more `zone / level / part` packed in one cell). Filter them in Excel or pivot on them.
- **One take-off line per zone and floor** (on by default; untick *One line per floor* to get one line per zone with *Mixed (n floors)*).
- New sheets:
  - **Zone x Floor**: per unit, the quantity of every zone on every floor, plus the number of elements.
  - **Floors**: every floor with its elevation, where the elevation comes from (model level / estimated from the elements), elements and zones, how many were placed by each rule, quantities, and **checks**: elements without a floor, placed by height only, model levels with nothing on them, and level names that are not model levels.
- **By floor sheet**: floors in true bottom-to-top order (`Level 2` before `Level 10`, also when the model has no Grids & Levels: then the floors are ordered by the height of their elements), with a level-elevation row above the header.
- **Elements sheet**: Zone, Floor / Level, Floor found by, Floor detail (e.g. *level 'LEVEL-1' read as 'Level 01'*, *thin element, top at level Level 02*, *by centre Z 10.25*), Part, Selection Set, Revit level property, model tree level, Bottom Z and Top Z (reported coordinates).
- **Take-off window**: Zone and Floor filters (also for the By floor tab), Find (Ctrl+F), the *Floor / Level* and *Floor found by* columns, the floor count and the number of elements without a floor in the header, and a **Floors (how found)** tab.
- **Floor options…** (take-off window): *Level property first* or *Height first* (when the Level properties are wrong, or for IFC / DWG models), height by element *Centre / Bottom / Top*, the slab rule and its tolerance, use of the model tree, one line per floor. Remembered.
- **Floor map** (`%APPDATA%\PointSpotter\floor_map.csv`, from Floor options): rename / merge level names before they are matched (`SL-02*` → `Level 02`, `*Ground*` → `Ground Floor`) and set the floor order. Wildcards `*` `?`; the first matching row wins.

**v3.13: split factor % in the take-off**
- **Elements sheet**: **Inside %** (the share of the element counted in this zone / floor / part; 100 = whole), **Whole / Part**, and **Qty whole element** (before the split) next to *Qty Used*.
- **Take-off and division sheets**: **Elements cut**, **Qty of whole elements** and **Counted %** for every item, and in the unit totals.
- **By floor sheet**: **Qty of whole elements** and **Elements cut** after the total.
- **Summary**: **Elements cut** per CSI section.
- New **Split check** sheet: one row per zone / floor / part and unit, with elements, whole, cut, quantity counted, quantity of the whole elements, and Counted %.
- The take-off window shows **Cut** and **Counted %** columns (in orange when an item has cut elements).
- Where a split comes from:
  - **Zone, "Split elements crossing the boundary"**: the cut is at the zone outline.
  - **Zone per floor**: each element goes whole to its level, and only the zone outline cuts.
  - **Divide / slice**: the cut is at every part boundary (floors, bays, bands, zones).
- An element divided into several parts has one row per part, each with its own Inside %; together they add up to 100 %.

**v3.12: imported zones kept per model, resume / stop a run, big Excel exports**
- **Imported zones are saved automatically** after every change (import, edit, Z, ticks, names, and each zone of a run) under `%APPDATA%\PointSpotter\imports`, one file per model.
  - Opening the model again brings them back as they were: outlines, Z, ticks, names, run settings, and which zones already have their selection set.
  - **Saved imports…** opens the saved zones of any model.
  - **Clear** forgets them (after asking). The selection sets already made stay in the model.
- **Stop a run**: while *Run on ticked zones* / *Update sets* is working, its button reads **■ Stop**. Clicking it stops after the current zone, and the zones already done are kept and saved.
- **Resume**: *Run on ticked zones* finds zones whose selection set is already up to date (from a stopped run, or a closed Navisworks) and offers **Resume**.
  - Those zones take their elements from their set: no new scan of the model, and the set is not rebuilt.
  - Only the remaining zones are scanned.
  - *Update sets + re-quantify* does the same by itself for the zones not edited since.
- **Excel export of very big take-offs** (hundreds of thousands of elements) no longer runs out of memory.
  - Sheets are written straight into the file, row by row; 700 000 elements export in about 10 s.
  - Raw property text is cut to 250 characters, and an Elements sheet over Excel's 1 048 576-row limit keeps the first 1 048 575.

**v3.11: snap on zones, easier zone picking, line colour / width**
- **Edit on model** is highlighted (accent colour, *■ Editing (click to stop)*) while the Edit tool is on. A second click stops it.
- **Snap on zones** (Import Zones tab, on by default):
  - Picking points, drawing shapes and moving zone corners snap to the imported zones' **corners** (Endpoint), **midpoints**, **circle centres** and **lines** (Edge), at the zone height.
  - A model corner that is closer still wins. **Shift** = no snap.
  - Points snapped this way show *Snap = Zone Endpoint…* and *Element = Zone name*.
- **Zone picking**:
  - Bigger grip / line catch area.
  - **Clicking inside a zone** in Edit mode selects its row in the list.
  - **Selecting rows** in the list highlights those zones on the model.
- **Line colour / Width** (Import Zones tab) for the imported zone lines and names. **Line width** (Settings → colours row) for the drawn polylines / polygons / rectangles / circles. Both are remembered.
- Snap on zones works with the add-in's own snapping. With *Navisworks snap (measure tool)* on, the clicks go through Navisworks and don't see the zones; moving zone corners in Edit mode always snaps.

**v3.10: change Z after the sets, update sets + re-quantify**
- **Z (editable)** in the Import Zones list: type a new height (reported units) at any time, also after the selection sets are made.
  - With several rows selected, the new Z goes to all of them.
  - The zone's height band (when the last run used one) moves with it. Ctrl+Z undoes it.
- **Set** column: **✓** = the selection set / take-off is up to date, **edited** = the zone changed since (corners moved, Z, name, deleted / added corners).
- **Update sets + re-quantify**: the step after editing.
  - For the ticked zones, it rebuilds their selection sets **in place** (same name, no duplicates), using the settings of each zone's last run, so there is no dialog again.
  - It runs the take-off again. A renamed zone's old set is deleted.
  - Zones never run ask for the settings first.
- **Run on ticked zones** and every other set the add-in makes (zones, layers, floors, slices) now **update** a set with the same name instead of adding a copy.

**v3.9: clean, light zone import; ticks for selected rows; take-off by floor**
- **Import only the boundaries**: after reading a DWG / DXF, a **layer list** asks which layers are zone boundaries.
  - Tags, callouts, text, dimensions, grids, title blocks… start unticked.
  - **Find** with wildcards plus *Tick shown / Untick shown*.
  - **Ignore outlines smaller than** (1 m² by default: tag bubbles, symbols) and **Ignore circles**.
  - Outlines on layers that are **off or frozen** in the drawing, and invisible entities, are skipped: what AutoCAD doesn't show is no longer imported.
- **Lighter on the model**:
  - Only **ticked** zones are drawn.
  - Zones off screen or only a few pixels big are skipped.
  - Names are drawn only on zones big enough on screen (at most 250 at a time), and **Names on model** can turn them off.
  - The list fills in one go.
- **Import list**: **Find** (wildcards `AL-*`, `*Floor*`, `Zone?`, `!Tags` to exclude), **Tick all / Untick all** act on the zones found, **Tick selected / Untick selected** for the rows you selected (click, Shift+click, Ctrl+click, Ctrl+A), and **Space** toggles the selected rows.
- **Points list Find** takes the same wildcards.
- **Take-off by floor**: the take-off window has a **By floor** tab (one row per item, one column per floor, then a total, plus unit totals), and the Excel export has a **By floor** sheet.
  - An element's floor is the floor in its zone / slice name, else its Revit level, else the level its centre is in.

**v3.8: edit imported zones, divide / slice selection sets**
- **Import Zones > Edit on model**: the Edit tool works on the imported zones too (AutoCAD-grip style):
  - **Click a corner** to grab it, then click its new position (snapped; the zone keeps its height).
  - **Click a line** to move the whole zone. **Ctrl+click a line** adds a corner there.
  - **Circles**: the centre grip moves the circle, and the radius grip changes its size.
  - **Delete** removes the corner under the cursor (the zone keeps at least 3), or the whole zone when the cursor is on a line. **Esc** lets go.
  - **Delete selected** (or the Delete key in the list) deletes the zones selected in the list.
  - **Ctrl+Z / Ctrl+Y** undo and redo every edit and delete.
  - The list (points, area), the corner labels, *Corners → Excel*, *Place again* and the take-off all use the edited outlines.
- **All Model Selection Sets > Divide / slice…** divides the ticked sets into parts for a precise quantity survey:
  - **Divide by**: *Floors* (the model levels; the lowest also takes the foundations), *Imported zones* (the ticked ones), *Plan grid (bays)* every X × Y (bays A1, B1…), or *Height bands* every N (pours / lifts). Zones and bays can also be divided **by floor** (`zone / level`).
  - **Elements crossing a boundary**: *Cut them* splits each one by its real geometry, so each part gets its share (a wall across two floors is counted 60 % / 40 %, a slab across bays by area). *Whole elements* puts each element in the part holding its centre (fast).
  - Counted items (doors, fixtures…) are never cut: each goes to the part holding most of it.
  - Whatever lies outside every part is listed as *(outside the slices)*, so the totals still match the set.
  - The result is one CSI take-off with **Zone = `set / part`**, exportable to Excel.
  - Optionally it creates **one selection set per part** in folder `ZZ_Slices`.

**v3.7: imported zones named after their layer**
- **Import Zones > Name by**: *Layer* (default), *Layer + text*, or *Text inside*. The zone names **and the selection set names** follow it.
  - *Layer*: a zone is named after its layer in the DWG / DXF. Several outlines on one layer become `Layer 1`, `Layer 2`… numbered from the top-left to the bottom-right.
  - *Layer + text*: `Layer - text` when there is a text inside the outline.
  - *Text inside*: the text, or the layer name when there is none.
  - Changing it renames the list and the model labels at once, and the choice is remembered.
- Selection sets of imported zones are named exactly like the zone (no `Zone - ` prefix), in folder ZZ_Zones.
- **One set per layer**: one selection set per layer, named after the layer, holding the elements of all its ticked zones (the take-off still has one Zone value per zone).

**v3.6: ticks for long point lists**
- The first column (☑) of the list is a **tick box**: click it to tick / untick one row without losing the other ticks. Click its **header** to tick or untick all.
- **Tick all / Untick all / Invert / Tick shape** (ticks every point of the shapes already ticked). Ctrl+A also ticks all.
- **Find**: shows only the rows whose number, ID, shape, snap or element contain the text (several words = all must match), e.g. `PG2`, `Wall`. *Tick all* then ticks only the rows found.
- The **TICKED** tile shows how many rows are ticked. Ticked points are highlighted on the model (with *Preview selected only*, only they are shown).
- **Export Excel / CSV / DXF** ask whether to export only the ticked points when some are ticked. **Copy** copies only the ticked rows when 2 or more are ticked.

**v3.5: edit what you drew**
- **Draw: Edit (select / move)**, on the model, AutoCAD-grip style:
  - Hover a point to see a grip; **click** it, then click its new position (snapped; Shift = no snap).
  - **Click a line** to grab the whole shape; the next click is where that spot goes, and the shape moves with it.
  - **Ctrl+click a line** of a polyline / polygon adds a point there.
  - **Delete** removes the point or shape under the cursor. **Esc** lets go.
  - Rectangles stay rectangles (moving a corner also moves its neighbours), and moving a circle's centre moves the circle.
  - A live preview shows the shape as it will be.
- **The list**: type new **X / Y / Z** (reported coordinates) or a new **ID** straight in the cells. The **Delete** key removes the selected rows.
- **Right-click a row**: Move point on the model, Move whole shape, Select whole shape, Delete point(s), Delete whole shape, Close / open shape, Explode shape, Hide / show.
- **Undo / Redo** (buttons, Backspace / Ctrl+Z, Ctrl+Y) now cover every change (adding, moving, deleting, typing, clearing, loading), up to 100 steps.

**v3.4: one Points & Zones tab, DWG import**
- **Points & Zones** replaces the separate *Points* and *Draw Zones* tabs. **Draw:** *Point*, *Polyline*, *Polygon*, *Rectangle* (2 opposite corners → 4 numbered corners), *Circle* (centre + a point on it, drawn as a circle, a CIRCLE in the DXF), *Face edges (auto)*. Every shape's points are numbered and listed with their coordinates. **Type coordinates…** types the points of the current shape.
- Tick **Create selection set + CSI take-off on Done** (top of the tab): every finished shape (**Done / Enter**) opens the zone window, then gets its selection set and CSI take-off. A polyline becomes a corridor zone of the *Polyline zone width*. Untick it to draw points and shapes only.
- **Import Zones** reads **DWG** as well as DXF. A DWG is converted in the background with AutoCAD's core console (`accoreconsole.exe`, AutoCAD 2013 or newer on the same PC, the newest one is used) or the free ODA File Converter. Without either, save the drawing as DXF.
- **Corner numbers + coordinates**: shows every corner of the imported zones on the model as `Zone-P1, P2…` with X / Y / Z (circles: centre and radius). **Corners → Excel** writes them for the ticked zones.
- **Create selection set** and **CSI take-off** tick boxes, then **Run on ticked zones**: sets only, take-off only (no sets), or both.

**v3.3: Import Zones tab** (zones drawn in AutoCAD)
1. In AutoCAD, in the shared coordinates (the same system as the exported points), draw each zone as one of:
   - a **closed polyline** (arcs allowed),
   - a **circle**,
   - a closed loop of **lines**.

   Put a **TEXT / MTEXT inside** each zone as its name; without one, the zone is named after its layer. Save as DXF (ASCII, any version).
2. **Import DXF…** and choose the **drawing units** (read from `$INSUNITS` when the file has it). Then choose where the zones sit:
   - their own drawing elevation,
   - the **highest elevation in the drawing**,
   - a typed **elevation**,
   - or **on a floor** (model level).
3. The zones are drawn on the model in teal with their names. The list shows each zone's name (editable), layer, points, area and Z; untick the ones you don't want.
4. **Create zones + CSI take-off** uses the usual rules (centre / touching / split, floors, height) for all ticked zones. Each zone gets its selection set, and the take-off has one Zone value per zone. **Selection sets only** skips the take-off.

**v3.2: floors / levels** (zone window)
- *All levels*, *Only these floors*, or *Height range*. The floors list comes from the model's Grids & Levels, with each level's elevation.
- An element belongs to the floor named by its Revit *Level / Base Constraint / Reference Level*. Elements without one go by height (from their level up to the next level).
- **Separate take-off per floor**:
  - Each floor gets its own selection set `Zone - name / level`.
  - The Zone column reads `zone / level`.
  - In DXF *per selection set*, each floor gets its own layer.
- The Elements sheet has a **Level** column.

**v3.1 additions**
- **Draw** (Points tab): *Point*, *Polyline* (PL1…), *Polygon* (PG1…), or *Face edges (auto)*.
  - Face edges: hover a flat face (slab top, wall face, room floor…) to see its outline detected in cyan. Click to add the outline as a numbered polygon.
  - The points of a shape are numbered and listed with a **Shape** column (Excel / CSV / Copy). They are drawn as polylines on the model and in the DXF (layer `PCS_SHAPES`).
  - **Enter** / *Finish shape* ends a polyline or closes a polygon.
- **Visibility**:
  - *Absolute*: markers are always on top.
  - *Relative*: markers behind walls or any other element are hidden. This is checked when the camera stops moving.
- **Command bar**: while a command runs, a bar shows what it does, with **End (Esc)** (keep what was drawn) and **Cancel** (drop the unfinished shape or zone).
  - Starting another command ends the running one.
  - Leaving a tab ends that tab's command.
- **Draw Zones**: the new *Face edges (auto)* shape makes a zone from a detected face outline.
  - In the zone window, **Split elements crossing the boundary** counts only the part of each element inside the zone, measured on its real geometry. Volume, area and length get that share.
  - A counted item goes to the zone holding most of it.
  - The Notes column shows each split %.
- **All Model Selection Sets**: a **Search** box filters by set or folder name (all words must match). Ticks are kept while you search.
- The take-off Excel now has **one sheet per CSI division**, with unit totals.

The panel has three tabs:
- **Points & Zones**: numbered points and shapes with their coordinates (Excel / CSV / DXF); with *Create selection set* ticked each finished shape is a zone (selection set + CSI take-off).
- **Import Zones**: zones drawn in AutoCAD (DWG / DXF).
- **All Model Selection Sets**: quantities or DXF for any existing sets.

## Zone take-off (CSI itemized quantities)

*(v3.4: the shapes are now drawn in the Points & Zones tab with 'Create selection set' ticked; the steps from Done on are unchanged.)*
1. **Shape**:
   - **Polygon**: click the corners, at least 3.
   - **Rectangle**: 2 opposite corners. A 3rd click moves the 2nd corner.
   - **Circle**: the centre, then a point on the circle.
   - **Line**: a polyline plus a **Width**. The elements within Width / 2 of the line belong to the zone, like a corridor or a pipe run.
2. **Draw (pick points)**: click on the model with any snap mode, or use **Type coordinates…** to type or paste the points as `X, Y[, Z]` lines in the selected units and calibrated system. For a circle, the 2nd line can be `R=12.5`.
   - The orange outline previews the shape at the cursor.
   - The points show on the model as **C1, C2…** (circle: **Centre R=…**), with the X / Y / Z ticked in the Label row, like the numbered points. They are also listed with their coordinates in the panel.
   - **Undo point** or `Backspace` removes the last one.
2. **Done**: name the zone, then choose:
   - *Element centre inside* (no double counting between zones) or *any part touches the zone*.
   - Optional height range (one floor only).
   - Skip hidden elements.
3. The add-in creates the selection set **"Zone - <name>"** in folder `ZZ_Zones` and selects the elements.
4. It then builds the **itemized take-off**:
   - Each element is read for Category / Family / Type / Material / Assembly Code / Keynote.
   - It is classified to a **CSI MasterFormat** section by the **resource catalog**. A MasterFormat number in the element's Keynote or Assembly Code overrides the catalog.
   - It is measured by the catalog's basis: Volume m³ / Area m² / Length m / Count EA. If the property is missing, the best available basis is used and noted.
5. The results window lists the items by CSI division. **Export Excel** writes:
   - **Take-off**: No, CSI Code, CSI Section, Item Description, Unit, Quantity, Zone, Count, Category, Family, Type, Material, Assembly Code, Notes, Ref. (Element IDs).
   - **Summary**: per CSI section and unit.
   - **Elements**: every element, with the raw property values so the unit conversion can be checked.

**Export to AutoCAD (DXF)**: **Export DXF (shared coords)** in the take-off window, or **Selection → DXF** in the panel for any selection set (click the set in Navisworks' Sets window first). It writes the real element geometry at the reported coordinates, which are the same as the exported points: the selected units plus the calibration. These are the project's shared coordinates when the Revit model was exported to Navisworks with *Shared* coordinates, or once you calibrate.
- **3D solids**: one closed (welded) polyface mesh per element piece, plus `<name>_to_solids.scr`. In AutoCAD, open the DXF, type `SCRIPT` and pick that file: it runs MESHSMOOTH (no smoothing) and then CONVTOSOLID (faceted), so every closed mesh becomes a 3D solid. Pieces that are not closed in the model stay as meshes.
- **3D faces**: light triangles, with optional edge lines.
- **2D plan**: each element's edges are flattened to Z = 0, de-duplicated and joined into POLYLINEs, closed where the outline closes, with straight runs simplified. The optional `<name>_to_regions.scr` turns the closed polylines into REGIONs.
- Layers per CSI section or per Revit category, plus the zone boundary on `PCS_ZONE`.

## Selection sets tab
The **Selection sets** tab next to **Points** lists every selection set and search set of the model, with its folders, as tick boxes. Ticking a folder ticks all its sets, and the list refreshes by itself when sets change.
- **Select in model**: selects the ticked sets. Double-clicking a set selects that set alone.
- **Quantities (CSI take-off)**: one itemized CSI take-off for all ticked sets, where each set name becomes the *Zone* value of its rows. Export Excel and Export DXF are in the result window.
- **Export DXF**: the ticked sets' geometry in one DXF, with layers *per selection set* (default), per CSI section or per category. It offers the same 3D solids / 3D faces / 2D polylines options.

**Resource catalog**: `%APPDATA%\PointSpotter\csi_catalog.csv`, opened by the **CSI catalog…** button. Each row reads *Category contains · material/family/type contains · CSI code · CSI section · quantity basis*, and the first matching row wins. Edit it to match your company's item list; the take-off re-reads it every time. Delete the file to get the default catalog back.

Quantities are the model's **Volume / Area / Length properties** (Revit exports them). Numeric values are in the model's internal units (feet for Revit) and are converted. Check a few elements against Navisworks' Properties panel; the Elements sheet shows the raw values next to the converted ones.

## Install (on any PC with Navisworks Manage or Simulate)
1. **Extract** the zip first (don't run it from inside the zip).
2. Close Navisworks and double-click `build_and_install.bat`, then click **Yes** on the admin prompt.
3. Open Navisworks and go to the **Tool add-ins** tab → **Point Coordinate Spotter**.

The installer **finds every Navisworks on the PC by itself**: any year, Manage or Simulate, on any drive or in a custom folder. It searches Program Files on every drive and the Windows installed-programs list. It builds and installs the add-in into each copy it finds. If it finds nothing, it asks you to pick the Navisworks folder. You can also give it directly: `build_and_install.bat "E:\Apps\Navisworks Manage 2024"`.

Nothing has to be installed first: it uses the C# compiler that comes with Windows (.NET Framework 4.8). Everything is written to `install_log.txt`; if anything fails, send that file. `uninstall.bat` removes the add-in from every Navisworks on the PC.

## Use
| Action | How |
|---|---|
| Start / stop picking | **START PICKING** button / `Esc` |
| Add point | Left click: the live glyph shows what you'll get |
| Snap mode | **Navisworks snap (same as Measure)** (default): START PICKING turns on Navisworks' own single-point Measure tool, so the snapping is exactly the built-in one (set it in *Options > Interface > Snapping*). Every point it measures is numbered, drawn and added to the list. **Point Coordinate Spotter snap**: the add-in's own object snap below |
| Object snap | Tick boxes **End · Mid · Int · Cen · Nearest** (like AutoCAD OSNAP). Works on 3D elements *and* drawing linework (DWG/DGN lines) |
| Snap glyphs | Green square = Endpoint · Orange X = Intersection · Magenta circle = Center (hover the circle outline) · Cyan triangle = Midpoint · Yellow hourglass = Nearest · White circle + cross = Surface (no snap). A tag next to the glyph names the snap, and the edge(s) or circle are highlighted |
| Pick without snap | Hold `Shift` |
| Undo last | `Backspace` or **Undo** |
| Clear | **Clear list** (red). You choose: *remove from the drawing only* (the list stays; **Show all** brings the markers back) or *delete from the list and the drawing* (numbering restarts at 1). You can also delete the saved viewpoints |
| Labels on the model | **Label:** Name, and **Coordinates:** X / Y / Z, ticked separately (e.g. X+Y only, or Z only for levels). The selected row always shows everything |
| Import points | **Import…** reads numbered coordinates from .xlsx / .csv / .txt (headers like No, ID/Name, X/Easting, Y/Northing, Z/Elevation; or just No, X, Y, Z). The coordinates are read in the selected Units, with the calibration applied. Imported points show in blue; you choose to replace the list or add to it |
| Units | **Units** list (default Meters). Navisworks may store the model in other units, e.g. Revit = feet |
| Match your project coordinates | Settings → *Coordinate system* → select a known point → **Calibrate from selected point…** and type its true X/Y/Z. Every point is shifted to match |
| Pan / zoom while picking | Middle mouse / wheel |
| Marker colours | **Colours:** row. **Point** (dot), **Label** (box, coordinate card and leader line) and **Text**: click one to pick any colour. **Size** = text size, **Opacity %** = label box transparency. **Presets ▾** has ready-made high-contrast sets (red/white, yellow/black, black/yellow, white/black…) for when points blend into the drawing. Imported points keep their blue; the selected row stays orange |
| Auto-arrange labels | On by default (tick box in the Colours row). When points are close together, each label moves to the first free spot around its point (8 directions, growing distance), so no label covers another label or another point. A leader line always links the label to its point. Untick it to keep every label up-right of its point |
| Show / hide points | **Show** tick column in the list, **Show selected / Hide selected / Show all** buttons, and **Preview selected only** (only the rows selected in the list appear on the model; Ctrl/Shift to select several) |
| Go back to a point | Double-click its row (opens its saved viewpoint) |
| Export | **Export Excel** (.xlsx) / **Export CSV** / **Copy** (paste into Excel) |
| Export DXF | **Export DXF** draws every point at its exact coordinates (selected units + calibration) in an AutoCAD R12 DXF that any CAD program opens. Layers: **PCS_POINTS** (POINT shown as a + or × cross, red), **PCS_NAMES** (the number, Bottom Left justified with its insertion point on the point, white), **PCS_COORDS** (E / N / Z beside it, yellow). Options: text height, names, coordinates, point style + or ×, *Flatten to Z = 0* for 2D plans, *only points shown on the model* |

Points are saved automatically per model in `%APPDATA%\PointSpotter\sessions`. You can also save or load a list as `.json`.

## Why the snap is accurate
- The **X/Y/Z of the click** come from Navisworks' own ray hit, not from the camera.
- **Snapping** reads the actual triangles of the element you clicked (COM API) and keeps only real edges: open edges, and edges where faces meet at more than the *Edge angle* setting (default 20°). Triangulation diagonals on flat faces are thrown away.
- Collinear pieces are merged, so a wall edge split into several triangles still gives its **true end points and true midpoint**.
- The snap radius is in **screen pixels**, so it feels the same at any zoom level.
- Every point records its snap type. The **SNAPPED** tile and the Excel `Snap` column show which points are only surface hits.

## Settings
- **Radius px**: how close the cursor must be to snap (default 12).
- **Edge angle °**: raise it if curved pipes or ducts show too many edges; lower it to catch shallow folds.
- **Prefix / Decimals / Label size**: point IDs, displayed precision and marker size. Excel keeps full precision; Decimals only sets the display format.
- **Save viewpoint per point**: creates `001-PS View`, `002-PS View`… inside the `ZZ_Point Coordinate Spotter` folder.

## Notes
- Coordinates are in the model's units (shown in the UNITS tile and in the Excel headers), in the same coordinate system as the Navisworks status bar.
