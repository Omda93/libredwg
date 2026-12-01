using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;

namespace PointSpotter
{
    /// <summary>One part of the model a selection set is divided into: a plan outline (null = everywhere) and a height band (raw units).</summary>
    public class Slice
    {
        public string Name;
        /// <summary>What the part is: a zone, a floor, a bay / height band (null = not divided that way).</summary>
        public string Zone, Floor, Part;
        public List<V3> Poly;
        public double ZMin = double.NegativeInfinity, ZMax = double.PositiveInfinity;
    }

    /// <summary>
    /// Divide / slice: the share of each element in each slice. Elements wholly inside a slice count fully there;
    /// elements crossing slice boundaries are cut by their real geometry (triangle areas), like the zone split.
    /// </summary>
    public static class Slicer
    {
        public enum By { Floors, Zones, Grid, Height }

        // ------------------------------------------------------------------ slice definitions

        /// <summary>Model levels as horizontal slices (the lowest one also takes what is below it: foundations).</summary>
        public static List<Slice> Floors(List<LevelBand> levels)
        {
            List<Slice> l = new List<Slice>();
            for (int i = 0; i < levels.Count; i++)
                l.Add(new Slice { Name = levels[i].Name, Floor = levels[i].Name, ZMin = i == 0 ? double.NegativeInfinity : levels[i].Elevation, ZMax = levels[i].Top });
            return l;
        }

        /// <summary>Imported zones (plan outlines, any height).</summary>
        public static List<Slice> Zones(IEnumerable<ZoneDef> zones)
        {
            return zones.Where(z => z.Vertices.Count >= 3).Select(z => new Slice { Name = z.Name, Zone = z.Name, Poly = new List<V3>(z.Vertices) }).ToList();
        }

        /// <summary>Plan bays of dx × dy (reported units) covering the box: columns A, B… along X, rows 1, 2… along Y.</summary>
        public static List<Slice> Grid(V3 repMin, V3 repMax, double dx, double dy, int max)
        {
            List<Slice> l = new List<Slice>();
            double x0 = Math.Floor(repMin.X / dx) * dx, y0 = Math.Floor(repMin.Y / dy) * dy;
            int nx = Math.Max(1, (int)Math.Ceiling((repMax.X - x0) / dx - 1e-9)), ny = Math.Max(1, (int)Math.Ceiling((repMax.Y - y0) / dy - 1e-9));
            if ((long)nx * ny > max) return null;
            for (int j = 0; j < ny; j++)
                for (int i = 0; i < nx; i++)
                {
                    double ax = x0 + i * dx, ay = y0 + j * dy;
                    List<V3> p = new List<V3>();
                    foreach (double[] c in new[] { new[] { ax, ay }, new[] { ax + dx, ay }, new[] { ax + dx, ay + dy }, new[] { ax, ay + dy } })
                    {
                        V3 raw = SpotterState.In(new V3(c[0], c[1], 0));
                        p.Add(new V3(raw.X, raw.Y, 0));
                    }
                    l.Add(new Slice { Name = Column(i) + (j + 1), Part = "Bay " + Column(i) + (j + 1), Poly = p });
                }
            return l;
        }

        static string Column(int i)
        {
            string s = "";
            for (i++; i > 0; i = (i - 1) / 26) s = (char)('A' + (i - 1) % 26) + s;
            return s;
        }

        /// <summary>Horizontal bands of height dz (reported units) covering repMin.Z … repMax.Z.</summary>
        public static List<Slice> Height(double zmin, double zmax, double dz, int max)
        {
            List<Slice> l = new List<Slice>();
            CultureInfo ci = CultureInfo.InvariantCulture;
            double z0 = Math.Floor(zmin / dz) * dz;
            int n = Math.Max(1, (int)Math.Ceiling((zmax - z0) / dz - 1e-9));
            if (n > max) return null;
            string f = "0.###";
            for (int i = 0; i < n; i++)
            {
                double a = z0 + i * dz, b = a + dz;
                l.Add(new Slice
                {
                    Name = "Z " + a.ToString(f, ci) + " to " + b.ToString(f, ci),
                    Part = "Z " + a.ToString(f, ci) + " to " + b.ToString(f, ci),
                    ZMin = SpotterState.In(new V3(0, 0, a)).Z, ZMax = SpotterState.In(new V3(0, 0, b)).Z
                });
            }
            return l;
        }

        /// <summary>Every slice of a × every slice of b ("a / b").</summary>
        public static List<Slice> Cross(List<Slice> a, List<Slice> b)
        {
            List<Slice> l = new List<Slice>();
            foreach (Slice s in a)
                foreach (Slice t in b)
                    l.Add(new Slice
                    {
                        Name = s.Name + " / " + t.Name, Poly = s.Poly ?? t.Poly,
                        Zone = s.Zone ?? t.Zone, Floor = s.Floor ?? t.Floor, Part = s.Part ?? t.Part,
                        ZMin = Math.Max(s.ZMin, t.ZMin), ZMax = Math.Min(s.ZMax, t.ZMax)
                    });
            return l;
        }

        // ------------------------------------------------------------------ shares

        static bool Inside(Slice s, double x, double y, double z)
        {
            if (z < s.ZMin || z >= s.ZMax) return false;
            return s.Poly == null || ZoneSelector.InPolygon(x, y, s.Poly);
        }

        /// <summary>0 = box outside, 1 = box wholly inside, -1 = crosses the slice boundary.</summary>
        static int Classify(Slice s, V3 mn, V3 mx)
        {
            if (mx.Z <= s.ZMin || mn.Z >= s.ZMax) return 0;
            bool zIn = mn.Z >= s.ZMin && mx.Z <= s.ZMax;
            if (s.Poly == null) return zIn ? 1 : -1;
            double px0 = s.Poly.Min(p => p.X), px1 = s.Poly.Max(p => p.X), py0 = s.Poly.Min(p => p.Y), py1 = s.Poly.Max(p => p.Y);
            if (mx.X <= px0 || mn.X >= px1 || mx.Y <= py0 || mn.Y >= py1) return 0;
            int c = 0;
            foreach (double[] k in new[] { new[] { mn.X, mn.Y }, new[] { mx.X, mn.Y }, new[] { mx.X, mx.Y }, new[] { mn.X, mx.Y } })
                if (ZoneSelector.InPolygon(k[0], k[1], s.Poly)) c++;
            bool crosses = ZoneSelector.BoxCrossesPolygon(mn.X, mn.Y, mx.X, mx.Y, s.Poly);
            if (c == 4 && !crosses) return zIn ? 1 : -1;
            if (c == 0 && !crosses) return 0;
            return -1;
        }

        /// <summary>
        /// Share (0…1) of the element in every slice. precise = cut boundary elements by geometry, else the
        /// whole element goes to the slice holding its box centre.
        /// </summary>
        public static double[] Shares(ModelItem it, List<Slice> slices, bool precise)
        {
            double[] r = new double[slices.Count];
            BoundingBox3D b = it.BoundingBox();
            if (b == null || b.IsEmpty) return r;   // no box: listed outside the slices
            V3 mn = V3.From(b.Min), mx = V3.From(b.Max);
            if (!precise)
            {
                double cx = (mn.X + mx.X) / 2, cy = (mn.Y + mx.Y) / 2, cz = (mn.Z + mx.Z) / 2;
                for (int i = 0; i < slices.Count; i++) if (Inside(slices[i], cx, cy, cz)) { r[i] = 1; break; }
                return r;
            }
            List<int> partial = new List<int>();
            for (int i = 0; i < slices.Count; i++)
            {
                int c = Classify(slices[i], mn, mx);
                if (c == 1) { r[i] = 1; return r; }   // wholly in one slice
                if (c == -1) partial.Add(i);
            }
            if (partial.Count == 0) return r;
            // real geometry, read once for all the slices it crosses
            List<V3> tris = new List<V3>(), part = new List<V3>(), edges = new List<V3>();
            int pieces = 0;
            foreach (ModelItem g in it.DescendantsAndSelf)
            {
                if (!g.HasGeometry || ++pieces > 300) continue;
                part.Clear(); edges.Clear();
                try { if (Snapper.ExportGeometry(g, SpotterState.Settings.FeatureAngle, part, edges) != null) continue; }
                catch { continue; }
                tris.AddRange(part);
            }
            if (tris.Count >= 3)
            {
                // a face lying on a slice plane (wall top on the next level) belongs to the element's own side of it
                double cz = (mn.Z + mx.Z) / 2, mpu = SpotterState.MetersPer(SpotterState.UnitsName), nudge = 0.005 / (mpu > 0 ? mpu : 1);
                foreach (int i in partial)
                {
                    Slice s = slices[i];
                    double[] ti = ZoneSelector.TrisShare(tris, delegate(double x, double y, double z) { return Inside(s, x, y, z + (cz > z ? nudge : cz < z ? -nudge : 0)); });
                    r[i] = ti[0] > 0 ? ti[1] / ti[0] : 0;
                }
            }
            else
            {
                // no readable geometry: samples of the box
                const int n = 6;
                int tot = 0;
                int[] hit = new int[slices.Count];
                for (int a = 0; a < n; a++)
                    for (int c = 0; c < n; c++)
                        for (int d = 0; d < n; d++)
                        {
                            double x = mn.X + (mx.X - mn.X) * (a + 0.5) / n, y = mn.Y + (mx.Y - mn.Y) * (c + 0.5) / n, z = mn.Z + (mx.Z - mn.Z) * (d + 0.5) / n;
                            tot++;
                            foreach (int i in partial) if (Inside(slices[i], x, y, z)) hit[i]++;
                        }
                foreach (int i in partial) r[i] = (double)hit[i] / tot;
            }
            // slices that cover the element completely: make the parts add up to exactly 100 %
            double sum = r.Sum();
            if (sum > 0.97 && sum < 1.03) for (int i = 0; i < r.Length; i++) r[i] /= sum;
            return r;
        }

        // ------------------------------------------------------------------ run

        public const string Folder = "ZZ_Slices";
        public const string Outside = "(outside the slices)";

        /// <summary>
        /// Divides every set into the slices: one take-off part per set / slice (Zone = "set / slice"), quantities
        /// of boundary elements cut by their share. Optionally one selection set per set / slice in folder ZZ_Slices.
        /// </summary>
        public static TakeoffResult Run(Document doc, List<KeyValuePair<string, List<ModelItem>>> sets, List<Slice> slices, bool precise,
                                        bool makeSets, Action<string> status, out int setsMade)
        {
            setsMade = 0;
            string model = string.IsNullOrEmpty(doc.FileName) ? "" : Path.GetFileName(doc.FileName);
            List<TakeoffResult> parts = new List<TakeoffResult>();
            int k = 0;
            foreach (KeyValuePair<string, List<ModelItem>> set in sets)
            {
                k++;
                List<ModelItem> items = set.Value;
                List<Dictionary<ModelItem, double>> per = slices.Select(s => new Dictionary<ModelItem, double>()).ToList();
                Dictionary<ModelItem, double> outside = new Dictionary<ModelItem, double>();
                int n = 0;
                foreach (ModelItem it in items)
                {
                    if (++n % 20 == 0) { status("Set " + k + " / " + sets.Count + " '" + set.Key + "': dividing " + n + " / " + items.Count + "…"); System.Windows.Forms.Application.DoEvents(); }
                    double[] sh = Shares(it, slices, precise);
                    double sum = 0;
                    for (int i = 0; i < sh.Length; i++)
                    {
                        if (sh[i] < 0.001) continue;
                        per[i][it] = sh[i];
                        sum += sh[i];
                    }
                    if (sum < 0.99) outside[it] = 1 - sum;
                }
                for (int i = 0; i < slices.Count; i++)
                {
                    if (per[i].Count == 0) continue;
                    string zone = set.Key + " / " + slices[i].Name;
                    status("Set " + k + " / " + sets.Count + ": " + zone + " (" + per[i].Count + " elements)…");
                    System.Windows.Forms.Application.DoEvents();
                    List<ModelItem> inSlice = per[i].Keys.ToList();
                    TakeoffResult r = Takeoff.Run(zone, model, inSlice, per[i]);
                    Slice sl = slices[i];
                    foreach (ElementInfo e in r.Elements)
                    {
                        e.Group = zone;
                        e.SetName = set.Key;
                        e.ZoneName = sl.Zone ?? set.Key;
                        e.FloorFixed = sl.Floor;
                        e.PartName = sl.Part;
                    }
                    parts.Add(r);
                    if (makeSets && ZoneSelector.SaveSet(doc, Folder, zone, inSlice) != null) setsMade++;
                }
                if (outside.Count > 0)
                {
                    string zone = set.Key + " / " + Outside;
                    TakeoffResult r = Takeoff.Run(zone, model, outside.Keys.ToList(), outside);
                    foreach (ElementInfo e in r.Elements) { e.Group = zone; e.SetName = set.Key; e.ZoneName = set.Key; e.PartName = Outside; }
                    if (r.Elements.Count > 0) parts.Add(r);
                }
            }
            return parts.Count == 0 ? null : Takeoff.Merge(sets.Count == 1 ? sets[0].Key + " (divided)" : sets.Count + " sets (divided)", model, parts);
        }

        /// <summary>Reported-coordinate box of the elements (for the grid / height bands).</summary>
        public static bool ReportedBox(IEnumerable<ModelItem> items, out V3 mn, out V3 mx)
        {
            mn = new V3(double.MaxValue, double.MaxValue, double.MaxValue);
            mx = new V3(double.MinValue, double.MinValue, double.MinValue);
            bool any = false;
            foreach (ModelItem it in items)
            {
                BoundingBox3D b = it.BoundingBox();
                if (b == null || b.IsEmpty) continue;
                V3 a = V3.From(b.Min), c = V3.From(b.Max);
                foreach (double x in new[] { a.X, c.X })
                    foreach (double y in new[] { a.Y, c.Y })
                        foreach (double z in new[] { a.Z, c.Z })
                        {
                            V3 o = SpotterState.Out(new V3(x, y, z));
                            mn = new V3(Math.Min(mn.X, o.X), Math.Min(mn.Y, o.Y), Math.Min(mn.Z, o.Z));
                            mx = new V3(Math.Max(mx.X, o.X), Math.Max(mx.Y, o.Y), Math.Max(mx.Z, o.Z));
                            any = true;
                        }
            }
            return any;
        }
    }

    /// <summary>Divide / slice dialog: what the ticked sets are divided by, and how boundary elements are counted.</summary>
    class SliceDialog : ThemedDialog
    {
        readonly RadioButton rbFloors, rbZones, rbGrid, rbHeight, rbPrecise, rbCentre;
        readonly TextBox txtDx, txtDy, txtDz;
        readonly CheckBox cbAlsoFloors, cbSets;
        readonly int levelCount, zoneCount;

        public Slicer.By Mode;
        public double Dx, Dy, Dz;
        public bool AlsoFloors { get { return cbAlsoFloors.Checked && cbAlsoFloors.Enabled; } }
        public bool Precise { get { return rbPrecise.Checked; } }
        public bool MakeSets { get { return cbSets.Checked; } }

        public SliceDialog(int sets, int levels, int zones, string unit, Theme theme)
            : base("Divide " + sets + " selection set" + (sets == 1 ? "" : "s") + " into parts", "Divide + take-off", theme)
        {
            levelCount = levels;
            zoneCount = zones;
            Font semi = new Font("Segoe UI Semibold", 9.5f);
            Body.Controls.Add(new Label { Text = "Divide by", AutoSize = true, Font = semi, Margin = new Padding(0, 0, 0, 2) });
            rbFloors = new RadioButton { Text = "Floors (the model levels: " + levels + ")", AutoSize = true, Enabled = levels > 0 };
            rbZones = new RadioButton { Text = "Imported zones (Import Zones tab, ticked: " + zones + ")", AutoSize = true, Enabled = zones > 0 };
            FlowLayoutPanel gr = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            rbGrid = new RadioButton { Text = "Plan grid (bays) every", AutoSize = true, Margin = new Padding(3, 5, 6, 2) };
            txtDx = Num(unit == "Millimeters" ? "6000" : "6");
            txtDy = Num(unit == "Millimeters" ? "6000" : "6");
            gr.Controls.Add(rbGrid); gr.Controls.Add(Lbl("X")); gr.Controls.Add(txtDx); gr.Controls.Add(Lbl("Y")); gr.Controls.Add(txtDy); gr.Controls.Add(Lbl(unit));
            FlowLayoutPanel hr = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            rbHeight = new RadioButton { Text = "Height bands every", AutoSize = true, Margin = new Padding(3, 5, 6, 2) };
            txtDz = Num(unit == "Millimeters" ? "1000" : "1");
            hr.Controls.Add(rbHeight); hr.Controls.Add(txtDz); hr.Controls.Add(Lbl(unit + " (e.g. pours / lifts)"));
            RadioButton[] all = { rbFloors, rbZones, rbGrid, rbHeight };
            foreach (RadioButton rb in all)
            {
                RadioButton me = rb;
                me.CheckedChanged += delegate { if (me.Checked) foreach (RadioButton o in all) if (o != me) o.Checked = false; Sync(); };
            }
            Body.Controls.Add(rbFloors); Body.Controls.Add(rbZones); Body.Controls.Add(gr); Body.Controls.Add(hr);
            cbAlsoFloors = new CheckBox { Text = "… and each part by floor too (zone / bay × level)", AutoSize = true, Margin = new Padding(22, 2, 3, 6), Enabled = levels > 0 };
            Body.Controls.Add(cbAlsoFloors);

            Body.Controls.Add(new Label { Text = "Elements crossing a boundary", AutoSize = true, Font = semi, Margin = new Padding(0, 6, 0, 2) });
            rbPrecise = new RadioButton { Text = "Cut them: each part gets its share of the quantity (precise, slower)", AutoSize = true, Checked = true };
            rbCentre = new RadioButton { Text = "Whole elements: each goes to the part holding its centre (fast)", AutoSize = true };
            Body.Controls.Add(rbPrecise); Body.Controls.Add(rbCentre);
            Body.Controls.Add(Note("Cut = by the element's real geometry (as the zone split): a wall across two floors is 60 % / 40 %, " +
                                   "a slab across bays is shared by area. Counted items (doors, fixtures…) are not cut: they go to the part holding most of them. " +
                                   "Whatever is outside every part is listed as " + Slicer.Outside + ", so the totals match the set."));
            cbSets = new CheckBox { Text = "Create a selection set per part (folder " + Slicer.Folder + ": \"set / part\")", AutoSize = true, Checked = true, Margin = new Padding(3, 4, 3, 4) };
            Body.Controls.Add(cbSets);

            if (levels > 0) rbFloors.Checked = true; else if (zones > 0) rbZones.Checked = true; else rbGrid.Checked = true;
            Sync();
        }

        TextBox Num(string v) { return new TextBox { Width = 70, Text = v, BackColor = T.Surface, ForeColor = T.Text }; }
        static Label Lbl(string t) { return new Label { Text = t, AutoSize = true, Margin = new Padding(4, 6, 4, 0) }; }

        void Sync()
        {
            txtDx.Enabled = txtDy.Enabled = rbGrid.Checked;
            txtDz.Enabled = rbHeight.Checked;
            cbAlsoFloors.Enabled = levelCount > 0 && (rbZones.Checked || rbGrid.Checked);
        }

        static bool Pos(TextBox t, out double v)
        {
            return double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0;
        }

        protected override bool Validate()
        {
            Mode = rbFloors.Checked ? Slicer.By.Floors : rbZones.Checked ? Slicer.By.Zones : rbGrid.Checked ? Slicer.By.Grid : Slicer.By.Height;
            if (Mode == Slicer.By.Grid && (!Pos(txtDx, out Dx) || !Pos(txtDy, out Dy))) { MessageBox.Show(this, "Type the bay sizes (X and Y, greater than 0)."); return false; }
            if (Mode == Slicer.By.Height && !Pos(txtDz, out Dz)) { MessageBox.Show(this, "Type the band height (greater than 0)."); return false; }
            return true;
        }
    }
}
