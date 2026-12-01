using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace PointSpotter
{
    /// <summary>One floor of the take-off, in order (bottom to top).</summary>
    public class FloorInfo
    {
        public string Name;
        /// <summary>Raw model units: the model level's elevation, or the median bottom of its elements when it is not a model level (NaN = unknown).</summary>
        public double Elevation = double.NaN;
        public bool InModel;      // a level of the model's Grids & Levels
        public bool Estimated;    // elevation from the elements, not from a model level
        public bool FromZones;    // elevation = the Z of the floor zones (floors between the zones)
        public int Order;
        public double MapOrder = double.NaN;   // order given in floor_map.csv
        public int Elements;
        public Dictionary<string, int> Sources = new Dictionary<string, int>();
    }

    /// <summary>"Level 2" before "Level 10"; text compared case-insensitively.</summary>
    public class NaturalComparer : IComparer<string>
    {
        public static readonly NaturalComparer Instance = new NaturalComparer();
        static readonly Regex Parts = new Regex(@"\d+|\D+");

        public int Compare(string a, string b)
        {
            if (ReferenceEquals(a, b)) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            MatchCollection pa = Parts.Matches(a), pb = Parts.Matches(b);
            for (int i = 0; i < Math.Min(pa.Count, pb.Count); i++)
            {
                string x = pa[i].Value, y = pb[i].Value;
                int c;
                if (char.IsDigit(x[0]) && char.IsDigit(y[0]))
                {
                    string tx = x.TrimStart('0'), ty = y.TrimStart('0');
                    c = tx.Length != ty.Length ? tx.Length.CompareTo(ty.Length) : string.CompareOrdinal(tx, ty);
                }
                else c = string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
            }
            return pa.Count.CompareTo(pb.Count);
        }
    }

    /// <summary>
    /// Gives every element of a take-off ONE floor, the same way in every sheet, and says how it was found:
    ///   1. Zone / slice floor: the run itself named it (Zone per floor, Divide by floors).
    ///   2. Revit level: the Level / Base Constraint / Reference Level property, matched to the model levels
    ///      ("Level 02" = "LEVEL 2" = "Level-02"); a name that is not a model level is not trusted (see 4).
    ///   3. Model tree level: the level / storey node above the element (Revit and IFC trees).
    ///   4. Height: the model level band its centre / bottom / top is in; thin slabs go to the level at their top.
    /// Option "Height first" swaps 2-3 and 4. Floor map (floor_map.csv) renames / merges names before matching.
    /// </summary>
    public static class FloorResolver
    {
        public const string NoLevel = "(no level)";
        public const string SrcZone = "Zone / slice floor", SrcRevit = "Revit level", SrcTree = "Model tree level", SrcHeight = "Height", SrcNone = "Not found";
        public static readonly string[] Sources = { SrcZone, SrcRevit, SrcTree, SrcHeight, SrcNone };
        public static readonly string[] Bases = { "Centre", "Bottom", "Top" };
        public static readonly string[] Priorities = { "Level property first", "Height first" };
        public const string CheckOk = "OK", CheckDiff = "Different floor", CheckUnknown = "No model level";

        public static string MapFile { get { return Path.Combine(SpotterState.DataFolder, "floor_map.csv"); } }

        class MapRule { public Regex Pattern; public string Floor; public double Order = double.NaN; }

        /// <summary>Floors are resolved once per take-off (again after the options change).</summary>
        public static void Ensure(TakeoffResult r)
        {
            if (r != null && !r.FloorsResolved) Resolve(r);
        }

        public static void Resolve(TakeoffResult r)
        {
            SpotterSettings s = SpotterState.Settings;
            List<LevelBand> levels = new List<LevelBand>();
            try { Document doc = NavisApp.ActiveDocument; if (doc != null) levels = LevelBand.FromModel(doc); } catch { }
            List<MapRule> map = LoadMap();
            double mPer = SpotterState.MetersPer(SpotterState.UnitsName);
            if (mPer <= 0) mPer = 1;
            double tol = Math.Max(0, s.FloorSlabTol) / mPer;   // slab rule tolerance, raw units
            double thin = 1.0 / mPer;                           // "thin" element: at most 1 m high
            double eps = 0.02 / mPer;                           // bottom / top exactly on a level
            bool heightFirst = s.FloorPriority == Priorities[1];
            bool readAll = r.Elements.Count <= 300000;          // Bottom / Top Z for the Elements sheet (skip on huge take-offs)
            Dictionary<string, string> cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (ElementInfo e in r.Elements)
            {
                e.Floor = null; e.FloorSource = null; e.FloorNote = null;
                Box(e, readAll);
                string f = null, src = null;
                List<string> notes = new List<string>();
                e.ModelFloor = null; e.ModelFloorSource = null; e.LevelCheck = null;
                if (!string.IsNullOrEmpty(e.FloorFixed))
                {
                    f = Canon(e.FloorFixed, levels, map, cache, true);
                    src = SrcZone;
                    if (!double.IsNaN(e.BandMin))
                    {
                        // floors between the zones: check the zone floor against the model's own level of the element
                        List<string> cn = new List<string>();
                        string ms;
                        string mf = ModelFloorOf(e, s, levels, map, cache, heightFirst, tol, thin, eps, cn, out ms);
                        e.ModelFloor = mf;
                        e.ModelFloorSource = ms;
                        LevelBand mb = mf == null ? null : levels.FirstOrDefault(b => string.Equals(b.Name, mf, StringComparison.OrdinalIgnoreCase));
                        if (mb == null) e.LevelCheck = CheckUnknown;
                        else e.LevelCheck = mb.Elevation >= e.BandMin - tol && mb.Elevation < e.BandMax - tol ? CheckOk : CheckDiff;
                        if (e.LevelCheck == CheckDiff) notes.Add("model level " + mf + " (" + ms + ") is on another floor");
                    }
                }
                else f = ModelFloorOf(e, s, levels, map, cache, heightFirst, tol, thin, eps, notes, out src);
                e.Floor = string.IsNullOrEmpty(f) ? NoLevel : f;
                e.FloorSource = src ?? SrcNone;
                if (src == null)
                {
                    if (levels.Count == 0) notes.Add("the model has no Grids & Levels");
                    else if (double.IsNaN(e.ZBottom)) notes.Add("no bounding box");
                }
                e.FloorNote = string.Join("; ", notes);
            }

            // ---------------------------------------------------------------- floor order: bottom to top
            Dictionary<string, FloorInfo> fl = new Dictionary<string, FloorInfo>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<double>> zs = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
            foreach (ElementInfo e in r.Elements)
            {
                FloorInfo fi;
                if (!fl.TryGetValue(e.Floor, out fi)) { fl[e.Floor] = fi = new FloorInfo { Name = e.Floor }; zs[e.Floor] = new List<double>(); }
                fi.Elements++;
                int c;
                fi.Sources.TryGetValue(e.FloorSource, out c);
                fi.Sources[e.FloorSource] = c + 1;
                if (!double.IsNaN(e.ZBottom)) zs[e.Floor].Add(e.ZBottom);
            }
            foreach (FloorInfo fi in fl.Values)
            {
                LevelBand b = levels.FirstOrDefault(x => string.Equals(x.Name, fi.Name, StringComparison.OrdinalIgnoreCase));
                if (b != null) { fi.Elevation = b.Elevation; fi.InModel = true; continue; }
                MapRule mr = map.FirstOrDefault(m => !double.IsNaN(m.Order) && string.Equals(m.Floor, fi.Name, StringComparison.OrdinalIgnoreCase));
                List<double> z = zs[fi.Name];
                FloorInfo cur = fi;
                List<double> zz = r.Elements.Where(x => !double.IsNaN(x.ZoneZ) && string.Equals(x.Floor, cur.Name, StringComparison.OrdinalIgnoreCase))
                                            .Select(x => x.ZoneZ).ToList();
                if (zz.Count > 0) { fi.Elevation = zz.Min(); fi.FromZones = true; }   // floors between the zones: the floor zones' own Z
                else if (z.Count > 0) { z.Sort(); fi.Elevation = z[z.Count / 2]; fi.Estimated = true; }
                if (mr != null) fi.MapOrder = mr.Order;
            }
            List<FloorInfo> list = fl.Values.ToList();
            list.Sort(delegate(FloorInfo a, FloorInfo b)
            {
                if ((a.Name == NoLevel) != (b.Name == NoLevel)) return a.Name == NoLevel ? 1 : -1;
                bool ka = !double.IsNaN(a.Elevation), kb = !double.IsNaN(b.Elevation);
                if (ka != kb) return ka ? -1 : 1;
                if (ka && a.Elevation != b.Elevation) return a.Elevation.CompareTo(b.Elevation);
                return NaturalComparer.Instance.Compare(a.Name, b.Name);
            });
            // floor map order (when given) wins over elevation
            if (list.Any(x => !double.IsNaN(x.MapOrder)))
            {
                List<FloorInfo> ordered = list.Select((x, i) => new { x, i }).OrderBy(p => p.x.Name == NoLevel ? 1 : 0)
                                              .ThenBy(p => double.IsNaN(p.x.MapOrder) ? p.i : p.x.MapOrder).ThenBy(p => p.i).Select(p => p.x).ToList();
                list = ordered;
            }
            for (int i = 0; i < list.Count; i++) list[i].Order = i + 1;
            r.FloorList = list;
            r.FloorsResolved = true;
            r.Floors = null;
            Takeoff.Itemize(r, s.SplitItemsByFloor);
            Log.Info("floors: " + list.Count + " (" + string.Join(", ", list.Select(x => x.Name + " " + x.Elements)) + "); sources " +
                     string.Join(", ", r.Elements.GroupBy(x => x.FloorSource).Select(g => g.Key + " " + g.Count())));
        }

        /// <summary>The floor from the model itself: Revit level, model tree level, height (order per the options).</summary>
        static string ModelFloorOf(ElementInfo e, SpotterSettings s, List<LevelBand> levels, List<MapRule> map, Dictionary<string, string> cache,
                                   bool heightFirst, double tol, double thin, double eps, List<string> notes, out string src)
        {
            string f = null;
            src = null;
            for (int step = 0; step < 3 && f == null; step++)
            {
                int k = heightFirst ? new[] { 2, 0, 1 }[step] : step;
                if (k == 0 && !string.IsNullOrEmpty(e.Level))
                {
                    f = Canon(e.Level, levels, map, cache, levels.Count == 0);
                    if (f != null) { src = SrcRevit; if (!string.Equals(f, e.Level.Trim(), StringComparison.OrdinalIgnoreCase)) notes.Add("level '" + e.Level.Trim() + "' read as '" + f + "'"); }
                    else notes.Add("Revit level '" + e.Level.Trim() + "' is not a model level");
                }
                else if (k == 1 && s.FloorUseTree)
                {
                    if (e.TreeLevel == null) { bool lay; e.TreeLevel = TreeLevel(e.Item, out lay) ?? ""; e.TreeIsLayer = lay; }
                    if (e.TreeLevel.Length > 0)
                    {
                        // a layer name (DWG layers too) is used only when it is a model level / floor map name
                        f = Canon(e.TreeLevel, levels, map, cache, levels.Count == 0 && !e.TreeIsLayer);
                        if (f != null) src = SrcTree;
                        else if (!e.TreeIsLayer) notes.Add("tree level '" + e.TreeLevel + "' is not a model level");
                    }
                }
                else if (k == 2 && levels.Count > 0)
                {
                    Box(e, true);
                    string hn;
                    f = ByHeight(e, levels, s.FloorHeightBasis, s.FloorSlabRule, tol, thin, eps, out hn);
                    if (f != null) { src = SrcHeight; notes.Add(hn); }
                }
            }
            return f;
        }

        /// <summary>Re-resolve after the floor options or the floor map changed.</summary>
        public static void Invalidate(TakeoffResult r)
        {
            if (r == null) return;
            r.FloorsResolved = false;
            Resolve(r);
        }

        static void Box(ElementInfo e, bool read)
        {
            if (!double.IsNaN(e.ZBottom) || e.Item == null) return;
            double zb, zt;
            if (ZoneSelector.BoxOf(e.Item, out zb, out zt)) { e.ZBottom = zb; e.ZTop = zt; return; }
            if (!read) return;
            try
            {
                BoundingBox3D b = e.Item.BoundingBox();
                if (b != null && !b.IsEmpty) { e.ZBottom = b.Min.Z; e.ZTop = b.Max.Z; }
            }
            catch { }
        }

        static string ByHeight(ElementInfo e, List<LevelBand> levels, string basis, bool slabRule, double tol, double thin, double eps, out string note)
        {
            note = null;
            if (double.IsNaN(e.ZBottom)) return null;
            CultureInfo ci = CultureInfo.InvariantCulture;
            if (slabRule && e.ZTop - e.ZBottom <= thin)
            {
                // a slab / floor finish belongs to the level at its top (its centre is just below that level)
                LevelBand at = levels.OrderBy(b => Math.Abs(b.Elevation - e.ZTop)).First();
                if (Math.Abs(at.Elevation - e.ZTop) <= tol)
                {
                    note = "thin element, top at level " + at.Name;
                    return at.Name;
                }
            }
            double z;
            string what;
            if (basis == "Bottom") { z = e.ZBottom + eps; what = "bottom"; }
            else if (basis == "Top") { z = e.ZTop - eps; what = "top"; }
            else { z = (e.ZBottom + e.ZTop) / 2; what = "centre"; }
            LevelBand band = levels.FirstOrDefault(b => z >= b.Elevation && z < b.Top);
            if (band == null && z < levels[0].Elevation) { band = levels[0]; what += " (below the lowest level),"; }
            if (band == null) return null;
            note = "by " + what + " Z " + SpotterState.Out(new V3(0, 0, z)).Z.ToString("0.###", ci);
            return band.Name;
        }

        /// <summary>
        /// A level name as a floor: the floor map first, then the matching model level ("Level 02" = "level 2" = "LEVEL-02",
        /// or the longest model level name it contains). Unmatched: the name itself when trustAsIs, else null.
        /// </summary>
        static string Canon(string raw, List<LevelBand> levels, List<MapRule> map, Dictionary<string, string> cache, bool trustAsIs)
        {
            string name = (raw ?? "").Trim();
            if (name.Length == 0) return null;
            string key = (trustAsIs ? "1" : "0") + name;
            string hit;
            if (cache.TryGetValue(key, out hit)) return hit;
            bool mapped = false;
            foreach (MapRule m in map)
                if (m.Pattern.IsMatch(name)) { name = m.Floor; mapped = true; break; }
            string res = null;
            if (levels.Count > 0)
            {
                string n = Norm(name);
                LevelBand b = levels.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase))
                              ?? levels.FirstOrDefault(x => Norm(x.Name) == n);
                if (b == null && n.Length >= 3)
                    b = levels.Where(x => { string ln = Norm(x.Name); return ln.Length >= 3 && Contains(n, ln); })
                              .OrderByDescending(x => Norm(x.Name).Length).FirstOrDefault();
                if (b != null) res = b.Name;
            }
            if (res == null && (mapped || trustAsIs)) res = name;
            cache[key] = res;
            return res;
        }

        /// <summary>Lower case, no spaces / - _ . , numbers without leading zeros: "Level 02" -> "level2".</summary>
        public static string Norm(string s)
        {
            StringBuilder b = new StringBuilder();
            string t = (s ?? "").ToLowerInvariant();
            for (int i = 0; i < t.Length; i++)
            {
                char c = t[i];
                if (char.IsWhiteSpace(c) || c == '-' || c == '_' || c == '.' || c == '(' || c == ')') continue;
                if (c == '0' && (b.Length == 0 || !char.IsDigit(b[b.Length - 1])) && i + 1 < t.Length && char.IsDigit(t[i + 1])) continue;
                b.Append(c);
            }
            return b.ToString();
        }

        /// <summary>The level name appears in the text as a whole token (so "level1" is not found in "level10").</summary>
        static bool Contains(string text, string level)
        {
            int i = text.IndexOf(level, StringComparison.Ordinal);
            while (i >= 0)
            {
                int end = i + level.Length;
                bool digitEnd = char.IsDigit(level[level.Length - 1]) && end < text.Length && char.IsDigit(text[end]);
                bool digitStart = char.IsDigit(level[0]) && i > 0 && char.IsDigit(text[i - 1]);
                if (!digitEnd && !digitStart) return true;
                i = text.IndexOf(level, i + 1, StringComparison.Ordinal);
            }
            return false;
        }

        /// <summary>Level / storey node above the element in the selection tree (Revit: file › level › category…; IFC: storey).</summary>
        static string TreeLevel(ModelItem it, out bool layer)
        {
            layer = false;
            if (it == null) return null;
            try
            {
                ModelItem p = it.Parent;
                for (int i = 0; p != null && i < 10; i++, p = p.Parent)
                {
                    string cls = (p.ClassDisplayName ?? "").Trim(), cn = p.ClassName ?? "";
                    if (string.Equals(cls, "Level", StringComparison.OrdinalIgnoreCase) || string.Equals(cls, "Levels", StringComparison.OrdinalIgnoreCase)
                        || cls.IndexOf("Storey", StringComparison.OrdinalIgnoreCase) >= 0 || cn.IndexOf("Storey", StringComparison.OrdinalIgnoreCase) >= 0
                        || cn.EndsWith("Level", StringComparison.OrdinalIgnoreCase))
                        return (p.DisplayName ?? "").Trim();
                }
                // Revit NWC: the level is the layer (Item > Layer), and the level node above the element is a "Layer"
                string l = Takeoff.Prop(it, "Item", "Layer");
                for (ModelItem q = it.Parent; string.IsNullOrEmpty(l) && q != null; q = q.Parent)
                {
                    if (string.Equals((q.ClassDisplayName ?? "").Trim(), "Layer", StringComparison.OrdinalIgnoreCase)) l = q.DisplayName;
                    if (string.IsNullOrEmpty(l)) l = Takeoff.Prop(q, "Item", "Layer");
                }
                if (!string.IsNullOrEmpty(l)) { layer = true; return l.Trim(); }
            }
            catch { }
            return null;
        }

        // ------------------------------------------------------------------ floor map file

        /// <summary>Opens floor_map.csv (written with examples the first time).</summary>
        public static string EnsureMapFile()
        {
            if (!File.Exists(MapFile))
            {
                Directory.CreateDirectory(SpotterState.DataFolder);
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("Name (exact or wildcard * ?),Floor,Order (optional)");
                sb.AppendLine("# One row per rule; the first matching rule wins. Lines starting with # are ignored.");
                sb.AppendLine("# It renames level / zone floor names before they are matched to the model levels:");
                sb.AppendLine("# SL-02*,Level 02,");
                sb.AppendLine("# *Ground*,Ground Floor,1");
                sb.AppendLine("# B1 - *,Basement 1,0");
                File.WriteAllText(MapFile, sb.ToString(), new UTF8Encoding(true));
            }
            return MapFile;
        }

        static List<MapRule> LoadMap()
        {
            List<MapRule> l = new List<MapRule>();
            try
            {
                if (!File.Exists(MapFile)) return l;
                using (FileStream fs = new FileStream(MapFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, true))
                {
                    sr.ReadLine();
                    string ln;
                    while ((ln = sr.ReadLine()) != null)
                    {
                        if (ln.TrimStart().StartsWith("#") || ln.Trim().Length == 0) continue;
                        string[] c = ln.Split(new[] { ',', ';', '\t' });
                        if (c.Length < 2 || c[0].Trim().Length == 0 || c[1].Trim().Length == 0) continue;
                        MapRule m = new MapRule
                        {
                            Pattern = new Regex("^" + Regex.Escape(c[0].Trim().Trim('"')).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase),
                            Floor = c[1].Trim().Trim('"')
                        };
                        double o;
                        if (c.Length > 2 && double.TryParse(c[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out o)) m.Order = o;
                        l.Add(m);
                    }
                }
            }
            catch (Exception ex) { Log.Error("floor map", ex); }
            return l;
        }
    }
}
