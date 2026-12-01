using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace PointSpotter
{
    /// <summary>
    /// Builds the take-off workbook. Every sheet carries the location as separate columns (Zone, Floor / Level, Part, Set),
    /// with ONE floor per element from FloorResolver, so the floors can be filtered and pivoted in Excel.
    /// </summary>
    public static class TakeoffExport
    {
        public const string FloorHead = "Floor / Level";

        class Col
        {
            public string Head, Tot;
            public double Width;
            public Func<TakeoffItem, object> Val;
            public Col(string head, double width, Func<TakeoffItem, object> val, string tot) { Head = head; Width = width; Val = val; Tot = tot; }
        }

        static List<Col> ItemCols(TakeoffResult r)
        {
            bool hasPart = r.Items.Any(i => !string.IsNullOrEmpty(i.Part));
            bool hasSet = r.Items.Any(i => !string.IsNullOrEmpty(i.SetName) && !string.Equals(i.SetName, i.Zone, StringComparison.OrdinalIgnoreCase));
            List<Col> c = new List<Col>();
            c.Add(new Col("No.", 6, i => i.No, null));
            c.Add(new Col("Zone", 20, i => i.Zone, null));
            c.Add(new Col(FloorHead, 18, i => i.Floor, null));
            if (hasPart) c.Add(new Col("Part", 16, i => i.Part, null));
            if (hasSet) c.Add(new Col("Selection Set", 20, i => i.SetName, null));
            c.Add(new Col("CSI Code", 11, i => i.CsiCode, null));
            c.Add(new Col("CSI Section", 34, i => i.CsiTitle, null));
            c.Add(new Col("Item Description", 44, i => i.Description, "label"));
            c.Add(new Col("Unit", 7, i => i.Unit, "unit"));
            c.Add(new Col("Quantity", 13, i => i.Quantity, "qty"));
            c.Add(new Col("Count", 8, i => i.Count, "count"));
            c.Add(new Col("Elements cut", 10, i => i.SplitCount, "cut"));
            c.Add(new Col("Qty of whole elements", 14, i => i.FullQuantity, "full"));
            c.Add(new Col("Counted %", 10, i => Math.Round(i.CountedPct, 1), "pct"));
            c.Add(new Col("Inside % of cut elements", 16, i => i.InsideRange, null));
            c.Add(new Col("Floor found by", 24, i => i.FloorSources, null));
            if (r.Elements.Any(e => e.LevelCheck != null))
                c.Add(new Col("Level check", 18, i => i.CheckDiffCount > 0 ? i.CheckDiffCount + " on another model level" : "OK", null));
            c.Add(new Col("Category", 20, i => i.Category, null));
            c.Add(new Col("Family", 30, i => i.Family, null));
            c.Add(new Col("Type", 30, i => i.Type, null));
            c.Add(new Col("Material", 22, i => i.Material, null));
            c.Add(new Col("Assembly Code", 13, i => i.AssemblyCode, null));
            c.Add(new Col("Notes", 36, i => i.Notes, null));
            c.Add(new Col("Ref. (Element IDs)", 40, i => i.Refs, null));
            return c;
        }

        static bool Flag(TakeoffItem i)
        {
            return i.NoFloorCount > 0 || (i.Floor ?? "").StartsWith("Mixed", StringComparison.Ordinal) || i.Floor == FloorResolver.NoLevel;
        }

        static void WriteItems(XlsxBook.Sheet sh, IEnumerable<TakeoffItem> items, List<Col> cols, bool divisionRows)
        {
            int fc = cols.FindIndex(c => c.Head == FloorHead), lc = cols.FindIndex(c => c.Head == "Level check");
            string div = null;
            foreach (TakeoffItem i in items)
            {
                if (divisionRows && i.Division != div)
                {
                    div = i.Division;
                    object[] g = new object[cols.Count];
                    g[0] = div;
                    sh.Rows.Add(g);
                    sh.Styles.Add(Enumerable.Repeat(XStyle.Group, cols.Count).ToArray());
                }
                object[] cells = cols.Select(c => c.Val(i)).ToArray();
                int qi = cols.FindIndex(c => c.Tot == "qty"), wi = cols.FindIndex(c => c.Tot == "full"), pi = cols.FindIndex(c => c.Tot == "pct");
                if (qi >= 0 && wi >= 0 && pi >= 0)
                {
                    int rn = sh.Rows.Count + 1;
                    string q = XlsxBook.Ref(qi, rn), w = XlsxBook.Ref(wi, rn);
                    cells[pi] = new XlsxBook.F("IF(" + w + "=0,100,ROUND(" + q + "/" + w + "*100,1))", cells[pi]);
                }
                sh.Data(cells);
                if (fc >= 0 && Flag(i)) sh.Styles[sh.Styles.Count - 1][fc] = XStyle.Warn;
                if (lc >= 0 && i.CheckDiffCount > 0) sh.Styles[sh.Styles.Count - 1][lc] = XStyle.Warn;
            }
        }

        /// <summary>Totals per unit as formulas (SUMIF over the item rows first … last), so edits in the sheet carry through.</summary>
        static void WriteTotals(XlsxBook.Sheet sh, IEnumerable<TakeoffItem> items, List<Col> cols, int first, int last)
        {
            int ui = cols.FindIndex(c => c.Tot == "unit");
            foreach (var u in items.GroupBy(i => i.Unit).OrderBy(x => x.Key))
            {
                object[] tot = new object[cols.Count];
                XStyle[] ts = Enumerable.Repeat(XStyle.Group, cols.Count).ToArray();
                double q = u.Sum(i => i.Quantity), fq = u.Sum(i => i.FullQuantity);
                int rn = sh.Rows.Count + 1;
                Func<int, object, object> sumif = delegate(int k, object cached)
                {
                    if (ui < 0 || last < first) return cached;
                    string uc = XlsxBook.ColName(ui), kc = XlsxBook.ColName(k);
                    return new XlsxBook.F("SUMIF($" + uc + "$" + first + ":$" + uc + "$" + last + "," + XlsxBook.Lit(u.Key) + "," + kc + "$" + first + ":" + kc + "$" + last + ")", cached);
                };
                int qk = cols.FindIndex(c => c.Tot == "qty"), fk = cols.FindIndex(c => c.Tot == "full");
                for (int k = 0; k < cols.Count; k++)
                {
                    switch (cols[k].Tot)
                    {
                        case "label": tot[k] = "Total " + u.Key; break;
                        case "unit": tot[k] = u.Key; break;
                        case "qty": tot[k] = sumif(k, q); ts[k] = XStyle.GroupNumber; break;
                        case "count": tot[k] = sumif(k, u.Sum(i => i.Count)); break;
                        case "cut": tot[k] = sumif(k, u.Sum(i => i.SplitCount)); break;
                        case "full": tot[k] = sumif(k, fq); ts[k] = XStyle.GroupNumber; break;
                        case "pct":
                            double pv = fq > 0 ? Math.Round(q / fq * 100, 1) : 100.0;
                            tot[k] = qk >= 0 && fk >= 0 ? (object)new XlsxBook.F("IF(" + XlsxBook.Ref(fk, rn) + "=0,100,ROUND(" + XlsxBook.Ref(qk, rn) + "/" + XlsxBook.Ref(fk, rn) + "*100,1))", pv) : pv;
                            ts[k] = XStyle.GroupNumber;
                            break;
                    }
                }
                sh.Rows.Add(tot);
                sh.Styles.Add(ts);
            }
        }

        static object RepZ(double raw)
        {
            if (double.IsNaN(raw)) return null;
            return SpotterState.Out(new V3(0, 0, raw)).Z;
        }

        public static void Save(string file, TakeoffResult r, int decimals)
        {
            if (XlsxBook.Progress != null) XlsxBook.Progress("Resolving the floors of " + r.Elements.Count.ToString("#,0") + " elements…", -1);
            FloorResolver.Ensure(r);
            SpotterSettings st = SpotterState.Settings;
            XlsxBook book = new XlsxBook { Decimals = decimals };
            string when = r.When.ToString("yyyy-MM-dd HH:mm");
            string units = SpotterState.OutputUnitName;
            List<Col> cols = ItemCols(r);
            double[] widths = cols.Select(c => c.Width).ToArray();
            string[] heads = cols.Select(c => c.Head).ToArray();
            int noFloor = r.Elements.Count(x => x.Floor == FloorResolver.NoLevel);
            int byHeight = r.Elements.Count(x => x.FloorSource == FloorResolver.SrcHeight);
            string floorLine = "Floors: " + r.FloorList.Count(f => f.Name != FloorResolver.NoLevel) +
                               (noFloor > 0 ? "    Elements without a floor: " + noFloor : "") +
                               (byHeight > 0 ? "    Placed by height only: " + byHeight : "") + "    (how each floor was found: sheet Floors)";

            List<FloorCheck> fchecks = FloorChecks(r);
            string fwarn = FloorWarning(fchecks);
            string arWarn = ArchWarning(r);
            if (arWarn != null) fwarn = fwarn == null ? arWarn : arWarn + "  " + fwarn;
            if (fwarn != null) Log.Info("take-off export: " + fwarn);

            // ---------------------------------------------------------------- itemized take-off
            XlsxBook.Sheet t = book.AddSheet("Take-off");
            t.Widths = widths;
            t.Add(XStyle.Title, "Itemized Quantity Take-off - " + r.Zone);
            t.Add(XStyle.Subtitle, "Model: " + r.Model + "    Date: " + when + "    Elements: " + r.Elements.Count +
                  "    Items: " + r.Items.Count + "    Basis: CSI MasterFormat (resource catalog)    " + floorLine);
            if (fwarn != null) t.Add(XStyle.Warn, fwarn); else t.Add(XStyle.Normal);
            t.Add(XStyle.Header, heads);
            t.FreezeRows = 4;
            t.FilterRow = 3;
            WriteItems(t, r.Items, cols, true);

            // where the totals are, for the Checks sheet
            int byFloorLast = 0, byFloorTotalCol = -1;
            Dictionary<string, string> zoneFloorTotal = new Dictionary<string, string>();

            // ---------------------------------------------------------------- by floor: one column per floor
            FloorTable.Table ft = FloorTable.Build(r);
            if (ft.Floors.Count > 0)
            {
                int nc = 4 + ft.Floors.Count + 3;
                XlsxBook.Sheet fs = book.AddSheet("By floor");
                List<double> fw = new List<double> { 11, 34, 44, 7 };
                fw.AddRange(ft.Floors.Select(x => 14.0));
                fw.Add(15); fw.Add(15); fw.Add(10);
                fs.Widths = fw.ToArray();
                fs.Add(XStyle.Title, "Take-off by Floor - " + r.Zone);
                fs.Add(XStyle.Subtitle, "Model: " + r.Model + "    Date: " + when + "    Items: " + ft.Rows.Count + "    " + floorLine);
                List<object> ev = new List<object> { "", "", "Level elevation (" + units + ")", "" };
                foreach (FloorInfo fi in ft.Info) ev.Add(fi.InModel ? RepZ(fi.Elevation) : (object)(fi.Name == FloorResolver.NoLevel ? "-" : "not a model level"));
                fs.Data(ev.ToArray());
                List<object> hd = new List<object> { "CSI Code", "CSI Section", "Item Description", "Unit" };
                hd.AddRange(ft.Floors);
                hd.Add("Total");
                hd.Add("Qty of whole elements");
                hd.Add("Elements cut");
                fs.Add(XStyle.Header, hd.ToArray());
                for (int k = 0; k < ft.Info.Count; k++) if (!ft.Info[k].InModel) fs.Styles[fs.Styles.Count - 1][4 + k] = XStyle.Header;
                fs.FreezeRows = 4;
                fs.FilterRow = 3;
                string fdiv = null;
                foreach (FloorTable.Row fr in ft.Rows)
                {
                    if (fr.Division != fdiv)
                    {
                        fdiv = fr.Division;
                        object[] gr = new object[nc];
                        gr[0] = fdiv;
                        fs.Rows.Add(gr);
                        fs.Styles.Add(Enumerable.Repeat(XStyle.Group, nc).ToArray());
                    }
                    List<object> d = new List<object> { fr.CsiCode, fr.CsiTitle, fr.Description, fr.Unit };
                    foreach (string fl in ft.Floors) { double q; d.Add(fr.Qty.TryGetValue(fl, out q) ? (object)q : null); }
                    int frn = fs.Rows.Count + 1;
                    d.Add(new XlsxBook.F("SUM(" + XlsxBook.Ref(4, frn) + ":" + XlsxBook.Ref(3 + ft.Floors.Count, frn) + ")", fr.Total));
                    d.Add(fr.FullTotal);
                    d.Add(fr.SplitCount);
                    fs.Data(d.ToArray());
                    int ni = ft.Floors.IndexOf(FloorResolver.NoLevel);
                    if (ni >= 0 && fr.Qty.ContainsKey(FloorResolver.NoLevel)) fs.Styles[fs.Styles.Count - 1][4 + ni] = XStyle.WarnNumber;
                }
                byFloorLast = fs.Rows.Count;
                byFloorTotalCol = nc - 3;
                fs.Add(XStyle.Normal);
                foreach (var u in ft.Rows.GroupBy(x => x.Unit).OrderBy(x => x.Key))
                {
                    object[] tot = new object[nc];
                    tot[2] = "Total " + u.Key;
                    tot[3] = u.Key;
                    int bl = byFloorLast;
                    Func<int, object, object> sumif = delegate(int k, object cached)
                    {
                        string kc = XlsxBook.ColName(k);
                        return new XlsxBook.F("SUMIF($D$5:$D$" + bl + "," + XlsxBook.Lit(u.Key) + "," + kc + "$5:" + kc + "$" + bl + ")", cached);
                    };
                    for (int k = 0; k < ft.Floors.Count; k++) { string fl = ft.Floors[k]; tot[4 + k] = sumif(4 + k, u.Sum(x => { double q; return x.Qty.TryGetValue(fl, out q) ? q : 0; })); }
                    tot[nc - 3] = sumif(nc - 3, u.Sum(x => x.Total));
                    tot[nc - 2] = sumif(nc - 2, u.Sum(x => x.FullTotal));
                    tot[nc - 1] = sumif(nc - 1, u.Sum(x => x.SplitCount));
                    fs.Rows.Add(tot);
                    XStyle[] ts = Enumerable.Repeat(XStyle.Group, nc).ToArray();
                    for (int k = 4; k < nc; k++) ts[k] = XStyle.GroupNumber;
                    fs.Styles.Add(ts);
                }
            }

            // ---------------------------------------------------------------- zone x floor: where every zone has quantities
            List<string> zones = r.Elements.Select(x => Takeoff.ZoneOf(x, r)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, NaturalComparer.Instance).ToList();
            List<string> floors = r.FloorList.Select(x => x.Name).ToList();
            {
                int nc = 1 + floors.Count + 1;
                XlsxBook.Sheet zf = book.AddSheet("Zone x Floor");
                List<double> zw = new List<double> { 30 };
                zw.AddRange(floors.Select(x => 14.0));
                zw.Add(15);
                zf.Widths = zw.ToArray();
                zf.Add(XStyle.Title, "Zone x Floor - " + r.Zone);
                zf.Add(XStyle.Subtitle, "One block per unit: quantity of every zone on every floor, then the element count. " + floorLine);
                zf.FreezeRows = 2;
                foreach (var u in r.Elements.GroupBy(x => x.Unit).OrderBy(x => x.Key).Select(x => new { Unit = x.Key, Els = (IEnumerable<ElementInfo>)x })
                                  .Concat(new[] { new { Unit = "Elements (count)", Els = (IEnumerable<ElementInfo>)r.Elements } }))
                {
                    bool count = u.Unit == "Elements (count)";
                    zf.Add(XStyle.Normal);
                    object[] gh = new object[nc];
                    gh[0] = count ? "Number of elements" : "Unit: " + u.Unit;
                    zf.Rows.Add(gh);
                    zf.Styles.Add(Enumerable.Repeat(XStyle.Group, nc).ToArray());
                    List<object> hd = new List<object> { "Zone" };
                    hd.AddRange(floors);
                    hd.Add("Total");
                    zf.Add(XStyle.Header, hd.ToArray());
                    var byZone = u.Els.GroupBy(x => Takeoff.ZoneOf(x, r), StringComparer.OrdinalIgnoreCase)
                                      .ToDictionary(g => g.Key, g => g.GroupBy(x => x.Floor ?? "", StringComparer.OrdinalIgnoreCase)
                                                                      .ToDictionary(h => h.Key, h => h.ToList(), StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
                    double[] colTot = new double[floors.Count];
                    int zFirst = zf.Rows.Count + 1;
                    foreach (string z in zones)
                    {
                        Dictionary<string, List<ElementInfo>> ze;
                        if (!byZone.TryGetValue(z, out ze)) continue;
                        object[] row = new object[nc];
                        row[0] = z;
                        double sum = 0;
                        for (int k = 0; k < floors.Count; k++)
                        {
                            string fl = floors[k];
                            List<ElementInfo> on;
                            if (!ze.TryGetValue(fl, out on) || on.Count == 0) continue;
                            double qv = count ? on.Count : on.Sum(x => x.Qty);
                            row[1 + k] = count ? (object)on.Count : qv;
                            colTot[k] += qv;
                            sum += qv;
                        }
                        int zrn = zf.Rows.Count + 1;
                        row[nc - 1] = new XlsxBook.F("SUM(" + XlsxBook.Ref(1, zrn) + ":" + XlsxBook.Ref(floors.Count, zrn) + ")", count ? (object)(int)sum : sum);
                        zf.Data(row);
                        int ni = floors.IndexOf(FloorResolver.NoLevel);
                        if (ni >= 0 && row[1 + ni] != null) zf.Styles[zf.Styles.Count - 1][1 + ni] = count ? XStyle.Warn : XStyle.WarnNumber;
                    }
                    object[] tr = new object[nc];
                    tr[0] = "Total";
                    int zLast = zf.Rows.Count;
                    for (int k = 0; k <= floors.Count; k++)
                    {
                        object cached = k < floors.Count ? (count ? (object)(int)colTot[k] : colTot[k]) : (count ? (object)(int)colTot.Sum() : colTot.Sum());
                        tr[1 + k] = zLast >= zFirst ? (object)new XlsxBook.F("SUM(" + XlsxBook.Ref(1 + k, zFirst) + ":" + XlsxBook.Ref(1 + k, zLast) + ")", cached) : cached;
                    }
                    if (!count) zoneFloorTotal[u.Unit] = XlsxBook.SheetRef("Zone x Floor") + "$" + XlsxBook.ColName(nc - 1) + "$" + (zf.Rows.Count + 1);
                    zf.Rows.Add(tr);
                    XStyle[] ts = Enumerable.Repeat(count ? XStyle.Group : XStyle.GroupNumber, nc).ToArray();
                    ts[0] = XStyle.Group;
                    zf.Styles.Add(ts);
                }
            }

            // ---------------------------------------------------------------- floors register + checks
            {
                XlsxBook.Sheet fr = book.AddSheet("Floors");
                fr.Widths = new double[] { 7, 26, 14, 22, 10, 9, 13, 13, 13, 11, 11, 14, 14, 14, 11, 20, 12, 12, 14 };
                string v0 = r.Imperial ? "ft³" : "m³", a0 = r.Imperial ? "ft²" : "m²", l0 = r.Imperial ? "ft" : "m";
                fr.Add(XStyle.Title, "Floors / Levels - " + r.Zone);
                fr.Add(XStyle.Subtitle, "Every element is counted on ONE floor. Rule: " + st.FloorPriority + ";  height by element " + st.FloorHeightBasis.ToLowerInvariant() +
                       (st.FloorSlabRule ? ";  thin slabs go to the level at their top (± " + st.FloorSlabTol.ToString("0.###", CultureInfo.InvariantCulture) + " m)" : "") +
                       (st.FloorUseTree ? ";  model tree levels used" : "") + ".  Elevations in " + units + " (reported coordinates).");
                fr.Add(XStyle.Normal);
                fr.Add(XStyle.Header, "Order", FloorHead, "Elevation (" + units + ")", "Elevation from", "Elements", "Zones",
                       FloorResolver.SrcZone, FloorResolver.SrcRevit, FloorResolver.SrcTree, FloorResolver.SrcHeight, FloorResolver.SrcNone,
                       "Volume (" + v0 + ")", "Area (" + a0 + ")", "Length (" + l0 + ")", "Count (EA)",
                       "Nearest model level", "Its elevation", "Δ Z (floor - model)", "Level check: other floor");
                fr.FreezeRows = 4;
                List<LevelBand> mlv = new List<LevelBand>();
                try { Autodesk.Navisworks.Api.Document doc0 = Autodesk.Navisworks.Api.Application.ActiveDocument; if (doc0 != null) mlv = LevelBand.FromModel(doc0); } catch { }
                fr.FilterRow = 3;
                foreach (FloorInfo fi in r.FloorList)
                {
                    List<ElementInfo> on = r.Elements.Where(x => string.Equals(x.Floor, fi.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                    List<object> row = new List<object>
                    {
                        fi.Order, fi.Name, RepZ(fi.Elevation),
                        fi.InModel ? (on.Any(x => !double.IsNaN(x.ZoneZ)) ? "Model level (zones at Z " + Fmt(RepZ(on.Where(x => !double.IsNaN(x.ZoneZ)).Min(x => x.ZoneZ))) + ")" : "Model level")
                                   : fi.FromZones ? "Floor zones (their Z)" : fi.Estimated ? "Elements (median bottom) - not a model level" : "-",
                        fi.Elements, on.Select(x => Takeoff.ZoneOf(x, r)).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                    };
                    foreach (string src in FloorResolver.Sources) { int c; row.Add(fi.Sources.TryGetValue(src, out c) ? (object)c : null); }
                    row.Add(SumUnit(on, v0)); row.Add(SumUnit(on, a0)); row.Add(SumUnit(on, l0)); row.Add(SumUnit(on, "EA"));
                    // elevation check: the floor (its zones' Z, or its level) against the nearest model level
                    double fz = on.Any(x => !double.IsNaN(x.ZoneZ)) ? on.Where(x => !double.IsNaN(x.ZoneZ)).Min(x => x.ZoneZ) : fi.Elevation;
                    LevelBand near = double.IsNaN(fz) || mlv.Count == 0 ? null : mlv.OrderBy(b => Math.Abs(b.Elevation - fz)).First();
                    int diff = on.Count(x => x.LevelCheck == FloorResolver.CheckDiff);
                    if (near != null)
                    {
                        row.Add(near.Name); row.Add(RepZ(near.Elevation));
                        row.Add(Math.Round((double)RepZ(fz) - (double)RepZ(near.Elevation), 4));
                    }
                    else { row.Add(null); row.Add(null); row.Add(null); }
                    row.Add(on.Any(x => x.LevelCheck != null) ? (object)diff : null);
                    fr.Data(row.ToArray());
                    XStyle[] rs = fr.Styles[fr.Styles.Count - 1];
                    double mper = SpotterState.MetersPer(SpotterState.UnitsName);
                    if (near != null && Math.Abs(near.Elevation - fz) * (mper > 0 ? mper : 1) > 0.05) { rs[15] = XStyle.Warn; rs[17] = XStyle.WarnNumber; }
                    if (diff > 0) rs[18] = XStyle.Warn;
                    if (fi.Name == FloorResolver.NoLevel) { rs[1] = XStyle.Warn; rs[10] = XStyle.Warn; }
                    else if (!fi.InModel) { rs[1] = XStyle.Warn; rs[3] = XStyle.Warn; }
                }

                // checks: what a QS should look at before trusting the floor split
                fr.Add(XStyle.Normal);
                fr.Add(XStyle.Group, "", "Checks", "", "", "", "", "", "", "", "", "", "", "", "", "");
                fr.Data("", "Elements without a floor", noFloor);
                if (noFloor > 0) fr.Styles[fr.Styles.Count - 1][2] = XStyle.Warn;
                fr.Data("", "Elements placed by height only", byHeight);
                int chk = r.Elements.Count(x => x.LevelCheck != null), chkDiff = r.Elements.Count(x => x.LevelCheck == FloorResolver.CheckDiff);
                if (chk > 0)
                {
                    fr.Data("", "Floors between the zones - elements whose model level is on another floor", chkDiff);
                    if (chkDiff > 0) fr.Styles[fr.Styles.Count - 1][2] = XStyle.Warn;
                    fr.Data("", "Floors between the zones - elements with no model level to check", r.Elements.Count(x => x.LevelCheck == FloorResolver.CheckUnknown));
                }
                fr.Data("", "Elements on a floor that is not a model level (floor zones excluded)", r.Elements.Count(x => x.Floor != FloorResolver.NoLevel && double.IsNaN(x.ZoneZ) &&
                        !r.FloorList.Any(f => f.InModel && string.Equals(f.Name, x.Floor, StringComparison.OrdinalIgnoreCase))));
                List<LevelBand> model = new List<LevelBand>();
                try { Autodesk.Navisworks.Api.Document doc = Autodesk.Navisworks.Api.Application.ActiveDocument; if (doc != null) model = LevelBand.FromModel(doc); } catch { }
                HashSet<string> seenLv = new HashSet<string>(r.Elements.Where(x => x.ModelFloor != null).Select(x => x.ModelFloor), StringComparer.OrdinalIgnoreCase);
                List<string> empty = model.Where(b => !seenLv.Contains(b.Name) && !r.FloorList.Any(f => string.Equals(f.Name, b.Name, StringComparison.OrdinalIgnoreCase))).Select(b => b.Name).ToList();
                fr.Data("", "Model levels", model.Count);
                if (model.Count == 0) { fr.Data("", "The model has no Grids & Levels: floors are the level names as found, ordered by the height of their elements."); fr.Styles[fr.Styles.Count - 1][1] = XStyle.Warn; }
                if (empty.Count > 0) fr.Data("", "Model levels with no element in this take-off", string.Join(", ", empty));

                // level names in the model data that are not model levels (they need a floor map row)
                var unmatched = r.Elements.Where(x => !string.IsNullOrEmpty(x.FloorNote) && x.FloorNote.Contains("not a model level"))
                                          .GroupBy(x => !string.IsNullOrEmpty(x.Level) && x.FloorSource != FloorResolver.SrcRevit ? x.Level.Trim() : (x.TreeLevel ?? ""), StringComparer.OrdinalIgnoreCase)
                                          .Where(g => g.Key.Length > 0).OrderByDescending(g => g.Count()).ToList();
                if (unmatched.Count > 0)
                {
                    fr.Add(XStyle.Normal);
                    fr.Add(XStyle.Group, "", "Level names not found in the model levels", "", "", "", "", "", "", "", "", "", "", "", "", "");
                    fr.Add(XStyle.Subtitle, "", "These elements were placed by the next rule instead. To read a name as a model level, add a row to the floor map (take-off window › Floor options › Floor map).");
                    fr.Add(XStyle.Header, "", "Name in the model", "Elements", "Counted on", "", "", "", "", "", "", "", "", "", "", "");
                    foreach (var g in unmatched.Take(200))
                    {
                        fr.Data("", g.Key, g.Count(), string.Join(", ", g.Select(x => x.Floor).Distinct(StringComparer.OrdinalIgnoreCase).Take(8)));
                        fr.Styles[fr.Styles.Count - 1][1] = XStyle.Warn;
                    }
                }
            }

            // ---------------------------------------------------------------- level check: zone floor vs model level
            if (r.Elements.Any(x => x.LevelCheck == FloorResolver.CheckDiff))
            {
                XlsxBook.Sheet lc = book.AddSheet("Level check");
                lc.Widths = new double[] { 20, 20, 22, 10, 30, 14, 14, 14, 11 };
                lc.Add(XStyle.Title, "Level check - zone floors against the model levels");
                lc.Add(XStyle.Subtitle, "Elements counted on a floor (between the floor zones) whose own model level (Revit level / tree / height) is on another floor. " +
                                        "Check them: a wrong level in the model, an element hosted on one level and built on another, or a zone at the wrong Z.");
                lc.Add(XStyle.Normal);
                lc.Add(XStyle.Header, "Counted on floor", "Model level", "Model level found by", "Elements", "Categories", "Volume (" + (r.Imperial ? "ft³" : "m³") + ")",
                       "Area (" + (r.Imperial ? "ft²" : "m²") + ")", "Length (" + (r.Imperial ? "ft" : "m") + ")", "Count (EA)");
                lc.FreezeRows = 4;
                lc.FilterRow = 3;
                foreach (var g in r.Elements.Where(x => x.LevelCheck == FloorResolver.CheckDiff)
                                            .GroupBy(x => x.Floor + "\u0001" + x.ModelFloor + "\u0001" + x.ModelFloorSource).OrderByDescending(x => x.Count()))
                {
                    ElementInfo f0 = g.First();
                    List<ElementInfo> gl = g.ToList();
                    lc.Data(f0.Floor, f0.ModelFloor, f0.ModelFloorSource, gl.Count,
                            string.Join(", ", gl.GroupBy(x => x.Category).OrderByDescending(x => x.Count()).Take(5).Select(x => x.Key + " " + x.Count())),
                            SumUnit(gl, r.Imperial ? "ft³" : "m³"), SumUnit(gl, r.Imperial ? "ft²" : "m²"), SumUnit(gl, r.Imperial ? "ft" : "m"), SumUnit(gl, "EA"));
                }
            }

            // ---------------------------------------------------------------- coverage: every element counted exactly once (100 %)
            Dictionary<ElementInfo, double> covered = Coverage(r);
            {
                XlsxBook.Sheet cv = book.AddSheet("Coverage check");
                cv.Widths = new double[] { 14, 34, 22, 60, 10, 8, 14, 14, 14 };
                cv.Add(XStyle.Title, "Coverage check - is every element counted exactly once?");
                cv.Add(XStyle.Subtitle, "Per element: the sum of its parts over all zones / floors / parts. 100 % = counted once. Above 100 % = zones or floor bands overlap " +
                                        "(double counting). Below 100 % = part of it lies outside every zone / floor band (not counted). Counted items (EA) are whole: 100 % when included.");
                cv.Add(XStyle.Normal);
                var per = r.Elements.GroupBy(x => x.Key).Select(g => new { Rows = g.ToList(), Pct = covered[g.First()] }).ToList();
                var over = per.Where(x => x.Pct > 1.005).ToList();
                var under = per.Where(x => x.Pct < 0.995).ToList();
                cv.Add(XStyle.Header, "Check", "", "Elements", "Quantity effect (per unit)");
                cv.Data("Counted once (100 %)", "", per.Count - over.Count - under.Count, "");
                cv.Data("More than 100 %", "zones / floors overlap: double counted", over.Count,
                        string.Join("; ", over.GroupBy(x => x.Rows[0].Unit).Select(g => g.Key + " +" + g.Sum(x => x.Rows[0].FullQty * (x.Pct - 1)).ToString("0.###", CultureInfo.InvariantCulture))));
                if (over.Count > 0) cv.Styles[cv.Styles.Count - 1][2] = XStyle.Warn;
                cv.Data("Less than 100 %", "partly outside every zone / floor band", under.Count,
                        string.Join("; ", under.GroupBy(x => x.Rows[0].Unit).Select(g => g.Key + " -" + g.Sum(x => x.Rows[0].FullQty * (1 - x.Pct)).ToString("0.###", CultureInfo.InvariantCulture))));
                if (under.Count > 0) cv.Styles[cv.Styles.Count - 1][2] = XStyle.Warn;
                // floors between the zones count every element once (top floor first): an overlap is capped there, so it is reported from the shares before the cap
                var capped = per.Where(x => !double.IsNaN(x.Rows[0].RawTotal) && x.Rows[0].RawTotal > SpotterPanel.OverlapLimit).ToList();
                if (per.Any(x => !double.IsNaN(x.Rows[0].RawTotal)))
                {
                    cv.Data("Found by more than one zone", "overlapping zones / touching rule: counted once (the first zone kept it)", capped.Count,
                            string.Join("; ", capped.GroupBy(x => x.Rows[0].Unit).Select(g => g.Key + " +" + g.Sum(x => x.Rows[0].FullQty * (x.Rows[0].RawTotal - 1)).ToString("0.###", CultureInfo.InvariantCulture) + " would have been double counted")));
                    if (capped.Count > 0) cv.Styles[cv.Styles.Count - 1][2] = XStyle.Warn;
                }
                cv.Add(XStyle.Subtitle, "Elements wholly outside every zone are not in this take-off at all: compare the grand totals with a take-off of the whole model " +
                                        "(All Model Selection Sets › a set of everything › Quantities).");
                if (over.Count + under.Count + capped.Count > 0)
                {
                    cv.Add(XStyle.Normal);
                    cv.Add(XStyle.Header, "Element ID", "Element Name", "Category", "Counted in (zone / floor / part: %)", "Total %", "Unit", "Whole element", "Counted", "Difference", "Found by zones %");
                    cv.FilterRow = cv.Rows.Count - 1;
                    foreach (var x in over.OrderByDescending(q => q.Pct).Concat(under.OrderBy(q => q.Pct)).Concat(capped.Where(q => !over.Contains(q) && !under.Contains(q))).Take(20000))
                    {
                        ElementInfo f0 = x.Rows[0];
                        double counted = x.Rows.Sum(q => q.Qty);
                        cv.Data(f0.ElementId, f0.Name, f0.Category,
                                string.Join("; ", x.Rows.Select(q => Takeoff.ZoneOf(q, r) + " / " + q.Floor + (string.IsNullOrEmpty(q.PartName) ? "" : " / " + q.PartName) + ": " +
                                                                      Math.Round((q.Kind == QtyKind.Count ? 1 : q.Share) * 100, 1).ToString(CultureInfo.InvariantCulture) + "%")),
                                Math.Round(x.Pct * 100, 1), f0.Unit, f0.FullQty, counted, counted - f0.FullQty,
                                double.IsNaN(f0.RawTotal) ? null : (object)Math.Round(f0.RawTotal * 100, 1));
                        cv.Styles[cv.Styles.Count - 1][4] = XStyle.WarnNumber;
                        if (!double.IsNaN(f0.RawTotal) && f0.RawTotal > SpotterPanel.OverlapLimit) cv.Styles[cv.Styles.Count - 1][9] = XStyle.WarnNumber;
                    }
                }
            }

            // ---------------------------------------------------------------- one sheet per CSI division
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Take-off", "Summary", "Elements", "By floor", "Split check", "Zone x Floor", "Floors", "Level check", "Coverage check" };
            foreach (var dg in r.Items.GroupBy(i => i.Division ?? "Other").OrderBy(x => x.First().CsiCode, StringComparer.Ordinal))
            {
                if (!st.ExportDivisions) break;
                string name = SheetName(dg.Key, names);
                XlsxBook.Sheet d = book.AddSheet(name);
                d.Widths = widths;
                d.Add(XStyle.Title, dg.Key + " - " + r.Zone);
                d.Add(XStyle.Subtitle, "Model: " + r.Model + "    Date: " + when + "    Items: " + dg.Count() + "    Elements: " + dg.Sum(i => i.Count));
                d.Add(XStyle.Normal);
                d.Add(XStyle.Header, heads);
                d.FreezeRows = 4;
                d.FilterRow = 3;
                WriteItems(d, dg, cols, false);
                int dLast = d.Rows.Count;
                d.Add(XStyle.Normal);
                WriteTotals(d, dg, cols, 5, dLast);
            }

            // ---------------------------------------------------------------- summary by division / section
            XlsxBook.Sheet s = book.AddSheet("Summary");
            s.Widths = new double[] { 46, 11, 40, 8, 10, 14, 14, 14, 10, 12, 9, 12 };
            s.Add(XStyle.Title, "Take-off Summary - " + r.Zone);
            s.Add(XStyle.Subtitle, "Quantities per CSI section and unit. Model: " + r.Model + "    Date: " + when);
            s.Add(XStyle.Normal);
            string v = r.Imperial ? "ft³" : "m³", a = r.Imperial ? "ft²" : "m²", l = r.Imperial ? "ft" : "m";
            s.Add(XStyle.Header, "Division", "CSI Code", "CSI Section", "Items", "Elements", "Volume (" + v + ")", "Area (" + a + ")", "Length (" + l + ")", "Count (EA)",
                  "Elements cut", "Floors", "Without floor");
            s.FreezeRows = 4;
            Dictionary<string, List<ElementInfo>> bySec = r.Elements.GroupBy(x => x.CsiCode + "|" + x.CsiTitle).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var sec in r.Items.GroupBy(i => i.CsiCode + "|" + i.CsiTitle).OrderBy(x => x.Key))
            {
                TakeoffItem f = sec.First();
                List<ElementInfo> se;
                if (!bySec.TryGetValue(sec.Key, out se)) se = new List<ElementInfo>();
                int nf = se.Count(x => x.Floor == FloorResolver.NoLevel);
                s.Data(f.Division, f.CsiCode, f.CsiTitle, sec.Count(), sec.Sum(i => i.Count),
                       Sum(sec, v), Sum(sec, a), Sum(sec, l), Sum(sec, "EA"), sec.Sum(i => i.SplitCount),
                       se.Select(x => x.Floor).Where(x => x != FloorResolver.NoLevel).Distinct(StringComparer.OrdinalIgnoreCase).Count(), nf);
                if (nf > 0) s.Styles[s.Styles.Count - 1][11] = XStyle.Warn;
            }
            s.Add(XStyle.Normal);
            s.Add(XStyle.Subtitle, "Quantities come from the model's Volume / Area / Length properties. Rows marked in Notes used a fallback basis - review them.");

            // ---------------------------------------------------------------- split check: whole zone or part of it
            Dictionary<string, int> forder = r.FloorList.ToDictionary(x => x.Name, x => x.Order, StringComparer.OrdinalIgnoreCase);
            XlsxBook.Sheet sc = book.AddSheet("Split check");
            sc.Widths = new double[] { 28, 18, 16, 7, 11, 11, 11, 16, 18, 11 };
            sc.Add(XStyle.Title, "Split check - " + r.Zone);
            sc.Add(XStyle.Subtitle, "Per zone / floor / part and unit: how many elements are counted whole and how many only partly (cut by the boundary). " +
                                    "Counted % = quantity counted ÷ quantity of the whole elements.");
            sc.Add(XStyle.Normal);
            sc.Add(XStyle.Header, "Zone", FloorHead, "Part", "Unit", "Elements", "Whole", "Cut", "Quantity counted", "Qty of whole elements", "Counted %");
            sc.FreezeRows = 4;
            sc.FilterRow = 3;
            foreach (var zg in r.Elements.GroupBy(x => Takeoff.ZoneOf(x, r) + "\u0001" + x.Floor + "\u0001" + (x.PartName ?? "") + "\u0001" + x.Unit)
                                         .OrderBy(x => Takeoff.ZoneOf(x.First(), r), NaturalComparer.Instance)
                                         .ThenBy(x => { int o; return forder.TryGetValue(x.First().Floor, out o) ? o : int.MaxValue; })
                                         .ThenBy(x => x.First().PartName ?? "", NaturalComparer.Instance).ThenBy(x => x.First().Unit))
            {
                ElementInfo f0 = zg.First();
                double cq = zg.Sum(x => x.Qty), wq = zg.Sum(x => x.FullQty);
                int cut = zg.Count(x => x.Share < 0.999);
                sc.Data(Takeoff.ZoneOf(f0, r), f0.Floor, f0.PartName ?? "", f0.Unit, zg.Count(), zg.Count() - cut, cut, cq, wq, wq > 0 ? Math.Round(cq / wq * 100, 1) : 100.0);
                if (f0.Floor == FloorResolver.NoLevel) sc.Styles[sc.Styles.Count - 1][1] = XStyle.Warn;
            }

            // ---------------------------------------------------------------- element detail (Full / Compact / CSV file / None)
            string mode = st.ExportElements ?? "Compact";
            bool raw = mode == "Full";
            XlsxBook.Sheet e = mode == "None" || mode == "CSV" ? new XlsxBook.Sheet { Name = "Elements" } : book.AddSheet("Elements");
            e.Widths = new double[] { 18, 16, 18, 30, 14, 16, 12, 30, 20, 26, 26, 20, 12, 11, 30, 12, 12, 12, 11, 7, 9, 9, 13, 11, 18, 18, 11, 11, 11, 18, 14, 36, 40 };
            e.Add(XStyle.Header, "Zone", FloorHead, "Floor found by", "Floor detail", "Part", "Selection Set", "Element ID", "Element Name", "Category", "Family", "Type",
                  "Material", "Assembly Code", "CSI Code", "CSI Section", "Volume (" + v + ")", "Area (" + a + ")", "Length (" + l + ")", "Qty Used", "Unit",
                  "Inside %", "Whole / Part", "Qty whole element", "Counted in total %", "Revit Level (property)", "Model tree level / layer",
                  "Bottom Z (" + units + ")", "Top Z (" + units + ")", "Centre Z (" + units + ")",
                  "Model level (check)", "Level check", "Notes", "Raw property values");
            e.FreezeRows = 1;
            e.FilterRow = 0;
            // streamed while saving (hundreds of thousands of elements); Excel holds at most 1 048 575 of them
            e.StreamCount = r.Elements.Count;
            e.StreamCols = raw ? 33 : 32;
            if (!raw)
            {
                // Compact / CSV: no raw property values (the longest text of the sheet)
                e.Widths = e.Widths.Take(32).ToArray();
                object[] h = e.Rows[0];
                e.Rows[0] = h.Take(32).ToArray();
                e.Styles[0] = e.Styles[0].Take(32).ToArray();
            }
            e.Stream = r.Elements.Select(x => new { x, z = Takeoff.ZoneOf(x, r) })
                .OrderBy(p => p.z, NaturalComparer.Instance)
                .ThenBy(p => { int o; return forder.TryGetValue(p.x.Floor ?? "", out o) ? o : int.MaxValue; })
                .ThenBy(p => p.x.CsiCode, StringComparer.Ordinal).ThenBy(p => p.x.Category)
                .Select(p => new object[]
                {
                    p.z, p.x.Floor ?? "", p.x.FloorSource ?? "", p.x.FloorNote ?? "", p.x.PartName ?? "", p.x.SetName ?? "",
                    p.x.ElementId, p.x.Name, p.x.Category, p.x.Family, p.x.Type, p.x.Material, p.x.AssemblyCode, p.x.CsiCode, p.x.CsiTitle,
                    Conv(p.x.Volume, 3, r.Imperial), Conv(p.x.Area, 2, r.Imperial), Conv(p.x.Length, 1, r.Imperial),
                    p.x.Qty, p.x.Unit, Math.Round(p.x.Share * 100, 1), p.x.Share < 0.999 ? "Part" : "Whole", p.x.FullQty, Math.Round(covered[p.x] * 100, 1),
                    p.x.Level ?? "", p.x.TreeLevel ?? "", RepZ(p.x.ZBottom), RepZ(p.x.ZTop),
                    double.IsNaN(p.x.ZBottom) ? null : RepZ((p.x.ZBottom + p.x.ZTop) / 2),
                    p.x.ModelFloor ?? "", p.x.LevelCheck ?? "",
                    p.x.Note ?? "", Short(p.x.RawNote, 250)
                }.Take(raw ? 33 : 32).ToArray());
            if (mode == "CSV")
            {
                string csv = Path.Combine(Path.GetDirectoryName(file) ?? "", Path.GetFileNameWithoutExtension(file) + "_Elements.csv");
                WriteCsv(csv, e.Rows[0], e.Stream);
                Log.Info("take-off export: Elements written to " + csv);
            }
            if (r.Elements.Count >= XlsxBook.MaxRows)
                Log.Info("take-off export: " + r.Elements.Count + " elements, the Elements sheet keeps the first " + (XlsxBook.MaxRows - 1) + " (Excel limit)");
            bool elSheet = (mode == "Full" || mode == "Compact") && r.Elements.Count < XlsxBook.MaxRows;
            XlsxBook.Sheet checks = ChecksSheet(r, cols, byFloorLast, byFloorTotalCol, zoneFloorTotal, elSheet, covered, fchecks, fwarn);
            book.Sheets.Insert(Math.Min(1, book.Sheets.Count), checks);
            book.Save(file);
        }

        /// <summary>
        /// Checks: formulas that tie the sheets together (they recalculate when the sheets are edited).
        /// Per unit: Take-off = By floor = Zone x Floor = Elements; coverage counts; the floor bands with their height.
        /// </summary>
        /// <summary>A floor band after the take-off: does it hold its own elements?</summary>
        class FloorCheck
        {
            public FloorBand Band;
            public double Ffl = double.NaN, MedianBottom = double.NaN, DeltaM = double.NaN, OtherPct;
            public int Elements, Checked, Other;
            public string Status;
        }

        static List<FloorCheck> FloorChecks(TakeoffResult r)
        {
            double mr = SpotterState.MetersPer(SpotterState.UnitsName);
            if (mr <= 0) mr = 1;
            List<LevelBand> mlv = new List<LevelBand>();
            try { Autodesk.Navisworks.Api.Document d0 = Autodesk.Navisworks.Api.Application.ActiveDocument; if (d0 != null) mlv = LevelBand.FromModel(d0); } catch { }
            List<FloorCheck> l = new List<FloorCheck>();
            foreach (var g in r.Elements.Where(x => !double.IsNaN(x.BandMin)).GroupBy(x => x.Floor ?? "", StringComparer.OrdinalIgnoreCase))
            {
                List<double> zz = g.Where(x => !double.IsNaN(x.ZoneZ)).Select(x => x.ZoneZ).ToList();
                FloorBand b = new FloorBand
                {
                    Floor = g.Key, Zones = g.Select(x => Takeoff.ZoneOf(x, r)).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                    From = g.Min(x => x.BandMin), To = g.Max(x => x.BandMax),
                    Level = zz.Count > 0 ? zz.Min() : g.Min(x => x.BandMin),
                    ZoneZMin = zz.Count > 0 ? zz.Min() : double.NaN, ZoneZMax = zz.Count > 0 ? zz.Max() : double.NaN
                };
                FloorCheck f = new FloorCheck { Band = b, Elements = g.Count() };
                // the floor's FFL: the band bottom (top mode: the floor below's Z), or its own Z for an open lowest floor in bottom mode
                f.Ffl = !b.OpenBelow ? b.From : (!b.OpenAbove && Math.Abs(b.Level - b.To) < 1e-6 ? double.NaN : b.Level);
                List<double> bz = g.Where(x => !double.IsNaN(x.ZBottom)).Select(x => x.ZBottom).ToList();
                if (bz.Count > 0) { bz.Sort(); f.MedianBottom = bz[bz.Count / 2]; }
                // Δ per element to the level of its own zone's band (zones of one floor can sit at other heights: plots), then the median
                List<double> dz = new List<double>();
                foreach (ElementInfo x in g)
                {
                    if (double.IsNaN(x.ZBottom)) continue;
                    double ffl = x.BandMin > -ZoneDef.Far / 2 ? x.BandMin : (!double.IsNaN(x.ZoneZ) && !(x.BandMax < ZoneDef.Far / 2 && Math.Abs(x.ZoneZ - x.BandMax) < 1e-6) ? x.ZoneZ : double.NaN);
                    if (!double.IsNaN(ffl)) dz.Add((x.ZBottom - ffl) * mr);
                }
                if (dz.Count > 0) { dz.Sort(); f.DeltaM = dz[dz.Count / 2]; }
                f.Checked = g.Count(x => x.LevelCheck == FloorResolver.CheckOk || x.LevelCheck == FloorResolver.CheckDiff);
                f.Other = g.Count(x => x.LevelCheck == FloorResolver.CheckDiff);
                f.OtherPct = f.Checked > 0 ? Math.Round(100.0 * f.Other / f.Checked, 1) : 0;
                f.Status = FloorBand.Status(f.DeltaM, f.OtherPct);
                l.Add(f);
            }
            l = l.OrderBy(x => x.Band.Level).ToList();
            FloorBand.Validate(l.Select(x => x.Band).ToList(), mr, mlv);
            return l;
        }

        static bool IsArch(string cat)
        {
            string k = (cat ?? "").ToLowerInvariant();
            return !k.Contains("structural") && System.Text.RegularExpressions.Regex.IsMatch(k, @"\bwalls?\b|door|window|ceiling|curtain|\bfloors?\b|\broofs?\b|stair|railing|casework");
        }

        /// <summary>A take-off with (almost) no architectural element: the AR model is missing (only structure / MEP loaded).</summary>
        static string ArchWarning(TakeoffResult r)
        {
            if (r.Elements.Count < 50) return null;
            int arch = r.Elements.Count(x => IsArch(x.Category));
            if (arch * 100 >= r.Elements.Count * 2) return null;
            return "MODEL SCOPE: only " + arch + " of " + r.Elements.Count + " elements are architectural (walls, doors, windows, ceilings, floors). " +
                   "Check part 4: an AR / ID model with 0 elements is hidden (Skip hidden), placed in other coordinates (outside the zones), or not loaded.";
        }

        static string FloorWarning(List<FloorCheck> l)
        {
            List<FloorCheck> bad = l.Where(x => x.Status != "OK").ToList();
            if (bad.Count == 0) return null;
            CultureInfo ci = CultureInfo.InvariantCulture;
            return "FLOOR CHECK: " + string.Join(";  ", bad.Select(x => x.Status + " " + x.Band.Floor + " (" +
                   (double.IsNaN(x.DeltaM) ? "" : "elements' median bottom " + x.DeltaM.ToString("+0.0;-0.0", ci) + " m from the floor level, ") +
                   x.OtherPct.ToString("0.#", ci) + " % on another model level)")) +
                   ".  Do not use these floors: fix the zone Z (sheet Checks, part 3).";
        }

        static XlsxBook.Sheet ChecksSheet(TakeoffResult r, List<Col> cols, int byFloorLast, int byFloorTotalCol, Dictionary<string, string> zoneFloorTotal,
                                          bool elSheet, Dictionary<ElementInfo, double> covered, List<FloorCheck> fchecks, string fwarn)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            XlsxBook.Sheet c = new XlsxBook.Sheet { Name = "Checks" };
            c.Widths = new double[] { 34, 16, 16, 16, 16, 16, 12, 14, 14, 14, 12, 12, 60 };
            c.Add(XStyle.Title, "Checks - tracking the quantities across the sheets - " + r.Zone);
            c.Add(XStyle.Subtitle, "Every value here is a formula on the other sheets: edit a quantity and the checks follow. OK = the sheets agree, CHECK = look at it.");
            if (fwarn != null) c.Add(XStyle.Warn, fwarn); else c.Add(XStyle.Normal);

            // 1. totals per unit in every sheet
            string to = XlsxBook.SheetRef("Take-off"), bf = XlsxBook.SheetRef("By floor"), el = XlsxBook.SheetRef("Elements");
            int ui = cols.FindIndex(x => x.Tot == "unit"), qi = cols.FindIndex(x => x.Tot == "qty"), pi = cols.FindIndex(x => x.Tot == "pct");
            string uc = XlsxBook.ColName(ui), qc = XlsxBook.ColName(qi);
            c.Add(XStyle.Group, "1. Total per unit in each sheet", "", "", "", "", "", "", "");
            c.Add(XStyle.Header, "Unit", "Take-off", "By floor", "Zone x Floor", "Elements", "Largest difference", "Status", "What it means");
            int first = c.Rows.Count + 1;
            foreach (var u in r.Items.GroupBy(i => i.Unit).OrderBy(x => x.Key))
            {
                int rn = c.Rows.Count + 1;
                double q = u.Sum(i => i.Quantity);
                string lit = XlsxBook.Lit(u.Key);
                object b = byFloorTotalCol >= 0
                    ? (object)new XlsxBook.F("SUMIF(" + bf + "$D$5:$D$" + byFloorLast + "," + lit + "," + bf + XlsxBook.ColName(byFloorTotalCol) + "$5:" + XlsxBook.ColName(byFloorTotalCol) + "$" + byFloorLast + ")", q)
                    : "-";
                string zt;
                object z = zoneFloorTotal.TryGetValue(u.Key, out zt) ? (object)new XlsxBook.F(zt, q) : "-";
                object e = elSheet ? (object)new XlsxBook.F("SUMIF(" + el + "$T:$T," + lit + "," + el + "$S:$S)", q) : "-";
                List<string> diffs = new List<string>();
                if (b is XlsxBook.F) diffs.Add("ABS(B" + rn + "-C" + rn + ")");
                if (z is XlsxBook.F) diffs.Add("ABS(B" + rn + "-D" + rn + ")");
                if (e is XlsxBook.F) diffs.Add("ABS(B" + rn + "-E" + rn + ")");
                object d = diffs.Count > 0 ? (object)new XlsxBook.F("MAX(" + string.Join(",", diffs) + ")", 0.0) : 0.0;
                c.Data(u.Key, new XlsxBook.F("SUMIF(" + to + "$" + uc + ":$" + uc + "," + lit + "," + to + "$" + qc + ":$" + qc + ")", q), b, z, e, d,
                       new XlsxBook.F("IF(F" + rn + "<=0.001*MAX(1,ABS(B" + rn + ")),\"OK\",\"CHECK\")", "OK"),
                       "All sheets must give the same total. A difference = a row edited / deleted in one sheet, or elements over Excel's row limit.");
            }

            // 2. coverage and floors
            c.Add(XStyle.Normal);
            c.Add(XStyle.Group, "2. Counting checks", "", "", "", "", "", "", "");
            c.Add(XStyle.Header, "Check", "Value", "", "", "", "", "Status", "What it means");
            if (elSheet)
            {
                int over = r.Elements.Count(x => covered[x] > 1.005), under = r.Elements.Count(x => covered[x] < 0.995);
                int rn = c.Rows.Count + 1;
                c.Data("Element rows counted more than 100 %", new XlsxBook.F("COUNTIF(" + el + "$X:$X,\">100.5\")", over), "", "", "", "",
                       new XlsxBook.F("IF(B" + rn + "=0,\"OK\",\"CHECK\")", over == 0 ? "OK" : "CHECK"), "Zones / floor bands overlap: double counting (sheet Coverage check).");
                rn++;
                c.Data("Element rows counted less than 100 %", new XlsxBook.F("COUNTIF(" + el + "$X:$X,\"<99.5\")", under), "", "", "", "",
                       new XlsxBook.F("IF(B" + rn + "=0,\"OK\",\"CHECK\")", under == 0 ? "OK" : "CHECK"), "Part of the element is outside every zone / floor band.");
                rn++;
                int capN = r.Elements.Where(x => !double.IsNaN(x.RawTotal) && x.RawTotal > SpotterPanel.OverlapLimit).Select(x => x.Key).Distinct().Count();
                if (r.Elements.Any(x => !double.IsNaN(x.RawTotal)))
                {
                    c.Data("Elements found by more than one zone (counted once)", capN, "", "", "", "", capN == 0 ? "OK" : "CHECK",
                           "Overlapping zones or the touching rule: the first zone (top floor first) kept them. Check the zone outlines (sheet Coverage check, set 00 Checks / Overlap).");
                    rn++;
                }
                int nf = r.Elements.Count(x => x.Floor == FloorResolver.NoLevel);
                c.Data("Element rows without a floor", new XlsxBook.F("COUNTIF(" + el + "$B:$B," + XlsxBook.Lit(FloorResolver.NoLevel) + ")", nf), "", "", "", "",
                       new XlsxBook.F("IF(B" + rn + "=0,\"OK\",\"CHECK\")", nf == 0 ? "OK" : "CHECK"), "Not placed on any floor.");
                rn++;
                int dif = r.Elements.Count(x => x.LevelCheck == FloorResolver.CheckDiff);
                c.Data("Element rows whose model level is another floor", new XlsxBook.F("COUNTIF(" + el + "$AE:$AE," + XlsxBook.Lit(FloorResolver.CheckDiff) + ")", dif), "", "", "", "",
                       new XlsxBook.F("IF(B" + rn + "=0,\"OK\",\"CHECK\")", dif == 0 ? "OK" : "CHECK"), "Floors between the zones: the zone Z and the model level disagree (sheet Level check).");
            }
            else c.Data("Element rows", "the Elements sheet is not in this workbook (Export options), so these checks are left out");
            if (pi >= 0)
            {
                int rn = c.Rows.Count + 1;
                int part = r.Items.Count(i => i.CountedPct < 99.95);
                c.Data("Take-off items counted only in part (< 100 %)", new XlsxBook.F("COUNTIF(" + to + "$" + XlsxBook.ColName(pi) + ":$" + XlsxBook.ColName(pi) + ",\"<100\")", part), "", "", "", "",
                       "info", "Items with elements cut by a zone / floor boundary (Counted % column).");
            }

            // 3. floor bands (floors between the zones) and whether each floor holds its own elements
            if (fchecks.Count > 0)
            {
                double mo = SpotterState.MetersPer(SpotterState.OutputUnitName);
                if (mo <= 0) mo = 1;
                double lo = 2 / mo, hi = 10 / mo;
                c.Add(XStyle.Normal);
                c.Add(XStyle.Group, "3. Floor bands (floors between the zones)", "", "", "", "", "", "", "", "", "", "", "", "");
                c.Add(XStyle.Subtitle, "Each floor counts what lies between From Z and To Z (" + SpotterState.OutputUnitName + "). Band: one storey (2 … 10 m). " +
                                       "Floor: FAILED when the elements' median bottom Z is more than 2 m from the floor level (FFL) or over 50 % of them are on another model level; " +
                                       "SUSPECT over 10 %. Elevations are in the elements' coordinates (model levels shifted to them when needed).");
                c.Add(XStyle.Header, "Floor", "Zone Z", "From Z", "To Z", "Height", "Zones", "Band", "FFL", "Median element bottom Z", "Δ element - its FFL (m, median)",
                      "% on another model level", "Floor status", "Notes");
                foreach (FloorCheck f in fchecks)
                {
                    FloorBand b = f.Band;
                    int rn = c.Rows.Count + 1;
                    Func<double, object> outz = v => double.IsNaN(v) ? (object)"-" : SpotterState.Out(new V3(0, 0, v)).Z;
                    object from = b.OpenBelow ? (object)"below all" : outz(b.From);
                    object top = b.OpenAbove ? (object)"above all" : outz(b.To);
                    object h = b.OpenBelow || b.OpenAbove ? (object)"open"
                        : new XlsxBook.F("D" + rn + "-C" + rn, SpotterState.Out(new V3(0, 0, b.To)).Z - SpotterState.Out(new V3(0, 0, b.From)).Z);
                    object st = h is XlsxBook.F
                        ? (object)new XlsxBook.F("IF(OR(E" + rn + "<" + lo.ToString("0.######", ci) + ",E" + rn + ">" + hi.ToString("0.######", ci) + "),\"CHECK\",\"OK\")", "OK")
                        : "open";
                    object delta = double.IsNaN(f.DeltaM) ? (object)"-" : (object)Math.Round(f.DeltaM, 2);   // median of each element to its own zone level
                    object status = new XlsxBook.F("IF(OR(IF(ISNUMBER(J" + rn + "),ABS(J" + rn + "),0)>2,K" + rn + ">50),\"FAILED\",IF(K" + rn + ">10,\"SUSPECT\",\"OK\"))", f.Status);
                    string notes = b.Check + (f.Checked == 0 ? (b.Check.Length > 0 ? "; " : "") + "no element has a model level to compare" : "");
                    c.Data(b.Floor, double.IsNaN(b.ZoneZMin) ? null : outz(b.Level), from, top, h, b.Zones, st, outz(f.Ffl), outz(f.MedianBottom), delta, f.OtherPct, status, notes);
                    XStyle[] rs = c.Styles[c.Styles.Count - 1];
                    if (notes.Length > 0) rs[12] = XStyle.Warn;
                    if (f.Status != "OK") { rs[0] = XStyle.Warn; rs[11] = XStyle.Warn; }
                }
            }

            // 4. where the elements come from: a model with nothing (e.g. the architectural one) is a scope problem, not a floor problem
            {
                c.Add(XStyle.Normal);
                c.Add(XStyle.Group, "4. Elements by source model", "", "", "", "", "", "", "", "", "", "", "", "");
                c.Add(XStyle.Header, "Model", "Counted", "Main categories", "In the file", "", "", "Status", "", "", "", "", "", "What it means");
                List<string> models = new List<string>();
                try
                {
                    Autodesk.Navisworks.Api.Document d0 = Autodesk.Navisworks.Api.Application.ActiveDocument;
                    if (d0 != null)
                        foreach (Autodesk.Navisworks.Api.Model m in d0.Models)
                        {
                            // an NWD with appended files: one row per file (AR / ID / ST …), not one for the whole NWD
                            List<string> files = m.RootItem == null ? new List<string>() : m.RootItem.Children.Where(ZoneSelector.IsFileNode).Select(x => x.DisplayName).ToList();
                            if (files.Count > 0) models.AddRange(files);
                            else models.Add(string.IsNullOrEmpty(m.FileName) ? (m.RootItem != null ? m.RootItem.DisplayName : "?") : Path.GetFileName(m.FileName));
                        }
                }
                catch { }
                var by = r.Elements.GroupBy(x => x.SourceModel ?? "(not known: run again)", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
                foreach (string m in models.Concat(by.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    List<ElementInfo> on;
                    by.TryGetValue(m, out on);
                    int n = on == null ? 0 : on.Count;
                    ZoneSelector.SubModel sub = ZoneSelector.SubModels.FirstOrDefault(x => string.Equals(x.Name, m, StringComparison.OrdinalIgnoreCase));
                    if (sub != null && sub.Excluded && n == 0)
                    {
                        c.Data(m, 0, "", "-", "", "", "info", "", "", "", "", "", "Left out by choice (Files to include, before the run): not read, not counted.");
                        continue;
                    }
                    bool hid = sub != null && sub.Hidden;
                    bool hidParts = sub != null && sub.HiddenNodes > 0;
                    c.Data(m, n, on == null ? "" : string.Join(", ", on.GroupBy(x => x.Category).OrderByDescending(x => x.Count()).Take(6).Select(x => x.Key + " " + x.Count())),
                           sub != null ? (object)sub.Found : "", "", "", n == 0 || hidParts ? "CHECK" : "OK", "", "", "", "", "",
                           n == 0 ? (hid ? "HIDDEN in Navisworks: left out (Skip hidden). Unhide it (Selection Tree) and run again."
                                         : hidParts ? "Everything found in this file is hidden: left out (Skip hidden). Unhide it (Selection Tree › Unhide All) and run again, or answer Yes to the hidden-elements question."
                                         : "No element of this file in the zones: outside the zones / bands (other coordinates?), or hidden parts.")
                                  : hidParts ? sub.HiddenNodes + " hidden part(s) of this file were skipped (Skip hidden): unhide them and run again, or answer Yes to the hidden-elements question." : "");
                    if (n == 0 || hidParts) { c.Styles[c.Styles.Count - 1][0] = XStyle.Warn; c.Styles[c.Styles.Count - 1][6] = XStyle.Warn; }
                }
                // reconciliation: everything the tool saw against everything the zones counted
                int seenAll = ZoneSelector.IndexCount;
                int counted = r.Elements.Select(x => x.Key).Distinct().Count();
                if (seenAll > 0)
                {
                    int hid = ZoneSelector.HiddenOutLast;
                    c.Data("ALL FILES - elements the tool saw / counted in the zones", counted, "", seenAll, "", "", hid > 0 ? "CHECK" : counted >= seenAll ? "OK" : "info", "", "", "", "", "",
                           "Saw " + seenAll + ", counted " + counted + ". The rest lies outside every zone / floor band: set ZZ_Zones › 00 Checks › Not counted shows them on the model." +
                           (hid > 0 ? "  " + hid.ToString("#,0") + " HIDDEN elements were LEFT OUT (Skip hidden): unhide them (Selection Tree › Unhide All) and run again, or answer Yes to the hidden-elements question." : ""));
                    c.Styles[c.Styles.Count - 1][0] = XStyle.Group;
                    if (hid > 0) c.Styles[c.Styles.Count - 1][6] = XStyle.Warn;
                }
                // finishes / masonry / doors come from the architectural model: none of them = the AR model is not in the run
                string arw = ArchWarning(r);
                int arch = r.Elements.Count(x => IsArch(x.Category));
                c.Data("Architectural elements (walls, doors, windows, ceilings, floors, roofs, stairs)", arch, "", "", "", "", arw == null ? "OK" : "CHECK", "", "", "", "", "",
                       arw ?? "");
                if (arw != null) { c.Styles[c.Styles.Count - 1][0] = XStyle.Warn; c.Styles[c.Styles.Count - 1][6] = XStyle.Warn; c.Styles[c.Styles.Count - 1][12] = XStyle.Warn; }
            }
            c.FreezeRows = 1;
            return c;
        }

        /// <summary>Per element row: the total share of its element over all rows (EA = 1 per row it is counted in).</summary>
        public static Dictionary<ElementInfo, double> Coverage(TakeoffResult r)
        {
            Dictionary<ElementInfo, double> d = new Dictionary<ElementInfo, double>();
            foreach (var g in r.Elements.GroupBy(x => x.Key))
            {
                double sum = g.Sum(x => x.Kind == QtyKind.Count ? 1 : x.Share);
                foreach (ElementInfo x in g) d[x] = sum;
            }
            return d;
        }

        /// <summary>Elements as a CSV file (UTF-8, opens in Excel / Power BI / Power Query; no row limit).</summary>
        static void WriteCsv(string file, object[] header, IEnumerable<object[]> rows)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            Func<object, string> cell = delegate(object v)
            {
                if (v == null) return "";
                if (v is double) { double d = (double)v; return double.IsNaN(d) || double.IsInfinity(d) ? "" : d.ToString("0.#########", ci); }
                if (v is int) return ((int)v).ToString(ci);
                string s = v.ToString();
                return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
            };
            using (StreamWriter w = new StreamWriter(file, false, new UTF8Encoding(true), 1 << 16))
            {
                w.WriteLine(string.Join(",", header.Select(cell)));
                int n = 0;
                foreach (object[] r in rows)
                {
                    w.WriteLine(string.Join(",", r.Select(cell)));
                    if ((++n & 1023) == 0 && XlsxBook.Progress != null) XlsxBook.Progress("Writing the Elements CSV: " + n.ToString("#,0") + " rows…", -1);
                }
            }
        }

        static string Fmt(object v)
        {
            return v is double ? ((double)v).ToString("0.###", CultureInfo.InvariantCulture) : "";
        }

        static object SumUnit(List<ElementInfo> els, string unit)
        {
            List<ElementInfo> m = els.Where(x => x.Unit == unit).ToList();
            if (m.Count == 0) return null;
            return m.Sum(x => x.Qty);
        }

        static string Short(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        /// <summary>Excel sheet name: max 31 characters, none of : \ / ? * [ ], unique.</summary>
        static string SheetName(string raw, HashSet<string> used)
        {
            StringBuilder b = new StringBuilder();
            foreach (char c in raw ?? "") b.Append(":\\/?*[]".IndexOf(c) >= 0 ? '-' : c);
            string s = b.ToString().Trim().Trim('\'');
            if (s.Length == 0) s = "Division";
            if (s.Length > 31) s = s.Substring(0, 31).Trim();
            string n = s;
            for (int k = 2; used.Contains(n); k++) n = (s.Length > 27 ? s.Substring(0, 27) : s) + " (" + k + ")";
            used.Add(n);
            return n;
        }

        static object Sum(IEnumerable<TakeoffItem> items, string unit)
        {
            List<TakeoffItem> m = items.Where(i => i.Unit == unit).ToList();
            if (m.Count == 0) return null;
            return m.Sum(i => i.Quantity);
        }

        static object Conv(double si, int power, bool imperial)
        {
            if (double.IsNaN(si)) return null;
            return imperial ? si / Math.Pow(0.3048, power) : si;
        }
    }

    /// <summary>Shows the itemized take-off of one zone with export.</summary>
    public class TakeoffForm : Form
    {
        readonly TakeoffResult result;
        readonly Theme t;
        const string All = "(all)";
        DataGridView grid;
        ComboBox cmbZone, cmbFloor;
        TextBox txtFind;
        CheckBox cbSplit;
        Label sub, shown;
        TabPage pFloors, pRegister;
        bool floorsBuilt, registerBuilt;

        public TakeoffForm(TakeoffResult r, Theme theme)
        {
            result = r;
            t = theme ?? Themes.Get("light");
            System.Windows.Forms.Cursor old0 = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            try { FloorResolver.Ensure(r); }
            catch (Exception ex) { Log.Error("floors", ex); }
            finally { System.Windows.Forms.Cursor.Current = old0; }

            Text = "Zone Take-off - " + r.Zone;
            Size = new Size(Themes.FitWidth(1280), Themes.FitHeight(700));
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Segoe UI", 9f);
            BackColor = t.Bg;
            ForeColor = t.Text;
            ShowInTaskbar = true;
            KeyPreview = true;

            Panel head = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = t.HeaderBg, Padding = new Padding(12, 8, 12, 6) };
            Label title = new Label { Text = "ZONE TAKE-OFF  ·  " + r.Zone, AutoSize = true, Location = new Point(12, 8), ForeColor = t.HeaderText, Font = new Font("Segoe UI Semibold", 12.5f) };
            sub = new Label { AutoSize = true, Location = new Point(14, 36), ForeColor = t.HeaderText };
            Label sig = new Label { Text = "@MEmad", AutoSize = true, ForeColor = t.Accent == t.HeaderBg ? t.HeaderText : t.Accent, Anchor = AnchorStyles.Top | AnchorStyles.Right, Font = new Font("Segoe UI Semibold", 9f) };
            head.Controls.Add(title); head.Controls.Add(sub); head.Controls.Add(sig);
            head.Resize += delegate { sig.Location = new Point(head.Width - sig.Width - 12, 10); };

            // ---------------------------------------------------------------- filter strip: zone · floor · find · options
            FlowLayoutPanel filt = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 38, Padding = new Padding(8, 6, 8, 2), BackColor = t.Surface2, WrapContents = false };
            cmbZone = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210, FlatStyle = FlatStyle.Flat, BackColor = t.Surface, ForeColor = t.Text };
            cmbFloor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, FlatStyle = FlatStyle.Flat, BackColor = t.Surface, ForeColor = t.Text };
            txtFind = new TextBox { Width = 180, BorderStyle = BorderStyle.FixedSingle, BackColor = t.Surface, ForeColor = t.Text };
            cbSplit = new CheckBox { Text = "One line per floor", AutoSize = true, Checked = SpotterState.Settings.SplitItemsByFloor, ForeColor = t.Text, Margin = new Padding(12, 5, 4, 0) };
            Button opts = Btn("Floor options…", false);
            shown = new Label { AutoSize = true, ForeColor = t.Muted, Margin = new Padding(10, 6, 0, 0) };
            ToolTip tip = new ToolTip();
            tip.SetToolTip(cmbZone, "Show one zone only (also the By floor tab)");
            tip.SetToolTip(cmbFloor, "Show one floor / level only");
            tip.SetToolTip(txtFind, "Find: CSI code, section, description, category, material… (several words = all must match)");
            tip.SetToolTip(cbSplit, "Ticked: one take-off line per zone and floor. Unticked: one line per zone, the floor reads 'Mixed (n floors)'.");
            tip.SetToolTip(opts, "How an element's floor is found: level property / model tree / height, slab rule, floor map");
            filt.Controls.Add(Cap("Zone")); filt.Controls.Add(cmbZone);
            filt.Controls.Add(Cap("Floor")); filt.Controls.Add(cmbFloor);
            filt.Controls.Add(Cap("Find")); filt.Controls.Add(txtFind);
            filt.Controls.Add(cbSplit); filt.Controls.Add(opts); filt.Controls.Add(shown);

            grid = NewGrid(DataGridViewSelectionMode.FullRowSelect, DataGridViewAutoSizeColumnsMode.Fill);
            string[] heads = { "No.", "Zone", "Floor / Level", "CSI Code", "CSI Section", "Item Description", "Unit", "Quantity", "Count", "Cut", "Counted %", "Floor found by", "Category", "Material", "Notes", "Ref." };
            int[] weights = { 30, 90, 85, 55, 130, 190, 35, 65, 40, 35, 55, 110, 85, 85, 130, 110 };
            for (int i = 0; i < heads.Length; i++) grid.Columns.Add("c" + i, heads[i]);
            for (int i = 0; i < heads.Length; i++) { grid.Columns[i].FillWeight = weights[i]; grid.Columns[i].SortMode = DataGridViewColumnSortMode.NotSortable; }
            grid.Columns[7].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;

            FlowLayoutPanel bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8, 6, 8, 6), BackColor = t.Bg };
            Button close = Btn("Close", false);
            close.Click += delegate { Close(); };
            Button xl = Btn("Export Excel", true);
            xl.Click += delegate { ExportExcel(); };
            Button cat = Btn("Edit CSI catalog", false);
            cat.Click += delegate { OpenCatalog(); };
            Button dxf = Btn("Export DXF (shared coords)", false);
            dxf.Click += delegate { ExportDxf(this, result, t); };
            Button outl = Btn("Outlines → AutoCAD", false);
            outl.Click += delegate { ExportOutlines(); };
            // what goes in the Excel file, always in sight next to Export Excel (remembered)
            SpotterSettings ss = SpotterState.Settings;
            CheckBox cbDiv = new CheckBox { Text = "Sheets per CSI division", AutoSize = true, Checked = ss.ExportDivisions, ForeColor = t.Text, Margin = new Padding(10, 6, 4, 0) };
            cbDiv.CheckedChanged += delegate { ss.ExportDivisions = cbDiv.Checked; ss.Save(); };
            ComboBox cmbEl = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190, Margin = new Padding(4, 4, 4, 0), BackColor = t.Surface, ForeColor = t.Text };
            string[] modes = { "Full", "Compact", "CSV", "None" };
            string[] labels = { "Elements: full (all)", "Elements: compact", "Elements: separate CSV", "Elements: none" };
            cmbEl.Items.AddRange(labels);
            cmbEl.SelectedIndex = Math.Max(0, Array.IndexOf(modes, ss.ExportElements ?? "Compact"));
            cmbEl.SelectedIndexChanged += delegate { ss.ExportElements = modes[Math.Max(0, cmbEl.SelectedIndex)]; ss.Save(); };
            ToolTip tt = new ToolTip();
            tt.SetToolTip(cmbEl, "Elements sheet: full = every element with the raw property values · compact = every element without them (recommended) · CSV = a separate file next to the workbook · none = summary sheets only");
            tt.SetToolTip(cbDiv, "Add one sheet per CSI division (03 Concrete, 04 Masonry, 09 Finishes…), each with its own totals");
            bar.Controls.Add(close); bar.Controls.Add(xl); bar.Controls.Add(cbDiv); bar.Controls.Add(cmbEl); bar.Controls.Add(dxf); bar.Controls.Add(outl); bar.Controls.Add(cat);
            tt.SetToolTip(outl, "Rooms / floors / ceilings (or the Navisworks selection) as closed polylines for AutoCAD: width, layer per floor, elevation, height, and the room name / number / area in the hyperlink");

            // tabs: the itemized list, the same items with one column per floor, and the floors register
            TabControl tabs = new TabControl { Dock = DockStyle.Fill, Font = new Font("Segoe UI Semibold", 9f), Padding = new Point(14, 4) };
            TabPage pItems = new TabPage("Items (CSI)") { BackColor = t.Surface };
            pFloors = new TabPage("By floor") { BackColor = t.Surface };
            pRegister = new TabPage("Floors (how found)") { BackColor = t.Surface };
            pItems.Controls.Add(grid);
            tabs.TabPages.Add(pItems);
            tabs.TabPages.Add(pFloors);
            tabs.TabPages.Add(pRegister);
            Themes.StyleTabs(tabs, t);
            Shown += delegate { grid.ClearSelection(); try { grid.CurrentCell = null; } catch { } };   // nothing highlighted when it opens
            tabs.SelectedIndexChanged += delegate { BuildLazyTab(tabs.SelectedTab); };

            FillCombos();
            FillGrid();
            cmbZone.SelectedIndexChanged += delegate { FillGrid(); floorsBuilt = false; BuildLazyTab(tabs.SelectedTab); };
            cmbFloor.SelectedIndexChanged += delegate { FillGrid(); };
            System.Windows.Forms.Timer find = new System.Windows.Forms.Timer { Interval = 250 };
            find.Tick += delegate { find.Stop(); FillGrid(); };
            txtFind.TextChanged += delegate { find.Stop(); find.Start(); };
            cbSplit.CheckedChanged += delegate
            {
                SpotterState.Settings.SplitItemsByFloor = cbSplit.Checked;
                SpotterState.Settings.Save();
                Takeoff.Itemize(result, cbSplit.Checked);
                FillGrid();
            };
            opts.Click += delegate
            {
                using (FloorOptionsDialog d = new FloorOptionsDialog(t))
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                }
                System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
                System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
                try
                {
                    FloorResolver.Invalidate(result);
                    cbSplit.Checked = SpotterState.Settings.SplitItemsByFloor;
                    FillCombos();
                    FillGrid();
                    floorsBuilt = registerBuilt = false;
                    BuildLazyTab(tabs.SelectedTab);
                }
                catch (Exception ex) { Log.Error("floor options", ex); MessageBox.Show(ex.Message, "Floor options"); }
                finally { System.Windows.Forms.Cursor.Current = old; }
            };
            KeyDown += delegate(object o, KeyEventArgs k) { if (k.Control && k.KeyCode == Keys.F) { txtFind.Focus(); k.Handled = true; } };

            Controls.Add(tabs);
            Controls.Add(filt);
            Controls.Add(bar);
            Controls.Add(head);
        }

        Label Cap(string text)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = t.Muted, Margin = new Padding(8, 6, 2, 0), Font = new Font("Segoe UI Semibold", 8.5f) };
        }

        DataGridView NewGrid(DataGridViewSelectionMode mode, DataGridViewAutoSizeColumnsMode size)
        {
            DataGridView g = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
                SelectionMode = mode, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false,
                BackgroundColor = t.Surface, GridColor = t.Border, AutoSizeColumnsMode = size, Font = Font,
                ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithAutoHeaderText
            };
            g.DefaultCellStyle.BackColor = t.Surface; g.DefaultCellStyle.ForeColor = t.Text;
            g.DefaultCellStyle.SelectionBackColor = t.Accent; g.DefaultCellStyle.SelectionForeColor = t.AccentText;
            g.AlternatingRowsDefaultCellStyle.BackColor = t.Surface2;
            g.ColumnHeadersDefaultCellStyle.BackColor = t.HeaderBg; g.ColumnHeadersDefaultCellStyle.ForeColor = t.HeaderText;
            g.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
            return g;
        }

        void BuildLazyTab(TabPage p)
        {
            if (p == null) return;
            if (p == pFloors && !floorsBuilt) Build(pFloors, FloorGrid, ref floorsBuilt);
            if (p == pRegister && !registerBuilt) Build(pRegister, RegisterGrid, ref registerBuilt);
        }

        void Build(TabPage p, Func<Control> make, ref bool built)
        {
            built = true;
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            try { p.Controls.Clear(); p.Controls.Add(make()); }
            catch (Exception ex) { Log.Error("take-off tab", ex); p.Controls.Add(new Label { Text = "Could not build this table: " + ex.Message, AutoSize = true, Margin = new Padding(12) }); }
            finally { System.Windows.Forms.Cursor.Current = old; }
        }

        string Zone { get { return cmbZone.SelectedItem as string == All ? null : cmbZone.SelectedItem as string; } }
        string FloorSel { get { string f = cmbFloor.SelectedItem as string; return f == null || f == All ? null : f.Split(new[] { "   (" }, StringSplitOptions.None)[0]; } }

        void FillCombos()
        {
            string z0 = Zone, f0 = FloorSel;
            cmbZone.BeginUpdate(); cmbFloor.BeginUpdate();
            cmbZone.Items.Clear(); cmbFloor.Items.Clear();
            cmbZone.Items.Add(All);
            foreach (string z in result.Elements.Select(x => Takeoff.ZoneOf(x, result)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, NaturalComparer.Instance))
                cmbZone.Items.Add(z);
            cmbFloor.Items.Add(All);
            foreach (FloorInfo fi in result.FloorList) cmbFloor.Items.Add(fi.Name + "   (" + fi.Elements + ")");
            cmbZone.SelectedIndex = Math.Max(0, z0 == null ? 0 : cmbZone.Items.IndexOf(z0));
            int fsel = 0;
            if (f0 != null) for (int i = 1; i < cmbFloor.Items.Count; i++) if (((string)cmbFloor.Items[i]).StartsWith(f0 + "   (", StringComparison.Ordinal)) fsel = i;
            cmbFloor.SelectedIndex = fsel;
            cmbZone.EndUpdate(); cmbFloor.EndUpdate();
            cmbZone.Enabled = cmbZone.Items.Count > 2;

            int noFloor = result.Elements.Count(x => x.Floor == FloorResolver.NoLevel);
            int byH = result.Elements.Count(x => x.FloorSource == FloorResolver.SrcHeight);
            int noQty = result.Elements.Count(x => !string.IsNullOrEmpty(x.Note) && x.Note.Contains("no "));
            sub.Text = result.Elements.Count + " elements  ·  " + result.Items.Count + " items  ·  " +
                       result.FloorList.Count(f => f.Name != FloorResolver.NoLevel) + " floors" +
                       (noFloor > 0 ? "  ·  ⚠ " + noFloor + " without a floor" : "") + (byH > 0 ? "  ·  " + byH + " placed by height" : "") +
                       (result.Elements.Any(x => x.LevelCheck == FloorResolver.CheckDiff) ? "  ·  ⚠ level check: " + result.Elements.Count(x => x.LevelCheck == FloorResolver.CheckDiff) + " on another model level" : "") +
                       "  ·  " + noQty + " need review (no quantity property)" + (result.SetName != null ? "  ·  set: " + result.SetName : "");
        }

        void FillGrid()
        {
            string zone = Zone, floor = FloorSel;
            string[] words = (txtFind.Text ?? "").Trim().ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string f = "N" + SpotterState.Settings.Decimals;
            grid.SuspendLayout();
            grid.Rows.Clear();
            string div = null;
            int n = 0;
            List<DataGridViewRow> rows = new List<DataGridViewRow>();
            foreach (TakeoffItem i in result.Items)
            {
                if (zone != null && !string.Equals(i.Zone, zone, StringComparison.OrdinalIgnoreCase)) continue;
                if (floor != null && !string.Equals(i.Floor, floor, StringComparison.OrdinalIgnoreCase)) continue;
                if (words.Length > 0)
                {
                    string hay = (i.CsiCode + " " + i.CsiTitle + " " + i.Description + " " + i.Category + " " + i.Material + " " + i.Floor + " " + i.Zone + " " + i.Notes).ToLowerInvariant();
                    if (!words.All(w => hay.Contains(w))) continue;
                }
                if (i.Division != div)
                {
                    div = i.Division;
                    DataGridViewRow gr = new DataGridViewRow();
                    gr.CreateCells(grid, "", "", "", "", div);
                    gr.DefaultCellStyle.BackColor = t.Surface2;
                    gr.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
                    gr.DefaultCellStyle.ForeColor = SpotterPanel.Contrast(t.Surface2, t.Accent) >= 3 ? t.Accent : t.Text;
                    gr.DefaultCellStyle.SelectionForeColor = t.AccentText;
                    rows.Add(gr);
                }
                DataGridViewRow ri = new DataGridViewRow();
                ri.CreateCells(grid, i.No, i.Zone, i.Floor, i.CsiCode, i.CsiTitle, i.Description, i.Unit, i.Quantity.ToString(f, CultureInfo.InvariantCulture), i.Count,
                               i.SplitCount > 0 ? i.SplitCount.ToString() : "", i.SplitCount > 0 ? i.CountedPct.ToString("0.#", CultureInfo.InvariantCulture) + "%" : "100%",
                               i.FloorSources, i.Category, i.Material, i.Notes, i.Refs);
                if (!string.IsNullOrEmpty(i.Notes) && i.Notes.Contains("no ")) ri.Cells[14].Style.ForeColor = t.Warn;
                if (i.SplitCount > 0) ri.Cells[10].Style.ForeColor = t.Warn;
                if (i.NoFloorCount > 0 || (i.Floor ?? "").StartsWith("Mixed", StringComparison.Ordinal)) { ri.Cells[2].Style.ForeColor = t.Neg; ri.Cells[2].Style.Font = new Font("Segoe UI Semibold", 9f); }
                else if (i.ByHeightCount > 0) ri.Cells[11].Style.ForeColor = t.Warn;
                rows.Add(ri);
                n++;
            }
            grid.Rows.AddRange(rows.ToArray());
            grid.ClearSelection();   // no row highlighted at first (a division heading in the accent on the accent)
            grid.ResumeLayout();
            shown.Text = n == result.Items.Count ? n + " items" : n + " of " + result.Items.Count + " items shown";
        }

        /// <summary>Item rows × floor columns (+ total), with unit totals at the bottom; follows the Zone filter.</summary>
        Control FloorGrid()
        {
            string zone = Zone;
            FloorTable.Table ft = zone == null ? FloorTable.Build(result)
                                               : FloorTable.Build(result, e => string.Equals(Takeoff.ZoneOf(e, result), zone, StringComparison.OrdinalIgnoreCase));
            DataGridView g = NewGrid(DataGridViewSelectionMode.CellSelect, DataGridViewAutoSizeColumnsMode.None);
            g.Columns.Add("code", "CSI Code"); g.Columns[0].Width = 75; g.Columns[0].Frozen = true;
            g.Columns.Add("desc", "Item Description"); g.Columns[1].Width = 260; g.Columns[1].Frozen = true;
            g.Columns.Add("unit", "Unit"); g.Columns[2].Width = 45; g.Columns[2].Frozen = true;
            CultureInfo ci = CultureInfo.InvariantCulture;
            for (int k = 0; k < ft.Floors.Count; k++)
            {
                FloorInfo fi = ft.Info[k];
                string h = fi.Name + (fi.InModel ? "\n" + SpotterState.Out(new V3(0, 0, fi.Elevation)).Z.ToString("0.###", ci) : fi.Name == FloorResolver.NoLevel ? "" : "\n(not a model level)");
                int c = g.Columns.Add("f" + g.Columns.Count, h);
                g.Columns[c].Width = 105;
                if (!fi.InModel) g.Columns[c].HeaderCell.Style.ForeColor = t.Warn;
            }
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            g.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            int tc = g.Columns.Add("tot", "Total");
            g.Columns[tc].Width = 100;
            g.Columns[tc].DefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
            for (int c = 3; c < g.Columns.Count; c++) g.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            foreach (DataGridViewColumn c in g.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            string f = "N" + SpotterState.Settings.Decimals;
            string div = null;
            foreach (FloorTable.Row r in ft.Rows)
            {
                if (r.Division != div)
                {
                    div = r.Division;
                    int gi = g.Rows.Add("", div);
                    g.Rows[gi].DefaultCellStyle.BackColor = t.Surface2;
                    g.Rows[gi].DefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
                    g.Rows[gi].DefaultCellStyle.ForeColor = SpotterPanel.Contrast(t.Surface2, t.Accent) >= 3 ? t.Accent : t.Text;
                    g.Rows[gi].DefaultCellStyle.SelectionForeColor = t.AccentText;
                }
                List<object> v = new List<object> { r.CsiCode, r.Description, r.Unit };
                foreach (string fl in ft.Floors) { double q; v.Add(r.Qty.TryGetValue(fl, out q) ? q.ToString(f, ci) : ""); }
                v.Add(r.Total.ToString(f, ci));
                int ri = g.Rows.Add(v.ToArray());
                int ni = ft.Floors.IndexOf(FloorResolver.NoLevel);
                if (ni >= 0 && r.Qty.ContainsKey(FloorResolver.NoLevel)) g.Rows[ri].Cells[3 + ni].Style.ForeColor = t.Neg;
            }
            foreach (var u in ft.Rows.GroupBy(x => x.Unit).OrderBy(x => x.Key))
            {
                List<object> v = new List<object> { "", "Total " + u.Key, u.Key };
                foreach (string fl in ft.Floors) v.Add(u.Sum(x => { double q; return x.Qty.TryGetValue(fl, out q) ? q : 0; }).ToString(f, ci));
                v.Add(u.Sum(x => x.Total).ToString(f, ci));
                int ri = g.Rows.Add(v.ToArray());
                g.Rows[ri].DefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
                g.Rows[ri].DefaultCellStyle.BackColor = t.Surface2;
            }
            return g;
        }

        /// <summary>One row per floor: elevation, elements and how their floor was found (the check before trusting the split).</summary>
        Control RegisterGrid()
        {
            Panel host = new Panel { Dock = DockStyle.Fill, BackColor = t.Surface };
            DataGridView g = NewGrid(DataGridViewSelectionMode.FullRowSelect, DataGridViewAutoSizeColumnsMode.Fill);
            CultureInfo ci = CultureInfo.InvariantCulture;
            string[] heads = { "Order", "Floor / Level", "Elevation (" + SpotterState.OutputUnitName + ")", "Elevation from", "Elements", "Zones",
                               FloorResolver.SrcZone, FloorResolver.SrcRevit, FloorResolver.SrcTree, FloorResolver.SrcHeight, FloorResolver.SrcNone };
            foreach (string h in heads) g.Columns.Add("r" + g.Columns.Count, h);
            foreach (DataGridViewColumn c in g.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            g.Columns[1].FillWeight = 180;
            foreach (FloorInfo fi in result.FloorList)
            {
                int zones = result.Elements.Where(x => string.Equals(x.Floor, fi.Name, StringComparison.OrdinalIgnoreCase))
                                           .Select(x => Takeoff.ZoneOf(x, result)).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                List<object> v = new List<object>
                {
                    fi.Order, fi.Name, double.IsNaN(fi.Elevation) ? "" : SpotterState.Out(new V3(0, 0, fi.Elevation)).Z.ToString("0.###", ci),
                    fi.InModel ? "Model level" : fi.Estimated ? "Elements - not a model level" : "-", fi.Elements, zones
                };
                foreach (string src in FloorResolver.Sources) { int c; v.Add(fi.Sources.TryGetValue(src, out c) ? c.ToString() : ""); }
                int ri = g.Rows.Add(v.ToArray());
                if (fi.Name == FloorResolver.NoLevel) g.Rows[ri].DefaultCellStyle.ForeColor = t.Neg;
                else if (!fi.InModel) g.Rows[ri].Cells[3].Style.ForeColor = t.Warn;
            }
            Label note = new Label
            {
                Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(10, 6, 10, 4), ForeColor = t.Muted, BackColor = t.Surface2,
                Text = "Every element is counted on ONE floor: zone / slice floor → " +
                       (SpotterState.Settings.FloorPriority == FloorResolver.Priorities[1] ? "height → Revit level → model tree" : "Revit level → model tree → height") +
                       " (" + SpotterState.Settings.FloorHeightBasis.ToLowerInvariant() + "). Red = no floor found; orange = name not in the model's Grids & Levels. " +
                       "Change the rules in Floor options; rename / merge level names in the floor map."
            };
            host.Controls.Add(g);
            host.Controls.Add(note);
            return host;
        }

        Button Btn(string text, bool primary)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(4, 0, 4, 0), Cursor = Cursors.Hand };
            b.BackColor = primary ? t.Accent : t.Surface;
            b.ForeColor = primary ? t.AccentText : t.Text;
            b.FlatAppearance.BorderColor = primary ? t.Accent : t.Border;
            return b;
        }

        void ExportExcel()
        {
            string safe = new string(result.Zone.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            using (SaveFileDialog d = new SaveFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx", FileName = "TakeOff_" + safe + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx" })
            {
                // the choices are next to the button (Elements: full / compact / CSV / none, Sheets per CSI division)
                if (d.ShowDialog(this) != DialogResult.OK) return;
                ExportProgress pg = new ExportProgress(this, result.Elements.Count);
                try
                {
                    System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
                    XlsxBook.Progress = pg.Report;
                    pg.Show(this);
                    TakeoffExport.Save(d.FileName, result, SpotterState.Settings.Decimals);
                    XlsxBook.Progress = null;
                    pg.Close();
                    System.Windows.Forms.Cursor.Current = Cursors.Default;
                    double mb = new FileInfo(d.FileName).Length / 1048576.0;
                    Log.Info("take-off exported: " + d.FileName + " (" + mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB)");
                    string csv = SpotterState.Settings.ExportElements == "CSV"
                        ? "\n+ " + Path.GetFileNameWithoutExtension(d.FileName) + "_Elements.csv" : "";
                    if (MessageBox.Show("Saved (" + mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB):\n" + d.FileName + csv + "\n\nOpen it now?", "Zone Take-off",
                                        MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        Process.Start(d.FileName);
                }
                catch (OperationCanceledException)
                {
                    System.Windows.Forms.Cursor.Current = Cursors.Default;
                    Log.Info("take-off export cancelled: " + d.FileName);
                    try { if (File.Exists(d.FileName)) File.Delete(d.FileName); } catch { }
                    MessageBox.Show("Export cancelled (the unfinished file was deleted).", "Zone Take-off");
                }
                catch (Exception ex)
                {
                    System.Windows.Forms.Cursor.Current = Cursors.Default;
                    Log.Error("take-off export", ex);
                    MessageBox.Show(ex.Message, "Zone Take-off", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally
                {
                    XlsxBook.Progress = null;
                    if (!pg.IsDisposed) pg.Close();
                }
            }
        }

        /// <summary>Outlines → AutoCAD: the rooms / floors / ceilings of this take-off (and / or the Navisworks selection) as closed polylines.</summary>
        void ExportOutlines()
        {
            // one row per element (a split element has several rows)
            List<ElementInfo> els = result.Elements.GroupBy(x => x.Key).Select(g => g.First()).ToList();
            Func<string, List<ElementInfo>> of = k => els.Where(x => OutlineDxf.KindOf(x.Category) == k).ToList();
            List<ElementInfo> rooms = of("Rooms"), floors = of("Floors"), ceil = of("Ceilings");
            List<Autodesk.Navisworks.Api.ModelItem> sel = new List<Autodesk.Navisworks.Api.ModelItem>();
            try
            {
                Autodesk.Navisworks.Api.Document doc = Autodesk.Navisworks.Api.Application.ActiveDocument;
                if (doc != null && !doc.CurrentSelection.IsEmpty) sel.AddRange(doc.CurrentSelection.SelectedItems);
            }
            catch { }
            OutlineOptions o;
            using (OutlineDialog dlg = new OutlineDialog(rooms.Count, floors.Count, ceil.Count, sel.Count, t))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                o = dlg.Options;
            }
            List<OutlineDxf.Item> items = new List<OutlineDxf.Item>();
            Func<ElementInfo, string, OutlineDxf.Item> mk = (e, kind) =>
            {
                Autodesk.Navisworks.Api.ModelItem it = e.Item;
                string nm = Takeoff.Prop(it, "Element", "Name");
                return new OutlineDxf.Item
                {
                    Element = it, Kind = kind, Category = e.Category, Name = string.IsNullOrEmpty(nm) ? e.Name : nm,
                    Number = kind == "Rooms" ? Takeoff.Prop(it, "Element", "Number") : null,
                    Floor = e.Floor, Level = e.Level, Material = e.Material, Type = e.Type, AreaM2 = e.Area
                };
            };
            if (o.Rooms) items.AddRange(rooms.Select(e => mk(e, "Rooms")));
            if (o.Floors) items.AddRange(floors.Select(e => mk(e, "Floors")));
            if (o.Ceilings) items.AddRange(ceil.Select(e => mk(e, "Ceilings")));
            if (o.Selection)
                foreach (Autodesk.Navisworks.Api.ModelItem it in sel)
                {
                    string cat = Takeoff.Prop(it, "Element", "Category") ?? it.ClassDisplayName;
                    string nm = Takeoff.Prop(it, "Element", "Name");
                    items.Add(new OutlineDxf.Item
                    {
                        Element = it, Kind = OutlineDxf.KindOf(cat) ?? "Selection", Category = cat, Name = string.IsNullOrEmpty(nm) ? it.DisplayName : nm,
                        Number = Takeoff.Prop(it, "Element", "Number"), Level = Takeoff.LevelName(it)
                    });
                }
            if (items.Count == 0) { MessageBox.Show("Nothing to export.", "Outlines"); return; }
            string safe = new string(result.Zone.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            using (SaveFileDialog d = new SaveFileDialog { Filter = "AutoCAD DXF (*.dxf)|*.dxf", FileName = "Outlines_" + safe + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".dxf" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                ExportProgress pg = new ExportProgress(this, items.Count);
                pg.Text = "Outlines → AutoCAD - " + items.Count.ToString("#,0") + " elements";
                try
                {
                    pg.Show(this);
                    OutlineDxf.Stats st = OutlineDxf.Write(d.FileName, items, o, pg.Report);
                    pg.Close();
                    Log.Info("outlines dxf: " + d.FileName + ", " + st.Elements + " elements, " + st.Polylines + " polylines, " + st.NoOutline + " without an outline");
                    MessageBox.Show(st.Polylines.ToString("#,0") + " closed polylines of " + st.Elements.ToString("#,0") + " elements written" +
                                    (st.NoOutline > 0 ? " (" + st.NoOutline + " had no readable outline)" : "") + ":\n" + d.FileName +
                                    "\n\nIn AutoCAD: select a polyline › Properties shows its width, elevation, thickness and Hyperlink (name, number, area, floor…).",
                                    "Outlines → AutoCAD", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (OperationCanceledException)
                {
                    try { if (File.Exists(d.FileName)) File.Delete(d.FileName); } catch { }
                    MessageBox.Show("Cancelled.", "Outlines");
                }
                catch (Exception ex) { Log.Error("outlines dxf", ex); MessageBox.Show(ex.Message, "Outlines"); }
                finally { if (!pg.IsDisposed) pg.Close(); }
            }
        }

        /// <summary>Export to Excel: what is being written, a bar, elapsed time, time left (ETA) and Cancel. Keeps the window responsive.</summary>
        class ExportProgress : Form
        {
            readonly Label what, eta;
            readonly ProgressBar bar;
            readonly DateTime t0 = DateTime.Now;
            DateTime last = DateTime.MinValue, writeStart = DateTime.MinValue;
            bool cancel;

            public ExportProgress(Form owner, int elements)
            {
                Text = "Export Excel - " + elements.ToString("#,0") + " elements";
                FormBorderStyle = FormBorderStyle.FixedDialog;
                StartPosition = FormStartPosition.CenterParent;
                MinimizeBox = MaximizeBox = ShowInTaskbar = false;
                ClientSize = new Size(460, 132);
                Font = new Font("Segoe UI", 9.5f);
                what = new Label { Left = 14, Top = 12, Width = 432, Height = 20, Text = "Preparing the sheets…" };
                bar = new ProgressBar { Left = 14, Top = 38, Width = 432, Height = 20, Minimum = 0, Maximum = 1000, Style = ProgressBarStyle.Marquee };
                eta = new Label { Left = 14, Top = 66, Width = 432, Height = 20, ForeColor = Color.DimGray, Text = "" };
                Button stop = new Button { Text = "Cancel", Left = 360, Top = 94, Width = 86, Height = 28 };
                stop.Click += delegate { cancel = true; stop.Enabled = false; what.Text = "Cancelling…"; };
                Controls.Add(what); Controls.Add(bar); Controls.Add(eta); Controls.Add(stop);
                FormClosing += delegate(object s, FormClosingEventArgs e) { if (e.CloseReason == CloseReason.UserClosing && !cancel) { cancel = true; e.Cancel = true; } };
            }

            /// <param name="f">0..1 of the rows written, -1 = still preparing the sheets</param>
            public void Report(string text, double f)
            {
                DateTime now = DateTime.Now;
                if ((now - last).TotalMilliseconds < 200 && !cancel) return;
                last = now;
                double el = (now - t0).TotalSeconds;
                if (f < 0)
                {
                    what.Text = text;
                    eta.Text = "Elapsed " + Fmt(el) + "  ·  preparing (the time left shows once writing starts)";
                }
                else
                {
                    if (writeStart == DateTime.MinValue) { writeStart = now; bar.Style = ProgressBarStyle.Continuous; }
                    bar.Value = Math.Max(0, Math.Min(1000, (int)(f * 1000)));
                    what.Text = text + "  -  " + (f * 100).ToString("0") + " %";
                    double ws = (now - writeStart).TotalSeconds;
                    eta.Text = "Elapsed " + Fmt(el) + (f > 0.02 && ws > 2 ? "  ·  about " + Fmt(ws / f * (1 - f)) + " left" : "  ·  estimating time left…");
                }
                System.Windows.Forms.Application.DoEvents();
                if (cancel) throw new OperationCanceledException();
            }

            static string Fmt(double s)
            {
                if (s < 60) return ((int)s) + " s";
                return ((int)(s / 60)) + " min " + ((int)(s % 60)).ToString("00") + " s";
            }
        }

        /// <summary>Writes the elements' geometry (and the zone boundary) to DXF at the reported coordinates.</summary>
        public static void ExportDxf(IWin32Window owner, TakeoffResult r, Theme theme)
        {
            List<ElementInfo> els = r.Elements.Where(e => e.Item != null).ToList();
            if (els.Count == 0) return;
            GeoDxfOptions o;
            using (GeoDxfDialog dlg = new GeoDxfDialog(els.Count, SpotterState.OutputUnitName, r.Outline != null && r.Outline.Count >= 2,
                       els.Any(e => !string.IsNullOrEmpty(e.Group)), theme))
            {
                if (dlg.ShowDialog(owner) != DialogResult.OK) return;
                o = dlg.Options;
                o.OutlineOpen = r.OutlineOpen;
            }
            string safe = new string(r.Zone.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            using (SaveFileDialog d = new SaveFileDialog { Filter = "AutoCAD DXF (*.dxf)|*.dxf", FileName = safe + (o.Flatten ? "_plan" : "_3D") + ".dxf" })
            {
                if (d.ShowDialog(owner) != DialogResult.OK) return;
                System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
                System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
                Form f = owner as Form;
                string title = f != null ? f.Text : null;
                try
                {
                    GeoDxf.Stats st = GeoDxf.Write(d.FileName, els, r.Outline, o, delegate(int done, int total)
                    {
                        if (f != null) f.Text = "Writing DXF… " + done + " / " + total;
                        System.Windows.Forms.Application.DoEvents();
                    });
                    string what = o.Flatten ? st.Polylines + " polylines (" + st.Closed + " closed)"
                                : o.Solids ? st.Meshes + " meshes (" + st.Faces + " faces)" : st.Faces + " faces";
                    if (st.Lines > 0) what += ", " + st.Lines + " lines";
                    string msg = "Saved:\n" + d.FileName + "\n\n" + st.Elements + " elements, " + what + ", " + st.Layers +
                                 (st.Script == null ? "" : "\n\nAutoCAD script:\n" + st.Script +
                                  "\nOpen the DXF in AutoCAD, type SCRIPT and pick this file to convert " + (o.Flatten ? "the closed polylines to REGIONS." : "the meshes to 3D SOLIDS.")) +
                                 "\nUnits: " + SpotterState.OutputUnitName + (SpotterState.HasOffset ? " (calibrated)" : "") +
                                 (st.Skipped > 0 ? "\n" + st.Skipped + " elements had no readable geometry (see Log)." : "") + "\n\nOpen it now?";
                    if (MessageBox.Show(msg, "Export DXF", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        Process.Start(d.FileName);
                }
                catch (Exception ex)
                {
                    Log.Error("geometry dxf", ex);
                    MessageBox.Show(ex.Message, "Export DXF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally
                {
                    if (f != null && title != null) f.Text = title;
                    System.Windows.Forms.Cursor.Current = old;
                }
            }
        }

        /// <summary>Opens the editable resource catalog (rules: category + material -> CSI section + unit).</summary>
        public static void OpenCatalog()
        {
            try
            {
                CsiCatalog.Reload();
                int n = CsiCatalog.Rules.Count;   // writes the default file the first time
                Process.Start(CsiCatalog.FilePath);
                Log.Info("catalog opened (" + n + " rules): " + CsiCatalog.FilePath);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Catalog: " + CsiCatalog.FilePath + "\n\n" + ex.Message, "Zone Take-off");
            }
        }
    }
}
