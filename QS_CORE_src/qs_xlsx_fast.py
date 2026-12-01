"""QS CORE - fast rows for the big Data Extraction sheet (v9.0).

openpyxl spends ~11 µs per cell (4.6 million cells = ~50 s for a 120,000-object drawing). This module writes
the rows of ONE sheet straight into the saved .xlsx as SpreadsheetML text, streamed (never the whole sheet in
memory):

1. write_workbook lets openpyxl write the sheet with its header row only - the table, its range, the column
   widths, the frozen panes and the cell styles (number formats) are all created by openpyxl as before;
2. fill_rows() copies the .xlsx, and inside that sheet puts the data rows right after the header row.

The cells are the ones openpyxl writes: numbers as  <c r s t="n"><v>%.16g</v></c>  with the column's number
format style, text as inline strings, booleans as t="b", empty cells left out. Characters that XML cannot
hold (control characters) are dropped - openpyxl raised an error on them and the whole export failed.
"""
from __future__ import annotations

import math
import os
import re
import zipfile


def escape(v):
    """XML text escaping (same output as xml.sax.saxutils.escape - kept local so the existing QS_CORE.exe
    can run this file from app\\ without a rebuild)."""
    return v.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")

_ILLEGAL = re.compile(r"[\x00-\x08\x0b\x0c\x0e-\x1f]")
NS_MAIN = "http://schemas.openxmlformats.org/spreadsheetml/2006/main"
NS_REL = "http://schemas.openxmlformats.org/officeDocument/2006/relationships"


def col_letter(n):
    """1 -> A, 27 -> AA."""
    s = ""
    while n:
        n, r = divmod(n - 1, 26)
        s = chr(65 + r) + s
    return s


def _sheet_member(z, title):
    """Path inside the zip of the worksheet called `title`."""
    import xml.etree.ElementTree as ET
    wb = ET.fromstring(z.read("xl/workbook.xml"))
    rid = None
    for sh in wb.iter("{%s}sheet" % NS_MAIN):
        if sh.get("name") == title:
            rid = sh.get("{%s}id" % NS_REL)
            break
    if rid is None:
        raise KeyError("sheet not found: %s" % title)
    rels = ET.fromstring(z.read("xl/_rels/workbook.xml.rels"))
    for r in rels:
        if r.get("Id") == rid:
            tgt = r.get("Target")
            return tgt.lstrip("/") if tgt.startswith("/") else "xl/" + tgt
    raise KeyError("sheet target not found: %s" % title)


def _cell_xml(ref, v, sid):
    t = type(v)
    if t is float or t is int:
        if t is float and (math.isnan(v) or math.isinf(v)):
            return ""
        return '<c r="%s"%s t="n"><v>%.16g</v></c>' % (ref, sid, v)
    if v is None:
        return ""
    if t is bool:
        return '<c r="%s" t="b"><v>%d</v></c>' % (ref, 1 if v else 0)
    if isinstance(v, (int, float)):                   # numpy / other numeric types
        return _cell_xml(ref, float(v), sid)
    if t is not str:
        v = str(v)
    if v == "":
        return ""
    v = _ILLEGAL.sub("", v)
    sp = ' xml:space="preserve"' if v != v.strip() else ""
    return '<c r="%s" t="inlineStr"><is><t%s>%s</t></is></c>' % (ref, sp, escape(v))


def rows_xml(rows, first_row, sids, chunk=2000):
    """Yield the SpreadsheetML of the rows in chunks of text. sids[j] = style id of column j for numbers
    (None = no style). Strings never get the number style - as in write_workbook."""
    letters = [col_letter(j + 1) for j in range(len(sids))]
    num_attr = [(' s="%d"' % s) if s is not None else "" for s in sids]
    buf = []
    r = first_row
    for row in rows:
        rs = str(r)
        cells = []
        for j, v in enumerate(row):
            if v is None:
                continue
            if j < len(letters):
                ref, sa = letters[j] + rs, num_attr[j]
            else:
                ref, sa = col_letter(j + 1) + rs, ""
            t = type(v)
            if t is float:
                if v != v or v in (math.inf, -math.inf):
                    continue
                cells.append('<c r="%s"%s t="n"><v>%.16g</v></c>' % (ref, sa, v))
            elif t is str and v and v.isprintable() and v == v.strip():
                cells.append('<c r="%s" t="inlineStr"><is><t>%s</t></is></c>' % (ref, escape(v)))
            else:
                x = _cell_xml(ref, v, sa)
                if x:
                    cells.append(x)
        buf.append('<row r="%s">%s</row>' % (rs, "".join(cells)))
        r += 1
        if len(buf) >= chunk:
            yield "".join(buf)
            buf = []
    if buf:
        yield "".join(buf)


def fill_rows(xlsx_path, title, header_row, rows, sids, n_cols, n_rows):
    """Insert `rows` (n_rows of them) after `header_row` of sheet `title` in the saved workbook.
    The sheet must end with that header row (nothing written below it by openpyxl)."""
    tmp = xlsx_path + ".tmp"
    n_written = [0]

    def counted(it):
        for x in it:
            n_written[0] += 1
            yield x

    try:
        with zipfile.ZipFile(xlsx_path) as zin:
            member = _sheet_member(zin, title)
            xml = zin.read(member).decode("utf-8")
            marker = '<row r="%d"' % header_row
            i = xml.find(marker)
            if i < 0:
                raise ValueError("header row %d not found in %s" % (header_row, title))
            j = xml.find("</row>", i)
            if j < 0:
                raise ValueError("header row not closed")
            j += len("</row>")
            tail = xml[j:]
            if not tail.startswith("</sheetData>"):
                raise ValueError("rows follow the header row in %s - fast fill not possible" % title)
            last = header_row + n_rows
            head = re.sub(r'<dimension ref="[^"]*"\s*/>',
                          '<dimension ref="A1:%s%d"/>' % (col_letter(max(1, n_cols)), last), xml[:j], count=1)
            with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as zout:
                for item in zin.infolist():
                    if item.filename != member:
                        zout.writestr(item, zin.read(item.filename))
                info = zipfile.ZipInfo(member, date_time=zin.getinfo(member).date_time)
                info.compress_type = zipfile.ZIP_DEFLATED
                with zout.open(info, "w", force_zip64=True) as f:
                    f.write(head.encode("utf-8"))
                    for part in rows_xml(counted(rows), header_row + 1, sids):
                        f.write(part.encode("utf-8"))
                    f.write(tail.encode("utf-8"))
        if n_written[0] != n_rows:
            raise ValueError("%d rows written, %d expected" % (n_written[0], n_rows))
        os.replace(tmp, xlsx_path)
    finally:
        if os.path.exists(tmp):
            os.remove(tmp)
    return n_written[0]
