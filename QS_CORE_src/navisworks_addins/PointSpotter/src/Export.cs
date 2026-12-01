using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace PointSpotter
{
    /// <summary>
    /// Writes the point list as .xlsx (hand-built OpenXML, no external libraries so nothing
    /// extra has to be deployed into Navisworks) or as .csv.
    /// </summary>
    public static class Export
    {
        static readonly string[] Headers = { "No.", "Point ID", "X (Easting)", "Y (Northing)", "Z (Elevation)", "Snap", "Element", "Viewpoint", "Picked at", "Shape" };
        static readonly double[] Widths = { 7, 12, 18, 18, 16, 11, 34, 18, 20, 12 };

        public static void ToCsv(string file, IList<SpotPoint> points, int decimals)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            string f = "F" + decimals;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine(string.Join(",", Headers));
            foreach (SpotPoint p in points)
            {
                V3 o = SpotterState.Out(p);
                sb.AppendLine(string.Join(",", new[] {
                    p.Number.ToString(ci), Csv(SpotterState.Label(p)),
                    o.X.ToString(f, ci), o.Y.ToString(f, ci), o.Z.ToString(f, ci),
                    p.Snap, Csv(p.Element), Csv(p.Viewpoint), p.Created, ShapeName(p) }));
            }
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
        }

        static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.IndexOfAny(new[] { ',', '"', '\n' }) < 0) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        public static void ToXlsx(string file, IList<SpotPoint> points, int decimals, string units)
        {
            if (File.Exists(file)) File.Delete(file);
            using (ZipArchive zip = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                Put(zip, "[Content_Types].xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                    "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                    "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                    "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                    "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                    "</Types>");
                Put(zip, "_rels/.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                    "</Relationships>");
                string lastRow = (points.Count + 1).ToString(CultureInfo.InvariantCulture);
                Put(zip, "xl/workbook.xml",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
                    "<sheets><sheet name=\"Points\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
                    "<definedNames><definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"0\" hidden=\"1\">Points!$A$1:$J$" + lastRow + "</definedName></definedNames>" +
                    "</workbook>");
                Put(zip, "xl/_rels/workbook.xml.rels",
                    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                    "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                    "</Relationships>");
                Put(zip, "xl/styles.xml", Styles(decimals));
                Put(zip, "xl/worksheets/sheet1.xml", Sheet(points, units, lastRow));
            }
        }

        static string Styles(int decimals)
        {
            string fmt = decimals > 0 ? "0." + new string('0', decimals) : "0";
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"" + fmt + "\"/></numFmts>" +
                "<fonts count=\"2\">" +
                "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
                "</fonts>" +
                "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F3B5F\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
                "<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border>" +
                "<border><left style=\"thin\"><color rgb=\"FFBFC7D3\"/></left><right style=\"thin\"><color rgb=\"FFBFC7D3\"/></right>" +
                "<top style=\"thin\"><color rgb=\"FFBFC7D3\"/></top><bottom style=\"thin\"><color rgb=\"FFBFC7D3\"/></bottom><diagonal/></border></borders>" +
                "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                "<cellXfs count=\"5\">" +
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\"/></xf>" +
                "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\"/>" +
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\"/>" +
                "<xf numFmtId=\"1\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\"/></xf>" +
                "</cellXfs>" +
                "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
                "</styleSheet>";
        }

        static string Sheet(IList<SpotPoint> points, string units, string lastRow)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            sb.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sb.Append("<dimension ref=\"A1:J" + lastRow + "\"/>");
            sb.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
            sb.Append("<cols>");
            for (int i = 0; i < Widths.Length; i++)
                sb.AppendFormat(ci, "<col min=\"{0}\" max=\"{0}\" width=\"{1}\" customWidth=\"1\"/>", i + 1, Widths[i]);
            sb.Append("</cols><sheetData>");

            sb.Append("<row r=\"1\">");
            for (int i = 0; i < Headers.Length; i++)
            {
                string h = Headers[i];
                if (i >= 2 && i <= 4 && !string.IsNullOrEmpty(units)) h += " [" + units + "]";
                Str(sb, Col(i) + "1", h, 1);
            }
            sb.Append("</row>");

            for (int r = 0; r < points.Count; r++)
            {
                SpotPoint p = points[r];
                string row = (r + 2).ToString(ci);
                sb.Append("<row r=\"" + row + "\">");
                Num(sb, "A" + row, p.Number, 4);
                Str(sb, "B" + row, SpotterState.Label(p), 3);
                V3 o = SpotterState.Out(p);
                Num(sb, "C" + row, o.X, 2);
                Num(sb, "D" + row, o.Y, 2);
                Num(sb, "E" + row, o.Z, 2);
                Str(sb, "F" + row, p.Snap, 3);
                Str(sb, "G" + row, p.Element, 3);
                Str(sb, "H" + row, p.Viewpoint, 3);
                Str(sb, "I" + row, p.Created, 3);
                Str(sb, "J" + row, ShapeName(p), 3);
                sb.Append("</row>");
            }
            sb.Append("</sheetData>");
            sb.Append("<autoFilter ref=\"A1:J" + lastRow + "\"/>");
            sb.Append("</worksheet>");
            return sb.ToString();
        }

        /// <summary>"PG1 (closed)" / "PL2" / "" for a single point.</summary>
        public static string ShapeName(SpotPoint p)
        {
            return p.Shape == null ? "" : p.Shape + (p.Shape.StartsWith("CI") ? " (circle)" : p.Closed ? " (closed)" : "");
        }

        static string Col(int i) { return ((char)('A' + i)).ToString(); }

        static void Str(StringBuilder sb, string cell, string text, int style)
        {
            sb.Append("<c r=\"" + cell + "\" s=\"" + style + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">");
            sb.Append(SecurityElement.Escape(text ?? ""));
            sb.Append("</t></is></c>");
        }

        static void Num(StringBuilder sb, string cell, double v, int style)
        {
            // "R" keeps full precision; the cell format controls what is displayed
            sb.Append("<c r=\"" + cell + "\" s=\"" + style + "\"><v>" + v.ToString("R", CultureInfo.InvariantCulture) + "</v></c>");
        }

        static void Put(ZipArchive zip, string name, string content)
        {
            ZipArchiveEntry e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (StreamWriter w = new StreamWriter(e.Open(), new UTF8Encoding(false)))
                w.Write(content);
        }
    }
}
