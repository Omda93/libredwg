using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PointSpotter
{
    public class ImportRow
    {
        public int? Number;
        public string Name;
        public double X, Y, Z;
    }

    /// <summary>
    /// Reads numbered points from .xlsx (first sheet) or .csv / .txt (comma, semicolon or tab).
    /// Columns are found by their headers (No / ID / Name / X / Easting / Y / Northing / Z / Elevation…);
    /// without headers the layout is [No,] X, Y, Z. Files exported by Spotter Takeoff Studio read back as-is.
    /// </summary>
    public static class Importer
    {
        public static List<ImportRow> Read(string file, out string report)
        {
            List<string[]> table = file.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? ReadXlsx(file) : ReadText(file);
            return Parse(table, out report);
        }

        // ------------------------------------------------------------------ column detection

        static List<ImportRow> Parse(List<string[]> table, out string report)
        {
            List<ImportRow> rows = new List<ImportRow>();
            table = table.Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
            if (table.Count == 0) { report = "The file is empty."; return rows; }

            int colNo = -1, colName = -1, colX = -1, colY = -1, colZ = -1;
            int first = 0;
            string[] head = table[0];
            bool hasHeader = head.Count(c => IsNumber(c)) < 2;
            if (hasHeader)
            {
                first = 1;
                for (int i = 0; i < head.Length; i++)
                {
                    string h = (head[i] ?? "").Trim().ToLowerInvariant();
                    if (h.Length == 0) continue;
                    if (colX < 0 && (Regex.IsMatch(h, @"^x\b") || h.Contains("east"))) colX = i;
                    else if (colY < 0 && (Regex.IsMatch(h, @"^y\b") || h.Contains("north"))) colY = i;
                    else if (colZ < 0 && (Regex.IsMatch(h, @"^z\b") || h.Contains("elev") || h.Contains("level") || h.Contains("height"))) colZ = i;
                    else if (colName < 0 && (h.Contains("id") || h.Contains("name") || h.Contains("point") || h.Contains("label") || h.Contains("code"))) colName = i;
                    else if (colNo < 0 && (h == "no" || h == "no." || h == "#" || h.StartsWith("num") || h == "n" || h == "seq" || h == "s/n" || h == "sn")) colNo = i;
                }
            }
            if (colX < 0 || colY < 0)
            {
                // no usable headers: numeric columns of the first data row -> [No,] X, Y, Z
                string[] sample = table[first < table.Count ? first : 0];
                List<int> nums = new List<int>();
                for (int i = 0; i < sample.Length; i++) if (IsNumber(sample[i])) nums.Add(i);
                if (nums.Count >= 4) { colNo = nums[0]; colX = nums[1]; colY = nums[2]; colZ = nums[3]; }
                else if (nums.Count == 3) { colX = nums[0]; colY = nums[1]; colZ = nums[2]; }
                else if (nums.Count == 2) { colX = nums[0]; colY = nums[1]; }
                else { report = "Could not find X / Y columns. Use headers like No, X, Y, Z."; return rows; }
                if (colName < 0)
                    for (int i = 0; i < sample.Length; i++)
                        if (!nums.Contains(i) && !string.IsNullOrWhiteSpace(sample[i])) { colName = i; break; }
            }

            int skipped = 0;
            for (int r = first; r < table.Count; r++)
            {
                string[] row = table[r];
                double x, y, z = 0;
                if (!TryNum(Cell(row, colX), out x) || !TryNum(Cell(row, colY), out y)) { skipped++; continue; }
                if (colZ >= 0 && !TryNum(Cell(row, colZ), out z)) z = 0;
                ImportRow ir = new ImportRow { X = x, Y = y, Z = z };
                double n;
                if (colNo >= 0 && TryNum(Cell(row, colNo), out n) && n == Math.Floor(n) && n > 0 && n < int.MaxValue) ir.Number = (int)n;
                string name = Cell(row, colName);
                if (!string.IsNullOrWhiteSpace(name)) ir.Name = name.Trim();
                rows.Add(ir);
            }
            report = rows.Count + " points read" + (skipped > 0 ? ", " + skipped + " rows skipped (no X / Y number)" : "") +
                     (colZ < 0 ? ". No Z column: Z = 0." : ".");
            return rows;
        }

        static string Cell(string[] row, int i) { return i >= 0 && i < row.Length ? row[i] : null; }

        static bool IsNumber(string s) { double d; return TryNum(s, out d); }

        static bool TryNum(string s, out double d)
        {
            d = 0;
            if (string.IsNullOrWhiteSpace(s)) return false;
            s = s.Trim().Replace(" ", "");
            // "659541,709" (decimal comma) when there is no dot
            if (s.IndexOf('.') < 0 && s.Count(ch => ch == ',') == 1) s = s.Replace(',', '.');
            else s = s.Replace(",", "");
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        // ------------------------------------------------------------------ text files

        static List<string[]> ReadText(string file)
        {
            string[] lines = File.ReadAllLines(file);
            char sep = ',';
            string probe = string.Join("\n", lines.Take(5));
            if (probe.Count(c => c == '\t') >= probe.Count(c => c == ',')) sep = '\t';
            if (probe.Count(c => c == ';') > probe.Count(c => c == sep)) sep = ';';
            List<string[]> t = new List<string[]>();
            foreach (string line in lines) t.Add(SplitLine(line, sep));
            return t;
        }

        static string[] SplitLine(string line, char sep)
        {
            List<string> cells = new List<string>();
            System.Text.StringBuilder cur = new System.Text.StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; } else quoted = !quoted; }
                else if (c == sep && !quoted) { cells.Add(cur.ToString()); cur.Length = 0; }
                else cur.Append(c);
            }
            cells.Add(cur.ToString());
            return cells.ToArray();
        }

        // ------------------------------------------------------------------ xlsx (first sheet)

        static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XNamespace PkgRel = "http://schemas.openxmlformats.org/package/2006/relationships";

        static List<string[]> ReadXlsx(string file)
        {
            // open shared so a workbook that is still open in Excel can be read
            using (FileStream fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                List<string> shared = new List<string>();
                ZipArchiveEntry ss = zip.GetEntry("xl/sharedStrings.xml");
                if (ss != null)
                    foreach (XElement si in Load(ss).Root.Elements(Main + "si"))
                        shared.Add(string.Concat(si.Descendants(Main + "t").Select(t => t.Value)));

                string sheetPath = "xl/worksheets/sheet1.xml";
                XDocument wb = Load(zip.GetEntry("xl/workbook.xml"));
                XElement firstSheet = wb.Root.Element(Main + "sheets").Elements(Main + "sheet").FirstOrDefault();
                ZipArchiveEntry rels = zip.GetEntry("xl/_rels/workbook.xml.rels");
                if (firstSheet != null && rels != null)
                {
                    string rid = (string)firstSheet.Attribute(Rel + "id");
                    XElement rel = Load(rels).Root.Elements(PkgRel + "Relationship").FirstOrDefault(e => (string)e.Attribute("Id") == rid);
                    if (rel != null)
                    {
                        string target = ((string)rel.Attribute("Target")).TrimStart('/');
                        sheetPath = target.StartsWith("xl/") ? target : "xl/" + target;
                    }
                }

                List<string[]> table = new List<string[]>();
                foreach (XElement row in Load(zip.GetEntry(sheetPath)).Root.Descendants(Main + "row"))
                {
                    List<string> cells = new List<string>();
                    foreach (XElement c in row.Elements(Main + "c"))
                    {
                        int col = ColumnIndex((string)c.Attribute("r"), cells.Count);
                        while (cells.Count < col) cells.Add("");
                        string t = (string)c.Attribute("t");
                        string v = (string)c.Element(Main + "v");
                        string val;
                        if (t == "s") { int i; val = int.TryParse(v, out i) && i < shared.Count ? shared[i] : ""; }
                        else if (t == "inlineStr") val = string.Concat(c.Descendants(Main + "t").Select(x => x.Value));
                        else val = v ?? "";
                        cells.Add(val);
                    }
                    table.Add(cells.ToArray());
                }
                return table;
            }
        }

        static XDocument Load(ZipArchiveEntry e)
        {
            using (Stream s = e.Open()) return XDocument.Load(s);
        }

        static int ColumnIndex(string reference, int fallback)
        {
            if (string.IsNullOrEmpty(reference)) return fallback;
            int n = 0;
            foreach (char ch in reference)
            {
                if (ch < 'A' || ch > 'Z') break;
                n = n * 26 + (ch - 'A' + 1);
            }
            return n > 0 ? n - 1 : fallback;
        }
    }
}
