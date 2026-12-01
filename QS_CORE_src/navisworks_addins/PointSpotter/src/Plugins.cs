using System;
using System.Collections.Generic;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.Plugins;
using NavisApp = Autodesk.Navisworks.Api.Application;
using View = Autodesk.Navisworks.Api.View;

namespace PointSpotter
{
    /// <summary>Button under the "Tool add-ins" tab: opens the Spotter Takeoff Studio panel.</summary>
    [Plugin("PointSpotter", "MEMD", DisplayName = "Spotter Takeoff Studio",
        ToolTip = "Draw it · Find it · Filter it · Quantify it: zones, floors, selection sets and CSI quantities to Excel")]
    [AddInPlugin(AddInLocation.AddIn)]
    public class LaunchPlugin : AddInPlugin
    {
        public override int Execute(params string[] parameters)
        {
            try
            {
                Log.Info("Spotter Takeoff Studio " + Log.Version + " button pressed");
                PluginRecord rec = NavisApp.Plugins.FindPlugin("PointSpotter.Pane.MEMD");
                if (rec == null) { Log.Info("pane plugin not found"); return 0; }
                if (!rec.IsLoaded) rec.LoadPlugin();
                DockPanePlugin pane = rec.LoadedPlugin as DockPanePlugin;
                if (pane != null) pane.Visible = true;
            }
            catch (Exception ex)
            {
                Log.Error("open panel", ex);
                MessageBox.Show("Spotter Takeoff Studio could not open:\n" + ex.Message + "\n\nDetails: " + Log.FilePath, "Spotter Takeoff Studio");
            }
            return 0;
        }
    }

    [Plugin("PointSpotter.Pane", "MEMD", DisplayName = "Spotter Takeoff Studio")]
    [DockPanePlugin(420, 640, FixedSize = false)]
    public class PanePlugin : DockPanePlugin
    {
        public override Control CreateControlPane()
        {
            try
            {
                SpotterPanel p = new SpotterPanel();
                p.CreateControl();
                Log.Info("panel created");
                return p;
            }
            catch (Exception ex)
            {
                Log.Error("create panel", ex);
                return new Label { Dock = DockStyle.Fill, Text = "Spotter Takeoff Studio failed to start:\n" + ex.Message + "\n\nLog: " + Log.FilePath };
            }
        }

        public override void DestroyControlPane(Control pane)
        {
            PickTool.Stop();
            pane.Dispose();
        }
    }

    /// <summary>
    /// Pick tool. Left click = add point, mouse move = live snap preview,
    /// Shift = no snap (raw surface), Backspace = undo, Esc = finish.
    /// Middle mouse / wheel stay free for pan and zoom.
    /// </summary>
    [Plugin("PointSpotter.Pick", "MEMD", DisplayName = "Spotter Takeoff Studio pick")]
    public class PickTool : ToolPlugin
    {
        const ushort LeftButton = 1;
        const ushort KeyEscape = 27;
        const ushort KeyBack = 8;
        const ushort KeyEnter = 13;
        const ushort KeyDelete = 46;
        DateTime lastMove = DateTime.MinValue;

        public static void Start()
        {
            try
            {
                if (NavisApp.MainDocument == null) { Log.Info("no document"); return; }
                if (SpotterState.Settings.NativeSnap && !SpotterState.NeedsOwnTool)
                {
                    // Navisworks' own single-point measure tool -> identical snapping to Measure
                    if (!NativePick.Start())
                    {
                        MessageBox.Show("Navisworks' measure tool could not be started - switching to Spotter Takeoff Studio snap.\nDetails: " + Log.FilePath, "Spotter Takeoff Studio");
                        SpotterState.Settings.NativeSnap = false;
                        SpotterState.Settings.Save();
                    }
                }
                if (!SpotterState.Settings.NativeSnap || SpotterState.NeedsOwnTool)
                {
                    ToolPluginRecord rec = (ToolPluginRecord)NavisApp.Plugins.FindPlugin("PointSpotter.Pick.MEMD");
                    if (rec == null) { Log.Info("pick tool not found"); return; }
                    NavisApp.MainDocument.Tool.SetCustomToolPlugin(rec.LoadPlugin());
                }
                SpotterState.Picking = true;
                Log.Info("picking started, model units " + SpotterState.UnitsName + " -> output " + SpotterState.OutputUnitName +
                         " (x" + SpotterState.UnitFactor + ")" + (SpotterState.HasOffset ? " with calibration shift" : ""));
                SpotterState.OnStatusChanged();
            }
            catch (Exception ex)
            {
                Log.Error("start picking", ex);
                MessageBox.Show("Could not start picking:\n" + ex.Message, "Spotter Takeoff Studio");
            }
        }

        public static void Stop()
        {
            Stop(true);
        }

        /// <param name="resetTool">false when the user already switched to another Navisworks tool</param>
        public static void Stop(bool resetTool)
        {
            if (!SpotterState.Picking) return;
            PointEditor.Cancel();
            SpotterState.Picking = false;
            SpotterState.Hover = null;
            SpotterState.HoverOutline = null;
            NativePick.Stop();
            if (resetTool) try { NavisApp.MainDocument.Tool.Value = Tool.Select; } catch { }
            SpotterState.OnStatusChanged();
            SpotterState.Redraw();
        }

        public override bool MouseDown(View view, KeyModifiers modifiers, ushort button, int x, int y, double timeOffset)
        {
            if (button != LeftButton) return false;
            try
            {
                if (PointEditor.On)
                {
                    PointEditor.Click(view, x, y, (modifiers & KeyModifiers.Shift) == 0, (modifiers & KeyModifiers.Ctrl) != 0);
                    return true;
                }
                if (Markups.Capturing)
                {
                    // annotations: the snapped point (Shift = no snap) goes to the text / cloud / leader being placed
                    bool snap = (modifiers & KeyModifiers.Shift) == 0;
                    SnapResult mr = ZoneSnap.Apply(view, x, y, Snapper.Pick(view, x, y, SpotterState.Settings, snap), snap, null);
                    if (mr != null) Markups.Pick(mr.Point, (modifiers & KeyModifiers.Ctrl) != 0);
                    if (!Markups.Capturing) Stop();
                    return true;
                }
                if (SpotterState.FaceMode)
                {
                    // detect the flat face under the cursor and take its outline
                    ModelItem item;
                    string note;
                    List<V3> loop = Snapper.FaceOutline(view, x, y, out item, out note);
                    SpotterState.HoverOutline = null;
                    if (loop == null) { Log.Info("face outline: " + note); SpotterState.Message = "Face outline: " + note; SpotterState.OnStatusChanged(); return true; }
                    if (SpotterState.ZoneCapture) ZoneState.SetVertices(loop);
                    else SpotterState.AddOutline(loop, item);
                    Log.Info("face outline: " + loop.Count + " corners" + (SpotterState.ZoneCapture ? " -> zone" : " -> points"));
                    return true;
                }
                bool snapOn = (modifiers & KeyModifiers.Shift) == 0;
                SnapResult r = ZoneSnap.Apply(view, x, y, Snapper.Pick(view, x, y, SpotterState.Settings, snapOn), snapOn, null);
                if (r == null) { Log.Info("click at " + x + "," + y + ": nothing under cursor"); return true; }
                SpotterState.Hover = r;
                Log.Info(SpotterState.Capture(r));
            }
            catch (Exception ex)
            {
                Log.Error("click", ex);
                MessageBox.Show("Spotter Takeoff Studio: " + ex.Message, "Spotter Takeoff Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return true;
        }

        public override bool MouseMove(View view, KeyModifiers modifiers, int x, int y, double timeOffset)
        {
            // throttle: picking is not free on large models
            if ((DateTime.Now - lastMove).TotalMilliseconds < 60) return false;
            lastMove = DateTime.Now;
            try
            {
                if (PointEditor.On)
                {
                    PointEditor.Move(view, x, y, (modifiers & KeyModifiers.Shift) == 0);
                    SpotterState.OnStatusChanged();
                    view.RequestDelayedRedraw(ViewRedrawRequests.OverlayRender);
                    return false;
                }
                if (SpotterState.FaceMode)
                {
                    // live preview of the face that a click would take
                    ModelItem item;
                    string note;
                    SpotterState.Hover = null;
                    SpotterState.HoverOutline = Snapper.FaceOutline(view, x, y, out item, out note);
                    view.RequestDelayedRedraw(ViewRedrawRequests.OverlayRender);
                    return false;
                }
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                bool snapOn = (modifiers & KeyModifiers.Shift) == 0;
                SpotterState.Hover = ZoneSnap.Apply(view, x, y, Snapper.Pick(view, x, y, SpotterState.Settings, snapOn, false), snapOn, null);
                if (sw.ElapsedMilliseconds > 700)
                    Log.Info("slow hover " + sw.ElapsedMilliseconds + " ms" + (SpotterState.Hover == null ? "" : " (" + SpotterState.Hover.Kind +
                             (SpotterState.Hover.Note == null ? "" : ", " + SpotterState.Hover.Note) + ")") + (ZoneState.Active ? " [zone]" : ""));
            }
            catch (Exception ex)
            {
                Log.Error("hover", ex);
                SpotterState.Hover = null;
            }
            SpotterState.OnStatusChanged();
            view.RequestDelayedRedraw(ViewRedrawRequests.OverlayRender);
            return false;
        }

        public override bool KeyDown(View view, KeyModifiers modifier, ushort key, double timeOffset)
        {
            if (PointEditor.On)
            {
                if (key == KeyEscape && PointEditor.Busy) { PointEditor.Cancel(); SpotterState.OnStatusChanged(); SpotterState.Redraw(); return true; }
                if (key == KeyDelete) { PointEditor.DeleteTarget(); return true; }
            }
            if ((modifier & KeyModifiers.Ctrl) != 0 && (key == 'Z' || key == 'z')) { SpotterState.Undo(); return true; }
            if ((modifier & KeyModifiers.Ctrl) != 0 && (key == 'Y' || key == 'y')) { SpotterState.Redo(); return true; }
            if (Markups.Capturing)
            {
                if (key == KeyEscape) { Markups.Cancel(); Stop(); return true; }
                if (key == KeyEnter) { Markups.Finish(); if (!Markups.Capturing) Stop(); return true; }
                if (key == KeyBack) { Markups.UndoPick(); return true; }
            }
            if (key == KeyEscape) { SpotterState.EndCommand(); return true; }
            if (key == KeyEnter) { if (SpotterState.CurrentShape != null) SpotterState.FinishShape(); else SpotterState.EndCommand(); return true; }
            if (key == KeyBack) { if (ZoneState.Active) ZoneState.UndoVertex(); else SpotterState.Undo(); return true; }
            return false;
        }
    }
}
