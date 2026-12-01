using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace PointSpotter
{
    /// <summary>
    /// Draws the numbered markers and the live snap glyph. Everything is drawn in 2D in
    /// OverlayRender (3D primitives do not reliably reach the screen in recent Navisworks):
    /// each world point is projected with View.ProjectPoint and drawn in pixels, with real
    /// text via Text2D. Overlay Y runs upwards.
    /// </summary>
    [Plugin("PointSpotter.Render", "MEMD", DisplayName = "Spotter Takeoff Studio markers")]
    public class MarkerRender : RenderPlugin
    {
        static Color Rgb(int r, int g, int b) { return Color.FromByteRGB((byte)r, (byte)g, (byte)b); }

        static readonly Color White = Rgb(255, 255, 255);
        static readonly Color Dark = Rgb(25, 25, 30);
        static readonly Color PointRed = Rgb(220, 30, 30);
        static readonly Color Selected = Rgb(255, 140, 0);
        static readonly Color AxisX = Rgb(220, 40, 40);
        static readonly Color AxisY = Rgb(40, 170, 60);
        static readonly Color AxisZ = Rgb(40, 90, 220);
        static readonly Color EndpointColor = Rgb(30, 220, 60);
        static readonly Color MidpointColor = Rgb(0, 200, 255);
        static readonly Color EdgeColor = Rgb(255, 210, 0);
        static readonly Color SurfaceColor = Rgb(235, 235, 235);
        static readonly Color IntersectionColor = Rgb(255, 120, 0);
        static readonly Color CenterColor = Rgb(230, 60, 230);
        static readonly Color ImportedBlue = Rgb(30, 110, 230);

        TextFontInfo font, fontSmall;
        int fontSize;

        int FontPx { get { return SpotterState.Settings.TextSize; } }
        int SmallPx { get { return Math.Max(9, FontPx - 2); } }

        TextFontInfo Font
        {
            get { CheckFont(); return font; }
        }

        TextFontInfo FontSmall
        {
            get { CheckFont(); return fontSmall; }
        }

        /// <summary>Fonts are rebuilt when the user changes the text size.</summary>
        void CheckFont()
        {
            if (font != null && fontSize == FontPx) return;
            fontSize = FontPx;
            font = new TextFontInfo("Arial", FontPx, 700, false, false);
            fontSmall = new TextFontInfo("Arial", SmallPx, 600, false, false);
        }

        static readonly Dictionary<string, Color> colorCache = new Dictionary<string, Color>();

        /// <summary>"#RRGGBB" from the settings -> Navisworks colour (cached; bad values fall back).</summary>
        static Color Hex(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex)) return fallback;
            Color c;
            if (colorCache.TryGetValue(hex, out c)) return c;
            try
            {
                System.Drawing.Color d = System.Drawing.ColorTranslator.FromHtml(hex);
                c = Rgb(d.R, d.G, d.B);
            }
            catch { c = fallback; }
            colorCache[hex] = c;
            return c;
        }

        public override void OverlayRender(View view, Graphics graphics)
        {
            try
            {
                SpotterSettings s = SpotterState.Settings;
                SnapResult hover = SpotterState.Picking ? SpotterState.Hover : null;
                bool zone = ZoneState.Active ? ZoneState.Vertices.Count > 0 || hover != null : ZoneState.Last != null;
                List<V3> face = SpotterState.Picking ? SpotterState.HoverOutline : null;
                bool imp = ZoneState.ShowImported && ZoneState.Imported.Count > 0;
                bool marks = Markups.AnyVisible;
                if ((!s.ShowMarkers || SpotterState.Points.Count == 0) && hover == null && !zone && face == null && !imp && !marks) return;

                graphics.DepthTest(false);
                graphics.Blend(true);
                Occlusion.Check(view);

                if (imp) DrawImported(view, graphics);
                if (s.ShowMarkers) DrawShapes(view, graphics, s);
                if (s.ShowMarkers) DrawMarkers(view, graphics, s);
                if (PointEditor.On || PointEditor.Busy) DrawEdit(view, graphics);
                if (face != null) DrawFacePreview(view, graphics, face);

                if (marks) DrawMarkups(view, graphics, Markups.Capturing ? hover : null);
                if (zone) DrawZone(view, graphics, hover);
                if (hover != null) DrawSnap(view, graphics, hover);
            }
            catch (Exception ex)
            {
                // never let a drawing problem break the Navisworks view
                Log.Error("draw", ex);
            }
        }

        // ------------------------------------------------------------------ point markers (eTools style)

        /// <summary>One marker on screen: where its dot is and where its label goes.</summary>
        class Marker
        {
            public SpotPoint P;
            public bool Sel, ShowName, Ax, Ay, Az;
            public double X, Y;          // dot (overlay pixels, Y up)
            public double W, H;          // label block size
            public double L, T;          // label block left / top
            public string Name;
            public double NameW, NameH, CardW, RowH;
            public Color Box, Text, Dot;
        }

        void DrawMarkers(View view, Graphics g, SpotterSettings s)
        {
            double k = s.LabelScale;
            double alpha = Math.Max(0.2, Math.Min(1.0, s.BoxOpacity / 100.0));
            List<Marker> list = new List<Marker>();
            // numbered points, then the zone corners (labelled the same way, in the zone colour)
            List<SpotPoint> all = new List<SpotPoint>(SpotterState.Points);
            List<SpotPoint> corners = ZoneState.LabelPoints();
            all.AddRange(corners);
            foreach (SpotPoint p in all)
            {
                bool corner = p.Snap == "Zone" || p.Snap == "ZoneImp";
                bool impCorner = p.Snap == "ZoneImp";
                if (p.Hidden) continue;
                if (Occlusion.IsHidden(p) && p.Number != SpotterState.SelectedNumber) continue;   // behind an element
                if (!corner && SpotterState.PreviewSelectedOnly && !SpotterState.SelectedNumbers.Contains(p.Number)) continue;
                ProjectionResult pr = Snapper.Project(view, p.Position);
                if (!Sane(pr) || !OnScreen(pr.X, pr.Y, view.Width, view.Height)) continue;
                bool sel = !corner && p.Number == SpotterState.SelectedNumber;
                Marker m = new Marker { P = p, Sel = sel, X = pr.X, Y = pr.Y };
                m.Text = Hex(s.TextColor, White);
                m.Box = impCorner ? ImportColor : corner ? ZoneColor : sel ? Selected : p.Snap == "Imported" ? Hex(s.ImportedColor, ImportedBlue) : Hex(s.BoxColor, PointRed);
                m.Dot = impCorner ? ImportColor : corner ? ZoneColor : sel ? Selected : p.Snap == "Imported" ? Hex(s.ImportedColor, ImportedBlue) : Hex(s.PointColor, PointRed);
                // the selected row always shows name + all coordinates; the rest follow the tick boxes
                m.ShowName = sel || s.LabelName;
                m.Ax = sel || s.LabelX; m.Ay = sel || s.LabelY; m.Az = sel || s.LabelZ;
                if (impCorner) m.ShowName = m.Ax = m.Ay = m.Az = true;   // imported zone corners: number + X / Y / Z
                Measure(m, s);
                list.Add(m);
            }

            // the selected point chooses its spot first, then top-to-bottom, left-to-right
            list.Sort(delegate(Marker a, Marker b)
            {
                if (a.Sel != b.Sel) return a.Sel ? -1 : 1;
                int c = b.Y.CompareTo(a.Y);
                return c != 0 ? c : a.X.CompareTo(b.X);
            });
            Place(list, k, s.AutoArrange);

            // leaders and dots first, labels on top; the selected one last of all
            foreach (Marker m in list) DrawDotAndLeader(g, m, k);
            for (int i = list.Count - 1; i >= 0; i--) if (!list[i].Sel) DrawLabel(g, list[i], s, alpha);
            foreach (Marker m in list) if (m.Sel) DrawLabel(g, m, s, alpha);
        }

        void Measure(Marker m, SpotterSettings s)
        {
            m.RowH = SmallPx + 6;
            int rows = (m.Ax ? 1 : 0) + (m.Ay ? 1 : 0) + (m.Az ? 1 : 0);
            m.W = 0; m.H = 0;
            if (m.ShowName)
            {
                m.Name = SpotterState.Label(m.P);
                m.NameW = TextWidth(m.Name, FontPx) + 12;
                m.NameH = FontPx + 9;
                m.W = m.NameW; m.H = m.NameH;
            }
            if (rows > 0)
            {
                m.CardW = CardWidth(m.P, s.Decimals, m.Ax, m.Ay, m.Az);
                m.W = Math.Max(m.W, m.CardW);
                m.H += (m.ShowName ? 3 : 0) + rows * m.RowH;
            }
        }

        struct Area
        {
            public double L, B, R, T;
            public Area(double l, double b, double r, double t) { L = l; B = b; R = r; T = t; }
            public bool Hits(Area o, double pad) { return L - pad < o.R && o.L < R + pad && B - pad < o.T && o.B < T + pad; }
        }

        static readonly int[][] Dirs =
        {
            new[] { 1, 1 }, new[] { -1, 1 }, new[] { 1, -1 }, new[] { -1, -1 },
            new[] { 1, 0 }, new[] { -1, 0 }, new[] { 0, 1 }, new[] { 0, -1 }
        };

        /// <summary>
        /// Auto-arrange: each label takes the first spot around its point (8 directions, growing distance)
        /// that overlaps no label placed before it and no other point's dot. Off = always up-right.
        /// </summary>
        static void Place(List<Marker> list, double k, bool auto)
        {
            List<Area> taken = new List<Area>();
            List<Area> dots = new List<Area>();
            foreach (Marker m in list) dots.Add(new Area(m.X - 8 * k, m.Y - 8 * k, m.X + 8 * k, m.Y + 8 * k));

            foreach (Marker m in list)
            {
                if (m.W <= 0) continue;
                Area best = Spot(m, Dirs[0], 14 * k);
                if (auto)
                {
                    bool found = false;
                    for (int ring = 0; ring < 8 && !found; ring++)
                    {
                        double d = 14 * k + ring * 18 * k;
                        foreach (int[] dir in Dirs)
                        {
                            Area r = Spot(m, dir, d);
                            if (Free(r, taken, dots, m)) { best = r; found = true; break; }
                        }
                    }
                }
                m.L = best.L; m.T = best.T;
                taken.Add(best);
            }
        }

        /// <summary>Label block at distance d from the point in direction dir (the near corner faces the point).</summary>
        static Area Spot(Marker m, int[] dir, double d)
        {
            double l = dir[0] > 0 ? m.X + d : dir[0] < 0 ? m.X - d - m.W : m.X - m.W / 2;
            double b = dir[1] > 0 ? m.Y + d * 0.7 : dir[1] < 0 ? m.Y - d * 0.7 - m.H : m.Y - m.H / 2;
            return new Area(l, b, l + m.W, b + m.H);
        }

        static bool Free(Area r, List<Area> taken, List<Area> dots, Marker self)
        {
            foreach (Area t in taken) if (r.Hits(t, 3)) return false;
            foreach (Area d in dots)
            {
                // its own dot is never inside the label anyway; skip it by position
                if (Math.Abs((d.L + d.R) / 2 - self.X) < 0.01 && Math.Abs((d.B + d.T) / 2 - self.Y) < 0.01) continue;
                if (r.Hits(d, 1)) return false;
            }
            return true;
        }

        void DrawDotAndLeader(Graphics g, Marker m, double k)
        {
            if (m.W > 0)
            {
                // leader from the dot to the nearest point of the label block
                double lx = Math.Max(m.L, Math.Min(m.X, m.L + m.W));
                double ly = Math.Max(m.T - m.H, Math.Min(m.Y, m.T));
                g.LineWidth(2);
                g.Color(m.Box, 1.0);
                Line(g, m.X, m.Y, lx, ly);
            }
            // dot: ring in the text colour (contrasts with the label) + core in the point colour
            g.Color(m.Text, 1.0);
            Circle(g, m.X, m.Y, 6.5 * k, true);
            g.Color(m.Dot, 1.0);
            Circle(g, m.X, m.Y, 4.5 * k, true);
        }

        void DrawLabel(Graphics g, Marker m, SpotterSettings s, double alpha)
        {
            if (m.W <= 0) return;
            double top = m.T;
            if (m.ShowName)
            {
                Box(g, m.L, top - m.NameH, m.NameW, m.NameH, m.Box, alpha, m.Text);
                g.Color(m.Text, 1.0);
                Text(g, Font, m.Name, m.L + 6, top - m.NameH + (m.NameH - FontPx) / 2.0 + 1);
                top -= m.NameH + 3;
            }
            if (m.Ax || m.Ay || m.Az) DrawXyz(g, m.P, m.L, top, s.Decimals, m.Ax, m.Ay, m.Az, m.Box, m.Text, alpha);
        }

        double CardWidth(SpotPoint p, int decimals, bool ax, bool ay, bool az)
        {
            string f = "F" + decimals;
            CultureInfo ci = CultureInfo.InvariantCulture;
            V3 o = SpotterState.Out(p);
            double w = 0;
            if (ax) w = Math.Max(w, TextWidth(o.X.ToString(f, ci), SmallPx));
            if (ay) w = Math.Max(w, TextWidth(o.Y.ToString(f, ci), SmallPx));
            if (az) w = Math.Max(w, TextWidth(o.Z.ToString(f, ci), SmallPx));
            return w + SmallPx + 7 + 14;
        }

        /// <summary>Coordinate card under the label, coloured X / Y / Z like the eTools spotter.</summary>
        void DrawXyz(Graphics g, SpotPoint p, double x, double top, int decimals, bool ax, bool ay, bool az,
                     Color boxCol, Color textCol, double alpha)
        {
            bool[] show = { ax, ay, az };
            string f = "F" + decimals;
            CultureInfo ci = CultureInfo.InvariantCulture;
            V3 o = SpotterState.Out(p);
            string[] vals = { o.X.ToString(f, ci), o.Y.ToString(f, ci), o.Z.ToString(f, ci) };
            Color[] cols = { AxisX, AxisY, AxisZ };
            string[] names = { "X", "Y", "Z" };
            double w = 0;
            for (int i = 0; i < 3; i++) if (show[i]) w = Math.Max(w, TextWidth(vals[i], SmallPx));
            double tag = SmallPx + 7;
            w += tag + 14;
            double rowH = SmallPx + 6;
            int row = 0;
            for (int i = 0; i < 3; i++)
            {
                if (!show[i]) continue;
                double ry = top - rowH * (++row);
                Box(g, x, ry, tag, rowH, cols[i], 1.0, null);
                Box(g, x + tag, ry, w - tag, rowH, boxCol, alpha, null);
                g.Color(White, 1.0);
                Text(g, FontSmall, names[i], x + tag / 2 - 4, ry + 4);
                g.Color(textCol, 1.0);
                Text(g, FontSmall, vals[i], x + tag + 6, ry + 4);
            }
        }

        // ------------------------------------------------------------------ zone polygon

        static readonly Color ZoneColor = Rgb(255, 140, 0);

        void DrawZone(View view, Graphics g, SnapResult hover)
        {
            bool active = ZoneState.Active;
            ZoneDef last = ZoneState.Last;
            ZoneShape shape = active ? ZoneState.Shape : last.Shape;
            List<V3> picks = active ? ZoneState.Vertices : (last.Picks.Count > 0 ? last.Picks : last.Vertices);
            List<V3> outline = active ? ZoneState.Outline(picks, shape) : last.Vertices;
            bool closed = shape != ZoneShape.Line;
            double vw = view.Width, vh = view.Height;

            // committed outline (a polygon still being drawn shows its closing side faint)
            if (active && shape == ZoneShape.Polygon)
            {
                DrawPoly(view, g, outline, false, 3, 0.95);
                if (outline.Count >= 3) DrawPoly(view, g, new List<V3> { outline[outline.Count - 1], outline[0] }, false, 1.5, 0.5);
            }
            else DrawPoly(view, g, outline, closed && outline.Count >= 3, 3, 0.95);

            // live preview with the cursor as the next point
            if (active && hover != null && picks.Count > 0)
            {
                List<V3> t = new List<V3>(picks);
                if ((shape == ZoneShape.Rectangle || shape == ZoneShape.Circle) && t.Count >= 2) t[1] = hover.Point;
                else t.Add(hover.Point);
                List<V3> prev = ZoneState.Outline(t, shape);
                DrawPoly(view, g, prev, closed && prev.Count >= 3, 1.5, 0.6);
            }

            List<ProjectionResult> pr = new List<ProjectionResult>();
            foreach (V3 v in picks) { ProjectionResult p = Snapper.Project(view, v); pr.Add(Sane(p) ? p : null); }
            for (int i = 0; i < pr.Count; i++)
            {
                if (pr[i] == null || !OnScreen(pr[i].X, pr[i].Y, vw, vh)) continue;
                g.Color(White, 1.0);
                Rect(g, pr[i].X - 5, pr[i].Y - 5, 10, 10);
                g.Color(ZoneColor, 1.0);
                Rect(g, pr[i].X - 3.5, pr[i].Y - 3.5, 7, 7);
            }
            if (!active)
            {
                double cx = 0, cy = 0;
                int n = 0;
                foreach (V3 v in outline)
                {
                    ProjectionResult p = Snapper.Project(view, v);
                    if (Sane(p)) { cx += p.X; cy += p.Y; n++; }
                }
                if (n == 0 || !OnScreen(cx / n, cy / n, vw, vh)) return;
                string label = "ZONE: " + ZoneState.Last.Name;
                double w = TextWidth(label, FontPx) + 14, h = FontPx + 10;
                Box(g, cx / n - w / 2, cy / n - h / 2, w, h, ZoneColor, 0.9, White);
                g.Color(White, 1.0);
                Text(g, Font, label, cx / n - w / 2 + 7, cy / n - h / 2 + (h - FontPx) / 2.0 + 1);
            }
        }

        /// <summary>Polylines / polygons of the point list (points sharing a Shape id, in list order).</summary>
        void DrawShapes(View view, Graphics g, SpotterSettings s)
        {
            Dictionary<string, List<SpotPoint>> shapes = new Dictionary<string, List<SpotPoint>>();
            foreach (SpotPoint p in SpotterState.Points)
            {
                if (p.Shape == null || p.Hidden) continue;
                if (SpotterState.PreviewSelectedOnly && !SpotterState.SelectedNumbers.Contains(p.Number)) continue;
                List<SpotPoint> l;
                if (!shapes.TryGetValue(p.Shape, out l)) shapes[p.Shape] = l = new List<SpotPoint>();
                l.Add(p);
            }
            Color c = Hex(s.BoxColor, PointRed);
            foreach (KeyValuePair<string, List<SpotPoint>> kv in shapes)
            {
                List<V3> pts = kv.Value.Select(p => p.Position).ToList();
                bool circle = kv.Key.StartsWith("CI") && pts.Count == 2;
                bool closed = kv.Value[0].Closed && pts.Count >= 3;
                double lw = s.ShapeLineWidth;
                if (circle) DrawPoly(view, g, ZoneState.Outline(pts, ZoneShape.Circle), true, lw, 0.9, c);
                else DrawPoly(view, g, pts, closed, lw, 0.9, c);
                // the shape being drawn: rubber band to the cursor (live rectangle / circle)
                if (kv.Key == SpotterState.CurrentShape && SpotterState.Picking && SpotterState.Hover != null)
                {
                    V3 h = SpotterState.Hover.Point;
                    if (kv.Key.StartsWith("RC") && pts.Count == 1)
                        DrawPoly(view, g, ZoneState.Outline(new List<V3> { pts[0], h }, ZoneShape.Rectangle), true, 1.5, 0.6, c);
                    else if (kv.Key.StartsWith("CI") && pts.Count == 1)
                    {
                        DrawPoly(view, g, ZoneState.Outline(new List<V3> { pts[0], h }, ZoneShape.Circle), true, 1.5, 0.6, c);
                        DrawPoly(view, g, new List<V3> { pts[0], h }, false, 1.0, 0.5, c);
                    }
                    else DrawPoly(view, g, new List<V3> { pts[pts.Count - 1], h }, false, 1.5, 0.6, c);
                }
            }
        }

        static readonly Color FaceColor = Rgb(0, 200, 255);
        static readonly Color ImportColor = Rgb(0, 170, 140);

        /// <summary>Zones imported from a DXF: teal outline + name label in the middle.</summary>
        const int MaxImportLabels = 250;

        /// <summary>
        /// Ticked imported zones only. Fast with thousands of zones: a zone is first tested by its box (4 projections);
        /// off-screen zones are skipped, zones smaller than a few pixels are not drawn, and names are drawn only for
        /// zones big enough on screen (at most MaxImportLabels, the biggest first).
        /// </summary>
        void DrawImported(View view, Graphics g)
        {
            double vw = view.Width, vh = view.Height;
            Color zc = Hex(SpotterState.Settings.ZoneLineColor, ImportColor);
            double zw = SpotterState.Settings.ZoneLineWidth;
            List<KeyValuePair<double, KeyValuePair<ZoneDef, double[]>>> labels = new List<KeyValuePair<double, KeyValuePair<ZoneDef, double[]>>>();
            foreach (ZoneDef z in ZoneState.Imported)
            {
                if (z.Vertices.Count < 2 || (z.Source != null && !z.Source.Ticked)) continue;
                double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, zz = z.Vertices[0].Z;
                foreach (V3 v in z.Vertices) { if (v.X < x0) x0 = v.X; if (v.X > x1) x1 = v.X; if (v.Y < y0) y0 = v.Y; if (v.Y > y1) y1 = v.Y; }
                double sx0 = double.MaxValue, sy0 = double.MaxValue, sx1 = double.MinValue, sy1 = double.MinValue;
                bool ok = true;
                foreach (V3 c in new[] { new V3(x0, y0, zz), new V3(x1, y0, zz), new V3(x1, y1, zz), new V3(x0, y1, zz) })
                {
                    ProjectionResult p = Snapper.Project(view, c);
                    if (!Sane(p) || double.IsNaN(p.Depth) || p.Depth <= 0) { ok = false; break; }
                    sx0 = Math.Min(sx0, p.X); sx1 = Math.Max(sx1, p.X); sy0 = Math.Min(sy0, p.Y); sy1 = Math.Max(sy1, p.Y);
                }
                if (ok)
                {
                    if (sx1 < -20 || sy1 < -20 || sx0 > vw + 20 || sy0 > vh + 20) continue;   // off screen
                    if (sx1 - sx0 < 3 && sy1 - sy0 < 3) continue;                              // a dot at this zoom
                }
                if (ZoneState.SelectedImported.Contains(z))
                {
                    DrawPoly(view, g, z.Vertices, z.Closed && z.Vertices.Count >= 3, zw + 6, 0.35, Selected);
                    DrawPoly(view, g, z.Vertices, z.Closed && z.Vertices.Count >= 3, zw + 1, 1.0, Selected);
                }
                else DrawPoly(view, g, z.Vertices, z.Closed && z.Vertices.Count >= 3, zw, 0.95, zc);
                if (!ZoneState.ShowImportedNames || !ok) continue;
                double sw = sx1 - sx0, sh = sy1 - sy0;
                if (sw < 40 && sh < 25) continue;   // too small on screen for a name
                double cx = (sx0 + sx1) / 2, cy = (sy0 + sy1) / 2;
                if (!OnScreen(cx, cy, vw, vh)) continue;
                labels.Add(new KeyValuePair<double, KeyValuePair<ZoneDef, double[]>>(sw * sh, new KeyValuePair<ZoneDef, double[]>(z, new[] { cx, cy })));
            }
            foreach (var l in labels.OrderByDescending(x => x.Key).Take(MaxImportLabels))
            {
                ZoneDef z = l.Value.Key;
                double cx = l.Value.Value[0], cy = l.Value.Value[1];
                double w = TextWidth(z.Name, SmallPx) + 12, h = SmallPx + 8;
                Box(g, cx - w / 2, cy - h / 2, w, h, ZoneState.SelectedImported.Contains(z) ? Selected : Hex(SpotterState.Settings.ZoneLineColor, ImportColor), 0.85, White);
                g.Color(White, 1.0);
                Text(g, FontSmall, z.Name, cx - w / 2 + 6, cy - h / 2 + (h - SmallPx) / 2.0 + 1);
            }
        }

        static readonly Color EditColor = Rgb(0, 200, 255);

        /// <summary>Edit mode: grip on the point under the cursor, highlighted shape, live preview of the move.</summary>
        void DrawEdit(View view, Graphics g)
        {
            string shape = PointEditor.GrabShape ?? PointEditor.HoverShape;
            if (shape != null)
            {
                List<V3> pts = SpotterState.Points.Where(p => p.Shape == shape).Select(p => p.Position).ToList();
                bool closed;
                List<V3> o = PointEditor.Outline(shape, pts, out closed);
                DrawPoly(view, g, o, closed, 6, 0.3, EditColor);
                DrawPoly(view, g, o, closed, 2, 1.0, EditColor);
            }
            SpotPoint gp = PointEditor.GrabPoint ?? PointEditor.HoverPoint;
            if (gp != null) Grip(view, g, gp.Position, PointEditor.GrabPoint != null);
            ZoneDef ez = PointEditor.GrabZone ?? PointEditor.HoverZone;
            if (ez != null)
            {
                int vert = PointEditor.GrabZone != null ? PointEditor.GrabVert : PointEditor.HoverVert;
                if (vert < 0)
                {
                    DrawPoly(view, g, ez.Vertices, true, 6, 0.3, EditColor);
                    DrawPoly(view, g, ez.Vertices, true, 2, 1.0, EditColor);
                }
                List<V3> grips = PointEditor.ZoneGrips(ez);
                for (int i = 0; i < grips.Count; i++) Grip(view, g, grips[i], PointEditor.GrabZone != null && i == vert);
            }
            SnapResult h = SpotterState.Hover;
            if (PointEditor.Busy && h != null)
            {
                bool closed;
                V3 from;
                List<V3> pv = PointEditor.Preview(h.Point, out closed, out from);
                if (pv.Count >= 2) DrawPoly(view, g, pv, closed, 2, 0.9, Selected);
                DrawPoly(view, g, new List<V3> { from, h.Point }, false, 1.2, 0.8, White);
            }
        }

        void Grip(View view, Graphics g, V3 v, bool hot)
        {
            ProjectionResult p = Snapper.Project(view, v);
            if (!Sane(p) || !OnScreen(p.X, p.Y, view.Width, view.Height)) return;
            g.Color(White, 1.0);
            Rect(g, p.X - 7, p.Y - 7, 14, 14);
            g.Color(hot ? Rgb(230, 30, 30) : EditColor, 1.0);
            Rect(g, p.X - 5, p.Y - 5, 10, 10);
        }

        void DrawFacePreview(View view, Graphics g, List<V3> loop)
        {
            DrawPoly(view, g, loop, true, 4, 0.35, FaceColor);
            DrawPoly(view, g, loop, true, 2, 1.0, FaceColor);
            foreach (V3 v in loop)
            {
                ProjectionResult p = Snapper.Project(view, v);
                if (!Sane(p) || !OnScreen(p.X, p.Y, view.Width, view.Height)) continue;
                g.Color(White, 1.0);
                Rect(g, p.X - 4, p.Y - 4, 8, 8);
                g.Color(FaceColor, 1.0);
                Rect(g, p.X - 2.5, p.Y - 2.5, 5, 5);
            }
        }

        void DrawPoly(View view, Graphics g, List<V3> pts, bool closed, double width, double alpha)
        {
            DrawPoly(view, g, pts, closed, width, alpha, ZoneColor);
        }

        void DrawPoly(View view, Graphics g, List<V3> pts, bool closed, double width, double alpha, Color color)
        {
            if (pts.Count < 2) return;
            double vw = view.Width, vh = view.Height;
            List<ProjectionResult> pr = new List<ProjectionResult>();
            foreach (V3 v in pts) { ProjectionResult p = Snapper.Project(view, v); pr.Add(Sane(p) ? p : null); }
            g.LineWidth(width);
            g.Color(color, alpha);
            int n = closed ? pr.Count : pr.Count - 1;
            for (int i = 0; i < n; i++)
            {
                ProjectionResult a = pr[i], b = pr[(i + 1) % pr.Count];
                if (a != null && b != null) ClipLine(g, a.X, a.Y, b.X, b.Y, vw, vh);
            }
        }

        // ------------------------------------------------------------------ live snap glyph (AutoCAD style)

        void DrawSnap(View view, Graphics g, SnapResult h)
        {
            if (h.HasEdge)
            {
                ProjectionResult a = Snapper.Project(view, h.EdgeA), b = Snapper.Project(view, h.EdgeB);
                if (a != null && b != null)
                {
                    g.LineWidth(4);
                    g.Color(h.Kind == SnapKind.Midpoint ? MidpointColor : h.Kind == SnapKind.Intersection ? IntersectionColor : EdgeColor, 0.55);
                    Line(g, a.X, a.Y, b.X, b.Y);
                }
            }

            if (h.HasEdge2) HighlightEdge(view, g, h.Edge2A, h.Edge2B, IntersectionColor);
            if (h.Loop != null)
            {
                g.LineWidth(3);
                g.Color(CenterColor, 0.6);
                for (int i = 0; i < h.Loop.Count; i++)
                {
                    ProjectionResult a = Snapper.Project(view, h.Loop[i]), b = Snapper.Project(view, h.Loop[(i + 1) % h.Loop.Count]);
                    if (a != null && b != null) Line(g, a.X, a.Y, b.X, b.Y);
                }
            }

            ProjectionResult pr = Snapper.Project(view, h.Point);
            if (pr == null) return;
            double x = pr.X, y = pr.Y;
            const double r = 9;
            Color c;
            string tag;

            switch (h.Kind)
            {
                case SnapKind.Endpoint:
                    c = EndpointColor; tag = "Endpoint";
                    g.Color(c, 0.30); Rect(g, x - r, y - r, 2 * r, 2 * r);
                    g.LineWidth(3); g.Color(c, 1.0);
                    Poly(g, x - r, y - r, x + r, y - r, x + r, y + r, x - r, y + r, x - r, y - r);
                    break;
                case SnapKind.Midpoint:
                    c = MidpointColor; tag = "Midpoint";
                    g.Color(c, 0.30); Tri(g, x - r, y - r * 0.8, x + r, y - r * 0.8, x, y + r * 1.1);
                    g.LineWidth(3); g.Color(c, 1.0);
                    Poly(g, x - r, y - r * 0.8, x + r, y - r * 0.8, x, y + r * 1.1, x - r, y - r * 0.8);
                    break;
                case SnapKind.Intersection:
                    c = IntersectionColor; tag = "Intersection";
                    g.LineWidth(3); g.Color(c, 1.0);
                    Line(g, x - r, y - r, x + r, y + r);
                    Line(g, x - r, y + r, x + r, y - r);
                    break;
                case SnapKind.Center:
                    c = CenterColor; tag = "Center";
                    g.Color(c, 0.30); Circle(g, x, y, r, true);
                    g.LineWidth(3); g.Color(c, 1.0);
                    Circle(g, x, y, r, false);
                    break;
                case SnapKind.Edge:
                    c = EdgeColor; tag = "Nearest";
                    g.LineWidth(3); g.Color(c, 1.0);
                    Poly(g, x - r, y + r, x + r, y + r, x - r, y - r, x + r, y - r, x - r, y + r); // hourglass
                    break;
                default:
                    c = SurfaceColor; tag = h.Note == null ? "Surface (no snap)" : "Surface - " + h.Note;
                    g.LineWidth(2); g.Color(c, 1.0);
                    Circle(g, x, y, r * 0.8, false);
                    Line(g, x - r * 1.4, y, x + r * 1.4, y);
                    Line(g, x, y - r * 1.4, x, y + r * 1.4);
                    break;
            }

            // exact point
            g.Color(Dark, 1.0);
            Circle(g, x, y, 2.5, true);

            // tag like AutoCAD's snap tooltip
            double tw = TextWidth(tag, 13) + 12;
            double tx = x + r + 8, ty = y - r - 26;
            Box(g, tx, ty, tw, 20, Dark, 0.85, c);
            g.Color(c, 1.0);
            Text(g, FontSmall, tag, tx + 6, ty + 5);
        }

        static void HighlightEdge(View view, Graphics g, V3 ea, V3 eb, Color c)
        {
            ProjectionResult a = Snapper.Project(view, ea), b = Snapper.Project(view, eb);
            if (a == null || b == null) return;
            g.LineWidth(4);
            g.Color(c, 0.55);
            Line(g, a.X, a.Y, b.X, b.Y);
        }

        // ------------------------------------------------------------------ annotations: texts, revision clouds, multi-leaders

        static readonly Dictionary<int, TextFontInfo> markFonts = new Dictionary<int, TextFontInfo>();
        static TextFontInfo MarkFont(int px)
        {
            px = Math.Max(8, Math.Min(96, px));
            TextFontInfo f;
            if (!markFonts.TryGetValue(px, out f)) markFonts[px] = f = new TextFontInfo("Arial", px, 700, false, false);
            return f;
        }

        void DrawMarkups(View view, Graphics g, SnapResult hover)
        {
            double vw = view.Width, vh = view.Height;
            foreach (Markup m in Markups.Items)
            {
                if (!Markups.IsShown(m)) continue;
                List<double[]> pts = new List<double[]>();
                bool ok = true;
                foreach (V3 v in m.Points)
                {
                    ProjectionResult pr = Snapper.Project(view, v);
                    if (!Sane(pr)) { ok = false; break; }
                    pts.Add(new double[] { pr.X, pr.Y });
                }
                if (!ok || pts.Count == 0) continue;
                Color c = Hex(m.Color, PointRed);
                bool sel = m.Id == Markups.SelectedId;
                if (m.Kind == "Cloud") DrawCloud(g, pts, c, m.Width + (sel ? 1.5 : 0), Math.Max(6, m.Size * 0.8), vw, vh);
                else if (m.Kind == "Leader") DrawLeader(g, pts, m.Text, c, m.Size, m.Width + (sel ? 1 : 0), vw, vh);
                else DrawNote(g, pts[0][0], pts[0][1], m.Text, c, m.Size, sel);
            }
            // moving one: a line from where it is to the cursor
            if (Markups.CaptureKind == "Move" && hover != null)
            {
                Markup mm = Markups.Items.FirstOrDefault(x => x.Id == Markups.MoveId);
                ProjectionResult a = mm == null ? null : Snapper.Project(view, Markups.Reference(mm)), b = Snapper.Project(view, hover.Point);
                if (Sane(a) && Sane(b))
                {
                    g.LineWidth(2); g.Color(Hex(mm.Color, PointRed), 0.9);
                    ClipLine(g, a.X, a.Y, b.X, b.Y, vw, vh);
                    g.Color(White, 1.0); Circle(g, b.X, b.Y, 6, true); g.Color(Hex(mm.Color, PointRed), 1.0); Circle(g, b.X, b.Y, 4, true);
                }
                return;
            }
            // the one being placed: its points and the rubber band to the cursor
            if (Markups.Capturing)
            {
                List<double[]> pts = new List<double[]>();
                foreach (V3 v in Markups.Pending)
                {
                    ProjectionResult pr = Snapper.Project(view, v);
                    if (Sane(pr)) pts.Add(new double[] { pr.X, pr.Y });
                }
                if (hover != null)
                {
                    ProjectionResult ph = Snapper.Project(view, hover.Point);
                    if (Sane(ph)) pts.Add(new double[] { ph.X, ph.Y });
                }
                Color c = Hex(Markups.NewColor, PointRed);
                g.LineWidth(2);
                g.Color(c, 0.8);
                for (int i = 0; i + 1 < pts.Count; i++) ClipLine(g, pts[i][0], pts[i][1], pts[i + 1][0], pts[i + 1][1], vw, vh);
                if (Markups.CaptureKind == "Cloud" && pts.Count >= 3) DrawCloud(g, pts, c, Markups.NewWidth, Math.Max(6, Markups.NewSize * 0.8), vw, vh);
                foreach (double[] p in pts) { g.Color(White, 1.0); Circle(g, p[0], p[1], 5, true); g.Color(c, 1.0); Circle(g, p[0], p[1], 3.5, true); }
            }
        }

        /// <summary>Revision cloud: the outline (screen space) made of arcs bulging outwards.</summary>
        static void DrawCloud(Graphics g, List<double[]> pts, Color c, double width, double arc, double vw, double vh)
        {
            int n = pts.Count;
            if (n < 2) return;
            double area = 0;
            for (int i = 0; i < n; i++) { double[] a = pts[i], b = pts[(i + 1) % n]; area += a[0] * b[1] - b[0] * a[1]; }
            double side = area >= 0 ? -1 : 1;    // outward normal side (overlay Y runs up)
            g.LineWidth(width);
            g.Color(c, 1.0);
            for (int i = 0; i < n; i++)
            {
                double[] a = pts[i], b = pts[(i + 1) % n];
                double dx = b[0] - a[0], dy = b[1] - a[1], len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1) continue;
                int k = Math.Max(1, (int)Math.Round(len / (2 * arc)));
                double ux = dx / len, uy = dy / len, nx = -uy * side, ny = ux * side;
                double seg = len / k, r = seg / 2;
                for (int j = 0; j < k; j++)
                {
                    double cx = a[0] + ux * (j * seg + r), cy = a[1] + uy * (j * seg + r);
                    double px = cx - ux * r, py = cy - uy * r;
                    for (int t = 1; t <= 10; t++)
                    {
                        double ang = Math.PI * t / 10;
                        double qx = cx - ux * r * Math.Cos(ang) + nx * r * Math.Sin(ang), qy = cy - uy * r * Math.Cos(ang) + ny * r * Math.Sin(ang);
                        ClipLine(g, px, py, qx, qy, vw, vh);
                        px = qx; py = qy;
                    }
                }
            }
        }

        /// <summary>Multi-leader: an arrow to every tip from the text position (the last point), a landing and the text in a box.</summary>
        static void DrawLeader(Graphics g, List<double[]> pts, string text, Color c, int size, double width, double vw, double vh)
        {
            double[] t = pts[pts.Count - 1];
            double land = 24;
            g.LineWidth(width);
            g.Color(c, 1.0);
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                double[] tip = pts[i];
                double sx = t[0] - land, sy = t[1];
                ClipLine(g, sx, sy, tip[0], tip[1], vw, vh);
                double dx = tip[0] - sx, dy = tip[1] - sy, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1) continue;
                double ux = dx / len, uy = dy / len, ah = Math.Max(10, size * 0.7);
                Tri(g, tip[0], tip[1], tip[0] - ux * ah - uy * ah * 0.4, tip[1] - uy * ah + ux * ah * 0.4, tip[0] - ux * ah + uy * ah * 0.4, tip[1] - uy * ah - ux * ah * 0.4);
            }
            Line(g, t[0] - land, t[1], t[0], t[1]);
            DrawNote(g, t[0] + 4, t[1], text, c, size, false);
        }

        /// <summary>Long lines wrapped at the box width (~ 30 characters at the normal size); typed new lines are kept.</summary>
        static string[] WrapLines(string text, int size)
        {
            double maxW = Math.Max(150, size * 14);
            List<string> outl = new List<string>();
            foreach (string raw in text.Replace("\r", "").Split('\n'))
            {
                if (raw.Length == 0 || TextWidth(raw, size) <= maxW) { outl.Add(raw); continue; }
                string cur = "";
                foreach (string word in raw.Split(' '))
                {
                    string probe = cur.Length == 0 ? word : cur + " " + word;
                    if (cur.Length > 0 && TextWidth(probe, size) > maxW) { outl.Add(cur); cur = word; }
                    else cur = probe;
                }
                if (cur.Length > 0) outl.Add(cur);
            }
            return outl.ToArray();
        }

        /// <summary>A text in a white box with a coloured border; several lines allowed, long lines wrap. (x, y) = left middle.</summary>
        static void DrawNote(Graphics g, double x, double y, string text, Color c, int size, bool sel)
        {
            if (string.IsNullOrEmpty(text)) { g.Color(c, 1.0); Circle(g, x, y, 4, true); return; }
            string[] lines = WrapLines(text, size);
            TextFontInfo f = MarkFont(size);
            double lh = size * 1.25, w = 0;
            foreach (string l in lines) w = Math.Max(w, TextWidth(l, size));
            double pad = Math.Max(5, size * 0.35), bw = w + 2 * pad, bh = lines.Length * lh + pad;
            double bx = x, by = y - bh / 2;
            Box(g, bx, by, bw, bh, White, 0.92, c);
            if (sel) { g.LineWidth(3); g.Color(c, 1.0); Poly(g, bx - 3, by - 3, bx + bw + 3, by - 3, bx + bw + 3, by + bh + 3, bx - 3, by + bh + 3, bx - 3, by - 3); }
            g.Color(c, 1.0);
            for (int i = 0; i < lines.Length; i++) Text(g, f, lines[i], bx + pad, by + bh - pad * 0.6 - (i + 1) * lh + lh * 0.2);
        }

        // ------------------------------------------------------------------ 2D primitives

        static void Line(Graphics g, double x1, double y1, double x2, double y2)
        {
            using (Point2D a = new Point2D(x1, y1))
            using (Point2D b = new Point2D(x2, y2))
                g.Line(a, b);
        }

        /// <summary>A projection that can be drawn (points behind the camera come back as huge values).</summary>
        static bool Sane(ProjectionResult p)
        {
            return p != null && Math.Abs((double)p.X) < 1e6 && Math.Abs((double)p.Y) < 1e6;
        }

        static bool OnScreen(double x, double y, double w, double h)
        {
            return x >= -50 && y >= -50 && x <= w + 50 && y <= h + 50;
        }

        /// <summary>Draws only the part of the segment inside the view (Liang-Barsky), never a line to infinity.</summary>
        static void ClipLine(Graphics g, double x1, double y1, double x2, double y2, double w, double h)
        {
            if (w <= 0 || h <= 0) return;
            double xmin = -10, ymin = -10, xmax = w + 10, ymax = h + 10;
            double dx = x2 - x1, dy = y2 - y1, t0 = 0, t1 = 1;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { x1 - xmin, xmax - x1, y1 - ymin, ymax - y1 };
            for (int i = 0; i < 4; i++)
            {
                if (p[i] == 0) { if (q[i] < 0) return; continue; }
                double t = q[i] / p[i];
                if (p[i] < 0) { if (t > t1) return; if (t > t0) t0 = t; }
                else { if (t < t0) return; if (t < t1) t1 = t; }
            }
            if (Math.Abs(dx) < 0.5 && Math.Abs(dy) < 0.5) return;   // zero-length line
            Line(g, x1 + t0 * dx, y1 + t0 * dy, x1 + t1 * dx, y1 + t1 * dy);
        }

        static void Poly(Graphics g, params double[] xy)
        {
            for (int i = 0; i + 3 < xy.Length; i += 2) Line(g, xy[i], xy[i + 1], xy[i + 2], xy[i + 3]);
        }

        static void Circle(Graphics g, double x, double y, double r, bool filled)
        {
            using (Point2D c = new Point2D(x, y))
                g.Circle(c, r, filled);
        }

        static void Tri(Graphics g, double x1, double y1, double x2, double y2, double x3, double y3)
        {
            using (Point2D a = new Point2D(x1, y1))
            using (Point2D b = new Point2D(x2, y2))
            using (Point2D c = new Point2D(x3, y3))
                g.Triangle(a, b, c, true);
        }

        static void Rect(Graphics g, double x, double y, double w, double h)
        {
            Tri(g, x, y, x + w, y, x + w, y + h);
            Tri(g, x, y, x + w, y + h, x, y + h);
        }

        /// <summary>Filled box with optional 1px border; (x, y) is the bottom-left corner.</summary>
        static void Box(Graphics g, double x, double y, double w, double h, Color fill, double alpha, Color border)
        {
            g.Color(fill, alpha);
            Rect(g, x, y, w, h);
            if (border == null) return;
            g.LineWidth(1.5);
            g.Color(border, 1.0);
            Poly(g, x, y, x + w, y, x + w, y + h, x, y + h, x, y);
        }

        static void Text(Graphics g, TextFontInfo f, string text, double x, double y)
        {
            if (!g.CanRenderText2D(f, text)) return;
            using (Point2D o = new Point2D(x, y))
                g.Text2D(f, text, o, 0, 0);
        }

        static readonly Dictionary<string, double> widths = new Dictionary<string, double>();

        /// <summary>Pixel width of bold Arial text, measured once with GDI and cached.</summary>
        static double TextWidth(string text, int px)
        {
            string key = px + "|" + text;
            double w;
            if (widths.TryGetValue(key, out w)) return w;
            using (System.Drawing.Font f = new System.Drawing.Font("Arial", px, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel))
                w = System.Windows.Forms.TextRenderer.MeasureText(text, f, System.Drawing.Size.Empty,
                    System.Windows.Forms.TextFormatFlags.NoPadding).Width;
            if (widths.Count > 2000) widths.Clear();
            widths[key] = w;
            return w;
        }
    }
}
