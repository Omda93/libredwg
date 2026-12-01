using System;
using System.Collections.Generic;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;
using View = Autodesk.Navisworks.Api.View;

namespace PointSpotter
{
    /// <summary>
    /// "Relative" visibility: markers behind walls or any other element are hidden. After the camera has
    /// stopped for a moment, a ray is picked through every marker on screen; when the ray hits something
    /// clearly closer to the eye than the marker, the marker is behind it. While the camera moves the last
    /// result is kept, so the view stays smooth.
    /// </summary>
    public static class Occlusion
    {
        static readonly HashSet<string> hidden = new HashSet<string>();
        static string lastKey;
        static System.Windows.Forms.Timer timer;
        const int MaxTests = 500;

        static string Key(SpotPoint p) { return p.Snap == "Zone" ? "Z" + p.Name : "P" + p.Number; }

        public static bool IsHidden(SpotPoint p)
        {
            return SpotterState.Settings.HideBehind && hidden.Contains(Key(p));
        }

        /// <summary>Called on every overlay draw: schedules a new test when the camera or the markers changed.</summary>
        public static void Check(View view)
        {
            if (!SpotterState.Settings.HideBehind) { hidden.Clear(); lastKey = null; return; }
            try
            {
                Document doc = NavisApp.ActiveDocument;
                if (doc == null) return;
                Viewpoint vp = doc.CurrentViewpoint.Value;
                Point3D c = vp.Position;
                Rotation3D r = vp.Rotation;
                string key = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:R}|{1:R}|{2:R}|{3:R}|{4:R}|{5:R}|{6:R}|{7}x{8}|{9}|{10}|{11}",
                    c.X, c.Y, c.Z, r.A, r.B, r.C, r.D, view.Width, view.Height, SpotterState.Points.Count, ZoneState.Vertices.Count, SpotterState.PointsVersion);
                if (key == lastKey) return;
                lastKey = key;
                if (timer == null)
                {
                    timer = new System.Windows.Forms.Timer { Interval = 250 };
                    timer.Tick += delegate { timer.Stop(); Compute(); };
                }
                timer.Stop();
                timer.Start();
            }
            catch (Exception ex) { Log.Error("occlusion check", ex); }
        }

        /// <summary>Forget the result (e.g. the setting was switched on).</summary>
        public static void Reset()
        {
            hidden.Clear();
            lastKey = null;
            SpotterState.Redraw();
        }

        static void Compute()
        {
            try
            {
                Document doc = NavisApp.ActiveDocument;
                if (doc == null || doc.ActiveView == null) return;
                View view = doc.ActiveView;
                V3 cam = V3.From(doc.CurrentViewpoint.Value.Position);
                double minTol = 0.25 / Math.Max(1e-9, SpotterState.MetersPer(SpotterState.UnitsName));   // 25 cm in model units

                List<SpotPoint> all = new List<SpotPoint>(SpotterState.Points);
                all.AddRange(ZoneState.LabelPoints());
                HashSet<string> now = new HashSet<string>();
                int tests = 0;
                foreach (SpotPoint p in all)
                {
                    if (p.Hidden) continue;
                    ProjectionResult pr = Snapper.Project(view, p.Position);
                    if (pr == null || pr.X < 0 || pr.Y < 0 || pr.X > view.Width || pr.Y > view.Height) continue;
                    if (++tests > MaxTests) break;
                    int mx, my;
                    if (!Snapper.OverlayToMouse(view, pr.X, pr.Y, out mx, out my)) continue;
                    PickItemResult hit = view.PickItemFromPoint(mx, my);
                    if (hit == null || hit.ModelItem == null) continue;
                    V3 h = V3.From(hit.Point);
                    double dp = (p.Position - cam).Length, dh = (h - cam).Length;
                    double tol = Math.Max(minTol, dp * 0.01);
                    if (dh < dp - tol && (h - p.Position).Length > tol) now.Add(Key(p));
                }
                bool changed = now.Count != hidden.Count || !now.SetEquals(hidden);
                hidden.Clear();
                hidden.UnionWith(now);
                if (changed) SpotterState.Redraw();
            }
            catch (Exception ex) { Log.Error("occlusion", ex); }
        }
    }
}
