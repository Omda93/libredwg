using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;
using Color = System.Drawing.Color;
using Graphics = System.Drawing.Graphics;
using View = Autodesk.Navisworks.Api.View;

namespace PointSpotter
{
    /// <summary>Dockable panel: pick mode, snap settings, point list, export.</summary>
    public class SpotterPanel : UserControl
    {
        readonly ToolTip tips = new ToolTip();
        readonly List<Swatch> swatches = new List<Swatch>();
        Theme theme;

        Panel header;
        TableLayoutPanel root;
        Button minButton;
        bool compact, settingsWasOpen;
        int savedFormHeight;
        Label title, subtitle, signature;
        FlowLayoutPanel swatchRow;
        TableLayoutPanel kpiRow;
        KpiTile kpiCount, kpiSnapped, kpiLast, kpiUnits, kpiSel;
        TextBox txtFind;
        Button pickButton;
        GroupBox snapBox, labelBox;
        CheckBox cbEndpoint, cbMidpoint, cbEdge, cbIntersection, cbCenter, cbViewpoints, cbMarkers, cbName, cbX, cbY, cbZ;
        ComboBox cmbUnits;
        RadioButton rbNative, rbSpotter;
        CheckBox cbPreviewSel, cbArrange;
        Label zoneLabel;
        TableLayoutPanel tabStrip;
        MarkupView markupView;
        Button tabMarkup;
        Button tabPoints, tabZones, tabSets;
        SetsView setsView;
        QuickFindView findView;
        Button tabFind;
        Panel listHost;
        DataGridView zoneGrid;
        RadioButton rbZPoly, rbZRect, rbZCircle, rbZLine;
        NumericUpDown nudZWidth;
        CheckBox cbZLabels;
        RadioButton rbZFace, rbMPoint, rbMPolyline, rbMPolygon, rbMFace, rbVisAbs, rbVisRel;
        FlowLayoutPanel cmdRow;
        Label cmdLabel;
        Button tabImport;
        DataGridView importGrid;
        Label impLabel;
        CheckBox cbImpShow, cbImpLabels, cbImpSets, cbImpTakeoff, cbMakeZone, cbImpPerLayer;
        ComboBox cmbImpName;
        CheckBox cbImpNames, cbImpSnap;
        Button btnImpEdit, btnZoneColor, btnImpRun, btnImpUpd;
        string impDoc;           // model the imported zones belong to
        bool impRunning, impStop;
        System.Windows.Forms.Timer docTimer;
        NumericUpDown nudZoneWidth, nudShapeWidth;
        TextBox txtImpFind;
        RadioButton rbMRect, rbMCircle, rbMEdit;
        const int TabPoints = 1, TabZones = 2, TabSets = 4, TabImport = 8, TabFind = 16, TabMarkup = 32;
        int curTab = TabPoints;
        readonly Dictionary<Control, int> tabMask = new Dictionary<Control, int>();
        int pickRow;
        bool setsTab { get { return curTab == TabSets; } }

        void Mask(Control c, int tabs) { tabMask[c] = tabs; }
        static readonly Color ZoneOrange = Color.FromArgb(255, 140, 0);   // same orange as the zone on the model

        Button TabButton(string text, string tip, int tab)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 4, 4), Padding = new Padding(8, 1, 8, 1),
                                    Cursor = Cursors.Hand, Tag = tab == TabPoints ? "primary" : null };
            b.Click += delegate { ShowTab(tab); };
            tips.SetToolTip(b, tip);
            return b;
        }

        RadioButton ModeRadio(string text, SpotterState.DrawMode mode, string tip)
        {
            RadioButton r = new RadioButton { Text = text, AutoSize = true, Margin = new Padding(3, 4, 8, 2) };
            r.CheckedChanged += delegate
            {
                if (!r.Checked) return;
                SpotterState.FinishShape();
                PointEditor.Cancel();
                SpotterState.Mode = mode;
                SpotterState.HoverOutline = null;
                UpdateZoneWidth();
                RestartIfPicking(false);
            };
            tips.SetToolTip(r, tip);
            return r;
        }

        /// <summary>Starts a picking command: points (Points tab) or zone points (Draw Zones tab). A running command is ended first.</summary>
        void StartCommand(bool zone)
        {
            if (SpotterState.Picking) { SpotterState.FinishShape(); PickTool.Stop(); }
            SpotterState.ZoneCapture = zone;
            SpotterState.Message = null;
            PickTool.Start();
            UpdateCommandBar();
        }

        /// <summary>Face mode needs the own pick tool (not the Measure tool): restart a running command when the mode changes.</summary>
        void RestartIfPicking(bool zone)
        {
            if (SpotterState.Picking && SpotterState.ZoneCapture == zone) { PickTool.Stop(); PickTool.Start(); }
            UpdateCommandBar();
            SpotterState.Redraw();
        }

        void UpdateCommandBar()
        {
            if (cmdRow == null) return;
            bool on = SpotterState.Picking && !compact && (curTab == TabPoints || curTab == TabZones);
            if (on)
            {
                string what;
                if (SpotterState.ZoneCapture) what = "Zone (" + ZoneState.Shape + "): click on the model";
                else switch (SpotterState.Mode)
                {
                    case SpotterState.DrawMode.Polyline: what = "Polyline" + (SpotterState.CurrentShape == null ? "" : " " + SpotterState.CurrentShape) + ": click points, Enter = finish"; break;
                    case SpotterState.DrawMode.Polygon: what = "Polygon" + (SpotterState.CurrentShape == null ? "" : " " + SpotterState.CurrentShape) + ": click corners, Enter = close"; break;
                    case SpotterState.DrawMode.Rectangle: what = "Rectangle: click two opposite corners"; break;
                    case SpotterState.DrawMode.Circle: what = "Circle: click the centre, then a point on the circle"; break;
                    case SpotterState.DrawMode.Face: what = "Face edges: hover a face, click to take its outline"; break;
                    case SpotterState.DrawMode.Edit: what = PointEditor.Status(); break;
                    default: what = "Points: click on the model"; break;
                }
                if (cbMakeZone != null && cbMakeZone.Checked && SpotterState.Mode != SpotterState.DrawMode.Point && SpotterState.Mode != SpotterState.DrawMode.Edit) what += "  ->  zone";
                if (!string.IsNullOrEmpty(SpotterState.Message)) what += "  -  " + SpotterState.Message;
                cmdLabel.Text = "\u25CF " + what;
                if (theme != null) cmdLabel.ForeColor = theme.Accent;
            }
            if (cmdRow.Visible != on) { cmdRow.Visible = on; Relayout(); }
        }

        RadioButton ShapeRadio(string text, ZoneShape shape, string tip)
        {
            RadioButton r = new RadioButton { Text = text, AutoSize = true, Margin = new Padding(3, 4, 8, 2) };
            r.CheckedChanged += delegate
            {
                if (!r.Checked) return;
                ZoneState.Shape = shape;
                if (nudZWidth != null) nudZWidth.Enabled = shape == ZoneShape.Line;
                SpotterState.HoverOutline = null;
                ZoneState.OnChanged();
                RestartIfPicking(true);
            };
            tips.SetToolTip(r, tip);
            return r;
        }
        Button btnPointColor, btnBoxColor, btnTextColor;
        NumericUpDown nudTextSize, nudOpacity;
        FlowLayoutPanel osnapRow;
        Label offsetLabel;
        Button settingsToggle;
        Panel settingsPanel;
        NumericUpDown nudRadius, nudAngle, nudScale, nudDecimals;
        TextBox txtPrefix;
        Label hoverLabel, hintLabel;
        TickGrid grid;
        FlowLayoutPanel actions1, actions2;
        bool loading;

        public SpotterPanel()
        {
            Font = new Font("Segoe UI", 9f);
            AutoScroll = true;
            Build();
            LoadSettingsToUi();
            ApplyTheme(Themes.Get(SpotterState.Settings.Theme));
            ShowTab(TabPoints);

            SpotterState.PointsChanged += OnPointsChanged;
            SpotterState.StatusChanged += OnStatusChanged;
            SpotterState.ShapeFinished += OnShapeFinished;
            ZoneState.ShowLabels = false;   // the zone's points are in the point list (no second set of corner labels)
            if (SpotterState.Points.Count == 0) SpotterState.AutoLoad();
            try
            {
                Document d0 = NavisApp.ActiveDocument;
                if (d0 != null) d0.FileNameChanged += delegate { if (IsHandleCreated) BeginInvoke(new Action(CheckImportDoc)); };
                HandleCreated += delegate { BeginInvoke(new Action(CheckImportDoc)); };
                docTimer = new System.Windows.Forms.Timer { Interval = 1000 };
                docTimer.Tick += delegate { if (!impRunning && importGrid != null && cbImpShow != null) CheckImportDoc(); };
                docTimer.Start();
                Disposed += delegate { docTimer.Stop(); docTimer.Dispose(); };
            }
            catch { }
            RefreshGrid();
            RefreshStatus();
        }

        protected override void Dispose(bool disposing)
        {
            SpotterState.PointsChanged -= OnPointsChanged;
            SpotterState.StatusChanged -= OnStatusChanged;
            ZoneState.Changed -= OnZoneChanged;
            SpotterState.ShapeFinished -= OnShapeFinished;
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }

        // ------------------------------------------------------------------ layout

        void Build()
        {
            root = new TableLayoutPanel();
            root.Dock = DockStyle.None;   // sized in UpdateMinHeight so the pane can scroll
            root.ColumnCount = 1;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.Padding = new Padding(0);
            Controls.Add(root);

            // header: title, @MEmad, theme swatches
            header = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(10, 6, 10, 4) };
            // title / slogan / themes stacked and measured (no fixed pixel positions: nothing overlaps at 125 - 150 % scaling)
            headStack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                                              Location = new Point(S(8), S(5)), Margin = new Padding(0), Padding = new Padding(0) };
            title = new Label { Text = "SPOTTER TAKEOFF STUDIO", AutoSize = true, Margin = new Padding(0), Font = new Font("Segoe UI Semibold", 12f) };
            subtitle = new Label { Text = "v" + Log.Version + "  ·  " + Slogan, AutoSize = true, Margin = new Padding(2, S(1), 0, S(4)) };
            signature = new Label { Text = "@MEmad", AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right, Font = new Font("Segoe UI Semibold", 9f) };
            swatchRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(1, 0, 0, 0) };
            foreach (Theme t in Themes.All)
            {
                Swatch sw = new Swatch(t);
                sw.Click += delegate(object s, EventArgs e) { ChangeTheme(((Swatch)s).Theme); };
                tips.SetToolTip(sw, t.Name);
                swatches.Add(sw);
                swatchRow.Controls.Add(sw);
            }
            // small Save next to the themes: theme + every option kept now; right-click = share them (export / import)
            saveTheme = new Button { Text = "Save", AutoSize = false, Size = new Size(S(44), S(20)), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TabStop = false,
                                            Font = new Font("Segoe UI", 7.5f), Margin = new Padding(6, -1, 0, 0), Padding = new Padding(0), Tag = "swatch" };
            ContextMenuStrip sm = new ContextMenuStrip();
            sm.Items.Add("Save theme && options now", null, delegate { SaveLook(saveTheme); });
            sm.Items.Add("Export settings to a file…", null, delegate { ExportSettings(); });
            sm.Items.Add("Import settings from a file…", null, delegate { ImportSettings(); });
            saveTheme.ContextMenuStrip = sm;
            saveTheme.Click += delegate { SaveLook(saveTheme); };
            tips.SetToolTip(saveTheme, "Save the theme and every option as your default (right-click: export / import them to share with the team)");
            swatchRow.Controls.Add(saveTheme);
            headStack.Controls.Add(title);
            headStack.Controls.Add(subtitle);
            headStack.Controls.Add(swatchRow);
            header.Controls.Add(headStack);
            header.Controls.Add(signature);

            // minimize: collapse to the title + pick button (Navisworks owns the pane's own title bar)
            minButton = new Button { Text = "—", Size = new Size(S(28), S(22)), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                                     Font = new Font("Segoe UI Symbol", 9f, FontStyle.Bold), TabStop = false };
            minButton.Click += delegate { ToggleCompact(); };
            tips.SetToolTip(minButton, "Minimize the panel (click again to restore)");
            header.Controls.Add(minButton);
            header.Resize += delegate
            {
                minButton.Location = new Point(header.ClientSize.Width - minButton.Width - S(8), S(6));
                signature.Location = new Point(minButton.Left - signature.Width - S(6), S(9));
            };
            header.Paint += PaintHeaderBand;
            AddRow(root, header, HeaderHeight());

            // tabs: Points | Selection sets
            tabPoints = TabButton("Points && Zones", "Pick numbered points / polylines / polygons / rectangles / circles and export their coordinates. " +
                                  "Tick 'Create selection set' to turn each finished shape into a zone (selection set + CSI take-off)", TabPoints);
            tabZones = TabButton("Draw Zones", "Draw a zone (points, rectangle, circle, line or typed coordinates) -> selection set + CSI take-off", TabZones);
            tabImport = TabButton("Import Zones", "Zones drawn in AutoCAD (shared coordinates) -> placed on a floor / elevation -> selection sets + CSI take-off", TabImport);
            tabFind = TabButton("Quick Find", "Select elements by several property conditions (tab / property / value, AND / OR), check the selection, save it as a selection set", TabFind);
            tabSets = TabButton("Selection Sets", "All Model Selection Sets: every selection set of the model: select, CSI quantities and DXF export", TabSets);
            tabMarkup = TabButton("Markup", "Annotations on the model: texts, revision clouds, multi-leaders (colour, size, show / hide) and Print view", TabMarkup);
            // one row of four equal tabs: never wraps, whatever the pane width
            tabStrip = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Height = S(34), Padding = new Padding(6, 6, 6, 0), Margin = new Padding(0) };
            foreach (float pc in new[] { 22f, 21f, 19f, 22f, 16f }) tabStrip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, pc));
            tabStrip.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            foreach (Button tb in new[] { tabPoints, tabImport, tabFind, tabSets, tabMarkup })
            {
                tb.AutoSize = false;
                tb.Dock = DockStyle.Fill;
                tb.AutoEllipsis = true;
                tb.Padding = new Padding(1);
                tb.Margin = new Padding(0, 0, 3, 0);
                tabStrip.Controls.Add(tb);
            }
            AddRow(root, tabStrip, S(36));

            // zone switch: every finished shape becomes a zone (selection set + CSI take-off)
            cbMakeZone = Check("Create selection set + CSI take-off on Done", "On: when a polygon / rectangle / circle / face outline / polyline is finished (Done / Enter), " +
                               "its elements become a selection set and the CSI take-off opens. Off: shapes are only points with coordinates");
            cbMakeZone.Font = new Font("Segoe UI Semibold", 9f);
            cbMakeZone.CheckedChanged += delegate { UpdateZoneWidth(); UpdateZoneLabel(); UpdateCommandBar(); };
            nudZWidth = new NumericUpDown { Minimum = 0.01m, Maximum = 100000m, DecimalPlaces = 2, Increment = 0.5m, Value = 1m, Width = 70, Margin = new Padding(2, 3, 6, 2), Enabled = false };
            tips.SetToolTip(nudZWidth, "Polyline zone: corridor width in the selected units (elements within half of it on each side)");
            FlowLayoutPanel zoneTick = Flow(cbMakeZone, Caption("  Polyline zone width"), nudZWidth);
            zoneTick.Padding = new Padding(6, 4, 6, 0);
            AddAutoRow(root, zoneTick);
            Mask(zoneTick, TabPoints);

            // KPI strip
            // five equal tiles on one row: they share the width instead of wrapping on a narrow pane
            kpiRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Padding = new Padding(6, 6, 6, 0), Margin = new Padding(0) };
            for (int k = 0; k < 5; k++) kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20));
            kpiRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            kpiCount = new KpiTile("POINTS");
            kpiSnapped = new KpiTile("SNAPPED");
            kpiLast = new KpiTile("LAST SNAP");
            kpiUnits = new KpiTile("UNITS");
            kpiSel = new KpiTile("TICKED");
            foreach (KpiTile k in new[] { kpiCount, kpiSel, kpiSnapped, kpiLast, kpiUnits }) { k.Dock = DockStyle.Fill; k.Margin = new Padding(0, 0, 4, 0); kpiRow.Controls.Add(k); }
            tips.SetToolTip(kpiSel, "Ticked (selected) rows: shown highlighted on the model; exports can take only these");
            tips.SetToolTip(kpiSnapped, "Share of points locked to a real vertex / midpoint / edge (the rest are raw surface hits)");
            AddRow(root, kpiRow, S(58));
            Mask(kpiRow, TabPoints);

            pickButton = new Button { Text = "▶  START PICKING", Dock = DockStyle.Fill, Height = 40, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI Semibold", 10.5f), Margin = new Padding(8, 8, 8, 4), Cursor = Cursors.Hand };
            pickButton.Click += delegate { if (SpotterState.Picking) SpotterState.EndCommand(); else StartCommand(false); };
            AddRow(root, pickButton, S(52));
            pickRow = root.RowStyles.Count - 1;
            Mask(pickButton, TabPoints);

            // list actions right under the pick button so they are always visible
            actions1 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(6, 0, 6, 0) };
            actions1.Controls.Add(ActionButton("Undo", "Undo the last change: point, move, delete, edit… (Backspace / Ctrl+Z)", delegate { SpotterState.Undo(); }));
            actions1.Controls.Add(ActionButton("Redo", "Redo what Undo took back (Ctrl+Y)", delegate { SpotterState.Redo(); }));
            actions1.Controls.Add(ActionButton("Delete selected", "Remove the selected rows (Delete key)", DeleteSelected));
            actions1.Controls.Add(ActionButton("Delete shape", "Remove every point of the shapes of the selected rows", delegate { DeleteShapes(); }));
            Button clear = ActionButton("Clear list", "Remove all points (numbering restarts at 1)", ClearAll);
            clear.Tag = "danger";
            actions1.Controls.Add(clear);
            actions1.Controls.Add(ActionButton("Renumber", "Renumber 1..n in list order", delegate { SpotterState.Renumber(); }));
            actions1.Controls.Add(ActionButton("Show all", "Put every marker back on the model", delegate { SpotterState.ShowAll(); }));
            actions1.Controls.Add(ActionButton("Show selected", "Show the selected rows on the model", delegate { SpotterState.SetHidden(SelectedPoints(), false); }));
            actions1.Controls.Add(ActionButton("Hide selected", "Hide the selected rows from the model (they stay in the list)", delegate { SpotterState.SetHidden(SelectedPoints(), true); }));
            AddAutoRow(root, actions1);
            Mask(actions1, TabPoints);

            // what a click makes: a point, a polyline / polygon (its points are numbered and listed), or a detected face outline
            rbMPoint = ModeRadio("Point", SpotterState.DrawMode.Point, "Each click = one numbered point");
            rbMPolyline = ModeRadio("Polyline", SpotterState.DrawMode.Polyline, "Clicks make one polyline (PL1, PL2...): Enter / Finish shape ends it");
            rbMPolygon = ModeRadio("Polygon", SpotterState.DrawMode.Polygon, "Clicks make one closed polygon (PG1, PG2...): Enter / Finish shape closes it");
            rbMFace = ModeRadio("Face edges (auto)", SpotterState.DrawMode.Face,
                "Hover a flat face (slab top, wall face, floor, plate...): its edges are detected and previewed in cyan; click to add its outline as a numbered polygon");
            rbMRect = ModeRadio("Rectangle", SpotterState.DrawMode.Rectangle, "Click two opposite corners (plan, axis-aligned): its 4 corners are numbered and listed");
            rbMCircle = ModeRadio("Circle", SpotterState.DrawMode.Circle, "Click the centre, then a point on the circle (centre + radius point are listed)");
            rbMPoint.Checked = true;
            Button finish = ActionButton("Done (Enter)", "End the polyline / close the polygon being drawn (Enter). With 'Create selection set' ticked it becomes a zone", delegate { SpotterState.FinishShape(); });
            finish.Tag = "primary";
            rbMEdit = ModeRadio("Edit (select / move)", SpotterState.DrawMode.Edit,
                "Click a point to grab it, then click its new position (snapped). Click a line to move its whole shape. " +
                "Ctrl+click a line = add a point there. Delete = delete the point / shape under the cursor. Esc = let go");
            FlowLayoutPanel modeRow = Flow(Caption("Draw:"), rbMPoint, rbMPolyline, rbMPolygon, rbMRect, rbMCircle, rbMFace, rbMEdit, finish);
            modeRow.Padding = new Padding(6, 4, 6, 0);
            AddAutoRow(root, modeRow);
            Mask(modeRow, TabPoints);
            Button zType = ActionButton("Type coordinates…", "Type (or paste from Excel) the points of the current shape as X, Y, Z in the selected units / calibrated system", delegate { TypeShape(); });
            Button zCat = ActionButton("CSI catalog…", "Edit the resource catalog: Category + material -> CSI section + quantity basis", delegate { TakeoffForm.OpenCatalog(); });
            Button zSelDxf = ActionButton("Selection → DXF", "Export the elements selected in Navisworks (e.g. a selection set) to AutoCAD DXF at the reported (shared) coordinates", delegate { SelectionToDxf(); });
            Button zClear = ActionButton("Clear zone", "Remove the last zone outline from the model", delegate { ZoneState.Clear(); });
            FlowLayoutPanel modeRow2 = Flow(zType, zCat, zSelDxf, zClear);
            modeRow2.Padding = new Padding(6, 0, 6, 0);
            AddAutoRow(root, modeRow2);
            Mask(modeRow2, TabPoints);

            // what the model labels show, and the output coordinate units
            // object snap toggles (AutoCAD OSNAP style)
            cbEndpoint = Check("End", "Endpoint: true corners and line ends (collinear pieces merged)");
            cbMidpoint = Check("Mid", "Midpoint of straight edges and lines");
            cbIntersection = Check("Int", "Intersection: where two real edges / lines meet");
            cbCenter = Check("Cen", "Center of circles, holes, pipes and round columns (hover the outline)");
            cbEdge = Check("Nearest", "Nearest point on an edge / line");
            // snap engine: Navisworks' own Measure snapping, or Spotter Takeoff Studio's object snap
            rbNative = new RadioButton { Text = "Navisworks snap (same as Measure)", AutoSize = true, Margin = new Padding(3, 4, 10, 2) };
            rbSpotter = new RadioButton { Text = "Own snap (End/Mid/Int/Cen)", AutoSize = true, Margin = new Padding(3, 4, 10, 2) };
            tips.SetToolTip(rbNative, "Uses Navisworks' single-point Measure tool and its snapping (set it in Options > Interface > Snapping)");
            tips.SetToolTip(rbSpotter, "Spotter Takeoff Studio's own object snap: End / Mid / Int / Cen / Nearest");
            FlowLayoutPanel engineRow = Flow(Caption("Snap:"), rbNative, rbSpotter);
            engineRow.Padding = new Padding(6, 4, 6, 0);
            AddAutoRow(root, engineRow);
            Mask(engineRow, TabPoints | TabZones);
            rbNative.CheckedChanged += OnEngineChanged;

            osnapRow = Flow(Caption("Object snap:"), cbEndpoint, cbMidpoint, cbIntersection, cbCenter, cbEdge);
            osnapRow.Padding = new Padding(6, 4, 6, 0);
            AddAutoRow(root, osnapRow);
            Mask(osnapRow, TabPoints | TabZones);

            cbName = Check("Name", "Show the point name (001, 002…) on the model");
            cbX = Check("X", "Show X on the model label");
            cbY = Check("Y", "Show Y on the model label");
            cbZ = Check("Z", "Show Z on the model label");
            cmbUnits = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100, Margin = new Padding(2, 2, 8, 2) };
            cmbUnits.Items.AddRange(SpotterState.OutputUnits);
            tips.SetToolTip(cmbUnits, "Units of the reported coordinates. Navisworks may store the model in other units (Revit = feet)");
            cbPreviewSel = Check("Preview selected only", "Show on the model only the rows selected in the list (Ctrl / Shift to select several)");
            cbPreviewSel.CheckedChanged += delegate { SpotterState.PreviewSelectedOnly = cbPreviewSel.Checked; SpotterState.Redraw(); };
            // marker colours: so points stay readable whatever the drawing colour is
            btnPointColor = ColorButton("Point", "Colour of the point dot", delegate { PickColor("PointColor"); });
            btnBoxColor = ColorButton("Label", "Colour of the label box, coordinate card and leader", delegate { PickColor("BoxColor"); });
            btnTextColor = ColorButton("Text", "Colour of the label text (and the ring around the dot)", delegate { PickColor("TextColor"); });
            nudTextSize = Num(9, 32, 0, 1);
            nudOpacity = Num(20, 100, 0, 5);
            tips.SetToolTip(nudTextSize, "Label text size (pixels)");
            tips.SetToolTip(nudOpacity, "Label box opacity (%)");
            Button presets = ActionButton("Presets ▾", "Ready-made high-contrast colour sets", null);
            presets.Click += delegate { PresetMenu().Show(presets, new Point(0, presets.Height)); };
            cbArrange = Check("Auto-arrange labels", "Move labels apart so points that are close together do not cover each other");
            nudShapeWidth = Num(0.5m, 12, 1, 0.5m);
            nudShapeWidth.Value = (decimal)Math.Max(0.5, Math.Min(12, SpotterState.Settings.ShapeLineWidth));
            tips.SetToolTip(nudShapeWidth, "Width of the drawn polyline / polygon / rectangle / circle lines (pixels); their colour = the Label colour");
            nudShapeWidth.ValueChanged += delegate { SpotterState.Settings.ShapeLineWidth = (double)nudShapeWidth.Value; SpotterState.Settings.Save(); SpotterState.Redraw(); };
            FlowLayoutPanel colorRow = Flow(Caption("Colours:"), btnPointColor, btnBoxColor, btnTextColor,
                Caption("Size"), nudTextSize, Caption("Opacity %"), nudOpacity, Caption("Line width"), nudShapeWidth, presets, cbArrange);
            colorRow.Padding = new Padding(6, 0, 6, 0);

            FlowLayoutPanel labelRow = Flow(Caption("Label:"), cbName, Caption("  Coordinates:"), cbX, cbY, cbZ, Caption("  Units"), cmbUnits, cbPreviewSel);
            labelRow.Padding = new Padding(6, 2, 6, 0);
            AddAutoRow(root, labelRow);
            AddAutoRow(root, colorRow);
            Mask(labelRow, TabPoints | TabZones);
            Mask(colorRow, TabPoints | TabZones);

            rbVisAbs = new RadioButton { Text = "Absolute (always visible)", AutoSize = true, Margin = new Padding(3, 4, 10, 2) };
            rbVisRel = new RadioButton { Text = "Relative (hidden behind walls / elements)", AutoSize = true, Margin = new Padding(3, 4, 10, 2) };
            tips.SetToolTip(rbVisAbs, "Markers are drawn on top of everything");
            tips.SetToolTip(rbVisRel, "A marker behind a wall, slab or any other element is hidden; it is checked when the camera stops moving");
            rbVisRel.CheckedChanged += delegate
            {
                if (loading) return;
                SpotterState.Settings.HideBehind = rbVisRel.Checked;
                SpotterState.Settings.Save();
                Occlusion.Reset();
            };
            FlowLayoutPanel visRow = Flow(Caption("Visibility:"), rbVisAbs, rbVisRel);
            visRow.Padding = new Padding(6, 0, 6, 0);
            AddAutoRow(root, visRow);
            Mask(visRow, TabPoints | TabZones);

            zoneLabel = new Label { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8, 4, 8, 0), Font = new Font("Segoe UI Semibold", 9f), MinimumSize = new Size(0, 24) };
            AddAutoRow(root, zoneLabel);
            Mask(zoneLabel, TabPoints);
            ZoneState.Changed += OnZoneChanged;

            cmdLabel = new Label { AutoSize = true, Margin = new Padding(3, 8, 10, 0), Font = new Font("Segoe UI Semibold", 9f) };
            Button cmdEnd = ActionButton("End (Esc)", "Finish the command: keep what was drawn and stop picking", delegate { SpotterState.EndCommand(); });
            cmdEnd.Tag = "primary";
            Button cmdCancel = ActionButton("Cancel", "Cancel the command: drop the unfinished polyline / polygon / zone and stop picking", delegate { SpotterState.CancelCommand(); });
            cmdCancel.Tag = "danger";
            cmdRow = Flow(cmdLabel, cmdEnd, cmdCancel);
            cmdRow.Padding = new Padding(6, 2, 6, 2);
            cmdRow.Visible = false;
            AddAutoRow(root, cmdRow);

            // ---- Import Zones tab
            Button iDxf = ActionButton("Import DWG / DXF…", "Read the zones (closed polylines / circles / closed line loops) from a DWG or DXF drawn in shared coordinates", delegate { ImportZonesDxf(); });
            iDxf.Tag = "primary";
            Button iPlace = ActionButton("Place again…", "Change the drawing units or the height / floor of the imported zones", delegate { PlaceImported(); });
            cbImpShow = Check("Show on model", "Draw the imported zones and their names on the model");
            cbImpShow.Checked = true;
            cbImpShow.CheckedChanged += delegate { ZoneState.ShowImported = cbImpShow.Checked; SpotterState.Redraw(); };
            Button iClear = ActionButton("Clear", "Forget the imported zones (also their saved copy for this model)", delegate
            {
                if (impFile != null && MessageBox.Show("Forget the " + ZoneState.Imported.Count + " imported zones of this model?\n(The selection sets already made stay in the model.)",
                                                       "Import zones", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                impFile = null; impLevel = null; ZoneState.Imported.Clear(); PointEditor.Cancel();
                try { string cf = ImportCache.FileFor(DocName()); if (cf != null && File.Exists(cf)) File.Delete(cf); } catch { }
                RefreshImportGrid(); SpotterState.Redraw();
            });
            Button iSaved = ActionButton("Saved imports…", "Open the imported zones saved for any model (they are saved automatically after every change, " +
                "and come back by themselves when the model is opened again)", delegate { OpenSavedImport(); });
            Button iAll = ActionButton("Tick all", "Tick every zone in the list (only the ones found, when Find is used)", delegate { TickImported(i => true, false); });
            Button iNone = ActionButton("Untick all", "Untick every zone in the list (only the ones found, when Find is used)", delegate { TickImported(i => false, false); });
            Button iTickSel = ActionButton("Tick selected", "Tick the rows selected in the list (click, Shift+click, Ctrl+click, Ctrl+A). Space = toggle the selected rows", delegate { TickImported(i => true, true); });
            Button iUntickSel = ActionButton("Untick selected", "Untick the rows selected in the list", delegate { TickImported(i => false, true); });
            txtImpFind = new TextBox { Width = 140, Margin = new Padding(2, 3, 6, 2) };
            tips.SetToolTip(txtImpFind, "Show only the zones whose name / layer match. Wildcards: AL-*  ·  *Floor*  ·  Zone?  ·  !Tags (exclude). Several words = all must match");
            txtImpFind.TextChanged += delegate { RefreshImportGrid(); };
            cbImpNames = Check("Names on model", "Draw the zone names on the model (off = lighter view with many zones)");
            cbImpNames.Checked = true;
            cbImpNames.CheckedChanged += delegate { ZoneState.ShowImportedNames = cbImpNames.Checked; SpotterState.Redraw(); };
            cbImpLabels = Check("Corner numbers + coordinates", "Show every corner of the imported zones on the model: Zone-P1, P2… with X / Y / Z");
            cbImpLabels.CheckedChanged += delegate { ZoneState.ShowImportedLabels = cbImpLabels.Checked; Occlusion.Reset(); SpotterState.Redraw(); };
            Button iEdit = ActionButton("Edit on model", "Move / reshape / delete the imported zones on the model (Edit tool): click a corner to move it, " +
                "click a line to move the whole zone, Ctrl+click a line = add a corner, click inside a zone = select it in the list, " +
                "Delete = delete the corner / zone under the cursor, Esc = let go. Ctrl+Z = undo. Click again to stop editing",
                delegate { EditImportedOnModel(); });
            btnImpEdit = iEdit;
            cbImpSnap = Check("Snap on zones", "Snap to the corners / midpoints / centres / lines of the imported zones when picking points or moving zone corners (Shift = no snap)");
            cbImpSnap.Checked = SpotterState.Settings.SnapZones;
            cbImpSnap.CheckedChanged += delegate { SpotterState.Settings.SnapZones = cbImpSnap.Checked; SpotterState.Settings.Save(); };
            btnZoneColor = ColorButton("Line colour", "Colour of the imported zone lines and names", delegate
            {
                using (ColorDialog cd = new ColorDialog { Color = FromHex(SpotterState.Settings.ZoneLineColor, Color.Teal), FullOpen = true, AnyColor = true })
                {
                    if (cd.ShowDialog(this) != DialogResult.OK) return;
                    SpotterState.Settings.ZoneLineColor = ToHex(cd.Color);
                }
                SpotterState.Settings.Save();
                PaintSwatch(btnZoneColor, FromHex(SpotterState.Settings.ZoneLineColor, Color.Teal));
                SpotterState.Redraw();
            });
            PaintSwatch(btnZoneColor, FromHex(SpotterState.Settings.ZoneLineColor, Color.Teal));
            nudZoneWidth = Num(0.5m, 12, 1, 0.5m);
            nudZoneWidth.Value = (decimal)Math.Max(0.5, Math.Min(12, SpotterState.Settings.ZoneLineWidth));
            tips.SetToolTip(nudZoneWidth, "Width of the imported zone lines (pixels)");
            nudZoneWidth.ValueChanged += delegate { SpotterState.Settings.ZoneLineWidth = (double)nudZoneWidth.Value; SpotterState.Settings.Save(); SpotterState.Redraw(); };
            Button iDel = ActionButton("Delete selected", "Delete the zones selected in the list (Delete key; Ctrl+Z = undo)", delegate { DeleteImportedRows(); });
            iDel.Tag = "danger";
            FlowLayoutPanel impRow = Flow(iDxf, iSaved, iPlace, iEdit, iDel, iClear, cbImpShow, cbImpNames, cbImpLabels, cbImpSnap, btnZoneColor, Caption("Width"), nudZoneWidth);
            impRow.Padding = new Padding(6, 6, 6, 0);
            AddAutoRow(root, impRow);
            Mask(impRow, TabImport);
            FlowLayoutPanel impFindRow = Flow(Caption("Find"), txtImpFind, iAll, iNone, iTickSel, iUntickSel);
            impFindRow.Padding = new Padding(6, 0, 6, 0);
            AddAutoRow(root, impFindRow);
            Mask(impFindRow, TabImport);
            impLabel = new Label { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8, 4, 8, 2), Font = new Font("Segoe UI Semibold", 9f), MinimumSize = new Size(0, 24) };
            AddAutoRow(root, impLabel);
            Mask(impLabel, TabImport);

            hoverLabel = new Label { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8, 4, 8, 4), Font = new Font("Consolas", 9f) };
            AddAutoRow(root, hoverLabel);
            Mask(hoverLabel, TabPoints | TabZones);

            // tick / find row: many points stay manageable
            txtFind = new TextBox { Width = 130, Margin = new Padding(2, 3, 6, 2) };
            tips.SetToolTip(txtFind, "Show only the rows whose number / ID / shape / snap / element match (e.g. PG2, Wall). Wildcards: PG*  ·  P?  ·  *Slab*  ·  !Wall (exclude). Empty = all rows");
            txtFind.TextChanged += delegate { ApplyFind(); };
            Button selAll = ActionButton("Tick all", "Tick every row in the list (only the rows found, when Find is used) - Ctrl+A", delegate { TickRows(r => true); });
            Button selNone = ActionButton("Untick all", "Untick every row", delegate { TickRows(r => false); });
            Button selInv = ActionButton("Invert", "Ticked rows become unticked and the other way round", delegate { TickRows(r => !r.Selected); });
            Button selShape = ActionButton("Tick shape", "Tick all the points of the shapes already ticked", delegate { TickRows(r => { SpotPoint q = r.Tag as SpotPoint; return r.Selected || (q != null && q.Shape != null && TickedShapes().Contains(q.Shape)); }); });
            FlowLayoutPanel tickRow = Flow(Caption("Find"), txtFind, selAll, selNone, selInv, selShape);
            tickRow.Padding = new Padding(6, 2, 6, 0);
            AddAutoRow(root, tickRow);
            Mask(tickRow, TabPoints);

            // point list
            grid = new TickGrid
            {
                Dock = DockStyle.Fill, ReadOnly = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None,
                EnableHeadersVisualStyles = false, Margin = new Padding(8, 4, 8, 4), MinimumSize = new Size(0, 120),
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal
            };
            // tick column = the row selection (click to tick / untick without losing the others; header = all / none)
            DataGridViewCheckBoxColumn tick = new DataGridViewCheckBoxColumn { Name = "Sel", HeaderText = "\u2611", FillWeight = 26, SortMode = DataGridViewColumnSortMode.NotSortable, ReadOnly = true };
            grid.Columns.Add(tick);
            grid.TickClicked += delegate(int row) { grid.Rows[row].Selected = !grid.Rows[row].Selected; };
            grid.TickHeaderClicked += delegate
            {
                bool all = grid.Rows.Cast<DataGridViewRow>().Where(r => r.Visible).All(r => r.Selected);
                TickRows(r => !all);
            };
            DataGridViewCheckBoxColumn show = new DataGridViewCheckBoxColumn { Name = "Show", HeaderText = "Show", FillWeight = 34, SortMode = DataGridViewColumnSortMode.NotSortable };
            grid.Columns.Add(show);
            grid.CellContentClick += OnShowClicked;
            AddColumn("No", "No.", 34);
            AddColumn("Id", "ID", 52);
            AddColumn("X", "X", 90);
            AddColumn("Y", "Y", 90);
            AddColumn("Z", "Z", 70);
            AddColumn("Snap", "Snap", 62);
            AddColumn("Shape", "Shape", 52);
            AddColumn("Element", "Element", 110);
            foreach (string c in new[] { "Id", "X", "Y", "Z" }) grid.Columns[c].ReadOnly = false;
            grid.CellValueChanged += OnGridCellEdited;
            grid.KeyDown += delegate(object s2, KeyEventArgs ke)
            {
                if (grid.IsCurrentCellInEditMode) return;
                if (ke.KeyCode == Keys.Delete) { DeleteSelected(null, EventArgs.Empty); ke.Handled = true; }
                else if (ke.Control && ke.KeyCode == Keys.Z) { SpotterState.Undo(); ke.Handled = true; }
                else if (ke.Control && ke.KeyCode == Keys.Y) { SpotterState.Redo(); ke.Handled = true; }
            };
            grid.CellMouseDown += delegate(object s2, DataGridViewCellMouseEventArgs me)
            {
                // right-click a row that is not selected: select it alone
                if (me.Button != MouseButtons.Right || me.RowIndex < 0 || grid.Rows[me.RowIndex].Selected) return;
                grid.ClearSelection();
                grid.Rows[me.RowIndex].Selected = true;
                grid.CurrentCell = grid.Rows[me.RowIndex].Cells[Math.Max(1, me.ColumnIndex)];
            };
            grid.ContextMenuStrip = RowMenu();
            grid.SelectionChanged += OnGridSelection;
            grid.CellDoubleClick += OnGridDoubleClick;
            tips.SetToolTip(grid, "Select a row to highlight it with its X/Y/Z on the model · double-click to open its viewpoint");
            // the point list and the Selection sets tab share the stretching row
            grid.Dock = DockStyle.Fill;
            setsView = new SetsView(delegate { return theme; }, tips) { Visible = false };
            findView = new QuickFindView(delegate { return theme; }, tips) { Visible = false };
            markupView = new MarkupView(delegate { return theme; }, tips) { Visible = false };
            setsView.Busy = delegate(bool b) { SetBusy(b); };
            findView.Busy = delegate(bool b) { SetBusy(b); };
            zoneGrid = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, Visible = false
            };
            foreach (string[] c in new[] { new[] { "Point", "60" }, new[] { "X", "100" }, new[] { "Y", "100" }, new[] { "Z", "80" } })
                zoneGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = c[0], FillWeight = int.Parse(c[1]), SortMode = DataGridViewColumnSortMode.NotSortable });
            listHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(8, 4, 8, 4), MinimumSize = new Size(0, 120) };
            listHost.Controls.Add(grid);
            listHost.Controls.Add(zoneGrid);
            importGrid = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
                RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, Visible = false
            };
            importGrid.KeyDown += delegate(object ks, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Delete && !importGrid.IsCurrentCellInEditMode) { DeleteImportedRows(); ke.Handled = true; }
                else if (ke.KeyCode == Keys.Space && !importGrid.IsCurrentCellInEditMode && importGrid.SelectedRows.Count > 1)
                {
                    DataGridViewRow first = importGrid.SelectedRows.Cast<DataGridViewRow>().OrderBy(r => r.Index).First();
                    bool on = !(first.Tag is int && impFile != null && impFile.Zones[(int)first.Tag].Ticked);
                    TickImported(i => on, true);
                    ke.Handled = true; ke.SuppressKeyPress = true;
                }
                else if (ke.Control && ke.KeyCode == Keys.Z) { SpotterState.Undo(); ke.Handled = true; }
                else if (ke.Control && ke.KeyCode == Keys.Y) { SpotterState.Redo(); ke.Handled = true; }
            };
            ZoneState.ImportedEdited += OnImportedEdited;
            ZoneState.ImportedPicked += OnImportedPicked;
            importGrid.SelectionChanged += delegate
            {
                if (importRefreshing) return;
                ZoneState.SelectedImported.Clear();
                foreach (DataGridViewRow r in importGrid.SelectedRows)
                    if (r.Tag is int && (int)r.Tag < ZoneState.Imported.Count) ZoneState.SelectedImported.Add(ZoneState.Imported[(int)r.Tag]);
                SpotterState.Redraw();
            };
            importGrid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Use", FillWeight = 32, SortMode = DataGridViewColumnSortMode.NotSortable });
            foreach (string[] c in new[] { new[] { "Zone (editable)", "120" }, new[] { "Layer", "80" }, new[] { "Points", "45" }, new[] { "Area", "70" }, new[] { "Z (editable)", "70" }, new[] { "Set", "70" }, new[] { "Floor (editable)", "80" } })
                importGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = c[0], FillWeight = int.Parse(c[1]), SortMode = DataGridViewColumnSortMode.NotSortable, ReadOnly = !c[0].EndsWith("(editable)") });
            tips.SetToolTip(importGrid, "Zone and Z cells are editable. Z: type the new height (reported units); with several rows selected it is applied to all of them. " +
                                        "Set: ✓ = selection set up to date, 'edited' = changed since → Update sets + re-quantify");
            importGrid.CellValueChanged += OnImportCellChanged;
            importGrid.CurrentCellDirtyStateChanged += delegate { if (importGrid.IsCurrentCellDirty && importGrid.CurrentCell is DataGridViewCheckBoxCell) importGrid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            listHost.Controls.Add(importGrid);
            listHost.Controls.Add(setsView);
            listHost.Controls.Add(findView);
            listHost.Controls.Add(markupView);
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(listHost, 0, root.RowStyles.Count - 1);

            actions2 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(6, 0, 6, 0) };
            Button xl = ActionButton("Export Excel", "Save the points as .xlsx", ExportExcel);
            xl.Tag = "primary";
            actions2.Controls.Add(xl);
            actions2.Controls.Add(ActionButton("Export CSV", "Save the points as .csv", ExportCsv));
            actions2.Controls.Add(ActionButton("Export DXF", "Draw the points at their exact coordinates in a .dxf (AutoCAD / any CAD)", ExportDxf));
            actions2.Controls.Add(ActionButton("Import…", "Load numbered coordinates from Excel / CSV and show them on the model", ImportPoints));
            actions2.Controls.Add(ActionButton("Copy", "Copy the table to the clipboard (paste into Excel)", CopyTable));
            actions2.Controls.Add(ActionButton("Save list", "Save the point list to a .json file", SaveList));
            actions2.Controls.Add(ActionButton("Load list", "Load a point list from a .json file", LoadList));
            actions2.Controls.Add(ActionButton("Log", "Open the diagnostics log (send it if something does not work)", delegate
            {
                Log.Info("log opened from panel");
                try { System.Diagnostics.Process.Start("notepad.exe", "\"" + Log.FilePath + "\""); } catch { }
            }));
            AddAutoRow(root, actions2);
            Mask(actions2, TabPoints);

            cbImpSets = Check("Create selection set", "One selection set per ticked zone (folder " + ZoneSelector.SetFolder + ")");
            cbImpSets.Checked = true;
            cbImpTakeoff = Check("CSI take-off", "Itemized CSI take-off of the ticked zones (one Zone value per zone)");
            cbImpTakeoff.Checked = true;
            Button iRun = ActionButton("Run on ticked zones", "Selection sets and / or CSI take-off for every ticked zone. While it runs: click again to stop " +
                "after the current zone (what is done is kept: run again and choose Resume)", delegate { RunImported(false); });
            btnImpRun = iRun;
            iRun.Tag = "primary";
            Button iXl = ActionButton("Corners → Excel", "Numbered corners (Zone-P1, P2…) of the ticked zones with their X / Y / Z", delegate { ExportImportedCorners(); });
            Button iCat = ActionButton("CSI catalog…", "Edit the resource catalog", delegate { TakeoffForm.OpenCatalog(); });
            cmbImpName = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110, Margin = new Padding(2, 4, 8, 2) };
            cmbImpName.Items.AddRange(ZoneImport.NamingModes);
            cmbImpName.SelectedItem = SpotterState.Settings.ImportNaming;
            if (cmbImpName.SelectedIndex < 0) cmbImpName.SelectedIndex = 0;
            tips.SetToolTip(cmbImpName, "Zone and selection set names: the layer name in the drawing (several outlines on a layer: Layer 1, Layer 2…), layer + the text inside, or the text inside");
            cmbImpName.SelectedIndexChanged += delegate { RenameImported(Convert.ToString(cmbImpName.SelectedItem)); };
            cbImpPerLayer = Check("One set per layer", "One selection set per layer, named after the layer, holding the elements of all its ticked zones");
            cbImpPerLayer.Checked = SpotterState.Settings.SetPerLayer;
            cbImpPerLayer.CheckedChanged += delegate { SpotterState.Settings.SetPerLayer = cbImpPerLayer.Checked; SpotterState.Settings.Save(); };
            Button iUpd = ActionButton("Update sets + re-quantify", "After editing zones (corners, Z, names): rebuild the selection sets of the ticked zones in place " +
                "(same names, no duplicates) and run the take-off again with the settings of their last run. Zones never run ask for the settings first", delegate { RunImported(true); });
            btnImpUpd = iUpd;
            FlowLayoutPanel impRun = Flow(Caption("Name by"), cmbImpName, cbImpSets, cbImpPerLayer, cbImpTakeoff, iRun, iUpd, iXl, iCat);
            impRun.Padding = new Padding(6, 0, 6, 4);
            AddAutoRow(root, impRun);
            Mask(impRun, TabImport);

            // selection sets of a run: how they are stored, which extra sets, and the colour check on the model
            SpotterSettings ss = SpotterState.Settings;
            CheckBox cbCompact = Check("Compact sets", "Store a tree node (category / level / file part) instead of all its elements when every one of them is in the set: " +
                                       "much faster to create and select, lighter NWF. The take-off reads them back element by element. " +
                                       "Note: an element added later under such a node (model update) is in the set too");
            CheckBox cbAllFloor = Check("All zones per floor", "Floors between the zones: one more set per floor with all its zones (the floor folder in the Sets window already selects them all)");
            CheckBox cbCut = Check("Cut (shared) sets", "Floors between the zones: one more set per zone with the elements it shares with another zone / floor, to review");
            CheckBox cbChecks = Check("Check sets", "After a run: folder 00 Checks with the elements in the zones' area not counted, partly counted, and found by more than one zone");
            cbCompact.Checked = ss.SetsCompact; cbAllFloor.Checked = ss.SetsAllFloor; cbCut.Checked = ss.SetsCut; cbChecks.Checked = ss.SetsChecks;
            cbCompact.CheckedChanged += delegate { ss.SetsCompact = cbCompact.Checked; ss.Save(); };
            cbAllFloor.CheckedChanged += delegate { ss.SetsAllFloor = cbAllFloor.Checked; ss.Save(); };
            cbCut.CheckedChanged += delegate { ss.SetsCut = cbCut.Checked; ss.Save(); };
            cbChecks.CheckedChanged += delegate { ss.SetsChecks = cbChecks.Checked; ss.Save(); };
            Button iColFloor = ActionButton("Colour by floor", "Colour the model by the floor folders of " + ZoneSelector.SetFolder + " (temporary colours: nothing is saved in the model)", delegate { ColourBy(true); });
            Button iColZone = ActionButton("Colour by zone", "Colour the model by the zone sets of " + ZoneSelector.SetFolder + " (temporary colours)", delegate { ColourBy(false); });
            Button iColReset = ActionButton("Reset colours", "Back to the model's own colours", delegate { ResetColours(); });
            FlowLayoutPanel impSets = Flow(Caption("Sets"), cbCompact, cbAllFloor, cbCut, cbChecks, iColFloor, iColZone, iColReset);
            impSets.Padding = new Padding(6, 0, 6, 4);
            AddAutoRow(root, impSets);
            Mask(impSets, TabImport);

            // collapsible settings
            settingsToggle = new Button { Text = "⚙  Settings  ▸", AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(8, 6, 8, 2), Cursor = Cursors.Hand };
            AddAutoRow(root, settingsToggle);
            Mask(settingsToggle, TabPoints | TabZones);

            snapBox = new GroupBox { Text = "Snap", Dock = DockStyle.Top, Height = 84, Margin = new Padding(8, 4, 8, 4) };

            nudRadius = Num(4, 60, 0, 1);
            nudAngle = Num(1, 89, 0, 1);
            tips.SetToolTip(nudRadius, "How close (in screen pixels) the cursor must be to a corner / edge to snap");
            tips.SetToolTip(nudAngle, "Faces meeting at more than this angle form a real edge. Raise it if curved surfaces show too many edges");
            FlowLayoutPanel sf2 = Flow(Caption("Radius px"), nudRadius, Caption("Edge angle °"), nudAngle);
            snapBox.Controls.Add(Stack(sf2));

            labelBox = new GroupBox { Text = "Labels & output", Dock = DockStyle.Top, Height = 108, Margin = new Padding(8, 0, 8, 4) };
            txtPrefix = new TextBox { Width = 60 };
            tips.SetToolTip(txtPrefix, "Optional prefix for point IDs, e.g. SP- gives SP-001");
            nudScale = Num(0.5m, 3m, 1, 0.1m);
            nudDecimals = Num(0, 6, 0, 1);
            cbViewpoints = Check("Save viewpoint per point", "Adds 001-PS View, 002-PS View… to the \"" + SpotterState.ViewpointFolder + "\" folder");
            cbMarkers = Check("Show markers", "Show numbered markers on the model");
            FlowLayoutPanel lf1 = Flow(Caption("Prefix"), txtPrefix, Caption("Label size"), nudScale, Caption("Decimals"), nudDecimals);
            FlowLayoutPanel lf2 = Flow(cbViewpoints, cbMarkers);
            labelBox.Controls.Add(Stack(lf1, lf2));

            GroupBox coordBox = new GroupBox { Text = "Coordinate system", Dock = DockStyle.Top, Height = 84, Margin = new Padding(8, 0, 8, 4) };
            offsetLabel = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 0) };
            Button calib = ActionButton("Calibrate from selected point…",
                "Type the true project coordinates of the selected point; all points are shifted to match", Calibrate);
            Button reset = ActionButton("Reset", "Remove the calibration shift", delegate { SpotterState.ResetCalibration(); });
            coordBox.Controls.Add(Stack(Flow(offsetLabel), Flow(calib, reset)));

            hintLabel = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 2, 8, 6),
                Text = "Click = add point · Shift+Click = no snap · Backspace = undo · Esc = finish · wheel / middle mouse = zoom / pan" };

            settingsPanel = new Panel { Dock = DockStyle.Fill, AutoSize = true, Visible = false, Margin = new Padding(0) };
            settingsPanel.Controls.Add(hintLabel);   // docked Top: the last one added sits on top
            settingsPanel.Controls.Add(coordBox);
            settingsPanel.Controls.Add(labelBox);
            settingsPanel.Controls.Add(snapBox);
            AddAutoRow(root, settingsPanel);
            Mask(settingsPanel, TabPoints | TabZones);
            settingsToggle.Click += delegate
            {
                settingsPanel.Visible = !settingsPanel.Visible;
                settingsWasOpen = settingsPanel.Visible;
                settingsToggle.Text = settingsPanel.Visible ? "⚙  Settings  ▾" : "⚙  Settings  ▸";
                Relayout();
            };

            // settings changes
            EventHandler changed = delegate { SaveSettingsFromUi(); };
            cmbUnits.SelectedIndexChanged += delegate { SaveSettingsFromUi(); };
            foreach (CheckBox c in new[] { cbEndpoint, cbMidpoint, cbEdge, cbIntersection, cbCenter, cbViewpoints, cbMarkers, cbName, cbX, cbY, cbZ, cbArrange }) c.CheckedChanged += changed;
            foreach (NumericUpDown n in new[] { nudRadius, nudAngle, nudScale, nudDecimals, nudTextSize, nudOpacity }) n.ValueChanged += changed;
            txtPrefix.TextChanged += changed;
            nudAngle.ValueChanged += delegate { Snapper.ClearCache(); };
        }

        void AddRow(TableLayoutPanel root, Control c, int height)
        {
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            root.Controls.Add(c, 0, root.RowStyles.Count - 1);   // fixed row: hidden rows must not shift the others
            fixedRows[c] = height;
        }

        readonly Dictionary<Control, int> fixedRows = new Dictionary<Control, int>();
        /// <summary>What ShowTab / minimize asked for (Control.Visible reads false while the pane itself is not shown yet).</summary>
        readonly Dictionary<Control, bool> shown = new Dictionary<Control, bool>();

        /// <summary>A fixed-height row whose control is hidden (KPI tiles on another tab, the pick button…) takes no room.</summary>
        void FixRowHeights()
        {
            if (root == null) return;
            foreach (KeyValuePair<Control, int> kv in fixedRows)
            {
                if (kv.Key == header || kv.Key.Parent != root) continue;
                int row = root.GetRow(kv.Key);
                bool on;
                if (!shown.TryGetValue(kv.Key, out on)) on = true;
                if (row >= 0 && row < root.RowStyles.Count) root.RowStyles[row].Height = on ? kv.Value : 0;
            }
        }

        static void AddAutoRow(TableLayoutPanel root, Control c)
        {
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(c, 0, root.RowStyles.Count - 1);
        }

        Control Stack(params Control[] rows)
        {
            TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length };
            foreach (Control r in rows) { t.RowStyles.Add(new RowStyle(SizeType.AutoSize)); t.Controls.Add(r); }
            return t;
        }

        // ------------------------------------------------------------------ sizes: screen scaling

        static float dpi;

        /// <summary>Screen scaling (1 = 100 %, 1.5 = 150 %): fixed pixel sizes grow with it so text is never cut at 125 / 150 %.</summary>
        public static float Dpi
        {
            get
            {
                if (dpi <= 0)
                {
                    try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) dpi = g.DpiX / 96f; } catch { dpi = 1; }
                    if (dpi < 1 || float.IsNaN(dpi)) dpi = 1;
                }
                return dpi;
            }
        }

        /// <summary>A 100 % pixel size at the screen's scaling.</summary>
        public static int S(int px) { return (int)Math.Round(px * Dpi); }

        /// <summary>
        /// A row of controls that wraps on a narrow pane. A caption (label) stays on the same line as the control after it,
        /// so "Units" never ends a line with its list on the next one.
        /// </summary>
        static FlowLayoutPanel Flow(params Control[] items)
        {
            FlowLayoutPanel f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i] is Label && i + 1 < items.Length && !(items[i + 1] is Label))
                {
                    FlowLayoutPanel pair = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0), Padding = new Padding(0) };
                    pair.Controls.Add(items[i]);
                    pair.Controls.Add(items[i + 1]);
                    f.Controls.Add(pair);
                    i++;
                    continue;
                }
                f.Controls.Add(items[i]);
            }
            return f;
        }

        CheckBox Check(string text, string tip)
        {
            CheckBox c = new CheckBox { Text = text, AutoSize = true, Margin = new Padding(3, 4, 10, 2) };
            tips.SetToolTip(c, tip);
            return c;
        }

        static Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(3, 6, 2, 0) };
        }

        static NumericUpDown Num(decimal min, decimal max, int decimals, decimal step)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = step, Width = S(60), Margin = new Padding(2, 2, 8, 2) };
        }

        Button ActionButton(string text, string tip, EventHandler click)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(2, 4, 2, 0), Padding = new Padding(4, 1, 4, 1), Cursor = Cursors.Hand };
            b.Click += click;
            tips.SetToolTip(b, tip);
            return b;
        }

        void AddColumn(string name, string header, int weight)
        {
            DataGridViewTextBoxColumn c = new DataGridViewTextBoxColumn { Name = name, HeaderText = header, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable, ReadOnly = true };
            if (name == "X" || name == "Y" || name == "Z") c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            grid.Columns.Add(c);
        }

        // ------------------------------------------------------------------ settings

        void LoadSettingsToUi()
        {
            loading = true;
            SpotterSettings s = SpotterState.Settings;
            cbEndpoint.Checked = s.SnapEndpoint;
            cbMidpoint.Checked = s.SnapMidpoint;
            cbEdge.Checked = s.SnapEdge;
            rbNative.Checked = s.NativeSnap;
            rbSpotter.Checked = !s.NativeSnap;
            osnapRow.Enabled = !s.NativeSnap;
            cbIntersection.Checked = s.SnapIntersection;
            cbCenter.Checked = s.SnapCenter;
            cbViewpoints.Checked = s.SaveViewpoints;
            cbMarkers.Checked = s.ShowMarkers;
            cbX.Checked = s.LabelX;
            cbY.Checked = s.LabelY;
            cbZ.Checked = s.LabelZ;
            cbName.Checked = s.LabelName;
            cbArrange.Checked = s.AutoArrange;
            rbVisRel.Checked = s.HideBehind;
            rbVisAbs.Checked = !s.HideBehind;
            nudTextSize.Value = Clamp(s.TextSize, nudTextSize);
            nudOpacity.Value = Clamp(s.BoxOpacity, nudOpacity);
            UpdateColorButtons();
            int ui = Array.IndexOf(SpotterState.OutputUnits, s.OutputUnit);
            cmbUnits.SelectedIndex = ui >= 0 ? ui : 0;
            nudRadius.Value = Clamp((decimal)s.SnapRadiusPx, nudRadius);
            nudAngle.Value = Clamp((decimal)s.FeatureAngle, nudAngle);
            nudScale.Value = Clamp((decimal)s.LabelScale, nudScale);
            nudDecimals.Value = Clamp(s.Decimals, nudDecimals);
            txtPrefix.Text = s.Prefix;
            loading = false;
        }

        static decimal Clamp(decimal v, NumericUpDown n) { return Math.Max(n.Minimum, Math.Min(n.Maximum, v)); }

        void SaveSettingsFromUi()
        {
            if (loading) return;
            SpotterSettings s = SpotterState.Settings;
            s.SnapEndpoint = cbEndpoint.Checked;
            s.SnapMidpoint = cbMidpoint.Checked;
            s.SnapEdge = cbEdge.Checked;
            s.SnapIntersection = cbIntersection.Checked;
            s.SnapCenter = cbCenter.Checked;
            s.SaveViewpoints = cbViewpoints.Checked;
            s.ShowMarkers = cbMarkers.Checked;
            s.LabelX = cbX.Checked;
            s.LabelY = cbY.Checked;
            s.LabelZ = cbZ.Checked;
            s.LabelName = cbName.Checked;
            s.AutoArrange = cbArrange.Checked;
            s.TextSize = (int)nudTextSize.Value;
            s.BoxOpacity = (int)nudOpacity.Value;
            if (cmbUnits.SelectedItem != null) s.OutputUnit = (string)cmbUnits.SelectedItem;
            s.SnapRadiusPx = (double)nudRadius.Value;
            s.FeatureAngle = (double)nudAngle.Value;
            s.LabelScale = (double)nudScale.Value;
            s.Decimals = (int)nudDecimals.Value;
            s.Prefix = txtPrefix.Text;
            s.Save();
            RefreshGrid();
            SpotterState.Redraw();
        }

        // ------------------------------------------------------------------ refresh

        void OnPointsChanged(object sender, EventArgs e)
        {
            if (InvokeRequired) { BeginInvoke(new Action(RefreshGrid)); return; }
            RefreshGrid();
        }

        void OnStatusChanged(object sender, EventArgs e)
        {
            if (InvokeRequired) { BeginInvoke(new Action(RefreshStatus)); return; }
            RefreshStatus();
        }

        void RefreshGrid()
        {
            string f = "F" + SpotterState.Settings.Decimals;
            CultureInfo ci = CultureInfo.InvariantCulture;
            HashSet<int> keep = new HashSet<int>(SpotterState.SelectedNumbers);
            int oldCount = grid.Rows.Count;
            int firstShown = grid.Rows.Count > 0 ? grid.FirstDisplayedScrollingRowIndex : 0;
            refreshing = true;
            grid.Rows.Clear();
            foreach (SpotPoint p in SpotterState.Points)
            {
                V3 o = SpotterState.Out(p);
                int i = grid.Rows.Add(keep.Contains(p.Number), !p.Hidden, p.Number, SpotterState.Label(p), o.X.ToString(f, ci), o.Y.ToString(f, ci), o.Z.ToString(f, ci), p.Snap, Export.ShapeName(p), p.Element);
                grid.Rows[i].Tag = p;
                grid.Rows[i].Selected = keep.Contains(p.Number);
                if (p.Hidden && theme != null) grid.Rows[i].DefaultCellStyle.ForeColor = theme.Muted;
                if (theme != null && p.Snap == "Surface") grid.Rows[i].Cells["Snap"].Style.ForeColor = theme.Warn;
            }
            refreshing = false;
            ApplyFind();
            if (grid.Rows.Count > 0)
            {
                // a new point scrolls to the end; anything else keeps the view where it was
                int target = grid.Rows.Count > oldCount ? grid.Rows.Count - 1 : Math.Min(firstShown, grid.Rows.Count - 1);
                if (target >= 0) grid.FirstDisplayedScrollingRowIndex = target;
            }
            UpdateSelection();

            int n = SpotterState.Points.Count;
            int picked = SpotterState.Points.Count(p => p.Snap != "Imported");
            int snapped = SpotterState.Points.Count(p => p.Snap != "Surface" && p.Snap != "Imported");
            kpiCount.Value = n.ToString();
            kpiSnapped.Value = picked == 0 ? "–" : (100.0 * snapped / picked).ToString("0") + "%";
            kpiSnapped.ValueColor = picked == 0 || snapped == picked ? (Color?)null : theme == null ? (Color?)null : theme.Warn;
            kpiLast.Value = n == 0 ? "–" : SpotterState.Points[n - 1].Snap;
            kpiUnits.Value = SpotterState.OutputUnitName;
            if (offsetLabel != null)
            {
                SpotterSettings st = SpotterState.Settings;
                offsetLabel.Text = "Model units: " + SpotterState.UnitsName + "  →  output: " + SpotterState.OutputUnitName +
                    "\nCalibration shift: " + (SpotterState.HasOffset
                        ? string.Format(ci, "dX {0:0.###}  dY {1:0.###}  dZ {2:0.###}", st.OffsetX, st.OffsetY, st.OffsetZ)
                        : "none");
            }
        }

        void RefreshStatus()
        {
            if (theme == null) return;
            if (btnImpEdit != null)
            {
                bool editing = PointEditor.On;
                btnImpEdit.Text = editing ? "■  Editing (click to stop)" : "Edit on model";
                btnImpEdit.BackColor = editing ? theme.Accent : theme.Surface;
                btnImpEdit.ForeColor = editing ? theme.AccentText : theme.Text;
                btnImpEdit.FlatAppearance.BorderColor = editing ? theme.Accent : theme.Border;
                btnImpEdit.Font = new Font(btnImpEdit.Font, editing ? FontStyle.Bold : FontStyle.Regular);
            }
            pickButton.Text = SpotterState.Picking && !SpotterState.ZoneCapture ? "■  END PICKING   (Esc)" : "▶  START PICKING";
            if (compact) pickButton.Text += "    ·  " + SpotterState.Points.Count + " points";
            bool pts = SpotterState.Picking && !SpotterState.ZoneCapture;
            pickButton.BackColor = pts ? theme.Neg : theme.Accent;
            pickButton.ForeColor = pts ? Color.White : theme.AccentText;
            UpdateCommandBar();

            SnapResult h = SpotterState.Hover;
            if (!SpotterState.Picking || h == null)
            {
                hoverLabel.Text = !SpotterState.Picking ? "Not picking"
                    : SpotterState.Settings.NativeSnap ? "Navisworks measure is on - click points on the model (STOP PICKING = finish)"
                    : "Move over the model…";
                hoverLabel.ForeColor = theme.Muted;
                return;
            }
            string f = "F" + SpotterState.Settings.Decimals;
            CultureInfo ci = CultureInfo.InvariantCulture;
            V3 ho = SpotterState.Out(h.Point);
            hoverLabel.Text = string.Format("{0,-8} X {1}  Y {2}  Z {3}", h.Kind, ho.X.ToString(f, ci), ho.Y.ToString(f, ci), ho.Z.ToString(f, ci));
            if (h.Note != null) hoverLabel.Text += "\n" + h.Note;
            hoverLabel.ForeColor = h.Kind == SnapKind.Surface ? theme.Warn : theme.Pos;
        }

        // ------------------------------------------------------------------ grid actions

        bool refreshing;

        void OnGridSelection(object sender, EventArgs e)
        {
            if (refreshing) return;
            UpdateSelection();
            SpotterState.Redraw();
        }

        /// <summary>Ticks the visible rows for which want() is true (hidden rows by Find keep their tick unless all are being cleared).</summary>
        void TickRows(Func<DataGridViewRow, bool> want)
        {
            refreshing = true;
            List<bool> states = grid.Rows.Cast<DataGridViewRow>().Select(r => r.Visible ? want(r) : r.Selected).ToList();
            for (int i = 0; i < grid.Rows.Count; i++) grid.Rows[i].Selected = states[i];
            refreshing = false;
            UpdateSelection();
            SpotterState.Redraw();
        }

        HashSet<string> TickedShapes()
        {
            return new HashSet<string>(SelectedPoints().Where(p => p.Shape != null).Select(p => p.Shape));
        }

        /// <summary>Find box: hides the rows that do not contain the text.</summary>
        void ApplyFind()
        {
            if (txtFind == null) return;
            string t = txtFind.Text.Trim();
            string[] words = t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            grid.CurrentCell = null;
            foreach (DataGridViewRow r in grid.Rows)
            {
                SpotPoint p = r.Tag as SpotPoint;
                if (p == null) continue;
                r.Visible = Wild.Match(t, p.Number.ToString(), SpotterState.Label(p), p.Shape ?? "", p.Snap ?? "", p.Element ?? "");
            }
        }

        /// <summary>The points an export takes: all, or only the ticked ones when some (not all) are ticked and the user says so.</summary>
        List<SpotPoint> ExportPoints(string what)
        {
            List<SpotPoint> sel = SelectedPoints();
            if (sel.Count < 2 || sel.Count == SpotterState.Points.Count) return SpotterState.Points;
            DialogResult a = MessageBox.Show(sel.Count + " of " + SpotterState.Points.Count + " points are ticked.\n\nYes = export only the ticked points\nNo = export all points",
                what, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (a == DialogResult.Cancel) return null;
            return a == DialogResult.Yes ? SpotterState.Points.Where(p => sel.Contains(p)).ToList() : SpotterState.Points;
        }

        void UpdateSelection()
        {
            SpotterState.SelectedNumbers.Clear();
            foreach (SpotPoint sp in SelectedPoints()) SpotterState.SelectedNumbers.Add(sp.Number);
            SpotPoint p = grid.CurrentRow == null || !grid.CurrentRow.Selected ? null : grid.CurrentRow.Tag as SpotPoint;
            SpotterState.SelectedNumber = p == null ? -1 : p.Number;
            // the tick column mirrors the selection
            bool was = refreshing;
            refreshing = true;
            foreach (DataGridViewRow r in grid.Rows)
            {
                DataGridViewCell c = r.Cells["Sel"];
                if (!Equals(c.Value, r.Selected)) c.Value = r.Selected;
            }
            refreshing = was;
            if (kpiSel != null) kpiSel.Value = SpotterState.SelectedNumbers.Count == 0 ? "–" : SpotterState.SelectedNumbers.Count + " / " + SpotterState.Points.Count;
        }

        List<SpotPoint> SelectedPoints()
        {
            return grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag as SpotPoint).Where(p => p != null).ToList();
        }

        /// <summary>"Show" tick box: hide / show that point on the model.</summary>
        void OnShowClicked(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || grid.Columns[e.ColumnIndex].Name != "Show") return;
            SpotPoint p = grid.Rows[e.RowIndex].Tag as SpotPoint;
            if (p == null) return;
            grid.CancelEdit();
            // rebuilding the rows inside the grid's own click event is re-entrant: do it right after
            BeginInvoke(new Action(delegate { SpotterState.SetHidden(new[] { p }, !p.Hidden); }));
        }

        void OnGridDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0) return;
            SpotPoint p = grid.Rows[e.RowIndex].Tag as SpotPoint;
            if (p == null || string.IsNullOrEmpty(p.Viewpoint)) return;
            try
            {
                Document doc = NavisApp.ActiveDocument;
                foreach (SavedItem si in doc.SavedViewpoints.RootItem.Children)
                {
                    GroupItem g = si as GroupItem;
                    if (g == null || g.DisplayName != SpotterState.ViewpointFolder) continue;
                    foreach (SavedItem v in g.Children)
                        if (v.DisplayName == p.Viewpoint && v is SavedViewpoint)
                        {
                            doc.SavedViewpoints.CurrentSavedViewpoint = (SavedViewpoint)v;
                            return;
                        }
                }
            }
            catch { }
        }

        void DeleteSelected(object sender, EventArgs e)
        {
            List<SpotPoint> sel = SelectedPoints();
            if (sel.Count == 0) return;
            SpotterState.PushUndo();
            PointEditor.Cancel();
            foreach (SpotPoint p in sel) PointEditor.DeletePoint(p);
            SpotterState.OnPointsChanged();
        }

        /// <summary>Every point of the shapes the selected rows belong to.</summary>
        void DeleteShapes()
        {
            HashSet<string> ids = new HashSet<string>(SelectedPoints().Where(p => p.Shape != null).Select(p => p.Shape));
            if (ids.Count == 0) { MessageBox.Show("Select a row of a polyline / polygon / rectangle / circle first.", "Delete shape"); return; }
            SpotterState.PushUndo();
            PointEditor.Cancel();
            SpotterState.Points.RemoveAll(p => p.Shape != null && ids.Contains(p.Shape));
            SpotterState.OnPointsChanged();
        }

        /// <summary>Typed X / Y / Z (reported coordinates) or ID in the list.</summary>
        void OnGridCellEdited(object sender, DataGridViewCellEventArgs e)
        {
            if (refreshing || e.RowIndex < 0) return;
            SpotPoint p = grid.Rows[e.RowIndex].Tag as SpotPoint;
            if (p == null) return;
            string col = grid.Columns[e.ColumnIndex].Name;
            if (col != "X" && col != "Y" && col != "Z" && col != "Id") return;
            string txt = Convert.ToString(grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value ?? "").Trim();
            if (col == "Id")
            {
                if (txt == SpotterState.Label(p)) return;
                SpotterState.PushUndo();
                p.Name = txt.Length == 0 ? null : txt;
            }
            else
            {
                double v;
                if (!double.TryParse(txt.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                {
                    BeginInvoke(new Action(RefreshGrid));   // not a number: put the old value back
                    return;
                }
                V3 o = SpotterState.Out(p);
                double cur = col == "X" ? o.X : col == "Y" ? o.Y : o.Z;
                if (Math.Abs(cur - v) < 1e-9) return;
                o = col == "X" ? new V3(v, o.Y, o.Z) : col == "Y" ? new V3(o.X, v, o.Z) : new V3(o.X, o.Y, v);
                SpotterState.PushUndo();
                PointEditor.MovePoint(p, SpotterState.In(o), "Typed");
                Log.Info("edit: point " + p.Number + " " + col + " typed");
            }
            // rebuilding the rows inside the grid's own edit event is re-entrant: do it right after
            BeginInvoke(new Action(SpotterState.OnPointsChanged));
        }

        /// <summary>Right-click menu of the point list.</summary>
        ContextMenuStrip RowMenu()
        {
            ContextMenuStrip m = new ContextMenuStrip();
            ToolStripMenuItem move = new ToolStripMenuItem("Move point on the model…", null, delegate { SpotPoint p = CurrentPoint(); if (p != null) MoveOnModel(p, false); });
            ToolStripMenuItem moveShape = new ToolStripMenuItem("Move whole shape (this point → new position)…", null, delegate { SpotPoint p = CurrentPoint(); if (p != null) MoveOnModel(p, true); });
            ToolStripMenuItem selShape = new ToolStripMenuItem("Select whole shape", null, delegate { SelectShape(); });
            ToolStripMenuItem del = new ToolStripMenuItem("Delete point(s)", null, DeleteSelected);
            ToolStripMenuItem delShape = new ToolStripMenuItem("Delete whole shape", null, delegate { DeleteShapes(); });
            ToolStripMenuItem close = new ToolStripMenuItem("Close / open shape", null, delegate { ToggleClosed(); });
            ToolStripMenuItem explode = new ToolStripMenuItem("Explode shape (separate points)", null, delegate { Explode(); });
            ToolStripMenuItem hide = new ToolStripMenuItem("Hide / show on the model", null, delegate
            {
                List<SpotPoint> sel = SelectedPoints();
                if (sel.Count > 0) SpotterState.SetHidden(sel, !sel[0].Hidden);
            });
            m.Items.AddRange(new ToolStripItem[] { move, moveShape, selShape, new ToolStripSeparator(), del, delShape, new ToolStripSeparator(), close, explode, hide });
            m.Opening += delegate(object s2, System.ComponentModel.CancelEventArgs ce)
            {
                SpotPoint p = CurrentPoint();
                if (p == null) { ce.Cancel = true; return; }
                bool shape = p.Shape != null;
                moveShape.Enabled = selShape.Enabled = delShape.Enabled = explode.Enabled = shape;
                close.Enabled = shape && (p.Shape.StartsWith("PL") || p.Shape.StartsWith("PG"));
                close.Text = shape && p.Closed ? "Open shape (remove the closing line)" : "Close shape";
            };
            return m;
        }

        SpotPoint CurrentPoint()
        {
            if (grid.CurrentRow != null && grid.CurrentRow.Selected) return grid.CurrentRow.Tag as SpotPoint;
            List<SpotPoint> sel = SelectedPoints();
            return sel.Count > 0 ? sel[0] : null;
        }

        /// <summary>Edit mode with the point (or its shape) already grabbed: the next click on the model is the new position.</summary>
        void MoveOnModel(SpotPoint p, bool whole)
        {
            if (curTab != TabPoints) ShowTab(TabPoints);
            rbMEdit.Checked = true;
            StartCommand(false);
            if (!SpotterState.Picking) return;
            if (whole) PointEditor.StartMoveShape(p); else PointEditor.StartMovePoint(p);
            UpdateCommandBar();
            SpotterState.Redraw();
        }

        void SelectShape()
        {
            SpotPoint p = CurrentPoint();
            if (p == null || p.Shape == null) return;
            refreshing = true;
            foreach (DataGridViewRow r in grid.Rows) { SpotPoint q = r.Tag as SpotPoint; r.Selected = q != null && q.Shape == p.Shape; }
            refreshing = false;
            UpdateSelection();
            SpotterState.Redraw();
        }

        void ToggleClosed()
        {
            SpotPoint p = CurrentPoint();
            if (p == null || p.Shape == null) return;
            List<SpotPoint> l = SpotterState.Points.Where(q => q.Shape == p.Shape).ToList();
            if (!p.Closed && l.Count < 3) { MessageBox.Show("A closed shape needs at least 3 points.", "Close shape"); return; }
            SpotterState.PushUndo();
            bool c = !p.Closed;
            foreach (SpotPoint q in l) q.Closed = c;
            SpotterState.OnPointsChanged();
        }

        void Explode()
        {
            SpotPoint p = CurrentPoint();
            if (p == null || p.Shape == null) return;
            SpotterState.PushUndo();
            string id = p.Shape;
            foreach (SpotPoint q in SpotterState.Points.Where(q => q.Shape == id)) { q.Shape = null; q.Closed = false; }
            SpotterState.OnPointsChanged();
        }

        void ClearAll(object sender, EventArgs e)
        {
            if (SpotterState.Points.Count == 0) return;
            using (ClearDialog d = new ClearDialog(SpotterState.Points.Count, theme))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (d.FromList) SpotterState.Clear();
                else SpotterState.HideAll();
                if (d.Viewpoints && !SpotterState.DeleteViewpointFolder())
                    MessageBox.Show("The viewpoint folder could not be deleted automatically - delete \"" +
                        SpotterState.ViewpointFolder + "\" in Saved Viewpoints by hand.", "Spotter Takeoff Studio",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        void ImportPoints(object sender, EventArgs e)
        {
            using (OpenFileDialog d = new OpenFileDialog
            {
                Filter = "Point files (*.xlsx;*.csv;*.txt)|*.xlsx;*.csv;*.txt|All files (*.*)|*.*",
                Title = "Import numbered coordinates"
            })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string report;
                    List<ImportRow> rows = Importer.Read(d.FileName, out report);
                    if (rows.Count == 0)
                    {
                        MessageBox.Show(report, "Spotter Takeoff Studio - Import", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    string msg = report + "\n\nCoordinates are read as " + SpotterState.OutputUnitName +
                        (SpotterState.HasOffset ? " in your calibrated project system" : "") + ".\n\n";
                    bool replace = false;
                    if (SpotterState.Points.Count > 0)
                    {
                        DialogResult q = MessageBox.Show(msg + "The list already has " + SpotterState.Points.Count + " points.\n\n" +
                            "Yes = replace the list\nNo = add to the list\nCancel = stop", "Spotter Takeoff Studio - Import",
                            MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                        if (q == DialogResult.Cancel) return;
                        replace = q == DialogResult.Yes;
                    }
                    else if (MessageBox.Show(msg + "Import them?", "Spotter Takeoff Studio - Import", MessageBoxButtons.OKCancel,
                                 MessageBoxIcon.Question) != DialogResult.OK) return;

                    int n = SpotterState.Import(rows, replace);
                    Log.Info("imported " + n + " points from " + d.FileName);
                }
                catch (Exception ex) { Log.Error("import", ex); Error(ex); }
            }
        }

        /// <summary>Minimize / restore: keep only the header and the pick button.</summary>
        bool sizing;

        protected override void OnLayout(LayoutEventArgs e)
        {
            UpdateMinHeight();     // size the content first, then let the base work out the scroll bar
            base.OnLayout(e);
        }

        /// <summary>Rows were shown / hidden: resize the content and the scroll range.</summary>
        void Relayout()
        {
            UpdateMinHeight();
            PerformLayout();
        }

        /// <summary>
        /// The rows never overlap in a short pane: the panel scrolls instead. The docked layout fills the
        /// scroll area, which is at least the height every visible row needs (list / sets view: 160 px).
        /// </summary>
        void UpdateMinHeight()
        {
            if (sizing || root == null || listHost == null) return;
            sizing = true;
            try
            {
                int w = ClientSize.Width, need = 0;
                foreach (Control c in root.Controls)
                {
                    if (!c.Visible) continue;
                    TableLayoutPanelCellPosition pos = root.GetPositionFromControl(c);
                    RowStyle rs = pos.Row >= 0 && pos.Row < root.RowStyles.Count ? root.RowStyles[pos.Row] : null;
                    if (c == listHost) need += (setsTab || curTab == TabImport ? 260 : 160) + c.Margin.Vertical;
                    else if (rs != null && rs.SizeType == SizeType.Absolute) need += (int)rs.Height;
                    else need += c.GetPreferredSize(new Size(Math.Max(50, w - c.Margin.Horizontal), 0)).Height + c.Margin.Vertical;
                }
                // not docked: a docked control never scrolls. Fill the width, grow taller than the pane when needed.
                int h = Math.Max(ClientSize.Height, need + 6);
                // leave room for the vertical scroll bar (ClientSize only shrinks once it is shown)
                bool scroll = need + 6 > ClientSize.Height;
                int width = ClientSize.Width;
                if (scroll && !VerticalScroll.Visible) width -= SystemInformation.VerticalScrollBarWidth;
                else if (!scroll && VerticalScroll.Visible) width += SystemInformation.VerticalScrollBarWidth;
                Rectangle want = new Rectangle(AutoScrollPosition.X, AutoScrollPosition.Y, Math.Max(100, width), h);
                if (root.Bounds != want) root.Bounds = want;
            }
            catch (Exception ex) { Log.Error("layout", ex); }
            finally { sizing = false; }
        }

        /// <summary>1 Points · 2 Draw Zones · 3 All model selection sets: each row belongs to one or more tabs.</summary>
        void ShowTab(int tab)
        {
            if (compact) ToggleCompact();
            if (tab == TabImport) CheckImportDoc();
            // a command belongs to its tab: leaving the tab ends it (what was drawn is kept)
            if (SpotterState.Picking && tab != curTab && ((curTab == TabPoints && !SpotterState.ZoneCapture) || (curTab == TabZones && SpotterState.ZoneCapture)))
                SpotterState.EndCommand();
            curTab = tab;
            SuspendLayout();
            foreach (Control c in root.Controls)
            {
                if (c == header || c == tabStrip || c == listHost || c == cmdRow) continue;
                int m;
                bool on = tabMask.TryGetValue(c, out m) ? (m & tab) != 0 : tab == TabPoints;
                c.Visible = on && (c != settingsPanel || settingsWasOpen);
                shown[c] = on && (c != settingsPanel || settingsWasOpen);
            }
            root.RowStyles[pickRow].Height = tab == TabPoints ? S(52) : 0;
            FixRowHeights();
            grid.Visible = tab == TabPoints;
            zoneGrid.Visible = tab == TabZones;
            setsView.Visible = tab == TabSets;
            findView.Visible = tab == TabFind;
            markupView.Visible = tab == TabMarkup;
            tabMarkup.Tag = tab == TabMarkup ? "primary" : null;
            if (tab != TabMarkup && Markups.Capturing) { Markups.Cancel(); PickTool.Stop(); }
            importGrid.Visible = tab == TabImport;
            tabImport.Tag = tab == TabImport ? "primary" : null;
            tabPoints.Tag = tab == TabPoints ? "primary" : null;
            tabZones.Tag = tab == TabZones ? "primary" : null;
            tabSets.Tag = tab == TabSets ? "primary" : null;
            tabFind.Tag = tab == TabFind ? "primary" : null;
            if (theme != null) Style(tabStrip, theme);
            ResumeLayout(true);
            if (tab == TabZones) UpdateZoneLabel();
            if (tab == TabImport) RefreshImportGrid();
            UpdateCommandBar();
            Relayout();
        }

        void ToggleCompact()
        {
            if (!compact && curTab != TabPoints) ShowTab(TabPoints);   // minimizing goes back to the Points tab
            compact = !compact;
            SuspendLayout();
            foreach (Control c in root.Controls)
            {
                if (c == header || c == pickButton || c == cmdRow) continue;
                int m;
                bool inPoints = !tabMask.TryGetValue(c, out m) || (m & TabPoints) != 0 || c == tabStrip || c == listHost;
                c.Visible = c == settingsPanel ? !compact && settingsWasOpen : !compact && inPoints;
                shown[c] = c == settingsPanel ? !compact && settingsWasOpen : !compact && inPoints;
            }
            minButton.Text = compact ? "□" : "—";
            FixRowHeights();
            // keep the pick button its normal height instead of filling the empty pane
            pickButton.Dock = compact ? DockStyle.Top : DockStyle.Fill;
            tips.SetToolTip(minButton, compact ? "Restore the panel" : "Minimize the panel (click again to restore)");
            ResumeLayout(true);
            Relayout();
            RefreshStatus();

            // a floating pane window can really shrink; a docked one keeps the size Navisworks gives it
            try
            {
                Form f = FindForm();
                if (f != null && f.Owner != null && f.WindowState == FormWindowState.Normal)
                {
                    if (compact)
                    {
                        savedFormHeight = f.Height;
                        f.Height = f.Height - ClientSize.Height + header.Height + pickButton.Height + 24;
                    }
                    else if (savedFormHeight > 0) f.Height = savedFormHeight;
                }
            }
            catch (Exception ex) { Log.Error("minimize", ex); }
        }

        // ------------------------------------------------------------------ marker colours

        Button ColorButton(string text, string tip, EventHandler click)
        {
            Button b = new Button { Text = text, Tag = "swatch", AutoSize = true, FlatStyle = FlatStyle.Flat,
                                    Margin = new Padding(2, 2, 2, 2), Padding = new Padding(4, 0, 4, 0), Cursor = Cursors.Hand };
            b.Click += click;
            tips.SetToolTip(b, tip + " - click to change");
            return b;
        }

        static Color FromHex(string hex, Color fallback)
        {
            try { return ColorTranslator.FromHtml(hex); } catch { return fallback; }
        }

        static string ToHex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        /// <summary>Each colour button shows its colour, with readable black / white text on it.</summary>
        void UpdateColorButtons()
        {
            SpotterSettings s = SpotterState.Settings;
            PaintSwatch(btnPointColor, FromHex(s.PointColor, Color.Red));
            PaintSwatch(btnBoxColor, FromHex(s.BoxColor, Color.Red));
            PaintSwatch(btnTextColor, FromHex(s.TextColor, Color.White));
        }

        static void PaintSwatch(Button b, Color c)
        {
            b.BackColor = c;
            b.ForeColor = c.GetBrightness() > 0.55f ? Color.Black : Color.White;
            b.FlatAppearance.MouseOverBackColor = c;
        }

        void PickColor(string which)
        {
            SpotterSettings s = SpotterState.Settings;
            string cur = which == "PointColor" ? s.PointColor : which == "BoxColor" ? s.BoxColor : s.TextColor;
            using (ColorDialog d = new ColorDialog { Color = FromHex(cur, Color.Red), FullOpen = true, AnyColor = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string hex = ToHex(d.Color);
                if (which == "PointColor") s.PointColor = hex;
                else if (which == "BoxColor") s.BoxColor = hex;
                else s.TextColor = hex;
            }
            ApplyColors();
        }

        void ApplyColors()
        {
            SpotterState.Settings.Save();
            UpdateColorButtons();
            SpotterState.Redraw();
        }

        /// <summary>High-contrast sets: point, label box, text.</summary>
        ContextMenuStrip PresetMenu()
        {
            string[][] sets =
            {
                new[] { "Red / white text", "#DC1E1E", "#DC1E1E", "#FFFFFF" },
                new[] { "Yellow / black text", "#FFD400", "#FFD400", "#000000" },
                new[] { "Black / yellow text", "#FFD400", "#141414", "#FFD400" },
                new[] { "White / black text", "#000000", "#FFFFFF", "#000000" },
                new[] { "Black / white text", "#FFFFFF", "#141414", "#FFFFFF" },
                new[] { "Blue / white text", "#1565C0", "#1565C0", "#FFFFFF" },
                new[] { "Green / black text", "#00C853", "#00C853", "#000000" },
                new[] { "Magenta / white text", "#D500F9", "#D500F9", "#FFFFFF" },
            };
            ContextMenuStrip m = new ContextMenuStrip();
            foreach (string[] set in sets)
            {
                string[] v = set;
                Bitmap icon = new Bitmap(16, 16);
                using (Graphics gr = Graphics.FromImage(icon))
                using (SolidBrush box = new SolidBrush(FromHex(v[2], Color.Red)))
                using (SolidBrush txt = new SolidBrush(FromHex(v[3], Color.White)))
                {
                    gr.FillRectangle(box, 0, 0, 16, 16);
                    gr.FillRectangle(txt, 4, 6, 8, 4);
                }
                m.Items.Add(v[0], icon, delegate
                {
                    SpotterSettings s = SpotterState.Settings;
                    s.PointColor = v[1]; s.BoxColor = v[2]; s.TextColor = v[3];
                    ApplyColors();
                });
            }
            return m;
        }

        // ------------------------------------------------------------------ zone take-off

        void OnZoneChanged(object sender, EventArgs e)
        {
            if (InvokeRequired) { BeginInvoke(new Action(UpdateZoneLabel)); return; }
            UpdateZoneLabel();
        }

        void UpdateZoneLabel()
        {
            if (zoneLabel == null) return;
            int k = ZoneState.Vertices.Count;
            bool on = cbMakeZone != null && cbMakeZone.Checked;
            if (!ZoneState.Active && on)
            {
                zoneLabel.Text = (ZoneState.Last != null ? "Last zone: " + ZoneState.Last.Name + "  ·  " : "") +
                                 "Zone mode: draw a polygon / rectangle / circle / face / polyline, then Done (Enter) -> selection set + take-off";
                if (theme != null) zoneLabel.ForeColor = theme.Accent;
                return;
            }
            if (!ZoneState.Active && !on)
            {
                zoneLabel.Text = ZoneState.Last != null ? "Last zone: " + ZoneState.Last.Name + "  ·  tick 'Create selection set' for another" : "";
                if (theme != null) zoneLabel.ForeColor = theme.Muted;
                return;
            }
            if (ZoneState.Active)
            {
                string how;
                switch (ZoneState.Shape)
                {
                    case ZoneShape.Rectangle: how = k == 0 ? "click the 1st corner" : k == 1 ? "click the opposite corner" : "rectangle ready (another click moves the 2nd corner)"; break;
                    case ZoneShape.Circle: how = k == 0 ? "click the centre" : k == 1 ? "click a point on the circle" : "circle ready (another click changes the radius)"; break;
                    case ZoneShape.Line: how = k + " points - click the line points"; break;
                    default: how = k + " points - click the zone corners"; break;
                }
                zoneLabel.Text = ZoneState.Shape + ": " + how + (ZoneState.Ready ? "  →  press Done" : "");
            }
            else if (ZoneState.Last != null)
                zoneLabel.Text = "Last zone: " + ZoneState.Last.Name + " (" + ZoneState.Last.Shape + ")  ·  press 'Draw' for a new one";
            else
                zoneLabel.Text = "Choose a shape, then 'Draw (pick points)' or 'Type coordinates…'";
            if (theme != null) zoneLabel.ForeColor = ZoneState.Active ? theme.Accent : theme.Muted;
            RefreshZoneGrid();
        }

        /// <summary>The zone's points in the list, in the reported coordinates (like the point list).</summary>
        void RefreshZoneGrid()
        {
            if (zoneGrid == null) return;
            bool was = ZoneState.ShowLabels;
            ZoneState.ShowLabels = true;
            List<SpotPoint> pts = ZoneState.LabelPoints();
            ZoneState.ShowLabels = was;
            string f = "F" + SpotterState.Settings.Decimals;
            CultureInfo ci = CultureInfo.InvariantCulture;
            zoneGrid.Rows.Clear();
            foreach (SpotPoint p in pts)
            {
                V3 o = SpotterState.Out(p);
                zoneGrid.Rows.Add(p.Name, o.X.ToString(f, ci), o.Y.ToString(f, ci), o.Z.ToString(f, ci));
            }
        }

        /// <summary>Type or paste the points of the current draw mode (reported coordinates) instead of picking them.</summary>
        void TypeShape()
        {
            SpotterState.DrawMode mode = SpotterState.Mode == SpotterState.DrawMode.Face ? SpotterState.DrawMode.Polygon : SpotterState.Mode;
            ZoneShape zs = mode == SpotterState.DrawMode.Rectangle ? ZoneShape.Rectangle : mode == SpotterState.DrawMode.Circle ? ZoneShape.Circle
                         : mode == SpotterState.DrawMode.Polygon ? ZoneShape.Polygon : ZoneShape.Line;
            using (TypeZoneDialog d = new TypeZoneDialog(zs, new List<V3>(), SpotterState.OutputUnitName, theme))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string id = SpotterState.AddTyped(d.Points, mode);
                Log.Info("typed: " + mode + ", " + d.Points.Count + " points" + (id != null ? " -> " + id : ""));
            }
        }

        /// <summary>A shape was finished: with 'Create selection set' ticked it becomes a zone (after the current mouse / key event).</summary>
        void OnShapeFinished(string id)
        {
            if (cbMakeZone == null || !cbMakeZone.Checked || IsDisposed) return;
            BeginInvoke(new Action(delegate { ZoneFromShape(id); }));
        }

        void ZoneFromShape(string id)
        {
            List<V3> pts = SpotterState.Points.Where(p => p.Shape == id).Select(p => p.Position).ToList();
            ZoneShape shape;
            if (id.StartsWith("CI")) shape = ZoneShape.Circle;
            else if (id.StartsWith("PL")) shape = ZoneShape.Line;
            else shape = ZoneShape.Polygon;
            if (pts.Count < ZoneState.Needed(shape) || ZoneState.Outline(pts, shape).Count < (shape == ZoneShape.Line ? 2 : 3)) return;
            ZoneDone(shape, pts, id);
        }

        void UpdateZoneWidth()
        {
            if (nudZWidth != null) nudZWidth.Enabled = cbMakeZone != null && cbMakeZone.Checked && SpotterState.Mode == SpotterState.DrawMode.Polyline;
        }

        /// <summary>Current Navisworks selection (any selection set) -> DXF of its elements' geometry.</summary>
        void SelectionToDxf()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            ModelItemCollection sel = doc.CurrentSelection.SelectedItems;
            if (sel == null || sel.Count == 0)
            {
                MessageBox.Show("Select the elements first (e.g. click a selection set in the Sets window), then press 'Selection → DXF'.",
                    "Export DXF", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                List<ModelItem> items = ZoneSelector.Owners(sel);
                string model = string.IsNullOrEmpty(doc.FileName) ? "" : Path.GetFileName(doc.FileName);
                TakeoffResult r = Takeoff.Run("Selection", model, items);
                if (ZoneState.Last != null && MessageBox.Show("Add the boundary of zone '" + ZoneState.Last.Name + "' to the DXF?", "Export DXF",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    r.Outline = ZoneState.Last.Vertices;
                    r.OutlineOpen = !ZoneState.Last.Closed;
                    r.Zone = ZoneState.Last.Name;
                }
                TakeoffForm.ExportDxf(this, r, theme);
            }
            catch (Exception ex)
            {
                Log.Error("selection dxf", ex);
                MessageBox.Show("Export failed:\n" + ex.Message, "Export DXF", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>A finished shape (raw picks) -> zone dialog -> selection set + CSI take-off.</summary>
        void ZoneDone(ZoneShape shape, List<V3> picks, string shapeId)
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            List<V3> verts = ZoneState.Outline(picks, shape);
            double zMin = picks.Min(v => SpotterState.Out(v).Z), zMax = picks.Max(v => SpotterState.Out(v).Z);
            if (zMax - zMin < 1e-6) zMax = zMin + (SpotterState.OutputUnitName.ToLowerInvariant() == "millimeters" ? 3000 : 3);
            int n = 1;
            if (ZoneState.Last != null) { int k; if (int.TryParse(new string(ZoneState.Last.Name.Where(char.IsDigit).ToArray()), out k)) n = k + 1; }

            ZoneDef z;
            using (ZoneDialog d = new ZoneDialog(picks.Count, "Zone " + n + " (" + shapeId + ")", zMin, zMax, SpotterState.OutputUnitName, LevelBand.FromModel(doc), theme))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                double f = SpotterState.UnitFactor;
                z = new ZoneDef
                {
                    Name = d.ZoneName, Vertices = verts, Picks = picks, Shape = shape, Width = (double)nudZWidth.Value / f,
                    UseZ = d.UseZ, AnyPart = d.AnyPart, SkipHidden = d.SkipHidden, Split = d.Split, Levels = d.Levels, PerLevel = d.PerLevel,
                    ZMin = (d.ZMin - SpotterState.Settings.OffsetZ) / f, ZMax = (d.ZMax - SpotterState.Settings.OffsetZ) / f
                };
            }

            if (SpotterState.Picking) SpotterState.EndCommand();
            ZoneState.Active = false;
            ZoneState.Last = z;
            ZoneState.Vertices.Clear();
            ZoneState.OnChanged();

            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            try
            {
                List<ModelItem> items = ZoneSelector.Collect(doc, z, delegate(int scanned)
                {
                    zoneLabel.Text = "Scanning the model… " + scanned + " items";
                    System.Windows.Forms.Application.DoEvents();
                });
                if (items.Count == 0)
                {
                    UpdateZoneLabel();
                    MessageBox.Show("No elements found inside zone '" + z.Name + "'.\n\nCheck the corners (plan outline) and the floors / height range.",
                        "Zone take-off", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                string model = string.IsNullOrEmpty(doc.FileName) ? "" : Path.GetFileName(doc.FileName);
                TakeoffResult r;
                SetBusy(true);
                try { r = ZoneTakeoff(doc, z, items, model, true, true, delegate(string m) { zoneLabel.Text = m; System.Windows.Forms.Application.DoEvents(); }); }
                finally { SetBusy(false); }
                UpdateZoneLabel();
                new TakeoffForm(r, theme).Show(this);
            }
            catch (Exception ex)
            {
                Log.Error("zone take-off", ex);
                UpdateZoneLabel();
                MessageBox.Show("Zone take-off failed:\n" + ex.Message + "\n\nDetails: " + Log.FilePath, "Zone take-off",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                System.Windows.Forms.Cursor.Current = old;
            }
        }

        /// <summary>
        /// Selection set(s) + CSI take-off of one zone whose elements are already collected: split shares,
        /// one take-off per floor when asked. Used by drawn and imported zones. takeoff = false: sets only.
        /// </summary>
        TakeoffResult ZoneTakeoff(Document doc, ZoneDef z, List<ModelItem> items, string model, bool takeoff, bool sets, Action<string> status)
        {
            return ZoneTakeoff(doc, z, items, model, takeoff, sets, status, false);
        }

        /// <summary>exactNames: selection sets are named after the zone itself (imported: the layer name), no "Zone - " prefix.</summary>
        // floors between the zones, one run: what upper floors / earlier zones already counted (share 0..1), the set path of the current zone
        Dictionary<ModelItem, double> runTaken;
        /// <summary>The same run: every zone's own share of each element, before the cap (overlap check, QA sets).</summary>
        Dictionary<ModelItem, double> runRaw;
        string runSetPath;
        List<ModelItem> runKept;

        // ------------------------------------------------------------------ check sets and colours

        public const string ChecksFolder = "00 Checks";

        /// <summary>
        /// Why the zones look placed at the other end of their floors: e.g. the lowest floor's zones sit on the model level named one floor
        /// higher ("GROUND LEVEL zones at 667.7 = LEVEL 01 SOUTH"), or the highest floor's zones on the model's top level. Null when nothing to say.
        /// </summary>
        static string TopHint(List<ZoneDef> zones, List<LevelBand> levels, bool top)
        {
            if (levels == null || levels.Count == 0) return null;
            double m = SpotterState.MetersPer(SpotterState.UnitsName);
            if (m <= 0) m = 1;
            double tol = 0.3 / m;
            foreach (ZoneDef z in zones.OrderBy(q => q.Vertices[0].Z))
            {
                double zz = z.Vertices[0].Z;
                double own = FloorBand.NameRank(z.Floor ?? z.Name);
                if (double.IsNaN(own)) continue;
                LevelBand at = levels.Where(b => !FloorBand.NotAFloor(b.Name) && Math.Abs(b.Elevation - zz) <= tol)
                                     .OrderBy(b => Math.Abs(b.Elevation - zz)).FirstOrDefault();
                if (at == null) continue;
                double r = FloorBand.NameRank(at.Name);
                if (double.IsNaN(r) || r >= 1000) continue;
                if (!top && r > own) return "'" + (z.Floor ?? z.Name) + "' zones at " + FloorBand.Out(zz) + " = model level " + at.Name + ", the floor above";
                if (top && r < own) return "'" + (z.Floor ?? z.Name) + "' zones at " + FloorBand.Out(zz) + " = model level " + at.Name + ", its own level";
            }
            return null;
        }

        /// <summary>
        /// ZZ_Zones / 00 Checks: "Not counted" (in a zone's plan and the zones' heights, counted nowhere), "Partly counted" (part of it outside
        /// every zone / band), "Found by more than one zone" (overlapping zones / touching rule: counted once by the first zone). Empty = removed.
        /// </summary>
        void SaveCheckSets(Document doc, List<ZoneDef> zones)
        {
            impLabel.Text = "Check sets: elements in the zones' area not counted / partly counted / found twice…";
            System.Windows.Forms.Application.DoEvents();
            List<ModelItem> area = ZoneSelector.InZonesArea(doc, zones, null);
            List<ModelItem> none = new List<ModelItem>(), part = new List<ModelItem>(), twice = new List<ModelItem>();
            foreach (ModelItem it in area)
            {
                double t;
                runTaken.TryGetValue(it, out t);
                if (t < 0.005) none.Add(it);
                else if (t < 0.995) part.Add(it);
            }
            foreach (KeyValuePair<ModelItem, double> kv in runRaw) if (kv.Value > OverlapLimit) twice.Add(kv.Key);
            string root = ZoneSelector.SetFolder + ZoneSelector.PathSep + ChecksFolder + ZoneSelector.PathSep;
            Action<string, List<ModelItem>> put = delegate(string name, List<ModelItem> l)
            {
                if (l.Count > 0) ZoneSelector.SaveSetPath(doc, root + name, l);
                else ZoneSelector.RemoveSetPath(doc, root + name);
            };
            put("Not counted (in the zones' area)", none);
            put("Partly counted (part outside every zone or band)", part);
            put("Found by more than one zone (counted once)", twice);
            Log.Info("check sets: " + area.Count + " elements in the zones' area; not counted " + none.Count + ", partly " + part.Count + ", found by more than one zone " + twice.Count);
            lastChecks = "Checks: " + none.Count.ToString("#,0") + " not counted, " + part.Count.ToString("#,0") + " partly, " + twice.Count.ToString("#,0") + " found twice (Sets: " +
                         ZoneSelector.SetFolder + " / " + ChecksFolder + ")";
        }

        string lastChecks;

        static readonly int[][] Palette =
        {
            new[] { 31, 119, 180 }, new[] { 255, 127, 14 }, new[] { 44, 160, 44 }, new[] { 214, 39, 40 }, new[] { 148, 103, 189 }, new[] { 140, 86, 75 },
            new[] { 227, 119, 194 }, new[] { 23, 190, 207 }, new[] { 188, 189, 34 }, new[] { 127, 127, 127 }, new[] { 0, 90, 60 }, new[] { 120, 0, 60 },
        };

        /// <summary>
        /// Temporary colours from the sets of ZZ_Zones: one colour per floor folder (byFloor) or per zone set. The cut / All zones / check sets are
        /// left out. Temporary overrides are not saved in the model; Reset colours (or Navisworks' Reset All) takes them off. A legend window lists the colours.
        /// </summary>
        void ColourBy(bool byFloor)
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            GroupItem root = null;
            foreach (SavedItem si in doc.SelectionSets.RootItem.Children)
                if (si is GroupItem && si.DisplayName == ZoneSelector.SetFolder) { root = (GroupItem)si; break; }
            if (root == null) { MessageBox.Show("No folder " + ZoneSelector.SetFolder + " in the Sets: run the zones with 'Create selection set' first.", "Colour"); return; }
            // group -> sets
            Dictionary<string, List<SelectionSet>> groups = new Dictionary<string, List<SelectionSet>>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();
            Action<GroupItem, string> walk = null;
            walk = delegate(GroupItem g, string floor)
            {
                foreach (SavedItem si in g.Children)
                {
                    if (si is GroupItem)
                    {
                        if (si.DisplayName == ChecksFolder) continue;
                        walk((GroupItem)si, si.DisplayName);
                        continue;
                    }
                    SelectionSet s = si as SelectionSet;
                    if (s == null) continue;
                    string n = s.DisplayName ?? "";
                    if (n.EndsWith(" - cut (shared)", StringComparison.Ordinal) || n.StartsWith("All zones - ", StringComparison.Ordinal)) continue;
                    string key = byFloor ? (floor ?? n) : (floor != null ? floor + " / " : "") + n;
                    List<SelectionSet> l;
                    if (!groups.TryGetValue(key, out l)) { groups[key] = l = new List<SelectionSet>(); order.Add(key); }
                    l.Add(s);
                }
            };
            walk(root, null);
            if (groups.Count == 0) { MessageBox.Show("No zone sets in " + ZoneSelector.SetFolder + ".", "Colour"); return; }
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            List<KeyValuePair<string, Color>> legend = new List<KeyValuePair<string, Color>>();
            try
            {
                doc.Models.ResetAllTemporaryMaterials();
                for (int k = 0; k < order.Count; k++)
                {
                    int[] p = Palette[k % Palette.Length];
                    ModelItemCollection items = new ModelItemCollection();
                    foreach (SelectionSet s in groups[order[k]])
                    {
                        ModelItemCollection c = s.GetSelectedItems(doc);
                        if (c != null) items.AddRange(c);
                    }
                    if (items.Count == 0) continue;
                    doc.Models.OverrideTemporaryColor(items, new Autodesk.Navisworks.Api.Color(p[0] / 255.0, p[1] / 255.0, p[2] / 255.0));
                    legend.Add(new KeyValuePair<string, Color>(order[k], Color.FromArgb(p[0], p[1], p[2])));
                }
                Log.Info("colour by " + (byFloor ? "floor" : "zone") + ": " + legend.Count + " groups");
            }
            catch (Exception ex) { Log.Error("colour", ex); MessageBox.Show("Colour failed: " + ex.Message, "Colour"); return; }
            finally { System.Windows.Forms.Cursor.Current = old; }
            ShowLegend((byFloor ? "Floors" : "Zones") + " (" + legend.Count + ")", legend);
        }

        Form legendForm;

        void ShowLegend(string title, List<KeyValuePair<string, Color>> legend)
        {
            if (legendForm != null && !legendForm.IsDisposed) legendForm.Close();
            Form f = new Form
            {
                Text = "Spotter Takeoff Studio - colours: " + title, FormBorderStyle = FormBorderStyle.SizableToolWindow, StartPosition = FormStartPosition.Manual,
                Size = new Size(320, Math.Min(560, 80 + 24 * legend.Count)), BackColor = theme.Surface, ForeColor = theme.Text, ShowInTaskbar = false, TopMost = true
            };
            Point at = PointToScreen(new Point(Math.Max(0, Width - 330), 80));
            f.Location = at;
            FlowLayoutPanel l = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(8) };
            foreach (KeyValuePair<string, Color> kv in legend)
            {
                FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 1, 0, 1) };
                row.Controls.Add(new Panel { Size = new Size(18, 14), BackColor = kv.Value, Margin = new Padding(0, 3, 8, 0) });
                row.Controls.Add(new Label { Text = kv.Key, AutoSize = true, Margin = new Padding(0, 2, 0, 0) });
                l.Controls.Add(row);
            }
            Button reset = new Button { Text = "Reset colours", AutoSize = true, FlatStyle = FlatStyle.Flat, Dock = DockStyle.Bottom };
            reset.Click += delegate { ResetColours(); f.Close(); };
            f.Controls.Add(l);
            f.Controls.Add(reset);
            legendForm = f;
            f.Show(this);
        }

        void ResetColours()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            try { doc.Models.ResetAllTemporaryMaterials(); Log.Info("colours reset"); }
            catch (Exception ex) { Log.Error("reset colours", ex); }
        }

        // ------------------------------------------------------------------ busy: one long operation at a time

        Dictionary<Control, bool> busyWas;

        /// <summary>
        /// While a run reads the model (with DoEvents), every button / box / list of the panel is disabled except keep (Stop):
        /// another run started meanwhile would share the run caches. Labels stay readable. busy = false puts everything back.
        /// </summary>
        public void SetBusy(bool busy, params Control[] keep)
        {
            if (busy)
            {
                if (busyWas != null) return;
                busyWas = new Dictionary<Control, bool>();
                LockControls(this, new HashSet<Control>(keep.Where(k => k != null)));
            }
            else
            {
                if (busyWas == null) return;
                foreach (KeyValuePair<Control, bool> kv in busyWas)
                    try { if (!kv.Key.IsDisposed) kv.Key.Enabled = kv.Value; } catch { }
                busyWas = null;
            }
        }

        void LockControls(Control parent, HashSet<Control> keep)
        {
            foreach (Control c in parent.Controls)
            {
                if (keep.Contains(c)) continue;
                bool interactive = c is ButtonBase || c is TextBoxBase || c is ComboBox || c is ListControl || c is DataGridView || c is UpDownBase ||
                                   c is TreeView || c is TrackBar || c.GetType().Name == "Swatch";
                if (interactive) { busyWas[c] = c.Enabled; c.Enabled = false; }
                else if (c.Controls.Count > 0) LockControls(c, keep);
            }
        }

        /// <summary>Sum of an element's shares over the zones above which it counts as "found twice" (split shares on a shared edge add to ~1.00x).</summary>
        public const double OverlapLimit = 1.02;

        TakeoffResult ZoneTakeoff(Document doc, ZoneDef z, List<ModelItem> items, string model, bool takeoff, bool sets, Action<string> status, bool exactNames)
        {
            string set = null;
            bool smart = runTaken != null && runSetPath != null;
            if (sets && !smart)
            {
                status("Zone '" + z.Name + "': selection set of " + items.Count + " elements…");
                System.Windows.Forms.Application.DoEvents();
                set = ZoneSelector.SaveSelectionSet(doc, z.Name, items, exactNames);
            }
            Dictionary<ModelItem, double> shares = null;
            if ((takeoff || smart) && z.Split)
            {
                shares = ZoneSelector.Shares(items, z, delegate(int k)
                {
                    status("Zone '" + z.Name + "': splitting elements on the boundary… " + k + " / " + items.Count);
                    System.Windows.Forms.Application.DoEvents();
                });
                Log.Info("zone '" + z.Name + "' split: " + shares.Count(kv => kv.Value < 0.999) + " of " + items.Count + " elements cross the boundary");
            }
            if (smart)
            {
                // top floor first, down to the base: an element is counted once; what an upper floor / earlier zone took is not counted again,
                // only the rest of it (its part below) goes on; elements with nothing left (or only touching) are left out of the set too
                if (shares == null) shares = new Dictionary<ModelItem, double>();
                List<ModelItem> kept = new List<ModelItem>();
                int gone = 0, less = 0;
                foreach (ModelItem it in items)
                {
                    double s, t, raw;
                    if (!shares.TryGetValue(it, out s)) s = 1;
                    if (runRaw != null) { runRaw.TryGetValue(it, out raw); runRaw[it] = raw + s; }
                    runTaken.TryGetValue(it, out t);
                    double eff = Math.Min(s, 1 - t);
                    if (eff < 0.005) { gone++; continue; }
                    if (eff < s - 1e-9) less++;
                    shares[it] = eff;
                    runTaken[it] = t + eff;
                    kept.Add(it);
                }
                Log.Info("zone '" + z.Name + "' (floor " + z.Floor + "): " + kept.Count + " counted, " + gone + " left out (counted above / only touching), " + less + " partly counted above");
                items = kept;
                runKept = kept;
                if (items.Count == 0) return null;
                if (sets)
                {
                    status("Zone '" + z.Name + "': selection set of " + items.Count + " elements…");
                    System.Windows.Forms.Application.DoEvents();
                    set = ZoneSelector.SaveSetPath(doc, runSetPath, items);
                    // the elements shared with another zone / floor (cut): their own set, to review
                    List<ModelItem> cut = items.Where(it => shares[it] < 0.999).ToList();
                    if (cut.Count > 0 && SpotterState.Settings.SetsCut) ZoneSelector.SaveSetPath(doc, runSetPath + " - cut (shared)", cut);
                    else ZoneSelector.RemoveSetPath(doc, runSetPath + " - cut (shared)");
                }
            }
            TakeoffResult r = null;
            if (z.Levels != null && z.PerLevel)
            {
                // one take-off per floor (in level order) + one selection set per floor
                List<TakeoffResult> parts = new List<TakeoffResult>();
                foreach (LevelBand b in z.Levels)
                {
                    List<ModelItem> onLevel = items.Where(it => { string l; return z.LevelOf.TryGetValue(it, out l) && l == b.Name; }).ToList();
                    if (onLevel.Count == 0) continue;
                    string zl = z.Name + " / " + b.Name;
                    if (sets) ZoneSelector.SaveSelectionSet(doc, zl, onLevel, exactNames);
                    if (!takeoff) continue;
                    status("Zone '" + zl + "': reading " + onLevel.Count + " elements…");
                    System.Windows.Forms.Application.DoEvents();
                    TakeoffResult p = Takeoff.Run(zl, model, onLevel, shares);
                    foreach (ElementInfo e in p.Elements) { e.Group = zl; e.ZoneName = z.Name; e.FloorFixed = b.Name; }
                    parts.Add(p);
                }
                if (sets) ZoneSelector.SaveSelectionSet(doc, z.Name, items, exactNames);   // the whole zone stays selected
                if (takeoff) r = Takeoff.Merge(z.Name + " (" + parts.Count + " floors)", model, parts);
            }
            else if (takeoff)
            {
                status("Zone '" + z.Name + "': reading " + items.Count + " elements…");
                System.Windows.Forms.Application.DoEvents();
                r = Takeoff.Run(z.Name, model, items, shares);
                foreach (ElementInfo e in r.Elements)
                {
                    e.Group = z.Name;
                    e.ZoneName = z.Name;
                    e.SourceModel = ZoneSelector.ModelOf(e.Item);
                    if (z.Stacked)
                    {
                        // floors between the zones: the zone's floor, its band (for the level check) and its own Z
                        e.FloorFixed = z.Floor;
                        // the Zone column is the plan zone ("z-south"), the floor is its own column: "GF - z-south" -> "z-south"
                        if (!string.IsNullOrEmpty(z.Floor) && z.Name.StartsWith(z.Floor + " - ", StringComparison.OrdinalIgnoreCase) && z.Name.Length > z.Floor.Length + 3)
                            e.ZoneName = z.Name.Substring(z.Floor.Length + 3);
                        e.BandMin = z.ZMin; e.BandMax = z.ZMax;
                        double zb, zt;
                        if (double.IsNaN(e.ZBottom) && ZoneSelector.BoxOf(e.Item, out zb, out zt)) { e.ZBottom = zb; e.ZTop = zt; }
                        if (z.Vertices.Count > 0) e.ZoneZ = double.IsNaN(z.StackLevel) ? z.Vertices[0].Z : z.StackLevel;
                        continue;
                    }
                    // "Only these floors": the floor the zone filter put it on is the floor it is counted on
                    string l;
                    if (z.Levels != null && z.LevelOf.TryGetValue(e.Item, out l) && !string.IsNullOrEmpty(l)) e.FloorFixed = l;
                }
            }
            if (r != null)
            {
                r.SetName = set;
                r.Outline = z.Vertices;
                r.OutlineOpen = !z.Closed;
            }
            return r;
        }

        // ------------------------------------------------------------------ Import Zones tab (DXF)

        DxfZoneFile impFile;
        string impLevel;   // floor the zones were placed on (preselected for the take-off)

        void ImportZonesDxf()
        {
            using (OpenFileDialog d = new OpenFileDialog { Filter = "AutoCAD drawing (*.dwg;*.dxf)|*.dwg;*.dxf|DWG (*.dwg)|*.dwg|DXF (*.dxf)|*.dxf",
                                                           Title = "Zones drawn in shared coordinates (select several drawings: one per floor)", Multiselect = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (d.FileNames.Length > 1) { ImportManyDrawings(d.FileNames.OrderBy(x => Path.GetFileName(x), NaturalComparer.Instance).ToList()); return; }
                System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
                try
                {
                    DxfZoneFile f = ReadDrawing(d.FileName);
                    if (f == null) return;
                    if (f.Zones.Count == 0)
                    {
                        MessageBox.Show("No closed outlines found in\n" + d.FileName + "\n\nDraw each zone as a closed polyline (PLINE + Close), a circle, " +
                                        "or closed loops of lines; a text inside a zone becomes its name.", "Import zones", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    using (ImportLayersDialog ld = new ImportLayersDialog(f, SpotterState.OutputUnitName, theme))
                    {
                        if (ld.ShowDialog(this) != DialogResult.OK) return;
                        int before = f.Zones.Count;
                        f.Zones = ld.Kept();
                        Log.Info("import layers: " + ld.Layers.Count + " layers ticked, " + f.Zones.Count + " of " + before + " outlines kept" +
                                 (f.HiddenSkipped > 0 ? ", " + f.HiddenSkipped + " on off / frozen layers skipped" : ""));
                    }
                    ZoneImport.ApplyNames(f, SpotterState.Settings.ImportNaming);
                    if (impFile != null && ZoneState.Imported.Count > 0)
                    {
                        DialogResult a = MessageBox.Show(ZoneState.Imported.Count + " zones are already imported (" + FloorsText() + ").\n\n" +
                                                         "Yes = ADD these zones (another floor: one drawing per floor)\nNo = REPLACE the imported zones",
                                                         "Import zones", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                        if (a == DialogResult.Cancel) return;
                        if (a == DialogResult.Yes) { PlaceAppend(f); return; }
                    }
                    impFile = f;
                    PlaceImported();
                }
                catch (Exception ex)
                {
                    Log.Error("import zones", ex);
                    RefreshImportGrid();
                    MessageBox.Show("Could not read the drawing:\n" + ex.Message, "Import zones", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                finally { System.Windows.Forms.Cursor.Current = old; }
            }
        }

        /// <summary>DWG (converted in the background) or DXF -> zone outlines.</summary>
        DxfZoneFile ReadDrawing(string file)
        {
            string dxf = file;
            if (string.Equals(Path.GetExtension(file), ".dwg", StringComparison.OrdinalIgnoreCase))
            {
                System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
                dxf = DwgConvert.ToDxf(file, delegate(string m) { impLabel.Text = m; System.Windows.Forms.Application.DoEvents(); });
            }
            DxfZoneFile f = ZoneImport.Read(dxf);
            f.File = file;
            double[] box = null;
            try { Document d0 = NavisApp.ActiveDocument; if (d0 != null) box = LevelBand.ModelPlanBox(d0); } catch { }
            ZoneImport.CheckUnits(f, SpotterState.OutputUnitName, box);
            return f;
        }

        /// <summary>
        /// Several drawings at once (one per floor): read all, one layer choice for all, then one table to give each drawing
        /// its floor name and height (own Z / typed Z / model level), and add (or replace) the imported zones.
        /// </summary>
        void ImportManyDrawings(List<string> paths)
        {
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            List<DxfZoneFile> files = new List<DxfZoneFile>();
            List<string> failed = new List<string>(), empty = new List<string>();
            try
            {
                for (int i = 0; i < paths.Count; i++)
                {
                    impLabel.Text = "Reading drawing " + (i + 1) + " / " + paths.Count + ": " + Path.GetFileName(paths[i]) + "…";
                    System.Windows.Forms.Application.DoEvents();
                    try
                    {
                        DxfZoneFile f = ReadDrawing(paths[i]);
                        if (f.Zones.Count == 0) empty.Add(Path.GetFileName(paths[i]));
                        else files.Add(f);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("import " + paths[i], ex);
                        failed.Add(Path.GetFileName(paths[i]) + ": " + ex.Message);
                    }
                }
            }
            finally { System.Windows.Forms.Cursor.Current = old; }
            if (failed.Count > 0 || empty.Count > 0)
            {
                string msg = (failed.Count > 0 ? "Could not read:\n" + string.Join("\n", failed.Take(10)) + "\n\n" : "") +
                             (empty.Count > 0 ? "No closed outlines in:\n" + string.Join("\n", empty.Take(10)) + "\n\n" : "") +
                             (files.Count > 0 ? "Continue with the other " + files.Count + " drawings?" : "");
                if (files.Count == 0) { MessageBox.Show(msg, "Import zones", MessageBoxButtons.OK, MessageBoxIcon.Warning); RefreshImportGrid(); return; }
                if (MessageBox.Show(msg, "Import zones", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { RefreshImportGrid(); return; }
            }

            // one layer choice for all the drawings (they usually share their layers)
            DxfZoneFile all = new DxfZoneFile { File = files.Count + " drawings", InsUnits = files[0].InsUnits };
            List<string> notes = files.Where(f => f.UnitNote != null).Select(f => f.UnitNote).ToList();
            if (notes.Count > 0) all.UnitNote = notes.Count == 1 ? notes[0] : notes.Count + " drawings declare other units than they are drawn in; read in the units that fit (" + string.Join("; ", notes.Take(3)) + (notes.Count > 3 ? "…" : "") + ")";
            foreach (DxfZoneFile f in files)
            {
                all.Zones.AddRange(f.Zones);
                all.Texts += f.Texts; all.Skipped += f.Skipped; all.HiddenSkipped += f.HiddenSkipped;
                foreach (string h in f.HiddenLayers) all.HiddenLayers.Add(h);
            }
            using (ImportLayersDialog ld = new ImportLayersDialog(all, SpotterState.OutputUnitName, theme))
            {
                if (ld.ShowDialog(this) != DialogResult.OK) { RefreshImportGrid(); return; }
                HashSet<DxfZone> keep = new HashSet<DxfZone>(ld.Kept());
                foreach (DxfZoneFile f in files) f.Zones = f.Zones.Where(keep.Contains).ToList();
                Log.Info("import " + files.Count + " drawings: " + ld.Layers.Count + " layers ticked, " + keep.Count + " of " + all.Zones.Count + " outlines kept");
            }
            files = files.Where(f => f.Zones.Count > 0).ToList();
            if (files.Count == 0) { MessageBox.Show("No zones left on the ticked layers.", "Import zones"); RefreshImportGrid(); return; }
            foreach (DxfZoneFile f in files) ZoneImport.ApplyNames(f, SpotterState.Settings.ImportNaming);

            bool append = false;
            if (impFile != null && ZoneState.Imported.Count > 0)
            {
                DialogResult a = MessageBox.Show(ZoneState.Imported.Count + " zones are already imported (" + FloorsText() + ").\n\n" +
                                                 "Yes = ADD the " + files.Count + " drawings\nNo = REPLACE the imported zones",
                                                 "Import zones", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (a == DialogResult.Cancel) { RefreshImportGrid(); return; }
                append = a == DialogResult.Yes;
            }

            Document doc = NavisApp.ActiveDocument;
            List<LevelBand> levels = doc == null ? new List<LevelBand>() : LevelBand.FromModel(doc);
            using (MultiPlaceDialog md = new MultiPlaceDialog(files, SpotterState.OutputUnitName, levels, theme))
            {
                if (md.ShowDialog(this) != DialogResult.OK) { RefreshImportGrid(); return; }
                if (!append)
                {
                    impFile = new DxfZoneFile { File = string.Join(" + ", files.Select(f => Path.GetFileName(f.File))), InsUnits = files[0].InsUnits };
                    ZoneState.Imported.Clear();
                    PointEditor.Cancel();
                }
                else impFile.File = (impFile.File ?? "") + " + " + string.Join(" + ", files.Select(f => Path.GetFileName(f.File)));
                impLevel = null;
                HashSet<string> used = new HashSet<string>(impFile.Zones.Select(z => z.Name), StringComparer.OrdinalIgnoreCase);
                foreach (MultiPlaceDialog.Row row in md.Rows)
                {
                    DxfZoneFile f = row.File;
                    string floor = string.IsNullOrEmpty(row.Floor) ? null : row.Floor;
                    foreach (DxfZone dz in f.Zones)
                    {
                        double rawZ;
                        switch (row.Mode)
                        {
                            case ImportPlaceDialog.Place.Elevation: rawZ = SpotterState.In(new V3(0, 0, row.Z)).Z; break;
                            case ImportPlaceDialog.Place.Floor: rawZ = row.Level.Elevation; break;
                            default: rawZ = SpotterState.In(new V3(0, 0, dz.Z * md.ScaleOf(f))).Z; break;
                        }
                        dz.Floor = floor;
                        // the same names on two floors: "floor - name"
                        if (used.Contains(dz.Name) && floor != null) dz.Name = floor + " - " + dz.Name;
                        string bn = dz.Name;
                        for (int k = 2; used.Contains(dz.Name); k++) dz.Name = bn + " (" + k + ")";
                        used.Add(dz.Name);
                        ZoneDef z = ZoneImport.ToZone(dz, md.ScaleOf(f), rawZ);
                        z.Source = dz;
                        z.SourceScale = md.ScaleOf(f);
                        impFile.Zones.Add(dz);
                        ZoneState.Imported.Add(z);
                    }
                    impFile.Texts += f.Texts; impFile.Skipped += f.Skipped; impFile.HiddenSkipped += f.HiddenSkipped;
                    Log.Info("drawing " + Path.GetFileName(f.File) + ": " + f.Zones.Count + " zones, floor '" + floor + "', " + row.Mode +
                             (row.Level != null ? " " + row.Level.Name : row.Mode == ImportPlaceDialog.Place.Elevation ? " Z " + row.Z : ""));
                }
            }
            ZoneState.ShowImported = cbImpShow.Checked = true;
            impDoc = DocName();
            RefreshImportGrid();
            SaveImportCache();
            SpotterState.Redraw();
            MessageBox.Show(ZoneState.Imported.Count + " zones on the model: " + FloorsText() + ".\n\n" +
                            "Next: tick the zones and Run on ticked zones › \"Floors between the zones\": each floor counts from its Z up to the next floor's Z.",
                            "Import zones", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        /// <summary>Asks for the drawing units and the height, then puts the zones on the model.</summary>
        void PlaceImported()
        {
            if (impFile == null) { ImportZonesDxf(); return; }
            Document doc = NavisApp.ActiveDocument;
            List<LevelBand> levels = doc == null ? new List<LevelBand>() : LevelBand.FromModel(doc);
            // several floors imported: place again only the floor of the selected row
            List<string> floors = impFile.Zones.Select(z => z.Floor ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string only = null;
            if (floors.Count > 1 && ZoneState.Imported.Count == impFile.Zones.Count)
            {
                DataGridViewRow sel = importGrid.SelectedRows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Tag is int);
                if (sel == null) { MessageBox.Show("Several floors are imported (" + FloorsText() + ").\nSelect a row of the floor to place again.", "Place again"); return; }
                only = impFile.Zones[(int)sel.Tag].Floor ?? "";
            }
            DxfZoneFile src = only == null ? impFile : new DxfZoneFile
            {
                File = impFile.File, InsUnits = impFile.InsUnits,
                Zones = impFile.Zones.Where(z => string.Equals(z.Floor ?? "", only, StringComparison.OrdinalIgnoreCase)).ToList()
            };
            string preFloor = src.Zones.Select(z => z.Floor).FirstOrDefault(x => !string.IsNullOrEmpty(x));
            using (ImportPlaceDialog d = new ImportPlaceDialog(src, SpotterState.OutputUnitName, levels, theme, preFloor))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                double zmax = src.Zones.Max(z => z.Z);
                if (only == null)
                {
                    impLevel = d.Mode == ImportPlaceDialog.Place.Floor ? d.Level.Name : null;
                    ZoneState.Imported.Clear();
                }
                for (int i = 0; i < impFile.Zones.Count; i++)
                {
                    DxfZone dz = impFile.Zones[i];
                    if (only != null && !string.Equals(dz.Floor ?? "", only, StringComparison.OrdinalIgnoreCase)) continue;
                    dz.Floor = string.IsNullOrEmpty(d.FloorName) ? null : d.FloorName;
                    double rawZ;
                    switch (d.Mode)
                    {
                        case ImportPlaceDialog.Place.Highest: rawZ = SpotterState.In(new V3(0, 0, zmax * d.UnitScale)).Z; break;
                        case ImportPlaceDialog.Place.Elevation: rawZ = SpotterState.In(new V3(0, 0, d.Z)).Z; break;
                        case ImportPlaceDialog.Place.Floor: rawZ = d.Level.Elevation; break;
                        default: rawZ = SpotterState.In(new V3(0, 0, dz.Z * d.UnitScale)).Z; break;
                    }
                    ZoneDef z = ZoneImport.ToZone(dz, d.UnitScale, rawZ);
                    z.Source = dz;
                    z.SourceScale = d.UnitScale;
                    if (only == null) ZoneState.Imported.Add(z);
                    else
                    {
                        ZoneDef was = ZoneState.Imported[i];
                        z.Stacked = was.Stacked; z.StackBelow = was.StackBelow; z.StackAbove = was.StackAbove; z.LastSetName = was.LastSetName;
                        z.Ran = was.Ran; z.Dirty = was.Ran; z.AnyPart = was.AnyPart; z.Split = was.Split; z.SkipHidden = was.SkipHidden;
                        ZoneState.Imported[i] = z;
                    }
                }
                Log.Info("zones placed: " + ZoneState.Imported.Count + ", scale " + d.UnitScale + ", " + d.Mode + (impLevel != null ? " " + impLevel : ""));
            }
            ZoneState.ShowImported = cbImpShow.Checked = true;
            impDoc = DocName();
            RefreshImportGrid();
            SaveImportCache();
            SpotterState.Redraw();
        }

        /// <summary>"GF (12), Level 01 (9)": the floors of the imported zones.</summary>
        string FloorsText()
        {
            if (impFile == null) return "";
            var g = impFile.Zones.GroupBy(z => string.IsNullOrEmpty(z.Floor) ? "no floor" : z.Floor, StringComparer.OrdinalIgnoreCase).ToList();
            return string.Join(", ", g.Take(8).Select(x => x.Key + " (" + x.Count() + ")")) + (g.Count > 8 ? "…" : "");
        }

        /// <summary>One more drawing (another floor): placed on its own, then added to the imported zones.</summary>
        void PlaceAppend(DxfZoneFile f)
        {
            Document doc = NavisApp.ActiveDocument;
            List<LevelBand> levels = doc == null ? new List<LevelBand>() : LevelBand.FromModel(doc);
            using (ImportPlaceDialog d = new ImportPlaceDialog(f, SpotterState.OutputUnitName, levels, theme))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                double zmax = f.Zones.Max(z => z.Z);
                string floor = string.IsNullOrEmpty(d.FloorName) ? null : d.FloorName;
                HashSet<string> used = new HashSet<string>(impFile.Zones.Select(z => z.Name), StringComparer.OrdinalIgnoreCase);
                foreach (DxfZone dz in f.Zones)
                {
                    double rawZ;
                    switch (d.Mode)
                    {
                        case ImportPlaceDialog.Place.Highest: rawZ = SpotterState.In(new V3(0, 0, zmax * d.UnitScale)).Z; break;
                        case ImportPlaceDialog.Place.Elevation: rawZ = SpotterState.In(new V3(0, 0, d.Z)).Z; break;
                        case ImportPlaceDialog.Place.Floor: rawZ = d.Level.Elevation; break;
                        default: rawZ = SpotterState.In(new V3(0, 0, dz.Z * d.UnitScale)).Z; break;
                    }
                    dz.Floor = floor;
                    // the same names on two floors: "floor - name"
                    if (used.Contains(dz.Name) && floor != null) dz.Name = floor + " - " + dz.Name;
                    string bn = dz.Name;
                    for (int k = 2; used.Contains(dz.Name); k++) dz.Name = bn + " (" + k + ")";
                    used.Add(dz.Name);
                    ZoneDef z = ZoneImport.ToZone(dz, d.UnitScale, rawZ);
                    z.Source = dz;
                    z.SourceScale = d.UnitScale;
                    impFile.Zones.Add(dz);
                    ZoneState.Imported.Add(z);
                }
                impFile.File = (impFile.File ?? "") + " + " + Path.GetFileName(f.File);
                impFile.Texts += f.Texts; impFile.Skipped += f.Skipped; impFile.HiddenSkipped += f.HiddenSkipped;
                impLevel = null;
                Log.Info("zones added: " + f.Zones.Count + " from " + f.File + " as floor '" + floor + "', " + d.Mode + "; now " + ZoneState.Imported.Count + " zones (" + FloorsText() + ")");
            }
            ZoneState.ShowImported = cbImpShow.Checked = true;
            impDoc = DocName();
            RefreshImportGrid();
            SaveImportCache();
            SpotterState.Redraw();
        }

        /// <summary>
        /// Floors between the zones: the distinct Z of the stacked zones are the floor levels; each zone counts from its Z up to the
        /// next one (the lowest from below, the highest up to everything above, when asked). Its floor = its drawing's floor name.
        /// </summary>
        static double SpotterSettingsHeight() { return SpotterState.Settings.FloorHeight > 0 ? SpotterState.Settings.FloorHeight : 4.0; }

        /// <summary>
        /// Floors between the zones, zone by zone: a zone's band is set by the zones that OVERLAP it in plan (its own column), so plots /
        /// buildings with other floor heights do not cut each other. Within the column the zones of one floor (Floor tag) are one level
        /// (bottom mode: their lowest Z, top mode: their highest). Bottom mode: from the zone's level up to the next level of the column;
        /// top mode: from the column's level below up to the zone's own. The ends are closed at the next model level (else one storey),
        /// and stay open (foundations / roof) only when the column has several floors and it is the real base / top of the model.
        /// </summary>
        public static void ComputeStack(List<ZoneDef> zones)
        {
            zones = zones.Where(z => z.Vertices.Count > 0).ToList();
            if (zones.Count == 0) return;
            bool top = zones.Count(z => z.StackTop) * 2 > zones.Count;
            double m = SpotterState.MetersPer(SpotterState.UnitsName);
            double mm = m > 0 ? m : 1, tol = 0.01 / mm, gap = 2.0 / mm;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Func<ZoneDef, string> key = delegate(ZoneDef z)
            {
                string tag = z.Source != null ? z.Source.Floor : null;
                return !string.IsNullOrEmpty(tag) ? "F|" + tag.Trim().ToLowerInvariant() : "Z|" + Math.Round(z.Vertices[0].Z / tol).ToString(ci);
            };
            List<LevelBand> mlv = new List<LevelBand>();
            try { Document d0 = NavisApp.ActiveDocument; if (d0 != null) mlv = LevelBand.FromModel(d0).Where(x => !FloorBand.NotAFloor(x.Name)).ToList(); } catch { }
            List<double> steps = new List<double>();
            for (int i = 1; i < mlv.Count; i++) { double h = (mlv[i].Elevation - mlv[i - 1].Elevation) * mm; if (h >= 2.5 && h <= 8) steps.Add(h); }
            steps.Sort();
            double storey = (steps.Count > 0 ? steps[steps.Count / 2] : Math.Max(2.5, SpotterSettingsHeight())) / mm;
            Func<double, double> levelAbove = zz => { LevelBand b = mlv.FirstOrDefault(x => x.Elevation > zz + gap); return b != null ? b.Elevation : zz + storey; };
            Func<double, double> levelBelow = zz => { LevelBand b = mlv.LastOrDefault(x => x.Elevation < zz - gap); return b != null ? b.Elevation : zz - storey; };
            Func<double, bool> isBase = zz => !mlv.Any(x => x.Elevation < zz - gap);
            Func<double, bool> isTop = zz => !mlv.Any(x => x.Elevation > zz + gap);
            HashSet<double> all = new HashSet<double>();
            foreach (ZoneDef z in zones)
            {
                // the column: every zone overlapping this one in plan (itself included)
                List<ZoneDef> col = zones.Where(o => o == z || ZoneSelector.PlanOverlap(z, o)).ToList();
                // each other floor: the zone of it lying most over / under this one (a part that only grazes it does not set the level);
                // its own floor: the zones covering the same area (at least half) are one level
                Dictionary<string, double> lv = new Dictionary<string, double>();
                foreach (var g in col.GroupBy(key))
                {
                    if (g.Key == key(z))
                    {
                        List<double> sameArea = g.Where(q => q == z || ZoneSelector.OverlapFraction(z, q) >= 0.5).Select(q => q.Vertices[0].Z).ToList();
                        lv[g.Key] = top ? sameArea.Max() : sameArea.Min();
                    }
                    else lv[g.Key] = g.OrderByDescending(q => ZoneSelector.OverlapFraction(z, q)).First().Vertices[0].Z;
                }
                List<double> el = new List<double>();
                foreach (double v in lv.Values.OrderBy(v => v)) if (el.Count == 0 || v - el[el.Count - 1] > tol) el.Add(v);
                double own = lv[key(z)];
                int k = 0;
                for (int i = 0; i < el.Count; i++) if (Math.Abs(el[i] - own) <= tol) { k = i; break; }
                z.UseZ = false;
                z.Levels = null;
                z.PerLevel = false;
                z.StackTop = top;
                z.StackLevel = el[k];
                bool many = el.Count >= 2;
                if (!top)
                {
                    double ffl = el[k];
                    z.ZMin = k == 0 && z.StackBelow && many && isBase(ffl) ? -ZoneDef.Far : ffl;
                    if (k < el.Count - 1) z.ZMax = el[k + 1];
                    else { double cap = levelAbove(ffl); z.ZMax = z.StackAbove && many && isTop(cap) ? ZoneDef.Far : cap; }
                }
                else
                {
                    z.ZMax = k == el.Count - 1 && z.StackAbove && many && isTop(el[k]) ? ZoneDef.Far : el[k];
                    if (k > 0) z.ZMin = el[k - 1];
                    else { double ffl = levelBelow(el[0]); z.ZMin = z.StackBelow && many && isBase(ffl) ? -ZoneDef.Far : ffl; }
                }
                z.StackZ = new List<double>(el);
                foreach (double v in el) all.Add(v);
                string tag = z.Source != null ? z.Source.Floor : null;
                int same = zones.Count(o => key(o) == key(z));
                z.Floor = !string.IsNullOrEmpty(tag) ? tag : same == 1 ? z.Name : "Z " + SpotterState.Out(new V3(0, 0, el[k])).Z.ToString("0.###", ci);
                Log.Info("zone '" + z.Name + "' (" + z.Floor + "): column of " + col.Count + " zones, band " + FloorBand.Out(z.ZMin) + " … " + FloorBand.Out(z.ZMax));
            }
            Log.Info("floors between the zones: " + all.Count + " levels (" + string.Join(", ", all.OrderBy(v => v).Select(v => SpotterState.Out(new V3(0, 0, v)).Z.ToString("0.###", ci))) + ")");
        }

        /// <summary>Starts the Edit tool for the imported zones (drawn points / shapes stay editable too).</summary>
        void EditImportedOnModel()
        {
            if (PointEditor.On)
            {
                // second click: stop editing
                PickTool.Stop();
                impLabel.Text = "Editing stopped.";
                RefreshStatus();
                return;
            }
            if (ZoneState.Imported.Count == 0) { MessageBox.Show("Import a DWG / DXF first.", "Import zones"); return; }
            ZoneState.ShowImported = cbImpShow.Checked = true;
            if (rbMEdit.Checked) { if (!SpotterState.Picking || SpotterState.ZoneCapture) StartCommand(false); }
            else
            {
                rbMEdit.Checked = true;
                if (!SpotterState.Picking) StartCommand(false);
            }
            impLabel.Text = "Edit: click a corner to move it · click a line to move the zone · click inside = select · Ctrl+click a line = add a corner · Delete = delete · Esc = let go · Ctrl+Z = undo";
            RefreshStatus();
            SpotterState.Redraw();
        }

        void DeleteImportedRows()
        {
            if (impFile == null) return;
            List<ZoneDef> del = importGrid.SelectedCells.Cast<DataGridViewCell>().Select(c => importGrid.Rows[c.RowIndex].Tag).OfType<int>().Distinct()
                                          .Where(i => i < ZoneState.Imported.Count).Select(i => ZoneState.Imported[i]).ToList();
            if (del.Count == 0) { MessageBox.Show("Select the zones to delete in the list.", "Import zones"); return; }
            SpotterState.PushUndo();
            foreach (ZoneDef z in del) ZoneState.Imported.Remove(z);
            PointEditor.Cancel();
            Log.Info("imported zones deleted: " + del.Count);
            ZoneState.RaiseImportedEdited();
        }

        /// <summary>A zone clicked on the model (Edit mode): its row is selected and shown.</summary>
        void OnImportedPicked()
        {
            if (InvokeRequired) { BeginInvoke(new Action(OnImportedPicked)); return; }
            int i = ZoneState.Imported.IndexOf(ZoneState.Picked);
            if (i < 0) return;
            foreach (DataGridViewRow r in importGrid.Rows)
            {
                bool me = r.Tag is int && (int)r.Tag == i;
                r.Selected = me;
                if (me && r.Visible) importGrid.FirstDisplayedScrollingRowIndex = r.Index;
            }
        }

        /// <summary>An imported zone was edited on the model / deleted / undone: the drawing outlines and the list follow.</summary>
        void OnImportedEdited()
        {
            if (InvokeRequired) { BeginInvoke(new Action(OnImportedEdited)); return; }
            if (impFile == null) { SpotterState.Redraw(); return; }
            foreach (ZoneDef z in ZoneState.Imported)
            {
                DxfZone dz = z.Source;
                if (dz == null || z.Vertices.Count < 3) continue;
                double oldZ = dz.Z, sc = z.SourceScale <= 0 ? 1 : z.SourceScale;
                dz.Points = z.Vertices.Select(v => { V3 o = SpotterState.Out(v); return new V3(o.X / sc, o.Y / sc, oldZ); }).ToList();
            }
            impFile.Zones = ZoneState.Imported.Where(z => z.Source != null).Select(z => z.Source).ToList();
            Occlusion.Reset();
            RefreshImportGrid();
            SaveImportCache();
            SpotterState.Redraw();
        }

        /// <summary>Re-names the imported zones (Layer / Layer + text / Text inside) and remembers the choice.</summary>
        void RenameImported(string mode)
        {
            if (string.IsNullOrEmpty(mode)) return;
            SpotterState.Settings.ImportNaming = mode;
            SpotterState.Settings.Save();
            if (impFile == null) return;
            ZoneImport.ApplyNames(impFile, mode);
            for (int i = 0; i < impFile.Zones.Count && i < ZoneState.Imported.Count; i++)
                if (ZoneState.Imported[i].Name != impFile.Zones[i].Name) { ZoneState.Imported[i].Name = impFile.Zones[i].Name; ZoneState.Imported[i].Dirty = true; }
            Occlusion.Reset();
            RefreshImportGrid();
            SaveImportCache();
            SpotterState.Redraw();
        }

        // ------------------------------------------------------------------ saved imports (per model)

        static string DocName()
        {
            try { Document d = NavisApp.ActiveDocument; return d == null ? null : d.FileName; } catch { return null; }
        }

        /// <summary>Saves the imported zones of this model (after every change; quick, small file).</summary>
        void SaveImportCache()
        {
            if (impFile == null) return;
            try
            {
                string model = impDoc ?? DocName();
                string f = ImportCache.FileFor(model);
                if (f == null) return;
                ImportCache.Save(f, model, impFile, ZoneState.Imported, impLevel);
            }
            catch (Exception ex) { Log.Error("save imported zones", ex); }
        }

        /// <summary>The model changed (opened / switched): its saved imported zones come back.</summary>
        void CheckImportDoc()
        {
            string doc = DocName();
            if (string.IsNullOrEmpty(doc) || string.Equals(doc, impDoc, StringComparison.OrdinalIgnoreCase)) return;
            bool other = impDoc != null || impFile != null;
            impDoc = doc;
            string f = ImportCache.FileFor(doc);
            if (f == null || !File.Exists(f))
            {
                // the same model opened from another folder / a copy: newest saved zones with the same file name
                try
                {
                    string stem = Path.GetFileNameWithoutExtension(doc) + "_";
                    if (Directory.Exists(ImportCache.Folder))
                        f = Directory.GetFiles(ImportCache.Folder, "*.zones.json").Where(x => Path.GetFileName(x).StartsWith(stem, StringComparison.OrdinalIgnoreCase))
                                     .OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
                }
                catch { f = null; }
            }
            Log.Info("model: " + doc + (f != null && File.Exists(f) ? " -> saved zones " + Path.GetFileName(f) : " (no saved zones)"));
            if (f != null && File.Exists(f)) { LoadImportCache(f, true); return; }
            if (other)
            {
                // zones of another model: not this one's
                impFile = null; impLevel = null; ZoneState.Imported.Clear(); PointEditor.Cancel();
                RefreshImportGrid(); SpotterState.Redraw();
            }
        }

        void LoadImportCache(string file, bool auto)
        {
            try
            {
                ImportCache.CacheFile c = ImportCache.Read(file);
                Document doc = NavisApp.ActiveDocument;
                List<ZoneDef> zs = new List<ZoneDef>();
                DxfZoneFile f = ImportCache.Restore(c, doc == null ? new List<LevelBand>() : LevelBand.FromModel(doc), zs);
                PointEditor.Cancel();
                impFile = f;
                impLevel = c.Level;
                ZoneState.Imported.Clear();
                ZoneState.Imported.AddRange(zs);
                ZoneState.SelectedImported.Clear();
                ZoneState.ShowImported = cbImpShow.Checked = true;
                if (!auto) impDoc = DocName();
                Occlusion.Reset();
                RefreshImportGrid();
                int done = zs.Count(z => z.Ran && !z.Dirty);
                impLabel.Text = (auto ? "Restored " : "Opened ") + zs.Count + " zones from " + Path.GetFileName(c.Drawing ?? "") + " (saved " + c.Saved.ToString("yyyy-MM-dd HH:mm") + ")" +
                                (done > 0 ? "  ·  " + done + " already have their selection set" : "");
                Log.Info("imported zones " + (auto ? "restored" : "opened") + ": " + file + ", " + zs.Count + " zones, " + done + " done");
                if (!auto) SaveImportCache();
                SpotterState.Redraw();
            }
            catch (Exception ex)
            {
                Log.Error("load imported zones", ex);
                if (!auto) MessageBox.Show("Could not open the saved zones:\n" + ex.Message, "Import zones", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void OpenSavedImport()
        {
            Directory.CreateDirectory(ImportCache.Folder);
            using (OpenFileDialog d = new OpenFileDialog { Filter = "Saved imported zones (*.zones.json)|*.zones.json", InitialDirectory = ImportCache.Folder, Title = "Saved imported zones (one per model)" })
            {
                string mine = ImportCache.FileFor(DocName());
                if (mine != null && File.Exists(mine)) d.FileName = Path.GetFileName(mine);
                if (d.ShowDialog(this) != DialogResult.OK) return;
                LoadImportCache(d.FileName, false);
            }
        }

        bool importRefreshing;

        static string SetStatus(ZoneDef z)
        {
            if (z == null || !z.Ran) return "";
            return z.Dirty ? "edited" : "✓";
        }

        /// <summary>New height (reported units) of an imported zone: every corner (and the height band of its last run) moves with it.</summary>
        static void SetZoneZ(ZoneDef z, double reportedZ)
        {
            if (z.Vertices.Count == 0) return;
            double raw = SpotterState.In(new V3(0, 0, reportedZ)).Z, dz = raw - z.Vertices[0].Z;
            if (Math.Abs(dz) < 1e-12) return;
            z.Vertices = z.Vertices.Select(v => new V3(v.X, v.Y, raw)).ToList();
            z.Picks = z.Picks.Select(v => new V3(v.X, v.Y, raw)).ToList();
            if (z.UseZ) { z.ZMin += dz; z.ZMax += dz; }
            z.Dirty = true;
        }

        void ImportStatus(int shown)
        {
            if (impFile == null) return;
            impLabel.Text = Path.GetFileName(impFile.File) + ": " + impFile.Zones.Count + " zones (" + impFile.Zones.Count(z => z.Ticked) + " ticked" +
                            (shown < impFile.Zones.Count ? ", " + shown + " shown" : "") + ")" +
                            (impLevel != null ? "  ·  on floor " + impLevel : "") + "  ·  areas in " + SpotterState.OutputUnitName + "²";
        }

        /// <summary>Ticks the listed zones (selectedOnly: the selected rows) for which want(index) is true.</summary>
        void TickImported(Func<int, bool> want, bool selectedOnly)
        {
            if (impFile == null) return;
            importGrid.EndEdit();
            importRefreshing = true;
            foreach (DataGridViewRow row in importGrid.Rows)
            {
                if (!(row.Tag is int) || (selectedOnly && !row.Selected)) continue;
                int i = (int)row.Tag;
                bool v = want(i);
                impFile.Zones[i].Ticked = v;
                row.Cells[0].Value = v;
            }
            importRefreshing = false;
            ImportStatus(importGrid.Rows.Count);
            SaveImportCache();
            SpotterState.Redraw();
        }

        void RefreshImportGrid()
        {
            importGrid.Rows.Clear();
            if (impFile == null) { impLabel.Text = "Draw the zones in AutoCAD with shared coordinates (closed polylines / circles, a text inside = the zone name), save, then Import DWG / DXF…"; return; }
            CultureInfo ci = CultureInfo.InvariantCulture;
            string f = "F" + Math.Min(3, SpotterState.Settings.Decimals);
            string q = txtImpFind == null ? "" : txtImpFind.Text.Trim();
            List<DataGridViewRow> rows = new List<DataGridViewRow>();
            for (int i = 0; i < impFile.Zones.Count; i++)
            {
                DxfZone dz = impFile.Zones[i];
                if (!Wild.Match(q, dz.Name, dz.Layer, dz.Circle ? "circle" : "polyline", dz.Floor ?? "")) continue;
                ZoneDef z = i < ZoneState.Imported.Count ? ZoneState.Imported[i] : null;
                double areaOut = 0, zOut = 0;
                if (z != null)
                {
                    List<V3> o = z.Vertices.Select(v => SpotterState.Out(v)).ToList();
                    areaOut = Math.Abs(DxfZone.SignedArea(o));
                    zOut = o.Count > 0 ? o[0].Z : 0;
                }
                DataGridViewRow row = new DataGridViewRow();
                row.CreateCells(importGrid, dz.Ticked, dz.Name, dz.Layer, dz.Circle ? "circle" : dz.Points.Count.ToString(ci), areaOut.ToString("N2", ci), zOut.ToString(f, ci), SetStatus(z), dz.Floor ?? "");
                if (z != null && z.Ran && z.Dirty) row.Cells[6].Style.ForeColor = theme != null ? theme.Warn : Color.FromArgb(200, 90, 0);
                row.Tag = i;
                rows.Add(row);
            }
            importRefreshing = true;
            importGrid.Rows.AddRange(rows.ToArray());
            importRefreshing = false;
            ImportStatus(rows.Count);
        }

        void OnImportCellChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (impFile == null || e.RowIndex < 0 || importRefreshing) return;
            DataGridViewRow row = importGrid.Rows[e.RowIndex];
            if (!(row.Tag is int)) return;
            int i = (int)row.Tag;
            DxfZone dz = impFile.Zones[i];
            if (e.ColumnIndex == 0) { dz.Ticked = Convert.ToBoolean(row.Cells[0].Value); SpotterState.Redraw(); }
            else if (e.ColumnIndex == 1)
            {
                string n = Convert.ToString(row.Cells[1].Value).Trim();
                if (n.Length > 0) { dz.Name = n; if (i < ZoneState.Imported.Count) { ZoneState.Imported[i].Name = n; ZoneState.Imported[i].Dirty = true; } SpotterState.Redraw(); }
            }
            else if (e.ColumnIndex == 7)
            {
                // floor of the zone (and of every other selected row)
                string fl = Convert.ToString(row.Cells[7].Value).Trim();
                List<DataGridViewRow> targets = new List<DataGridViewRow> { row };
                if (row.Selected) targets.AddRange(importGrid.SelectedRows.Cast<DataGridViewRow>().Where(r => r != row));
                foreach (DataGridViewRow r in targets)
                    if (r.Tag is int)
                    {
                        int k = (int)r.Tag;
                        impFile.Zones[k].Floor = fl.Length == 0 ? null : fl;
                        if (k < ZoneState.Imported.Count && ZoneState.Imported[k].Ran) ZoneState.Imported[k].Dirty = true;
                    }
                BeginInvoke(new Action(RefreshImportGrid));
            }
            else if (e.ColumnIndex == 5)
            {
                double zv;
                string txt = Convert.ToString(row.Cells[5].Value).Trim().Replace(',', '.');
                if (!double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out zv)) { BeginInvoke(new Action(RefreshImportGrid)); return; }
                // the edited row + every other selected row
                List<DataGridViewRow> targets = new List<DataGridViewRow> { row };
                if (row.Selected) targets.AddRange(importGrid.SelectedRows.Cast<DataGridViewRow>().Where(r => r != row));
                SpotterState.PushUndo();
                foreach (DataGridViewRow r in targets)
                    if (r.Tag is int && (int)r.Tag < ZoneState.Imported.Count) SetZoneZ(ZoneState.Imported[(int)r.Tag], zv);
                Log.Info("imported zones: Z set to " + zv + " on " + targets.Count + " zone(s)");
                Occlusion.Reset();
                SpotterState.Redraw();
                BeginInvoke(new Action(RefreshImportGrid));
            }
            ImportStatus(importGrid.Rows.Count);
            SaveImportCache();
        }

        /// <summary>Every ticked imported zone: selection set (+ CSI take-off), one result with a Zone value per zone.</summary>
        /// <param name="update">re-quantify: zones already run keep their settings (no dialog), their sets are replaced</param>
        void RunImported(bool update)
        {
            if (impRunning)
            {
                impStop = true;
                impLabel.Text = "Stopping… (the finished zones are kept; Run again = Resume)";
                return;
            }
            bool takeoff = cbImpTakeoff.Checked, sets = cbImpSets.Checked, perLayer = sets && cbImpPerLayer.Checked;
            if (!takeoff && !sets) { MessageBox.Show("Tick 'Create selection set' and / or 'CSI take-off'.", "Import zones"); return; }
            Document doc = NavisApp.ActiveDocument;
            if (doc == null) return;
            if (impFile == null || ZoneState.Imported.Count == 0) { MessageBox.Show("Import a DXF first.", "Import zones"); return; }
            List<int> idx = Enumerable.Range(0, impFile.Zones.Count).Where(i => impFile.Zones[i].Ticked && i < ZoneState.Imported.Count).ToList();
            if (idx.Count == 0) { MessageBox.Show("Tick at least one zone in the list.", "Import zones"); return; }

            if (update && !idx.Any(i => ZoneState.Imported[i].Ran))
            {
                if (MessageBox.Show("None of the ticked zones has a selection set / take-off yet. Run them now?", "Update sets", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
                update = false;
            }
            // zones whose selection set is already up to date (earlier run, maybe stopped / Navisworks closed):
            // their elements come from the set, no new scan of the model
            List<int> fresh = idx.Where(i => { ZoneDef q = ZoneState.Imported[i]; return q.Ran && !q.Dirty && q.LastSetName != null && !q.PerLevel; }).ToList();
            bool resume = false;
            if (fresh.Count > 0 && !perLayer)
            {
                if (update) resume = true;
                else
                {
                    DialogResult a = MessageBox.Show(fresh.Count + " of the " + idx.Count + " ticked zones already have an up-to-date selection set (an earlier run).\n\n" +
                                                     "Yes = Resume: keep them and take their elements from their sets (fast), run only the others\n" +
                                                     "No = Redo all the ticked zones from the start", "Run on ticked zones", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (a == DialogResult.Cancel) return;
                    resume = a == DialogResult.Yes;
                }
            }
            if (!resume) fresh.Clear();
            List<int> needDialog = idx.Where(i => !fresh.Contains(i) && (!update || !ZoneState.Imported[i].Ran)).ToList();
            ZoneDialog d = null;
            if (needDialog.Count > 0)
            {
                double zr = SpotterState.Out(ZoneState.Imported[needDialog[0]].Vertices[0]).Z;
                d = new ZoneDialog(needDialog.Count, "Imported", zr, zr + (SpotterState.OutputUnitName.ToLowerInvariant() == "millimeters" ? 3000 : 3),
                                   SpotterState.OutputUnitName, LevelBand.FromModel(doc), theme, true, impLevel,
                                   impFile.Zones.Select(z => z.Floor ?? "").Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2);
                using (d)
                {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                }
            }
            double f = SpotterState.UnitFactor;
            if (d != null)
                foreach (int i in needDialog)
                {
                    ZoneDef q = ZoneState.Imported[i];
                    q.Stacked = d.Stacked; q.StackBelow = d.StackBelow; q.StackAbove = d.StackAbove; q.StackTop = d.StackTop;
                }
            // floors between the zones: bands from the ticked stacked zones (again on every run: a zone's Z may have changed)
            List<ZoneDef> stackedZ = idx.Select(i => ZoneState.Imported[i]).Where(q => q.Stacked).ToList();
            ComputeStack(stackedZ);
            Dictionary<string, string> floorFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (stackedZ.Count > 0)
            {
                // top floor first, down to the base; the set folders are numbered the same way (01 = top floor)
                List<string> fl = stackedZ.GroupBy(q => q.Floor ?? "", StringComparer.OrdinalIgnoreCase)
                                          .OrderByDescending(g => g.Max(q => double.IsNaN(q.StackLevel) ? q.Vertices[0].Z : q.StackLevel)).Select(g => g.Key).ToList();
                for (int k = 0; k < fl.Count; k++) floorFolders[fl[k]] = (k + 1).ToString("00") + " " + (fl[k].Length > 0 ? fl[k] : "floor");
                idx = idx.OrderBy(i => ZoneState.Imported[i].Stacked ? 0 : 1)
                         .ThenBy(i => { ZoneDef q = ZoneState.Imported[i]; string ff; return q.Stacked && floorFolders.TryGetValue(q.Floor ?? "", out ff) ? ff : ""; }, StringComparer.Ordinal)
                         .ThenBy(i => ZoneState.Imported[i].Name, NaturalComparer.Instance).ToList();
            }
            if (stackedZ.Count > 0)
            {
                // the bands before anything is scanned: conflicts between the zones' Z, the floors and the names
                List<LevelBand> mlv = LevelBand.FromModel(doc);
                for (int round = 0; round < 4; round++)
                {
                    bool top = stackedZ.Count(q => q.StackTop) * 2 > stackedZ.Count;
                    List<FloorBand> bands = FloorBand.Of(stackedZ, mlv);
                    foreach (FloorBand b in bands)
                        Log.Info("floor band '" + b.Floor + "': " + FloorBand.Out(b.From) + " … " + FloorBand.Out(b.To) + (b.Check.Length > 0 ? "  CHECK: " + b.Check : ""));
                    // the other reading of the zones' Z (TOP <-> BOTTOM): offered when it gives fewer floors to check
                    int altBad = -1;
                    string why = null;
                    if (bands.Any(b => b.Check.Length > 0))
                    {
                        Dictionary<ZoneDef, bool> was = stackedZ.ToDictionary(q => q, q => q.StackTop);
                        foreach (ZoneDef q in stackedZ) q.StackTop = !top;
                        ComputeStack(stackedZ);
                        List<FloorBand> alt = FloorBand.Of(stackedZ, mlv);
                        altBad = alt.Count(b => b.Check.Length > 0);
                        foreach (ZoneDef q in stackedZ) q.StackTop = was[q];
                        ComputeStack(stackedZ);
                        why = TopHint(stackedZ, mlv, top);
                        Log.Info("bands check: " + bands.Count(b => b.Check.Length > 0) + " floors to check as " + (top ? "TOP" : "BOTTOM") + ", " + altBad + " as " + (top ? "BOTTOM" : "TOP"));
                    }
                    DialogResult res;
                    Dictionary<ZoneDef, LevelBand> snap = FloorBand.SnapTargets(stackedZ, mlv);
                    using (FloorBandsDialog bd = new FloorBandsDialog(bands, top, theme, altBad, why, snap)) res = bd.ShowDialog(this);
                    if (res == DialogResult.Yes)
                    {
                        // every zone on its own floor's model level, read as the BOTTOM of the floor
                        SpotterState.PushUndo();
                        foreach (KeyValuePair<ZoneDef, LevelBand> kv in snap)
                        {
                            Log.Info("bands check: snap '" + kv.Key.Name + "' " + FloorBand.Out(kv.Key.Vertices[0].Z) + " -> " + kv.Value.Name + " " + FloorBand.Out(kv.Value.Elevation));
                            SetZoneZ(kv.Key, SpotterState.Out(new V3(0, 0, kv.Value.Elevation)).Z);
                        }
                        foreach (ZoneDef q in stackedZ) q.StackTop = false;
                        SpotterState.Settings.StackTop = false;
                        SpotterState.Settings.Save();
                        ComputeStack(stackedZ);
                        Occlusion.Reset();
                        RefreshImportGrid();
                        SaveImportCache();
                        SpotterState.Redraw();
                        continue;
                    }
                    if (res == DialogResult.Retry)
                    {
                        foreach (ZoneDef q in stackedZ) q.StackTop = !top;
                        SpotterState.Settings.StackTop = !top;
                        SpotterState.Settings.Save();
                        ComputeStack(stackedZ);
                        Log.Info("bands check: switched to Zone Z = " + (!top ? "TOP" : "BOTTOM"));
                        continue;
                    }
                    if (res != DialogResult.OK) return;
                    break;
                }
            }
            // a federated model (appended files): which files to read - the architecture alone is a fraction of a full model
            {
                List<string> appendedFiles = ZoneSelector.AppendedFiles(doc);
                if (appendedFiles.Count > 1)
                    using (FilesDialog fd = new FilesDialog(appendedFiles, theme))
                        if (fd.ShowDialog(this) != DialogResult.OK) return;
            }
            // hidden elements: a hidden AR / ID file silently empties the architectural quantities - ask before the run
            ZoneSelector.IncludeHiddenOnce = false;
            ZoneSelector.HiddenOutLast = 0;
            if (idx.Any(i => ZoneState.Imported[i].SkipHidden))
            {
                int vis, allN;
                ZoneSelector.QuickCounts(doc, out vis, out allN);
                int hid = allN - vis;
                // whole appended files hidden (their file node): the quick count cannot see inside them, so they force the question too
                List<string> hiddenFiles = new List<string>();
                try
                {
                    foreach (Model mm in doc.Models)
                        if (mm.RootItem != null)
                            hiddenFiles.AddRange(mm.RootItem.Children.Where(x => ZoneSelector.IsFileNode(x) && !SpotterState.Settings.IsExcluded(x.DisplayName) && x.IsHidden).Select(x => x.DisplayName));
                }
                catch { }
                if ((hid > 0 && (hid >= 100 || hid * 20 >= allN)) || hiddenFiles.Count > 0)
                {
                    DialogResult hr = MessageBox.Show(
                        (hid > 0 ? hid.ToString("#,0") + " of " + allN.ToString("#,0") + " model elements are HIDDEN in Navisworks" : "Part of the model is HIDDEN in Navisworks") +
                        (hiddenFiles.Count > 0 ? ", including " + hiddenFiles.Count + " whole file(s): " + string.Join(", ", hiddenFiles.Take(5)) + (hiddenFiles.Count > 5 ? "…" : "") : "") +
                        ".\nThe zones use 'Skip hidden': the hidden elements would be LEFT OUT of this take-off.\n\n" +
                        "Yes  =  count the hidden elements too (this run)\n" +
                        "No  =  leave them out\n" +
                        "Cancel  =  stop (unhide them first: Selection Tree > right-click > Unhide All)",
                        "Hidden elements", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
                    if (hr == DialogResult.Cancel) return;
                    ZoneSelector.IncludeHiddenOnce = hr == DialogResult.Yes;
                    ZoneSelector.HiddenOutLast = hr == DialogResult.Yes ? 0 : Math.Max(hid, 1);
                    Log.Info("hidden elements: " + hid + " of " + allN + ", " + hiddenFiles.Count + " whole file(s) hidden" + (hr == DialogResult.Yes ? "; included for this run" : "; left out (Skip hidden)"));
                }
            }
            string model = string.IsNullOrEmpty(doc.FileName) ? "" : Path.GetFileName(doc.FileName);
            List<TakeoffResult> parts = new List<TakeoffResult>();
            List<string> empty = new List<string>();
            System.Windows.Forms.Cursor old = System.Windows.Forms.Cursor.Current;
            System.Windows.Forms.Cursor.Current = Cursors.WaitCursor;
            int done = 0;
            Dictionary<string, List<ModelItem>> layerItems = new Dictionary<string, List<ModelItem>>(StringComparer.OrdinalIgnoreCase);
            List<string> layerSets = new List<string>();
            impRunning = true;
            impStop = false;
            string runText = btnImpRun.Text, updText = btnImpUpd.Text;
            btnImpRun.Text = btnImpUpd.Text = "■  Stop";
            SetBusy(true, btnImpRun, btnImpUpd);   // only Stop stays live
            bool stopped = false;
            DateTime t0 = DateTime.Now;
            Takeoff.BeginBatch();   // model walked once, elements read once, no on-screen selection per set
            ZoneSelector.unchangedSets = 0;
            lastChecks = null;
            runTaken = stackedZ.Count > 0 ? new Dictionary<ModelItem, double>() : null;
            runRaw = runTaken != null ? new Dictionary<ModelItem, double>() : null;
            Dictionary<string, List<ModelItem>> floorAll = new Dictionary<string, List<ModelItem>>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (int i in idx)
                {
                    if (impStop) { stopped = true; break; }
                    ZoneDef z = ZoneState.Imported[i];
                    string layer = impFile.Zones[i].Layer;
                    if (d != null && needDialog.Contains(i))
                    {
                        z.AnyPart = d.AnyPart; z.SkipHidden = d.SkipHidden; z.Split = d.Split;
                        if (!z.Stacked)
                        {
                            z.UseZ = d.UseZ;
                            z.Levels = d.Levels; z.PerLevel = d.PerLevel;
                            z.ZMin = (d.ZMin - SpotterState.Settings.OffsetZ) / f;
                            z.ZMax = (d.ZMax - SpotterState.Settings.OffsetZ) / f;
                        }
                    }
                    // a renamed zone: its old set goes
                    string ffold;
                    runSetPath = runTaken != null && z.Stacked && floorFolders.TryGetValue(z.Floor ?? "", out ffold)
                        ? ZoneSelector.SetFolder + ZoneSelector.PathSep + ffold + ZoneSelector.PathSep + z.Name : null;
                    string newSet = runSetPath ?? z.Name;
                    if (sets && !perLayer && z.LastSetName != null && z.LastSetName != newSet)
                    {
                        ZoneSelector.RemoveSetPath(doc, z.LastSetName);
                        ZoneSelector.RemoveSetPath(doc, z.LastSetName + " - cut (shared)");
                    }
                    runKept = null;
                    z.LevelOf.Clear();
                    done++;
                    string prefix = "[" + done + "/" + idx.Count + "] ";
                    List<ModelItem> items = null;
                    bool reused = false;
                    if (fresh.Contains(i))
                    {
                        if (!takeoff) continue;   // sets only: nothing to redo
                        items = ZoneSelector.SetItemsPath(doc, z.LastSetName);
                        reused = items != null;
                        if (reused) { impLabel.Text = prefix + "Zone '" + z.Name + "': " + items.Count + " elements from its selection set"; System.Windows.Forms.Application.DoEvents(); }
                    }
                    if (items == null)
                        items = ZoneSelector.Collect(doc, z, delegate(int scanned)
                        {
                            impLabel.Text = prefix + "Reading the model elements (once for all zones)… " + scanned.ToString("#,0") + "   (Stop works here)";
                            System.Windows.Forms.Application.DoEvents();
                            if (impStop) throw new OperationCanceledException();
                        });
                    if (items.Count == 0) { empty.Add(z.Name); continue; }
                    if (perLayer)
                    {
                        List<ModelItem> li;
                        if (!layerItems.TryGetValue(layer, out li)) layerItems[layer] = li = new List<ModelItem>();
                        li.AddRange(items);
                    }
                    TakeoffResult r = ZoneTakeoff(doc, z, items, model, takeoff, sets && !perLayer && !reused,
                        delegate(string m) { impLabel.Text = prefix + m; System.Windows.Forms.Application.DoEvents(); if (impStop) throw new OperationCanceledException(); }, true);
                    if (r != null) parts.Add(r);
                    z.Ran = true;
                    z.Dirty = false;
                    if (sets && !perLayer) z.LastSetName = runSetPath ?? z.Name;
                    if (runSetPath != null && runKept != null)
                    {
                        List<ModelItem> fa;
                        if (!floorAll.TryGetValue(z.Floor ?? "", out fa)) floorAll[z.Floor ?? ""] = fa = new List<ModelItem>();
                        fa.AddRange(runKept);
                    }
                    SaveImportCache();   // progress kept: a stop / crash resumes from here
                }
                // one set per floor with all its zones (optional: the floor folder already selects them all): ZZ_Zones / 01 Second Floor / All zones - Second Floor
                if (sets && !perLayer)
                    foreach (KeyValuePair<string, List<ModelItem>> kv in floorAll)
                    {
                        string ff;
                        if (!floorFolders.TryGetValue(kv.Key, out ff)) continue;
                        string allPath = ZoneSelector.SetFolder + ZoneSelector.PathSep + ff + ZoneSelector.PathSep + "All zones - " + (kv.Key.Length > 0 ? kv.Key : "floor");
                        if (!SpotterState.Settings.SetsAllFloor) { ZoneSelector.RemoveSetPath(doc, allPath); continue; }
                        impLabel.Text = "Floor '" + kv.Key + "': selection set of all its zones…";
                        System.Windows.Forms.Application.DoEvents();
                        ZoneSelector.SaveSetPath(doc, allPath, kv.Value.Distinct().ToList());
                    }
                // 00 Checks: what a QS looks at before trusting the run (floors between the zones)
                if (sets && !perLayer && runRaw != null && SpotterState.Settings.SetsChecks && !stopped)
                    SaveCheckSets(doc, stackedZ);
                foreach (KeyValuePair<string, List<ModelItem>> kv in layerItems)
                {
                    impLabel.Text = "Layer '" + kv.Key + "': selection set…";
                    System.Windows.Forms.Application.DoEvents();
                    List<ModelItem> distinct = kv.Value.Distinct().ToList();
                    if (ZoneSelector.SaveSelectionSet(doc, kv.Key, distinct, true) != null) layerSets.Add(kv.Key);
                }
            }
            catch (OperationCanceledException) { stopped = true; Log.Info("imported zones: stopped by the Stop button (the zone being read is not kept; the finished zones are)"); }
            catch (Exception ex)
            {
                Log.Error("imported zones", ex);
                MessageBox.Show("Failed on zone " + done + ":\n" + ex.Message + "\n\nDetails: " + Log.FilePath, "Import zones", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                // overlaps: the share of each element over every zone that found it, before the cap
                if (runRaw != null)
                {
                    int ov = 0;
                    foreach (TakeoffResult pr in parts)
                        foreach (ElementInfo e in pr.Elements)
                        {
                            double raw;
                            if (e.Item != null && runRaw.TryGetValue(e.Item, out raw)) { e.RawTotal = raw; if (raw > OverlapLimit) ov++; }
                        }
                    if (ov > 0) Log.Info("floors between the zones: " + runRaw.Count(kv => kv.Value > OverlapLimit) + " elements found by more than one zone (overlapping zones / touching rule): counted once, by the first zone");
                }
                runRaw = null;
                runTaken = null;
                runSetPath = null;
                runKept = null;
                ZoneSelector.IncludeHiddenOnce = false;
                Takeoff.EndBatch();
                Log.Info("run on " + idx.Count + " zones: " + (DateTime.Now - t0).TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s" +
                         (ZoneSelector.unchangedSets > 0 ? ", " + ZoneSelector.unchangedSets + " sets unchanged (left as they were)" : "") +
                         (SpotterState.Settings.SetsCompact ? ", compact sets" : ""));
                try { if (setsView != null) setsView.Reload(); } catch { }
                impRunning = false;
                SetBusy(false);
                btnImpRun.Text = runText;
                btnImpUpd.Text = updText;
                System.Windows.Forms.Cursor.Current = old;
                RefreshImportGrid();
                SaveImportCache();
                if (lastChecks != null) impLabel.Text = lastChecks;
            }
            if (stopped)
            {
                int ok = idx.Count(i => ZoneState.Imported[i].Ran && !ZoneState.Imported[i].Dirty);
                if (MessageBox.Show("Stopped. " + ok + " of " + idx.Count + " ticked zones are done (saved).\nRun on ticked zones again and choose Resume to finish the rest.\n\n" +
                                    (parts.Count > 0 ? "Show the take-off of the zones done in this run?" : ""), "Run on ticked zones",
                                    parts.Count > 0 ? MessageBoxButtons.YesNo : MessageBoxButtons.OK, MessageBoxIcon.Information) != DialogResult.Yes || parts.Count == 0) return;
            }
            string emptyNote = empty.Count == 0 ? "" : "\n\nNo elements in: " + string.Join(", ", empty.Take(15)) + (empty.Count > 15 ? "…" : "");
            if (!takeoff)
            {
                MessageBox.Show((perLayer ? layerSets.Count + " selection sets (one per layer: " + string.Join(", ", layerSets.Take(10)) + (layerSets.Count > 10 ? "…" : "") + ")"
                                          : (idx.Count - empty.Count) + " selection sets") + " created in folder " + ZoneSelector.SetFolder + "." + emptyNote, "Import zones",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (parts.Count == 0) { MessageBox.Show("No elements found in the ticked zones." + emptyNote, "Import zones"); return; }
            TakeoffResult all = Takeoff.Merge(parts.Count == 1 ? parts[0].Zone : parts.Count + " imported zones", model, parts);
            Log.Info("imported zones take-off: " + parts.Count + " zones, " + all.Elements.Count + " elements, " + all.Items.Count + " items");
            if (empty.Count > 0) MessageBox.Show("Take-off done." + emptyNote, "Import zones", MessageBoxButtons.OK, MessageBoxIcon.Information);
            new TakeoffForm(all, theme).Show(this);
        }

        /// <summary>Numbered corners of the ticked imported zones -> Excel (Zone-P1, P2… with X / Y / Z).</summary>
        void ExportImportedCorners()
        {
            if (impFile == null || ZoneState.Imported.Count == 0) { MessageBox.Show("Import a DWG / DXF first.", "Import zones"); return; }
            HashSet<string> ticked = new HashSet<string>();
            for (int i = 0; i < impFile.Zones.Count && i < ZoneState.Imported.Count; i++)
                if (impFile.Zones[i].Ticked) ticked.Add(ZoneState.Imported[i].Name);
            List<SpotPoint> pts = ZoneState.ImportedCorners().Where(p => ticked.Contains(p.Shape)).ToList();
            if (pts.Count == 0) { MessageBox.Show("Tick at least one zone in the list.", "Import zones"); return; }
            for (int i = 0; i < pts.Count; i++) { pts[i].Number = i + 1; pts[i].Snap = "Imported zone"; pts[i].Element = Path.GetFileName(impFile.File); }
            using (SaveFileDialog d = new SaveFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx", FileName = Path.GetFileNameWithoutExtension(impFile.File) + " - zone corners.xlsx" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Export.ToXlsx(d.FileName, pts, SpotterState.Settings.Decimals, SpotterState.OutputUnitName);
                    OfferOpen(d.FileName);
                }
                catch (Exception ex) { Error(ex); }
            }
        }

        void OnEngineChanged(object sender, EventArgs e)
        {
            if (loading) return;
            SpotterState.Settings.NativeSnap = rbNative.Checked;
            SpotterState.Settings.Save();
            osnapRow.Enabled = !rbNative.Checked;
            Log.Info("snap engine: " + (rbNative.Checked ? "Navisworks" : "Spotter Takeoff Studio"));
            // switch the running tool over
            if (SpotterState.Picking) { PickTool.Stop(); PickTool.Start(); }
        }

        void Calibrate(object sender, EventArgs e)
        {
            SpotPoint p = grid.CurrentRow == null ? null : grid.CurrentRow.Tag as SpotPoint;
            if (p == null)
            {
                MessageBox.Show("Select a point in the list whose true project coordinates you know (e.g. a grid intersection or survey point).",
                    "Spotter Takeoff Studio", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            V3 cur = SpotterState.Out(p);
            using (CalibrateDialog d = new CalibrateDialog(SpotterState.Label(p), cur, SpotterState.OutputUnitName, theme))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                SpotterState.Calibrate(p, d.Truth);
                Log.Info("calibrated on point " + p.Number);
            }
        }

        void CopyTable(object sender, EventArgs e)
        {
            if (SpotterState.Points.Count == 0) return;
            string f = "F" + SpotterState.Settings.Decimals;
            CultureInfo ci = CultureInfo.InvariantCulture;
            StringBuilder sb = new StringBuilder("No.\tID\tX\tY\tZ\tSnap\tElement\tShape\r\n");
            // several ticked rows: copy only those
            List<SpotPoint> sel = SelectedPoints();
            foreach (SpotPoint p in sel.Count >= 2 ? SpotterState.Points.Where(q => sel.Contains(q)).ToList() : SpotterState.Points)
            {
                V3 o = SpotterState.Out(p);
                sb.Append(p.Number).Append('\t').Append(SpotterState.Label(p)).Append('\t')
                  .Append(o.X.ToString(f, ci)).Append('\t').Append(o.Y.ToString(f, ci)).Append('\t').Append(o.Z.ToString(f, ci)).Append('\t')
                  .Append(p.Snap).Append('\t').Append(p.Element).Append('\t').Append(Export.ShapeName(p)).Append("\r\n");
            }
            Clipboard.SetText(sb.ToString());
        }

        // ------------------------------------------------------------------ files

        string DefaultName(string ext)
        {
            Document doc = NavisApp.ActiveDocument;
            string model = doc == null || string.IsNullOrEmpty(doc.FileName) ? "Points" : Path.GetFileNameWithoutExtension(doc.FileName);
            return model + "_Points_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ext;
        }

        void ExportExcel(object sender, EventArgs e)
        {
            if (!HasPoints()) return;
            List<SpotPoint> pts = ExportPoints("Export Excel");
            if (pts == null) return;
            using (SaveFileDialog d = new SaveFileDialog { Filter = "Excel workbook (*.xlsx)|*.xlsx", FileName = DefaultName(".xlsx") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Export.ToXlsx(d.FileName, pts, SpotterState.Settings.Decimals, SpotterState.OutputUnitName);
                    OfferOpen(d.FileName);
                }
                catch (Exception ex) { Error(ex); }
            }
        }

        void ExportDxf(object sender, EventArgs e)
        {
            if (!HasPoints()) return;
            List<SpotPoint> pts = ExportPoints("Export DXF");
            if (pts == null) return;
            string units = SpotterState.OutputUnitName;
            DxfOptions o;
            using (DxfDialog dd = new DxfDialog(pts.Count, units, DxfExport.DefaultTextHeight(units), theme))
            {
                if (dd.ShowDialog(this) != DialogResult.OK) return;
                o = dd.Options;
            }
            o.Decimals = SpotterState.Settings.Decimals;
            using (SaveFileDialog d = new SaveFileDialog { Filter = "AutoCAD DXF (*.dxf)|*.dxf", FileName = DefaultName(".dxf") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    int n = DxfExport.Write(d.FileName, pts, o);
                    Log.Info("DXF export: " + n + " points -> " + d.FileName);
                    OfferOpen(d.FileName);
                }
                catch (Exception ex) { Log.Error("dxf export", ex); Error(ex); }
            }
        }

        void ExportCsv(object sender, EventArgs e)
        {
            if (!HasPoints()) return;
            List<SpotPoint> pts = ExportPoints("Export CSV");
            if (pts == null) return;
            using (SaveFileDialog d = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = DefaultName(".csv") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Export.ToCsv(d.FileName, pts, SpotterState.Settings.Decimals);
                    OfferOpen(d.FileName);
                }
                catch (Exception ex) { Error(ex); }
            }
        }

        void SaveList(object sender, EventArgs e)
        {
            if (!HasPoints()) return;
            using (SaveFileDialog d = new SaveFileDialog { Filter = "Point list (*.json)|*.json", FileName = DefaultName(".json") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { SpotterState.SaveTo(d.FileName); }
                catch (Exception ex) { Error(ex); }
            }
        }

        void LoadList(object sender, EventArgs e)
        {
            using (OpenFileDialog d = new OpenFileDialog { Filter = "Point list (*.json)|*.json" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SpotterState.LoadFrom(d.FileName);
                    SpotterState.OnPointsChanged();
                }
                catch (Exception ex) { Error(ex); }
            }
        }

        bool HasPoints()
        {
            if (SpotterState.Points.Count > 0) return true;
            MessageBox.Show("No points yet. Press START PICKING and click on the model.", "Spotter Takeoff Studio", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        void OfferOpen(string file)
        {
            if (MessageBox.Show("Saved " + SpotterState.Points.Count + " points to\n" + file + "\n\nOpen it now?", "Spotter Takeoff Studio",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                System.Diagnostics.Process.Start(file);
        }

        static void Error(Exception ex)
        {
            MessageBox.Show(ex.Message, "Spotter Takeoff Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // ------------------------------------------------------------------ theming

        Button saveTheme;
        public const string Slogan = "Draw it · Find it · Filter it · Quantify it";

        void SaveLook(Button b)
        {
            SpotterState.Settings.Save();
            Log.Info("settings saved (theme " + SpotterState.Settings.Theme + ")");
            b.Text = "Saved ✓";
            b.Width = 58;
            System.Windows.Forms.Timer tm = new System.Windows.Forms.Timer { Interval = 1600 };
            tm.Tick += delegate { tm.Stop(); tm.Dispose(); b.Text = "Save"; b.Width = 44; };
            tm.Start();
        }

        void ExportSettings()
        {
            using (SaveFileDialog d = new SaveFileDialog { Filter = "Spotter settings (*.txt)|*.txt", FileName = "Spotter Takeoff Studio settings.txt" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { SpotterState.Settings.ExportTo(d.FileName); Log.Info("settings exported: " + d.FileName); }
                catch (Exception ex) { Error(ex); }
            }
        }

        void ImportSettings()
        {
            using (OpenFileDialog d = new OpenFileDialog { Filter = "Spotter settings (*.txt)|*.txt" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SpotterState.Settings = SpotterSettings.ImportFrom(d.FileName);
                    ApplyTheme(Themes.Get(SpotterState.Settings.Theme));
                    Log.Info("settings imported: " + d.FileName);
                    MessageBox.Show("Settings imported. The theme is applied now; the other options apply when the panel is opened again.", "Spotter Takeoff Studio",
                                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex) { Error(ex); }
            }
        }

        void ChangeTheme(Theme t)
        {
            SpotterState.Settings.Theme = t.Key;
            SpotterState.Settings.Save();
            ApplyTheme(t);
        }

        void ApplyTheme(Theme t)
        {
            theme = t;
            SuspendLayout();
            BackColor = t.Bg;
            ForeColor = t.Text;
            Style(this, t);

            header.BackColor = t.HeaderBg;
            foreach (Control c in header.Controls) { c.BackColor = t.HeaderBg; c.ForeColor = t.HeaderText; }
            foreach (Control c in headStack.Controls) { c.BackColor = t.HeaderBg; c.ForeColor = t.HeaderText; }
            minButton.FlatAppearance.BorderColor = Blend(t.HeaderText, t.HeaderBg, 0.4);
            minButton.FlatAppearance.MouseOverBackColor = Blend(t.HeaderText, t.HeaderBg, 0.15);
            if (saveTheme != null)
            {
                saveTheme.BackColor = t.HeaderBg;
                saveTheme.ForeColor = t.HeaderText;
                saveTheme.FlatAppearance.BorderColor = Blend(t.HeaderText, t.HeaderBg, 0.5);
                saveTheme.FlatAppearance.MouseOverBackColor = Blend(t.HeaderText, t.HeaderBg, 0.15);
            }
            subtitle.ForeColor = t.HeaderBg.GetBrightness() < 0.5f ? Blend(t.HeaderText, t.HeaderBg, 0.7) : t.Muted;
            // the signature in the accent that reads best on the header (Najdi's rust accent disappears on its brown header)
            signature.ForeColor = Best(t.HeaderBg, t.Accent, t.Accent2, t.HeaderText);
            title.Font = new Font(t.Font == "Consolas" ? "Consolas" : "Segoe UI Semibold", 11.5f, FontStyle.Bold);
            foreach (Swatch sw in swatches) sw.Active = sw.Theme.Key == t.Key;
            if (root.RowStyles.Count > 0) root.RowStyles[0].Height = HeaderHeight();
            header.Invalidate();

            foreach (KpiTile k in new[] { kpiCount, kpiSel, kpiSnapped, kpiLast, kpiUnits }) k.ApplyTheme(t);
            hintLabel.ForeColor = t.Muted;
            setsView.ApplyTheme(t);
            findView.ApplyTheme(t);
            markupView.ApplyTheme(t);
            listHost.BackColor = t.Surface;

            grid.BackgroundColor = t.Surface;
            grid.GridColor = t.Border;
            grid.DefaultCellStyle.BackColor = t.Surface;
            grid.DefaultCellStyle.ForeColor = t.Text;
            grid.DefaultCellStyle.SelectionBackColor = Blend(t.Accent, t.Surface, 0.25);
            grid.DefaultCellStyle.SelectionForeColor = t.Text;
            grid.AlternatingRowsDefaultCellStyle.BackColor = t.Surface2;
            grid.ColumnHeadersDefaultCellStyle.BackColor = t.HeaderBg;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = t.HeaderText;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = t.HeaderBg;
            grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
            grid.Font = new Font(t.Font == "Consolas" ? "Consolas" : "Segoe UI", 9f);
            zoneGrid.BackgroundColor = t.Surface;
            zoneGrid.GridColor = t.Border;
            zoneGrid.DefaultCellStyle.BackColor = t.Surface;
            zoneGrid.DefaultCellStyle.ForeColor = t.Text;
            zoneGrid.DefaultCellStyle.SelectionBackColor = Blend(ZoneOrange, t.Surface, 0.3);
            zoneGrid.DefaultCellStyle.SelectionForeColor = t.Text;
            zoneGrid.AlternatingRowsDefaultCellStyle.BackColor = t.Surface2;
            zoneGrid.ColumnHeadersDefaultCellStyle.BackColor = ZoneOrange;
            zoneGrid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
            zoneGrid.ColumnHeadersDefaultCellStyle.SelectionBackColor = ZoneOrange;
            zoneGrid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
            zoneGrid.Font = grid.Font;
            importGrid.BackgroundColor = t.Surface;
            importGrid.GridColor = t.Border;
            importGrid.DefaultCellStyle.BackColor = t.Surface;
            importGrid.DefaultCellStyle.ForeColor = t.Text;
            importGrid.DefaultCellStyle.SelectionBackColor = Blend(t.Accent2, t.Surface, 0.3);
            importGrid.DefaultCellStyle.SelectionForeColor = t.Text;
            importGrid.AlternatingRowsDefaultCellStyle.BackColor = t.Surface2;
            importGrid.ColumnHeadersDefaultCellStyle.BackColor = t.Accent2;
            importGrid.ColumnHeadersDefaultCellStyle.ForeColor = t.Accent2Text;
            importGrid.ColumnHeadersDefaultCellStyle.SelectionBackColor = t.Accent2;
            importGrid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9f);
            importGrid.Font = grid.Font;

            ResumeLayout(true);
            RefreshGrid();
            RefreshStatus();
            Invalidate(true);
        }

        void Style(Control parent, Theme t)
        {
            foreach (Control c in parent.Controls)
            {
                if (c == header || c is Swatch || c is KpiTile) continue;
                if (c is Button)
                {
                    Button b = (Button)c;
                    string role = b.Tag as string;
                    if (role == "swatch") { b.FlatAppearance.BorderColor = t.Border; continue; }
                    bool solid = role == "primary" || role == "danger";
                    Color fill = role == "primary" ? t.Accent : role == "danger" ? t.Neg : t.Surface;
                    b.BackColor = fill;
                    b.ForeColor = role == "primary" ? t.AccentText : role == "danger" ? OnFill(t.Neg) : t.Text;
                    b.FlatAppearance.BorderColor = solid ? fill : t.Border;
                    b.FlatAppearance.MouseOverBackColor = solid ? Blend(fill, Color.Black, 0.85) : t.Surface2;
                }
                else if (c is TextBox || c is NumericUpDown)
                {
                    c.BackColor = t.Surface;
                    c.ForeColor = t.Text;
                }
                else if (c is GroupBox)
                {
                    c.BackColor = t.Bg;
                    c.ForeColor = t.Muted;
                }
                else if (!(c is DataGridView))
                {
                    c.BackColor = t.Bg;
                    c.ForeColor = t.Text;
                }
                Style(c, t);
            }
        }

        /// <summary>Decorative band at the bottom of the header, one motif per theme.</summary>
        void PaintHeaderBand(object sender, PaintEventArgs e)
        {
            if (theme == null) return;
            Graphics g = e.Graphics;
            int w = header.Width, y = header.Height - 4;
            using (SolidBrush b = new SolidBrush(theme.Accent))
            {
                switch (theme.Key)
                {
                    case "najdi":
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        for (int x = 0; x < w; x += 14)
                            g.FillPolygon(b, new[] { new Point(x, header.Height), new Point(x + 7, y - 4), new Point(x + 14, header.Height) });
                        break;
                    case "sport":
                        for (int x = -8; x < w; x += 12)
                            g.FillPolygon(b, new[] { new Point(x, header.Height), new Point(x + 6, header.Height), new Point(x + 10, y), new Point(x + 4, y) });
                        break;
                    case "mint":
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        for (int x = 4; x < w; x += 10) g.FillEllipse(b, x, y, 3, 3);
                        break;
                    case "banking":
                        using (Pen gold = new Pen(Color.FromArgb(0xC9, 0xA2, 0x27)))
                        {
                            g.DrawLine(gold, 0, y, w, y);
                            g.DrawLine(gold, 0, y + 2, w, y + 2);
                        }
                        break;
                    case "hacker":
                        for (int x = 0; x < w; x += 6) g.FillRectangle(b, x, y + 1, 3, 2);
                        break;
                    case "qscore":
                        // a measuring scale: amber base line, cyan ticks (a long one every 5)
                        g.FillRectangle(b, 0, header.Height - 2, w, 2);
                        using (Pen tick = new Pen(theme.Accent2))
                            for (int x = 0, k = 0; x < w; x += S(8), k++)
                                g.DrawLine(tick, x, header.Height - 2, x, header.Height - 2 - (k % 5 == 0 ? S(7) : S(3)));
                        break;
                    default:
                        g.FillRectangle(b, 0, y + 1, w, 3);
                        break;
                }
            }
        }

        FlowLayoutPanel headStack;

        /// <summary>The header row: the stacked title / slogan / themes, plus room for the theme's band at the bottom.</summary>
        int HeaderHeight()
        {
            return Math.Max(S(70), headStack.GetPreferredSize(Size.Empty).Height + S(5) + S(11));
        }

        /// <summary>Black or white text, whichever reads better on the fill.</summary>
        public static Color OnFill(Color fill)
        {
            return Contrast(fill, Color.White) >= Contrast(fill, Color.FromArgb(20, 20, 20)) ? Color.White : Color.FromArgb(20, 20, 20);
        }

        /// <summary>WCAG contrast ratio of two colours (1 … 21).</summary>
        public static double Contrast(Color a, Color b)
        {
            Func<Color, double> lum = delegate(Color c)
            {
                Func<int, double> ch = delegate(int v) { double x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); };
                return 0.2126 * ch(c.R) + 0.7152 * ch(c.G) + 0.0722 * ch(c.B);
            };
            double l1 = lum(a), l2 = lum(b);
            return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        }

        /// <summary>The first colour with a readable contrast (≥ 3) on the background, else the most readable one.</summary>
        static Color Best(Color bg, params Color[] options)
        {
            foreach (Color c in options) if (Contrast(bg, c) >= 3) return c;
            return options.OrderByDescending(c => Contrast(bg, c)).First();
        }

        static Color Blend(Color a, Color b, double t)
        {
            return Color.FromArgb((int)(a.R * t + b.R * (1 - t)), (int)(a.G * t + b.G * (1 - t)), (int)(a.B * t + b.B * (1 - t)));
        }

        // ------------------------------------------------------------------ small controls

        class Swatch : Control
        {
            public readonly Theme Theme;
            bool active;

            public Swatch(Theme t)
            {
                Theme = t;
                Size = new Size(S(18), S(18));
                Margin = new Padding(0, 0, S(5), 0);
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            }

            public bool Active { get { return active; } set { active = value; Invalidate(); } }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(2, 2, Width - 5, Height - 5);
                using (SolidBrush bg = new SolidBrush(Theme.Bg)) g.FillPie(bg, r, 90, 180);
                using (SolidBrush ac = new SolidBrush(Theme.Accent)) g.FillPie(ac, r, 270, 180);
                int d = Math.Max(3, Width / 5);
                using (SolidBrush a2 = new SolidBrush(Theme.Accent2)) g.FillEllipse(a2, (Width - d) / 2 - 1, (Height - d) / 2 - 1, d, d);
                using (Pen p = new Pen(active ? Theme.Accent : Color.FromArgb(120, 128, 128, 128), active ? 2f : 1f))
                    g.DrawEllipse(p, active ? new Rectangle(0, 0, Width - 1, Height - 1) : r);
            }
        }

        /// <summary>Point list whose tick column toggles one row's selection without clearing the others.</summary>
        class TickGrid : DataGridView
        {
            public event Action<int> TickClicked;
            public event Action TickHeaderClicked;

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && Columns.Contains("Sel"))
                {
                    HitTestInfo h = HitTest(e.X, e.Y);
                    if (h.ColumnIndex >= 0 && Columns[h.ColumnIndex].Name == "Sel")
                    {
                        if (IsCurrentCellInEditMode) EndEdit();
                        if (h.Type == DataGridViewHitTestType.Cell && h.RowIndex >= 0 && TickClicked != null) { TickClicked(h.RowIndex); return; }
                        if (h.Type == DataGridViewHitTestType.ColumnHeader && TickHeaderClicked != null) { TickHeaderClicked(); return; }
                    }
                }
                base.OnMouseDown(e);
            }
        }

        class KpiTile : Control
        {
            readonly string caption;
            string value = "–";
            Color? valueColor;
            Theme t;

            public KpiTile(string caption)
            {
                this.caption = caption;
                Size = new Size(S(92), S(52));
                MinimumSize = new Size(S(56), S(48));
                Margin = new Padding(3);
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
            }

            public string Value { get { return value; } set { this.value = value; Invalidate(); } }
            public Color? ValueColor { get { return valueColor; } set { valueColor = value; Invalidate(); } }

            public void ApplyTheme(Theme theme) { t = theme; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (t == null) return;
                Graphics g = e.Graphics;
                g.Clear(t.Bg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
                using (SolidBrush b = new SolidBrush(t.Surface)) g.FillRectangle(b, r);
                using (Pen p = new Pen(t.Border)) g.DrawRectangle(p, r);
                using (SolidBrush a = new SolidBrush(t.Accent)) g.FillRectangle(a, 0, 0, S(3), Height);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                StringFormat one = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter };
                using (Font cf = new Font("Segoe UI", 7f, FontStyle.Bold))
                using (Font vf0 = new Font(t.Font == "Consolas" ? "Consolas" : "Segoe UI Semibold", 12f))
                using (SolidBrush mb = new SolidBrush(t.Muted))
                using (SolidBrush vb = new SolidBrush(valueColor ?? t.Text))
                {
                    float x = S(8), top = S(4);
                    float ch = cf.GetHeight(g);
                    g.DrawString(caption, cf, mb, new RectangleF(x, top, Width - x - S(2), ch + 1), one);
                    // the value shrinks when the tile is narrow (e.g. "Millimeters" in a quarter of the pane)
                    Font vf = vf0;
                    float size = vf0.Size;
                    while (size > 8f && g.MeasureString(value ?? "", vf, int.MaxValue, one).Width > Width - x - S(3))
                    {
                        if (vf != vf0) vf.Dispose();
                        size -= 1f;
                        vf = new Font(vf0.FontFamily, size, vf0.Style);
                    }
                    float vy = Math.Max(top + ch + S(2), (Height - vf.GetHeight(g)) / 2 + ch / 2);
                    g.DrawString(value ?? "", vf, vb, new RectangleF(x - 1, vy, Width - x, vf.GetHeight(g) + 2), one);
                    if (vf != vf0) vf.Dispose();
                }
            }
        }
    }
}
