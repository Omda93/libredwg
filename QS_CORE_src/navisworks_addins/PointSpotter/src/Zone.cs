using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace PointSpotter
{
    public enum ZoneShape { Polygon, Rectangle, Circle, Line, Face }

    /// <summary>A finished zone: plan polygon (raw model coordinates) plus selection rules.</summary>
    public class ZoneDef
    {
        public string Name;
        /// <summary>Plan outline: closed polygon (polygon / rectangle / circle) or the open polyline of a Line zone.</summary>
        public List<V3> Vertices = new List<V3>();
        public List<V3> Picks = new List<V3>();   // the clicked / typed points
        public ZoneShape Shape;
        public double Width;                      // Line zone: corridor width (raw units)
        public bool Closed { get { return Shape != ZoneShape.Line; } }
        public bool UseZ;
        public double ZMin, ZMax;      // raw model units
        public bool AnyPart;           // false = element centre inside, true = any part of its box touches
        public bool Split;             // elements crossing the boundary: only their share inside is counted
        /// <summary>Ticked floors (null = all levels).</summary>
        public List<LevelBand> Levels;
        /// <summary>One take-off line set per level (Zone column = "zone / level").</summary>
        public bool PerLevel;
        /// <summary>Filled by Collect when levels are used: the level of each element.</summary>
        public Dictionary<ModelItem, string> LevelOf = new Dictionary<ModelItem, string>();
        public bool SkipHidden = true;
        /// <summary>Imported zone: the drawing outline it was placed from (kept in step when the zone is edited) and drawing units -> output units.</summary>
        public DxfZone Source;
        public double SourceScale = 1;
        /// <summary>Selection set / take-off made (with the settings above); Dirty = edited since (outline, height or name).</summary>
        public bool Ran, Dirty;
        /// <summary>Name of the selection set made last time (a renamed zone replaces it).</summary>
        public string LastSetName;
        /// <summary>
        /// Floors between the zones: the zone's band is its own Z up to the next floor zone's Z above (ZMin / ZMax, half open),
        /// the lowest floor may take what is below, the highest what is above. Floor = the floor name the elements get.
        /// StackZ = every floor elevation of the stack (raw), for the slab rule.
        /// </summary>
        public bool Stacked, StackBelow = true, StackAbove = true;
        /// <summary>The zone's Z is the TOP of its floor (the floor goes down to the floor below), else its bottom (level).</summary>
        public bool StackTop;
        /// <summary>The floor's elevation in the stack (one per floor, raw): bottom mode = lowest zone Z of the floor, top mode = highest.</summary>
        public double StackLevel = double.NaN;
        public string Floor;
        public List<double> StackZ;
        public const double Far = 1e12;
    }

    /// <summary>A model level (Navisworks Grids &amp; Levels) and the floor it opens: from its elevation up to the next level.</summary>
    public class LevelBand
    {
        public string Name;
        public double Elevation, Top;   // raw model units; Top = next level (or +inf)

        /// <summary>Levels of every grid system, by elevation (a name seen twice keeps the first).</summary>
        public static List<LevelBand> FromModel(Document doc)
        {
            List<LevelBand> l = new List<LevelBand>();
            try
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                LastOffset = 0;
                foreach (GridSystem gs in doc.Grids.Systems)
                {
                    // the levels can be in the model's internal coordinates (e.g. GF -2.5) while the elements are in shared ones (GF ~ 666):
                    // the shift is measured on the elements that name the level, and added
                    // the offset is a refinement: if it fails, the levels are kept as they are (never all lost)
                    double off = 0;
                    try { off = Offset(doc, gs); }
                    catch (Exception ex) { Log.Error("level offset of grid '" + gs.DisplayName + "' (levels used as they are)", ex); }
                    foreach (GridLevel gl in gs.Levels)
                        if (!string.IsNullOrEmpty(gl.DisplayName) && seen.Add(gl.DisplayName.Trim()))
                            l.Add(new LevelBand { Name = gl.DisplayName.Trim(), Elevation = gl.Elevation + off });
                }
            }
            catch (Exception ex) { Log.Error("levels", ex); }
            l.Sort((a, b) => a.Elevation.CompareTo(b.Elevation));
            for (int i = 0; i < l.Count; i++) l[i].Top = i + 1 < l.Count ? l[i + 1].Elevation : double.PositiveInfinity;
            return l;
        }

        static readonly Dictionary<string, double> offsets = new Dictionary<string, double>();
        /// <summary>Last shift added to the model levels (raw units), 0 = none; for the notes.</summary>
        public static double LastOffset;

        /// <summary>
        /// Shift between a grid system's levels and the elements' Z. Navisworks gives many levels relative to their grid system's origin
        /// (Revit internal: LEVEL 00 = -3.1) while the elements are in shared coordinates (~ 661): the origin Z is added when that puts more
        /// levels inside the model's height range than the raw values do (a grid at origin 0 or already in shared coordinates stays as it is).
        /// </summary>
        static double Offset(Document doc, GridSystem gs)
        {
            CultureInfo ci = CultureInfo.InvariantCulture;
            List<double> raw = new List<double>();
            foreach (GridLevel gl in gs.Levels) if (!string.IsNullOrEmpty(gl.DisplayName)) raw.Add(gl.Elevation);
            double oz = 0;
            try { oz = gs.Origin.Z; } catch { }
            string key = (doc.FileName ?? "") + "|" + doc.Models.Count + "|" + gs.DisplayName + "|" + oz.ToString("0.###", ci) + "|" + string.Join(",", raw.Select(x => x.ToString("0.###", ci)));
            double off;
            if (offsets.TryGetValue(key, out off)) { LastOffset = off; return off; }
            off = 0;
            double m = SpotterState.MetersPer(SpotterState.UnitsName);
            if (m <= 0) m = 1;
            if (Math.Abs(oz) * m > 0.5 && raw.Count > 0)
            {
                double[] range = ModelZRange(doc);
                if (range == null) off = oz;   // no model box: levels are relative to their grid origin
                else
                {
                    double tol = 10 / m;
                    int inRaw = raw.Count(z => z >= range[0] - tol && z <= range[1] + tol);
                    int inShift = raw.Count(z => z + oz >= range[0] - tol && z + oz <= range[1] + tol);
                    if (inShift > inRaw) off = oz;
                }
            }
            Log.Info("grid '" + gs.DisplayName + "': origin Z " + oz.ToString("0.###", ci) + ", levels " +
                     (off != 0 ? "shifted by the origin (relative to it)" : "used as they are"));
            offsets[key] = off;
            if (off != 0) LastOffset = off;
            return off;
        }

        static string rangeKey;
        static double[] rangeZ, boxXY;

        /// <summary>The whole model's plan box (raw: min X, min Y, max X, max Y); null when unknown.</summary>
        public static double[] ModelPlanBox(Document doc)
        {
            ModelZRange(doc);
            return boxXY;
        }

        /// <summary>Lowest / highest Z of the whole model (raw), from the models' root boxes; null when unknown.</summary>
        static double[] ModelZRange(Document doc)
        {
            string k = (doc.FileName ?? "") + "|" + doc.Models.Count;
            if (k == rangeKey) return rangeZ;
            double lo = double.MaxValue, hi = double.MinValue, x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            try
            {
                foreach (Model md in doc.Models)
                {
                    if (md.RootItem == null) continue;
                    BoundingBox3D b = md.RootItem.BoundingBox();
                    if (b == null || b.IsEmpty) continue;
                    lo = Math.Min(lo, b.Min.Z); hi = Math.Max(hi, b.Max.Z);
                    x0 = Math.Min(x0, b.Min.X); y0 = Math.Min(y0, b.Min.Y); x1 = Math.Max(x1, b.Max.X); y1 = Math.Max(y1, b.Max.Y);
                }
            }
            catch (Exception ex) { Log.Error("model box", ex); }
            rangeKey = k;
            rangeZ = lo <= hi ? new[] { lo, hi } : null;
            boxXY = x0 <= x1 ? new[] { x0, y0, x1, y1 } : null;
            if (rangeZ != null) Log.Info("model height range " + lo.ToString("0.###", CultureInfo.InvariantCulture) + " … " + hi.ToString("0.###", CultureInfo.InvariantCulture) + " (raw)");
            return rangeZ;
        }

        /// <summary>
        /// Level of an element among the ticked ones: its Revit level property (Level / Base Constraint /
        /// Reference Level) when it names a model level, else the floor its centre height falls in. Null = not on a ticked level.
        /// </summary>
        public static string Assign(string property, double centreZ, List<LevelBand> ticked, List<LevelBand> all)
        {
            if (!string.IsNullOrEmpty(property))
            {
                string p = property.Trim();
                LevelBand named = all.FirstOrDefault(b => string.Equals(b.Name, p, StringComparison.OrdinalIgnoreCase))
                                  ?? all.FirstOrDefault(b => p.EndsWith(b.Name, StringComparison.OrdinalIgnoreCase));
                if (named != null) return ticked.Any(b => b.Name == named.Name) ? named.Name : null;
            }
            LevelBand byZ = all.FirstOrDefault(b => centreZ >= b.Elevation && centreZ < b.Top);
            if (byZ == null && all.Count > 0 && centreZ < all[0].Elevation) byZ = all[0];   // below the lowest level (foundations)
            return byZ != null && ticked.Any(b => b.Name == byZ.Name) ? byZ.Name : null;
        }
    }

    /// <summary>The zone being drawn (vertices are picked with the normal pick tool).</summary>
    public static class ZoneState
    {
        public static bool Active;
        /// <summary>The picked / typed points of the zone being drawn.</summary>
        public static readonly List<V3> Vertices = new List<V3>();
        /// <summary>Last finished zone, kept on screen.</summary>
        public static ZoneDef Last;
        public static event EventHandler Changed;
        public static ZoneShape Shape = ZoneShape.Polygon;
        public static double Width = 1;            // Line zone width, raw units
        public static bool ShowLabels = true;      // corner labels with coordinates, like the points
        /// <summary>Zones imported from a DXF (Import Zones tab), drawn on the model with their names.</summary>
        public static readonly List<ZoneDef> Imported = new List<ZoneDef>();
        public static bool ShowImported = true;
        /// <summary>Imported zones: numbered corners with their coordinates on the model.</summary>
        public static bool ShowImportedLabels;
        /// <summary>Imported zones: their names on the model.</summary>
        public static bool ShowImportedNames = true;
        /// <summary>Imported zones selected in the list (highlighted on the model).</summary>
        public static readonly HashSet<ZoneDef> SelectedImported = new HashSet<ZoneDef>();
        /// <summary>Zone clicked on the model in Edit mode (the list selects its row).</summary>
        public static ZoneDef Picked;
        public static event Action ImportedPicked;
        public static void RaiseImportedPicked() { Action a = ImportedPicked; if (a != null) a(); }
        /// <summary>An imported zone was moved / reshaped / deleted on the model (or by undo).</summary>
        public static event Action ImportedEdited;
        public static void RaiseImportedEdited() { Action a = ImportedEdited; if (a != null) a(); }

        /// <summary>Corners of the imported zones: "Zone A-P1"… (circles: the centre), in the import colour.</summary>
        public static List<SpotPoint> ImportedCorners()
        {
            List<SpotPoint> l = new List<SpotPoint>();
            for (int zi = 0; zi < Imported.Count; zi++)
            {
                ZoneDef z = Imported[zi];
                if (z.Source != null && !z.Source.Ticked) continue;
                if (z.Shape == ZoneShape.Circle && z.Picks != null && z.Picks.Count >= 2)
                {
                    string r = "  R=" + (Radius(z.Picks) * SpotterState.UnitFactor).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                    l.Add(new SpotPoint { Number = -100000 - zi * 1000, X = z.Picks[0].X, Y = z.Picks[0].Y, Z = z.Picks[0].Z, Name = z.Name + "-Centre" + r, Snap = "ZoneImp", Shape = z.Name });
                    continue;
                }
                for (int i = 0; i < z.Vertices.Count; i++)
                {
                    V3 v = z.Vertices[i];
                    l.Add(new SpotPoint { Number = -100000 - zi * 1000 - i - 1, X = v.X, Y = v.Y, Z = v.Z, Name = z.Name + "-P" + (i + 1), Snap = "ZoneImp", Shape = z.Name, Closed = z.Closed });
                }
            }
            return l;
        }

        public static void Start()
        {
            Active = true;
            Vertices.Clear();
            Last = null;
            OnChanged();
        }

        public static void AddVertex(V3 p)
        {
            // rectangle = 2 opposite corners, circle = centre + a point on the circle: a 3rd click moves the 2nd point
            if ((Shape == ZoneShape.Rectangle || Shape == ZoneShape.Circle) && Vertices.Count >= 2) Vertices[1] = p;
            else Vertices.Add(p);
            OnChanged();
        }

        public static void SetVertices(IEnumerable<V3> pts)
        {
            Active = true;
            Last = null;
            Vertices.Clear();
            Vertices.AddRange(pts);
            OnChanged();
        }

        public static int Needed(ZoneShape s)
        {
            return s == ZoneShape.Polygon || s == ZoneShape.Face ? 3 : 2;
        }

        public static bool Ready { get { return Vertices.Count >= Needed(Shape) && Outline(Vertices, Shape).Count >= (Shape == ZoneShape.Line ? 2 : 3); } }

        /// <summary>Plan outline of a shape from its picks (closed shapes without the repeated first point).</summary>
        public static List<V3> Outline(List<V3> picks, ZoneShape shape)
        {
            List<V3> o = new List<V3>();
            if (picks.Count == 0) return o;
            switch (shape)
            {
                case ZoneShape.Rectangle:
                    if (picks.Count < 2) { o.AddRange(picks); break; }
                    double x0 = Math.Min(picks[0].X, picks[1].X), x1 = Math.Max(picks[0].X, picks[1].X);
                    double y0 = Math.Min(picks[0].Y, picks[1].Y), y1 = Math.Max(picks[0].Y, picks[1].Y), z = picks[0].Z;
                    if (x1 - x0 < 1e-9 || y1 - y0 < 1e-9) { o.AddRange(picks); break; }
                    o.Add(new V3(x0, y0, z)); o.Add(new V3(x1, y0, z)); o.Add(new V3(x1, y1, z)); o.Add(new V3(x0, y1, z));
                    break;
                case ZoneShape.Circle:
                    if (picks.Count < 2) { o.AddRange(picks); break; }
                    double r = Radius(picks);
                    if (r < 1e-9) { o.Add(picks[0]); break; }
                    for (int i = 0; i < 72; i++)
                    {
                        double a = i * Math.PI * 2 / 72;
                        o.Add(new V3(picks[0].X + r * Math.Cos(a), picks[0].Y + r * Math.Sin(a), picks[0].Z));
                    }
                    break;
                default:
                    o.AddRange(picks);
                    break;
            }
            return o;
        }

        public static double Radius(List<V3> picks)
        {
            if (picks.Count < 2) return 0;
            double dx = picks[1].X - picks[0].X, dy = picks[1].Y - picks[0].Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>Labels to draw at the zone's corners (like the numbered points): C1, C2… or the circle centre.</summary>
        public static List<SpotPoint> LabelPoints()
        {
            List<SpotPoint> l = new List<SpotPoint>();
            if (ShowImported && ShowImportedLabels) l.AddRange(ImportedCorners());
            if (!ShowLabels) return l;
            List<V3> picks = Active ? Vertices : Last != null ? Last.Picks : null;
            ZoneShape shape = Active ? Shape : Last != null ? Last.Shape : Shape;
            if (picks == null || picks.Count == 0) return l;
            string zone = Active || Last == null ? "" : Last.Name + " ";
            if (shape == ZoneShape.Circle)
            {
                string r = picks.Count >= 2 ? "  R=" + (Radius(picks) * SpotterState.UnitFactor).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) : "";
                l.Add(Label(picks[0], -1, zone + "Centre" + r));
                return l;
            }
            List<V3> pts = shape == ZoneShape.Rectangle && picks.Count >= 2 ? Outline(picks, shape) : picks;
            for (int i = 0; i < pts.Count; i++) l.Add(Label(pts[i], -(i + 1), zone + "C" + (i + 1)));
            return l;
        }

        static SpotPoint Label(V3 p, int n, string name)
        {
            return new SpotPoint { Number = n, X = p.X, Y = p.Y, Z = p.Z, Name = name, Snap = "Zone" };
        }

        public static void UndoVertex()
        {
            if (Vertices.Count > 0) Vertices.RemoveAt(Vertices.Count - 1);
            OnChanged();
        }

        public static void Cancel()
        {
            Active = false;
            Vertices.Clear();
            OnChanged();
        }

        public static void Clear()
        {
            Active = false;
            Vertices.Clear();
            Last = null;
            OnChanged();
        }

        public static void OnChanged()
        {
            if (Changed != null) Changed(null, EventArgs.Empty);
            SpotterState.Redraw();
        }
    }

    /// <summary>Finds the model elements inside a zone and stores them as a selection set.</summary>
    public static class ZoneSelector
    {
        public const string SetFolder = "ZZ_Zones";

        /// <summary>
        /// Elements (not their geometry pieces) inside the zone. For Revit models the element is the node
        /// carrying the "Element" property tab; for other formats the geometry node itself.
        /// </summary>
        public static List<ModelItem> Collect(Document doc, ZoneDef z, Action<int> progress)
        {
            if (batch) return CollectIndexed(doc, z, progress);
            List<ModelItem> result = new List<ModelItem>();
            HashSet<ModelItem> seen = new HashSet<ModelItem>();
            Dictionary<ModelItem, ModelItem> ownerCache = new Dictionary<ModelItem, ModelItem>();
            double half = z.Closed ? 0 : Math.Max(0, z.Width) / 2;
            List<LevelBand> allLevels = z.Levels != null ? LevelBand.FromModel(doc) : null;
            z.LevelOf.Clear();
            double minX = z.Vertices.Min(v => v.X) - half, maxX = z.Vertices.Max(v => v.X) + half;
            double minY = z.Vertices.Min(v => v.Y) - half, maxY = z.Vertices.Max(v => v.Y) + half;
            int scanned = 0;

            // tree walk with pruning: a group whose box misses the zone is skipped with everything under it,
            // and a Revit element (node with the "Element" tab) is taken whole without visiting its pieces
            Stack<ModelItem> stack = new Stack<ModelItem>();
            foreach (Model model in doc.Models) if (model.RootItem != null) stack.Push(model.RootItem);
            while (stack.Count > 0)
            {
                ModelItem it = stack.Pop();
                if (++scanned % 2000 == 0 && progress != null) progress(scanned);
                if (z.SkipHidden && !IncludeHiddenOnce && it.IsHidden) continue;

                BoundingBox3D b = it.BoundingBox();
                if (b == null || b.IsEmpty) continue;
                V3 mn = V3.From(b.Min), mx = V3.From(b.Max);
                if (mx.X < minX || mn.X > maxX || mx.Y < minY || mn.Y > maxY) continue;
                if (z.UseZ && (mx.Z < z.ZMin || mn.Z > z.ZMax)) continue;
                if (z.Stacked && (mx.Z < z.ZMin - StackTol || mn.Z >= z.ZMax + StackTol)) continue;

                bool element = it.PropertyCategories.FindCategoryByDisplayName("Element") != null;
                if (!element && !it.HasGeometry)
                {
                    foreach (ModelItem c in it.Children) stack.Push(c);
                    continue;
                }
                ModelItem owner = element ? it : Owner(it, ownerCache);
                if (!seen.Add(owner)) continue;
                if (owner != it)
                {
                    BoundingBox3D ob = owner.BoundingBox();
                    if (ob == null || ob.IsEmpty) continue;
                    mn = V3.From(ob.Min); mx = V3.From(ob.Max);
                }

                if (Accept(z, owner, mn, mx, half, allLevels)) result.Add(owner);
            }
            Log.Info("zone '" + z.Name + "': visited " + scanned + " nodes, " + result.Count + " elements inside");
            return result;
        }

        // ------------------------------------------------------------------ speed: batch runs (many zones)

        /// <summary>
        /// A model element and its box, listed once per batch run (instead of one tree walk per zone). The element itself is
        /// kept in Navisworks' native collection (Store) and fetched by its position: holding 780,000 .NET ModelItem wrappers
        /// made each new one slower (the Hotel NWD read took 670 s instead of 141 s).
        /// </summary>
        class Cand
        {
            public int Idx;
            public V3 Mn, Mx;
            public string Model;
            public ModelItem Item { get { return Store[Idx]; } }
        }
        static ModelItemCollection Store;   // created by BuildIndex (inside Navisworks), never at class load
        static Cand NewCand(ModelItem it, V3 mn, V3 mx, string model)
        {
            if (Store == null) Store = new ModelItemCollection();
            Store.Add(it);
            return new Cand { Idx = Store.Count - 1, Mn = mn, Mx = mx, Model = model };
        }

        /// <summary>The model file an element comes from (AR / ST / MEP…), from the model index; null when unknown.</summary>
        public static string ModelOf(ModelItem it)
        {
            Cand c;
            return indexBy != null && it != null && indexBy.TryGetValue(it, out c) ? c.Model : null;
        }

        static bool batch;
        static List<Cand> index;
        static Dictionary<ModelItem, Cand> indexBy;
        static bool indexHidden, builtThisBatch;

        /// <summary>Elements the last run saw in the whole model (every file), for the reconciliation in Checks part 4.</summary>
        public static int IndexCount { get { return index == null ? 0 : index.Count; } }

        /// <summary>This run counts the hidden elements too (the hidden-elements question before the run, Yes).</summary>
        public static bool IncludeHiddenOnce;
        /// <summary>Hidden elements left out of the last run (0 = none or they were included), for Checks part 4.</summary>
        public static int HiddenOutLast;

        /// <summary>Fast count of the model's Revit elements: visible ones and all (hidden included). ~1 s, no boxes read.</summary>
        public static void QuickCounts(Document doc, out int visible, out int all)
        {
            visible = 0; all = 0;
            try
            {
                Search s = new Search();
                s.Selection.SelectAll();
                s.Locations = SearchLocations.DescendantsAndSelf;
                s.PruneBelowMatch = true;
                s.SearchConditions.Add(SearchCondition.HasCategoryByDisplayName("Element"));
                foreach (ModelItem it in s.FindIncremental(doc, false)) visible++;
                foreach (ModelItem it in s.FindIncremental(doc, true)) all++;
            }
            catch (Exception ex) { Log.Error("hidden count", ex); }
        }

        /// <summary>Batch: the element's box from the model index (no new BoundingBox call), raw Z.</summary>
        public static bool BoxOf(ModelItem it, out double zmin, out double zmax)
        {
            Cand c;
            if (indexBy != null && it != null && indexBy.TryGetValue(it, out c)) { zmin = c.Mn.Z; zmax = c.Mx.Z; return true; }
            zmin = zmax = double.NaN;
            return false;
        }
        static Dictionary<ModelItem, List<V3>> geoCache;
        static long geoCached;
        const long GeoCacheMax = 3000000;   // vertices kept for the boundary elements (≈ 70 MB)

        /// <summary>True during a batch run: no on-screen selection per set, the model is walked once, geometry of cut elements is kept.</summary>
        public static bool Batch { get { return batch; } }

        // the model index is kept between runs on the same model (re-runs / updates start at once)
        static string indexKey;

        static string KeyOf(Document doc, bool skipHidden)
        {
            string k = (doc.FileName ?? "") + "|" + skipHidden + "|x:" + SpotterState.Settings.ExcludedFiles;
            foreach (Model m in doc.Models) k += "|" + m.FileName;
            return k;
        }

        public static void BeginBatch() { batch = true; builtThisBatch = false; geoCache = new Dictionary<ModelItem, List<V3>>(); geoCached = 0; }

        public static void EndBatch()
        {
            batch = false;
            geoCache = null;
            geoCached = 0;
        }

        /// <summary>
        /// Every element with its box. Revit models: Navisworks' own search finds the top nodes with the "Element" tab
        /// (native, fast: no property reading per node). Other models: tree walk.
        /// </summary>
        /// <summary>An appended file inside an NWD / NWF (a child of the model root named like a file).</summary>
        public static bool IsFileNode(ModelItem c)
        {
            return c != null && System.Text.RegularExpressions.Regex.IsMatch(c.DisplayName ?? "", @"\.(nwc|nwd|nwf|rvt|dwg|dxf|ifc|dgn|fbx|skp|sat|stp|step|3ds)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        public class SubModel { public string Name; public bool Hidden; public int Found; public int HiddenNodes; public bool Excluded; }

        /// <summary>The appended files of the open model (an NWD / NWF of NWC files), empty for a single model.</summary>
        public static List<string> AppendedFiles(Document doc)
        {
            List<string> l = new List<string>();
            try
            {
                foreach (Model m in doc.Models)
                    if (m.RootItem != null)
                        foreach (ModelItem c in m.RootItem.Children) if (IsFileNode(c)) l.Add(c.DisplayName);
            }
            catch { }
            return l;
        }
        /// <summary>The appended files of the last index: hidden or not, elements found (for Checks part 4).</summary>
        public static readonly List<SubModel> SubModels = new List<SubModel>();

        static List<Cand> BuildIndex(Document doc, bool skipHidden, Action<int> progress)
        {
            DateTime t0 = DateTime.Now;
            List<Cand> l = new List<Cand>();
            Store = new ModelItemCollection();   // a new index: the native store of its elements starts empty
            HashSet<ModelItem> seen = new HashSet<ModelItem>();
            int found = 0;
            List<KeyValuePair<ModelItem, string>> walk = new List<KeyValuePair<ModelItem, string>>();
            SubModels.Clear();
            foreach (Model model in doc.Models)
            {
                if (model.RootItem == null) continue;
                int before = l.Count;
                string mname = string.IsNullOrEmpty(model.FileName) ? model.RootItem.DisplayName : System.IO.Path.GetFileName(model.FileName);
                // an NWD with appended files: each file is a child of the root; the elements are labelled with their own file
                List<ModelItem> files = new List<ModelItem>();
                try { files = model.RootItem.Children.Where(c => IsFileNode(c)).ToList(); } catch { }
                Dictionary<ModelItem, ModelItem> fileOf = new Dictionary<ModelItem, ModelItem>();
                Func<ModelItem, ModelItem> top = delegate(ModelItem it)
                {
                    List<ModelItem> path = new List<ModelItem>();
                    ModelItem p = it, f = null;
                    while (p != null && p.Parent != null)
                    {
                        if (fileOf.TryGetValue(p, out f)) break;
                        path.Add(p);
                        if (p.Parent == model.RootItem) { f = p; break; }
                        p = p.Parent;
                    }
                    foreach (ModelItem q in path) fileOf[q] = f;
                    return f;
                };
                Dictionary<ModelItem, int> perFile = new Dictionary<ModelItem, int>();
                try
                {
                    // An NWD of appended files: a file / level node can carry an "Element" tab itself; with one pruned search the
                    // search stopped at it and never reached the file's real elements (40 of 42 files gave "1 element").
                    bool appended = files.Count > 0;
                    double mpu3 = SpotterState.MetersPer(SpotterState.UnitsName);
                    if (mpu3 <= 0) mpu3 = 1;
                    if (appended)
                    {
                        // v3.51: the appended files are read by their TREE, not by Navisworks' Search: searching inside some files
                        // crashes Navisworks itself (access violation in lcodapi.dll, seen on PL-A00-2000000.nwc), which no add-in
                        // can catch. Revit tree: File > Level > Category > Family > Type > element; the element is the first node
                        // that has geometry or whose child has geometry. No property is read: tested on the Hotel NWD, 42 files,
                        // 780,271 elements in about 2 minutes, no crash.
                        foreach (ModelItem f in files)
                        {
                            DateTime tf = DateTime.Now;
                            int took = 0, hidNodes = 0;
                            string fname = f.DisplayName;   // once per file, not per element
                            if (SpotterState.Settings.IsExcluded(fname))
                            {
                                // left out by choice (Files to include): not read at all - the big time saver on a federated model
                                SubModels.Add(new SubModel { Name = fname, Excluded = true });
                                Log.Info("  file '" + fname + "': left out (Files to include)");
                                continue;
                            }
                            bool fileHidden = false;
                            try { fileHidden = f.IsHidden; } catch { }
                            if (!(fileHidden && skipHidden))
                            {
                                // hidden is checked on the level / category nodes (depth 1-2) and on the elements only: asking it on
                                // every node made the read 5x slower (670 s instead of ~2 min on the Hotel NWD). No 'seen' set either:
                                // each element of a file tree is reached once.
                                Stack<KeyValuePair<ModelItem, int>> st = new Stack<KeyValuePair<ModelItem, int>>();
                                foreach (ModelItem c in f.Children) st.Push(new KeyValuePair<ModelItem, int>(c, 1));
                                while (st.Count > 0)
                                {
                                    KeyValuePair<ModelItem, int> e = st.Pop();
                                    ModelItem it = e.Key;
                                    if (++found % 2000 == 0 && progress != null) progress(found);
                                    bool elem = it.HasGeometry;
                                    if (!elem) foreach (ModelItem c in it.Children) { if (c.HasGeometry) { elem = true; break; } }
                                    if (skipHidden && (elem || e.Value <= 2) && it.IsHidden) { hidNodes++; continue; }
                                    if (!elem) { foreach (ModelItem c in it.Children) st.Push(new KeyValuePair<ModelItem, int>(c, e.Value + 1)); continue; }
                                    V3 bmn, bmx;
                                    using (BoundingBox3D b = it.BoundingBox())
                                    {
                                        if (b == null || b.IsEmpty) continue;
                                        bmn = V3.From(b.Min); bmx = V3.From(b.Max);
                                    }
                                    l.Add(NewCand(it, bmn, bmx, fname));
                                    took++;
                                }
                            }
                            perFile[f] = took;
                            SubModels.Add(new SubModel { Name = f.DisplayName, Hidden = fileHidden, Found = took, HiddenNodes = hidNodes });
                            Log.Info("  file '" + f.DisplayName + "': " + took + " elements" + (fileHidden && skipHidden ? " - HIDDEN, left out" : "") +
                                     (hidNodes > 0 ? ", " + hidNodes + " hidden parts skipped" : "") + ", " + (DateTime.Now - tf).TotalSeconds.ToString("0.0") + " s");
                        }
                        Log.Info("model '" + mname + "': " + (l.Count - before) + " elements from " + files.Count + " appended files (tree read)");
                        continue;   // next model: no search, no walk fallback needed
                    }
                    // v3.50: PRUNED searches in rounds (a search without pruning returned every geometry piece - millions - and never
                    // finished). Round 1 searches the whole model and stops at the first node with an "Element" tab. A hit that is a
                    // container (a file node, a level node right under a file, or a big node whose children are folders) is not an
                    // element: its children go to the NEXT round, all of them in ONE search. Real elements stop the search (pruned),
                    // so their geometry pieces are never visited.
                    Func<ModelItem, bool> folderLike = delegate(ModelItem a)
                    {
                        try
                        {
                            if (a.HasGeometry) return false;
                            int k = 0;
                            foreach (ModelItem c in a.Children)
                            {
                                if (!c.HasGeometry && c.Children.Any()) return true;   // a child that is itself a folder / element
                                if (++k >= 12) break;
                            }
                        }
                        catch { }
                        return false;
                    };
                    List<ModelItem> starts = new List<ModelItem> { model.RootItem };
                    int containers = 0;
                    for (int round = 1; round <= 8 && starts.Count > 0; round++)
                    {
                        DateTime tr = DateTime.Now;
                        Search s = new Search();
                        s.Selection.CopyFrom(starts);
                        s.Locations = SearchLocations.DescendantsAndSelf;
                        s.PruneBelowMatch = true;
                        s.SearchConditions.Add(SearchCondition.HasCategoryByDisplayName("Element"));
                        List<ModelItem> next = new List<ModelItem>();
                        int hits = 0, took = 0, cont = 0;
                        foreach (ModelItem it in s.FindIncremental(doc, !skipHidden))
                        {
                            hits++;
                            if (++found % 2000 == 0 && progress != null) progress(found);
                            if (!seen.Add(it)) continue;
                            BoundingBox3D b = it.BoundingBox();
                            if (b == null || b.IsEmpty) continue;
                            V3 bmn = V3.From(b.Min), bmx = V3.From(b.Max);
                            if (appended)
                            {
                                bool isCont = it == model.RootItem || IsFileNode(it) || it.Parent == null || it.Parent == model.RootItem || IsFileNode(it.Parent);
                                // a big node holding folders (level / category node of a file): a container too
                                if (!isCont && ((bmx.X - bmn.X) * mpu3 > 30 || (bmx.Y - bmn.Y) * mpu3 > 30)) isCont = folderLike(it);
                                if (isCont)
                                {
                                    cont++;
                                    try { foreach (ModelItem c in it.Children) next.Add(c); } catch { }
                                    continue;
                                }
                            }
                            string lab = mname;
                            if (appended)
                            {
                                ModelItem f = top(it);
                                if (f != null && files.Contains(f)) { int n; perFile.TryGetValue(f, out n); perFile[f] = n + 1; lab = f.DisplayName; }
                            }
                            l.Add(NewCand(it, bmn, bmx, lab));
                            took++;
                        }
                        containers += cont;
                        Log.Info("  search round " + round + ": " + starts.Count + " start node(s), " + hits + " hits, " + took + " elements, " + cont +
                                 " container node(s) opened, " + (DateTime.Now - tr).TotalSeconds.ToString("0.0") + " s");
                        if (!appended) break;
                        starts = next;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { Log.Error("model search", ex); }
                Log.Info("model '" + mname + "': " + (l.Count - before) + " elements" + (l.Count == before ? " by search, walked instead" : "") +
                         (files.Count > 0 ? " (" + files.Count + " appended files)" : ""));
                if (l.Count == before) { walk.Add(new KeyValuePair<ModelItem, string>(model.RootItem, mname)); continue; }   // no Revit elements: walk this model
                // appended files with no element found: hidden (left out, reported) or without the Revit "Element" tab (walked)
                foreach (ModelItem f in files)
                {
                    int n;
                    perFile.TryGetValue(f, out n);
                    bool hidden = false;
                    try { hidden = f.IsHidden; } catch { }
                    SubModels.Add(new SubModel { Name = f.DisplayName, Hidden = hidden, Found = n });
                    if (n > 0) continue;
                    if (hidden && skipHidden) { Log.Info("  file '" + f.DisplayName + "': hidden in Navisworks - left out (Skip hidden)"); continue; }
                    Log.Info("  file '" + f.DisplayName + "': no element with the 'Element' tab - walked");
                    walk.Add(new KeyValuePair<ModelItem, string>(f, f.DisplayName));
                }
            }
            Log.Info("batch: search found " + l.Count + " elements in " + (DateTime.Now - t0).TotalSeconds.ToString("0.0") + " s" +
                     (walk.Count > 0 ? ", " + walk.Count + " model(s) / file(s) walked" : ""));
            if (walk.Count == 0) { LogFiles(); return l; }

            Dictionary<ModelItem, ModelItem> ownerCache = new Dictionary<ModelItem, ModelItem>();
            Dictionary<string, SubModel> subBy = new Dictionary<string, SubModel>(StringComparer.OrdinalIgnoreCase);
            foreach (SubModel sm0 in SubModels) subBy[sm0.Name ?? ""] = sm0;
            Stack<KeyValuePair<ModelItem, string>> stack = new Stack<KeyValuePair<ModelItem, string>>();
            foreach (KeyValuePair<ModelItem, string> r in walk) stack.Push(r);
            int scanned = found;
            while (stack.Count > 0)
            {
                KeyValuePair<ModelItem, string> top2 = stack.Pop();
                ModelItem it = top2.Key;
                string label = top2.Value;
                if (++scanned % 2000 == 0 && progress != null) progress(scanned);
                if (skipHidden && it.IsHidden)
                {
                    SubModel smh;   // a hidden branch is left out (Skip hidden): counted so Checks part 4 can say so
                    if (subBy.TryGetValue(label, out smh)) smh.HiddenNodes++;
                    continue;
                }
                BoundingBox3D b = it.BoundingBox();
                if (b == null || b.IsEmpty) continue;
                // only geometry nodes are taken; Owner lifts each to its Revit element (cached), so the
                // property category of every tree node is not read (that was a COM call per node: slow)
                if (!it.HasGeometry)
                {
                    foreach (ModelItem c in it.Children) stack.Push(new KeyValuePair<ModelItem, string>(c, label));
                    continue;
                }
                ModelItem owner = Owner(it, ownerCache);
                if (!seen.Add(owner)) continue;
                V3 mn = V3.From(b.Min), mx = V3.From(b.Max);
                if (owner != it)
                {
                    BoundingBox3D ob = owner.BoundingBox();
                    if (ob == null || ob.IsEmpty) continue;
                    mn = V3.From(ob.Min); mx = V3.From(ob.Max);
                }
                l.Add(NewCand(owner, mn, mx, label));
            }
            Log.Info("batch: model indexed, " + scanned + " nodes, " + l.Count + " elements, " + (DateTime.Now - t0).TotalSeconds.ToString("0.0") + " s");
            // the walked files' counts into Checks part 4 (the search already filled the others)
            Dictionary<string, int> perLabel = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (Cand c in l) { int v; perLabel.TryGetValue(c.Model ?? "", out v); perLabel[c.Model ?? ""] = v + 1; }
            foreach (SubModel sm in SubModels) { int v; if (sm.Found == 0 && perLabel.TryGetValue(sm.Name ?? "", out v)) sm.Found = v; }
            LogFiles();
            return l;
        }

        /// <summary>One log line with every appended file and the elements it gave (HIDDEN = skipped): the first thing to read when quantities look low.</summary>
        static void LogFiles()
        {
            if (SubModels.Count == 0) return;
            Log.Info("  files seen: " + string.Join(", ", SubModels.Select(s2 => s2.Name + " " + (s2.Excluded ? "LEFT OUT" : s2.Found.ToString()) + (s2.Hidden ? " HIDDEN" : "") +
                     (s2.HiddenNodes > 0 ? " (+" + s2.HiddenNodes + " hidden parts skipped)" : ""))));
        }

        static void EnsureIndex(Document doc, bool skipHidden, Action<int> progress)
        {
            string key = KeyOf(doc, skipHidden);
            // hidden elements change between runs: with "skip hidden" the index is built again on every run
            bool stale = index == null || key != indexKey || (skipHidden && !builtThisBatch) || (index.Count > 0 && index[0].Item.IsDisposed);
            if (!stale) return;
            index = null; indexKey = null; indexBy = null;
            index = BuildIndex(doc, skipHidden, progress);
            indexKey = key;
            builtThisBatch = true;
            indexHidden = skipHidden;
            // filled as the zones collect their elements (not for the whole model: 780,000 .NET wrappers at once is the slow path)
            indexBy = new Dictionary<ModelItem, Cand>();
        }

        /// <summary>
        /// Check sets: the model elements whose box centre is inside one of the zones in plan and within the zones' heights
        /// (lowest band bottom … highest band top). Whatever of these was not counted is a gap.
        /// </summary>
        public static List<ModelItem> InZonesArea(Document doc, List<ZoneDef> zones, Action<int> progress)
        {
            List<ModelItem> l = new List<ModelItem>();
            zones = zones.Where(z => z.Closed && z.Vertices.Count >= 3).ToList();
            if (zones.Count == 0) return l;
            EnsureIndex(doc, zones[0].SkipHidden && !IncludeHiddenOnce, progress);
            double z0 = zones.Min(z => z.Stacked || z.UseZ ? z.ZMin : double.NegativeInfinity), z1 = zones.Max(z => z.Stacked || z.UseZ ? z.ZMax : double.PositiveInfinity);
            double minX = zones.Min(z => z.Vertices.Min(v => v.X)), maxX = zones.Max(z => z.Vertices.Max(v => v.X));
            double minY = zones.Min(z => z.Vertices.Min(v => v.Y)), maxY = zones.Max(z => z.Vertices.Max(v => v.Y));
            foreach (Cand c in index)
            {
                double cx = (c.Mn.X + c.Mx.X) / 2, cy = (c.Mn.Y + c.Mx.Y) / 2, cz = (c.Mn.Z + c.Mx.Z) / 2;
                if (cx < minX || cx > maxX || cy < minY || cy > maxY || cz < z0 || cz >= z1) continue;
                foreach (ZoneDef z in zones)
                    if (InPolygon(cx, cy, z.Vertices)) { l.Add(c.Item); break; }
            }
            return l;
        }

        static List<ModelItem> CollectIndexed(Document doc, ZoneDef z, Action<int> progress)
        {
            EnsureIndex(doc, z.SkipHidden && !IncludeHiddenOnce, progress);
            List<ModelItem> result = new List<ModelItem>();
            double half = z.Closed ? 0 : Math.Max(0, z.Width) / 2;
            List<LevelBand> allLevels = z.Levels != null ? LevelBand.FromModel(doc) : null;
            z.LevelOf.Clear();
            double minX = z.Vertices.Min(v => v.X) - half, maxX = z.Vertices.Max(v => v.X) + half;
            double minY = z.Vertices.Min(v => v.Y) - half, maxY = z.Vertices.Max(v => v.Y) + half;
            foreach (Cand c in index)
            {
                V3 mn = c.Mn, mx = c.Mx;
                if (mx.X < minX || mn.X > maxX || mx.Y < minY || mn.Y > maxY) continue;
                if (z.UseZ && (mx.Z < z.ZMin || mn.Z > z.ZMax)) continue;
                if (z.Stacked && (mx.Z < z.ZMin - StackTol || mn.Z >= z.ZMax + StackTol)) continue;
                ModelItem ci = c.Item;   // fetched from the native store only for boxes near the zone
                if (Accept(z, ci, mn, mx, half, allLevels)) { result.Add(ci); indexBy[ci] = c; }
            }
            Log.Info("zone '" + z.Name + "': " + result.Count + " elements inside (model index of " + index.Count + ")");
            return result;
        }

        /// <summary>Is the element (its box) in the zone: plan rule (centre / touching / corridor), height band, floors, floors between the zones.</summary>
        static bool Accept(ZoneDef z, ModelItem owner, V3 mn, V3 mx, double half, List<LevelBand> allLevels)
        {
                bool inside;
                V3 cc = (mn + mx) * 0.5;
                if (z.Stacked)
                {
                    // floors between the zones: thin elements (slabs) by the level at their top, the rest by centre / box in the band
                    double rz;
                    bool thin = StackRef(z, mn.Z, mx.Z, out rz);
                    bool zin = thin || !z.AnyPart ? InBand(z, thin ? rz : cc.Z) : mx.Z > z.ZMin && mn.Z < z.ZMax;
                    if (!zin) return false;
                    if (!z.Closed) inside = (z.AnyPart ? RectToPolyline(mn.X, mn.Y, mx.X, mx.Y, z.Vertices) : PointToPolyline(cc.X, cc.Y, z.Vertices)) <= half;
                    else inside = z.AnyPart ? RectTouchesPolygon(mn.X, mn.Y, mx.X, mx.Y, z.Vertices) : InPolygon(cc.X, cc.Y, z.Vertices);
                    return inside;
                }
                if (!z.Closed)
                    // Line zone (corridor): element centre / box within half the width of the polyline
                    inside = (z.AnyPart ? RectToPolyline(mn.X, mn.Y, mx.X, mx.Y, z.Vertices) : PointToPolyline(cc.X, cc.Y, z.Vertices)) <= half
                             && (z.AnyPart || !z.UseZ || (cc.Z >= z.ZMin && cc.Z <= z.ZMax));
                else if (z.AnyPart) inside = RectTouchesPolygon(mn.X, mn.Y, mx.X, mx.Y, z.Vertices);
                else inside = InPolygon(cc.X, cc.Y, z.Vertices) && (!z.UseZ || (cc.Z >= z.ZMin && cc.Z <= z.ZMax));
                if (inside && z.Levels != null)
                {
                    string lvl = LevelBand.Assign(Takeoff.LevelName(owner), cc.Z, z.Levels, allLevels);
                    if (lvl == null) return false;
                    z.LevelOf[owner] = lvl;
                }
                return inside;
        }

        /// <summary>Raw-unit tolerance of the floor stack (slab rule), from Floor options.</summary>
        static double StackTol
        {
            get
            {
                double m = SpotterState.MetersPer(SpotterState.UnitsName);
                return Math.Max(0, SpotterState.Settings.FloorSlabTol) / (m > 0 ? m : 1);
            }
        }

        /// <summary>Z inside the zone's floor band (from its level, up to the next level).</summary>
        public static bool InBand(ZoneDef z, double zz)
        {
            return zz >= z.ZMin && zz < z.ZMax;
        }

        /// <summary>
        /// Floors between the zones: an element at most 1 m high whose top is at a floor level (within the slab tolerance) is a slab /
        /// finish of that floor: its reference Z is just above that level. Returns true for such elements.
        /// </summary>
        public static bool StackRef(ZoneDef z, double bottom, double top, out double refZ)
        {
            refZ = (bottom + top) / 2;
            if (!SpotterState.Settings.FloorSlabRule || z.StackZ == null || z.StackZ.Count == 0) return false;
            double m = SpotterState.MetersPer(SpotterState.UnitsName);
            if (m <= 0) m = 1;
            if (top - bottom > 1.0 / m) return false;
            double tol = StackTol, best = double.NaN;
            foreach (double e in z.StackZ) if (Math.Abs(top - e) <= tol && (double.IsNaN(best) || Math.Abs(top - e) < Math.Abs(top - best))) best = e;
            if (double.IsNaN(best)) return false;
            refZ = best + 0.001 / m;
            return true;
        }

        /// <summary>The elements behind a selection (geometry pieces resolved to their Revit element), no duplicates.</summary>
        public static List<ModelItem> Owners(IEnumerable<ModelItem> items)
        {
            Dictionary<ModelItem, ModelItem> cache = new Dictionary<ModelItem, ModelItem>();
            HashSet<ModelItem> seen = new HashSet<ModelItem>();
            List<ModelItem> result = new List<ModelItem>();
            foreach (ModelItem it in items)
            {
                ModelItem o = Owner(it, cache);
                // a group node (a compact set's parent, a category / level picked in the tree): its elements, not the node itself
                if (o == it && IsGroupNode(it))
                {
                    foreach (ModelItem e in ElementsUnder(it)) if (seen.Add(e)) result.Add(e);
                    continue;
                }
                if (seen.Add(o)) result.Add(o);
            }
            return result;
        }

        /// <summary>No "Element" tab on it or above it, no geometry of its own, and children: a folder of the tree (file, level, category…).</summary>
        static bool IsGroupNode(ModelItem it)
        {
            try { return !it.HasGeometry && it.PropertyCategories.FindCategoryByDisplayName("Element") == null && it.Children.Any(); }
            catch { return false; }
        }

        /// <summary>The elements under a group node: the top nodes with the "Element" tab (Revit), else the pieces with geometry.</summary>
        static List<ModelItem> ElementsUnder(ModelItem it)
        {
            // by the tree, not by Navisworks' Search (a search inside some files crashes Navisworks): the element is the first
            // node that has geometry or whose child has geometry
            List<ModelItem> l = new List<ModelItem>();
            try
            {
                Stack<ModelItem> st = new Stack<ModelItem>();
                st.Push(it);
                while (st.Count > 0)
                {
                    ModelItem a = st.Pop();
                    bool elem = a.HasGeometry;
                    if (!elem) foreach (ModelItem c in a.Children) { if (c.HasGeometry) { elem = true; break; } }
                    if (elem) { l.Add(a); continue; }
                    foreach (ModelItem c in a.Children) st.Push(c);
                }
            }
            catch (Exception ex) { Log.Error("elements under " + it.DisplayName, ex); }
            return l;
        }

        // ------------------------------------------------------------------ compact selection sets

        /// <summary>Sets left as they were in this run (same elements): counted for the log.</summary>
        public static int unchangedSets;

        /// <summary>Did the set already hold exactly these items?</summary>
        static bool SameItems(SelectionSet old, ModelItemCollection now)
        {
            try
            {
                if (old == null || now == null || !old.HasExplicitModelItems) return false;
                ModelItemCollection oc = old.ExplicitModelItems;
                if (oc == null || oc.Count != now.Count) return false;
                HashSet<ModelItem> hs = new HashSet<ModelItem>(oc);
                foreach (ModelItem m in now) if (!hs.Contains(m)) return false;
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Compact set (Settings.SetsCompact): when every child of a tree node is in the set, the node goes in instead of its children,
        /// up the tree level by level (never a model's own root). A zone of 100 000 elements is then stored as a few thousand nodes:
        /// faster to save / select, lighter NWF. Reading a set back (Resume, Sets tab take-off) expands the nodes to their elements again.
        /// Note: an element added later under such a node (model update) is in the set too.
        /// </summary>
        public static ModelItemCollection Compact(ModelItemCollection coll)
        {
            if (coll == null || !SpotterState.Settings.SetsCompact || coll.Count < 50) return coll;
            try
            {
                List<ModelItem> res = CompactItems(coll);
                if (res.Count >= coll.Count) return coll;
                ModelItemCollection c = new ModelItemCollection();
                c.AddRange(res);
                return c;
            }
            catch (Exception ex) { Log.Error("compact set", ex); return coll; }
        }

        /// <summary>The compaction itself (tree parents through ParentOf / ChildrenOf, so it can be tested without Navisworks).</summary>
        public static List<T> CompactItems<T>(IEnumerable<T> items, Func<T, T> parentOf, Func<T, IEnumerable<T>> childrenOf) where T : class
        {
            HashSet<T> s = new HashSet<T>(items);
            for (int pass = 0; pass < 12; pass++)
            {
                bool changed = false;
                Dictionary<T, List<T>> byParent = new Dictionary<T, List<T>>();
                foreach (T it in s)
                {
                    T p = parentOf(it);
                    if (p == null || parentOf(p) == null) continue;   // never collapse into a model's root
                    List<T> l;
                    if (!byParent.TryGetValue(p, out l)) byParent[p] = l = new List<T>();
                    l.Add(it);
                }
                foreach (KeyValuePair<T, List<T>> kv in byParent)
                {
                    if (s.Contains(kv.Key)) continue;
                    int n = 0;
                    bool all = true;
                    foreach (T c in childrenOf(kv.Key)) { n++; if (!s.Contains(c)) { all = false; break; } }
                    if (!all || n == 0 || n != kv.Value.Count) continue;
                    foreach (T c in kv.Value) s.Remove(c);
                    s.Add(kv.Key);
                    changed = true;
                }
                if (!changed) break;
            }
            return s.ToList();
        }

        static List<ModelItem> CompactItems(ModelItemCollection coll)
        {
            return CompactItems<ModelItem>(coll, delegate(ModelItem m) { return m.Parent; }, delegate(ModelItem m) { return m.Children; });
        }

        static ModelItem Owner(ModelItem it, Dictionary<ModelItem, ModelItem> cache)
        {
            ModelItem found;
            if (cache.TryGetValue(it, out found)) return found;
            ModelItem owner = null;
            List<ModelItem> chain = new List<ModelItem>();
            for (ModelItem a = it; a != null; a = a.Parent)
            {
                if (cache.TryGetValue(a, out found)) { owner = found; break; }
                if (IsFileNode(a)) break;   // a file / container node is never the owner (its box is the whole file)
                chain.Add(a);
                if (a.PropertyCategories.FindCategoryByDisplayName("Element") != null) { owner = a; break; }
            }
            if (owner != null) foreach (ModelItem c in chain) cache[c] = owner;   // the whole path cached: one category read per branch
            else { owner = it; cache[it] = it; }   // no element above: the node is its own owner (ancestors stay uncached)
            return owner;
        }

        /// <summary>Ray casting, plan (X, Y) only.</summary>
        public static bool InPolygon(double x, double y, List<V3> poly)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                double xi = poly[i].X, yi = poly[i].Y, xj = poly[j].X, yj = poly[j].Y;
                if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
            }
            return inside;
        }

        /// <summary>
        /// Share (0..1) of each element that lies inside the zone, for splitting elements that cross the
        /// boundary between zones. Boxes fully inside count 1; the others are measured on their real geometry:
        /// every triangle is sampled on a small grid and weighted by its area, so a wall half inside gets ~0.5.
        /// </summary>
        public static Dictionary<ModelItem, double> Shares(List<ModelItem> items, ZoneDef z, Action<int> progress)
        {
            Dictionary<ModelItem, double> r = new Dictionary<ModelItem, double>();
            double half = z.Closed ? 0 : z.Width / 2;
            double curC = 0, mpu = SpotterState.MetersPer(SpotterState.UnitsName), nudge = 0.005 / (mpu > 0 ? mpu : 1);
            Func<double, double, double, bool> inside = delegate(double x, double y, double zz)
            {
                // a face lying on a floor plane (wall top / bottom) belongs to the element's own side of it
                if (z.Stacked) { if (!InBand(z, zz + (curC > zz ? nudge : curC < zz ? -nudge : 0))) return false; }
                else if (z.UseZ && (zz < z.ZMin || zz > z.ZMax)) return false;
                return z.Closed ? InPolygon(x, y, z.Vertices) : PointToPolyline(x, y, z.Vertices) <= half;
            };
            // slabs of a stacked floor: not cut by the floor planes, only by the plan outline
            Func<double, double, double, bool> inPlan = delegate(double x, double y, double zz)
            {
                return z.Closed ? InPolygon(x, y, z.Vertices) : PointToPolyline(x, y, z.Vertices) <= half;
            };
            double angle = SpotterState.Settings.FeatureAngle;
            int n = 0;
            // the window is refreshed (Stop checked) at most ~6 times a second, not per element: DoEvents per element cost minutes
            DateTime lastTick = DateTime.MinValue;
            Action<int> tick = delegate(int k)
            {
                if (progress == null) return;
                DateTime now = DateTime.Now;
                if ((now - lastTick).TotalMilliseconds < 150) return;
                lastTick = now;
                progress(k);
            };
            bool precise = SpotterState.Settings.PreciseSplit;
            foreach (ModelItem it in items)
            {
                tick(++n);
                // the box from the model index (no new call into Navisworks per element), else read it
                V3 mn, mx;
                Cand ic;
                if (indexBy != null && indexBy.TryGetValue(it, out ic)) { mn = ic.Mn; mx = ic.Mx; }
                else
                {
                    using (BoundingBox3D b = it.BoundingBox())
                    {
                        if (b == null || b.IsEmpty) { r[it] = 1; continue; }
                        mn = V3.From(b.Min); mx = V3.From(b.Max);
                    }
                }
                curC = (mn.Z + mx.Z) / 2;
                double rz;
                if (z.Stacked && StackRef(z, mn.Z, mx.Z, out rz))
                {
                    if (!InBand(z, rz)) { r[it] = 0; continue; }
                    bool planIn = inPlan(mn.X, mn.Y, 0) && inPlan(mx.X, mn.Y, 0) && inPlan(mx.X, mx.Y, 0) && inPlan(mn.X, mx.Y, 0)
                                  && (!z.Closed || !BoxCrossesPolygon(mn.X, mn.Y, mx.X, mx.Y, z.Vertices));
                    if (!planIn && precise && progress != null) progress(n);   // before the slow geometry read: Stop reacts element by element
                    r[it] = planIn ? 1 : GeometryShare(it, angle, inPlan, mn, mx);
                    continue;
                }
                bool allIn = inside(mn.X, mn.Y, mn.Z) && inside(mx.X, mn.Y, mn.Z) && inside(mx.X, mx.Y, mx.Z) && inside(mn.X, mx.Y, mx.Z)
                             && (!z.Closed || !BoxCrossesPolygon(mn.X, mn.Y, mx.X, mx.Y, z.Vertices)) && (!z.UseZ || (mn.Z >= z.ZMin && mx.Z <= z.ZMax))
                             && (!z.Stacked || (mn.Z >= z.ZMin && mx.Z < z.ZMax));
                if (allIn) { r[it] = 1; continue; }
                // cut ONLY by the horizontal planes (in plan it is fully inside the outline): the share is the height
                // fraction inside the band - the stated rule ("a wall crossing a floor plane is shared by its height"),
                // with no geometry read over COM (which took seconds per element and made the split the slow part)
                if ((z.Stacked || z.UseZ) && z.Closed &&
                    inPlan(mn.X, mn.Y, 0) && inPlan(mx.X, mn.Y, 0) && inPlan(mx.X, mx.Y, 0) && inPlan(mn.X, mx.Y, 0) &&
                    !BoxCrossesPolygon(mn.X, mn.Y, mx.X, mx.Y, z.Vertices))
                {
                    double span = mx.Z - mn.Z, inZ = Math.Min(mx.Z, z.ZMax) - Math.Max(mn.Z, z.ZMin);
                    r[it] = span <= 1e-9 ? (inZ >= 0 ? 1 : 0) : Math.Max(0, Math.Min(span, inZ)) / span;
                    continue;
                }
                if (precise && progress != null) progress(n);   // before the slow geometry read: Stop reacts element by element
                r[it] = GeometryShare(it, angle, inside, mn, mx);
            }
            return r;
        }

        /// <summary>Share of the box, sampled in plan AND in height (a column across two floors is shared by its height).</summary>
        static double BoxShare(Func<double, double, double, bool> inside, V3 mn, V3 mx)
        {
            int s = 0, h = 0;
            for (int i = 0; i < 10; i++)
                for (int j = 0; j < 10; j++)
                    for (int k = 0; k < 8; k++)
                    {
                        s++;
                        if (inside(mn.X + (mx.X - mn.X) * (i + 0.5) / 10, mn.Y + (mx.Y - mn.Y) * (j + 0.5) / 10, mn.Z + (mx.Z - mn.Z) * (k + 0.5) / 8)) h++;
                    }
            return (double)h / s;
        }

        static double GeometryShare(ModelItem it, double angle, Func<double, double, double, bool> inside, V3 mn, V3 mx)
        {
            // batch: an element cut by several zones is read from the model once
            List<V3> cached;
            if (geoCache != null && geoCache.TryGetValue(it, out cached) && cached.Count >= 3)
            {
                double[] cs = TrisShare(cached, inside);
                if (cs[0] > 0) return cs[1] / cs[0];
            }
            // default: the box sample (800 points in plan and height). Reading the real geometry over COM costs 1-2 s per element:
            // on a full federated model thousands of elements cross the zone outlines, which turned a run into an hour.
            // Floor options › 'Precise split (slow)' reads the geometry again.
            if (!SpotterState.Settings.PreciseSplit) return BoxShare(inside, mn, mx);
            // small elements (pipe fittings, valves, boxes…): the box sample is as good as reading the real
            // geometry over COM (seconds per element) - the big win on MEP-heavy models
            double mpu2 = SpotterState.MetersPer(SpotterState.UnitsName);
            if (mpu2 <= 0) mpu2 = 1;
            if ((mx.X - mn.X) * mpu2 < 0.6 && (mx.Y - mn.Y) * mpu2 < 0.6 && (mx.Z - mn.Z) * mpu2 < 0.6)
                return BoxShare(inside, mn, mx);
            // building-sized boxes (a whole-file node, a site element): never read that much geometry over COM
            if ((mx.X - mn.X) * mpu2 > 80 || (mx.Y - mn.Y) * mpu2 > 80 || (mx.Z - mn.Z) * mpu2 > 40)
                return BoxShare(inside, mn, mx);
            List<V3> keep = geoCache != null && geoCached < GeoCacheMax ? new List<V3>() : null;
            double tot = 0, inn = 0;
            List<V3> tris = new List<V3>(), edges = new List<V3>();
            int pieces = 0;
            foreach (ModelItem g in it.DescendantsAndSelf)
            {
                if (!g.HasGeometry || ++pieces > 300) continue;
                tris.Clear(); edges.Clear();
                try { if (Snapper.ExportGeometry(g, angle, tris, edges) != null) continue; }
                catch { continue; }
                double[] ti = TrisShare(tris, inside);
                tot += ti[0];
                inn += ti[1];
                if (keep != null) keep.AddRange(tris);
            }
            if (keep != null && keep.Count >= 3) { geoCache[it] = keep; geoCached += keep.Count; }
            if (tot > 0) return inn / tot;
            // no readable geometry
            return BoxShare(inside, mn, mx);
        }

        /// <summary>{ total area, area inside } of triangles, each sampled on a 91-point grid (only boundary elements get here).</summary>
        public static double[] TrisShare(List<V3> tris, Func<double, double, double, bool> inside)
        {
            double tot = 0, inn = 0;
            for (int t = 0; t + 2 < tris.Count; t += 3)
            {
                V3 a = tris[t], b = tris[t + 1], c = tris[t + 2];
                double area = (b - a).Cross(c - a).Length / 2;
                if (area <= 0) continue;
                tot += area;
                inn += area * TriFraction(a, b, c, inside, 7);
            }
            // a cut element: share by VOLUME (the surface over-counts the end faces of short, thick elements: footings, columns)
            if (tot > 0 && inn > 0 && inn < tot)
            {
                double v = VolumeShare(tris, inside);
                if (!double.IsNaN(v)) inn = tot * v;
            }
            return new[] { tot, inn };
        }

        /// <summary>
        /// Part of a closed element's VOLUME inside the zone: vertical rays on a grid over its plan box, each ray's in-solid
        /// intervals (pairs of hits), and the part of every interval inside the zone (found by sampling + bisection, so floor
        /// planes are exact). NaN when the mesh is not closed (odd hits on too many rays), too heavy, or flat: the surface share is kept then.
        /// </summary>
        public static double VolumeShare(List<V3> tris, Func<double, double, double, bool> inside)
        {
            int nt = tris.Count / 3;
            if (nt < 4 || nt > 20000) return double.NaN;
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (V3 p in tris) { x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y); x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y); }
            double w = x1 - x0, h = y1 - y0;
            if (w <= 1e-9 || h <= 1e-9) return double.NaN;
            int budget = nt > 4000 ? 256 : nt > 600 ? 1024 : 6400;
            int nx = Math.Max(4, (int)Math.Round(Math.Sqrt(budget * w / h))), ny = Math.Max(4, (int)Math.Round(Math.Sqrt(budget * h / w)));
            nx = Math.Min(nx, 400); ny = Math.Min(ny, 400);
            double tot = 0, inn = 0; int rays = 0, bad = 0;
            List<double> hits = new List<double>();
            for (int i = 0; i < nx; i++)
            for (int j = 0; j < ny; j++)
            {
                double px = x0 + (i + 0.5) * w / nx + w * 1e-7, py = y0 + (j + 0.5) * h / ny + h * 1.3e-7;
                hits.Clear();
                for (int t = 0; t + 2 < tris.Count; t += 3)
                {
                    V3 a = tris[t], b = tris[t + 1], c = tris[t + 2];
                    double d = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                    if (Math.Abs(d) < 1e-14) continue;
                    double u = ((px - a.X) * (c.Y - a.Y) - (c.X - a.X) * (py - a.Y)) / d;
                    double v = ((b.X - a.X) * (py - a.Y) - (px - a.X) * (b.Y - a.Y)) / d;
                    if (u < 0 || v < 0 || u + v > 1) continue;
                    hits.Add(a.Z + u * (b.Z - a.Z) + v * (c.Z - a.Z));
                }
                if (hits.Count == 0) continue;
                hits.Sort();
                // the same face hit twice (shared edges, duplicated faces): one hit
                List<double> hz = new List<double>();
                foreach (double z in hits) if (hz.Count == 0 || z - hz[hz.Count - 1] > 1e-6) hz.Add(z);
                rays++;
                if (hz.Count % 2 != 0) { bad++; continue; }
                for (int k = 0; k + 1 < hz.Count; k += 2)
                {
                    double za = hz[k], zb = hz[k + 1], len = zb - za;
                    if (len <= 0) continue;
                    tot += len;
                    inn += len * SegmentInside(px, py, za, zb, inside);
                }
            }
            if (rays == 0 || tot <= 0 || bad > rays / 10) return double.NaN;
            return Math.Max(0, Math.Min(1, inn / tot));
        }

        /// <summary>Part of a vertical segment inside the zone: 16 samples, each change of state refined by bisection.</summary>
        static double SegmentInside(double x, double y, double za, double zb, Func<double, double, double, bool> inside)
        {
            const int n = 16;
            double step = (zb - za) / n;
            bool[] st = new bool[n + 1];
            for (int k = 0; k <= n; k++) st[k] = inside(x, y, za + k * step);
            double sum = 0;
            for (int k = 0; k < n; k++)
            {
                if (st[k] == st[k + 1]) { if (st[k]) sum += step; continue; }
                double lo = za + k * step, hi = lo + step;
                for (int it = 0; it < 20; it++) { double m = (lo + hi) / 2; if (inside(x, y, m) == st[k]) lo = m; else hi = m; }
                sum += st[k] ? lo - (za + k * step) : (za + (k + 1) * step) - lo;
            }
            return sum / (zb - za);
        }

        /// <summary>
        /// Part of a triangle inside the zone. Triangles whose corners / edge midpoints / centre all agree are
        /// wholly in or out; mixed ones are split in 4 and refined only along the boundary (up to 4^depth pieces).
        /// </summary>
        static double TriFraction(V3 a, V3 b, V3 c, Func<double, double, double, bool> inside, int depth)
        {
            V3 ab = (a + b) * 0.5, bc = (b + c) * 0.5, ca = (c + a) * 0.5, g = (a + b + c) * (1.0 / 3);
            V3[] probe = { a, b, c, ab, bc, ca, g };
            int hit = 0;
            foreach (V3 p in probe) if (inside(p.X, p.Y, p.Z)) hit++;
            if (hit == 0) return 0;
            if (hit == probe.Length) return 1;
            if (depth == 0) return (double)hit / probe.Length;
            return (TriFraction(a, ab, ca, inside, depth - 1) + TriFraction(ab, b, bc, inside, depth - 1) +
                    TriFraction(ca, bc, c, inside, depth - 1) + TriFraction(ab, bc, ca, inside, depth - 1)) / 4;
        }

        internal static bool BoxCrossesPolygon(double x0, double y0, double x1, double y1, List<V3> poly)
        {
            double[][] edges = { new[] { x0, y0, x1, y0 }, new[] { x1, y0, x1, y1 }, new[] { x1, y1, x0, y1 }, new[] { x0, y1, x0, y0 } };
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if (poly[i].X > x0 && poly[i].X < x1 && poly[i].Y > y0 && poly[i].Y < y1) return true;
                foreach (double[] e in edges)
                    if (SegmentsCross(poly[j].X, poly[j].Y, poly[i].X, poly[i].Y, e[0], e[1], e[2], e[3])) return true;
            }
            return false;
        }

        /// <summary>Plan distance from a point to a polyline.</summary>
        public static double PointToPolyline(double x, double y, List<V3> pl)
        {
            if (pl.Count == 1) return Math.Sqrt((x - pl[0].X) * (x - pl[0].X) + (y - pl[0].Y) * (y - pl[0].Y));
            double best = double.MaxValue;
            for (int i = 0; i + 1 < pl.Count; i++) best = Math.Min(best, SegDist(x, y, pl[i].X, pl[i].Y, pl[i + 1].X, pl[i + 1].Y));
            return best;
        }

        /// <summary>Plan distance from an axis-aligned box to a polyline (0 when they overlap).</summary>
        public static double RectToPolyline(double x0, double y0, double x1, double y1, List<V3> pl)
        {
            double best = double.MaxValue;
            double[][] edges = { new[] { x0, y0, x1, y0 }, new[] { x1, y0, x1, y1 }, new[] { x1, y1, x0, y1 }, new[] { x0, y1, x0, y0 } };
            foreach (V3 v in pl) if (v.X >= x0 && v.X <= x1 && v.Y >= y0 && v.Y <= y1) return 0;
            for (int i = 0; i + 1 < pl.Count; i++)
            {
                double ax = pl[i].X, ay = pl[i].Y, bx = pl[i + 1].X, by = pl[i + 1].Y;
                foreach (double[] e in edges)
                {
                    if (SegmentsCross(ax, ay, bx, by, e[0], e[1], e[2], e[3])) return 0;
                    best = Math.Min(best, Math.Min(Math.Min(SegDist(ax, ay, e[0], e[1], e[2], e[3]), SegDist(bx, by, e[0], e[1], e[2], e[3])),
                                                   Math.Min(SegDist(e[0], e[1], ax, ay, bx, by), SegDist(e[2], e[3], ax, ay, bx, by))));
                }
            }
            return best;
        }

        static double SegDist(double px, double py, double ax, double ay, double bx, double by)
        {
            double vx = bx - ax, vy = by - ay, l2 = vx * vx + vy * vy;
            double t = l2 > 0 ? Math.Max(0, Math.Min(1, ((px - ax) * vx + (py - ay) * vy) / l2)) : 0;
            double dx = px - (ax + vx * t), dy = py - (ay + vy * t);
            return Math.Sqrt(dx * dx + dy * dy);
        }

        static bool RectTouchesPolygon(double x0, double y0, double x1, double y1, List<V3> poly)
        {
            if (InPolygon(x0, y0, poly) || InPolygon(x1, y0, poly) || InPolygon(x1, y1, poly) || InPolygon(x0, y1, poly)) return true;
            foreach (V3 v in poly) if (v.X >= x0 && v.X <= x1 && v.Y >= y0 && v.Y <= y1) return true;
            double[][] edges = { new[] { x0, y0, x1, y0 }, new[] { x1, y0, x1, y1 }, new[] { x1, y1, x0, y1 }, new[] { x0, y1, x0, y0 } };
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                foreach (double[] e in edges)
                    if (SegmentsCross(poly[j].X, poly[j].Y, poly[i].X, poly[i].Y, e[0], e[1], e[2], e[3])) return true;
            return false;
        }

        static bool SegmentsCross(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
        {
            double d1 = Cross(cx, cy, dx, dy, ax, ay), d2 = Cross(cx, cy, dx, dy, bx, by);
            double d3 = Cross(ax, ay, bx, by, cx, cy), d4 = Cross(ax, ay, bx, by, dx, dy);
            return ((d1 > 0) != (d2 > 0)) && ((d3 > 0) != (d4 > 0));
        }

        static double Cross(double ax, double ay, double bx, double by, double px, double py)
        {
            return (bx - ax) * (py - ay) - (by - ay) * (px - ax);
        }

        /// <summary>Saves the elements as selection set "Zone - name" in folder ZZ_Zones and selects them.</summary>
        public static string SaveSelectionSet(Document doc, string zoneName, List<ModelItem> items)
        {
            return SaveSelectionSet(doc, zoneName, items, false);
        }

        /// <summary>exactName: the set is called zoneName itself (imported zones named after their layer).</summary>
        public static string SaveSelectionSet(Document doc, string zoneName, List<ModelItem> items, bool exactName)
        {
            ModelItemCollection coll = new ModelItemCollection();
            coll.AddRange(items);
            // a batch run does not select every set on screen (selecting 100 000s of items is slow); one zone still is selected
            if (!batch) doc.CurrentSelection.CopyFrom(coll);

            string setName = exactName ? zoneName : "Zone - " + zoneName;
            return SaveSet(doc, SetFolder, setName, coll);
        }

        /// <summary>Saves the elements as selection set setName in the root folder folderName (created when missing).</summary>
        public static string SaveSet(Document doc, string folderName, string setName, List<ModelItem> items)
        {
            ModelItemCollection coll = new ModelItemCollection();
            coll.AddRange(items);
            return SaveSet(doc, folderName, setName, coll);
        }

        static string SaveSet(Document doc, string folderName, string setName, ModelItemCollection coll)
        {
            coll = Compact(coll);
            try
            {
                GroupItem folder = FindFolder(doc, folderName);
                if (folder == null)
                {
                    FolderItem f = new FolderItem();
                    f.DisplayName = folderName;
                    doc.SelectionSets.AddCopy(f);
                    folder = FindFolder(doc, folderName);
                }
                SelectionSet set = new SelectionSet(coll);
                set.DisplayName = setName;
                // same name already there: update it (re-quantify) instead of adding a copy
                SavedItemCollection siblings = folder != null ? folder.Children : doc.SelectionSets.RootItem.Children;
                int at = -1;
                for (int i = 0; i < siblings.Count; i++)
                    if (siblings[i] is SelectionSet && siblings[i].DisplayName == setName) { at = i; break; }
                if (at >= 0 && SameItems((SelectionSet)siblings[at], coll))
                {
                    unchangedSets++;
                    return setName;   // nothing changed: the set is left as it is (faster re-runs, no undo step)
                }
                if (at >= 0)
                {
                    if (folder != null) doc.SelectionSets.ReplaceWithCopy(folder, at, set);
                    else doc.SelectionSets.ReplaceWithCopy(at, set);
                    Log.Info("selection set updated: " + setName + " (" + coll.Count + " items)");
                }
                else if (folder != null) doc.SelectionSets.AddCopy(folder, set);
                else doc.SelectionSets.AddCopy(set);
                return setName;
            }
            catch (Exception ex)
            {
                Log.Error("selection set", ex);
                return null;
            }
        }

        /// <summary>Separator of a set path "ZZ_Zones|01 Second Floor|z-North" (a name without it = a set in ZZ_Zones).</summary>
        public const char PathSep = '|';

        static string[] PathParts(string path)
        {
            return path.IndexOf(PathSep) < 0 ? new[] { SetFolder, path } : path.Split(PathSep);
        }

        /// <summary>The folder parts[0] / parts[1] / … (first count parts), created when missing and create is set. Read again from the root after every change.</summary>
        static GroupItem FolderAt(Document doc, string[] parts, int count, bool create)
        {
            GroupItem cur = null;
            for (int i = 0; i < count; i++)
            {
                GroupItem next = Child(doc, cur, parts[i]);
                if (next == null)
                {
                    if (!create) return null;
                    FolderItem f = new FolderItem();
                    f.DisplayName = parts[i];
                    if (cur == null) doc.SelectionSets.AddCopy(f); else doc.SelectionSets.AddCopy(cur, f);
                    // the document changed: walk again from the root
                    cur = null;
                    for (int j = 0; j <= i && (j == 0 || cur != null); j++) cur = Child(doc, cur, parts[j]);
                    if (cur == null) return null;
                    continue;
                }
                cur = next;
            }
            return cur;
        }

        static GroupItem Child(Document doc, GroupItem parent, string name)
        {
            foreach (SavedItem si in parent == null ? doc.SelectionSets.RootItem.Children : parent.Children)
                if (si is GroupItem && si.DisplayName == name) return (GroupItem)si;
            return null;
        }

        /// <summary>Saves (or updates) the set at path, creating its folders.</summary>
        public static string SaveSetPath(Document doc, string path, List<ModelItem> items)
        {
            ModelItemCollection coll = new ModelItemCollection();
            coll.AddRange(items);
            coll = Compact(coll);
            return PutSet(doc, path, new SelectionSet(coll), coll);
        }

        /// <summary>Saves (or updates) a live search set at path: it keeps the conditions and finds the elements again when the model changes.</summary>
        public static string SaveSearchSetPath(Document doc, string path, Search search)
        {
            return PutSet(doc, path, new SelectionSet(search), null);
        }

        static string PutSet(Document doc, string path, SelectionSet set, ModelItemCollection coll)
        {
            string[] p = PathParts(path);
            try
            {
                GroupItem folder = FolderAt(doc, p, p.Length - 1, true);
                if (folder == null) return null;
                string name = p[p.Length - 1];
                set.DisplayName = name;
                int at = -1;
                for (int i = 0; i < folder.Children.Count; i++)
                    if (folder.Children[i] is SelectionSet && folder.Children[i].DisplayName == name) { at = i; break; }
                if (at >= 0 && coll != null && SameItems((SelectionSet)folder.Children[at], coll)) { unchangedSets++; return path; }
                if (at >= 0) doc.SelectionSets.ReplaceWithCopy(folder, at, set);
                else doc.SelectionSets.AddCopy(folder, set);
                return path;
            }
            catch (Exception ex)
            {
                Log.Error("selection set " + path, ex);
                return null;
            }
        }

        /// <summary>Elements of the set at path, null when there is none.</summary>
        public static List<ModelItem> SetItemsPath(Document doc, string path)
        {
            string[] p = PathParts(path);
            try
            {
                GroupItem folder = FolderAt(doc, p, p.Length - 1, false);
                if (folder == null) return null;
                foreach (SavedItem si in folder.Children)
                {
                    SelectionSet s = si as SelectionSet;
                    if (s == null || s.DisplayName != p[p.Length - 1]) continue;
                    ModelItemCollection c = s.GetSelectedItems(doc);
                    return c == null ? new List<ModelItem>() : Owners(c);   // compact sets hold parent nodes: back to their elements
                }
            }
            catch (Exception ex) { Log.Error("set items", ex); }
            return null;
        }

        public static bool RemoveSetPath(Document doc, string path)
        {
            string[] p = PathParts(path);
            try
            {
                GroupItem folder = FolderAt(doc, p, p.Length - 1, false);
                if (folder == null) return false;
                foreach (SavedItem si in folder.Children)
                    if (si is SelectionSet && si.DisplayName == p[p.Length - 1]) return doc.SelectionSets.Remove(folder, si);
            }
            catch (Exception ex) { Log.Error("remove set", ex); }
            return false;
        }

        /// <summary>Do two zones overlap in plan (at least 5 % of either one's area)? Line zones: their boxes.</summary>
        public static bool PlanOverlap(ZoneDef a, ZoneDef b)
        {
            if (a == b) return true;
            double ax0 = a.Vertices.Min(v => v.X), ax1 = a.Vertices.Max(v => v.X), ay0 = a.Vertices.Min(v => v.Y), ay1 = a.Vertices.Max(v => v.Y);
            double bx0 = b.Vertices.Min(v => v.X), bx1 = b.Vertices.Max(v => v.X), by0 = b.Vertices.Min(v => v.Y), by1 = b.Vertices.Max(v => v.Y);
            if (ax1 <= bx0 || bx1 <= ax0 || ay1 <= by0 || by1 <= ay0) return false;
            if (!a.Closed || !b.Closed || a.Vertices.Count < 3 || b.Vertices.Count < 3) return true;
            return OverlapFraction(a, b) >= 0.05;
        }

        /// <summary>How much two zones overlap in plan: the larger of (part of a inside b, part of b inside a); 1 for line zones whose boxes meet.</summary>
        public static double OverlapFraction(ZoneDef a, ZoneDef b)
        {
            if (a == b) return 1;
            double ax0 = a.Vertices.Min(v => v.X), ax1 = a.Vertices.Max(v => v.X), ay0 = a.Vertices.Min(v => v.Y), ay1 = a.Vertices.Max(v => v.Y);
            double bx0 = b.Vertices.Min(v => v.X), bx1 = b.Vertices.Max(v => v.X), by0 = b.Vertices.Min(v => v.Y), by1 = b.Vertices.Max(v => v.Y);
            if (ax1 <= bx0 || bx1 <= ax0 || ay1 <= by0 || by1 <= ay0) return 0;
            if (!a.Closed || !b.Closed || a.Vertices.Count < 3 || b.Vertices.Count < 3) return 1;
            return Math.Max(InsideFraction(a, b), InsideFraction(b, a));
        }

        /// <summary>Part of zone a (sampled on a 24 x 24 grid) inside zone b.</summary>
        static double InsideFraction(ZoneDef a, ZoneDef b)
        {
            double x0 = a.Vertices.Min(v => v.X), x1 = a.Vertices.Max(v => v.X), y0 = a.Vertices.Min(v => v.Y), y1 = a.Vertices.Max(v => v.Y);
            int ina = 0, both = 0;
            for (int i = 0; i < 24; i++)
                for (int j = 0; j < 24; j++)
                {
                    double x = x0 + (x1 - x0) * (i + 0.5) / 24, y = y0 + (y1 - y0) * (j + 0.5) / 24;
                    if (!InPolygon(x, y, a.Vertices)) continue;
                    ina++;
                    if (InPolygon(x, y, b.Vertices)) both++;
                }
            return ina == 0 ? 0 : (double)both / ina;
        }

        /// <summary>The elements of set setName in folder folderName, null when there is no such set.</summary>
        public static List<ModelItem> SetItems(Document doc, string folderName, string setName)
        {
            try
            {
                GroupItem folder = FindFolder(doc, folderName);
                if (folder == null) return null;
                foreach (SavedItem si in folder.Children)
                {
                    SelectionSet s = si as SelectionSet;
                    if (s == null || s.DisplayName != setName) continue;
                    ModelItemCollection c = s.GetSelectedItems(doc);
                    return c == null ? new List<ModelItem>() : Owners(c);   // compact sets hold parent nodes: back to their elements
                }
            }
            catch (Exception ex) { Log.Error("set items", ex); }
            return null;
        }

        /// <summary>Deletes set setName from folder folderName (a renamed zone: its old set goes).</summary>
        public static bool RemoveSet(Document doc, string folderName, string setName)
        {
            try
            {
                GroupItem folder = FindFolder(doc, folderName);
                if (folder == null) return false;
                foreach (SavedItem si in folder.Children)
                    if (si is SelectionSet && si.DisplayName == setName) return doc.SelectionSets.Remove(folder, si);
            }
            catch (Exception ex) { Log.Error("remove set", ex); }
            return false;
        }

        static GroupItem FindFolder(Document doc, string name)
        {
            foreach (SavedItem si in doc.SelectionSets.RootItem.Children)
                if (si is GroupItem && si.DisplayName == name) return (GroupItem)si;
            return null;
        }
    }
}
