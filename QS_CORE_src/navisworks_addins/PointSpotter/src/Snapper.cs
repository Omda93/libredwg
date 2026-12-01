using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using ComApiBridge = Autodesk.Navisworks.Api.ComApi.ComApiBridge;
using ComApi = Autodesk.Navisworks.Api.Interop.ComApi;

namespace PointSpotter
{
    public enum SnapKind { Surface, Edge, Midpoint, Endpoint, Intersection, Center, Native }

    public class SnapResult
    {
        public V3 Point;
        public SnapKind Kind;
        public ModelItem Item;
        public bool HasEdge, HasEdge2;
        public V3 EdgeA, EdgeB, Edge2A, Edge2B;
        /// <summary>Circle outline for a Center snap.</summary>
        public List<V3> Loop;
        /// <summary>Why snapping was not possible on this element (shown in the panel).</summary>
        public string Note;
        /// <summary>Snapped on an imported zone (its name), null = on the model.</summary>
        public string Zone;
    }

    /// <summary>Real model edges/corners of one element, in world coordinates.</summary>
    class MeshData
    {
        public readonly List<V3> Corners = new List<V3>();
        public readonly List<V3> Midpoints = new List<V3>();
        public readonly List<V3> SegA = new List<V3>();   // feature segments (as tessellated)
        public readonly List<V3> SegB = new List<V3>();
        public readonly List<V3> MergedA = new List<V3>(); // straight edges after merging collinear pieces
        public readonly List<V3> MergedB = new List<V3>();
        public readonly List<V3> Centers = new List<V3>();        // circle centres
        public readonly List<List<V3>> Loops = new List<List<V3>>(); // their outlines
        public double Diagonal;
        public string Note;

        // origin-shift refinement (only when the geometry had to be shifted onto the model)
        public List<V3> Tris;
        public bool Shifted;
        public V3 Applied;
        public readonly double[] A = new double[9];
        public readonly double[] B = new double[3];
        public int Constraints;
        public readonly List<V3> ConstraintPoints = new List<V3>();

        /// <summary>Moves every stored point by d (used when the shift estimate improves).</summary>
        public void Translate(V3 d)
        {
            foreach (List<V3> l in new[] { Corners, Midpoints, SegA, SegB, MergedA, MergedB, Centers, Tris })
                if (l != null) for (int i = 0; i < l.Count; i++) l[i] = l[i] + d;
            foreach (List<V3> loop in Loops) for (int i = 0; i < loop.Count; i++) loop[i] = loop[i] + d;
        }
    }

    /// <summary>Raw fragment geometry in fragment-local coordinates plus its COM matrix.</summary>
    class FragGeom
    {
        public double[] M = new double[16];
        public readonly List<V3> Tris = new List<V3>();
        public readonly List<V3> Lines = new List<V3>();
        public readonly List<V3> Snaps = new List<V3>();
    }

    /// <summary>Receives the tessellated primitives of one fragment from the COM API.</summary>
    class PrimCollector : ComApi.InwSimplePrimitivesCB
    {
        public FragGeom Current;
        public int Total;
        public int Limit = 400000;
        public bool Truncated;

        static V3 Read(ComApi.InwSimpleVertex v)
        {
            Array c = (Array)(object)v.coord;
            int lb = c.GetLowerBound(0);
            return new V3(Convert.ToDouble(c.GetValue(lb)), Convert.ToDouble(c.GetValue(lb + 1)), Convert.ToDouble(c.GetValue(lb + 2)));
        }

        public void Triangle(ComApi.InwSimpleVertex v1, ComApi.InwSimpleVertex v2, ComApi.InwSimpleVertex v3)
        {
            if (Total > Limit) { Truncated = true; return; }
            Total += 3;
            Current.Tris.Add(Read(v1)); Current.Tris.Add(Read(v2)); Current.Tris.Add(Read(v3));
        }

        public void Line(ComApi.InwSimpleVertex v1, ComApi.InwSimpleVertex v2)
        {
            Current.Lines.Add(Read(v1)); Current.Lines.Add(Read(v2));
        }

        public void Point(ComApi.InwSimpleVertex v1) { Current.Snaps.Add(Read(v1)); }

        public void SnapPoint(ComApi.InwSimpleVertex v1) { Current.Snaps.Add(Read(v1)); }
    }

    public static class Snapper
    {
        static readonly Dictionary<ModelItem, MeshData> cache = new Dictionary<ModelItem, MeshData>();
        static readonly Queue<ModelItem> cacheOrder = new Queue<ModelItem>();
        const int CacheSize = 64;
        const int MaxFragments = 3000;

        public static void ClearCache()
        {
            cache.Clear();
            cacheOrder.Clear();
        }

        /// <summary>World point -> screen pixels (same space as the overlay). Null when off screen.</summary>
        public static ProjectionResult Project(View view, V3 p)
        {
            using (Point3D pt = p.ToPoint3D())
                return view.ProjectPoint(pt, false, true);
        }

        /// <summary>
        /// Maps mouse pixels to overlay pixels. Learned from every pick whose hit lies exactly under
        /// the cursor (overlay X = mouse X; overlay Y is either mouse Y or flipped).
        /// </summary>
        static bool mapKnown, mapFlipped;
        static double mapHeight;

        static void LearnMap(int x, int y, ProjectionResult p)
        {
            if (Math.Abs(p.X - x) > 2) return;
            if (Math.Abs(p.Y - y) <= 2) { mapKnown = true; mapFlipped = false; }
            else { mapKnown = true; mapFlipped = true; mapHeight = p.Y + y; }
        }

        /// <summary>
        /// Overlay pixels -> mouse pixels (for picking a ray through a marker). The mapping is learned from
        /// picks; if none happened yet, one pick at the view centre teaches it.
        /// </summary>
        public static bool OverlayToMouse(View view, double ox, double oy, out int mx, out int my)
        {
            if (!mapKnown)
            {
                int cx = view.Width / 2, cy = view.Height / 2;
                for (int i = 0; i < 9 && !mapKnown; i++)
                {
                    int px = cx + (i % 3 - 1) * view.Width / 4, py = cy + (i / 3 - 1) * view.Height / 4;
                    PickItemResult h = view.PickItemFromPoint(px, py);
                    if (h == null || h.ModelItem == null) continue;
                    ProjectionResult p = Project(view, V3.From(h.Point));
                    if (p != null) LearnMap(px, py, p);
                }
            }
            mx = (int)Math.Round(ox);
            my = (int)Math.Round(mapKnown && mapFlipped ? mapHeight - oy : mapKnown ? oy : view.Height - oy);
            return true;
        }

        /// <summary>Mouse pixels -> overlay pixels (the inverse of OverlayToMouse).</summary>
        public static void MouseToOverlay(View view, int x, int y, out double ox, out double oy)
        {
            int mx, my;
            if (!mapKnown) OverlayToMouse(view, 0, 0, out mx, out my);   // learns the mapping when it can
            if (MapCursor(x, y, out ox, out oy)) return;
            ox = x; oy = view.Height - y;
        }

        static bool MapCursor(int x, int y, out double ox, out double oy)
        {
            ox = x; oy = y;
            if (!mapKnown) return false;
            if (mapFlipped) oy = mapHeight - y;
            return true;
        }

        /// <summary>
        /// Pick at the cursor and snap like AutoCAD object snap: among the real corners, intersections,
        /// circle centres, edge midpoints and edges of the elements around the cursor, take the best one
        /// inside the snap radius ON SCREEN (pixels). Returns null when nothing is near the cursor.
        /// </summary>
        public static SnapResult Pick(View view, int x, int y, SpotterSettings s, bool snapAllowed)
        {
            return Pick(view, x, y, s, snapAllowed, true);
        }

        /// <param name="full">false while hovering: only the element under the cursor is examined, so the
        /// view stays responsive; true on click: nearby elements and thin lines are searched too</param>
        public static SnapResult Pick(View view, int x, int y, SpotterSettings s, bool snapAllowed, bool full)
        {
            bool anySnap = s.SnapEndpoint || s.SnapMidpoint || s.SnapEdge || s.SnapIntersection || s.SnapCenter;
            int radius = (int)Math.Max(4, s.SnapRadiusPx);

            PickItemResult hit = view.PickItemFromPoint(x, y);
            bool direct = hit != null && hit.ModelItem != null;
            if (!direct && snapAllowed && anySnap && full)
            {
                // drawings: thin lines are rarely hit by a 1-pixel ray, so try a wide pick
                hit = PickWide(view, x, y, radius);
            }
            if (hit == null || hit.ModelItem == null) return null;

            SnapResult r = new SnapResult();
            r.Point = V3.From(hit.Point);
            r.Kind = SnapKind.Surface;
            r.Item = hit.ModelItem;
            if (!snapAllowed || !anySnap) return r;

            try { SnapNear(view, x, y, direct, full, r, s); }
            catch (Exception ex)
            {
                // a snapping failure must never cost the point itself
                Log.Error("snap", ex);
                r.Point = V3.From(hit.Point);
                r.Kind = SnapKind.Surface;
                r.HasEdge = false;
                r.Note = "snap error: " + ex.Message;
            }
            return r;
        }

        // PickItemFromPoint(x, y, pickWidth, asRendered) exists only in some Navisworks releases
        static System.Reflection.MethodInfo widePick;
        static bool widePickLooked;

        static PickItemResult PickWide(View view, int x, int y, int radius)
        {
            if (!widePickLooked)
            {
                widePickLooked = true;
                widePick = typeof(View).GetMethod("PickItemFromPoint", new[] { typeof(int), typeof(int), typeof(int), typeof(bool) });
                Log.Info("wide pick " + (widePick != null ? "available" : "not available - using ring sampling"));
            }
            if (widePick != null)
            {
                try
                {
                    PickItemResult w = widePick.Invoke(view, new object[] { x, y, radius, true }) as PickItemResult;
                    if (w != null && w.ModelItem != null) return w;
                }
                catch (Exception ex) { Log.Error("wide pick", ex); }
            }

            // sample rings around the cursor, nearest ring first, so thin drawing lines are still found
            for (int ring = 1; ring <= 3; ring++)
                foreach (int[] o in Ring(Math.Max(2, radius * ring / 3)))
                {
                    PickItemResult p = view.PickItemFromPoint(x + o[0], y + o[1]);
                    if (p != null && p.ModelItem != null) return p;
                }
            return null;
        }

        static IEnumerable<int[]> Ring(int radius)
        {
            int d = (int)(radius * 0.7071);
            yield return new[] { radius, 0 }; yield return new[] { -radius, 0 };
            yield return new[] { 0, radius }; yield return new[] { 0, -radius };
            yield return new[] { d, d }; yield return new[] { -d, d };
            yield return new[] { d, -d }; yield return new[] { -d, -d };
        }

        static void SnapNear(View view, int x, int y, bool direct, bool full, SnapResult r, SpotterSettings s)
        {
            ProjectionResult hitProj = Project(view, r.Point);
            if (hitProj == null) { r.Note = "point not projectable"; return; }

            // the cursor in overlay pixels: a direct hit lies exactly under the cursor
            double cx, cy;
            if (direct) { cx = hitProj.X; cy = hitProj.Y; LearnMap(x, y, hitProj); }
            else if (!MapCursor(x, y, out cx, out cy)) { cx = hitProj.X; cy = hitProj.Y; }

            // gather the elements around the cursor (protrusions, reveals and drawing lines are often
            // separate elements from the face under the cursor) and their reference hit points
            int radius = (int)Math.Max(4, s.SnapRadiusPx);
            List<ModelItem> items = new List<ModelItem> { r.Item };
            List<V3> refs = new List<V3> { r.Point };
            foreach (int[] o in full ? Ring(radius) : new int[0][])
            {
                PickItemResult p = view.PickItemFromPoint(x + o[0], y + o[1]);
                if (p == null || p.ModelItem == null) continue;
                refs.Add(V3.From(p.Point));
                if (!items.Contains(p.ModelItem) && items.Count < 4) items.Add(p.ModelItem);
            }

            List<MeshData> meshes = new List<MeshData>();
            double diag = 0;
            foreach (ModelItem it in items)
            {
                MeshData m;
                try { m = GetMesh(it, s.FeatureAngle); }
                catch (Exception ex) { Log.Error("read geometry", ex); r.Note = "no geometry access: " + ex.Message; continue; }
                if (m == null) continue;
                if (m.Note != null) { if (it == r.Item) r.Note = m.Note; continue; }
                if (it == r.Item && direct) Refine(m, r.Point);
                meshes.Add(m);
                diag = Math.Max(diag, m.Diagonal);
            }
            if (meshes.Count == 0) return;

            double ppu = PixelsPerUnit(view, r.Point, hitProj, diag);
            // candidates must be near one of the hit points in 3D, so geometry hidden behind is ignored
            double maxWorld = ppu > 0 ? radius / ppu * 6 : s.FallbackTolerance;

            Cursor c = new Cursor { View = view, X = cx, Y = cy, Radius = radius, MaxWorld = maxWorld, Ppu = ppu, Refs = refs };

            // nearby real edges, used by intersection / centre / edge snapping
            List<V3> sa = new List<V3>(), sb = new List<V3>();
            foreach (MeshData m in meshes)
                for (int i = 0; i < m.SegA.Count; i++)
                    if (c.Near(V3.ClosestOnSegment(r.Point, m.SegA[i], m.SegB[i])) && c.SegmentOnScreen(m.SegA[i], m.SegB[i]) <= radius)
                    { sa.Add(m.SegA[i]); sb.Add(m.SegB[i]); }

            if (s.SnapEndpoint)
            {
                List<V3> pts = new List<V3>();
                foreach (MeshData m in meshes) pts.AddRange(m.Corners);
                if (c.Best(r, pts, SnapKind.Endpoint, null, null)) return;
            }
            if (s.SnapIntersection && SnapIntersection(c, r, sa, sb, diag)) return;
            if (s.SnapCenter)
            {
                foreach (MeshData m in meshes)
                    for (int k = 0; k < m.Centers.Count; k++)
                    {
                        List<V3> loop = m.Loops[k];
                        for (int i = 0; i < loop.Count; i++)
                            if (c.SegmentOnScreen(loop[i], loop[(i + 1) % loop.Count]) <= radius)
                            {
                                r.Point = m.Centers[k];
                                r.Kind = SnapKind.Center;
                                r.Loop = loop;
                                return;
                            }
                    }
            }
            if (s.SnapMidpoint)
            {
                List<V3> pts = new List<V3>(), ea = new List<V3>(), eb = new List<V3>();
                foreach (MeshData m in meshes) { pts.AddRange(m.Midpoints); ea.AddRange(m.MergedA); eb.AddRange(m.MergedB); }
                if (c.Best(r, pts, SnapKind.Midpoint, ea, eb)) return;
            }
            if (s.SnapEdge) SnapEdge(c, r, sa, sb);
        }

        /// <summary>
        /// The bounding-box shift is only approximate. Navisworks' hit point lies exactly on the element's
        /// surface, so each hit gives one exact equation along that face's normal: n . (hit - q) = n . t.
        /// Hits on differently oriented faces pin the shift down exactly (least squares).
        /// </summary>
        static void Refine(MeshData m, V3 hit)
        {
            if (!m.Shifted || m.Tris == null || m.Constraints >= 16 || m.Tris.Count > 300000) return;
            foreach (V3 c in m.ConstraintPoints) if (c.DistanceTo(hit) < m.Diagonal * 0.02) return; // need new places

            V3 q, n;
            if (!ClosestOnMesh(m.Tris, hit, out q, out n)) return;
            if (q.DistanceTo(hit) > m.Diagonal * 0.05) return; // nearest face is not the one that was hit

            V3 qOrig = q - m.Applied;
            double rr = n.Dot(hit - qOrig);
            double[] nv = { n.X, n.Y, n.Z };
            for (int i = 0; i < 3; i++)
            {
                for (int j = 0; j < 3; j++) m.A[i * 3 + j] += nv[i] * nv[j];
                m.B[i] += nv[i] * rr;
            }
            m.Constraints++;
            m.ConstraintPoints.Add(hit);

            V3 t = Solve(m.A, m.B);
            V3 delta = t - m.Applied;
            if (delta.Length < 1e-9) return;
            m.Translate(delta);
            m.Applied = t;
            if (refineLogs++ < 10)
                Log.Info(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "shift refined ({0} faces): correction ({1:0.####},{2:0.####},{3:0.####})", m.Constraints, t.X, t.Y, t.Z));
        }

        static int refineLogs;

        /// <summary>Regularised 3x3 solve: directions no face has constrained yet stay at 0.</summary>
        static V3 Solve(double[] A, double[] b)
        {
            double tr = A[0] + A[4] + A[8];
            double l = Math.Max(tr, 1e-12) * 1e-7;
            double a = A[0] + l, bb = A[1], c = A[2], d = A[3], e = A[4] + l, f = A[5], g = A[6], h = A[7], k = A[8] + l;
            double det = a * (e * k - f * h) - bb * (d * k - f * g) + c * (d * h - e * g);
            if (Math.Abs(det) < 1e-300) return new V3();
            double x = (b[0] * (e * k - f * h) - bb * (b[1] * k - f * b[2]) + c * (b[1] * h - e * b[2])) / det;
            double y = (a * (b[1] * k - f * b[2]) - b[0] * (d * k - f * g) + c * (d * b[2] - b[1] * g)) / det;
            double z = (a * (e * b[2] - b[1] * h) - bb * (d * b[2] - b[1] * g) + b[0] * (d * h - e * g)) / det;
            return new V3(x, y, z);
        }

        static bool ClosestOnMesh(List<V3> tris, V3 p, out V3 best, out V3 normal)
        {
            best = p; normal = new V3();
            double bd = double.MaxValue;
            for (int i = 0; i + 2 < tris.Count; i += 3)
            {
                V3 c = ClosestOnTriangle(p, tris[i], tris[i + 1], tris[i + 2]);
                double d = c.DistanceTo(p);
                if (d < bd)
                {
                    V3 n = (tris[i + 1] - tris[i]).Cross(tris[i + 2] - tris[i]);
                    if (n.Length <= 0) continue;
                    bd = d; best = c; normal = n.Normalized();
                }
            }
            return bd < double.MaxValue;
        }

        /// <summary>Closest point on triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5).</summary>
        static V3 ClosestOnTriangle(V3 p, V3 a, V3 b, V3 c)
        {
            V3 ab = b - a, ac = c - a, ap = p - a;
            double d1 = ab.Dot(ap), d2 = ac.Dot(ap);
            if (d1 <= 0 && d2 <= 0) return a;
            V3 bp = p - b;
            double d3 = ab.Dot(bp), d4 = ac.Dot(bp);
            if (d3 >= 0 && d4 <= d3) return b;
            double vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
            V3 cp = p - c;
            double d5 = ab.Dot(cp), d6 = ac.Dot(cp);
            if (d6 >= 0 && d5 <= d6) return c;
            double vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
            double va = d3 * d6 - d5 * d4;
            if (va <= 0 && (d4 - d3) >= 0 && (d5 - d6) >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            double den = 1.0 / (va + vb + vc);
            return a + ab * (vb * den) + ac * (vc * den);
        }

        /// <summary>Cursor context for one snap evaluation (overlay pixels + 3D proximity filter).</summary>
        class Cursor
        {
            public View View;
            public double X, Y, Radius, MaxWorld, Ppu;
            public List<V3> Refs;

            public bool Near(V3 p)
            {
                foreach (V3 q in Refs) if (q.DistanceTo(p) <= MaxWorld) return true;
                return false;
            }

            public double NearestRef(V3 p)
            {
                double d = double.MaxValue;
                foreach (V3 q in Refs) d = Math.Min(d, q.DistanceTo(p));
                return d;
            }

            public double OnScreen(V3 p)
            {
                ProjectionResult pr = Project(View, p);
                return pr == null ? double.MaxValue : Dist2(pr.X, pr.Y, X, Y);
            }

            public double SegmentOnScreen(V3 a, V3 b)
            {
                ProjectionResult pa = Project(View, a), pb = Project(View, b);
                if (pa == null || pb == null) return double.MaxValue;
                return SegDist2(X, Y, pa.X, pa.Y, pb.X, pb.Y);
            }

            /// <summary>Best point inside the radius: screen distance, slight preference for the front one.</summary>
            public bool Best(SnapResult r, List<V3> pts, SnapKind kind, List<V3> edgeA, List<V3> edgeB)
            {
                double best = double.MaxValue;
                int bi = -1;
                for (int i = 0; i < pts.Count; i++)
                {
                    if (!Near(pts[i])) continue;
                    double ds = OnScreen(pts[i]);
                    if (ds > Radius) continue;
                    double score = ds + (Ppu > 0 ? NearestRef(pts[i]) * Ppu * 0.15 : 0);
                    if (score < best) { best = score; bi = i; }
                }
                if (bi < 0) return false;
                r.Point = pts[bi];
                r.Kind = kind;
                if (edgeA != null) { r.HasEdge = true; r.EdgeA = edgeA[bi]; r.EdgeB = edgeB[bi]; }
                return true;
            }
        }

        /// <summary>True 3D intersections of nearby edges / lines (they must really meet, not just cross on screen).</summary>
        static bool SnapIntersection(Cursor c, SnapResult r, List<V3> sa, List<V3> sb, double diag)
        {
            int n = Math.Min(sa.Count, 80);
            double tol = Math.Max(diag * 1e-5, 1e-6);
            double best = double.MaxValue;
            V3 bp = new V3();
            int bi = -1, bj = -1;
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                {
                    V3 p, q;
                    if (!SegmentClosest(sa[i], sb[i], sa[j], sb[j], out p, out q)) continue;
                    if (p.DistanceTo(q) > tol) continue;
                    V3 m = (p + q) * 0.5;
                    // a shared end point is already an Endpoint snap
                    if (IsEnd(m, sa[i], sb[i], tol) && IsEnd(m, sa[j], sb[j], tol)) continue;
                    double ds = c.OnScreen(m);
                    if (ds <= c.Radius && ds < best) { best = ds; bp = m; bi = i; bj = j; }
                }
            if (bi < 0) return false;
            r.Point = bp;
            r.Kind = SnapKind.Intersection;
            r.HasEdge = true; r.EdgeA = sa[bi]; r.EdgeB = sb[bi];
            r.HasEdge2 = true; r.Edge2A = sa[bj]; r.Edge2B = sb[bj];
            return true;
        }

        static bool IsEnd(V3 p, V3 a, V3 b, double tol)
        {
            return p.DistanceTo(a) <= tol || p.DistanceTo(b) <= tol;
        }

        /// <summary>Closest points between segments p1-q1 and p2-q2 (false when parallel).</summary>
        static bool SegmentClosest(V3 p1, V3 q1, V3 p2, V3 q2, out V3 c1, out V3 c2)
        {
            V3 d1 = q1 - p1, d2 = q2 - p2, w = p1 - p2;
            double a = d1.Dot(d1), b = d1.Dot(d2), cc = d2.Dot(d2), d = d1.Dot(w), e = d2.Dot(w);
            double den = a * cc - b * b;
            c1 = p1; c2 = p2;
            if (a <= 0 || cc <= 0 || den <= 1e-12 * a * cc) return false;
            double s = (b * e - cc * d) / den, t = (a * e - b * d) / den;
            if (s < 0 || s > 1 || t < 0 || t > 1) return false;
            c1 = p1 + d1 * s;
            c2 = p2 + d2 * t;
            return true;
        }

        static void SnapEdge(Cursor c, SnapResult r, List<V3> sa, List<V3> sb)
        {
            double best = c.Radius;
            int bi = -1;
            for (int i = 0; i < sa.Count; i++)
            {
                double ds = c.SegmentOnScreen(sa[i], sb[i]);
                if (ds <= best) { best = ds; bi = i; }
            }
            if (bi < 0) return;

            // perspective is not linear along the edge: search the 3D parameter whose
            // projection is closest to the cursor
            V3 ea = sa[bi], eb = sb[bi];
            double lo = 0, hi = 1;
            for (int k = 0; k < 30; k++)
            {
                double t1 = lo + (hi - lo) / 3, t2 = hi - (hi - lo) / 3;
                if (c.OnScreen(ea + (eb - ea) * t1) <= c.OnScreen(ea + (eb - ea) * t2)) hi = t2; else lo = t1;
            }
            r.Point = ea + (eb - ea) * ((lo + hi) / 2);
            r.Kind = SnapKind.Edge;
            r.HasEdge = true; r.EdgeA = ea; r.EdgeB = eb;
        }

        /// <summary>Screen pixels per model unit at the hit point (largest over the 3 axes).</summary>
        static double PixelsPerUnit(View view, V3 p, ProjectionResult cur, double diag)
        {
            double u = Math.Max(diag * 0.01, 1e-4);
            double best = 0;
            V3[] axes = { new V3(u, 0, 0), new V3(0, u, 0), new V3(0, 0, u) };
            foreach (V3 a in axes)
            {
                ProjectionResult pr = Project(view, p + a);
                if (pr == null) continue;
                best = Math.Max(best, Dist2(pr.X, pr.Y, cur.X, cur.Y));
            }
            return best / u;
        }

        static double Dist2(double x1, double y1, double x2, double y2)
        {
            double dx = x1 - x2, dy = y1 - y2;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        static double SegDist2(double px, double py, double ax, double ay, double bx, double by)
        {
            double vx = bx - ax, vy = by - ay;
            double l2 = vx * vx + vy * vy;
            double t = l2 > 0 ? ((px - ax) * vx + (py - ay) * vy) / l2 : 0;
            if (t < 0) t = 0; else if (t > 1) t = 1;
            return Dist2(px, py, ax + vx * t, ay + vy * t);
        }

        /// <summary>
        /// Detects the flat face under the cursor and returns its outer boundary (world, raw units): the clicked
        /// triangle grows over every connected coplanar triangle, the region's free edges are chained into
        /// loops and the largest loop, with collinear points removed, is the outline (slab top, wall face,
        /// room floor, plate…). Null with a note when nothing usable is under the cursor.
        /// </summary>
        public static List<V3> FaceOutline(View view, int x, int y, out ModelItem item, out string note)
        {
            item = null;
            note = null;
            PickItemResult hit = view.PickItemFromPoint(x, y);
            if (hit == null || hit.ModelItem == null) { note = "nothing under the cursor"; return null; }
            item = hit.ModelItem;
            V3 h = V3.From(hit.Point);
            MeshData m = GetMesh(item, SpotterState.Settings.FeatureAngle);
            if (m.Tris == null || m.Tris.Count < 3) { note = m.Note ?? "no triangles"; return null; }
            List<V3> loop = FaceOutline(m.Tris, h, Math.Max(m.Diagonal, 1e-6));
            if (loop == null) note = "no flat face found under the cursor";
            return loop;
        }

        /// <summary>Face outline from world triangles around point h (testable without Navisworks).</summary>
        public static List<V3> FaceOutline(List<V3> tris, V3 h, double size)
        {
            double tol = size * 1e-5;
            Dictionary<VKey, int> index = new Dictionary<VKey, int>();
            List<V3> verts = new List<V3>();
            int nt = tris.Count / 3;
            int[] tv = new int[nt * 3];
            V3[] normal = new V3[nt];
            for (int t = 0; t < nt; t++)
            {
                for (int k = 0; k < 3; k++) tv[t * 3 + k] = Index(index, verts, tris[t * 3 + k]);
                V3 n = (tris[t * 3 + 1] - tris[t * 3]).Cross(tris[t * 3 + 2] - tris[t * 3]);
                normal[t] = n.Length > 0 ? n.Normalized() : new V3();
            }

            // the clicked triangle: closest to the hit point
            int seed = -1;
            double best = double.MaxValue;
            for (int t = 0; t < nt; t++)
            {
                if (normal[t].Length == 0) continue;
                double d = DistToTriangle(h, tris[t * 3], tris[t * 3 + 1], tris[t * 3 + 2]);
                if (d < best) { best = d; seed = t; }
            }
            if (seed < 0 || best > size * 0.02) return null;

            // edges -> triangles
            Dictionary<long, List<int>> edgeTris = new Dictionary<long, List<int>>();
            for (int t = 0; t < nt; t++)
                for (int k = 0; k < 3; k++)
                {
                    long key = EdgeKey(tv[t * 3 + k], tv[t * 3 + (k + 1) % 3]);
                    List<int> l;
                    if (!edgeTris.TryGetValue(key, out l)) edgeTris[key] = l = new List<int>();
                    l.Add(t);
                }

            // flood fill over connected coplanar triangles
            V3 n0 = normal[seed];
            double d0 = n0.Dot(tris[seed * 3]);
            HashSet<int> region = new HashSet<int> { seed };
            Stack<int> todo = new Stack<int>();
            todo.Push(seed);
            while (todo.Count > 0)
            {
                int t = todo.Pop();
                for (int k = 0; k < 3; k++)
                {
                    foreach (int u in edgeTris[EdgeKey(tv[t * 3 + k], tv[t * 3 + (k + 1) % 3])])
                    {
                        if (region.Contains(u) || normal[u].Length == 0) continue;
                        if (Math.Abs(normal[u].Dot(n0)) < 0.99985) continue;                  // ~1 degree
                        if (Math.Abs(normal[u].Dot(tris[u * 3]) * Math.Sign(normal[u].Dot(n0)) - d0) > tol * 50) continue;
                        region.Add(u);
                        todo.Push(u);
                    }
                }
            }

            // free edges of the region (used by exactly one region triangle)
            Dictionary<long, int[]> free = new Dictionary<long, int[]>();
            foreach (int t in region)
                for (int k = 0; k < 3; k++)
                {
                    int a = tv[t * 3 + k], b = tv[t * 3 + (k + 1) % 3];
                    long key = EdgeKey(a, b);
                    if (free.ContainsKey(key)) free.Remove(key); else free[key] = new[] { a, b };
                }
            Dictionary<int, List<int>> adj = new Dictionary<int, List<int>>();
            foreach (int[] e in free.Values) { Link(adj, e[0], e[1]); Link(adj, e[1], e[0]); }

            // chain into loops, keep the one enclosing the largest area
            List<V3> bestLoop = null;
            double bestArea = 0;
            HashSet<int> used = new HashSet<int>();
            foreach (int start in new List<int>(adj.Keys))
            {
                if (used.Contains(start)) continue;
                List<int> chain = new List<int> { start };
                used.Add(start);
                int prev = -1, cur = start;
                while (true)
                {
                    int next = -1;
                    foreach (int c in adj[cur]) if (c != prev && (!used.Contains(c) || (c == start && chain.Count > 2))) { next = c; break; }
                    if (next < 0 || next == start) break;
                    chain.Add(next);
                    used.Add(next);
                    prev = cur;
                    cur = next;
                }
                if (chain.Count < 3) continue;
                List<V3> pts = new List<V3>();
                foreach (int i in chain) pts.Add(verts[i]);
                double area = LoopArea(pts, n0);
                if (area > bestArea) { bestArea = area; bestLoop = pts; }
            }
            if (bestLoop == null) return null;

            // drop points on straight runs
            List<V3> r = new List<V3>();
            int cnt = bestLoop.Count;
            for (int i = 0; i < cnt; i++)
            {
                V3 a = bestLoop[(i - 1 + cnt) % cnt], b = bestLoop[i], c = bestLoop[(i + 1) % cnt];
                V3 u = b - a, v = c - b;
                if (u.Length > 0 && v.Length > 0 && u.Cross(v).Length / (u.Length * v.Length) < 1e-3 && u.Dot(v) > 0) continue;
                r.Add(b);
            }
            return r.Count >= 3 ? r : null;
        }

        static double LoopArea(List<V3> pts, V3 n)
        {
            V3 s = new V3();
            for (int i = 0; i < pts.Count; i++) s = s + pts[i].Cross(pts[(i + 1) % pts.Count]);
            return Math.Abs(s.Dot(n)) / 2;
        }

        static double DistToTriangle(V3 p, V3 a, V3 b, V3 c)
        {
            V3 n = (b - a).Cross(c - a);
            double len = n.Length;
            if (len <= 0) return double.MaxValue;
            n = n * (1.0 / len);
            double dp = (p - a).Dot(n);
            V3 q = p - n * dp;
            // inside test with barycentric signs; outside -> distance to the nearest edge
            bool inside = (b - a).Cross(q - a).Dot(n) >= 0 && (c - b).Cross(q - b).Dot(n) >= 0 && (a - c).Cross(q - c).Dot(n) >= 0;
            if (inside) return Math.Abs(dp);
            return Math.Min(SegDist3(p, a, b), Math.Min(SegDist3(p, b, c), SegDist3(p, c, a)));
        }

        static double SegDist3(V3 p, V3 a, V3 b)
        {
            V3 v = b - a;
            double l2 = v.Dot(v);
            double t = l2 > 0 ? Math.Max(0, Math.Min(1, (p - a).Dot(v) / l2)) : 0;
            return (p - (a + v * t)).Length;
        }

        /// <summary>
        /// World geometry of one geometry item (raw model units): triangles (3 points each) and real
        /// edges (2 points each). Returns a note when the geometry could not be read, else null.
        /// </summary>
        internal static string ExportGeometry(ModelItem item, double featureAngle, List<V3> tris, List<V3> edges)
        {
            MeshData m = Build(item, featureAngle);
            if (m.Tris != null) tris.AddRange(m.Tris);
            for (int i = 0; i < m.SegA.Count && i < m.SegB.Count; i++) { edges.Add(m.SegA[i]); edges.Add(m.SegB[i]); }
            return (m.Tris == null || m.Tris.Count == 0) && m.SegA.Count == 0 ? (m.Note ?? "no geometry") : null;
        }

        static MeshData GetMesh(ModelItem item, double featureAngle)
        {
            MeshData m;
            if (cache.TryGetValue(item, out m)) return m;
            m = Build(item, featureAngle);
            cache[item] = m;
            cacheOrder.Enqueue(item);
            while (cacheOrder.Count > CacheSize) cache.Remove(cacheOrder.Dequeue());
            return m;
        }

        // ------------------------------------------------------------------ geometry extraction

        static MeshData Build(ModelItem item, double featureAngle)
        {
            ComApi.InwOaPath3 path = (ComApi.InwOaPath3)ComApiBridge.ToInwOaPath(item);
            Array pathData = (Array)(object)path.ArrayData;

            List<ComApi.InwOaFragment3> all = new List<ComApi.InwOaFragment3>();
            List<ComApi.InwOaFragment3> mine = new List<ComApi.InwOaFragment3>();
            int fragCount = 0;
            foreach (ComApi.InwOaFragment3 f in path.Fragments())
            {
                // huge items (whole floors of a DWG, toposurfaces, merged blocks) would freeze Navisworks
                if (++fragCount > MaxFragments)
                {
                    MeshData huge = new MeshData();
                    huge.Note = "element too large to snap (" + MaxFragments + "+ pieces) - use Navisworks snap";
                    return huge;
                }
                all.Add(f);
                // instanced geometry: keep only the fragments that belong to this exact instance
                if (SameArray((Array)(object)f.path.ArrayData, pathData)) mine.Add(f);
            }

            PrimCollector col = new PrimCollector();
            List<FragGeom> frags = new List<FragGeom>();
            foreach (ComApi.InwOaFragment3 f in mine.Count > 0 ? mine : all)
            {
                if (col.Truncated) break;
                FragGeom g = new FragGeom();
                ComApi.InwLTransform3f3 t = (ComApi.InwLTransform3f3)(object)f.GetLocalToWorldMatrix();
                Array a = (Array)(object)t.Matrix;
                int lb = a.GetLowerBound(0);
                for (int i = 0; i < 16; i++) g.M[i] = Convert.ToDouble(a.GetValue(lb + i));
                col.Current = g;
                f.GenerateSimplePrimitives(ComApi.nwEVertexProperty.eNORMAL, col);
                frags.Add(g);
            }

            if (col.Truncated)
            {
                MeshData big = new MeshData();
                big.Note = "element too large to snap (" + (col.Total / 3) + "+ triangles) - use Navisworks snap";
                return big;
            }

            BoundingBox3D box = item.BoundingBox();
            V3 bmin = V3.From(box.Min), bmax = V3.From(box.Max);
            List<V3> tris = new List<V3>(), lines = new List<V3>(), snaps = new List<V3>();
            bool shifted;
            string note = ToWorld(frags, bmin, bmax, tris, lines, snaps, out shifted);

            MeshData m = Analyse(tris, lines, snaps, featureAngle);
            m.Diagonal = bmax.DistanceTo(bmin);
            m.Note = note;
            m.Tris = tris;
            m.Shifted = shifted;
            return m;
        }

        static bool SameArray(Array a, Array b)
        {
            if (a.Length != b.Length) return false;
            int la = a.GetLowerBound(0), lb = b.GetLowerBound(0);
            for (int i = 0; i < a.Length; i++)
                if (!Equals(a.GetValue(la + i), b.GetValue(lb + i))) return false;
            return true;
        }

        static readonly double[] UnitFactors = { 1, 0.001, 1000, 0.01, 100, 0.3048, 1 / 0.3048, 0.0254, 1 / 0.0254 };

        /// <summary>
        /// Converts fragment geometry to world coordinates. The COM matrix layout and units are
        /// verified against the element's .NET bounding box: of row-major, column-major and identity
        /// (each with a unit factor), the variant whose box matches is used. If none matches,
        /// snapping is switched off for this element rather than snapping to wrong places.
        /// </summary>
        static int mismatchLogs;

        static string ToWorld(List<FragGeom> frags, V3 bmin, V3 bmax, List<V3> tris, List<V3> lines, List<V3> snaps, out bool shifted)
        {
            shifted = false;
            V3 ext = bmax - bmin;
            double size = ext.Length;
            V3 center = (bmin + bmax) * 0.5;
            int bestVariant = -1;
            double bestScale = 1, bestShape = double.MaxValue;
            // "fits inside" match: Navisworks' box of a ROTATED element is the rotated local box, which is
            // larger than the real geometry; the geometry then sits inside it with the same centre
            int fitVariant = -1;
            double fitScale = 1, fitOff = double.MaxValue;
            V3 bestShift = new V3();
            System.Text.StringBuilder diag = new System.Text.StringBuilder();

            for (int variant = 0; variant < 3; variant++)
            {
                V3 gmin = new V3(double.MaxValue, double.MaxValue, double.MaxValue);
                V3 gmax = new V3(double.MinValue, double.MinValue, double.MinValue);
                int n = 0;
                foreach (FragGeom f in frags)
                {
                    int step = Math.Max(1, f.Tris.Count / 3000);
                    for (int i = 0; i < f.Tris.Count; i += step) { Grow(ref gmin, ref gmax, Tx(f.M, f.Tris[i], variant)); n++; }
                    foreach (V3 p in f.Lines) { Grow(ref gmin, ref gmax, Tx(f.M, p, variant)); n++; }
                }
                if (n == 0) return "element has no snappable geometry";

                V3 gext = gmax - gmin;
                double gsize = gext.Length;
                double scale = 1;
                if (gsize > 0 && size > 0)
                {
                    double raw = size / gsize;
                    foreach (double u in UnitFactors)
                        if (Math.Abs(raw / u - 1) < 0.03) { scale = u; break; }
                }
                // the SHAPE must match axis by axis (this is what proves matrix layout and units);
                // the position may differ by a pure shift (Navisworks moves the origin of models with
                // large coordinates to keep float precision) and is corrected below
                double shape = (Math.Abs(gext.X * scale - ext.X) + Math.Abs(gext.Y * scale - ext.Y) + Math.Abs(gext.Z * scale - ext.Z))
                               / Math.Max(size, 1e-9);
                V3 shift = center - (gmin + gmax) * (0.5 * scale);
                diag.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                    " | v{0}: geom ext ({1:0.###},{2:0.###},{3:0.###}) scale {4} shape {5:0.####} shift ({6:0.###},{7:0.###},{8:0.###})",
                    variant, gext.X, gext.Y, gext.Z, scale, shape, shift.X, shift.Y, shift.Z);
                if (shape < bestShape) { bestShape = shape; bestVariant = variant; bestScale = scale; bestShift = shift; }

                double tol = size * 0.02 + 1e-9;
                bool inside = gext.X * scale <= ext.X + tol && gext.Y * scale <= ext.Y + tol && gext.Z * scale <= ext.Z + tol
                              && gext.Length * scale >= size * 0.25;
                double off = shift.Length / Math.Max(size, 1e-9);
                if (inside && off <= 0.1 && off < fitOff) { fitOff = off; fitVariant = variant; fitScale = scale; }
            }

            if (fitVariant >= 0 && bestShape > 0.002)
            {
                // geometry already sits where the model is: use it as it is (no shift)
                bestVariant = fitVariant; bestScale = fitScale; bestShape = 0; bestShift = new V3();
            }
            if (bestShape > 0.05)
            {
                if (mismatchLogs++ < 5)
                    Log.Info(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "geometry mismatch: item ext ({0:0.###},{1:0.###},{2:0.###}) center ({3:0.###},{4:0.###},{5:0.###})",
                        ext.X, ext.Y, ext.Z, center.X, center.Y, center.Z) + diag);
                return "geometry does not line up with the model (snap off for this element)";
            }
            // a shift smaller than 0.1% of the element is just bounding-box noise
            if (bestShift.Length < size * 0.001) bestShift = new V3();
            else if (mismatchLogs++ < 5) Log.Info("geometry shifted to the model position:" + diag);
            shifted = bestShift.Length > 0;

            foreach (FragGeom f in frags)
            {
                foreach (V3 p in f.Tris) tris.Add(Tx(f.M, p, bestVariant) * bestScale + bestShift);
                foreach (V3 p in f.Lines) lines.Add(Tx(f.M, p, bestVariant) * bestScale + bestShift);
                foreach (V3 p in f.Snaps) snaps.Add(Tx(f.M, p, bestVariant) * bestScale + bestShift);
            }
            return null;
        }

        static V3 Tx(double[] M, V3 v, int variant)
        {
            double x = v.X, y = v.Y, z = v.Z;
            switch (variant)
            {
                case 0: // row-vector convention, translation in 12..14
                    return new V3(x * M[0] + y * M[4] + z * M[8] + M[12],
                                  x * M[1] + y * M[5] + z * M[9] + M[13],
                                  x * M[2] + y * M[6] + z * M[10] + M[14]);
                case 1: // column-vector convention, translation in 3, 7, 11
                    return new V3(x * M[0] + y * M[1] + z * M[2] + M[3],
                                  x * M[4] + y * M[5] + z * M[6] + M[7],
                                  x * M[8] + y * M[9] + z * M[10] + M[11]);
                default:
                    return v;
            }
        }

        static void Grow(ref V3 min, ref V3 max, V3 p)
        {
            if (p.X < min.X) min.X = p.X; if (p.Y < min.Y) min.Y = p.Y; if (p.Z < min.Z) min.Z = p.Z;
            if (p.X > max.X) max.X = p.X; if (p.Y > max.Y) max.Y = p.Y; if (p.Z > max.Z) max.Z = p.Z;
        }

        class EdgeInfo
        {
            public int A, B, Count;
            public V3 N;
            public bool Sharp;
        }

        /// <summary>
        /// Turns a triangle soup into real edges: an edge is kept when it is open (one triangle),
        /// non-manifold, or the two faces meet at more than the feature angle. Triangulation
        /// diagonals on flat faces are thrown away; collinear pieces are merged so a long straight
        /// edge gets its true end points and true midpoint.
        /// </summary>
        static MeshData Analyse(List<V3> tris, List<V3> lines, List<V3> snaps, double featureAngle)
        {
            MeshData m = new MeshData();

            Dictionary<VKey, int> index = new Dictionary<VKey, int>();
            List<V3> verts = new List<V3>();
            Dictionary<long, EdgeInfo> edges = new Dictionary<long, EdgeInfo>();
            double cosLimit = Math.Cos(featureAngle * Math.PI / 180.0);

            for (int t = 0; t + 2 < tris.Count; t += 3)
            {
                V3 a = tris[t], b = tris[t + 1], c = tris[t + 2];
                V3 n = (b - a).Cross(c - a);
                if (n.Length <= 0) continue;
                n = n.Normalized();
                int ia = Index(index, verts, a), ib = Index(index, verts, b), ic = Index(index, verts, c);
                AddTriEdge(edges, ia, ib, n, cosLimit);
                AddTriEdge(edges, ib, ic, n, cosLimit);
                AddTriEdge(edges, ic, ia, n, cosLimit);
            }

            // CAD linework (lines in DWG/DGN) is always a real edge
            for (int i = 0; i + 1 < lines.Count; i += 2)
            {
                int ia = Index(index, verts, lines[i]), ib = Index(index, verts, lines[i + 1]);
                if (ia == ib) continue;
                long key = EdgeKey(ia, ib);
                EdgeInfo e;
                if (!edges.TryGetValue(key, out e))
                {
                    e = new EdgeInfo { A = Math.Min(ia, ib), B = Math.Max(ia, ib) };
                    edges[key] = e;
                }
                e.Sharp = true;
            }

            Dictionary<int, List<int>> adj = new Dictionary<int, List<int>>();
            foreach (KeyValuePair<long, EdgeInfo> kv in edges)
            {
                EdgeInfo e = kv.Value;
                if (!(e.Sharp || e.Count == 1 || e.Count > 2)) continue;
                m.SegA.Add(verts[e.A]);
                m.SegB.Add(verts[e.B]);
                Link(adj, e.A, e.B);
                Link(adj, e.B, e.A);
            }

            // closed round loops (holes, pipes, columns, circles in drawings) give a Center snap;
            // their tessellation vertices are not real corners
            HashSet<int> onCircle = FindCircles(adj, verts, m);

            // corner = where a feature edge ends or changes direction
            HashSet<int> corners = new HashSet<int>();
            foreach (KeyValuePair<int, List<int>> kv in adj)
            {
                if (onCircle.Contains(kv.Key)) continue;
                List<int> nb = kv.Value;
                if (nb.Count != 2) { corners.Add(kv.Key); continue; }
                V3 d1 = (verts[kv.Key] - verts[nb[0]]).Normalized();
                V3 d2 = (verts[nb[1]] - verts[kv.Key]).Normalized();
                if (d1.Dot(d2) < 0.99985) corners.Add(kv.Key); // ~1 degree
            }
            foreach (int c in corners) m.Corners.Add(verts[c]);
            m.Corners.AddRange(snaps);

            // walk from each corner along collinear runs to build true straight edges
            HashSet<long> used = new HashSet<long>();
            foreach (int c in corners)
            {
                foreach (int first in adj[c])
                {
                    if (used.Contains(EdgeKey(c, first))) continue;
                    int prev = c, cur = first;
                    used.Add(EdgeKey(prev, cur));
                    int guard = 0;
                    while (!corners.Contains(cur) && guard++ < 100000)
                    {
                        List<int> nb = adj[cur];
                        int next = nb[0] == prev ? nb[1] : nb[0];
                        prev = cur; cur = next;
                        used.Add(EdgeKey(prev, cur));
                    }
                    m.MergedA.Add(verts[c]);
                    m.MergedB.Add(verts[cur]);
                    m.Midpoints.Add((verts[c] + verts[cur]) * 0.5);
                }
            }
            return m;
        }

        /// <summary>Finds closed loops of degree-2 vertices that are planar and round (10+ points).</summary>
        static HashSet<int> FindCircles(Dictionary<int, List<int>> adj, List<V3> verts, MeshData m)
        {
            HashSet<int> result = new HashSet<int>();
            HashSet<int> seen = new HashSet<int>();
            foreach (int start in adj.Keys)
            {
                if (seen.Contains(start) || adj[start].Count != 2) continue;
                List<int> loop = new List<int>();
                int prev = -1, cur = start;
                bool closed = false;
                for (int guard = 0; guard < 20000; guard++)
                {
                    loop.Add(cur);
                    seen.Add(cur);
                    List<int> nb = adj[cur];
                    int next = nb[0] == prev ? nb[1] : nb[0];
                    if (next == start) { closed = true; break; }
                    if (adj[next].Count != 2 || seen.Contains(next)) break;
                    prev = cur; cur = next;
                }
                if (!closed || loop.Count < 10) continue;

                V3 c = new V3();
                foreach (int i in loop) c = c + verts[i];
                c = c * (1.0 / loop.Count);
                double rSum = 0, rMin = double.MaxValue, rMax = 0;
                foreach (int i in loop)
                {
                    double rr = verts[i].DistanceTo(c);
                    rSum += rr; rMin = Math.Min(rMin, rr); rMax = Math.Max(rMax, rr);
                }
                double rMean = rSum / loop.Count;
                if (rMean <= 0 || (rMax - rMin) / rMean > 0.04) continue;

                // planarity (Newell normal)
                V3 n = new V3();
                for (int k = 0; k < loop.Count; k++)
                {
                    V3 a = verts[loop[k]], b = verts[loop[(k + 1) % loop.Count]];
                    n = n + new V3((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
                }
                n = n.Normalized();
                bool planar = true;
                foreach (int i in loop) if (Math.Abs((verts[i] - c).Dot(n)) > rMean * 0.03) { planar = false; break; }
                if (!planar) continue;

                List<V3> outline = new List<V3>();
                foreach (int i in loop) outline.Add(verts[i]);
                m.Centers.Add(c);
                m.Loops.Add(outline);
                result.UnionWith(loop);
            }
            return result;
        }

        static int Index(Dictionary<VKey, int> index, List<V3> verts, V3 v)
        {
            VKey k = new VKey(v);
            int i;
            if (index.TryGetValue(k, out i)) return i;
            i = verts.Count;
            verts.Add(v);
            index[k] = i;
            return i;
        }

        static long EdgeKey(int a, int b)
        {
            int lo = Math.Min(a, b), hi = Math.Max(a, b);
            return ((long)lo << 32) | (uint)hi;
        }

        static void AddTriEdge(Dictionary<long, EdgeInfo> edges, int a, int b, V3 n, double cosLimit)
        {
            if (a == b) return;
            long key = EdgeKey(a, b);
            EdgeInfo e;
            if (!edges.TryGetValue(key, out e))
            {
                edges[key] = new EdgeInfo { A = Math.Min(a, b), B = Math.Max(a, b), Count = 1, N = n };
                return;
            }
            e.Count++;
            // winding is not guaranteed, so compare normals ignoring direction
            if (Math.Abs(e.N.Dot(n)) < cosLimit) e.Sharp = true;
        }

        static void Link(Dictionary<int, List<int>> adj, int a, int b)
        {
            List<int> l;
            if (!adj.TryGetValue(a, out l)) { l = new List<int>(); adj[a] = l; }
            l.Add(b);
        }
    }
}
