using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Navisworks.Api;

namespace PointSpotter
{
    public class GeoDxfOptions
    {
        public bool Solids = true;       // one closed polyface mesh per piece + script -> 3D solids
        public bool Regions = true;      // 2D: script that turns the closed polylines into regions
        public bool Faces = true;        // 3DFACE triangles (when not Solids)
        public bool Edges = true;        // real model edges as LINEs (wireframe / plan linework)
        public bool Flatten;             // Z = 0 (2D plan)
        public bool Outline = true;      // zone boundary polyline
        public bool ByCsi = true;        // layer per CSI section (else per Revit category)
        public bool BySet;               // layer per selection set (overrides ByCsi)
        public bool OutlineOpen;         // zone outline is an open polyline (Line zone)
    }

    /// <summary>
    /// Writes elements' real geometry to an AutoCAD R12 DXF at the reported coordinates: the selected
    /// units plus the calibration shift, i.e. the same coordinate system as the exported points. When the
    /// model came from Revit with Shared Coordinates (or is calibrated), this is the project's shared system.
    /// </summary>
    public static class GeoDxf
    {
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
        public const string LayerOutline = "PCS_ZONE";

        public class Stats { public int Elements, Faces, Lines, Skipped, Meshes, Polylines, Closed; public string Layers, Script; }

        public static Stats Write(string file, IList<ElementInfo> els, IList<V3> outline, GeoDxfOptions o, Action<int, int> progress)
        {
            Stats st = new Stats();
            // layers first (R12 needs the table before the entities)
            Dictionary<ElementInfo, string> layerOf = new Dictionary<ElementInfo, string>();
            List<string> layers = new List<string>();
            foreach (ElementInfo e in els)
            {
                string ly = o.BySet && !string.IsNullOrEmpty(e.Group) ? Sanitize(e.Group) : LayerName(e, o.ByCsi);
                layerOf[e] = ly;
                if (!layers.Contains(ly)) layers.Add(ly);
            }
            layers.Sort(StringComparer.Ordinal);
            bool zone = o.Outline && outline != null && outline.Count >= (o.OutlineOpen ? 2 : 3);

            using (StreamWriter w = new StreamWriter(file, false, Encoding.Default))
            {
                Pair(w, 999, "Spotter Takeoff Studio - zone geometry - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
                Pair(w, 0, "SECTION"); Pair(w, 2, "HEADER");
                Pair(w, 9, "$ACADVER"); Pair(w, 1, "AC1009");
                Pair(w, 0, "ENDSEC");

                Pair(w, 0, "SECTION"); Pair(w, 2, "TABLES");
                Pair(w, 0, "TABLE"); Pair(w, 2, "LTYPE"); Pair(w, 70, "1");
                Pair(w, 0, "LTYPE"); Pair(w, 2, "CONTINUOUS"); Pair(w, 70, "0"); Pair(w, 3, "Solid line");
                Pair(w, 72, "65"); Pair(w, 73, "0"); Pair(w, 40, "0.0");
                Pair(w, 0, "ENDTAB");
                Pair(w, 0, "TABLE"); Pair(w, 2, "LAYER"); Pair(w, 70, (layers.Count + 1).ToString(Ci));
                if (zone) Layer(w, LayerOutline, 30);
                for (int i = 0; i < layers.Count; i++) Layer(w, layers[i], Palette[i % Palette.Length]);
                Pair(w, 0, "ENDTAB");
                Pair(w, 0, "ENDSEC");

                Pair(w, 0, "SECTION"); Pair(w, 2, "ENTITIES");
                if (zone)
                {
                    Pair(w, 0, "POLYLINE"); Pair(w, 8, LayerOutline); Pair(w, 66, "1");
                    Xyz(w, 10, 0, 0, 0);
                    // 1 = closed (not for a Line zone), 8 = 3D polyline (the corners keep their Z)
                    Pair(w, 70, ((o.OutlineOpen ? 0 : 1) + (o.Flatten ? 0 : 8)).ToString(Ci));
                    foreach (V3 v in outline)
                    {
                        V3 c = SpotterState.Out(v);
                        Pair(w, 0, "VERTEX"); Pair(w, 8, LayerOutline); Xyz(w, 10, c.X, c.Y, o.Flatten ? 0 : c.Z);
                    }
                    Pair(w, 0, "SEQEND"); Pair(w, 8, LayerOutline);
                }

                double angle = SpotterState.Settings.FeatureAngle;
                List<V3> tris = new List<V3>(), edges = new List<V3>(), planSegs = new List<V3>();
                int done = 0;
                foreach (ElementInfo e in els)
                {
                    if (progress != null && done % 20 == 0) progress(done, els.Count);
                    done++;
                    string ly = layerOf[e];
                    bool any = false;
                    int pieces = 0;
                    foreach (ModelItem g in e.Item.DescendantsAndSelf)
                    {
                        if (!g.HasGeometry) continue;
                        if (++pieces > 2000) break;
                        tris.Clear(); edges.Clear();
                        string note;
                        try { note = Snapper.ExportGeometry(g, angle, tris, edges); }
                        catch (Exception ex) { note = ex.Message; }
                        if (note != null) continue;
                        any = true;
                        if (o.Flatten)
                        {
                            // plan: all pieces of the element are chained together below
                            for (int s = 0; s < edges.Count; s++) planSegs.Add(SpotterState.Out(edges[s]));
                            continue;
                        }
                        if (o.Solids) WritePolyface(w, ly, tris, st);
                        else if (o.Faces)
                            for (int t = 0; t + 2 < tris.Count; t += 3)
                            {
                                V3 a = SpotterState.Out(tris[t]), b = SpotterState.Out(tris[t + 1]), c = SpotterState.Out(tris[t + 2]);
                                Pair(w, 0, "3DFACE"); Pair(w, 8, ly);
                                Xyz(w, 10, a.X, a.Y, a.Z); Xyz(w, 11, b.X, b.Y, b.Z); Xyz(w, 12, c.X, c.Y, c.Z); Xyz(w, 13, c.X, c.Y, c.Z);
                                st.Faces++;
                            }
                        if (o.Edges)
                            for (int s = 0; s + 1 < edges.Count; s += 2)
                            {
                                V3 a = SpotterState.Out(edges[s]), b = SpotterState.Out(edges[s + 1]);
                                Pair(w, 0, "LINE"); Pair(w, 8, ly);
                                Xyz(w, 10, a.X, a.Y, a.Z); Xyz(w, 11, b.X, b.Y, b.Z);
                                st.Lines++;
                            }
                    }
                    if (o.Flatten && planSegs.Count > 0) WritePlan(w, ly, planSegs, st);
                    planSegs.Clear();
                    if (any) st.Elements++; else st.Skipped++;
                }
                Pair(w, 0, "ENDSEC");
                Pair(w, 0, "EOF");
            }
            st.Layers = layers.Count + (zone ? 1 : 0) + " layers";

            // AutoCAD script that turns the meshes into 3D solids / the closed polylines into regions
            string scr = null;
            if (o.Solids && !o.Flatten && st.Meshes > 0)
                scr = "; Spotter Takeoff Studio: convert the element meshes to 3D solids\r\n" +
                      "_.UNDO _BEGIN\r\n" +
                      "_.FACETERSMOOTHLEV 0\r\n" +       // MESHSMOOTH without smoothing: keeps the exact shape
                      "_.SMOOTHMESHCONVERT 2\r\n" +      // faceted solid, coplanar faces merged
                      "_.MESHSMOOTH _ALL \r\n" +
                      "_.CONVTOSOLID _ALL \r\n" +
                      "_.UNDO _END\r\n" +
                      "_.ZOOM _E\r\n";
            else if (o.Flatten && o.Regions && st.Closed > 0)
                scr = "; Spotter Takeoff Studio: convert the closed plan polylines to regions\r\n" +
                      "_.UNDO _BEGIN\r\n" +
                      "_.REGION _ALL \r\n" +
                      "_.UNDO _END\r\n" +
                      "_.ZOOM _E\r\n";
            if (scr != null)
            {
                st.Script = Path.ChangeExtension(file, null) + (o.Flatten ? "_to_regions.scr" : "_to_solids.scr");
                File.WriteAllText(st.Script, scr, Encoding.Default);
            }

            Log.Info("geometry DXF: " + file + " - " + st.Elements + " elements, " + st.Meshes + " meshes, " + st.Faces + " faces, " +
                     st.Polylines + " polylines (" + st.Closed + " closed), " + st.Lines + " lines, " + st.Skipped + " skipped");
            return st;
        }

        /// <summary>
        /// One POLYFACE MESH per geometry piece with welded vertices, so a closed Revit solid stays a closed
        /// (watertight) mesh that AutoCAD can convert to a 3D solid. R12 limits a mesh to 32767 vertices.
        /// </summary>
        static void WritePolyface(StreamWriter w, string layer, List<V3> tris, Stats st)
        {
            const int MaxV = 32000;
            Dictionary<string, int> index = new Dictionary<string, int>();
            List<V3> verts = new List<V3>();
            List<int> faces = new List<int>();
            for (int t = 0; t + 2 < tris.Count; t += 3)
            {
                if (verts.Count > MaxV - 3) { FlushMesh(w, layer, verts, faces, st); index.Clear(); }
                int a = Weld(index, verts, SpotterState.Out(tris[t]));
                int b = Weld(index, verts, SpotterState.Out(tris[t + 1]));
                int c = Weld(index, verts, SpotterState.Out(tris[t + 2]));
                if (a == b || b == c || a == c) continue;   // degenerate after welding
                faces.Add(a); faces.Add(b); faces.Add(c);
            }
            FlushMesh(w, layer, verts, faces, st);
        }

        static int Weld(Dictionary<string, int> index, List<V3> verts, V3 p)
        {
            string k = Math.Round(p.X, 5).ToString("R", Ci) + "|" + Math.Round(p.Y, 5).ToString("R", Ci) + "|" + Math.Round(p.Z, 5).ToString("R", Ci);
            int i;
            if (index.TryGetValue(k, out i)) return i;
            index[k] = verts.Count;
            verts.Add(p);
            return verts.Count - 1;
        }

        static void FlushMesh(StreamWriter w, string layer, List<V3> verts, List<int> faces, Stats st)
        {
            if (faces.Count >= 3)
            {
                Pair(w, 0, "POLYLINE"); Pair(w, 8, layer); Pair(w, 66, "1");
                Xyz(w, 10, 0, 0, 0);
                Pair(w, 70, "64");                                   // polyface mesh
                Pair(w, 71, verts.Count.ToString(Ci));
                Pair(w, 72, (faces.Count / 3).ToString(Ci));
                foreach (V3 v in verts)
                {
                    Pair(w, 0, "VERTEX"); Pair(w, 8, layer); Xyz(w, 10, v.X, v.Y, v.Z); Pair(w, 70, "192");
                }
                for (int f = 0; f + 2 < faces.Count; f += 3)
                {
                    Pair(w, 0, "VERTEX"); Pair(w, 8, layer); Xyz(w, 10, 0, 0, 0); Pair(w, 70, "128");
                    Pair(w, 71, (faces[f] + 1).ToString(Ci)); Pair(w, 72, (faces[f + 1] + 1).ToString(Ci)); Pair(w, 73, (faces[f + 2] + 1).ToString(Ci));
                }
                Pair(w, 0, "SEQEND"); Pair(w, 8, layer);
                st.Meshes++;
                st.Faces += faces.Count / 3;
            }
            verts.Clear();
            faces.Clear();
        }

        /// <summary>
        /// Plan view of one element: edges flattened to Z = 0, duplicates removed (top and bottom edges
        /// coincide), joined end to end into POLYLINEs, closed where they form a loop, straight runs simplified.
        /// </summary>
        static void WritePlan(StreamWriter w, string layer, List<V3> segs, Stats st)
        {
            Dictionary<string, int> index = new Dictionary<string, int>();
            List<V3> nodes = new List<V3>();
            HashSet<long> seen = new HashSet<long>();
            Dictionary<int, List<int>> adj = new Dictionary<int, List<int>>();
            for (int s = 0; s + 1 < segs.Count; s += 2)
            {
                int a = Weld(index, nodes, new V3(segs[s].X, segs[s].Y, 0));
                int b = Weld(index, nodes, new V3(segs[s + 1].X, segs[s + 1].Y, 0));
                if (a == b) continue;                                     // vertical edge: a dot in plan
                long key = (long)Math.Min(a, b) * 100000000L + Math.Max(a, b);
                if (!seen.Add(key)) continue;
                Link(adj, a, b); Link(adj, b, a);
            }

            // open chains start at ends / junctions, then what is left are closed loops
            List<int> starts = adj.Keys.Where(k => adj[k].Count != 2).ToList();
            starts.AddRange(adj.Keys.Where(k => adj[k].Count == 2));
            foreach (int s0 in starts)
            {
                while (adj.ContainsKey(s0) && adj[s0].Count > 0)
                {
                    List<int> chain = new List<int> { s0 };
                    int cur = s0;
                    while (adj.ContainsKey(cur) && adj[cur].Count > 0)
                    {
                        int nx = adj[cur][0];
                        Unlink(adj, cur, nx);
                        chain.Add(nx);
                        cur = nx;
                        if (cur == s0) break;
                        if (adj[cur].Count != 1) break;               // junction: stop here (rest starts a new chain)
                    }
                    bool closed = chain.Count > 3 && chain[chain.Count - 1] == chain[0];
                    if (closed) chain.RemoveAt(chain.Count - 1);
                    List<V3> pts = Simplify(chain.Select(i => nodes[i]).ToList(), closed);
                    if (pts.Count < 2) continue;
                    Pair(w, 0, "POLYLINE"); Pair(w, 8, layer); Pair(w, 66, "1");
                    Xyz(w, 10, 0, 0, 0);
                    Pair(w, 70, closed ? "1" : "0");
                    foreach (V3 p in pts) { Pair(w, 0, "VERTEX"); Pair(w, 8, layer); Xyz(w, 10, p.X, p.Y, 0); }
                    Pair(w, 0, "SEQEND"); Pair(w, 8, layer);
                    st.Polylines++;
                    if (closed) st.Closed++;
                }
            }
        }

        static void Link(Dictionary<int, List<int>> adj, int a, int b)
        {
            List<int> l;
            if (!adj.TryGetValue(a, out l)) adj[a] = l = new List<int>();
            l.Add(b);
        }

        static void Unlink(Dictionary<int, List<int>> adj, int a, int b)
        {
            adj[a].Remove(b);
            List<int> l;
            if (adj.TryGetValue(b, out l)) l.Remove(a);
        }

        /// <summary>Drops vertices that lie on a straight run (tessellation splits).</summary>
        static List<V3> Simplify(List<V3> p, bool closed)
        {
            if (p.Count < 3) return p;
            List<V3> r = new List<V3>();
            int n = p.Count;
            for (int i = 0; i < n; i++)
            {
                bool end = !closed && (i == 0 || i == n - 1);
                if (!end)
                {
                    V3 a = p[(i - 1 + n) % n], b = p[i], c = p[(i + 1) % n];
                    double ux = b.X - a.X, uy = b.Y - a.Y, vx = c.X - b.X, vy = c.Y - b.Y;
                    double lu = Math.Sqrt(ux * ux + uy * uy), lv = Math.Sqrt(vx * vx + vy * vy);
                    if (lu > 0 && lv > 0 && Math.Abs(ux * vy - uy * vx) / (lu * lv) < 1e-4 && ux * vx + uy * vy > 0) continue;
                }
                r.Add(p[i]);
            }
            return r;
        }

        // distinct, readable ACI colours
        static readonly int[] Palette = { 1, 3, 5, 6, 4, 2, 30, 140, 210, 40, 92, 160, 230, 50, 120, 180, 11, 71, 251, 32 };

        /// <summary>R12 layer names: up to 31 characters of A-Z 0-9 _ - $.</summary>
        static string LayerName(ElementInfo e, bool byCsi)
        {
            string raw = byCsi && !string.IsNullOrEmpty(e.CsiCode)
                ? e.CsiCode.Replace(" ", "") + "_" + (e.CsiTitle ?? "")
                : (string.IsNullOrEmpty(e.Category) ? "OTHER" : e.Category);
            return Sanitize(raw);
        }

        static string Sanitize(string raw)
        {
            StringBuilder b = new StringBuilder();
            foreach (char ch in raw.ToUpperInvariant())
            {
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '$') b.Append(ch);
                else if (b.Length > 0 && b[b.Length - 1] != '_') b.Append('_');
            }
            string s = b.ToString().Trim('_');
            if (s.Length > 31) s = s.Substring(0, 31).TrimEnd('_');
            return s.Length == 0 ? "OTHER" : s;
        }

        static void Layer(StreamWriter w, string name, int color)
        {
            Pair(w, 0, "LAYER"); Pair(w, 2, name); Pair(w, 70, "0"); Pair(w, 62, color.ToString(Ci)); Pair(w, 6, "CONTINUOUS");
        }

        static void Xyz(StreamWriter w, int code, double x, double y, double z)
        {
            Pair(w, code, Num(x)); Pair(w, code + 10, Num(y)); Pair(w, code + 20, Num(z));
        }

        static string Num(double v) { return v.ToString("0.0#########", Ci); }

        static void Pair(StreamWriter w, int code, string value)
        {
            w.Write(code.ToString(Ci).PadLeft(3)); w.Write("\r\n"); w.Write(value); w.Write("\r\n");
        }
    }
}
