using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Navisworks.Api;

namespace PointSpotter
{
    /// <summary>
    /// Edit mode on the model (AutoCAD-grip style):
    /// click a point = grab it, next click = its new (snapped) position;
    /// click a line of a shape = grab the whole shape, next click = where that spot goes (the shape moves);
    /// Ctrl+click a line of a polyline / polygon = add a point there; Delete = delete what is under the cursor / grabbed;
    /// Esc = let go. Rectangles stay rectangles, a circle moves with its centre.
    /// </summary>
    public static class PointEditor
    {
        const double GripPx = 14, LinePx = 10;

        /// <summary>The point under the cursor (not grabbing).</summary>
        public static SpotPoint HoverPoint;
        /// <summary>The shape whose line is under the cursor (not grabbing).</summary>
        public static string HoverShape;
        public static SpotPoint GrabPoint;
        public static string GrabShape;
        /// <summary>Shape move: the spot on the line that was clicked (raw).</summary>
        public static V3 GrabBase;
        /// <summary>Imported zone under the cursor / grabbed; vertex index (circle: 0 = centre, 1 = radius point), -1 = its line.</summary>
        public static ZoneDef HoverZone, GrabZone;
        public static int HoverVert = -1, GrabVert = -1;

        public static bool On { get { return SpotterState.Picking && !SpotterState.ZoneCapture && SpotterState.Mode == SpotterState.DrawMode.Edit; } }
        public static bool Busy { get { return GrabPoint != null || GrabShape != null || GrabZone != null; } }

        public static void Cancel()
        {
            GrabPoint = null;
            GrabShape = null;
            HoverPoint = null;
            HoverShape = null;
            HoverZone = GrabZone = null;
            HoverVert = GrabVert = -1;
        }

        /// <summary>Grab a point from the list (right-click menu): the next click on the model moves it.</summary>
        public static void StartMovePoint(SpotPoint p)
        {
            Cancel();
            GrabPoint = p;
        }

        /// <summary>Grab a whole shape from the list: the given point of it goes where the next click is.</summary>
        public static void StartMoveShape(SpotPoint basePoint)
        {
            Cancel();
            if (basePoint.Shape == null) { GrabPoint = basePoint; return; }
            GrabShape = basePoint.Shape;
            GrabBase = basePoint.Position;
        }

        public static string Status()
        {
            if (GrabPoint != null) return "Moving point " + SpotterState.Label(GrabPoint) + ": click its new position (Esc = let go, Shift = no snap)";
            if (GrabShape != null) return "Moving " + GrabShape + ": click where the grabbed spot goes (Esc = let go)";
            if (GrabZone != null)
                return GrabVert < 0 ? "Moving imported zone " + GrabZone.Name + ": click where the grabbed spot goes (Esc = let go)"
                     : GrabZone.Shape == ZoneShape.Circle ? (GrabVert == 0 ? "Moving circle " + GrabZone.Name + ": click its new centre" : "Radius of " + GrabZone.Name + ": click a point on the new circle")
                     : "Moving corner P" + (GrabVert + 1) + " of " + GrabZone.Name + ": click its new position (Esc = let go)";
            if (HoverZone != null && HoverVert >= 0) return "Click = move corner of imported zone " + HoverZone.Name + "  ·  Delete = delete the corner";
            if (HoverZone != null) return "Click = move imported zone " + HoverZone.Name + "  ·  Ctrl+click = add a corner here  ·  Delete = delete the zone";
            if (HoverPoint != null) return "Click = grab point " + SpotterState.Label(HoverPoint) + "  ·  Delete = delete it";
            if (HoverShape != null) return "Click = move " + HoverShape + "  ·  Ctrl+click = add a point here  ·  Delete = delete the shape";
            return "Edit: click a point to move it, a line to move its shape, Ctrl+click a line to add a point, Delete to delete";
        }

        // ------------------------------------------------------------------ hit test (overlay pixels)

        static List<SpotPoint> Shape(string id) { return SpotterState.Points.Where(p => p.Shape == id).ToList(); }

        static bool Shown(SpotPoint p)
        {
            if (p.Hidden) return false;
            return !SpotterState.PreviewSelectedOnly || SpotterState.SelectedNumbers.Contains(p.Number);
        }

        static bool Screen(View view, V3 v, out double sx, out double sy)
        {
            sx = sy = 0;
            ProjectionResult r = Snapper.Project(view, v);
            if (r == null || double.IsNaN(r.Depth) || r.Depth <= 0) return false;
            sx = r.X; sy = r.Y;
            return Math.Abs(sx) < 1e6 && Math.Abs(sy) < 1e6;
        }

        /// <summary>The drawn outline of a shape (circle: its 72-gon), raw.</summary>
        public static List<V3> Outline(string id, List<V3> pts, out bool closed)
        {
            if (id != null && id.StartsWith("CI") && pts.Count == 2) { closed = true; return ZoneState.Outline(pts, ZoneShape.Circle); }
            List<SpotPoint> l = Shape(id);
            closed = l.Count > 0 && l[0].Closed && pts.Count >= 3;
            return pts;
        }

        /// <summary>Grips of an imported zone: its corners (circle: centre + radius point).</summary>
        public static List<V3> ZoneGrips(ZoneDef z)
        {
            if (z.Shape == ZoneShape.Circle) return z.Picks.Count >= 2 ? new List<V3> { z.Picks[0], z.Picks[1] } : new List<V3>();
            return z.Vertices;
        }

        /// <summary>Imported zones: a grip within GripPx, else the nearest outline within LinePx.</summary>
        static void HitImported(View view, double ox, double oy, out ZoneDef zone, out int vert, out int seg, out V3 at)
        {
            zone = null; vert = -1; seg = -1; at = new V3(0, 0, 0);
            if (!ZoneState.ShowImported) return;
            double best = GripPx;
            foreach (ZoneDef z in ZoneState.Imported.Where(q => q.Source == null || q.Source.Ticked))
            {
                List<V3> g = ZoneGrips(z);
                for (int i = 0; i < g.Count; i++)
                {
                    double sx, sy;
                    if (!Screen(view, g[i], out sx, out sy)) continue;
                    double d = Math.Sqrt((sx - ox) * (sx - ox) + (sy - oy) * (sy - oy));
                    if (d < best) { best = d; zone = z; vert = i; }
                }
            }
            if (zone != null) return;
            best = LinePx;
            foreach (ZoneDef z in ZoneState.Imported.Where(q => q.Source == null || q.Source.Ticked))
            {
                List<V3> o = z.Vertices;
                for (int i = 0; i < o.Count; i++)
                {
                    V3 a = o[i], b = o[(i + 1) % o.Count];
                    double ax, ay, bx, by;
                    if (!Screen(view, a, out ax, out ay) || !Screen(view, b, out bx, out by)) continue;
                    double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
                    double t = len2 < 1e-9 ? 0 : Math.Max(0, Math.Min(1, ((ox - ax) * dx + (oy - ay) * dy) / len2));
                    double px = ax + t * dx - ox, py = ay + t * dy - oy;
                    double d = Math.Sqrt(px * px + py * py);
                    if (d >= best) continue;
                    best = d;
                    zone = z;
                    seg = z.Shape == ZoneShape.Circle ? -1 : i;
                    at = new V3(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), a.Z + t * (b.Z - a.Z));
                }
            }
        }

        /// <summary>The smallest ticked imported zone whose plan contains the model point under the cursor.</summary>
        static ZoneDef ZoneUnder(View view, int x, int y)
        {
            if (!ZoneState.ShowImported || ZoneState.Imported.Count == 0) return null;
            SnapResult r = Snapper.Pick(view, x, y, SpotterState.Settings, false, false);
            if (r == null) return null;
            return ZoneState.Imported.Where(z => (z.Source == null || z.Source.Ticked) && z.Vertices.Count >= 3 && ZoneSelector.InPolygon(r.Point.X, r.Point.Y, z.Vertices))
                                     .OrderBy(z => Math.Abs(DxfZone.SignedArea(z.Vertices))).FirstOrDefault();
        }

        /// <summary>Drawn points / lines first, then the imported zones.</summary>
        static void HitAll(View view, int x, int y, out SpotPoint point, out string shape, out int seg, out V3 at, out ZoneDef zone, out int vert)
        {
            Hit(view, x, y, out point, out shape, out seg, out at);
            zone = null; vert = -1;
            if (point != null || shape != null) return;
            double ox, oy;
            Snapper.MouseToOverlay(view, x, y, out ox, out oy);
            HitImported(view, ox, oy, out zone, out vert, out seg, out at);
        }

        /// <summary>Point within GripPx, else the nearest shape line within LinePx (seg = index of its 1st point, at = the spot on it).</summary>
        static void Hit(View view, int x, int y, out SpotPoint point, out string shape, out int seg, out V3 at)
        {
            point = null; shape = null; seg = -1; at = new V3(0, 0, 0);
            double ox, oy;
            Snapper.MouseToOverlay(view, x, y, out ox, out oy);
            double best = GripPx;
            foreach (SpotPoint p in SpotterState.Points)
            {
                double sx, sy;
                if (!Shown(p) || !Screen(view, p.Position, out sx, out sy)) continue;
                double d = Math.Sqrt((sx - ox) * (sx - ox) + (sy - oy) * (sy - oy));
                if (d < best) { best = d; point = p; }
            }
            if (point != null) return;
            best = LinePx;
            foreach (IGrouping<string, SpotPoint> g in SpotterState.Points.Where(p => p.Shape != null && Shown(p)).GroupBy(p => p.Shape))
            {
                List<V3> pts = g.Select(p => p.Position).ToList();
                bool closed;
                List<V3> o = Outline(g.Key, pts, out closed);
                int n = closed ? o.Count : o.Count - 1;
                for (int i = 0; i < n; i++)
                {
                    V3 a = o[i], b = o[(i + 1) % o.Count];
                    double ax, ay, bx, by;
                    if (!Screen(view, a, out ax, out ay) || !Screen(view, b, out bx, out by)) continue;
                    double dx = bx - ax, dy = by - ay, len2 = dx * dx + dy * dy;
                    double t = len2 < 1e-9 ? 0 : Math.Max(0, Math.Min(1, ((ox - ax) * dx + (oy - ay) * dy) / len2));
                    double px = ax + t * dx - ox, py = ay + t * dy - oy;
                    double d = Math.Sqrt(px * px + py * py);
                    if (d >= best) continue;
                    best = d;
                    shape = g.Key;
                    seg = g.Key.StartsWith("CI") ? -1 : i;
                    at = new V3(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), a.Z + t * (b.Z - a.Z));
                }
            }
        }

        // ------------------------------------------------------------------ mouse

        public static void Move(View view, int x, int y, bool snap)
        {
            if (Busy)
            {
                // the target follows the normal snap
                SpotterState.Hover = ZoneSnap.Apply(view, x, y, Snapper.Pick(view, x, y, SpotterState.Settings, snap, false), snap, GrabZone);
                return;
            }
            SpotterState.Hover = null;
            SpotPoint p; string s; int seg; V3 at; ZoneDef z; int vert;
            HitAll(view, x, y, out p, out s, out seg, out at, out z, out vert);
            HoverPoint = p;
            HoverShape = p == null ? s : null;
            HoverZone = z;
            HoverVert = vert;
        }

        public static void Click(View view, int x, int y, bool snap, bool ctrl)
        {
            if (Busy)
            {
                SnapResult r = ZoneSnap.Apply(view, x, y, Snapper.Pick(view, x, y, SpotterState.Settings, snap), snap, GrabZone);
                if (r == null) { SpotterState.Message = "nothing under the cursor - click on the model"; SpotterState.OnStatusChanged(); return; }
                SpotterState.PushUndo();
                if (GrabZone != null)
                {
                    ZoneDef gz = GrabZone;
                    if (GrabVert < 0) MoveZone(gz, r.Point.X - GrabBase.X, r.Point.Y - GrabBase.Y);
                    else MoveZoneGrip(gz, GrabVert, r.Point);
                    Log.Info("edit: imported zone " + gz.Name + (GrabVert < 0 ? " moved" : " grip " + GrabVert + " moved"));
                    Cancel();
                    ZoneState.RaiseImportedEdited();
                    SpotterState.Message = null;
                    SpotterState.OnStatusChanged();
                    SpotterState.Redraw();
                    return;
                }
                if (GrabPoint != null)
                {
                    MovePoint(GrabPoint, r.Point, r.Kind == SnapKind.Native ? "Navisworks" : r.Kind.ToString());
                    Log.Info("edit: point " + GrabPoint.Number + " moved (" + r.Kind + ")");
                }
                else
                {
                    V3 d = new V3(r.Point.X - GrabBase.X, r.Point.Y - GrabBase.Y, r.Point.Z - GrabBase.Z);
                    foreach (SpotPoint q in Shape(GrabShape)) { q.X += d.X; q.Y += d.Y; q.Z += d.Z; }
                    Log.Info("edit: " + GrabShape + " moved by " + d.X + ", " + d.Y + ", " + d.Z);
                }
                Cancel();
                SpotterState.Message = null;
                SpotterState.OnPointsChanged();
                SpotterState.OnStatusChanged();
                return;
            }
            SpotPoint p; string s; int seg; V3 at; ZoneDef z; int vert;
            HitAll(view, x, y, out p, out s, out seg, out at, out z, out vert);
            if (z != null)
            {
                if (vert < 0 && ctrl)
                {
                    if (seg < 0) { SpotterState.Message = "corners can be added to polygons only (not circles)"; SpotterState.OnStatusChanged(); return; }
                    SpotterState.PushUndo();
                    z.Vertices.Insert(seg + 1, new V3(at.X, at.Y, z.Vertices[seg].Z));
                    z.Dirty = true;
                    z.Picks = new List<V3>(z.Vertices);
                    ZoneState.RaiseImportedEdited();
                    Log.Info("edit: corner added to imported zone " + z.Name);
                }
                else
                {
                    GrabZone = z;
                    GrabVert = vert;
                    GrabBase = vert >= 0 ? ZoneGrips(z)[vert] : at;
                }
                HoverZone = null; HoverVert = -1;
                SpotterState.Message = null;
                SpotterState.OnStatusChanged();
                SpotterState.Redraw();
                return;
            }
            if (p != null)
            {
                Select(new[] { p }, p);
                GrabPoint = p;
            }
            else if (s != null && ctrl)
            {
                if (seg < 0 || s.StartsWith("RC")) { SpotterState.Message = "points can be added to polylines / polygons only"; SpotterState.OnStatusChanged(); return; }
                InsertAfter(s, seg, at);
            }
            else if (s != null)
            {
                List<SpotPoint> l = Shape(s);
                Select(l, l[0]);
                GrabShape = s;
                GrabBase = at;
            }
            else
            {
                ZoneDef inside = ZoneUnder(view, x, y);
                if (inside != null)
                {
                    ZoneState.Picked = inside;
                    ZoneState.RaiseImportedPicked();
                    SpotterState.Message = "zone " + inside.Name + " selected: click its line to move it, a corner to reshape it";
                }
                else SpotterState.Message = "no point or line here";
                SpotterState.OnStatusChanged();
                SpotterState.Redraw();
                return;
            }
            HoverPoint = null; HoverShape = null;
            SpotterState.Message = null;
            SpotterState.OnStatusChanged();
            SpotterState.Redraw();
        }

        /// <summary>Delete key: the grabbed / hovered point or shape.</summary>
        public static void DeleteTarget()
        {
            ZoneDef z = GrabZone ?? HoverZone;
            if (z != null && GrabPoint == null && GrabShape == null)
            {
                int v = GrabZone != null ? GrabVert : HoverVert;
                SpotterState.PushUndo();
                if (v >= 0 && z.Shape != ZoneShape.Circle && z.Vertices.Count > 3)
                {
                    z.Vertices.RemoveAt(v);
                    z.Dirty = true;
                    z.Picks = new List<V3>(z.Vertices);
                    Log.Info("edit: corner " + (v + 1) + " of imported zone " + z.Name + " deleted");
                }
                else
                {
                    ZoneState.Imported.Remove(z);
                    Log.Info("edit: imported zone " + z.Name + " deleted");
                }
                Cancel();
                ZoneState.RaiseImportedEdited();
                SpotterState.OnStatusChanged();
                SpotterState.Redraw();
                return;
            }
            SpotPoint p = GrabPoint ?? HoverPoint;
            string s = GrabShape ?? HoverShape;
            if (p == null && s == null) return;
            SpotterState.PushUndo();
            if (p != null) DeletePoint(p);
            else SpotterState.Points.RemoveAll(q => q.Shape == s);
            Cancel();
            SpotterState.OnPointsChanged();
            SpotterState.OnStatusChanged();
        }

        // ------------------------------------------------------------------ edits (no undo push: the caller does it)

        static void Select(IEnumerable<SpotPoint> pts, SpotPoint current)
        {
            SpotterState.SelectedNumbers.Clear();
            foreach (SpotPoint q in pts) SpotterState.SelectedNumbers.Add(q.Number);
            SpotterState.SelectedNumber = current == null ? -1 : current.Number;
            SpotterState.OnPointsChanged();
        }

        /// <summary>Removes a point; a rectangle / circle that loses a point becomes a plain polyline / points.</summary>
        public static void DeletePoint(SpotPoint p)
        {
            string id = p.Shape;
            SpotterState.Points.Remove(p);
            if (id == null) return;
            List<SpotPoint> rest = Shape(id);
            if (id.StartsWith("RC") || id.StartsWith("CI"))
            {
                // a rectangle without a corner = a closed polygon of the other 3; a circle without a point = a single point
                bool poly = rest.Count >= 3;
                string nid = SpotterState.NewShapeId(poly ? "PG" : "PL");
                foreach (SpotPoint q in rest) { q.Shape = rest.Count >= 2 ? nid : null; q.Closed = poly; }
            }
            else if (rest.Count == 1) { rest[0].Shape = null; rest[0].Closed = false; }
            else if (rest.Count == 2) foreach (SpotPoint q in rest) q.Closed = false;
        }

        /// <summary>New positions of a shape when its point #index goes to target: rectangles stay axis-aligned, a circle's centre drags the circle.</summary>
        public static List<V3> Moved(string id, List<V3> pos, int index, V3 target)
        {
            List<V3> o = new List<V3>(pos);
            if (index < 0 || index >= o.Count) return o;
            V3 old = o[index];
            o[index] = target;
            if (id != null && id.StartsWith("RC") && o.Count == 4)
            {
                // corners 0 (x0,y0) 1 (x1,y0) 2 (x1,y1) 3 (x0,y1): even corners share Y with the next one and X with the previous one
                int next = (index + 1) % 4, prev = (index + 3) % 4;
                if (index % 2 == 0) { o[next] = new V3(o[next].X, target.Y, o[next].Z); o[prev] = new V3(target.X, o[prev].Y, o[prev].Z); }
                else { o[next] = new V3(target.X, o[next].Y, o[next].Z); o[prev] = new V3(o[prev].X, target.Y, o[prev].Z); }
            }
            else if (id != null && id.StartsWith("CI") && o.Count == 2 && index == 0)
                o[1] = new V3(o[1].X + target.X - old.X, o[1].Y + target.Y - old.Y, o[1].Z + target.Z - old.Z);
            return o;
        }

        public static void MovePoint(SpotPoint p, V3 target, string snap)
        {
            if (p.Shape == null) { p.X = target.X; p.Y = target.Y; p.Z = target.Z; if (snap != null) p.Snap = snap; return; }
            List<SpotPoint> l = Shape(p.Shape);
            List<V3> n = Moved(p.Shape, l.Select(q => q.Position).ToList(), l.IndexOf(p), target);
            for (int i = 0; i < l.Count; i++) { l[i].X = n[i].X; l[i].Y = n[i].Y; l[i].Z = n[i].Z; }
            if (snap != null) p.Snap = snap;
        }

        /// <summary>Adds a point on segment seg of a polyline / polygon (after its point seg).</summary>
        static void InsertAfter(string id, int seg, V3 at)
        {
            List<SpotPoint> l = Shape(id);
            if (seg < 0 || seg >= l.Count) return;
            SpotterState.PushUndo();
            SpotPoint a = l[seg];
            SpotPoint n = new SpotPoint
            {
                Number = SpotterState.NextNumber, X = at.X, Y = at.Y, Z = at.Z, Snap = "Inserted", Element = a.Element,
                Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Shape = id, Closed = a.Closed
            };
            SpotterState.Points.Insert(SpotterState.Points.IndexOf(a) + 1, n);
            Select(new[] { n }, n);
            Log.Info("edit: point " + n.Number + " added to " + id);
        }

        // ------------------------------------------------------------------ imported zones (plan edits: the zone keeps its height)

        /// <summary>Moves the zone in plan by dx, dy (raw).</summary>
        public static void MoveZone(ZoneDef z, double dx, double dy)
        {
            z.Dirty = true;
            z.Vertices = z.Vertices.Select(v => new V3(v.X + dx, v.Y + dy, v.Z)).ToList();
            z.Picks = z.Picks.Select(v => new V3(v.X + dx, v.Y + dy, v.Z)).ToList();
        }

        /// <summary>Corner i goes to target (plan); circle: grip 0 moves the circle, grip 1 sets the radius.</summary>
        public static void MoveZoneGrip(ZoneDef z, int i, V3 target)
        {
            z.Dirty = true;
            if (z.Shape == ZoneShape.Circle && z.Picks.Count >= 2)
            {
                if (i == 0) { MoveZone(z, target.X - z.Picks[0].X, target.Y - z.Picks[0].Y); return; }
                z.Picks[1] = new V3(target.X, target.Y, z.Picks[0].Z);
                z.Vertices = ZoneState.Outline(z.Picks, ZoneShape.Circle);
                return;
            }
            if (i < 0 || i >= z.Vertices.Count) return;
            z.Vertices[i] = new V3(target.X, target.Y, z.Vertices[i].Z);
            z.Picks = new List<V3>(z.Vertices);
        }

        static ZoneDef PreviewZone(ZoneDef z, V3 target)
        {
            ZoneDef c = new ZoneDef { Name = z.Name, Shape = z.Shape, Vertices = new List<V3>(z.Vertices), Picks = new List<V3>(z.Picks) };
            if (GrabVert < 0) MoveZone(c, target.X - GrabBase.X, target.Y - GrabBase.Y);
            else MoveZoneGrip(c, GrabVert, target);
            return c;
        }

        /// <summary>Preview while grabbing: the shape (or point) as it would be with the target, raw.</summary>
        public static List<V3> Preview(V3 target, out bool closed, out V3 from)
        {
            closed = false;
            from = GrabPoint != null ? GrabPoint.Position : GrabBase;
            if (GrabZone != null)
            {
                closed = true;
                return PreviewZone(GrabZone, target).Vertices;
            }
            if (GrabPoint != null)
            {
                if (GrabPoint.Shape == null) return new List<V3> { target };
                List<SpotPoint> l = Shape(GrabPoint.Shape);
                List<V3> n = Moved(GrabPoint.Shape, l.Select(q => q.Position).ToList(), l.IndexOf(GrabPoint), target);
                return Outline(GrabPoint.Shape, n, out closed);
            }
            if (GrabShape != null)
            {
                V3 d = new V3(target.X - GrabBase.X, target.Y - GrabBase.Y, target.Z - GrabBase.Z);
                List<V3> n = Shape(GrabShape).Select(q => new V3(q.X + d.X, q.Y + d.Y, q.Z + d.Z)).ToList();
                return Outline(GrabShape, n, out closed);
            }
            return new List<V3>();
        }
    }
}
