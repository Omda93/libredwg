using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PointSpotter
{
    /// <summary>Base for the small themed dialogs: title strip, body, OK / Cancel.</summary>
    class ThemedDialog : Form
    {
        protected readonly Theme T;
        protected readonly FlowLayoutPanel Body;
        protected readonly Button Ok, Cancel;
        /// <summary>The OK / Cancel row (right to left): a dialog can add a button of its own.</summary>
        protected FlowLayoutPanel Buttons;

        protected ThemedDialog(string title, string okText, Theme theme)
        {
            T = theme ?? Themes.Get("light");
            Text = "Spotter Takeoff Studio - " + title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = MaximizeBox = ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Font = new Font("Segoe UI", 9.5f);
            BackColor = T.Bg;
            ForeColor = T.Text;

            TableLayoutPanel root = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Location = new Point(0, 0) };
            Body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(14, 12, 14, 6), MinimumSize = new Size(440, 0) };
            Label head = new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI Semibold", 12f), Margin = new Padding(0, 0, 0, 8) };
            Body.Controls.Add(head);

            FlowLayoutPanel buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Padding = new Padding(10, 6, 10, 10) };
            Buttons = buttons;
            Ok = new Button { Text = okText, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Accent, ForeColor = T.AccentText, Padding = new Padding(8, 2, 8, 2) };
            Ok.FlatAppearance.BorderColor = T.Accent;
            Ok.Click += delegate { if (Validate()) { DialogResult = DialogResult.OK; Close(); } };
            Cancel = new Button { Text = "Cancel", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Surface, ForeColor = T.Text, DialogResult = DialogResult.Cancel, Padding = new Padding(8, 2, 8, 2) };
            Cancel.FlatAppearance.BorderColor = T.Border;
            buttons.Controls.Add(Cancel);
            buttons.Controls.Add(Ok);
            CancelButton = Cancel;

            bodyHost = new Panel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) };
            bodyHost.Controls.Add(Body);
            root.Controls.Add(bodyHost);
            root.Controls.Add(buttons);
            Controls.Add(root);
            this.root = root;
        }

        readonly Panel bodyHost;
        readonly TableLayoutPanel root;

        /// <summary>
        /// A dialog taller than the screen (the zone take-off options on a laptop): it becomes a resizable window that fits the
        /// screen, the options scroll and the OK / Run / Cancel buttons stay visible at the bottom.
        /// </summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            try
            {
                Rectangle wa = Screen.FromControl(Owner ?? (Control)this).WorkingArea;
                int maxH = wa.Height - 40;
                if (Height <= maxH) return;
                Size body = bodyHost.PreferredSize;
                int btnH = Buttons.PreferredSize.Height + Buttons.Margin.Vertical;
                AutoSize = false;
                FormBorderStyle = FormBorderStyle.Sizable;
                MinimizeBox = false; MaximizeBox = true;
                root.AutoSize = false;
                root.Dock = DockStyle.Fill;
                root.RowStyles.Clear();
                root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                bodyHost.AutoSize = false;
                bodyHost.Dock = DockStyle.Fill;
                bodyHost.AutoScroll = true;
                int w = body.Width + SystemInformation.VerticalScrollBarWidth + 24;
                ClientSize = new Size(Math.Min(w, wa.Width - 40), Math.Max(200, maxH - (Height - ClientSize.Height)));
                Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2), wa.Top + 20);
                MinimumSize = new Size(Math.Min(w, 480), Math.Min(btnH + 220, maxH));
            }
            catch (Exception ex) { Log.Error("dialog fit to screen", ex); }
        }

        protected new virtual bool Validate() { return true; }

        protected Label Note(string text)
        {
            return new Label { Text = text, AutoSize = true, MaximumSize = new Size(420, 0), ForeColor = T.Muted, Margin = new Padding(22, 0, 0, 8) };
        }
    }

    /// <summary>
    /// Files to include: on a federated NWD (AR, ID, ST, MEP… appended) only the ticked files are read and taken off.
    /// A finishes take-off needs AR + ID (~20 % of the Hotel NWD): the run is then about 5 times faster.
    /// </summary>
    class FilesDialog : ThemedDialog
    {
        readonly CheckedListBox list;
        readonly List<string> files;
        readonly Label info;

        static string Disc(string f)
        {
            Match m = Regex.Match(f ?? "", @"-([A-Z]{2,3})-(?:[A-Z]\d{2}|L\d{2}|A00)-", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
            m = Regex.Match(f ?? "", @"[-_ ](AR|ARC|ARCH|ID|INT|ST|STR|MEP|PL|PLB|FP|EL|ELV|HV|HVAC|ME|LP|SP|LS|IR|LA)[-_ .]", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";
        }

        public static bool IsArchitecture(string f)
        {
            string d = Disc(f);
            return d == "AR" || d == "ARC" || d == "ARCH" || d == "ID" || d == "INT";
        }

        public FilesDialog(List<string> files, Theme theme) : base("Files to include in the take-off", "Run", theme)
        {
            this.files = files;
            Body.Controls.Add(Note("This model is made of " + files.Count + " files. Only the ticked ones are read and taken off: " +
                                   "a finishes / block work take-off needs the architecture (AR) and interior (ID) files only, and runs several times faster."));
            FlowLayoutPanel quick = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
            quick.Controls.Add(Btn("Architecture only (AR + ID)", delegate { Tick(IsArchitecture); }));
            quick.Controls.Add(Btn("All files", delegate { Tick(f => true); }));
            quick.Controls.Add(Btn("None", delegate { Tick(f => false); }));
            Body.Controls.Add(quick);
            list = new CheckedListBox { Width = 520, Height = Math.Min(420, 22 + 18 * Math.Max(4, files.Count)), CheckOnClick = true, BackColor = T.Surface, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle };
            foreach (string f in files)
            {
                string d = Disc(f);
                list.Items.Add((d.Length > 0 ? "[" + d + "]  " : "") + f, !SpotterState.Settings.IsExcluded(f));
            }
            list.ItemCheck += delegate { BeginInvoke(new Action(Count)); };
            Body.Controls.Add(list);
            info = new Label { AutoSize = true, ForeColor = T.Muted, Margin = new Padding(3, 4, 3, 2) };
            Body.Controls.Add(info);
            Count();
        }

        Button Btn(string text, EventHandler click)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(3), Padding = new Padding(6, 1, 6, 1) };
            b.FlatAppearance.BorderColor = T.Border;
            b.Click += click;
            return b;
        }

        void Tick(Func<string, bool> want)
        {
            for (int i = 0; i < files.Count; i++) list.SetItemChecked(i, want(files[i]));
            Count();
        }

        void Count() { info.Text = list.CheckedIndices.Count + " of " + files.Count + " files ticked."; }

        protected override bool Validate()
        {
            if (list.CheckedIndices.Count == 0) { MessageBox.Show("Tick at least one file.", "Files to include"); return false; }
            List<string> ex = new List<string>();
            for (int i = 0; i < files.Count; i++) if (!list.GetItemChecked(i)) ex.Add(files[i]);
            SpotterState.Settings.ExcludedFiles = string.Join("|", ex);
            SpotterState.Settings.Save();
            Log.Info("files to include: " + (files.Count - ex.Count) + " of " + files.Count + (ex.Count > 0 ? " (left out: " + string.Join(", ", ex.Take(10)) + (ex.Count > 10 ? "…" : "") + ")" : ""));
            return true;
        }
    }

    /// <summary>Clear: remove from the drawing only, or delete from the list (and optionally the viewpoints).</summary>
    class ClearDialog : ThemedDialog
    {
        readonly RadioButton rbDrawing, rbList;
        readonly CheckBox cbViewpoints;

        public bool FromList { get { return rbList.Checked; } }
        public bool Viewpoints { get { return cbViewpoints.Checked; } }

        public ClearDialog(int count, Theme theme) : base("Clear " + count + " points", "Clear", theme)
        {
            rbDrawing = new RadioButton { Text = "Remove from the drawing only", AutoSize = true, Checked = true, Font = new Font("Segoe UI Semibold", 9.5f) };
            rbList = new RadioButton { Text = "Delete from the list and the drawing", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f) };
            cbViewpoints = new CheckBox { Text = "Also delete the saved viewpoints (\"" + SpotterState.ViewpointFolder + "\")", AutoSize = true, Margin = new Padding(3, 8, 3, 4) };

            Body.Controls.Add(rbDrawing);
            Body.Controls.Add(Note("Markers disappear from the model. The list stays, so you can still export it; \"Show all\" puts them back."));
            Body.Controls.Add(rbList);
            Body.Controls.Add(Note("The points are deleted. Numbering restarts at 1."));
            Body.Controls.Add(cbViewpoints);

            Ok.BackColor = T.Neg;
            Ok.ForeColor = SpotterPanel.OnFill(T.Neg);
            Ok.FlatAppearance.BorderColor = T.Neg;
        }
    }

    /// <summary>Enter the true project coordinates of one picked point.</summary>
    class CalibrateDialog : ThemedDialog
    {
        readonly TextBox[] boxes = new TextBox[3];
        public V3 Truth;

        public CalibrateDialog(string pointName, V3 current, string units, Theme theme) : base("Calibrate on point " + pointName, "Apply", theme)
        {
            Body.Controls.Add(new Label
            {
                Text = "Type the TRUE project coordinates of this point (" + units + ").\n" +
                       "All points will be shifted by the same amount so they match your coordinate system.",
                AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 10)
            });
            string[] names = { "X (Easting)", "Y (Northing)", "Z (Elevation)" };
            double[] vals = { current.X, current.Y, current.Z };
            for (int i = 0; i < 3; i++)
            {
                FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 2) };
                row.Controls.Add(new Label { Text = names[i], Width = 100, Margin = new Padding(0, 6, 0, 0) });
                boxes[i] = new TextBox { Width = 200, Text = vals[i].ToString("0.###", CultureInfo.InvariantCulture), BackColor = T.Surface, ForeColor = T.Text };
                row.Controls.Add(boxes[i]);
                row.Controls.Add(new Label { Text = "now " + vals[i].ToString("0.###", CultureInfo.InvariantCulture), AutoSize = true, ForeColor = T.Muted, Margin = new Padding(8, 6, 0, 0) });
                Body.Controls.Add(row);
            }
        }

        protected override bool Validate()
        {
            double[] v = new double[3];
            for (int i = 0; i < 3; i++)
            {
                string txt = boxes[i].Text.Trim().Replace(',', '.');
                if (!double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]))
                {
                    MessageBox.Show("\"" + boxes[i].Text + "\" is not a number.", "Spotter Takeoff Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    boxes[i].Focus();
                    return false;
                }
            }
            Truth = new V3(v[0], v[1], v[2]);
            return true;
        }
    }

    /// <summary>DXF export options.</summary>
    class DxfDialog : ThemedDialog
    {
        readonly TextBox txtHeight;
        readonly CheckBox cbNames, cbCoords, cbFlatten, cbVisible;
        readonly RadioButton rbPlus, rbX;
        public DxfOptions Options = new DxfOptions();

        public DxfDialog(int count, string units, double defaultHeight, Theme theme) : base("Export " + count + " points to DXF", "Export", theme)
        {
            Body.Controls.Add(new Label
            {
                Text = "Points are written at their exact coordinates (" + units + ", with calibration if set).\n" +
                       "Layers: PCS_POINTS (cross), PCS_NAMES (bottom-left on the point), PCS_COORDS.",
                AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 10)
            });
            FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
            row.Controls.Add(new Label { Text = "Text height (" + units + ")", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
            txtHeight = new TextBox { Width = 90, Text = defaultHeight.ToString("0.###", CultureInfo.InvariantCulture), BackColor = T.Surface, ForeColor = T.Text };
            row.Controls.Add(txtHeight);
            Body.Controls.Add(row);

            cbNames = Box("Point names", true);
            cbCoords = Box("Coordinates (E / N / Z) beside the number", true);
            FlowLayoutPanel style = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 4) };
            style.Controls.Add(new Label { Text = "Point style", AutoSize = true, Margin = new Padding(3, 5, 10, 0) });
            rbPlus = new RadioButton { Text = "+  cross", AutoSize = true, Checked = true, Margin = new Padding(3, 2, 12, 2) };
            rbX = new RadioButton { Text = "×  cross", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
            style.Controls.Add(rbPlus);
            style.Controls.Add(rbX);
            Body.Controls.Add(style);
            cbFlatten = Box("Flatten to Z = 0 (2D plan drawing)", false);
            cbVisible = Box("Only points shown on the model (skip hidden ones)", false);
        }

        CheckBox Box(string text, bool on)
        {
            CheckBox c = new CheckBox { Text = text, AutoSize = true, Checked = on, Margin = new Padding(3, 2, 3, 2) };
            Body.Controls.Add(c);
            return c;
        }

        protected override bool Validate()
        {
            double h;
            string txt = txtHeight.Text.Trim().Replace(',', '.');
            if (!double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out h) || h <= 0)
            {
                MessageBox.Show("Text height must be a positive number.", "Spotter Takeoff Studio", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txtHeight.Focus();
                return false;
            }
            Options.TextHeight = h;
            Options.Names = cbNames.Checked;
            Options.Coordinates = cbCoords.Checked;
            Options.PointMode = rbX.Checked ? 3 : 2;
            Options.Flatten = cbFlatten.Checked;
            Options.VisibleOnly = cbVisible.Checked;
            return true;
        }
    }

    /// <summary>Type / paste the points of a zone in the reported (selected units + calibration) coordinates.</summary>
    class TypeZoneDialog : ThemedDialog
    {
        readonly TextBox txt;
        readonly ZoneShape shape;
        public List<V3> Points = new List<V3>();   // raw model coordinates

        public TypeZoneDialog(ZoneShape shape, List<V3> current, string units, Theme theme)
            : base(shape + " zone: type the points", "Show on model", theme)
        {
            this.shape = shape;
            string help;
            switch (shape)
            {
                case ZoneShape.Rectangle: help = "2 lines: two opposite corners, e.g.\n  1000, 2000\n  1030, 2040"; break;
                case ZoneShape.Circle: help = "2 lines: the centre, then the radius (R=12.5) or a point on the circle, e.g.\n  1000, 2000, 10\n  R=12.5"; break;
                case ZoneShape.Line: help = "One point per line (at least 2); the Width box sets the corridor width, e.g.\n  1000, 2000\n  1050, 2000\n  1050, 2060"; break;
                default: help = "One corner per line (at least 3), in order around the zone, e.g.\n  1000, 2000\n  1030, 2000\n  1030, 2040"; break;
            }
            Body.Controls.Add(new Label
            {
                Text = "X, Y (and optional Z) in " + units + ", in the reported / calibrated coordinate system (the same as the exported points). " +
                       "Separate the values with commas, spaces, ; or tabs (paste straight from Excel).\n\n" + help,
                AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 8)
            });
            txt = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Width = 440, Height = 170, AcceptsReturn = true, Font = new Font("Consolas", 9.5f),
                                BackColor = T.Surface, ForeColor = T.Text };
            StringBuilder sb = new StringBuilder();
            CultureInfo ci = CultureInfo.InvariantCulture;
            foreach (V3 p in current)
            {
                V3 o = SpotterState.Out(p);
                sb.AppendLine(o.X.ToString("0.0###", ci) + ", " + o.Y.ToString("0.0###", ci) + ", " + o.Z.ToString("0.0###", ci));
            }
            txt.Text = sb.ToString();
            Body.Controls.Add(txt);
        }

        protected override bool Validate()
        {
            string err;
            List<V3> pts = Parse(txt.Text, shape, out err);
            if (pts == null)
            {
                MessageBox.Show(err, "Type coordinates", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                txt.Focus();
                return false;
            }
            Points = pts.Select(p => SpotterState.In(p)).ToList();
            return true;
        }

        /// <summary>
        /// Parses the typed points (reported coordinates). Circle: line 2 may be "R=12.5" / "R 12.5" / one number,
        /// which becomes a point at that distance east of the centre. Returns null with an error message.
        /// </summary>
        public static List<V3> Parse(string text, ZoneShape shape, out string error)
        {
            error = null;
            CultureInfo ci = CultureInfo.InvariantCulture;
            List<V3> pts = new List<V3>();
            int lineNo = 0;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                lineNo++;
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (shape == ZoneShape.Circle && pts.Count == 1)
                {
                    string r = line.TrimStart('R', 'r', '=', ' ', '\t', ':');
                    double rad;
                    if (r.IndexOfAny(new[] { ',', ';', '\t', ' ' }) < 0 && double.TryParse(r, NumberStyles.Float, ci, out rad))
                    {
                        if (rad <= 0) { error = "Line " + lineNo + ": the radius must be positive."; return null; }
                        pts.Add(new V3(pts[0].X + rad, pts[0].Y, pts[0].Z));
                        continue;
                    }
                }
                string[] parts = line.Split(new[] { ',', ';', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
                double x, y, z = 0;
                if (parts.Length < 2 || !double.TryParse(parts[0], NumberStyles.Float, ci, out x) || !double.TryParse(parts[1], NumberStyles.Float, ci, out y)
                    || (parts.Length >= 3 && !double.TryParse(parts[2], NumberStyles.Float, ci, out z)))
                {
                    error = "Line " + lineNo + " is not 'X, Y' or 'X, Y, Z':\n" + line + "\n\nUse a dot for decimals (1234.5).";
                    return null;
                }
                // a missing Z takes the Z of the previous point
                if (parts.Length < 3 && pts.Count > 0) z = pts[pts.Count - 1].Z;
                pts.Add(new V3(x, y, z));
            }
            int need = ZoneState.Needed(shape);
            if (pts.Count < need) { error = "The " + shape + " zone needs at least " + need + " points (" + pts.Count + " typed)."; return null; }
            if ((shape == ZoneShape.Rectangle || shape == ZoneShape.Circle) && pts.Count > 2)
            { error = "The " + shape + " zone takes exactly 2 lines (" + pts.Count + " typed)."; return null; }
            if (ZoneState.Outline(pts, shape).Count < (shape == ZoneShape.Line ? 2 : 3)) { error = "The points do not make a " + shape + " (zero size?)."; return null; }
            return pts;
        }
    }

    /// <summary>Options for exporting elements' geometry to DXF.</summary>
    class GeoDxfDialog : ThemedDialog
    {
        readonly RadioButton rbSolid, rb3d, rbPlan, rbCsi, rbCat, rbSet;
        readonly CheckBox cbEdges, cbRegions, cbOutline;
        public GeoDxfOptions Options = new GeoDxfOptions();

        public GeoDxfDialog(int count, string units, bool hasOutline, bool hasSets, Theme theme) : base("Export " + count + " elements to DXF", "Export", theme)
        {
            Body.Controls.Add(new Label
            {
                Text = "The real element geometry is written at the reported coordinates (" + units + ", plus the calibration if set). " +
                       "These are the same coordinates as the exported points: the project's shared coordinates when the model was " +
                       "exported from Revit with Shared Coordinates, or when it is calibrated.",
                AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(0, 0, 0, 10)
            });
            rbSolid = Radio("3D solids (closed mesh per piece + script -> 3D solids)", true, new Padding(3, 2, 3, 2));
            rb3d = Radio("3D faces (light, triangles only)", false, new Padding(3, 2, 3, 2));
            cbEdges = Box("+ edges as lines (wireframe)", false);
            rbPlan = Radio("2D plan: polylines at Z = 0", false, new Padding(3, 6, 3, 2));
            cbRegions = Box("+ script: closed polylines -> regions", true);
            cbOutline = Box("Zone boundary (layer " + GeoDxf.LayerOutline + ")", hasOutline);
            cbOutline.Margin = new Padding(3, 8, 3, 2);
            cbOutline.Enabled = hasOutline;
            foreach (RadioButton r in new[] { rbSolid, rb3d, rbPlan })
                r.CheckedChanged += delegate { cbEdges.Enabled = !rbPlan.Checked; cbRegions.Enabled = rbPlan.Checked; };
            cbRegions.Enabled = false;

            Body.Controls.Add(new Label { Text = "Layers", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 8, 0, 2) });
            FlowLayoutPanel lr = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            rbCsi = new RadioButton { Text = "per CSI section", AutoSize = true, Checked = true, Margin = new Padding(3, 2, 12, 2) };
            rbCat = new RadioButton { Text = "per Revit category", AutoSize = true, Margin = new Padding(3, 2, 12, 2) };
            rbSet = new RadioButton { Text = "per selection set", AutoSize = true, Margin = new Padding(3, 2, 3, 2), Enabled = hasSets };
            if (hasSets) { rbSet.Checked = true; rbCsi.Checked = false; }
            lr.Controls.Add(rbCsi); lr.Controls.Add(rbCat); lr.Controls.Add(rbSet);
            Body.Controls.Add(lr);
        }

        RadioButton Radio(string text, bool on, Padding m)
        {
            RadioButton r = new RadioButton { Text = text, AutoSize = true, Checked = on, Margin = m };
            Body.Controls.Add(r);
            return r;
        }

        CheckBox Box(string text, bool on)
        {
            CheckBox c = new CheckBox { Text = text, AutoSize = true, Checked = on, Margin = new Padding(20, 2, 3, 2) };
            Body.Controls.Add(c);
            return c;
        }

        protected override bool Validate()
        {
            Options.Flatten = rbPlan.Checked;
            Options.Solids = rbSolid.Checked;
            Options.Faces = rb3d.Checked;
            Options.Edges = !rbPlan.Checked && cbEdges.Checked;
            Options.Regions = rbPlan.Checked && cbRegions.Checked;
            Options.Outline = cbOutline.Enabled && cbOutline.Checked;
            Options.ByCsi = rbCsi.Checked;
            Options.BySet = rbSet.Checked;
            return true;
        }
    }

    /// <summary>Imported DXF zones: the drawing units and where the zones sit in height.</summary>
    class ImportPlaceDialog : ThemedDialog
    {
        public enum Place { Drawing, Highest, Elevation, Floor }
        readonly ComboBox cmbUnits, cmbLevel;
        readonly RadioButton rbDrawing, rbHighest, rbElev, rbFloor;
        readonly TextBox txtZ;
        readonly List<LevelBand> levels;
        readonly string outUnit;
        public double UnitScale = 1;          // drawing units -> output units
        public Place Mode;
        public double Z;                  // output units (Elevation mode)
        public LevelBand Level;           // Floor mode
        /// <summary>Floor of these zones (one drawing per floor), "" = none.</summary>
        public string FloorName;
        readonly TextBox txtFloor;

        public ImportPlaceDialog(DxfZoneFile f, string outUnit, List<LevelBand> levels, Theme theme, string floor = null)
            : base("Place " + f.Zones.Count + " imported zones", "Place zones", theme)
        {
            this.levels = levels;
            this.outUnit = outUnit;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Body.Controls.Add(new Label
            {
                Text = Path.GetFileName(f.File) + ": " + f.Zones.Count + " closed outlines (" + f.Texts + " texts used as names" +
                       (f.Skipped > 0 ? ", " + f.Skipped + " open / other shapes skipped" : "") + ").\n" +
                       "The drawing must be in the reported coordinate system (the same as the exported points: shared coordinates / calibration).",
                AutoSize = true, MaximumSize = new Size(460, 0), Margin = new Padding(0, 0, 0, 8)
            });

            FlowLayoutPanel ur = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 8) };
            ur.Controls.Add(new Label { Text = "Drawing units", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
            cmbUnits = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
            foreach (string u in new[] { "Meters", "Millimeters", "Centimeters", "Feet", "Inches" }) cmbUnits.Items.Add(u);
            string declared = f.DeclaredUnit;
            cmbUnits.SelectedItem = declared ?? (cmbUnits.Items.Contains(outUnit) ? outUnit : "Meters");
            ur.Controls.Add(cmbUnits);
            ur.Controls.Add(new Label { Text = declared != null ? "(from the DXF)" : "(the DXF does not say; reported units assumed)", AutoSize = true, Margin = new Padding(8, 6, 0, 0) });
            Body.Controls.Add(ur);

            double zmin = f.Zones.Count == 0 ? 0 : f.Zones.Min(z => z.Z), zmax = f.Zones.Count == 0 ? 0 : f.Zones.Max(z => z.Z);
            Body.Controls.Add(new Label { Text = "Height of the zones on the model", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 4, 0, 2) });
            FlowLayoutPanel g = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            rbDrawing = new RadioButton { Text = "Drawing elevation (each outline keeps its own Z: " + zmin.ToString("0.###", ci) + (zmax > zmin ? " … " + zmax.ToString("0.###", ci) : "") + ")", AutoSize = true };
            rbHighest = new RadioButton { Text = "Highest elevation in the drawing (all at Z " + zmax.ToString("0.###", ci) + ")", AutoSize = true };
            FlowLayoutPanel er = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            rbElev = new RadioButton { Text = "Elevation", AutoSize = true, Margin = new Padding(3, 5, 6, 2) };
            txtZ = new TextBox { Width = 90, Text = "0", BackColor = T.Surface, ForeColor = T.Text };
            er.Controls.Add(rbElev); er.Controls.Add(txtZ); er.Controls.Add(new Label { Text = outUnit + " (reported system)", AutoSize = true, Margin = new Padding(6, 6, 0, 0) });
            FlowLayoutPanel fr = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            rbFloor = new RadioButton { Text = "On floor (level)", AutoSize = true, Margin = new Padding(3, 5, 6, 2), Enabled = levels.Count > 0 };
            cmbLevel = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230, Enabled = levels.Count > 0 };
            foreach (LevelBand b in levels)
                cmbLevel.Items.Add(b.Name + "   (" + SpotterState.Out(new V3(0, 0, b.Elevation)).Z.ToString("0.###", ci) + ")");
            if (levels.Count > 0) cmbLevel.SelectedIndex = 0;
            fr.Controls.Add(rbFloor); fr.Controls.Add(cmbLevel);
            g.Controls.Add(rbDrawing); g.Controls.Add(rbHighest); g.Controls.Add(er); g.Controls.Add(fr);
            // radios in different panels: keep them exclusive by hand
            RadioButton[] all = { rbDrawing, rbHighest, rbElev, rbFloor };
            foreach (RadioButton rb in all)
            {
                RadioButton me = rb;
                me.CheckedChanged += delegate { if (me.Checked) foreach (RadioButton o in all) if (o != me) o.Checked = false; };
            }
            if (levels.Count > 0) rbFloor.Checked = true; else rbDrawing.Checked = true;
            Body.Controls.Add(g);
            Body.Controls.Add(Note("On floor: the zones sit on that level and the take-off is offered for that floor only. " +
                                   "The height only matters for drawing the zones and for floor / height filters; the plan outline decides what is inside."));

            // one drawing per floor: the floor these outlines belong to (used by "Floors between the zones")
            FlowLayoutPanel fl = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            fl.Controls.Add(new Label { Text = "Floor of these zones", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 6, 8, 0) });
            string def = floor ?? (string.IsNullOrEmpty(f.File) ? "" : Path.GetFileNameWithoutExtension(f.File));
            txtFloor = new TextBox { Width = 200, Text = def, BackColor = T.Surface, ForeColor = T.Text };
            fl.Controls.Add(txtFloor);
            Body.Controls.Add(fl);
            Body.Controls.Add(Note("One drawing per floor: name the floor (e.g. GF, Level 01). With \"Floors between the zones\" each floor's zones count " +
                                   "from their Z up to the next floor's Z, and the take-off Floor column shows this name. Leave empty if not used."));
            bool typed = floor != null;
            txtFloor.TextChanged += delegate { if (txtFloor.Focused) typed = true; };
            cmbLevel.SelectedIndexChanged += delegate { if (!typed && rbFloor.Checked && cmbLevel.SelectedIndex >= 0) txtFloor.Text = levels[cmbLevel.SelectedIndex].Name; };
            rbFloor.CheckedChanged += delegate { if (!typed && rbFloor.Checked && cmbLevel.SelectedIndex >= 0) txtFloor.Text = levels[cmbLevel.SelectedIndex].Name; };
        }

        protected override bool Validate()
        {
            string u = cmbUnits.SelectedItem as string ?? "Meters";
            double a = SpotterState.MetersPer(u), b = SpotterState.MetersPer(outUnit);
            UnitScale = a > 0 && b > 0 ? a / b : 1;
            Mode = rbHighest.Checked ? Place.Highest : rbElev.Checked ? Place.Elevation : rbFloor.Checked ? Place.Floor : Place.Drawing;
            if (Mode == Place.Elevation && !double.TryParse(txtZ.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out Z))
            {
                MessageBox.Show("Elevation must be a number.", "Import zones");
                return false;
            }
            if (Mode == Place.Floor)
            {
                if (cmbLevel.SelectedIndex < 0) { MessageBox.Show("Choose a floor.", "Import zones"); return false; }
                Level = levels[cmbLevel.SelectedIndex];
            }
            FloorName = txtFloor.Text.Trim();
            return true;
        }
    }

    /// <summary>Zone finished: name it and choose which elements belong to it.</summary>
    class ZoneDialog : ThemedDialog
    {
        readonly TextBox txtName, txtZMin, txtZMax;
        readonly CheckBox cbHidden, cbPerLevel, cbPrecise;
        readonly RadioButton rbCenter, rbAny, rbSplit, rbAllLevels, rbLevels, rbHeight;
        readonly CheckedListBox lstLevels;
        readonly List<LevelBand> levels;
        public string ZoneName;
        public bool UseZ, AnyPart, SkipHidden, Split, PerLevel;
        /// <summary>Imported: floors between the zones (each zone from its Z up to the next floor zone's Z).</summary>
        public bool Stacked, StackBelow, StackAbove, StackTop;
        readonly RadioButton rbStack, rbZBottom, rbZTop;
        readonly CheckBox cbBelow, cbAbove;
        public double ZMin, ZMax;   // output units
        /// <summary>Ticked floors, null = all levels.</summary>
        public List<LevelBand> Levels;

        public ZoneDialog(int vertices, string suggested, double zMin, double zMax, string units, List<LevelBand> levels, Theme theme,
                          bool batch = false, string preLevel = null, bool preStack = false)
            : base(batch ? "Zone take-off: " + vertices + " imported zones" : "Zone take-off (" + vertices + " corner points)",
                   batch ? "Create zones" : "Create zone", theme)
        {
            FlowLayoutPanel nameRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 8) };
            nameRow.Controls.Add(new Label { Text = "Zone name", AutoSize = true, Margin = new Padding(0, 6, 10, 0) });
            txtName = new TextBox { Width = 260, Text = suggested, BackColor = T.Surface, ForeColor = T.Text };
            nameRow.Controls.Add(txtName);
            Body.Controls.Add(nameRow);
            if (batch) nameRow.Visible = false;   // each imported zone keeps its own name

            Body.Controls.Add(new Label { Text = "Which elements belong to the zone (plan polygon)", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 4, 0, 2) });
            rbCenter = new RadioButton { Text = "Element centre inside the zone (no double counting between zones)", AutoSize = true, Checked = true };
            rbAny = new RadioButton { Text = "Any part of the element touches the zone", AutoSize = true };
            rbSplit = new RadioButton { Text = "Split elements crossing the boundary: count only the part inside", AutoSize = true };
            Body.Controls.Add(rbCenter);
            Body.Controls.Add(rbAny);
            Body.Controls.Add(rbSplit);
            Body.Controls.Add(Note("Split: a wall / slab / pipe running through two zones is shared by its real geometry (e.g. 60% here, 40% in the next zone). " +
                                   "Volume, area and length get that share; a counted item (door, fixture) goes to the zone that holds most of it. " +
                                   "The selection set holds every touching element; the Notes column shows each split %."));
            cbPrecise = new CheckBox { Text = "Precise split by the real geometry (slow: 1-2 s per element on a zone line)", AutoSize = true, Checked = SpotterState.Settings.PreciseSplit, Margin = new Padding(20, 2, 3, 0) };
            Body.Controls.Add(cbPrecise);
            Body.Controls.Add(Note("Off (default): an element on a zone line is split by a sample of its box - exact for straight walls, slabs and pipes, " +
                                   "and fast on a full federated model. On: its triangles are read (L-shaped / curved elements), which can take an hour on a big model."));

            // floors: all, ticked model levels, or a height range (own container = own radio group)
            Body.Controls.Add(new Label { Text = "Floors / levels", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 10, 0, 2) });
            FlowLayoutPanel lv = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            rbAllLevels = new RadioButton { Text = "All levels", AutoSize = true, Checked = true };
            rbLevels = new RadioButton { Text = "Only these floors (model levels):", AutoSize = true, Enabled = levels.Count > 0 };
            lstLevels = new CheckedListBox { Width = 400, Height = Math.Min(150, 20 + 18 * Math.Max(1, levels.Count)), CheckOnClick = true, Enabled = false,
                                             BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(20, 0, 0, 2), IntegralHeight = false };
            this.levels = levels;
            foreach (LevelBand b in levels)
                lstLevels.Items.Add(b.Name + "    (" + SpotterState.Out(new V3(0, 0, b.Elevation)).Z.ToString("0.###", CultureInfo.InvariantCulture) + " " + units + ")");
            cbPerLevel = new CheckBox { Text = "Separate take-off per floor (Zone column = zone / level)", AutoSize = true, Enabled = false, Margin = new Padding(20, 2, 3, 2) };
            rbHeight = new RadioButton { Text = "Height range (" + units + ")", AutoSize = true };
            FlowLayoutPanel zRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(20, 0, 0, 4) };
            zRow.Controls.Add(new Label { Text = "from Z", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
            txtZMin = new TextBox { Width = 90, Text = zMin.ToString("0.###", CultureInfo.InvariantCulture), BackColor = T.Surface, ForeColor = T.Text };
            zRow.Controls.Add(txtZMin);
            zRow.Controls.Add(new Label { Text = "to Z", AutoSize = true, Margin = new Padding(12, 6, 6, 0) });
            txtZMax = new TextBox { Width = 90, Text = zMax.ToString("0.###", CultureInfo.InvariantCulture), BackColor = T.Surface, ForeColor = T.Text };
            zRow.Controls.Add(txtZMax);
            lv.Controls.Add(rbAllLevels);
            lv.Controls.Add(rbLevels);
            lv.Controls.Add(lstLevels);
            lv.Controls.Add(cbPerLevel);
            lv.Controls.Add(rbHeight);
            lv.Controls.Add(zRow);
            rbStack = new RadioButton { Text = "Floors between the zones (one band per floor, from the zones' Z)", AutoSize = true, Visible = batch, Font = new Font("Segoe UI Semibold", 9f) };
            cbBelow = new CheckBox { Text = "The lowest floor also takes what is below it (foundations)", AutoSize = true, Checked = true, Enabled = false, Visible = batch, Margin = new Padding(20, 0, 3, 0) };
            cbAbove = new CheckBox { Text = "The highest floor takes everything above it (else one storey: the height of the floor below it)", AutoSize = true, Checked = true, Enabled = false, Visible = batch, Margin = new Padding(20, 0, 3, 2) };
            lv.Controls.Add(rbStack);
            // the zone Z: bottom (level) or top of its floor (own container = own radio group)
            FlowLayoutPanel zMode = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(20, 0, 0, 2), Visible = batch };
            rbZBottom = new RadioButton { Text = "Zone Z = BOTTOM of its floor (level): the floor goes UP to the next zone's Z", AutoSize = true, Checked = !SpotterState.Settings.StackTop, Enabled = false };
            rbZTop = new RadioButton { Text = "Zone Z = TOP of its floor: the floor takes everything DOWN to the zone below", AutoSize = true, Checked = SpotterState.Settings.StackTop, Enabled = false };
            zMode.Controls.Add(rbZBottom);
            zMode.Controls.Add(rbZTop);
            lv.Controls.Add(zMode);
            lv.Controls.Add(cbBelow);
            lv.Controls.Add(cbAbove);
            Body.Controls.Add(lv);
            if (batch) Body.Controls.Add(Note("Import one drawing per floor (Add). The zones of one floor (Floor column) make ONE band, even at different Z. The cut between two floors is the zone Z, whatever the model levels say; " +
                                              "slabs go to the floor at their top; with \"Split\" a wall / column crossing a floor plane is shared by its height (e.g. 70 % / 30 %), like between zones. " +
                                              "Floors run from the top down to the base: each element is counted once (what an upper floor took is not counted again), and the sets go in " +
                                              "ZZ_Zones / 01 <top floor> / <zone> (+ \"<zone> - cut (shared)\" and \"All zones - <floor>\"). " +
                                              "The model levels are then used as a check (Floors sheet, Level check column)."));
            Body.Controls.Add(Note(levels.Count == 0
                ? "No levels in this model (Navisworks Grids & Levels), so floors can be chosen by height range only."
                : "An element belongs to the floor named by its Revit Level / Base Constraint / Reference Level; elements without one go by height " +
                  "(from their level up to the next level). Elements spanning several floors (columns, shafts) count on their base level."));
            txtZMin.Enabled = txtZMax.Enabled = false;
            EventHandler mode = delegate
            {
                lstLevels.Enabled = cbPerLevel.Enabled = rbLevels.Checked;
                txtZMin.Enabled = txtZMax.Enabled = rbHeight.Checked;
                cbBelow.Enabled = cbAbove.Enabled = rbZBottom.Enabled = rbZTop.Enabled = rbStack.Checked;
            };
            rbStack.CheckedChanged += mode;
            rbAllLevels.CheckedChanged += mode;
            rbLevels.CheckedChanged += mode;
            rbHeight.CheckedChanged += mode;
            int pre = preLevel == null ? -1 : levels.FindIndex(b => b.Name == preLevel);
            if (pre >= 0) { rbLevels.Checked = true; lstLevels.SetItemChecked(pre, true); }
            if (batch && preStack) rbStack.Checked = true;

            cbHidden = new CheckBox { Text = "Skip elements that are hidden in Navisworks", AutoSize = true, Checked = true };
            Body.Controls.Add(cbHidden);
            Body.Controls.Add(Note("Creates selection set \"Zone - <name>\" (folder ZZ_Zones), selects the elements, then runs the CSI take-off."));
            if (levels.Count > 0) Log.Info("levels: " + string.Join(", ", levels.Select(b => b.Name + "=" + b.Elevation.ToString("0.###", CultureInfo.InvariantCulture))));
        }

        protected override bool Validate()
        {
            ZoneName = txtName.Text.Trim();
            if (ZoneName.Length == 0) { MessageBox.Show("Give the zone a name.", "Zone take-off"); txtName.Focus(); return false; }
            UseZ = rbHeight.Checked;
            Stacked = rbStack.Checked;
            StackBelow = cbBelow.Checked;
            StackAbove = cbAbove.Checked;
            StackTop = rbZTop.Checked;
            if (Stacked && SpotterState.Settings.StackTop != StackTop) { SpotterState.Settings.StackTop = StackTop; SpotterState.Settings.Save(); }
            AnyPart = rbAny.Checked || rbSplit.Checked;
            Split = rbSplit.Checked;
            if (SpotterState.Settings.PreciseSplit != cbPrecise.Checked) { SpotterState.Settings.PreciseSplit = cbPrecise.Checked; SpotterState.Settings.Save(); }
            SkipHidden = cbHidden.Checked;
            Levels = null;
            PerLevel = false;
            if (rbLevels.Checked)
            {
                Levels = new List<LevelBand>();
                foreach (int i in lstLevels.CheckedIndices) Levels.Add(levels[i]);
                if (Levels.Count == 0) { MessageBox.Show("Tick at least one floor (level).", "Zone take-off"); return false; }
                PerLevel = cbPerLevel.Checked;
            }
            if (UseZ)
            {
                if (!double.TryParse(txtZMin.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out ZMin) ||
                    !double.TryParse(txtZMax.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out ZMax) || ZMax <= ZMin)
                {
                    MessageBox.Show("Height range: 'to Z' must be a number above 'from Z'.", "Zone take-off");
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>Take-off floors: which rule finds an element's floor, the height rule, the slab rule, the floor map.</summary>
    class FloorOptionsDialog : ThemedDialog
    {
        readonly RadioButton rbLevel, rbHeight;
        readonly ComboBox cmbBasis;
        readonly CheckBox cbSlab, cbTree, cbSplit;
        readonly NumericUpDown nudTol;

        public FloorOptionsDialog(Theme theme) : base("Floor / level options", "Apply", theme)
        {
            SpotterSettings s = SpotterState.Settings;
            Font bold = new Font("Segoe UI Semibold", 9.5f);
            Body.Controls.Add(new Label { Text = "Every element is counted on ONE floor. A floor given by the zone itself (Zone per floor, Divide by floors) always wins; then:", AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 6) });
            rbLevel = new RadioButton { Text = "Level property first (recommended for Revit)", AutoSize = true, Font = bold, Checked = s.FloorPriority != FloorResolver.Priorities[1] };
            Body.Controls.Add(rbLevel);
            Body.Controls.Add(Note("Revit Level / Base Constraint / Reference Level, matched to the model levels (\"Level 02\" = \"LEVEL 2\"), then the model tree level, then the height."));
            rbHeight = new RadioButton { Text = "Height first", AutoSize = true, Font = bold, Checked = s.FloorPriority == FloorResolver.Priorities[1] };
            Body.Controls.Add(rbHeight);
            Body.Controls.Add(Note("The model level band the element sits in. Use it when the Level properties are wrong (e.g. everything hosted on Level 1 with offsets) or for IFC / DWG models."));

            FlowLayoutPanel row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            row.Controls.Add(new Label { Text = "Height uses the element's", AutoSize = true, Margin = new Padding(3, 6, 4, 0) });
            cmbBasis = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90, FlatStyle = FlatStyle.Flat, BackColor = T.Surface, ForeColor = T.Text };
            cmbBasis.Items.AddRange(FloorResolver.Bases);
            cmbBasis.SelectedItem = s.FloorHeightBasis;
            if (cmbBasis.SelectedIndex < 0) cmbBasis.SelectedIndex = 0;
            row.Controls.Add(cmbBasis);
            row.Controls.Add(new Label { Text = "Z", AutoSize = true, Margin = new Padding(4, 6, 0, 0) });
            Body.Controls.Add(row);
            Body.Controls.Add(Note("Centre: walls / columns floor-to-floor. Bottom: MEP and equipment standing on the floor. Top: hanging items counted on the floor above."));

            FlowLayoutPanel row2 = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            cbSlab = new CheckBox { Text = "Slabs belong to the level at their top, within ±", AutoSize = true, Checked = s.FloorSlabRule, Margin = new Padding(3, 5, 2, 0) };
            nudTol = new NumericUpDown { Minimum = 0, Maximum = 2, DecimalPlaces = 2, Increment = 0.05m, Width = 60, Value = (decimal)Math.Max(0, Math.Min(2, s.FloorSlabTol)) };
            row2.Controls.Add(cbSlab); row2.Controls.Add(nudTol);
            row2.Controls.Add(new Label { Text = "m", AutoSize = true, Margin = new Padding(3, 6, 0, 0) });
            Body.Controls.Add(row2);
            Body.Controls.Add(Note("Height rule only: an element at most 1 m high whose top is at a level (a slab of Level 2 has its centre just below Level 2)."));

            cbTree = new CheckBox { Text = "Use the level / storey of the model tree", AutoSize = true, Checked = s.FloorUseTree };
            Body.Controls.Add(cbTree);
            Body.Controls.Add(Note("Revit: file › level › category…; IFC: building storey. Used when the element has no level property."));
            cbSplit = new CheckBox { Text = "Take-off: one line per zone AND floor", AutoSize = true, Checked = s.SplitItemsByFloor, Font = bold };
            Body.Controls.Add(cbSplit);
            Body.Controls.Add(Note("Unticked: one line per zone; the Floor column reads \"Mixed (n floors)\" (the By floor sheet still splits)."));

            Button map = new Button { Text = "Floor map…", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(3, 4, 3, 0) };
            map.FlatAppearance.BorderColor = T.Border;
            map.Click += delegate
            {
                try { System.Diagnostics.Process.Start(FloorResolver.EnsureMapFile()); }
                catch (Exception ex) { MessageBox.Show(FloorResolver.MapFile + "\n\n" + ex.Message, "Floor map"); }
            };
            Body.Controls.Add(map);
            Body.Controls.Add(Note("floor_map.csv: rename / merge level names before matching (e.g. SL-02* → Level 02, *Ground* → Ground Floor) and set the floor order. Save it, then Apply."));
        }

        protected override bool Validate()
        {
            SpotterSettings s = SpotterState.Settings;
            s.FloorPriority = rbHeight.Checked ? FloorResolver.Priorities[1] : FloorResolver.Priorities[0];
            s.FloorHeightBasis = (cmbBasis.SelectedItem as string) ?? "Centre";
            s.FloorSlabRule = cbSlab.Checked;
            s.FloorSlabTol = (double)nudTol.Value;
            s.FloorUseTree = cbTree.Checked;
            s.SplitItemsByFloor = cbSplit.Checked;
            s.Save();
            return true;
        }
    }

    /// <summary>Take-off Excel: how much element detail goes in (the Elements sheet is most of the file), and the division sheets.</summary>
    class ExportOptionsDialog : ThemedDialog
    {
        readonly RadioButton rbFull, rbCompact, rbCsv, rbNone;
        readonly CheckBox cbDiv;

        public ExportOptionsDialog(int elements, int items, Theme theme) : base("Export Excel: what goes in", "Choose file…", theme)
        {
            SpotterSettings s = SpotterState.Settings;
            Font bold = new Font("Segoe UI Semibold", 9.5f);
            Body.Controls.Add(new Label { Text = elements.ToString("N0", CultureInfo.InvariantCulture) + " elements, " + items.ToString("N0", CultureInfo.InvariantCulture) +
                                                 " take-off lines. The Elements sheet (one row per element / part) is most of the file.", AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 0, 0, 6) });
            rbFull = new RadioButton { Text = "Elements sheet: full (with the raw property values)", AutoSize = true, Font = bold, Checked = s.ExportElements == "Full" };
            rbCompact = new RadioButton { Text = "Elements sheet: compact (recommended)", AutoSize = true, Font = bold, Checked = s.ExportElements == "Compact" };
            rbCsv = new RadioButton { Text = "Elements in a separate CSV file (lightest workbook)", AutoSize = true, Font = bold, Checked = s.ExportElements == "CSV" };
            rbNone = new RadioButton { Text = "No element detail", AutoSize = true, Font = bold, Checked = s.ExportElements == "None" };
            if (!rbFull.Checked && !rbCsv.Checked && !rbNone.Checked) rbCompact.Checked = true;
            Body.Controls.Add(rbFull);
            Body.Controls.Add(Note("Adds the raw Volume / Area / Length texts (unit check). The heaviest choice."));
            Body.Controls.Add(rbCompact);
            Body.Controls.Add(Note("Every element with zone, floor, split %, quantities and levels; without the raw property texts."));
            Body.Controls.Add(rbCsv);
            Body.Controls.Add(Note("Same columns in <file>_Elements.csv next to the workbook: no Excel row limit, opens fast in Power Query / Power BI. The workbook keeps every summary sheet."));
            Body.Controls.Add(rbNone);
            Body.Controls.Add(Note("Only the take-off, floor, zone and check sheets."));
            cbDiv = new CheckBox { Text = "One sheet per CSI division (a copy of the Take-off lines, split by division)", AutoSize = true, Checked = s.ExportDivisions, Margin = new Padding(3, 8, 3, 0) };
            Body.Controls.Add(cbDiv);
            Body.Controls.Add(Note("Untick for big take-offs: the Take-off sheet has the same lines (filter its CSI Code)."));
        }

        protected override bool Validate()
        {
            SpotterSettings s = SpotterState.Settings;
            s.ExportElements = rbFull.Checked ? "Full" : rbCsv.Checked ? "CSV" : rbNone.Checked ? "None" : "Compact";
            s.ExportDivisions = cbDiv.Checked;
            s.Save();
            return true;
        }
    }

    /// <summary>
    /// Several drawings at once (one per floor): one row per file with its floor name and where it sits:
    /// its own drawing Z, a typed Z, or a model level. Rows are matched to the model levels by file name.
    /// </summary>
    class MultiPlaceDialog : ThemedDialog
    {
        public class Row
        {
            public DxfZoneFile File;
            public string Floor;
            public ImportPlaceDialog.Place Mode;
            public double Z;            // reported units (Typed Z)
            public LevelBand Level;     // Model level
        }

        const string OwnZ = "AutoCAD Z (drawing elevation)", TypedZ = "Typed Z →";
        bool settingZ;   // the dialog itself writes the Z column (not the user)
        readonly DataGridView grid;
        readonly ComboBox cmbUnits;
        readonly List<DxfZoneFile> files;
        readonly List<LevelBand> levels;
        readonly string outUnit;
        readonly List<string> levelItems = new List<string>();
        public List<Row> Rows = new List<Row>();
        public double UnitScale = 1;

        public MultiPlaceDialog(List<DxfZoneFile> files, string outUnit, List<LevelBand> levels, Theme theme)
            : base("Place " + files.Count + " drawings (one per floor)", "Place all", theme)
        {
            this.files = files;
            this.levels = levels;
            this.outUnit = outUnit;
            CultureInfo ci = CultureInfo.InvariantCulture;
            Body.Controls.Add(new Label
            {
                Text = files.Sum(f => f.Zones.Count) + " zones in " + files.Count + " drawings. For each drawing: the floor name, and where its zones sit. " +
                       "The drawings must be in the reported plan coordinates (shared coordinates / calibration).",
                AutoSize = true, MaximumSize = new Size(Themes.FitWidth(760), 0), Margin = new Padding(0, 0, 0, 8)
            });
            FlowLayoutPanel ur = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 6) };
            ur.Controls.Add(new Label { Text = "Drawing units", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
            cmbUnits = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
            cmbUnits.Items.Add(EachOwn);
            foreach (string u in new[] { "Meters", "Millimeters", "Centimeters", "Feet", "Inches" }) cmbUnits.Items.Add(u);
            cmbUnits.SelectedItem = EachOwn;
            ur.Controls.Add(cmbUnits);
            string units = string.Join(", ", files.GroupBy(f => f.DeclaredUnit ?? outUnit).Select(g => g.Key + " " + g.Count()));
            ur.Controls.Add(new Label { Text = "(" + units + ", after the units check)", AutoSize = true, Margin = new Padding(8, 6, 0, 0) });
            Button auto = new Button { Text = "Match levels by file name", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(20, 0, 0, 0) };
            auto.FlatAppearance.BorderColor = T.Border;
            ur.Controls.Add(auto);
            Body.Controls.Add(ur);

            grid = new DataGridView
            {
                Width = Themes.FitWidth(760), Height = Math.Min(420, 34 + 26 * Math.Max(3, files.Count)), AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                RowHeadersVisible = false, EditMode = DataGridViewEditMode.EditOnEnter, SelectionMode = DataGridViewSelectionMode.CellSelect,
                BackgroundColor = T.Surface, GridColor = T.Border, BorderStyle = BorderStyle.FixedSingle, EnableHeadersVisualStyles = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            grid.DefaultCellStyle.BackColor = T.Surface; grid.DefaultCellStyle.ForeColor = T.Text;
            grid.DefaultCellStyle.SelectionBackColor = T.Accent; grid.DefaultCellStyle.SelectionForeColor = T.AccentText;
            grid.ColumnHeadersDefaultCellStyle.BackColor = T.HeaderBg; grid.ColumnHeadersDefaultCellStyle.ForeColor = T.HeaderText;
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Drawing", ReadOnly = true, FillWeight = 150 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Zones", ReadOnly = true, FillWeight = 45 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Floor name", FillWeight = 110 });
            DataGridViewComboBoxColumn at = new DataGridViewComboBoxColumn { HeaderText = "Place at", FillWeight = 170, FlatStyle = FlatStyle.Flat };
            at.Items.Add(OwnZ);
            at.Items.Add(TypedZ);
            foreach (LevelBand b in levels)
            {
                string it = "Level: " + b.Name + "   (" + SpotterState.Out(new V3(0, 0, b.Elevation)).Z.ToString("0.###", ci) + ")";
                levelItems.Add(it);
                at.Items.Add(it);
            }
            grid.Columns.Add(at);
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Z (edit)", FillWeight = 60 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "AutoCAD Z", ReadOnly = true, FillWeight = 85 });
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.Columns[5].DefaultCellStyle.ForeColor = T.Muted;
            settingZ = true;
            foreach (DxfZoneFile f in files)
                grid.Rows.Add(Path.GetFileName(f.File), f.Zones.Count, Path.GetFileNameWithoutExtension(f.File), OwnZ, "", "");
            settingZ = false;
            RefreshAutocadZ();
            grid.CellValueChanged += delegate(object o, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex < 0 || settingZ) return;
                DataGridViewRow gr = grid.Rows[e.RowIndex];
                if (e.ColumnIndex == 3)
                {
                    string v = gr.Cells[3].Value as string;
                    int li = levelItems.IndexOf(v);
                    settingZ = true;
                    if (li >= 0) gr.Cells[4].Value = SpotterState.Out(new V3(0, 0, levels[li].Elevation)).Z.ToString("0.###", ci);
                    else if (v == OwnZ) gr.Cells[4].Value = OwnZText(files[e.RowIndex]);
                    settingZ = false;
                }
                else if (e.ColumnIndex == 4)
                {
                    // the user typed a Z: that height is used (Typed Z)
                    settingZ = true;
                    gr.Cells[3].Value = TypedZ;
                    settingZ = false;
                }
            };
            cmbUnits.SelectedIndexChanged += delegate { RefreshAutocadZ(); };
            Button useCad = new Button { Text = "Use AutoCAD Z for all", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(8, 0, 0, 0) };
            useCad.FlatAppearance.BorderColor = T.Border;
            useCad.Click += delegate
            {
                grid.EndEdit();
                settingZ = true;
                foreach (DataGridViewRow gr in grid.Rows) gr.Cells[3].Value = OwnZ;
                settingZ = false;
                RefreshAutocadZ();
            };
            ur.Controls.Add(useCad);
            grid.CurrentCellDirtyStateChanged += delegate { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewComboBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.DataError += delegate(object o, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; };
            Body.Controls.Add(grid);
            Body.Controls.Add(Note("Place at: the AutoCAD Z (the polylines' elevation in the drawing; each zone keeps its own when they differ), " +
                                   "a typed Z (type it in the Z column: the row switches to Typed Z), or a model level (its elevation). " +
                                   "Floor name = the Floor column of the take-off. Then Run on ticked zones › Floors between the zones: " +
                                   "each floor counts from its Z up to the next floor's Z."));
            auto.Click += delegate { MatchLevels(true); };
            if (levels.Count > 0) MatchLevels(false);
        }

        const string EachOwn = "Each drawing's own units";

        /// <summary>Drawing units -> reported units for one drawing: its own (checked) units, or the units picked for all.</summary>
        public double ScaleOf(DxfZoneFile f)
        {
            string u = cmbUnits.SelectedItem as string ?? EachOwn;
            if (u == EachOwn) u = f.DeclaredUnit ?? outUnit ?? "Meters";
            double a = SpotterState.MetersPer(u), b = SpotterState.MetersPer(outUnit);
            return a > 0 && b > 0 ? a / b : 1;
        }

        /// <summary>Elevations of a drawing's outlines in reported units: lowest, highest.</summary>
        double[] CadZ(DxfZoneFile f)
        {
            if (f.Zones.Count == 0) return new double[] { 0, 0 };
            double s = ScaleOf(f);
            return new[] { f.Zones.Min(z => z.Z) * s, f.Zones.Max(z => z.Z) * s };
        }

        string OwnZText(DxfZoneFile f)
        {
            return CadZ(f)[0].ToString("0.###", CultureInfo.InvariantCulture);
        }

        /// <summary>AutoCAD elevation column (all rows) and the Z of the rows placed at their AutoCAD Z.</summary>
        void RefreshAutocadZ()
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            settingZ = true;
            for (int r = 0; r < files.Count && r < grid.Rows.Count; r++)
            {
                double[] z = CadZ(files[r]);
                bool same = Math.Abs(z[1] - z[0]) < 1e-6;
                grid.Rows[r].Cells[5].Value = same ? z[0].ToString("0.###", ci) : z[0].ToString("0.###", ci) + " … " + z[1].ToString("0.###", ci);
                if ((grid.Rows[r].Cells[3].Value as string ?? OwnZ) == OwnZ) grid.Rows[r].Cells[4].Value = z[0].ToString("0.###", ci);
            }
            settingZ = false;
        }

        /// <summary>A model level whose name is in the file name ("…_Level 02.dwg", "L2.dwg"), or the one with the same number.</summary>
        void MatchLevels(bool tell)
        {
            int n = 0;
            for (int r = 0; r < files.Count; r++)
            {
                string fn = FloorResolver.Norm(Path.GetFileNameWithoutExtension(files[r].File));
                LevelBand hit = levels.Where(b => { string ln = FloorResolver.Norm(b.Name); return ln.Length >= 2 && fn.Contains(ln); })
                                      .OrderByDescending(b => FloorResolver.Norm(b.Name).Length).FirstOrDefault();
                if (hit == null)
                {
                    string num = FirstNumber(fn);
                    if (num != null)
                    {
                        List<LevelBand> same = levels.Where(b => FirstNumber(FloorResolver.Norm(b.Name)) == num).ToList();
                        // "L01" -> "Level 01", not "B1": the letter just before the number must agree
                        if (same.Count > 1)
                        {
                            char lf = LetterBefore(fn);
                            same = same.Where(b => { string ln = FloorResolver.Norm(b.Name); return ln.Length > 0 && (LetterBefore(ln) == lf || ln[0] == lf); }).ToList();
                        }
                        if (same.Count == 1) hit = same[0];
                    }
                }
                if (hit == null && (fn.Contains("ground") || fn.StartsWith("gf") || fn.EndsWith("gf")))
                    hit = levels.FirstOrDefault(b => { string ln = FloorResolver.Norm(b.Name); return ln.Contains("ground") || ln == "gf" || ln.StartsWith("gf"); });
                if (hit == null) continue;
                grid.Rows[r].Cells[3].Value = levelItems[levels.IndexOf(hit)];
                grid.Rows[r].Cells[2].Value = hit.Name;
                n++;
            }
            if (tell) MessageBox.Show(n + " of " + files.Count + " drawings matched to a model level by their file name.", "Place drawings");
        }

        static char LetterBefore(string s)
        {
            Match m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"([a-z]+)\d");
            return m.Success ? m.Groups[1].Value[m.Groups[1].Value.Length - 1] : '\0';
        }

        static string FirstNumber(string s)
        {
            Match m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"\d+");
            return m.Success ? m.Value.TrimStart('0').PadLeft(1, '0') : null;
        }

        protected override bool Validate()
        {
            grid.EndEdit();
            UnitScale = files.Count > 0 ? ScaleOf(files[0]) : 1;
            Rows.Clear();
            for (int r = 0; r < files.Count; r++)
            {
                DataGridViewRow gr = grid.Rows[r];
                string at = gr.Cells[3].Value as string ?? OwnZ;
                Row row = new Row { File = files[r], Floor = Convert.ToString(gr.Cells[2].Value).Trim(), Mode = ImportPlaceDialog.Place.Drawing };
                int li = levelItems.IndexOf(at);
                if (li >= 0) { row.Mode = ImportPlaceDialog.Place.Floor; row.Level = levels[li]; }
                else if (at == TypedZ)
                {
                    row.Mode = ImportPlaceDialog.Place.Elevation;
                    if (!double.TryParse(Convert.ToString(gr.Cells[4].Value).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out row.Z))
                    {
                        MessageBox.Show("Z of " + gr.Cells[0].Value + " must be a number.", "Place drawings");
                        return false;
                    }
                }
                Rows.Add(row);
            }
            var dup = Rows.Where(x => x.Floor.Length > 0).GroupBy(x => x.Floor, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (dup != null && MessageBox.Show("Floor '" + dup.Key + "' is given to " + dup.Count() + " drawings. Their zones will be one floor. Continue?", "Place drawings",
                                               MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return false;
            return true;
        }
    }
}
