using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PointSpotter
{
    /// <summary>One closed outline read from a DXF, in drawing units (before placement).</summary>
    public class DxfZone
    {
        public string Name, Layer;
        /// <summary>Metres per drawing unit of the drawing it came from (0 = unknown).</summary>
        public double MetersPerUnit;
        /// <summary>Floor this outline belongs to (one drawing per floor: given at import, e.g. the file name), null = none.</summary>
        public string Floor;
        /// <summary>The text found inside the outline (null when none).</summary>
        public string Text;
        public List<V3> Points = new List<V3>();   // plan outline, drawing units (Z = the outline's elevation)
        public bool Circle;
        public bool Ticked = true;
        public double Area { get { return Math.Abs(SignedArea(Points)); } }
        public double Z { get { return Points.Count == 0 ? 0 : Points.Average(p => p.Z); } }

        public static double SignedArea(List<V3> p)
        {
            double a = 0;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) a += (p[j].X * p[i].Y - p[i].X * p[j].Y);
            return a / 2;
        }
    }

    public class DxfZoneFile
    {
        public string File;
        public int InsUnits;                 // $INSUNITS (0 = unitless)
        /// <summary>Set when the declared units did not fit the outlines and other units were taken.</summary>
        public string UnitNote;
        public List<DxfZone> Zones = new List<DxfZone>();
        public int Texts, Skipped;
        /// <summary>Outlines skipped because their layer is off / frozen (or the entity is invisible) in the drawing.</summary>
        public int HiddenSkipped;
        public HashSet<string> HiddenLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The unit name the drawing declares ($INSUNITS), null when unitless.</summary>
        public string DeclaredUnit
        {
            get
            {
                switch (InsUnits)
                {
                    case 1: return "Inches";
                    case 2: return "Feet";
                    case 4: return "Millimeters";
                    case 5: return "Centimeters";
                    case 6: return "Meters";
                    default: return null;
                }
            }
        }
    }

    /// <summary>
    /// Reads zone outlines from an ASCII DXF (any AutoCAD version): closed LWPOLYLINE / POLYLINE (arcs from
    /// bulges included), CIRCLE, and closed loops of LINEs on one layer. A TEXT / MTEXT inside an outline names
    /// the zone; otherwise it is named after its layer. Model space only.
    /// </summary>
    public static class ZoneImport
    {
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

        class Ent
        {
            public string Type;
            public List<KeyValuePair<int, string>> P = new List<KeyValuePair<int, string>>();
            public string Get(int code) { foreach (var kv in P) if (kv.Key == code) return kv.Value; return null; }
            public double D(int code, double def = 0)
            {
                string s = Get(code);
                double v;
                return s != null && double.TryParse(s.Trim(), NumberStyles.Float, Ci, out v) ? v : def;
            }
            public int I(int code) { return (int)D(code); }
            public string Layer { get { return (Get(8) ?? "0").Trim(); } }
            public bool PaperSpace { get { return I(67) == 1; } }
        }

        public static DxfZoneFile Read(string file)
        {
            byte[] head = new byte[22];
            using (FileStream fs = File.OpenRead(file)) fs.Read(head, 0, head.Length);
            if (Encoding.ASCII.GetString(head).StartsWith("AutoCAD Binary DXF"))
                throw new InvalidDataException("This is a binary DXF. Save it from AutoCAD as an ASCII DXF (SAVEAS > DXF, not binary).");

            string[] lines = File.ReadAllLines(file, Encoding.Default);
            List<KeyValuePair<int, string>> pairs = new List<KeyValuePair<int, string>>();
            for (int i = 0; i + 1 < lines.Length; i += 2)
            {
                int code;
                if (!int.TryParse(lines[i].Trim(), out code)) { i--; continue; }   // tolerate a stray line
                pairs.Add(new KeyValuePair<int, string>(code, lines[i + 1]));
            }

            DxfZoneFile r = new DxfZoneFile { File = file };
            // header: $INSUNITS
            for (int i = 0; i + 1 < pairs.Count; i++)
                if (pairs[i].Key == 9 && pairs[i].Value.Trim() == "$INSUNITS") { int u; if (int.TryParse(pairs[i + 1].Value.Trim(), out u)) r.InsUnits = u; break; }

            // layer table: layers that are off (negative colour) or frozen (flag 1) are not shown in AutoCAD -> not zones
            for (int i = 0; i < pairs.Count; i++)
            {
                if (pairs[i].Key != 0 || pairs[i].Value.Trim() != "LAYER") continue;
                string name = null; int color = 7, flags = 0;
                for (int j = i + 1; j < pairs.Count && pairs[j].Key != 0; j++)
                {
                    int iv;
                    if (pairs[j].Key == 2) name = pairs[j].Value.Trim();
                    else if (pairs[j].Key == 62 && int.TryParse(pairs[j].Value.Trim(), out iv)) color = iv;
                    else if (pairs[j].Key == 70 && int.TryParse(pairs[j].Value.Trim(), out iv)) flags = iv;
                }
                if (name != null && (color < 0 || (flags & 1) != 0)) r.HiddenLayers.Add(name);
            }

            // entities section -> entity list
            List<Ent> ents = new List<Ent>();
            bool inEnt = false;
            Ent cur = null;
            for (int i = 0; i < pairs.Count; i++)
            {
                KeyValuePair<int, string> kv = pairs[i];
                if (kv.Key == 0)
                {
                    string v = kv.Value.Trim();
                    if (v == "SECTION" && i + 1 < pairs.Count && pairs[i + 1].Key == 2 && pairs[i + 1].Value.Trim() == "ENTITIES") { inEnt = true; i++; continue; }
                    if (v == "ENDSEC" && inEnt) { if (cur != null) ents.Add(cur); cur = null; inEnt = false; continue; }
                    if (!inEnt) continue;
                    if (cur != null) ents.Add(cur);
                    cur = new Ent { Type = v };
                    continue;
                }
                if (cur != null) cur.P.Add(kv);
            }

            List<KeyValuePair<V3, string>> texts = new List<KeyValuePair<V3, string>>();
            Dictionary<string, List<V3[]>> lineSegs = new Dictionary<string, List<V3[]>>();
            for (int k = 0; k < ents.Count; k++)
            {
                Ent e = ents[k];
                if (e.PaperSpace) continue;
                if ((r.HiddenLayers.Contains(e.Layer) || e.I(60) == 1) && e.Type != "VERTEX" && e.Type != "SEQEND")
                {
                    if (e.Type == "POLYLINE") while (k + 1 < ents.Count && (ents[k + 1].Type == "VERTEX" || ents[k + 1].Type == "SEQEND")) k++;
                    if (e.Type == "LWPOLYLINE" || e.Type == "POLYLINE" || e.Type == "CIRCLE") r.HiddenSkipped++;
                    continue;
                }
                switch (e.Type)
                {
                    case "LWPOLYLINE": AddLw(r, e); break;
                    case "POLYLINE":
                        {
                            List<Ent> verts = new List<Ent>();
                            while (k + 1 < ents.Count && ents[k + 1].Type == "VERTEX") verts.Add(ents[++k]);
                            if (k + 1 < ents.Count && ents[k + 1].Type == "SEQEND") k++;
                            AddPoly(r, e, verts);
                            break;
                        }
                    case "CIRCLE":
                        {
                            double cx = e.D(10), cy = e.D(20), cz = e.D(30), rad = e.D(40);
                            if (rad <= 0) break;
                            DxfZone z = new DxfZone { Layer = e.Layer, Circle = true };
                            for (int i = 0; i < 72; i++)
                            {
                                double a = i * Math.PI * 2 / 72;
                                z.Points.Add(new V3(cx + rad * Math.Cos(a), cy + rad * Math.Sin(a), cz));
                            }
                            r.Zones.Add(z);
                            break;
                        }
                    case "LINE":
                        {
                            List<V3[]> l;
                            if (!lineSegs.TryGetValue(e.Layer, out l)) lineSegs[e.Layer] = l = new List<V3[]>();
                            l.Add(new[] { new V3(e.D(10), e.D(20), e.D(30)), new V3(e.D(11), e.D(21), e.D(31)) });
                            break;
                        }
                    case "TEXT":
                    case "MTEXT":
                        {
                            string s = e.Type == "MTEXT" ? string.Concat(e.P.Where(p => p.Key == 3).Select(p => p.Value)) + (e.Get(1) ?? "") : (e.Get(1) ?? "");
                            s = CleanText(s);
                            if (s.Length > 0) texts.Add(new KeyValuePair<V3, string>(new V3(e.D(10), e.D(20), e.D(30)), s));
                            break;
                        }
                }
            }
            foreach (KeyValuePair<string, List<V3[]>> kv in lineSegs) ChainLines(r, kv.Key, kv.Value);
            r.Texts = texts.Count;

            // drop degenerate outlines
            r.Zones = r.Zones.Where(z => z.Points.Count >= 3 && z.Area > 1e-9).ToList();

            // names: the text inside the smallest outline that contains it, else "<layer> <n>"
            List<DxfZone> bySize = r.Zones.OrderBy(z => z.Area).ToList();
            foreach (KeyValuePair<V3, string> t in texts)
            {
                DxfZone home = bySize.FirstOrDefault(z => ZoneSelector.InPolygon(t.Key.X, t.Key.Y, z.Points));
                if (home != null && home.Text == null) home.Text = t.Value;
            }
            ApplyNames(r, SpotterState.Settings.ImportNaming);
            Log.Info("zones DXF " + Path.GetFileName(file) + ": " + r.Zones.Count + " outlines, " + texts.Count + " texts, $INSUNITS=" + r.InsUnits);
            return r;
        }

        /// <summary>Naming modes of the imported zones (also the selection set names).</summary>
        public static readonly string[] NamingModes = { "Layer", "Layer + text", "Text inside" };

        /// <summary>
        /// Names every zone: "Layer" = the layer name (several outlines on one layer: "Layer 1", "Layer 2"…
        /// numbered top-left to bottom-right), "Layer + text" = "Layer - text", "Text inside" = the text
        /// (the layer name when the outline has no text). Names stay unique.
        /// </summary>
        public static void ApplyNames(DxfZoneFile r, string mode)
        {
            if (r == null) return;
            bool byText = mode == "Text inside", both = mode == "Layer + text";
            // several floors (one drawing per floor): names start with the floor
            bool floors = r.Zones.Select(z => z.Floor ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
            Func<DxfZone, string> key = z => (floors && !string.IsNullOrEmpty(z.Floor) ? z.Floor + " - " : "") +
                                             (byText ? (z.Text ?? z.Layer) : both && z.Text != null ? z.Layer + " - " + z.Text : z.Layer);
            // how many outlines share each base name -> number only those
            Dictionary<string, List<DxfZone>> groups = new Dictionary<string, List<DxfZone>>(StringComparer.OrdinalIgnoreCase);
            foreach (DxfZone z in r.Zones)
            {
                string k = key(z);
                List<DxfZone> g;
                if (!groups.TryGetValue(k, out g)) groups[k] = g = new List<DxfZone>();
                g.Add(z);
            }
            foreach (KeyValuePair<string, List<DxfZone>> kv in groups)
            {
                if (kv.Value.Count == 1) { kv.Value[0].Name = kv.Key; continue; }
                // reading order: rows from the top, left to right inside a row
                List<DxfZone> ordered = kv.Value.OrderByDescending(z => Math.Round(Centre(z).Y, 1)).ThenBy(z => Centre(z).X).ToList();
                for (int i = 0; i < ordered.Count; i++) ordered[i].Name = kv.Key + " " + (i + 1);
            }
            HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DxfZone z in r.Zones)
            {
                string baseName = z.Name;
                for (int k = 2; !used.Add(z.Name); k++) z.Name = baseName + " (" + k + ")";
            }
        }

        static V3 Centre(DxfZone z)
        {
            if (z.Points.Count == 0) return new V3(0, 0, 0);
            return new V3(z.Points.Average(p => p.X), z.Points.Average(p => p.Y), 0);
        }

        static readonly string[] UnitNames = { "Meters", "Millimeters", "Centimeters", "Feet", "Inches" };
        static readonly int[] UnitCodes = { 6, 4, 5, 2, 1 };

        public static int UnitCode(string unit)
        {
            int i = Array.IndexOf(UnitNames, unit);
            return i < 0 ? 0 : UnitCodes[i];
        }

        /// <summary>
        /// Many DWG templates declare Inches while the plan is drawn in metres (or the other way round). When the biggest
        /// outline is not a believable zone size (4 m² … 5 km²) in the declared units, the first units that give one are
        /// taken (metres first). Every outline gets the metres-per-unit of its drawing.
        /// </summary>
        public static void CheckUnits(DxfZoneFile f, string outUnit) { CheckUnits(f, outUnit, null); }

        /// <param name="modelBox">the model's plan box (raw: min X, min Y, max X, max Y), null = unknown. The right units put the
        /// drawing ON the model: an "Inches" hotel plan read as inches lands 39 times too small, far from the building.</param>
        public static void CheckUnits(DxfZoneFile f, string outUnit, double[] modelBox)
        {
            if (f == null) return;
            string declared = f.DeclaredUnit ?? outUnit ?? "Meters";
            double maxA = f.Zones.Count == 0 ? 0 : f.Zones.Max(z => z.Area);
            double mo = SpotterState.MetersPer(outUnit ?? "Meters");
            if (mo <= 0) mo = 1;
            // a floor zone is at least ~25 m² (a 7 m² "biggest zone" is a plan read in the wrong units)
            Func<string, bool> sizeOk = u => { double m = SpotterState.MetersPer(u); double a = maxA * m * m; return a >= 25 && a <= 5e6; };
            Func<string, double> onModel = delegate(string u)
            {
                if (modelBox == null || f.Zones.Count == 0) return -1;
                double s = SpotterState.MetersPer(u) / mo;   // drawing units -> reported units
                double w = Math.Max(modelBox[2] - modelBox[0], modelBox[3] - modelBox[1]) * 0.1;
                int inside = 0, n = 0;
                foreach (DxfZone z in f.Zones)
                {
                    if (z.Points.Count == 0) continue;
                    n++;
                    V3 c = SpotterState.In(new V3(z.Points.Average(p => p.X) * s, z.Points.Average(p => p.Y) * s, 0));
                    if (c.X >= modelBox[0] - w && c.X <= modelBox[2] + w && c.Y >= modelBox[1] - w && c.Y <= modelBox[3] + w) inside++;
                }
                return n == 0 ? -1 : (double)inside / n;
            };
            Func<string, bool> fits = u => sizeOk(u) && onModel(u) != 0;
            string use = declared;
            if (f.Zones.Count > 0 && (!fits(declared) || (modelBox != null && onModel(declared) < 0.5)))
            {
                // the units that put most outlines on the model, then a believable size, metres first
                string better = UnitNames.Where(sizeOk).OrderByDescending(u => onModel(u)).FirstOrDefault() ?? UnitNames.FirstOrDefault(fits);
                if (better != null && better != declared)
                {
                    use = better;
                    f.UnitNote = Path.GetFileName(f.File) + ": declares " + (f.DeclaredUnit ?? "no units") + ", but the outlines only fit the model in " + better + " → read as " + better;
                    f.InsUnits = UnitCode(better);
                    Log.Info("units: " + f.UnitNote + " (biggest outline " + maxA.ToString("0.###", CultureInfo.InvariantCulture) + " drawing units²)");
                }
            }
            double mpu = SpotterState.MetersPer(use);
            foreach (DxfZone z in f.Zones) z.MetersPerUnit = mpu;
        }

        static string CleanText(string s)
        {
            s = s.Replace("\\P", " ").Replace("\\~", " ");
            s = Regex.Replace(s, @"\\[A-Za-z][^;\\{}]*;", "");   // \fArial|b0;  \H2.5;  \C1; …
            s = s.Replace("{", "").Replace("}", "").Replace("%%c", "Ø").Replace("%%d", "°").Replace("%%p", "±");
            return Regex.Replace(s, @"\s+", " ").Trim();
        }

        static void AddLw(DxfZoneFile r, Ent e)
        {
            bool closed = (e.I(70) & 1) == 1;
            double elev = e.D(38);
            List<double[]> v = new List<double[]>();   // x, y, bulge
            double[] last = null;
            foreach (var kv in e.P)
            {
                double d;
                if (!double.TryParse(kv.Value.Trim(), NumberStyles.Float, Ci, out d)) continue;
                if (kv.Key == 10) { last = new[] { d, 0, 0 }; v.Add(last); }
                else if (kv.Key == 20 && last != null) last[1] = d;
                else if (kv.Key == 42 && last != null) last[2] = d;
            }
            Finish(r, e.Layer, v, elev, closed);
        }

        static void AddPoly(DxfZoneFile r, Ent e, List<Ent> verts)
        {
            int f = e.I(70);
            if ((f & (16 | 64)) != 0) { r.Skipped++; return; }   // meshes
            bool is3d = (f & 8) != 0;
            double elev = is3d ? 0 : e.D(30);
            List<double[]> v = new List<double[]>();
            double zSum = 0;
            foreach (Ent x in verts)
            {
                if ((x.I(70) & 128) != 0 && (x.I(70) & 64) == 0) continue;   // polyface face record
                v.Add(new[] { x.D(10), x.D(20), x.D(42) });
                zSum += x.D(30);
            }
            if (is3d && v.Count > 0) elev = zSum / v.Count;
            Finish(r, e.Layer, v, elev, (f & 1) == 1);
        }

        /// <summary>Vertices with bulges -> outline (arcs tessellated every ~5°). Open outlines whose ends meet count as closed.</summary>
        static void Finish(DxfZoneFile r, string layer, List<double[]> v, double z, bool closed)
        {
            if (v.Count < 2) { r.Skipped++; return; }
            double[] first = v[0], lastv = v[v.Count - 1];
            double ext = Math.Max(1e-9, v.Max(p => Math.Abs(p[0])) + v.Max(p => Math.Abs(p[1])));
            if (!closed && Math.Abs(first[0] - lastv[0]) + Math.Abs(first[1] - lastv[1]) < ext * 1e-9 && v.Count >= 4) { closed = true; v.RemoveAt(v.Count - 1); }
            if (!closed) { r.Skipped++; return; }
            DxfZone zn = new DxfZone { Layer = layer };
            for (int i = 0; i < v.Count; i++)
            {
                double[] a = v[i], b = v[(i + 1) % v.Count];
                zn.Points.Add(new V3(a[0], a[1], z));
                if (Math.Abs(a[2]) > 1e-9) Arc(zn.Points, a[0], a[1], b[0], b[1], a[2], z);
            }
            r.Zones.Add(zn);
        }

        /// <summary>Points strictly between p1 and p2 along the bulge arc (bulge = tan(sweep / 4), + = counter-clockwise).</summary>
        public static void Arc(List<V3> outp, double x1, double y1, double x2, double y2, double bulge, double z)
        {
            double dx = x2 - x1, dy = y2 - y1, c = Math.Sqrt(dx * dx + dy * dy);
            if (c <= 0) return;
            double sweep = 4 * Math.Atan(bulge);
            double rad = c / (2 * Math.Sin(Math.Abs(sweep) / 2));
            double mx = (x1 + x2) / 2, my = (y1 + y2) / 2;
            double off = (c / 2) * (1 - bulge * bulge) / (2 * bulge);   // signed distance midpoint -> centre (left normal)
            double cx = mx - dy / c * off, cy = my + dx / c * off;
            double a1 = Math.Atan2(y1 - cy, x1 - cx);
            int n = Math.Max(2, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 36)));
            for (int i = 1; i < n; i++)
            {
                double a = a1 + sweep * i / n;
                outp.Add(new V3(cx + rad * Math.Cos(a), cy + rad * Math.Sin(a), z));
            }
        }

        /// <summary>Closed loops made of LINE entities on one layer (each node joined to exactly two lines).</summary>
        static void ChainLines(DxfZoneFile r, string layer, List<V3[]> segs)
        {
            Dictionary<string, int> idx = new Dictionary<string, int>();
            List<V3> nodes = new List<V3>();
            Dictionary<int, List<int>> adj = new Dictionary<int, List<int>>();
            Func<V3, int> id = delegate(V3 p)
            {
                string k = Math.Round(p.X, 4).ToString("R", Ci) + "|" + Math.Round(p.Y, 4).ToString("R", Ci);
                int i;
                if (!idx.TryGetValue(k, out i)) { i = nodes.Count; idx[k] = i; nodes.Add(p); adj[i] = new List<int>(); }
                return i;
            };
            foreach (V3[] s in segs)
            {
                int a = id(s[0]), b = id(s[1]);
                if (a == b) continue;
                adj[a].Add(b);
                adj[b].Add(a);
            }
            HashSet<int> done = new HashSet<int>();
            foreach (int start in adj.Keys.ToList())
            {
                if (done.Contains(start) || adj[start].Count != 2) continue;
                List<int> loop = new List<int> { start };
                done.Add(start);
                int prev = start, cur = adj[start][0];
                bool ok = false;
                while (true)
                {
                    if (cur == start) { ok = true; break; }
                    if (adj[cur].Count != 2 || done.Contains(cur)) break;
                    loop.Add(cur);
                    done.Add(cur);
                    int next = adj[cur][0] == prev ? adj[cur][1] : adj[cur][0];
                    prev = cur;
                    cur = next;
                }
                if (!ok || loop.Count < 3) continue;
                DxfZone z = new DxfZone { Layer = layer };
                foreach (int i in loop) z.Points.Add(nodes[i]);
                r.Zones.Add(z);
            }
        }

        /// <summary>
        /// Drawing outline -> zone in model coordinates. The drawing is in the reported (shared) system:
        /// drawing units -> output units (scale), then the inverse of units + calibration. Z: placement elevation (raw).
        /// </summary>
        public static ZoneDef ToZone(DxfZone d, double scaleToOutput, double rawZ)
        {
            ZoneDef z = new ZoneDef { Name = d.Name, Shape = ZoneShape.Polygon };
            foreach (V3 p in d.Points)
            {
                V3 raw = SpotterState.In(new V3(p.X * scaleToOutput, p.Y * scaleToOutput, 0));
                z.Vertices.Add(new V3(raw.X, raw.Y, rawZ));
            }
            z.Picks = new List<V3>(z.Vertices);
            if (d.Circle && z.Vertices.Count >= 3)
            {
                // circle: centre + a point on it (labels show the centre and the radius)
                double cx = z.Vertices.Average(v => v.X), cy = z.Vertices.Average(v => v.Y);
                z.Shape = ZoneShape.Circle;
                z.Picks = new List<V3> { new V3(cx, cy, rawZ), z.Vertices[0] };
            }
            return z;
        }
    }
}
