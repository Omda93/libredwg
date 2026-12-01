using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;

namespace PointSpotter
{
    /// <summary>
    /// Snap on the imported zones: their corners (Endpoint), segment midpoints (Midpoint), circle centres (Center)
    /// and their lines (Edge), at the zone height. Used when picking points and when moving zone grips.
    /// </summary>
    public static class ZoneSnap
    {
        static bool PointKind(SnapKind k) { return k == SnapKind.Endpoint || k == SnapKind.Midpoint || k == SnapKind.Center || k == SnapKind.Intersection; }

        /// <summary>The model snap r, or a zone snap when one is closer / stronger. exclude = the zone being moved.</summary>
        public static SnapResult Apply(View view, int x, int y, SnapResult r, bool snap, ZoneDef exclude)
        {
            if (!SpotterState.Settings.SnapZones || !snap || !ZoneState.ShowImported || ZoneState.Imported.Count == 0) return r;
            try
            {
                double ox, oy;
                Snapper.MouseToOverlay(view, x, y, out ox, out oy);
                double radius = Math.Max(6, SpotterState.Settings.SnapRadiusPx);
                double bestPt = radius, bestEdge = radius * 0.8;
                SnapResult pt = null, edge = null;
                foreach (ZoneDef z in ZoneState.Imported)
                {
                    if (z == exclude || z.Vertices.Count < 2 || (z.Source != null && !z.Source.Ticked)) continue;
                    if (!Near(view, z, ox, oy, radius)) continue;
                    bool circle = z.Shape == ZoneShape.Circle && z.Picks.Count >= 2;
                    List<double[]> sc = z.Vertices.Select(v => Screen(view, v)).ToList();
                    // points: corners, midpoints, centre
                    if (circle)
                    {
                        double[] c = Screen(view, z.Picks[0]);
                        Try(c, z.Picks[0], SnapKind.Center, z, ox, oy, ref bestPt, ref pt);
                    }
                    else
                    {
                        for (int i = 0; i < z.Vertices.Count; i++)
                        {
                            Try(sc[i], z.Vertices[i], SnapKind.Endpoint, z, ox, oy, ref bestPt, ref pt);
                            int j = (i + 1) % z.Vertices.Count;
                            if (j == 0 && !z.Closed) break;
                            V3 m = (z.Vertices[i] + z.Vertices[j]) * 0.5;
                            Try(Screen(view, m), m, SnapKind.Midpoint, z, ox, oy, ref bestPt, ref pt);
                        }
                    }
                    // lines
                    int n = z.Closed ? z.Vertices.Count : z.Vertices.Count - 1;
                    for (int i = 0; i < n; i++)
                    {
                        int j = (i + 1) % z.Vertices.Count;
                        double[] a = sc[i], b = sc[j];
                        if (a == null || b == null) continue;
                        double dx = b[0] - a[0], dy = b[1] - a[1], len2 = dx * dx + dy * dy;
                        double t = len2 < 1e-9 ? 0 : Math.Max(0, Math.Min(1, ((ox - a[0]) * dx + (oy - a[1]) * dy) / len2));
                        double px = a[0] + t * dx - ox, py = a[1] + t * dy - oy, d = Math.Sqrt(px * px + py * py);
                        if (d >= bestEdge) continue;
                        bestEdge = d;
                        V3 va = z.Vertices[i], vb = z.Vertices[j];
                        edge = new SnapResult { Point = va + (vb - va) * t, Kind = SnapKind.Edge, HasEdge = true, EdgeA = va, EdgeB = vb, Zone = z.Name, Note = "zone " + z.Name };
                    }
                }
                if (pt != null)
                {
                    // a model corner / midpoint closer to the cursor still wins
                    if (r != null && PointKind(r.Kind) && ScreenDist(view, r.Point, ox, oy) < bestPt) return r;
                    return pt;
                }
                if (edge != null && (r == null || r.Kind == SnapKind.Surface || r.Kind == SnapKind.Native || (r.Kind == SnapKind.Edge && ScreenDist(view, r.Point, ox, oy) > bestEdge)))
                    return edge;
            }
            catch (Exception ex) { Log.Error("zone snap", ex); }
            return r;
        }

        static void Try(double[] s, V3 v, SnapKind kind, ZoneDef z, double ox, double oy, ref double best, ref SnapResult res)
        {
            if (s == null) return;
            double d = Math.Sqrt((s[0] - ox) * (s[0] - ox) + (s[1] - oy) * (s[1] - oy));
            // corners first: a midpoint must be clearly closer to win
            if (kind == SnapKind.Midpoint) d += 2;
            if (d >= best) return;
            best = d;
            res = new SnapResult { Point = v, Kind = kind, Zone = z.Name, Note = "zone " + z.Name };
        }

        static double[] Screen(View view, V3 v)
        {
            ProjectionResult p = Snapper.Project(view, v);
            if (p == null || double.IsNaN(p.Depth) || p.Depth <= 0 || Math.Abs((double)p.X) > 1e6 || Math.Abs((double)p.Y) > 1e6) return null;
            return new double[] { p.X, p.Y };
        }

        static double ScreenDist(View view, V3 v, double ox, double oy)
        {
            double[] s = Screen(view, v);
            return s == null ? double.MaxValue : Math.Sqrt((s[0] - ox) * (s[0] - ox) + (s[1] - oy) * (s[1] - oy));
        }

        /// <summary>Quick test: the cursor is near the zone's plan box on screen (4 projections).</summary>
        static bool Near(View view, ZoneDef z, double ox, double oy, double radius)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, zz = z.Vertices[0].Z;
            foreach (V3 v in z.Vertices) { if (v.X < x0) x0 = v.X; if (v.X > x1) x1 = v.X; if (v.Y < y0) y0 = v.Y; if (v.Y > y1) y1 = v.Y; }
            double sx0 = double.MaxValue, sy0 = double.MaxValue, sx1 = double.MinValue, sy1 = double.MinValue;
            foreach (V3 c in new[] { new V3(x0, y0, zz), new V3(x1, y0, zz), new V3(x1, y1, zz), new V3(x0, y1, zz) })
            {
                double[] s = Screen(view, c);
                if (s == null) return true;   // partly behind the camera: test it fully
                sx0 = Math.Min(sx0, s[0]); sx1 = Math.Max(sx1, s[0]); sy0 = Math.Min(sy0, s[1]); sy1 = Math.Max(sy1, s[1]);
            }
            return ox >= sx0 - radius && ox <= sx1 + radius && oy >= sy0 - radius && oy <= sy1 + radius;
        }
    }
}
