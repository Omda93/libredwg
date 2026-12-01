using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace PointSpotter
{
    /// <summary>Floors between the zones: one band per floor, its checks (height, zones at different Z, name order).</summary>
    public class FloorBand
    {
        public string Floor;
        public int Zones;
        public double ZoneZMin, ZoneZMax, Level, From, To;   // raw model units; From / To may be ±Far (open)
        public string Check = "";

        public bool OpenBelow { get { return From <= -ZoneDef.Far / 2; } }
        public bool OpenAbove { get { return To >= ZoneDef.Far / 2; } }

        /// <summary>Model levels that are not floors (ceiling / coordination / stair / top-of-steel… levels): left out of the floor checks and band ends.</summary>
        public static bool NotAFloor(string name)
        {
            return Regex.IsMatch((name ?? "").ToLowerInvariant(), @"ceiling|\bclg|soffit|coor|\bt\.?o\.?[sc]?\b|top of|u/s|bottom of|stair|landing|sill|lintel|beam|framing|bulkhead|false");
        }

        /// <summary>Floor order from its name: basement 2 = -2, ground = 0, first = 1 … roof = 1000; NaN = unknown.</summary>
        public static double NameRank(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            Match m = Regex.Match(n, @"(?:basement|\bb)\s*-?0*(\d+)");
            if (m.Success) return -double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (n.Contains("lower ground")) return -0.5;
            if (n.Contains("basement") || n.Contains("cellar")) return -1;
            if (Regex.IsMatch(n, @"roof|parapet|top floor")) return 1000;
            if (Regex.IsMatch(n, @"ground|\bgf\b|g\.f")) return 0;
            if (n.Contains("mezz")) return 0.5;
            string[] ord = { "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth",
                             "eleventh", "twelfth", "thirteenth", "fourteenth", "fifteenth", "sixteenth", "seventeenth", "eighteenth", "nineteenth", "twentieth" };
            for (int i = ord.Length - 1; i >= 0; i--) if (Regex.IsMatch(n, @"\b" + ord[i] + @"\b")) return i + 1;
            m = Regex.Match(n, @"\b(\d+)(?:st|nd|rd|th)\b");
            if (m.Success) return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            m = Regex.Match(n, @"(?:level|floor|\bl|\bf)\s*-?0*(\d+)");
            if (m.Success) return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return double.NaN;
        }

        /// <summary>The bands of the stacked zones (after ComputeStack), lowest first, with their checks.</summary>
        public static List<FloorBand> Of(IEnumerable<ZoneDef> zones) { return Of(zones, null); }

        public static List<FloorBand> Of(IEnumerable<ZoneDef> zones, List<LevelBand> modelLevels)
        {
            double m = SpotterState.MetersPer(SpotterState.UnitsName);
            if (m <= 0) m = 1;
            List<ZoneDef> zs = zones.Where(z => z.Stacked && z.Vertices.Count > 0).ToList();
            CultureInfo ci0 = CultureInfo.InvariantCulture;
            Func<ZoneDef, string> fk = z => z.Floor ?? z.Name;
            Func<ZoneDef, string> bk = z => fk(z).ToLowerInvariant() + "|" + Math.Round(z.ZMin * m, 2).ToString(ci0) + "|" + Math.Round(z.ZMax * m, 2).ToString(ci0);
            Dictionary<string, int> bandsPerFloor = zs.GroupBy(fk, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(bk).Distinct().Count(), StringComparer.OrdinalIgnoreCase);
            List<FloorBand> l = zs
                .GroupBy(bk)
                .Select(g => new FloorBand
                {
                    Floor = bandsPerFloor[fk(g.First())] > 1 ? fk(g.First()) + " (" + string.Join(", ", g.Select(z => z.Name).Take(3)) + (g.Count() > 3 ? "…" : "") + ")" : fk(g.First()),
                    Zones = g.Count(),
                    ZoneZMin = g.Min(z => z.Vertices[0].Z), ZoneZMax = g.Max(z => z.Vertices[0].Z),
                    Level = double.IsNaN(g.First().StackLevel) ? g.First().Vertices[0].Z : g.First().StackLevel,
                    From = g.Min(z => z.ZMin), To = g.Max(z => z.ZMax)
                })
                .OrderBy(b => b.Level).ToList();
            Validate(l, m, modelLevels);
            return l;
        }

        public static void Validate(List<FloorBand> l, double metersPerRaw) { Validate(l, metersPerRaw, null); }

        /// <summary>
        /// Checks: band height 2 … 10 m, zones of one floor at different Z, floor names out of order, and the model levels
        /// whose elevation is in the band: their name must be the same floor (a "Second Floor" band holding level ROOF is at the wrong Z).
        /// </summary>
        public static void Validate(List<FloorBand> l, double metersPerRaw, List<LevelBand> modelLevels)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            double[] rank = l.Select(x => NameRank(x.Floor)).ToArray();
            // model levels whose name gives a floor far outside the floors checked (Lower Level 60, Level 7 in a 3-floor stack) are sub-levels: not compared
            List<double> real = rank.Where(r => !double.IsNaN(r) && r < 1000).ToList();
            double rMin = real.Count > 0 ? real.Min() - 1 : double.MinValue, rMax = real.Count > 0 ? real.Max() + 1 : double.MaxValue;
            Func<double, bool> comparable = r => !double.IsNaN(r) && (r == 1000 || (r >= rMin && r <= rMax));
            for (int i = 0; i < l.Count; i++)
            {
                FloorBand b = l[i];
                List<string> c = new List<string>();
                if (!b.OpenBelow && !b.OpenAbove)
                {
                    double h = (b.To - b.From) * metersPerRaw;
                    if (h < 2 || h > 10) c.Add("height " + h.ToString("0.##", ci) + " m (expected 2 … 10 m): check the Z");
                }
                if ((b.ZoneZMax - b.ZoneZMin) * metersPerRaw > 0.05)
                    c.Add(b.Zones + " zones at different Z (" + Out(b.ZoneZMin) + " … " + Out(b.ZoneZMax) + "): the floor uses " + Out(b.Level));
                // name order: a floor below one whose name says it is lower (or above one that is higher)
                if (!double.IsNaN(rank[i]))
                {
                    List<string> below = new List<string>(), above = new List<string>();
                    for (int j = 0; j < l.Count; j++)
                    {
                        if (j == i || double.IsNaN(rank[j])) continue;
                        if (j < i && rank[j] > rank[i]) below.Add(l[j].Floor);   // l[j] is lower in Z but higher by name
                        if (j > i && rank[j] < rank[i]) above.Add(l[j].Floor);
                    }
                    if (below.Count > 0) c.Add("name order: it is above " + string.Join(", ", below.Select(x => "'" + x + "'")) + " - check the Z");
                    if (above.Count > 0) c.Add("name order: it is below " + string.Join(", ", above.Select(x => "'" + x + "'")) + " - check the Z");
                }
                if (modelLevels != null && modelLevels.Count > 0)
                {
                    double tol = 0.3 / metersPerRaw;
                    double lo = b.OpenBelow ? double.MinValue : b.From - tol, hi = b.OpenAbove ? double.MaxValue : b.To - tol;
                    List<LevelBand> inb = modelLevels.Where(x => x.Elevation >= lo && x.Elevation < hi && !NotAFloor(x.Name)).ToList();
                    if (inb.Count == 0 && !b.OpenBelow && !b.OpenAbove) c.Add("no model level in this band");
                    // the floor's own level is in the band: other names there are sub-levels / other plots, not a wrong Z
                    bool ownThere = !double.IsNaN(rank[i]) && inb.Any(x => NameRank(x.Name) == rank[i]);
                    if (!double.IsNaN(rank[i]) && !ownThere)
                    {
                        // an open band holds the floors beyond it on purpose (roof above the top floor, basements below the lowest)
                        List<string> other = inb.Where(x =>
                        {
                            double rr = NameRank(x.Name);
                            if (!comparable(rr) || rr == rank[i]) return false;
                            if (b.OpenAbove && rr > rank[i] && x.Elevation > b.From + 1 / metersPerRaw) return false;
                            if (b.OpenBelow && rr < rank[i] && x.Elevation < b.To - 1 / metersPerRaw) return false;
                            return true;
                        }).Select(x => x.Name + " " + Out(x.Elevation)).ToList();
                        if (other.Count > 0) c.Add("model level(s) " + string.Join(", ", other.Take(4)) + " in this band - the name says another floor: check the Z");
                    }
                    string fflLevel = string.Join(", ", modelLevels.Where(x => !double.IsNaN(rank[i]) && !NotAFloor(x.Name) && NameRank(x.Name) == rank[i])
                                                                   .Select(x => x.Name + " " + Out(x.Elevation)).Take(3));
                    if (fflLevel.Length == 0) fflLevel = null;
                    if (fflLevel != null && c.Count > 0) c.Add("model level of this floor: " + fflLevel);
                }
                b.Check = string.Join("; ", c);
            }
        }

        /// <summary>After the take-off: does the floor hold its own elements? FAILED / SUSPECT / OK.</summary>
        public static string Status(double medianBottomToFflM, double otherLevelPct)
        {
            if (double.IsNaN(medianBottomToFflM)) return otherLevelPct > 50 ? "FAILED" : otherLevelPct > 10 ? "SUSPECT" : "OK";
            if (Math.Abs(medianBottomToFflM) > 2 || otherLevelPct > 50) return "FAILED";
            return otherLevelPct > 10 ? "SUSPECT" : "OK";
        }

        /// <summary>
        /// Snap: each zone's own model level (its floor name = the level's name, e.g. 'First Floor' -> Level 01 North), BOTTOM reading.
        /// Several levels of that floor (split level North / South): the one sharing a word with the zone (north, south…), else the nearest.
        /// Zones whose floor has no model level are left out.
        /// </summary>
        public static Dictionary<ZoneDef, LevelBand> SnapTargets(IEnumerable<ZoneDef> zones, List<LevelBand> levels)
        {
            Dictionary<ZoneDef, LevelBand> d = new Dictionary<ZoneDef, LevelBand>();
            if (levels == null || levels.Count == 0) return d;
            string[] generic = { "level", "floor", "zone", "the", "and", "basement", "ground", "first", "second", "third", "roof", "hotel", "lobby" };
            Func<string, HashSet<string>> words = s => new HashSet<string>(Regex.Matches((s ?? "").ToLowerInvariant(), @"[a-z]{3,}").Cast<Match>()
                .Select(m => m.Value == "center" || m.Value == "centre" ? "central" : m.Value).Where(w => !generic.Contains(w)));
            foreach (ZoneDef z in zones)
            {
                if (z.Vertices.Count == 0) continue;
                double own = NameRank(z.Floor ?? z.Name);
                if (double.IsNaN(own)) continue;
                List<LevelBand> c = levels.Where(b => !NotAFloor(b.Name) && NameRank(b.Name) == own).ToList();
                if (c.Count == 0) continue;
                HashSet<string> zw = words(z.Name + " " + z.Floor);
                double zz = z.Vertices[0].Z;
                d[z] = c.OrderByDescending(b => words(b.Name).Count(zw.Contains)).ThenBy(b => Math.Abs(b.Elevation - zz)).First();
            }
            return d;
        }

        public static string Out(double raw)
        {
            if (raw <= -ZoneDef.Far / 2) return "below all";
            if (raw >= ZoneDef.Far / 2) return "above all";
            return SpotterState.Out(new V3(0, 0, raw)).Z.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Before a run with floors between the zones: the band of every floor, with its conflicts.</summary>
    class FloorBandsDialog : ThemedDialog
    {
        public FloorBandsDialog(List<FloorBand> bands, bool top, Theme theme) : this(bands, top, theme, -1, null) { }

        /// <param name="altBad">floors to check with the other choice (TOP / BOTTOM), -1 = not better: no switch offered</param>
        public FloorBandsDialog(List<FloorBand> bands, bool top, Theme theme, int altBad, string why) : this(bands, top, theme, altBad, why, null) { }

        /// <param name="snap">zone -> its own model level; a 'Snap zones to model levels' button (DialogResult.Yes) when zones are off it</param>
        public FloorBandsDialog(List<FloorBand> bands, bool top, Theme theme, int altBad, string why, Dictionary<ZoneDef, LevelBand> snap)
            : base("Floors between the zones: check the bands", "Run", theme)
        {
            double mper = SpotterState.MetersPer(SpotterState.UnitsName);
            if (mper <= 0) mper = 1;
            List<KeyValuePair<ZoneDef, LevelBand>> off = snap == null ? new List<KeyValuePair<ZoneDef, LevelBand>>()
                : snap.Where(kv => top || Math.Abs(kv.Key.Vertices[0].Z - kv.Value.Elevation) * mper > 0.05).ToList();
            if (off.Count > 0 && bands.Any(b => b.Check.Length > 0))
            {
                // zones one storey off (e.g. the 'First Floor' zones at the LEVEL 02 height): one click puts every zone on its own floor's level
                KeyValuePair<ZoneDef, LevelBand> ex = off.OrderByDescending(kv => Math.Abs(kv.Key.Vertices[0].Z - kv.Value.Elevation)).First();
                Label tip = new Label
                {
                    AutoSize = true, MaximumSize = new Size(Themes.FitWidth(900), 0), Margin = new Padding(0, 0, 0, 8), Padding = new Padding(8, 6, 8, 6),
                    Font = new Font("Segoe UI Semibold", 9.5f), BackColor = T.Accent, ForeColor = T.AccentText,
                    Text = off.Count + " zone(s) are not at their own floor's model level (e.g. '" + ex.Key.Name + "' of '" + (ex.Key.Floor ?? ex.Key.Name) + "' at " + FloorBand.Out(ex.Key.Vertices[0].Z) +
                           ", its level " + ex.Value.Name + " is at " + FloorBand.Out(ex.Value.Elevation) + "). Click 'Snap zones to model levels': every zone goes to its floor's level (Zone Z = BOTTOM). Undo = Ctrl+Z."
                };
                Body.Controls.Add(tip);
                Button sn = new Button { Text = "Snap zones to model levels", AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Accent, ForeColor = T.AccentText, Padding = new Padding(8, 2, 8, 2) };
                sn.FlatAppearance.BorderColor = T.Accent;
                sn.Click += delegate { DialogResult = DialogResult.Yes; Close(); };
                Buttons.Controls.Add(sn);
            }
            int nowBad = bands.Count(x => x.Check.Length > 0);
            if (altBad >= 0 && altBad < nowBad)
            {
                // the zones look placed at the other end of their floors: one click to read them that way
                string other = top ? "BOTTOM" : "TOP";
                Label tip = new Label
                {
                    AutoSize = true, MaximumSize = new Size(Themes.FitWidth(900), 0), Margin = new Padding(0, 0, 0, 8), Padding = new Padding(8, 6, 8, 6),
                    Font = new Font("Segoe UI Semibold", 9.5f), BackColor = T.Accent, ForeColor = T.AccentText,
                    Text = "The zones look placed at the " + other + " of their floors" + (string.IsNullOrEmpty(why) ? "" : " (" + why + ")") + ". Read as Zone Z = " + other +
                           ": " + altBad + " floor(s) to check instead of " + nowBad + ". Click 'Use Zone Z = " + other + "'."
                };
                Body.Controls.Add(tip);
                Button sw = new Button { Text = "Use Zone Z = " + other, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = T.Accent, ForeColor = T.AccentText, Padding = new Padding(8, 2, 8, 2) };
                sw.FlatAppearance.BorderColor = T.Accent;
                sw.Click += delegate { DialogResult = DialogResult.Retry; Close(); };
                Buttons.Controls.Add(sw);
            }
            int bad = bands.Count(b => b.Check.Length > 0);
            if (Math.Abs(LevelBand.LastOffset) > 0)
                Body.Controls.Add(Note("Model levels shifted by " + (SpotterState.Out(new V3(0, 0, LevelBand.LastOffset)).Z - SpotterState.Out(new V3(0, 0, 0)).Z).ToString("0.###", CultureInfo.InvariantCulture) +
                                       " to the elements' coordinates (they were in the model's internal ones)."));
            Body.Controls.Add(Note(top
                ? "Zone Z = TOP of its floor: each floor takes everything from the floor below's Z up to its own Z."
                : "Zone Z = BOTTOM of its floor (its level): each floor takes everything from its own Z up to the next floor's Z."));
            DataGridView g = new DataGridView
            {
                Width = Themes.FitWidth(900), Height = Math.Min(420, 34 + 24 * Math.Max(1, bands.Count)), ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = T.Surface, BorderStyle = BorderStyle.None,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, Margin = new Padding(0, 4, 0, 6)
            };
            g.DefaultCellStyle.BackColor = T.Surface; g.DefaultCellStyle.ForeColor = T.Text;
            g.ColumnHeadersDefaultCellStyle.BackColor = T.Accent; g.ColumnHeadersDefaultCellStyle.ForeColor = T.AccentText; g.EnableHeadersVisualStyles = false;
            string u = SpotterState.OutputUnitName;
            string[] heads = { "Floor", "Zones", "Zone Z (" + u + ")", "From Z", "To Z", "Height", "Check" };
            float[] w = { 150, 45, 110, 80, 80, 65, 330 };
            g.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            for (int i = 0; i < heads.Length; i++) g.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = heads[i], FillWeight = w[i], SortMode = DataGridViewColumnSortMode.NotSortable });
            CultureInfo ci = CultureInfo.InvariantCulture;
            for (int i = bands.Count - 1; i >= 0; i--)   // highest floor on top, like a section
            {
                FloorBand b = bands[i];
                string zz = Math.Abs(b.ZoneZMax - b.ZoneZMin) < 1e-9 ? FloorBand.Out(b.ZoneZMin) : FloorBand.Out(b.ZoneZMin) + " … " + FloorBand.Out(b.ZoneZMax);
                string h = b.OpenBelow || b.OpenAbove ? "open" : (SpotterState.Out(new V3(0, 0, b.To)).Z - SpotterState.Out(new V3(0, 0, b.From)).Z).ToString("0.##", ci);
                int r = g.Rows.Add(b.Floor, b.Zones, zz, FloorBand.Out(b.From), FloorBand.Out(b.To), h, b.Check.Length == 0 ? "OK" : b.Check);
                if (b.Check.Length > 0)
                {
                    // a band to check: a warm tint of the theme (readable in light and dark themes)
                    Color tint = Color.FromArgb((T.Warn.R * 30 + T.Surface.R * 70) / 100, (T.Warn.G * 30 + T.Surface.G * 70) / 100, (T.Warn.B * 30 + T.Surface.B * 70) / 100);
                    g.Rows[r].DefaultCellStyle.BackColor = tint;
                    g.Rows[r].DefaultCellStyle.ForeColor = SpotterPanel.Contrast(tint, T.Text) >= 4.5 ? T.Text : SpotterPanel.OnFill(tint);
                }
            }
            g.Columns[6].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            g.Height = Math.Min(460, g.ColumnHeadersHeight + 6 + g.Rows.Cast<DataGridViewRow>().Sum(x => x.GetPreferredHeight(x.Index, DataGridViewAutoSizeRowMode.AllCells, true)));
            g.VisibleChanged += delegate { g.ClearSelection(); };
            Body.Controls.Add(g);
            Label s = new Label
            {
                AutoSize = true, MaximumSize = new Size(Themes.FitWidth(900), 0), Margin = new Padding(0, 0, 0, 8), Font = new Font("Segoe UI Semibold", 9.5f),
                ForeColor = bad > 0 ? T.Neg : T.Pos,
                Text = bad > 0 ? bad + " floor(s) to check. Back = fix the Z in the Z (editable) column (or the Floor column), then run again. Run = go on as it is."
                               : "Every band looks right."
            };
            Body.Controls.Add(s);
            Cancel.Text = "Back";
        }
    }
}
