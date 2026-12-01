using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace PointSpotter
{
    /// <summary>
    /// "Markup" tab: texts, revision clouds and multi-leaders on the model (colour, size, line width, live preview on the selected one),
    /// a list with Show / Hide per annotation, and Print view (preview + print / save image of the current view with its annotations).
    /// </summary>
    public class MarkupView : UserControl
    {
        readonly Func<Theme> theme;
        readonly ToolTip tips;
        readonly DataGridView grid;
        readonly Label hint;
        readonly Button colorBtn;
        Button btnLeader, btnMove;
        readonly NumericUpDown nudSize, nudWidth;
        readonly CheckBox cbPreview, cbHideAll, cbOnlySel, cbArrows;
        bool filling;

        public MarkupView(Func<Theme> currentTheme, ToolTip toolTip)
        {
            theme = currentTheme;
            tips = toolTip;
            Dock = DockStyle.Fill;

            FlowLayoutPanel top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(6, 4, 6, 2) };
            top.Controls.Add(new Label { Text = "Annotate the model", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(3, 2, 3, 2) });
            FlowLayoutPanel tools = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            tools.Controls.Add(Btn("T  Text", "Click a point on the model, then type the text", delegate { Start("Text"); }, "primary"));
            tools.Controls.Add(Btn("☁  Cloud", "Click the corners around an area, Enter = close the revision cloud", delegate { Start("Cloud"); }, "primary"));
            btnLeader = Btn("↗  Multi-leader", "Stays on: draw leaders one after another. Press again or Esc to stop. Click the arrow tip, then where the text goes (Ctrl+click = one more arrow tip)",
                            delegate { ToggleLeader(); }, "primary");
            tools.Controls.Add(btnLeader);
            tools.Controls.Add(Btn("Finish (Enter)", "End the cloud / leader being placed", delegate { Markups.Finish(); if (!Markups.Capturing) PickTool.Stop(); }, null));
            tools.Controls.Add(Btn("Cancel (Esc)", "Drop the one being placed", delegate { Markups.Cancel(); PickTool.Stop(); }, null));
            top.Controls.Add(tools);
            hint = new Label { AutoSize = true, MaximumSize = new Size(700, 0), Margin = new Padding(3, 2, 3, 4), Text = "Pick a tool, then click on the model (snaps like the points; Shift = no snap)." };
            top.Controls.Add(hint);

            // style of the next one (and of the selected one, with Preview)
            FlowLayoutPanel style = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            style.Controls.Add(new Label { Text = "Colour", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
            colorBtn = new Button { Width = 44, Height = 24, FlatStyle = FlatStyle.Flat, Margin = new Padding(3, 4, 10, 3), Tag = "swatch" };
            colorBtn.Click += delegate { PickColour(); };
            style.Controls.Add(colorBtn);
            style.Controls.Add(new Label { Text = "Size", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
            nudSize = new NumericUpDown { Minimum = 8, Maximum = 96, Value = Markups.NewSize, Width = 54, Margin = new Padding(3, 4, 10, 3) };
            nudSize.ValueChanged += delegate { Markups.NewSize = (int)nudSize.Value; ApplyPreview(); };
            style.Controls.Add(nudSize);
            style.Controls.Add(new Label { Text = "Line width", AutoSize = true, Margin = new Padding(3, 7, 3, 0) });
            nudWidth = new NumericUpDown { Minimum = 1, Maximum = 12, DecimalPlaces = 1, Increment = 0.5m, Value = (decimal)Markups.NewWidth, Width = 54, Margin = new Padding(3, 4, 10, 3) };
            nudWidth.ValueChanged += delegate { Markups.NewWidth = (double)nudWidth.Value; ApplyPreview(); };
            style.Controls.Add(nudWidth);
            cbPreview = new CheckBox { Text = "Preview on the selected one", AutoSize = true, Checked = true, Margin = new Padding(3, 6, 3, 0) };
            if (tips != null) tips.SetToolTip(cbPreview, "On: colour / size / line width changes show at once on the annotation selected in the list");
            style.Controls.Add(cbPreview);
            top.Controls.Add(style);

            // visibility
            FlowLayoutPanel vis = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            vis.Controls.Add(new Label { Text = "Visibility", AutoSize = true, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(3, 7, 6, 0) });
            vis.Controls.Add(Btn("Show all", "Tick Show on every annotation", delegate { SetAll(true); }, null));
            vis.Controls.Add(Btn("Hide all", "Untick Show on every annotation", delegate { SetAll(false); }, null));
            cbHideAll = new CheckBox { Text = "Hide annotations", AutoSize = true, Margin = new Padding(6, 6, 3, 0) };
            cbHideAll.CheckedChanged += delegate { Markups.HideAll = cbHideAll.Checked; SpotterState.Redraw(); };
            cbOnlySel = new CheckBox { Text = "Selected only", AutoSize = true, Margin = new Padding(6, 6, 3, 0) };
            cbOnlySel.CheckedChanged += delegate { Markups.OnlySelected = cbOnlySel.Checked; SpotterState.Redraw(); };
            vis.Controls.Add(cbHideAll);
            vis.Controls.Add(cbOnlySel);
            vis.Controls.Add(Btn("Delete", "Delete the selected annotations", delegate { DeleteSel(); }, "danger"));
            top.Controls.Add(vis);

            // on the view: move / send to view
            FlowLayoutPanel onView = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            onView.Controls.Add(new Label { Text = "On the view", AutoSize = true, Font = new Font("Segoe UI Semibold", 9f), Margin = new Padding(3, 7, 6, 0) });
            onView.Controls.Add(Btn("Send to view", "The camera goes to the selected annotation (double-click a row does the same)", delegate { Markup m = Selected().FirstOrDefault(); if (m != null) Markups.Frame(m); }, "primary"));
            btnMove = Btn("Move", "Stays on: click the new position as often as you like, the annotation follows. Press again or Esc to stop", delegate { MoveSel(); }, null);
            btnMove.Enabled = false;   // enabled while an annotation is selected in the list
            onView.Controls.Add(btnMove);
            cbArrows = new CheckBox { Text = "with arrows (leader)", AutoSize = true, Margin = new Padding(6, 6, 3, 0) };
            onView.Controls.Add(cbArrows);
            top.Controls.Add(onView);

            grid = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None,
                EnableHeadersVisualStyles = false, CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal
            };
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Show", FillWeight = 34 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "No.", FillWeight = 30, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Type", FillWeight = 60, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Text (editable)", FillWeight = 200 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Colour", FillWeight = 40, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Size", FillWeight = 34, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Points", FillWeight = 36, ReadOnly = true });
            grid.CurrentCellDirtyStateChanged += delegate { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.CellValueChanged += OnCellChanged;
            grid.CellDoubleClick += delegate(object o, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0 && e.ColumnIndex != 3) { Markup m = grid.Rows[e.RowIndex].Tag as Markup; if (m != null) Markups.Frame(m); } };
            grid.SelectionChanged += delegate
            {
                if (filling) return;
                Markup m = Selected().FirstOrDefault();
                Markups.SelectedId = m == null ? -1 : m.Id;
                if (m != null)
                {
                    // the style boxes show the selected one
                    filling = true;
                    Markups.NewColor = m.Color; nudSize.Value = Math.Max(8, Math.Min(96, m.Size)); nudWidth.Value = (decimal)Math.Max(1, Math.Min(12, m.Width));
                    PaintColour();
                    filling = false;
                }
                btnMove.Enabled = m != null || (Markups.Capturing && Markups.CaptureKind == "Move");
                SpotterState.Redraw();
            };
            if (tips != null) tips.SetToolTip(grid, "Show = visible on the model · edit the text in place · select a row to restyle it (Preview) or Delete");
            Panel gridHost = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 2, 8, 2) };
            gridHost.Controls.Add(grid);

            FlowLayoutPanel bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(6, 4, 6, 4), FlowDirection = FlowDirection.RightToLeft };
            Button print = Btn("Print / PDF views…", "Print or save as PDF the current view and / or saved viewpoints, with the annotations (one page per view)", delegate { PrintViews(); }, "primary");
            print.Font = new Font("Segoe UI Semibold", 9.5f);
            bottom.Controls.Add(print);
            bottom.Controls.Add(Btn("Save image…", "Save the current view with its annotations in the chosen type and resolution", delegate { SaveImage(); }, null));
            bottom.Controls.Add(Btn("Copy view", "Copy the current view with its annotations to the clipboard (paste in mail / Word / WhatsApp…)", delegate { CopyView(); }, null));
            foreach (ComboBox cb in ImgOptions(tips)) bottom.Controls.Add(cb);   // image type + DPI (right-to-left flow: they sit left of the buttons)

            Controls.Add(gridHost);
            Controls.Add(top);
            Controls.Add(bottom);

            Markups.AskText = AskText;
            Markups.Changed += delegate { if (IsHandleCreated) BeginInvoke(new Action(Refill)); };
            VisibleChanged += delegate { if (Visible) { Markups.EnsureLoaded(); Refill(); } };
            PaintColour();
        }

        Button Btn(string text, string tip, EventHandler click, string role)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(3), Padding = new Padding(6, 1, 6, 1), Cursor = Cursors.Hand, Tag = role };
            b.Click += click;
            if (tips != null) tips.SetToolTip(b, tip);
            return b;
        }

        public void ApplyTheme(Theme t)
        {
            if (t == null) return;
            grid.BackgroundColor = t.Surface;
            grid.GridColor = t.Border;
            grid.DefaultCellStyle.BackColor = t.Surface;
            grid.DefaultCellStyle.ForeColor = t.Text;
            grid.DefaultCellStyle.SelectionBackColor = t.Surface2;
            grid.DefaultCellStyle.SelectionForeColor = t.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor = t.HeaderBg;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = t.HeaderText;
            hint.ForeColor = t.Muted;
            PaintColour();
        }

        // ------------------------------------------------------------------ placing

        void Start(string kind)
        {
            if (Markups.Capturing) Markups.Cancel();
            Markups.EnsureLoaded();
            Markups.Begin(kind);
            if (!SpotterState.Picking) PickTool.Start();
            else { PickTool.Stop(); PickTool.Start(); }
            hint.Text = Markups.Hint;
        }

        string AskText(string kind, string current)
        {
            using (MarkupTextDialog d = new MarkupTextDialog(kind == "Leader" ? "Multi-leader text" : "Annotation text", current, theme != null ? theme() : null))
                return d.ShowDialog(FindForm()) == DialogResult.OK ? d.Value : null;
        }

        // ------------------------------------------------------------------ list

        void Refill()
        {
            filling = true;
            int keep = Markups.SelectedId;
            grid.Rows.Clear();
            foreach (Markup m in Markups.Items)
            {
                int r = grid.Rows.Add(m.Visible, m.Id, m.Kind == "Leader" ? "Multi-leader" : m.Kind, (m.Text ?? "").Replace("\r", "").Replace("\n", " | "), "", m.Size, m.Points.Count);
                grid.Rows[r].Tag = m;
                try { grid.Rows[r].Cells[4].Style.BackColor = ColorTranslator.FromHtml(m.Color); } catch { }
                if (m.Id == keep) grid.Rows[r].Selected = true;
            }
            hint.Text = Markups.Capturing ? Markups.Hint + (Markups.Pending.Count > 0 ? "   (" + Markups.Pending.Count + " point" + (Markups.Pending.Count == 1 ? "" : "s") + ")" : "")
                                          : Markups.Items.Count + " annotation(s) on this model. Pick a tool, then click on the model (Shift = no snap).";
            PaintToggles();
            filling = false;
        }

        List<Markup> Selected()
        {
            return grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag as Markup).Where(m => m != null).ToList();
        }

        void OnCellChanged(object s, DataGridViewCellEventArgs e)
        {
            if (filling || e.RowIndex < 0) return;
            Markup m = grid.Rows[e.RowIndex].Tag as Markup;
            if (m == null) return;
            if (e.ColumnIndex == 0) m.Visible = grid.Rows[e.RowIndex].Cells[0].Value is bool && (bool)grid.Rows[e.RowIndex].Cells[0].Value;
            else if (e.ColumnIndex == 3) m.Text = Convert.ToString(grid.Rows[e.RowIndex].Cells[3].Value).Replace(" | ", "\n");   // " | " = a new line
            Markups.Save();
            SpotterState.Redraw();
        }

        void SetAll(bool on)
        {
            foreach (Markup m in Markups.Items) m.Visible = on;
            Markups.Save();
            Markups.Raise();
        }

        void DeleteSel()
        {
            List<Markup> sel = Selected();
            if (sel.Count == 0) { MessageBox.Show("Select the annotations to delete in the list.", "Markup"); return; }
            Markups.Remove(sel.Select(m => m.Id));
        }

        // ------------------------------------------------------------------ style + preview

        void PickColour()
        {
            using (ColorDialog d = new ColorDialog { FullOpen = true })
            {
                try { d.Color = ColorTranslator.FromHtml(Markups.NewColor); } catch { }
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                Markups.NewColor = "#" + d.Color.R.ToString("X2") + d.Color.G.ToString("X2") + d.Color.B.ToString("X2");
                PaintColour();
                ApplyPreview();
            }
        }

        void PaintColour()
        {
            try { colorBtn.BackColor = ColorTranslator.FromHtml(Markups.NewColor); colorBtn.FlatAppearance.BorderColor = System.Drawing.Color.Gray; } catch { }
        }

        /// <summary>Preview: the style boxes restyle the selected annotation at once.</summary>
        void ApplyPreview()
        {
            if (filling || !cbPreview.Checked) return;
            List<Markup> sel = Selected();
            if (sel.Count == 0) return;
            foreach (Markup m in sel) { m.Color = Markups.NewColor; m.Size = Markups.NewSize; m.Width = Markups.NewWidth; }
            Markups.Save();
            Markups.Raise();
        }

        // ------------------------------------------------------------------ print / image

        Bitmap Render()
        {
            Document doc = NavisApp.ActiveDocument;
            if (doc == null || doc.ActiveView == null) return null;
            int w = Math.Max(800, doc.ActiveView.Width * 2), h = Math.Max(450, doc.ActiveView.Height * 2);
            return RenderAt(doc.ActiveView, w, h);
        }

        /// <summary>The view at the chosen resolution: pixels scale with the DPI setting (96 = screen, 300 = print), capped at 7680 px.</summary>
        internal static Bitmap RenderAt(Autodesk.Navisworks.Api.View view, int w, int h)
        {
            int dpi = Math.Max(96, Math.Min(600, SpotterState.Settings.ImageDpi));
            double k = Math.Min(1.0, 3200.0 / Math.Max(w, h)) * dpi / 96.0;
            k = Math.Min(k, 7680.0 / Math.Max(w, h));
            Bitmap b = Snap(view, (int)(w * k), (int)(h * k));
            if (b != null) try { b.SetResolution(dpi, dpi); } catch { }
            return b;
        }

        internal static readonly string[] ImgFormats = { "PNG", "JPEG", "BMP", "TIFF" };
        internal const string ImgFilter = "PNG image (*.png)|*.png|JPEG image (*.jpg)|*.jpg|BMP image (*.bmp)|*.bmp|TIFF image (*.tif)|*.tif";
        internal static string ImgExt(string f) { return f == "JPEG" ? ".jpg" : f == "BMP" ? ".bmp" : f == "TIFF" ? ".tif" : ".png"; }

        /// <summary>Save in the chosen type; JPEG at quality 92.</summary>
        internal static void SaveBitmap(Bitmap b, string file, string format)
        {
            if (format == "JPEG")
            {
                System.Drawing.Imaging.ImageCodecInfo enc = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders()
                    .FirstOrDefault(x => x.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
                if (enc != null)
                    using (System.Drawing.Imaging.EncoderParameters ep = new System.Drawing.Imaging.EncoderParameters(1))
                    {
                        ep.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                        b.Save(file, enc, ep);
                        return;
                    }
            }
            b.Save(file, format == "BMP" ? System.Drawing.Imaging.ImageFormat.Bmp
                        : format == "TIFF" ? System.Drawing.Imaging.ImageFormat.Tiff : System.Drawing.Imaging.ImageFormat.Png);
        }

        /// <summary>"PNG" + "300 DPI" boxes, bound to the settings (shared by Save image and Print / PDF views).</summary>
        internal static ComboBox[] ImgOptions(ToolTip tips)
        {
            ComboBox fmt = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 64, Margin = new Padding(3, 3, 3, 0) };
            fmt.Items.AddRange(ImgFormats);
            fmt.SelectedIndex = Math.Max(0, Array.IndexOf(ImgFormats, SpotterState.Settings.ImageFormat));
            fmt.SelectedIndexChanged += delegate { SpotterState.Settings.ImageFormat = (string)fmt.SelectedItem; SpotterState.Settings.Save(); };
            ComboBox dpi = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 86, Margin = new Padding(3, 3, 3, 0) };
            dpi.Items.AddRange(new object[] { "96 DPI", "150 DPI", "300 DPI", "600 DPI" });
            int cur = SpotterState.Settings.ImageDpi;
            dpi.SelectedIndex = cur >= 600 ? 3 : cur >= 300 ? 2 : cur >= 150 ? 1 : 0;
            dpi.SelectedIndexChanged += delegate
            {
                SpotterState.Settings.ImageDpi = new[] { 96, 150, 300, 600 }[dpi.SelectedIndex];
                SpotterState.Settings.Save();
            };
            if (tips != null)
            {
                tips.SetToolTip(fmt, "Saved image type: PNG (sharp, default), JPEG (small files), BMP, TIFF");
                tips.SetToolTip(dpi, "Image resolution: 96 DPI = screen, 300 DPI = print quality (bigger files). Also used by Print / PDF views");
            }
            return new[] { fmt, dpi };
        }

        /// <summary>View.GenerateImage(style, width, height) - its signature differs between Navisworks versions
        /// (2026 has no 3-argument overload), so it is found at run time: any overload starting with
        /// (ImageGenerationStyle, int, int), the extra parameters get their defaults.</summary>
        public static Bitmap Snap(Autodesk.Navisworks.Api.View view, int w, int h)
        {
            if (view == null) return null;
            System.Reflection.MethodInfo best = null;
            foreach (System.Reflection.MethodInfo mi in view.GetType().GetMethods())
            {
                if (mi.Name != "GenerateImage") continue;
                System.Reflection.ParameterInfo[] ps = mi.GetParameters();
                if (ps.Length < 3 || ps[0].ParameterType != typeof(ImageGenerationStyle) || ps[1].ParameterType != typeof(int) || ps[2].ParameterType != typeof(int)) continue;
                if (best == null || ps.Length < best.GetParameters().Length) best = mi;
            }
            if (best == null) throw new NotSupportedException("This Navisworks version has no View.GenerateImage(style, width, height).");
            System.Reflection.ParameterInfo[] p = best.GetParameters();
            object[] args = new object[p.Length];
            args[0] = ImageGenerationStyle.ScenePlusOverlay; args[1] = w; args[2] = h;
            for (int i = 3; i < p.Length; i++)
            {
                Type t = p[i].ParameterType;
                if (p[i].HasDefaultValue) args[i] = p[i].DefaultValue;
                else if (t == typeof(bool)) args[i] = false;
                else args[i] = t.IsValueType ? Activator.CreateInstance(t) : null;
            }
            object r = best.Invoke(view, args);
            Bitmap b = r as Bitmap;
            if (b == null && r is Image) b = new Bitmap((Image)r);
            return b;
        }

        /// <summary>The multi-leader button is a latch: on = leaders one after the other, off (second press / Esc) = stop.</summary>
        void ToggleLeader()
        {
            if (Markups.Continuous || (Markups.Capturing && Markups.CaptureKind == "Leader"))
            {
                Markups.Cancel();   // also drops the latch
                PickTool.Stop();
            }
            else
            {
                Start("Leader");
                Markups.Continuous = true;
                hint.Text = Markups.Hint;
            }
            PaintToggles();
        }

        void MoveSel()
        {
            if (Markups.Capturing && Markups.CaptureKind == "Move") { Markups.Cancel(); PickTool.Stop(); PaintToggles(); return; }
            Markup m = Selected().FirstOrDefault();
            if (m == null) { MessageBox.Show("Select the annotation to move in the list.", "Markup"); return; }
            if (Markups.Capturing) Markups.Cancel();
            Markups.MoveKeep = true;   // stays armed: every click moves it again
            Markups.BeginMove(m.Id, cbArrows.Checked);
            if (!SpotterState.Picking) PickTool.Start(); else { PickTool.Stop(); PickTool.Start(); }
            hint.Text = Markups.Hint;
            PaintToggles();
        }

        /// <summary>The latched buttons show their state.</summary>
        void PaintToggles()
        {
            bool leaderOn = Markups.Continuous || (Markups.Capturing && Markups.CaptureKind == "Leader");
            bool moveOn = Markups.Capturing && Markups.CaptureKind == "Move";
            btnLeader.Text = leaderOn ? "↗  Multi-leader  ■ ON (Esc)" : "↗  Multi-leader";
            btnMove.Text = moveOn ? "Move  ■ ON (Esc)" : "Move";
            if (moveOn) btnMove.Enabled = true;
        }

        void CopyView()
        {
            using (Bitmap b = Render())
            {
                if (b == null) return;
                try { Clipboard.SetImage(b); hint.Text = "View copied to the clipboard (" + b.Width + " x " + b.Height + ")."; }
                catch (Exception ex) { Log.Error("copy view", ex); hint.Text = "Could not copy: " + ex.Message; }
            }
        }

        void PrintViews()
        {
            using (PrintViewsDialog d = new PrintViewsDialog(theme != null ? theme() : null)) d.ShowDialog(FindForm());
        }

        void SaveImage()
        {
            using (Bitmap b = Render())
            {
                if (b == null) return;
                string fmt = SpotterState.Settings.ImageFormat;
                int fi = Array.IndexOf(ImgFormats, fmt) + 1;
                using (SaveFileDialog d = new SaveFileDialog { Filter = ImgFilter, FilterIndex = fi < 1 ? 1 : fi, FileName = "View with annotations " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ImgExt(fmt) })
                {
                    if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                    fmt = ImgFormats[Math.Max(0, Math.Min(ImgFormats.Length - 1, d.FilterIndex - 1))];
                    SaveBitmap(b, d.FileName, fmt);
                    if (fmt != SpotterState.Settings.ImageFormat) { SpotterState.Settings.ImageFormat = fmt; SpotterState.Settings.Save(); }
                    Log.Info("markup image saved: " + d.FileName + " (" + fmt + ", " + b.Width + " x " + b.Height + ", " + SpotterState.Settings.ImageDpi + " DPI)");
                }
            }
        }

        void PrintView()
        {
            Bitmap b = Render();
            if (b == null) { MessageBox.Show("No view to print.", "Markup"); return; }
            string model = "";
            try { model = Path.GetFileName(NavisApp.ActiveDocument.FileName); } catch { }
            PrintDocument pd = new PrintDocument { DocumentName = "Spotter Takeoff Studio - view" };
            pd.DefaultPageSettings.Landscape = b.Width >= b.Height;
            pd.PrintPage += delegate(object s, PrintPageEventArgs e)
            {
                Rectangle m = e.MarginBounds;
                using (Font f = new Font("Segoe UI", 9f))
                {
                    string head = model + "    " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "    Spotter Takeoff Studio";
                    e.Graphics.DrawString(head, f, Brushes.Black, m.Left, m.Top - 22);
                }
                double k = Math.Min((double)m.Width / b.Width, (double)m.Height / b.Height);
                int w = (int)(b.Width * k), h = (int)(b.Height * k);
                e.Graphics.DrawImage(b, m.Left + (m.Width - w) / 2, m.Top + (m.Height - h) / 2, w, h);
                e.HasMorePages = false;
            };
            using (PrintPreviewDialog pv = new PrintPreviewDialog { Document = pd, Width = 1100, Height = 800, UseAntiAlias = true })
                pv.ShowDialog(FindForm());
            pd.Dispose();
            b.Dispose();
        }
    }

    /// <summary>The text of an annotation (several lines allowed).</summary>
    class MarkupTextDialog : ThemedDialog
    {
        readonly TextBox txt;
        public string Value;

        public MarkupTextDialog(string title, string current, Theme theme) : base(title, "OK", theme)
        {
            txt = new TextBox { Multiline = true, Width = 420, Height = 90, Text = current ?? "", AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, BackColor = T.Surface, ForeColor = T.Text };
            Body.Controls.Add(txt);
            Body.Controls.Add(Note("Enter = new line. The colour, size and line width come from the Markup tab (change them later with Preview)."));
            Shown += delegate { txt.Focus(); };
        }

        protected override bool Validate()
        {
            Value = txt.Text.Trim();
            if (Value.Length == 0) { MessageBox.Show("Type the text.", "Markup"); return false; }
            return true;
        }
    }
    /// <summary>
    /// Print / PDF of several views: the current view and / or saved viewpoints, each rendered with the annotations (one page per view,
    /// title + date), then Print (with preview), Save PDF (Microsoft Print to PDF, one multi-page file), Save PNGs or Copy the current view.
    /// </summary>
    class PrintViewsDialog : ThemedDialog
    {
        readonly DataGridView grid;
        readonly CheckBox cbTitle, cbLandscape;
        readonly Label info;
        class ViewRow { public string Name; public SavedViewpoint Saved; }

        public PrintViewsDialog(Theme theme) : base("Print / PDF views", "Close", theme)
        {
            Cancel.Visible = false;
            Body.Controls.Add(Note("Tick the views: the current view and / or saved viewpoints. Each is drawn with its annotations, one page per view."));
            grid = new DataGridView
            {
                Width = 620, Height = 300, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false, BackgroundColor = T.Surface,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false
            };
            grid.DefaultCellStyle.BackColor = T.Surface; grid.DefaultCellStyle.ForeColor = T.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor = T.Accent; grid.ColumnHeadersDefaultCellStyle.ForeColor = T.AccentText;
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Print", FillWeight = 22 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "View", FillWeight = 200, ReadOnly = true });
            grid.CurrentCellDirtyStateChanged += delegate { if (grid.IsCurrentCellDirty && grid.CurrentCell is DataGridViewCheckBoxCell) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            int r0 = grid.Rows.Add(true, "Current view");
            grid.Rows[r0].Tag = new ViewRow { Name = "Current view" };
            try
            {
                Document doc = NavisApp.ActiveDocument;
                if (doc != null) Collect(doc.SavedViewpoints.RootItem.Children, "");
            }
            catch (Exception ex) { Log.Error("saved viewpoints", ex); }
            Body.Controls.Add(grid);
            FlowLayoutPanel opts = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 2) };
            cbTitle = new CheckBox { Text = "Title + date on each page", AutoSize = true, Checked = true, Margin = new Padding(3, 4, 12, 0) };
            cbLandscape = new CheckBox { Text = "Landscape", AutoSize = true, Checked = true, Margin = new Padding(3, 4, 12, 0) };
            opts.Controls.Add(cbTitle); opts.Controls.Add(cbLandscape);
            foreach (ComboBox cb in MarkupView.ImgOptions(null)) opts.Controls.Add(cb);   // image type + DPI (shared settings)
            Body.Controls.Add(opts);
            FlowLayoutPanel act = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 4, 0, 2) };
            act.Controls.Add(MakeBtn("Print (preview)…", true, delegate { Go("print"); }));
            act.Controls.Add(MakeBtn("Save PDF…", true, delegate { Go("pdf"); }));
            act.Controls.Add(MakeBtn("Save images…", false, delegate { Go("png"); }));
            act.Controls.Add(MakeBtn("Copy current view", false, delegate { Go("copy"); }));
            Body.Controls.Add(act);
            info = new Label { AutoSize = true, MaximumSize = new Size(620, 0), ForeColor = T.Muted, Margin = new Padding(3, 4, 3, 2), Text = (grid.Rows.Count - 1) + " saved viewpoint(s) in this model." };
            Body.Controls.Add(info);
        }

        Button MakeBtn(string text, bool primary, EventHandler click)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = primary ? T.Accent : T.Surface, ForeColor = primary ? T.AccentText : T.Text, Padding = new Padding(8, 1, 8, 1), Margin = new Padding(3) };
            b.FlatAppearance.BorderColor = primary ? T.Accent : T.Border;
            b.Click += click;
            return b;
        }

        void Collect(SavedItemCollection items, string folder)
        {
            foreach (SavedItem si in items)
            {
                if (si is GroupItem) Collect(((GroupItem)si).Children, folder.Length == 0 ? si.DisplayName : folder + " / " + si.DisplayName);
                else if (si is SavedViewpoint)
                {
                    string n = folder.Length == 0 ? si.DisplayName : folder + " / " + si.DisplayName;
                    int r = grid.Rows.Add(false, n);
                    grid.Rows[r].Tag = new ViewRow { Name = n, Saved = (SavedViewpoint)si };
                }
            }
        }

        /// <summary>Each ticked view drawn with its annotations; the camera comes back to where it was.</summary>
        List<KeyValuePair<string, Bitmap>> RenderTicked(bool currentOnly)
        {
            List<KeyValuePair<string, Bitmap>> l = new List<KeyValuePair<string, Bitmap>>();
            Document doc = NavisApp.ActiveDocument;
            if (doc == null || doc.ActiveView == null) return l;
            Viewpoint keep = doc.CurrentViewpoint.CreateCopy();
            int w = Math.Max(1200, doc.ActiveView.Width * 2), h = Math.Max(675, doc.ActiveView.Height * 2);
            try
            {
                foreach (DataGridViewRow r in grid.Rows)
                {
                    ViewRow v = r.Tag as ViewRow;
                    if (v == null) continue;
                    if (currentOnly ? v.Saved != null : !(r.Cells[0].Value is bool && (bool)r.Cells[0].Value)) continue;
                    info.Text = "Drawing " + v.Name + "…"; System.Windows.Forms.Application.DoEvents();
                    if (v.Saved != null) doc.CurrentViewpoint.CopyFrom(v.Saved.Viewpoint);
                    else doc.CurrentViewpoint.CopyFrom(keep);
                    System.Windows.Forms.Application.DoEvents();
                    l.Add(new KeyValuePair<string, Bitmap>(v.Name, MarkupView.RenderAt(doc.ActiveView, w, h)));
                    if (currentOnly) break;
                }
            }
            finally { doc.CurrentViewpoint.CopyFrom(keep); }
            return l;
        }

        PrintDocument Doc(List<KeyValuePair<string, Bitmap>> pages)
        {
            string model = "";
            try { model = Path.GetFileName(NavisApp.ActiveDocument.FileName); } catch { }
            PrintDocument pd = new PrintDocument { DocumentName = "Spotter Takeoff Studio - views" };
            pd.DefaultPageSettings.Landscape = cbLandscape.Checked;
            int i = 0;
            pd.BeginPrint += delegate { i = 0; };
            pd.PrintPage += delegate(object s, PrintPageEventArgs e)
            {
                KeyValuePair<string, Bitmap> pg = pages[i];
                Rectangle m = e.MarginBounds;
                int top = m.Top;
                if (cbTitle.Checked)
                    using (Font f = new Font("Segoe UI", 10f, FontStyle.Bold))
                    {
                        e.Graphics.DrawString(pg.Key + "    " + model + "    " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) +
                                              "    page " + (i + 1) + " / " + pages.Count + "    Spotter Takeoff Studio", f, Brushes.Black, m.Left, m.Top - 4);
                        top += 26;
                    }
                Bitmap b = pg.Value;
                int mh = m.Bottom - top;
                double k = Math.Min((double)m.Width / b.Width, (double)mh / b.Height);
                int w = (int)(b.Width * k), h = (int)(b.Height * k);
                e.Graphics.DrawImage(b, m.Left + (m.Width - w) / 2, top + (mh - h) / 2, w, h);
                i++;
                e.HasMorePages = i < pages.Count;
            };
            return pd;
        }

        void Go(string what)
        {
            List<KeyValuePair<string, Bitmap>> pages = RenderTicked(what == "copy");
            if (pages.Count == 0) { info.Text = "Tick at least one view."; return; }
            try
            {
                if (what == "copy") { Clipboard.SetImage(pages[0].Value); info.Text = "Current view copied to the clipboard."; return; }
                if (what == "png")
                {
                    using (FolderBrowserDialog fb = new FolderBrowserDialog { Description = "Folder for the images" })
                    {
                        if (fb.ShowDialog(this) != DialogResult.OK) return;
                        string fmt = SpotterState.Settings.ImageFormat;
                        foreach (KeyValuePair<string, Bitmap> pg in pages)
                        {
                            string n = pg.Key;
                            foreach (char c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
                            MarkupView.SaveBitmap(pg.Value, Path.Combine(fb.SelectedPath, n + MarkupView.ImgExt(fmt)), fmt);
                        }
                        info.Text = pages.Count + " " + fmt + " image(s) (" + SpotterState.Settings.ImageDpi + " DPI) saved in " + fb.SelectedPath;
                        Log.Info("markup images: " + pages.Count + " " + fmt + " at " + SpotterState.Settings.ImageDpi + " DPI -> " + fb.SelectedPath);
                    }
                    return;
                }
                PrintDocument pd = Doc(pages);
                if (what == "pdf")
                {
                    string printer = PrinterSettings.InstalledPrinters.Cast<string>().FirstOrDefault(p => p.IndexOf("Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase) >= 0);
                    if (printer == null) { MessageBox.Show("The Windows printer 'Microsoft Print to PDF' is not installed (Windows Features).", "Save PDF"); return; }
                    using (SaveFileDialog sd = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", FileName = "Views " + DateTime.Now.ToString("yyyy-MM-dd HHmm") + ".pdf" })
                    {
                        if (sd.ShowDialog(this) != DialogResult.OK) return;
                        pd.PrinterSettings.PrinterName = printer;
                        pd.PrinterSettings.PrintToFile = true;
                        pd.PrinterSettings.PrintFileName = sd.FileName;
                        pd.DefaultPageSettings.Landscape = cbLandscape.Checked;
                        pd.Print();
                        info.Text = "PDF saved: " + sd.FileName + " (" + pages.Count + " page(s)).";
                        Log.Info("markup pdf: " + sd.FileName + ", " + pages.Count + " pages");
                    }
                    return;
                }
                using (PrintPreviewDialog pv = new PrintPreviewDialog { Document = pd, Width = 1100, Height = 800, UseAntiAlias = true })
                    pv.ShowDialog(this);
            }
            catch (Exception ex) { Log.Error("print views", ex); MessageBox.Show(ex.Message, "Print / PDF"); }
            finally { foreach (KeyValuePair<string, Bitmap> pg in pages) pg.Value.Dispose(); }
        }
    }
}
