using System;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using ComApiBridge = Autodesk.Navisworks.Api.ComApi.ComApiBridge;
using NavisApp = Autodesk.Navisworks.Api.Application;
using Timer = System.Windows.Forms.Timer;
using View = Autodesk.Navisworks.Api.View;

namespace PointSpotter
{
    /// <summary>
    /// "Navisworks native" picking: switches on Navisworks' own single-point Measure tool, so the
    /// snapping is exactly the built-in one (Options > Interface > Snapping), and captures every
    /// point it measures. Names differ between releases, so everything is reached by reflection:
    /// a missing member is logged instead of breaking the build.
    /// </summary>
    public static class NativePick
    {
        static readonly string[] ToolNames = { "MeasureSingle", "MeasurePoint", "MeasureSinglePoint", "MeasurePointToMultiplePoints", "MeasurePointToPoint" };
        static Timer timer;
        static V3? last;
        static bool loggedMembers;

        public static bool Start()
        {
            Document doc = NavisApp.MainDocument;
            if (doc == null) return false;

            string chosen = ToolNames.FirstOrDefault(n => Enum.GetNames(typeof(Tool)).Contains(n));
            if (chosen == null)
            {
                Log.Info("no measure tool found. Tool values: " + string.Join(", ", Enum.GetNames(typeof(Tool))));
                return false;
            }
            doc.Tool.Value = (Tool)Enum.Parse(typeof(Tool), chosen);

            // whatever was measured before is not a new point
            V3 p;
            last = ReadPoint(out p) ? (V3?)p : null;

            if (timer == null)
            {
                timer = new Timer { Interval = 150 };
                timer.Tick += Tick;
            }
            timer.Start();
            Log.Info("native picking started with Tool." + chosen + ", model units " + SpotterState.UnitsName);
            return true;
        }

        public static void Stop()
        {
            if (timer != null) timer.Stop();
        }

        static void Tick(object sender, EventArgs e)
        {
            try
            {
                Document doc = NavisApp.MainDocument;
                if (doc == null) return;
                // user switched to another tool: stop picking
                string tool = doc.Tool.Value.ToString();
                if (!tool.StartsWith("Measure", StringComparison.Ordinal)) { PickTool.Stop(false); return; }

                V3 p;
                if (!ReadPoint(out p)) return;
                if (last.HasValue && last.Value.DistanceTo(p) < 1e-9) return;
                last = p;

                SnapResult r = new SnapResult { Point = p, Kind = SnapKind.Native, Item = ItemAt(doc, p) };
                Log.Info("native " + SpotterState.Capture(r) + " at " + p.X + ", " + p.Y + ", " + p.Z);
            }
            catch (Exception ex)
            {
                Log.Error("native tick", ex);
            }
        }

        /// <summary>The point Navisworks just measured (model units).</summary>
        static bool ReadPoint(out V3 p)
        {
            p = new V3();
            Document doc = NavisApp.MainDocument;

            // .NET API: Document.CurrentMeasurement.FirstPoint (or a similar name)
            try
            {
                PropertyInfo cmProp = doc.GetType().GetProperty("CurrentMeasurement");
                object cm = cmProp == null ? null : cmProp.GetValue(doc, null);
                if (cm != null)
                {
                    if (!loggedMembers)
                    {
                        loggedMembers = true;
                        Log.Info("CurrentMeasurement members: " + string.Join(", ", cm.GetType().GetProperties().Select(x => x.Name)));
                    }
                    foreach (string name in new[] { "FirstPoint", "Point", "StartPoint" })
                    {
                        PropertyInfo pp = cm.GetType().GetProperty(name);
                        if (pp == null) continue;
                        Point3D pt = pp.GetValue(cm, null) as Point3D;
                        if (pt != null) { p = V3.From(pt); return true; }
                    }
                }
            }
            catch (Exception ex) { Log.Error("read measurement (.NET)", ex); }

            // COM API fallback: state.GetMeasureFirstPos() -> InwLPos3f (data1, data2, data3)
            try
            {
                object state = ComApiBridge.State;
                object pos = state.GetType().InvokeMember("GetMeasureFirstPos", BindingFlags.InvokeMethod, null, state, null);
                if (pos == null) return false;
                double x = Convert.ToDouble(pos.GetType().InvokeMember("data1", BindingFlags.GetProperty, null, pos, null));
                double y = Convert.ToDouble(pos.GetType().InvokeMember("data2", BindingFlags.GetProperty, null, pos, null));
                double z = Convert.ToDouble(pos.GetType().InvokeMember("data3", BindingFlags.GetProperty, null, pos, null));
                p = new V3(x, y, z);
                return true;
            }
            catch (Exception ex) { Log.Error("read measurement (COM)", ex); }
            return false;
        }

        /// <summary>Element at the measured point, for the Element column (best effort).</summary>
        static ModelItem ItemAt(Document doc, V3 p)
        {
            try
            {
                View view = doc.ActiveView;
                ProjectionResult pr = Snapper.Project(view, p);
                if (pr == null) return null;
                PickItemResult hit = view.PickItemFromPoint((int)Math.Round((double)pr.X), (int)Math.Round((double)pr.Y));
                if (hit == null || hit.ModelItem == null) return null;
                // only trust it when the measured point really lies on that element
                BoundingBox3D b = hit.ModelItem.BoundingBox();
                V3 mn = V3.From(b.Min), mx = V3.From(b.Max);
                double tol = mx.DistanceTo(mn) * 0.01 + 1e-6;
                bool inside = p.X >= mn.X - tol && p.X <= mx.X + tol && p.Y >= mn.Y - tol && p.Y <= mx.Y + tol && p.Z >= mn.Z - tol && p.Z <= mx.Z + tol;
                return inside ? hit.ModelItem : null;
            }
            catch { return null; }
        }
    }
}
