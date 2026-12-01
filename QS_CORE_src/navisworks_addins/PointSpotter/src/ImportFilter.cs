using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PointSpotter
{
    /// <summary>
    /// Search text with wildcards: words separated by spaces, all must match.
    /// A word with * or ? must match a whole field (AL-* , PG?, *Floor*); a plain word is found anywhere in a field;
    /// a word starting with ! (or -) excludes the rows that match it.
    /// </summary>
    public static class Wild
    {
        public static bool Match(string query, params string[] fields)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            foreach (string raw in query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                bool not = raw.Length > 1 && (raw[0] == '!' || raw[0] == '-');
                string w = not ? raw.Substring(1) : raw;
                bool hit = fields.Any(f => One(w, f ?? ""));
                if (hit == not) return false;
            }
            return true;
        }

        static readonly Dictionary<string, Regex> cache = new Dictionary<string, Regex>();

        static bool One(string w, string field)
        {
            if (w.IndexOf('*') < 0 && w.IndexOf('?') < 0) return field.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0;
            Regex re;
            if (!cache.TryGetValue(w, out re))
            {
                re = new Regex("^" + Regex.Escape(w).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                if (cache.Count > 200) cache.Clear();
                cache[w] = re;
            }
            return re.IsMatch(field);
        }
    }

    /// <summary>
    /// After reading a drawing: which layers are zone boundaries. Annotation layers (tags, callouts, text, dims,
    /// grids, title blocks…) and tiny outlines (tag bubbles, symbols) start unticked.
    /// </summary>
    class ImportLayersDialog : ThemedDialog
    {
        static readonly Regex Annotation = new Regex(@"tag|anno|text|txt|dim|callout|symb|keynote|title|grid|viewport|vport|defpoint|label|leader|" +
                                                     @"north.?arrow|north.?point|revcloud|revision|hatch|logo|border|sheet|note|mark|bubble|section|detail|furn",
                                                     RegexOptions.IgnoreCase);
        readonly CheckedListBox list;
        readonly TextBox txtMin, txtFind;
        readonly CheckBox cbCircles;
        readonly DxfZoneFile file;
        readonly double areaToM2;
        readonly List<string> layers;
        readonly HashSet<string> ticked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool filling;

        public HashSet<string> Layers { get { return ticked; } }
        public double MinAreaDrawing;   // drawing units²
        public bool SkipCircles { get { return cbCircles.Checked; } }

        public ImportLayersDialog(DxfZoneFile f, string outUnit, Theme theme)
            : base("Which layers are zone boundaries?", "Import", theme)
        {
            file = f;
            string unit = f.DeclaredUnit ?? outUnit;
            double m = SpotterState.MetersPer(unit);
            areaToM2 = m * m;
            layers = f.Zones.Select(z => z.Layer).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();

            Body.Controls.Add(new Label
            {
                Text = f.Zones.Count + " closed outlines on " + layers.Count + " layers" +
                       (f.HiddenSkipped > 0 ? " (" + f.HiddenSkipped + " more on layers that are off / frozen in the drawing were skipped)" : "") +
                       ".\nTick only the layers that hold the zone boundaries. Tags, callouts, text, dimensions, grids… start unticked.",
                AutoSize = true, MaximumSize = new Size(520, 0), Margin = new Padding(0, 0, 0, 6)
            });
            if (!string.IsNullOrEmpty(f.UnitNote))
                Body.Controls.Add(new Label { Text = "Units: " + f.UnitNote, AutoSize = true, MaximumSize = new Size(520, 0), ForeColor = T.Warn, Margin = new Padding(0, 0, 0, 6) });
            FlowLayoutPanel fr = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            fr.Controls.Add(new Label { Text = "Find", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            txtFind = new TextBox { Width = 150, BackColor = T.Surface, ForeColor = T.Text };
            txtFind.TextChanged += delegate { Fill(); };
            fr.Controls.Add(txtFind);
            fr.Controls.Add(Small("Tick shown", delegate { foreach (string l in ShownLayers()) ticked.Add(l); Fill(); }));
            fr.Controls.Add(Small("Untick shown", delegate { foreach (string l in ShownLayers()) ticked.Remove(l); Fill(); }));
            fr.Controls.Add(new Label { Text = "wildcards: AR-* , *Zone*", AutoSize = true, ForeColor = T.Muted, Margin = new Padding(6, 6, 0, 0) });
            Body.Controls.Add(fr);

            list = new CheckedListBox { Width = 520, Height = 260, CheckOnClick = true, BackColor = T.Surface, ForeColor = T.Text, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false };
            list.ItemCheck += delegate(object s, ItemCheckEventArgs e)
            {
                if (filling) return;
                string l = ShownLayers()[e.Index];
                if (e.NewValue == CheckState.Checked) ticked.Add(l); else ticked.Remove(l);
                BeginInvoke(new Action(Count));
            };
            Body.Controls.Add(list);

            FlowLayoutPanel mr = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            mr.Controls.Add(new Label { Text = "Ignore outlines smaller than", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            txtMin = new TextBox { Width = 60, Text = "1", BackColor = T.Surface, ForeColor = T.Text };
            txtMin.TextChanged += delegate { Count(); };
            mr.Controls.Add(txtMin);
            mr.Controls.Add(new Label { Text = "m²  (tag bubbles, symbols)", AutoSize = true, Margin = new Padding(4, 6, 12, 0) });
            cbCircles = new CheckBox { Text = "Ignore circles", AutoSize = true, Margin = new Padding(3, 5, 3, 0) };
            cbCircles.CheckedChanged += delegate { Count(); };
            mr.Controls.Add(cbCircles);
            Body.Controls.Add(mr);
            countLabel = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f), Margin = new Padding(0, 6, 0, 0) };
            Body.Controls.Add(countLabel);

            // start: every layer that does not look like annotation and has at least one real-size outline
            foreach (string l in layers)
                if (!Annotation.IsMatch(l) && f.Zones.Any(z => Same(z.Layer, l) && M2(z) >= 1)) ticked.Add(l);
            if (ticked.Count == 0) foreach (string l in layers) if (f.Zones.Any(z => Same(z.Layer, l) && M2(z) >= 1)) ticked.Add(l);
            Fill();
        }

        readonly Label countLabel;

        /// <summary>Area in m² with the units of the outline's own drawing (several drawings can differ).</summary>
        double M2(DxfZone z)
        {
            return z.MetersPerUnit > 0 ? z.Area * z.MetersPerUnit * z.MetersPerUnit : z.Area * areaToM2;
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        Button Small(string text, EventHandler click)
        {
            Button b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Surface, ForeColor = T.Text, Margin = new Padding(6, 2, 0, 2) };
            b.FlatAppearance.BorderColor = T.Border;
            b.Click += click;
            return b;
        }

        List<string> ShownLayers() { return layers.Where(l => Wild.Match(txtFind.Text, l)).ToList(); }

        void Fill()
        {
            filling = true;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (string l in ShownLayers())
            {
                List<DxfZone> zs = file.Zones.Where(z => Same(z.Layer, l)).ToList();
                int circles = zs.Count(z => z.Circle), small = zs.Count(z => M2(z) < 1);
                double biggest = zs.Count == 0 ? 0 : zs.Max(z => M2(z));
                list.Items.Add(l + "    (" + zs.Count + " outlines" + (circles > 0 ? ", " + circles + " circles" : "") + (small > 0 ? ", " + small + " smaller than 1 m²" : "") + ", biggest " + biggest.ToString("N0", CultureInfo.InvariantCulture) + " m²)", ticked.Contains(l));
            }
            list.EndUpdate();
            filling = false;
            Count();
        }

        double MinM2()
        {
            double v;
            return double.TryParse(txtMin.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0 ? v : 0;
        }

        public List<DxfZone> Kept()
        {
            double min = MinM2();
            return file.Zones.Where(z => ticked.Contains(z.Layer) && M2(z) >= min && !(cbCircles.Checked && z.Circle)).ToList();
        }

        void Count()
        {
            if (countLabel == null) return;
            countLabel.Text = Kept().Count + " zones will be imported";
        }

        protected override bool Validate()
        {
            if (Kept().Count == 0)
            {
                double min = MinM2();
                List<DxfZone> onTicked = file.Zones.Where(z => ticked.Contains(z.Layer)).ToList();
                string why = ticked.Count == 0 ? "No layer is ticked."
                    : onTicked.Count > 0 && onTicked.All(z => M2(z) < min)
                        ? "All " + onTicked.Count + " outlines on the ticked layers are smaller than " + min.ToString("0.##", CultureInfo.InvariantCulture) + " m² " +
                          "(the biggest is " + onTicked.Max(z => M2(z)).ToString("N1", CultureInfo.InvariantCulture) + " m²). Lower the minimum size, or check the drawing units."
                        : "Tick a layer or lower the minimum size.";
                MessageBox.Show(this, "No outline is left.\n\n" + why, "Import zones", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            MinAreaDrawing = MinM2() / areaToM2;
            return true;
        }
    }
}
