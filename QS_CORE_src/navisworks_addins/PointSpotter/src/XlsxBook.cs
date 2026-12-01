using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace PointSpotter
{
    /// <summary>Cell styles shared by every sheet.</summary>
    public enum XStyle { Normal = 0, Header = 1, Number = 2, Text = 3, Integer = 4, Group = 5, Title = 6, Subtitle = 7, GroupNumber = 8, Warn = 9, WarnNumber = 10 }

    /// <summary>
    /// Small multi-sheet .xlsx writer (hand-built OpenXML, no libraries to deploy into Navisworks).
    /// Cells: string -> text, double/int -> number. Rows can carry a style for the whole row.
    /// </summary>
    public class XlsxBook
    {
        /// <summary>A formula cell (without "="); Cached = the value shown before Excel recalculates (it does on open).</summary>
        public class F
        {
            public readonly string Expr;
            public readonly object Cached;
            public F(string expr, object cached) { Expr = expr; Cached = cached; }
        }

        /// <summary>A1 reference, 0-based column, 1-based row.</summary>
        public static string Ref(int col, int row) { return Col(col) + row.ToString(CultureInfo.InvariantCulture); }
        public static string ColName(int col) { return Col(col); }

        /// <summary>'Sheet name'! prefix for formulas.</summary>
        public static string SheetRef(string name) { return "'" + SheetName(name).Replace("'", "''") + "'!"; }

        /// <summary>Text for a formula string literal.</summary>
        public static string Lit(string s) { return "\"" + (s ?? "").Replace("\"", "\"\"") + "\""; }

        static XStyle StyleOf(object v)
        {
            F f = v as F;
            if (f != null) v = f.Cached;
            return v is int ? XStyle.Integer : v is double ? XStyle.Number : XStyle.Text;
        }

        public class Sheet
        {
            public string Name;
            public readonly List<object[]> Rows = new List<object[]>();
            public readonly List<XStyle[]> Styles = new List<XStyle[]>();
            public double[] Widths;
            public int FreezeRows;
            public int FilterRow = -1;   // 0-based row of the header that gets an autofilter
            /// <summary>
            /// Big tables: data rows produced while the file is written (never all in memory), after Rows.
            /// StreamCount = how many it gives, StreamCols = cells per row. Styles as Data().
            /// </summary>
            public IEnumerable<object[]> Stream;
            public int StreamCount, StreamCols;
            /// <summary>Total rows (Rows + streamed).</summary>
            public int Count { get { return Rows.Count + (Stream != null ? StreamCount : 0); } }

            public void Add(XStyle style, params object[] cells)
            {
                XStyle[] s = new XStyle[cells.Length];
                for (int i = 0; i < s.Length; i++) s[i] = style;
                Rows.Add(cells);
                Styles.Add(s);
            }

            /// <summary>Data row: numbers get the number style, everything else the text style.</summary>
            public void Data(params object[] cells)
            {
                XStyle[] s = new XStyle[cells.Length];
                for (int i = 0; i < s.Length; i++) s[i] = StyleOf(cells[i]);
                Rows.Add(cells);
                Styles.Add(s);
            }
        }

        public readonly List<Sheet> Sheets = new List<Sheet>();
        // shared strings: a text used in many cells ("Walls", "z-south", "GF"…) is stored once
        readonly Dictionary<string, int> sst = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly List<string> sstList = new List<string>();
        int sstRefs;
        public int Decimals = 3;

        public Sheet AddSheet(string name)
        {
            Sheet s = new Sheet { Name = name };
            Sheets.Add(s);
            if (Progress != null) Progress("Preparing sheet '" + name + "'…", -1);
            return s;
        }

        /// <summary>Progress of a save: (what, fraction 0..1 of the rows written; -1 = preparing). May throw OperationCanceledException (Cancel).</summary>
        public static Action<string, double> Progress;
        long rowsDone, rowsTotal;
        string curSheet;

        void Tick()
        {
            if (Progress != null && (++rowsDone & 1023) == 0)
                Progress("Writing '" + curSheet + "'", rowsTotal > 0 ? Math.Min(1.0, (double)rowsDone / rowsTotal) : 0);
        }

        public void Save(string file)
        {
            if (File.Exists(file)) File.Delete(file);
            using (ZipArchive zip = ZipFile.Open(file, ZipArchiveMode.Create))
            {
                StringBuilder ct = new StringBuilder();
                ct.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
                ct.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>");
                ct.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
                ct.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
                ct.Append("<Override PartName=\"/xl/sharedStrings.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml\"/>");
                for (int i = 0; i < Sheets.Count; i++)
                    ct.Append("<Override PartName=\"/xl/worksheets/sheet" + (i + 1) + ".xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
                ct.Append("</Types>");
                Put(zip, "[Content_Types].xml", ct.ToString());

                Put(zip, "_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");

                StringBuilder wb = new StringBuilder();
                wb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>");
                for (int i = 0; i < Sheets.Count; i++)
                    wb.Append("<sheet name=\"" + Esc(SheetName(Sheets[i].Name)) + "\" sheetId=\"" + (i + 1) + "\" r:id=\"rId" + (i + 1) + "\"/>");
                wb.Append("</sheets><definedNames>");
                for (int i = 0; i < Sheets.Count; i++)
                {
                    Sheet s = Sheets[i];
                    if (s.FilterRow < 0) continue;
                    wb.Append("<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"" + i + "\" hidden=\"1\">'" + Esc(SheetName(s.Name)) + "'!$A$" + (s.FilterRow + 1) + ":$" + Col(MaxCols(s) - 1) + "$" + s.Count + "</definedName>");
                }
                wb.Append("</definedNames><calcPr calcId=\"191029\" fullCalcOnLoad=\"1\"/></workbook>");
                Put(zip, "xl/workbook.xml", wb.ToString().Replace("<definedNames></definedNames>", ""));

                StringBuilder rel = new StringBuilder();
                rel.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
                for (int i = 0; i < Sheets.Count; i++)
                    rel.Append("<Relationship Id=\"rId" + (i + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet" + (i + 1) + ".xml\"/>");
                rel.Append("<Relationship Id=\"rId" + (Sheets.Count + 1) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
                rel.Append("<Relationship Id=\"rId" + (Sheets.Count + 2) + "\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings\" Target=\"sharedStrings.xml\"/></Relationships>");
                Put(zip, "xl/_rels/workbook.xml.rels", rel.ToString());

                Put(zip, "xl/styles.xml", StylesXml());
                // sheets are written straight into the zip, row by row: a 600 000-element take-off never sits in memory as one string
                rowsDone = 0;
                rowsTotal = 0;
                foreach (Sheet s0 in Sheets) rowsTotal += Math.Min(MaxRows, s0.Count);
                for (int i = 0; i < Sheets.Count; i++)
                {
                    curSheet = Sheets[i].Name;
                    if (Progress != null) Progress("Writing '" + curSheet + "'", rowsTotal > 0 ? (double)rowsDone / rowsTotal : 0);
                    ZipArchiveEntry e = zip.CreateEntry("xl/worksheets/sheet" + (i + 1) + ".xml", CompressionLevel.Optimal);
                    using (StreamWriter w = new StreamWriter(e.Open(), new UTF8Encoding(false), 1 << 16)) SheetXml(Sheets[i], w);
                }
                // the shared strings collected while writing the sheets
                ZipArchiveEntry se = zip.CreateEntry("xl/sharedStrings.xml", CompressionLevel.Optimal);
                using (StreamWriter w = new StreamWriter(se.Open(), new UTF8Encoding(false), 1 << 16))
                {
                    w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" count=\"" +
                            sstRefs + "\" uniqueCount=\"" + sstList.Count + "\">");
                    foreach (string t in sstList) { w.Write("<si><t xml:space=\"preserve\">"); w.Write(Esc(t)); w.Write("</t></si>"); }
                    w.Write("</sst>");
                }
            }
        }

        static int MaxCols(Sheet s)
        {
            int n = Math.Max(1, s.Stream != null ? s.StreamCols : 0);
            foreach (object[] r in s.Rows) n = Math.Max(n, r.Length);
            return n;
        }

        static string SheetName(string n)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in n ?? "Sheet") if ("[]:*?/\\'".IndexOf(c) < 0) b.Append(c);
            string s = b.ToString();
            return s.Length > 31 ? s.Substring(0, 31) : s;
        }

        string StylesXml()
        {
            string fmt = Decimals > 0 ? "#,##0." + new string('0', Decimals) : "#,##0";
            const string thin = "<border><left style=\"thin\"><color rgb=\"FFBFC7D3\"/></left><right style=\"thin\"><color rgb=\"FFBFC7D3\"/></right><top style=\"thin\"><color rgb=\"FFBFC7D3\"/></top><bottom style=\"thin\"><color rgb=\"FFBFC7D3\"/></bottom><diagonal/></border>";
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"" + fmt + "\"/></numFmts>" +
                "<fonts count=\"5\"><font><sz val=\"10\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"10\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"10\"/><color rgb=\"FF1F3B5F\"/><name val=\"Calibri\"/></font>" +
                "<font><b/><sz val=\"14\"/><color rgb=\"FF1F3B5F\"/><name val=\"Calibri\"/></font>" +
                "<font><i/><sz val=\"10\"/><color rgb=\"FF5F6B7C\"/><name val=\"Calibri\"/></font></fonts>" +
                "<fills count=\"5\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F3B5F\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFDCE6F2\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFCE4D6\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
                "<borders count=\"2\"><border><left/><right/><top/><bottom/><diagonal/></border>" + thin + "</borders>" +
                "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"11\">" +
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +                                                             // Normal
                "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\" vertical=\"center\" wrapText=\"1\"/></xf>" + // Header
                "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\"/>" +                     // Number
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"top\" wrapText=\"1\"/></xf>" + // Text
                "<xf numFmtId=\"1\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment horizontal=\"center\"/></xf>" + // Integer
                "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +              // Group
                "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +                                              // Title
                "<xf numFmtId=\"0\" fontId=\"4\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +                                              // Subtitle
                "<xf numFmtId=\"164\" fontId=\"2\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" + // GroupNumber
                "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"4\" borderId=\"1\" xfId=\"0\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"top\" wrapText=\"1\"/></xf>" + // Warn (missing / estimated floor)
                "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"4\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" + // WarnNumber
                "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>";
        }

        /// <summary>Excel's row limit.</summary>
        public const int MaxRows = 1048576;

        void SheetXml(Sheet s, TextWriter sb)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            int cols = MaxCols(s);
            int total = Math.Min(MaxRows, s.Count);
            sb.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            sb.Write("<dimension ref=\"A1:" + Col(cols - 1) + Math.Max(1, total) + "\"/>");
            sb.Write("<sheetViews><sheetView workbookViewId=\"0\">");
            if (s.FreezeRows > 0)
                sb.Write("<pane ySplit=\"" + s.FreezeRows + "\" topLeftCell=\"A" + (s.FreezeRows + 1) + "\" activePane=\"bottomLeft\" state=\"frozen\"/>");
            sb.Write("</sheetView></sheetViews>");
            if (s.Widths != null)
            {
                sb.Write("<cols>");
                for (int i = 0; i < s.Widths.Length; i++)
                    sb.Write(string.Format(ci, "<col min=\"{0}\" max=\"{0}\" width=\"{1}\" customWidth=\"1\"/>", i + 1, s.Widths[i]));
                sb.Write("</cols>");
            }
            sb.Write("<sheetData>");
            int rr = 0;
            for (int r = 0; r < s.Rows.Count && rr < total; r++) { WriteRow(sb, s.Rows[r], s.Styles[r], ++rr, ci); Tick(); }
            if (s.Stream != null)
            {
                foreach (object[] row in s.Stream)
                {
                    if (rr >= total) break;
                    XStyle[] st = new XStyle[row.Length];
                    for (int i = 0; i < st.Length; i++) st[i] = row[i] is int ? XStyle.Integer : row[i] is double ? XStyle.Number : XStyle.Text;
                    WriteRow(sb, row, st, ++rr, ci);
                    Tick();
                }
            }
            sb.Write("</sheetData>");
            if (s.FilterRow >= 0 && rr > s.FilterRow)
                sb.Write("<autoFilter ref=\"A" + (s.FilterRow + 1) + ":" + Col(cols - 1) + rr + "\"/>");
            sb.Write("<pageSetup orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/>");
            sb.Write("</worksheet>");
        }

        void WriteRow(TextWriter sb, object[] row, XStyle[] styles, int r, CultureInfo ci)
        {
            string rn = r.ToString(ci);
            sb.Write("<row r=\"");
            sb.Write(rn);
            sb.Write("\">");
            // the cell reference (r="AB123") is written only after a skipped cell: Excel takes the next column otherwise
            bool gap = true;
            for (int c = 0; c < row.Length; c++)
            {
                object v = row[c];
                int st = (int)styles[c];
                string head = gap ? "<c r=\"" + Col(c) + rn + "\" s=\"" : "<c s=\"";
                if (v == null) { if (st != 0) { sb.Write(head + st + "\"/>"); gap = false; } else gap = true; continue; }
                F fo = v as F;
                if (fo != null)
                {
                    object cv = fo.Cached;
                    string f = "<f>" + Esc(fo.Expr) + "</f>";
                    if (cv is double || cv is int)
                    {
                        double d = Convert.ToDouble(cv, ci);
                        sb.Write(head + st + "\">" + f + (double.IsNaN(d) || double.IsInfinity(d) ? "" : "<v>" + d.ToString("0.#########", ci) + "</v>") + "</c>");
                    }
                    else sb.Write(head + st + "\" t=\"str\">" + f + "<v>" + Esc(cv == null ? "" : cv.ToString()) + "</v></c>");
                    gap = false;
                    continue;
                }
                if (v is double || v is int)
                {
                    double d = Convert.ToDouble(v, ci);
                    if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Write(head + st + "\"/>"); gap = false; continue; }
                    // 9 decimals: far below any take-off precision, and much shorter than the full double ("R")
                    sb.Write(head + st + "\"><v>" + d.ToString("0.#########", ci) + "</v></c>");
                }
                else
                {
                    string t = v.ToString();
                    if (t.Length == 0) { if (st != 0) { sb.Write(head + st + "\"/>"); gap = false; } else gap = true; continue; }
                    if (t.Length > 32767) t = t.Substring(0, 32767);   // Excel's cell limit
                    int idx;
                    if (!sst.TryGetValue(t, out idx)) { idx = sstList.Count; sst[t] = idx; sstList.Add(t); }
                    sstRefs++;
                    sb.Write(head + st + "\" t=\"s\"><v>" + idx.ToString(ci) + "</v></c>");
                }
                gap = false;
            }
            sb.Write("</row>");
        }

        static string Col(int i)
        {
            string s = "";
            i++;
            while (i > 0) { int m = (i - 1) % 26; s = (char)('A' + m) + s; i = (i - 1) / 26; }
            return s;
        }

        static string Esc(string s)
        {
            if (s == null) return "";
            StringBuilder b = new StringBuilder(s.Length);
            foreach (char ch in s) if (ch >= 0x20 || ch == '\t' || ch == '\n' || ch == '\r') b.Append(ch);
            return SecurityElement.Escape(b.ToString());
        }

        static void Put(ZipArchive zip, string name, string content)
        {
            ZipArchiveEntry e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (StreamWriter w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(content);
        }
    }
}
