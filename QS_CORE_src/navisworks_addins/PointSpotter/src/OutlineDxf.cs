using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;

namespace PointSpotter
{
    /// <summary>What to send to AutoCAD as outlines, and how (the dialog fills it, remembered for the session).</summary>
    public class OutlineOptions
    {
        public bool Rooms = true, Floors, Ceilings, Selection;
        public double Width = 0.05;          // polyline width, output units
        public double TextHeight = 0.25;     // label height, output units (0 = no label)
        public bool Elevation = true;        // polyline at the element's level (else Z = 0)
        public bool Thickness = true;        // thickness = the element's height (rooms: room height)
    }

    /// <summary>
    /// Plan outlines of rooms / floors / ceilings (or any selected element) as closed AutoCAD polylines (R12 DXF, reported
    /// coordinates = shared): width chosen, layer = category + floor, elevation = level, thickness = height, hyperlink = name,
    /// number, area, level, height, material; a text label in the middle. The outline is the boundary of the element's
    /// upward faces (its top in plan): outer edge and holes as separate closed polylines.
    /// </summary>
    public static class OutlineDxf
    {
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

        public class Item
        {
            public ModelItem Element;
            public string Kind;        // Rooms / Floors / Ceilings / Selection
            public string Category, Name, Number, Floor, Level, Material, Type;
            public double AreaM2 = double.NaN;
        }

        public class Stats { public int Elements, Polylines, NoOutline; }

        public static string KindOf(string category)
        {
            string c = (category ?? "").ToLowerInvariant();
            if (c.Contains("room") || c.Contains("space") || c.Contains("area")) return "Rooms";
            if (c.Contains("ceiling")) return "Ceilings";
            if (c == "floors" || c == "floor" || c.StartsWith("floors")) return "Floors";
            return null;
        }

        /// <summary>The closed loops (raw model units) of the element's top in plan, and its Z range.</summary>
        public static List<List<V3>> Footprint(ModelItem it, out double zMin, out double zMax)
        {
            zMin = double.MaxValue; zMax = double.MinValue;
            List<V3> tris = new List<V3>(), edges = new List<V3>(), up = new List<V3>(), down = new List<V3>();
            double angle = SpotterState.Settings.FeatureAngle;
            int pieces = 0;
            foreach (ModelItem g in it.DescendantsAndSelf)
            {
                if (!g.HasGeometry || ++pieces > 400) continue;
                tris.Clear(); edges.Clear();
                try { if (Snapper.ExportGeometry(g, angle, tris, edges) != null) continue; } catch { continue; }
                for (int t = 0; t + 2 < tris.Count; t += 3)
                {
                    V3 a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    zMin = Math.Min(zMin, Math.Min(a.Z, Math.Min(b.Z, c.Z)));
                    zMax = Math.Max(zMax, Math.Max(a.Z, Math.Max(b.Z, c.Z)));
                    double nx = (b.Y - a.Y) * (c.Z - a.Z) - (b.Z - a.Z) * (c.Y - a.Y);
                    double ny = (b.Z - a.Z) * (c.X - a.X) - (b.X - a.X) * (c.Z - a.Z);
                    double nz = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
                    double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (len < 1e-12) continue;
                    nz /= len;
                    if (nz > 0.7) { up.Add(a); up.Add(b); up.Add(c); }
                    else if (nz < -0.7) { down.Add(a); down.Add(b); down.Add(c); }
                }
            }
            List<V3> faces = up.Count >= 3 ? up : down;
            return Loops(faces);
        }

        /// <summary>Boundary of a set of plan triangles: the edges used once, chained into closed loops (collinear points removed).</summary>
        static List<List<V3>> Loops(List<V3> tris)
        {
            List<List<V3>> loops = new List<List<V3>>();
            if (tris.Count < 3) return loops;
            const double q = 1e-4;   // weld tolerance (raw units)
            Func<V3, string> key = p => Math.Round(p.X / q).ToString(Ci) + "," + Math.Round(p.Y / q).ToString(Ci);
            Dictionary<string, V3> pt = new Dictionary<string, V3>();
            Dictionary<string, int> count = new Dictionary<string, int>();
            List<KeyValuePair<string, string>> segs = new List<KeyValuePair<string, string>>();
            for (int t = 0; t + 2 < tris.Count; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    V3 a = tris[t + k], b = tris[t + (k + 1) % 3];
                    string ka = key(a), kb = key(b);
                    if (ka == kb) continue;
                    if (!pt.ContainsKey(ka)) pt[ka] = a;
                    if (!pt.ContainsKey(kb)) pt[kb] = b;
                    string ek = string.CompareOrdinal(ka, kb) < 0 ? ka + "|" + kb : kb + "|" + ka;
                    int n; count.TryGetValue(ek, out n); count[ek] = n + 1;
                    segs.Add(new KeyValuePair<string, string>(ka, kb));
                }
            // boundary: an edge shared by two triangles is inside the face
            Dictionary<string, List<string>> next = new Dictionary<string, List<string>>();
            HashSet<string> used = new HashSet<string>();
            foreach (var s in segs)
            {
                string ek = string.CompareOrdinal(s.Key, s.Value) < 0 ? s.Key + "|" + s.Value : s.Value + "|" + s.Key;
                if (count[ek] != 1) continue;
                List<string> l;
                if (!next.TryGetValue(s.Key, out l)) next[s.Key] = l = new List<string>();
                l.Add(s.Value);
                if (!next.TryGetValue(s.Value, out l)) next[s.Value] = l = new List<string>();
                l.Add(s.Key);
            }
            foreach (string start in next.Keys.ToList())
            {
                List<string> chain = new List<string> { start };
                string prev = null, cur = start;
                while (true)
                {
                    string nx = null;
                    foreach (string c in next[cur])
                    {
                        string ek = string.CompareOrdinal(cur, c) < 0 ? cur + "|" + c : c + "|" + cur;
                        if (used.Contains(ek) || c == prev) continue;
                        nx = c; used.Add(ek); break;
                    }
                    if (nx == null || nx == start) break;
                    chain.Add(nx);
                    prev = cur; cur = nx;
                    if (chain.Count > 100000) break;
                }
                if (chain.Count < 3) continue;
                List<V3> loop = Simplify(chain.Select(k => pt[k]).ToList());
                if (loop.Count >= 3 && Math.Abs(Area(loop)) > 1e-6) loops.Add(loop);
            }
            return loops.OrderByDescending(l => Math.Abs(Area(l))).ToList();
        }

        static List<V3> Simplify(List<V3> p)
        {
            List<V3> o = new List<V3>();
            for (int i = 0; i < p.Count; i++)
            {
                V3 a = p[(i - 1 + p.Count) % p.Count], b = p[i], c = p[(i + 1) % p.Count];
                double cross = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
                double l1 = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y)), l2 = Math.Sqrt((c.X - b.X) * (c.X - b.X) + (c.Y - b.Y) * (c.Y - b.Y));
                if (l1 * l2 > 0 && Math.Abs(cross) / (l1 * l2) < 1e-4) continue;   // straight through: not a corner
                o.Add(b);
            }
            return o;
        }

        static double Area(List<V3> p)
        {
            double a = 0;
            for (int i = 0; i < p.Count; i++) { V3 u = p[i], v = p[(i + 1) % p.Count]; a += u.X * v.Y - v.X * u.Y; }
            return a / 2;
        }

        public static Stats Write(string file, List<Item> items, OutlineOptions o, Action<string, double> progress)
        {
            Stats st = new Stats();
            string units = SpotterState.OutputUnitName;
            double mOut = SpotterState.MetersPer(SpotterState.OutputUnitName);
            if (mOut <= 0) mOut = 1;
            // pass 1: outlines (the slow part: reading the geometry), so the layers are known before the DXF tables
            List<KeyValuePair<Item, List<List<V3>>>> found = new List<KeyValuePair<Item, List<List<V3>>>>();
            Dictionary<Item, double[]> zs = new Dictionary<Item, double[]>();
            for (int i = 0; i < items.Count; i++)
            {
                if (progress != null) progress("Reading outline " + (i + 1).ToString("#,0") + " of " + items.Count.ToString("#,0") + ": " + items[i].Name, (double)i / Math.Max(1, items.Count));
                double z0, z1;
                List<List<V3>> loops;
                try { loops = Footprint(items[i].Element, out z0, out z1); }
                catch (Exception ex) { Log.Error("outline " + items[i].Name, ex); st.NoOutline++; continue; }
                if (loops.Count == 0) { st.NoOutline++; continue; }
                found.Add(new KeyValuePair<Item, List<List<V3>>>(items[i], loops));
                zs[items[i]] = new[] { z0, z1 };
            }
            WriteLoops(file, found, zs, o, progress, st);
            return st;
        }

        /// <summary>The DXF of outlines already read (raw model units). Separate so it can be checked without Navisworks.</summary>
        internal static void WriteLoops(string file, List<KeyValuePair<Item, List<List<V3>>>> found, Dictionary<Item, double[]> zs, OutlineOptions o, Action<string, double> progress, Stats st)
        {
            string units = SpotterState.OutputUnitName;
            double mOut = SpotterState.MetersPer(SpotterState.OutputUnitName);
            if (mOut <= 0) mOut = 1;
            Func<Item, string> layerOf = x => Sanitize(x.Kind + "-" + (string.IsNullOrEmpty(x.Floor) ? (x.Level ?? "") : x.Floor));
            List<string> layers = found.Select(f => layerOf(f.Key)).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            bool labels = o.TextHeight > 0;

            using (StreamWriter w = new StreamWriter(file, false, Encoding.Default))
            {
                Pair(w, 999, "Spotter Takeoff Studio - outlines - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
                Pair(w, 0, "SECTION"); Pair(w, 2, "HEADER");
                Pair(w, 9, "$ACADVER"); Pair(w, 1, "AC1009");
                Pair(w, 9, "$INSUNITS"); Pair(w, 70, units.ToLowerInvariant().StartsWith("feet") ? "2" : units.ToLowerInvariant().StartsWith("milli") ? "4" : "6");
                Pair(w, 0, "ENDSEC");
                Pair(w, 0, "SECTION"); Pair(w, 2, "TABLES");
                Pair(w, 0, "TABLE"); Pair(w, 2, "LTYPE"); Pair(w, 70, "1");
                Pair(w, 0, "LTYPE"); Pair(w, 2, "CONTINUOUS"); Pair(w, 70, "0"); Pair(w, 3, "Solid line"); Pair(w, 72, "65"); Pair(w, 73, "0"); Pair(w, 40, "0.0");
                Pair(w, 0, "ENDTAB");
                Pair(w, 0, "TABLE"); Pair(w, 2, "LAYER"); Pair(w, 70, (layers.Count * 2).ToString(Ci));
                for (int i = 0; i < layers.Count; i++)
                {
                    int col = Palette[i % Palette.Length];
                    Layer(w, layers[i], col);
                    if (labels) Layer(w, layers[i] + "-TXT", col);
                }
                Pair(w, 0, "ENDTAB");
                // the application that holds AutoCAD hyperlinks (extended data)
                Pair(w, 0, "TABLE"); Pair(w, 2, "APPID"); Pair(w, 70, "2");
                Pair(w, 0, "APPID"); Pair(w, 2, "ACAD"); Pair(w, 70, "0");
                Pair(w, 0, "APPID"); Pair(w, 2, "PE_URL"); Pair(w, 70, "0");
                Pair(w, 0, "ENDTAB");
                Pair(w, 0, "ENDSEC");

                Pair(w, 0, "SECTION"); Pair(w, 2, "ENTITIES");
                int k = 0;
                foreach (var f in found)
                {
                    if (progress != null && (k++ & 63) == 0) progress("Writing the DXF", 0.98);
                    Item x = f.Key;
                    string ly = layerOf(x);
                    double[] z = zs[x];
                    double elev = o.Elevation ? SpotterState.Out(new V3(0, 0, z[0])).Z : 0;
                    double mRaw = SpotterState.MetersPer(SpotterState.UnitsName);
                    double height = (z[1] - z[0]) * (mRaw > 0 ? mRaw : 1) / mOut;
                    string desc = Describe(x, height, units);
                    string url = (x.Kind == "Rooms" ? "Room " : x.Kind.TrimEnd('s') + " ") + ((x.Name ?? "") + (string.IsNullOrEmpty(x.Number) ? "" : " " + x.Number)).Trim();
                    st.Elements++;
                    foreach (List<V3> loop in f.Value)
                    {
                        Pair(w, 0, "POLYLINE"); Pair(w, 8, ly); Pair(w, 66, "1");
                        Xyz(w, 10, 0, 0, elev);
                        if (o.Thickness && height > 0) Pair(w, 39, Num(height));
                        Pair(w, 40, Num(o.Width)); Pair(w, 41, Num(o.Width));
                        Pair(w, 70, "1");   // closed 2D polyline
                        Hyperlink(w, url, desc);
                        foreach (V3 v in loop)
                        {
                            V3 c = SpotterState.Out(v);
                            Pair(w, 0, "VERTEX"); Pair(w, 8, ly); Xyz(w, 10, c.X, c.Y, elev);
                            Pair(w, 40, Num(o.Width)); Pair(w, 41, Num(o.Width));
                        }
                        Pair(w, 0, "SEQEND"); Pair(w, 8, ly);
                        st.Polylines++;
                    }
                    if (labels)
                    {
                        // label in the middle of the largest loop: name + number, area, level
                        List<V3> outer = f.Value[0].Select(v => SpotterState.Out(v)).ToList();
                        V3 ctr = Centroid(outer);
                        List<string> lines = new List<string>();
                        string nm = ((x.Name ?? "") + (string.IsNullOrEmpty(x.Number) ? "" : " " + x.Number)).Trim();
                        if (nm.Length > 0) lines.Add(nm);
                        double a = Math.Abs(OutArea(outer));
                        for (int h = 1; h < f.Value.Count; h++) a -= Math.Abs(OutArea(f.Value[h].Select(v => SpotterState.Out(v)).ToList()));
                        lines.Add(a.ToString("0.00", Ci) + " " + Sq(units));
                        if (!string.IsNullOrEmpty(x.Floor ?? x.Level)) lines.Add(x.Floor ?? x.Level);
                        for (int li = 0; li < lines.Count; li++)
                        {
                            double ty = ctr.Y + (lines.Count / 2.0 - li - 0.5) * o.TextHeight * 1.5;
                            Pair(w, 0, "TEXT"); Pair(w, 8, ly + "-TXT");
                            Xyz(w, 10, ctr.X, ty, elev); Pair(w, 40, Num(li == 0 ? o.TextHeight * 1.2 : o.TextHeight));
                            Pair(w, 1, Clean(lines[li]));
                            Pair(w, 72, "1"); Pair(w, 73, "2"); Xyz(w, 11, ctr.X, ty, elev);   // middle centre
                        }
                    }
                }
                Pair(w, 0, "ENDSEC");
                Pair(w, 0, "EOF");
            }
        }

        static string Describe(Item x, double height, string units)
        {
            List<string> p = new List<string>();
            if (!string.IsNullOrEmpty(x.Name)) p.Add("Name: " + x.Name);
            if (!string.IsNullOrEmpty(x.Number)) p.Add("No.: " + x.Number);
            if (!double.IsNaN(x.AreaM2) && x.AreaM2 > 0) p.Add("Area: " + x.AreaM2.ToString("0.00", Ci) + " m2");
            if (!string.IsNullOrEmpty(x.Floor)) p.Add("Floor: " + x.Floor);
            if (!string.IsNullOrEmpty(x.Level) && x.Level != x.Floor) p.Add("Level: " + x.Level);
            if (height > 0) p.Add("Height: " + height.ToString("0.00", Ci) + " " + Short(units));
            if (!string.IsNullOrEmpty(x.Type)) p.Add("Type: " + x.Type);
            if (!string.IsNullOrEmpty(x.Material)) p.Add("Material: " + x.Material);
            if (!string.IsNullOrEmpty(x.Category)) p.Add("Category: " + x.Category);
            return string.Join(" | ", p);
        }

        /// <summary>AutoCAD hyperlink (Properties › Hyperlink): extended data of the PE_URL application.</summary>
        static void Hyperlink(StreamWriter w, string url, string desc)
        {
            Pair(w, 1001, "PE_URL");
            Pair(w, 1000, Clip(Clean(url), 250));
            Pair(w, 1002, "{");
            Pair(w, 1000, Clip(Clean(desc), 250));
            Pair(w, 1002, "{");
            Pair(w, 1071, "1");
            Pair(w, 1002, "}");
            Pair(w, 1002, "}");
        }

        static string Clip(string s, int n) { return s.Length > n ? s.Substring(0, n) : s; }
        static string Clean(string s) { return (s ?? "").Replace("\r", " ").Replace("\n", " "); }
        static string Short(string units) { string u = (units ?? "").ToLowerInvariant(); return u.StartsWith("feet") ? "ft" : u.StartsWith("milli") ? "mm" : u.StartsWith("centi") ? "cm" : u.StartsWith("inch") ? "in" : "m"; }
        static string Sq(string units) { return Short(units) + "2"; }   // plain ASCII: R12 text has no reliable code page for ²

        static double OutArea(List<V3> p)
        {
            double a = 0;
            for (int i = 0; i < p.Count; i++) { V3 u = p[i], v = p[(i + 1) % p.Count]; a += u.X * v.Y - v.X * u.Y; }
            return a / 2;
        }

        static V3 Centroid(List<V3> p)
        {
            double a = OutArea(p);
            if (Math.Abs(a) < 1e-12) return new V3(p.Average(v => v.X), p.Average(v => v.Y), 0);
            double cx = 0, cy = 0;
            for (int i = 0; i < p.Count; i++)
            {
                V3 u = p[i], v = p[(i + 1) % p.Count];
                double f = u.X * v.Y - v.X * u.Y;
                cx += (u.X + v.X) * f; cy += (u.Y + v.Y) * f;
            }
            return new V3(cx / (6 * a), cy / (6 * a), 0);
        }

        static readonly int[] Palette = { 1, 3, 5, 6, 4, 2, 30, 140, 210, 40, 92, 160, 230, 50, 120, 180, 11, 71, 251, 32 };

        static string Sanitize(string raw)
        {
            StringBuilder b = new StringBuilder();
            foreach (char ch in (raw ?? "").ToUpperInvariant())
            {
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '$') b.Append(ch);
                else if (b.Length > 0 && b[b.Length - 1] != '_') b.Append('_');
            }
            string s = b.ToString().Trim('_', '-');
            if (s.Length > 27) s = s.Substring(0, 27).TrimEnd('_', '-');   // room for the -TXT text layer (R12: 31 characters)
            return s.Length == 0 ? "OUTLINE" : s;
        }

        static void Layer(StreamWriter w, string name, int color)
        {
            Pair(w, 0, "LAYER"); Pair(w, 2, name); Pair(w, 70, "0"); Pair(w, 62, color.ToString(Ci)); Pair(w, 6, "CONTINUOUS");
        }

        static void Xyz(StreamWriter w, int code, double x, double y, double z) { Pair(w, code, Num(x)); Pair(w, code + 10, Num(y)); Pair(w, code + 20, Num(z)); }
        static string Num(double v) { return v.ToString("0.0#########", Ci); }
        static void Pair(StreamWriter w, int code, string value) { w.Write(code.ToString(Ci).PadLeft(3)); w.Write("\r\n"); w.Write(value); w.Write("\r\n"); }
    }

    /// <summary>Outlines → AutoCAD: which kinds (with how many in this take-off), polyline width, label size, elevation / thickness.</summary>
    class OutlineDialog : ThemedDialog
    {
        static readonly OutlineOptions last = new OutlineOptions();
        public OutlineOptions Options { get { return last; } }
        readonly CheckBox cbRooms, cbFloors, cbCeil, cbSel, cbElev, cbThick, cbLabel;
        readonly NumericUpDown nudW, nudT;

        public OutlineDialog(int rooms, int floors, int ceilings, int selected, Theme theme) : base("Outlines → AutoCAD (polylines)", "Export DXF…", theme)
        {
            string u = SpotterState.OutputUnitName;
            Body.Controls.Add(Note("Closed polylines of the elements' outline in plan, in the shared coordinates. Tick what you need for this take-off:"));
            cbRooms = Cb("Rooms (" + rooms.ToString("#,0") + " in this take-off)", last.Rooms && rooms > 0, rooms > 0);
            cbFloors = Cb("Floors / finishes (" + floors.ToString("#,0") + ")", last.Floors && floors > 0, floors > 0);
            cbCeil = Cb("Ceilings (" + ceilings.ToString("#,0") + ")", last.Ceilings && ceilings > 0, ceilings > 0);
            cbSel = Cb("Selected in Navisworks (" + selected.ToString("#,0") + ")", last.Selection && selected > 0, selected > 0);
            foreach (CheckBox c in new[] { cbRooms, cbFloors, cbCeil, cbSel }) Body.Controls.Add(c);
            if (rooms == 0) Body.Controls.Add(Note("No Rooms in this take-off: export the Revit model with its rooms (NWC export › Convert room geometry), or select them in Navisworks."));

            FlowLayoutPanel r1 = Row();
            r1.Controls.Add(Lbl("Polyline width"));
            nudW = new NumericUpDown { Minimum = 0, Maximum = 10, DecimalPlaces = 3, Increment = 0.01m, Width = 80, Value = (decimal)Math.Max(0, Math.Min(10, last.Width)) };
            r1.Controls.Add(nudW); r1.Controls.Add(Lbl(u));
            Body.Controls.Add(r1);
            FlowLayoutPanel r2 = Row();
            cbLabel = new CheckBox { Text = "Label in the middle (name + number, area, floor), text height", AutoSize = true, Checked = last.TextHeight > 0, Margin = new Padding(3, 5, 4, 0) };
            nudT = new NumericUpDown { Minimum = 0.01m, Maximum = 10, DecimalPlaces = 2, Increment = 0.05m, Width = 70, Value = (decimal)Math.Max(0.01, Math.Min(10, last.TextHeight > 0 ? last.TextHeight : 0.25)) };
            r2.Controls.Add(cbLabel); r2.Controls.Add(nudT); r2.Controls.Add(Lbl(u));
            Body.Controls.Add(r2);
            cbElev = Cb("Elevation = the element's level (else all at Z 0)", last.Elevation, true);
            cbThick = Cb("Thickness = the element's height (room height)", last.Thickness, true);
            Body.Controls.Add(cbElev); Body.Controls.Add(cbThick);
            Body.Controls.Add(Note("Each polyline: layer = kind + floor (e.g. ROOMS-HOTEL_FIRST_FLOOR, labels on …-TXT); Hyperlink (Properties) = room name, number, " +
                                   "area, floor, level, height, type, material. Holes (shafts, courtyards) are separate closed polylines on the same layer."));
        }

        CheckBox Cb(string t, bool on, bool enabled) { return new CheckBox { Text = t, AutoSize = true, Checked = on, Enabled = enabled, Margin = new Padding(3, 3, 3, 1) }; }
        FlowLayoutPanel Row() { return new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) }; }
        Label Lbl(string t) { return new Label { Text = t, AutoSize = true, Margin = new Padding(3, 6, 3, 0) }; }

        protected override bool Validate()
        {
            if (!cbRooms.Checked && !cbFloors.Checked && !cbCeil.Checked && !cbSel.Checked) { MessageBox.Show("Tick at least one kind.", "Outlines"); return false; }
            last.Rooms = cbRooms.Checked; last.Floors = cbFloors.Checked; last.Ceilings = cbCeil.Checked; last.Selection = cbSel.Checked;
            last.Width = (double)nudW.Value;
            last.TextHeight = cbLabel.Checked ? (double)nudT.Value : 0;
            last.Elevation = cbElev.Checked; last.Thickness = cbThick.Checked;
            return true;
        }
    }
}
