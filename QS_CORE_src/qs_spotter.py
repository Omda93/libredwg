"""QS CORE - read a Spotter Takeoff Studio take-off workbook back (v8.7).

Spotter Takeoff Studio (the Navisworks add-in shipped in navisworks_addins/PointSpotter) exports a CSI
take-off to Excel: sheets *Take-off*, *Checks*, *By floor*, *Zone x Floor*, *Floors*, *Elements* …
This module reads the parts QS CORE shows on its Navisworks page - the take-off lines, the checks and the
zone x floor pivot - without loading the (possibly 700,000-row) Elements sheet.

Pure Python + openpyxl (read-only, cached values), no Tk.
"""
from __future__ import annotations

import os
import re

STATUS_WORDS = {"OK", "CHECK", "FAILED", "SUSPECT", "INFO"}


def _txt(v):
    return "" if v is None else str(v).strip()


def _num(v):
    if isinstance(v, bool):
        return None
    if isinstance(v, (int, float)):
        return float(v)
    try:
        return float(str(v).replace(",", "").strip())
    except (TypeError, ValueError):
        return None


def _rows(ws, limit=None):
    for k, r in enumerate(ws.iter_rows(values_only=True)):
        if limit is not None and k >= limit:
            return
        yield list(r)


def _find_header(rows, must, scan=12):
    """Index of the first row that holds every word of ``must`` (case-insensitive)."""
    for i, r in enumerate(rows[:scan]):
        cells = {_txt(c).lower() for c in r}
        if all(m.lower() in cells for m in must):
            return i
    return -1


def read_takeoff_sheet(rows):
    """Rows of the 'Take-off' sheet -> (meta, items).

    Layout written by the add-in: title, subtitle (model, date…), a warning line (or empty), the header row,
    then per CSI division one group row (text in column A only) followed by its item rows."""
    h = _find_header(rows, ["Item Description", "Quantity", "Unit"])
    if h < 0:
        raise ValueError("no 'Take-off' header row (Item Description · Unit · Quantity) - is this a Spotter "
                         "Takeoff Studio take-off workbook?")
    head = [_txt(c) for c in rows[h]]
    col = {name: i for i, name in enumerate(head) if name}
    meta = dict(title=_txt(rows[0][0]) if rows and rows[0] else "",
                subtitle=_txt(rows[1][0]) if len(rows) > 1 and rows[1] else "",
                warning=" ".join(_txt(c) for c in rows[h - 1] if _txt(c)) if h >= 3 else "",
                headers=head)
    m = re.search(r"Model:\s*(.*?)\s{2,}", meta["subtitle"] + "    ")
    meta["model"] = m.group(1).strip() if m else ""
    m = re.search(r"Date:\s*([0-9]{4}-[0-9]{2}-[0-9]{2}(?: [0-9:]{4,5})?)", meta["subtitle"])
    meta["date"] = m.group(1) if m else ""
    m = re.search(r"Take-off\s*-\s*(.+)$", meta["title"])
    meta["scope"] = m.group(1).strip() if m else ""

    def g(r, name):
        i = col.get(name)
        return r[i] if i is not None and i < len(r) else None
    floor_head = next((n for n in head if n.lower().startswith("floor")), None)
    items, division = [], ""
    for r in rows[h + 1:]:
        if not any(_txt(c) for c in r):
            continue
        unit, qty = _txt(g(r, "Unit")), _num(g(r, "Quantity"))
        filled = [i for i, c in enumerate(r) if _txt(c)]
        if filled == [0] or (not unit and qty is None):
            division = _txt(r[0])                 # CSI division group row
            continue
        items.append(dict(
            no=g(r, "No."), division=division, zone=_txt(g(r, "Zone")) or "-",
            floor=_txt(g(r, floor_head)) if floor_head else "-",
            csi_code=_txt(g(r, "CSI Code")), csi_section=_txt(g(r, "CSI Section")),
            description=_txt(g(r, "Item Description")), unit=unit, qty=qty or 0.0,
            count=_num(g(r, "Count")), cut=_num(g(r, "Elements cut")),
            full_qty=_num(g(r, "Qty of whole elements")), counted_pct=_num(g(r, "Counted %")),
            floor_found_by=_txt(g(r, "Floor found by")), level_check=_txt(g(r, "Level check")),
            category=_txt(g(r, "Category")), family=_txt(g(r, "Family")), type=_txt(g(r, "Type")),
            material=_txt(g(r, "Material")), notes=_txt(g(r, "Notes"))))
    return meta, items


def read_checks_sheet(rows):
    """Rows of the 'Checks' sheet -> [dict(part, check, value, status, meaning)] (rows with a status word)."""
    out, part, head = [], "", None
    for r in rows:
        cells = [_txt(c) for c in r]
        if not any(cells):
            continue
        if re.match(r"^\d+\.\s", cells[0]) and sum(1 for c in cells if c) == 1:
            part, head = cells[0], None
            continue
        if "Status" in cells:
            head = cells
            continue
        if head is None:
            continue
        si = head.index("Status")
        st = cells[si].upper() if si < len(cells) else ""
        if st not in STATUS_WORDS:
            continue
        mi = head.index("What it means") if "What it means" in head else len(cells) - 1
        val = r[1] if len(r) > 1 else None
        if "Largest difference" in head:                 # part 1: totals per unit
            val = r[head.index("Largest difference")]
        out.append(dict(part=part, check=cells[0], value=val, status=st,
                        meaning=cells[mi] if mi < len(cells) else ""))
    return out


def read_zone_floor_sheet(rows):
    """'Zone x Floor' -> {unit: dict(floors=[...], rows=[(zone, [q per floor], total)])}."""
    out, unit, floors = {}, None, None
    for r in rows:
        cells = [_txt(c) for c in r]
        if not any(cells):
            continue
        if cells[0].startswith("Unit:") or cells[0] == "Number of elements":
            unit = cells[0][5:].strip() if cells[0].startswith("Unit:") else "Elements (count)"
            floors = None
            continue
        if unit and cells[0] == "Zone":
            floors = [c for c in cells[1:] if c and c != "Total"]
            out[unit] = dict(floors=floors, rows=[])
            continue
        if unit and floors is not None:
            if cells[0] == "Total":
                floors = None
                continue
            vals = [_num(r[1 + k]) if 1 + k < len(r) else None for k in range(len(floors))]
            tot = _num(r[1 + len(floors)]) if 1 + len(floors) < len(r) else None
            if tot is None:
                tot = sum(v for v in vals if v)
            out[unit]["rows"].append((cells[0], vals, tot))
    return out


def read_takeoff(path):
    """Read a Spotter take-off workbook -> dict(path, meta, items, checks, zone_floor, sheets)."""
    from openpyxl import load_workbook
    wb = load_workbook(path, read_only=True, data_only=True)
    try:
        names = list(wb.sheetnames)
        if "Take-off" not in names:
            raise ValueError("the workbook has no 'Take-off' sheet - export the take-off from Spotter Takeoff "
                             "Studio (take-off window › Export Excel)")
        meta, items = read_takeoff_sheet(list(_rows(wb["Take-off"])))
        checks = read_checks_sheet(list(_rows(wb["Checks"], 400))) if "Checks" in names else []
        zf = read_zone_floor_sheet(list(_rows(wb["Zone x Floor"], 5000))) if "Zone x Floor" in names else {}
    finally:
        wb.close()
    return dict(path=path, name=os.path.basename(path), meta=meta, items=items, checks=checks, zone_floor=zf,
                sheets=names)


def summarize(items):
    """Totals per unit, and the lists of zones / floors / units / divisions (sorted)."""
    by_unit = {}
    for it in items:
        by_unit[it["unit"]] = by_unit.get(it["unit"], 0.0) + (it["qty"] or 0.0)
    return dict(by_unit=by_unit,
                zones=sorted({it["zone"] for it in items}),
                floors=sorted({it["floor"] for it in items}),
                units=sorted(by_unit),
                divisions=sorted({it["division"] for it in items}),
                cut=sum(int(it["cut"] or 0) for it in items),
                partial=sum(1 for it in items if it["counted_pct"] is not None and it["counted_pct"] < 99.95))


def flagged(it):
    """Take-off line that needs a look: no / mixed floor, a level-check difference, or counted only in part."""
    fl = it.get("floor") or ""
    return (fl.startswith("(no") or fl.startswith("Mixed") or
            (it.get("level_check") not in ("", "OK", None)) or
            (it.get("counted_pct") is not None and it["counted_pct"] < 99.95))


def group_qty(items, key, unit):
    """Quantity of one unit grouped by an item field -> [(label, qty)] largest first."""
    agg = {}
    for it in items:
        if it["unit"] == unit:
            agg[it[key] or "-"] = agg.get(it[key] or "-", 0.0) + (it["qty"] or 0.0)
    return sorted(agg.items(), key=lambda kv: -kv[1])
