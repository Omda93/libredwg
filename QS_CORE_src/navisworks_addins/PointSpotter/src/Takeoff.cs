using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Navisworks.Api;

namespace PointSpotter
{
    public enum QtyKind { Volume, Area, Length, Count }

    /// <summary>
    /// The take-off's elements in Navisworks' own collection (native memory, no .NET wrapper kept per element), by position.
    /// One element is stored once (a split element's rows share it). Cleared when the model changes.
    /// </summary>
    public static class ItemStore
    {
        static ModelItemCollection coll;
        static Document of;

        public static int Put(ModelItem it)
        {
            Document d = null;
            try { d = Autodesk.Navisworks.Api.Application.ActiveDocument; } catch { }
            if (coll == null || !ReferenceEquals(d, of)) { coll = new ModelItemCollection(); of = d; }
            coll.Add(it);
            return coll.Count - 1;
        }

        public static ModelItem Get(int i)
        {
            try { return coll != null && i >= 0 && i < coll.Count ? coll[i] : null; } catch { return null; }
        }

        public static int Count { get { return coll == null ? 0 : coll.Count; } }
    }

    /// <summary>One element of the zone with its properties and quantities (SI: m, m², m³).</summary>
    public class ElementInfo
    {
        /// <summary>
        /// The model element. Kept in Navisworks' native collection (ItemStore) by its position, not as a .NET wrapper: a full
        /// federated take-off holds 650,000+ elements and that many live wrappers ran Navisworks out of memory and made every
        /// new one slower. Each read gives a fresh wrapper of the same element (ModelItem compares by the element).
        /// </summary>
        public ModelItem Item
        {
            get { return itemIdx < 0 ? null : ItemStore.Get(itemIdx); }
            set { itemIdx = value == null ? -1 : ItemStore.Put(value); }
        }
        int itemIdx = -1;

        /// <summary>
        /// The element's identity for grouping its rows (coverage, counts): its file + Revit element ID, a plain string that hashes fast.
        /// Grouping 700,000 rows by the Navisworks object itself (a native compare per hash bucket) stalled the Excel export for an hour.
        /// </summary>
        public string Key
        {
            get { return !string.IsNullOrEmpty(ElementId) ? (SourceModel ?? "") + "|" + ElementId : "#" + itemIdx + "|" + Name; }
        }

        /// <summary>One copy of each repeated text (category, family, type, material, level…) instead of one per element.</summary>
        static readonly Dictionary<string, string> pool = new Dictionary<string, string>();
        public static string P(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            string k;
            if (pool.TryGetValue(s, out k)) return k;
            if (pool.Count > 400000) pool.Clear();   // bound: never grows without limit
            pool[s] = s;
            return s;
        }

        /// <summary>The repeated texts of this element pooled (call after it is filled).</summary>
        public void Pool()
        {
            Category = P(Category); Family = P(Family); Type = P(Type); Material = P(Material); AssemblyCode = P(AssemblyCode);
            AssemblyDesc = P(AssemblyDesc); Keynote = P(Keynote); TypeMark = P(TypeMark); Level = P(Level); CsiCode = P(CsiCode);
            CsiTitle = P(CsiTitle); Division = P(Division); Unit = P(Unit); Note = P(Note); Group = P(Group); SourceModel = P(SourceModel);
            SetName = P(SetName); ZoneName = P(ZoneName); FloorFixed = P(FloorFixed); PartName = P(PartName); TreeLevel = P(TreeLevel);
            Floor = P(Floor); FloorSource = P(FloorSource); FloorNote = P(FloorNote); ModelFloor = P(ModelFloor); ModelFloorSource = P(ModelFloorSource);
            LevelCheck = P(LevelCheck); Name = P(Name);
        }
        public string Name, Category, Family, Type, Material, AssemblyCode, AssemblyDesc, Keynote, ElementId, TypeMark;
        public double Volume = double.NaN, Area = double.NaN, Length = double.NaN;
        public string RawNote;                // raw property values (for checking the unit conversion)
        public string CsiCode, CsiTitle, Division;
        public QtyKind Kind;
        public double Qty;                    // in output units
        public string Unit, Note;
        public string Group;                  // selection set it came from (Selection sets tab)
        public double Share = 1;              // part of the element inside the zone (split mode)
        public string SourceModel;            // model file it comes from (AR / ST / MEP…), when known
        public double FullQty;                // quantity of the whole element (before the split)
        public string Level;                  // Revit level (Level / Base Constraint / Reference Level)

        // ---- where the element is counted (v3.14: kept as separate fields, never parsed back from a name)
        public string SetName;                // selection set it came from (Sets tab / Divide), null = none
        public string ZoneName;               // drawn / imported zone, or the selection set when not divided by zones
        public string FloorFixed;             // floor given by the run itself (zone per floor, floor slice), null = resolve
        public string PartName;               // bay / height band / "(outside the slices)", null = none
        public string TreeLevel;              // level / storey node above the element in the model tree ("" = none)
        public bool TreeIsLayer;              // TreeLevel is the Navisworks layer (Item > Layer: the Revit level in an NWC), trusted only when it names a model level
        public double ZBottom = double.NaN, ZTop = double.NaN;   // element box, raw model units
        /// <summary>Resolved floor, how it was found (Zone / slice floor, Revit level, Model tree level, Height, Not found) and details.</summary>
        public string Floor, FloorSource, FloorNote;
        /// <summary>Floors between the zones: the zone band (raw), and the cross-check against the model's own levels.</summary>
        public double BandMin = double.NaN, BandMax = double.NaN, ZoneZ = double.NaN;
        public string ModelFloor, ModelFloorSource, LevelCheck;

        /// <summary>A copy (an element read once is reused by every zone / slice it is in).</summary>
        public ElementInfo Copy() { return (ElementInfo)MemberwiseClone(); }

        /// <summary>
        /// Floors between the zones: the element's share summed over every zone that found it, before the top-down
        /// "counted once" cap (NaN = not measured). Above 1 = zones overlap (or the touching rule took it twice): the
        /// first zone kept the overlap, and the Coverage check reports it.
        /// </summary>
        public double RawTotal = double.NaN;
    }

    /// <summary>One line of the itemized take-off.</summary>
    public class TakeoffItem
    {
        public int No;
        public string CsiCode, CsiTitle, Division, Description, Unit, Zone;
        public double Quantity;
        public int Count;
        /// <summary>Elements of this item cut by a zone / slice boundary, and the quantity their whole elements would give.</summary>
        public int SplitCount;
        public double FullQuantity;
        public double CountedPct { get { return FullQuantity > 0 ? Quantity / FullQuantity * 100 : 100; } }
        public string Category, Family, Type, Material, AssemblyCode, Notes, Refs;
        /// <summary>Location of the item: selection set, floor (or "Mixed (n floors)"), part (bay / band), and how its floors were found.</summary>
        public string SetName, Floor, Part, FloorSources;
        public int FloorOrder;
        /// <summary>Elements of this item without a floor, and those placed by height only (no level property).</summary>
        public int NoFloorCount, ByHeightCount;
        /// <summary>Elements whose model level (Revit level / height) is on another floor than the zone floor.</summary>
        public int CheckDiffCount;
        /// <summary>Inside % of the cut elements: "12% – 96%" ("" = none cut).</summary>
        public string InsideRange;
    }

    public class TakeoffResult
    {
        public string Zone, Model, SetName;
        public DateTime When = DateTime.Now;
        public List<ElementInfo> Elements = new List<ElementInfo>();
        public List<TakeoffItem> Items = new List<TakeoffItem>();
        public bool Imperial;
        /// <summary>Zone boundary (raw model coordinates), null for a plain selection.</summary>
        public List<V3> Outline;
        public bool OutlineOpen;   // Line zone: open polyline
        /// <summary>Take-off by floor (built on first use).</summary>
        public FloorTable.Table Floors;
        /// <summary>Floors in order (bottom to top), built by FloorResolver.</summary>
        public List<FloorInfo> FloorList;
        public bool FloorsResolved;
    }

    /// <summary>
    /// Catalog rule: elements whose Category contains one of <see cref="Category"/> and whose
    /// material / family / type text contains one of <see cref="Match"/> (empty = any) get this CSI
    /// section and are measured by <see cref="Kind"/>. First matching rule wins.
    /// </summary>
    public class CatalogRule
    {
        public string Category, Match, Code, Title;
        public QtyKind Kind;
    }

    public static class CsiCatalog
    {
        public static string FilePath { get { return Path.Combine(SpotterState.DataFolder, "csi_catalog.csv"); } }

        static readonly Dictionary<string, string> Divisions = new Dictionary<string, string>
        {
            { "00", "Procurement and Contracting Requirements" }, { "01", "General Requirements" }, { "02", "Existing Conditions" },
            { "03", "Concrete" }, { "04", "Masonry" }, { "05", "Metals" }, { "06", "Wood, Plastics, and Composites" },
            { "07", "Thermal and Moisture Protection" }, { "08", "Openings" }, { "09", "Finishes" }, { "10", "Specialties" },
            { "11", "Equipment" }, { "12", "Furnishings" }, { "13", "Special Construction" }, { "14", "Conveying Equipment" },
            { "21", "Fire Suppression" }, { "22", "Plumbing" }, { "23", "Heating, Ventilating, and Air Conditioning (HVAC)" },
            { "25", "Integrated Automation" }, { "26", "Electrical" }, { "27", "Communications" }, { "28", "Electronic Safety and Security" },
            { "31", "Earthwork" }, { "32", "Exterior Improvements" }, { "33", "Utilities" }, { "34", "Transportation" },
            { "35", "Waterway and Marine Construction" }, { "40", "Process Interconnections" }, { "41", "Material Processing and Handling Equipment" },
            { "42", "Process Heating, Cooling, and Drying Equipment" }, { "43", "Process Gas and Liquid Handling" }, { "44", "Pollution and Waste Control Equipment" },
            { "46", "Water and Wastewater Equipment" }, { "48", "Electrical Power Generation" },
        };

        public static string DivisionName(string code)
        {
            string d = (code ?? "").Trim();
            if (d.Length < 2) return "";
            string name;
            return Divisions.TryGetValue(d.Substring(0, 2), out name) ? "Division " + d.Substring(0, 2) + " - " + name : "Division " + d.Substring(0, 2);
        }

        // Category contains | material/family/type contains | CSI code | CSI section title | quantity basis
        static readonly string[] DefaultRules =
        {
            "Structural Foundation|*|03 30 00|Cast-in-Place Concrete - Foundations|Volume",
            "Structural Column|steel;metal;hss;w-shape;ub;uc|05 12 00|Structural Steel Framing - Columns|Length",
            "Structural Column|*|03 30 00|Cast-in-Place Concrete - Columns|Volume",
            "Structural Framing|steel;metal;hss;w-shape;ipe;hea;ub|05 12 00|Structural Steel Framing - Beams|Length",
            "Structural Framing|*|03 30 00|Cast-in-Place Concrete - Beams|Volume",
            "Walls|concrete;rc ;reinforced;shear|03 30 00|Cast-in-Place Concrete - Walls|Volume",
            "Walls|render;plaster;stucco|09 24 00|Cement Plastering|Area",
            "Walls|cmu;block;masonry;brick;adobe|04 22 00|Concrete Unit Masonry|Area",
            "Walls|gypsum;drywall;partition;stud;gyp|09 21 16|Gypsum Board Assemblies|Area",
            "Walls|curtain;glazing;glass|08 44 00|Curtain Wall and Glazed Assemblies|Area",
            "Walls|cladding;panel;stone|07 42 00|Wall Panels / Cladding|Area",
            "Walls|*|04 20 00|Unit Masonry|Area",
            "Floors|tile;ceramic;porcelain;marble;granite;stone|09 30 00|Tiling|Area",
            "Floors|carpet|09 68 00|Carpeting|Area",
            "Floors|screed;topping|03 54 00|Cast Underlayment / Screed|Area",
            "Floors|wood;timber;parquet|09 64 00|Wood Flooring|Area",
            "Floors|*|03 30 00|Cast-in-Place Concrete - Slabs|Volume",
            "Roofs|*|07 50 00|Membrane Roofing|Area",
            "Ceilings|gypsum;drywall;gyp|09 21 16|Gypsum Board Ceilings|Area",
            "Ceilings|*|09 51 00|Acoustical Ceilings|Area",
            "Curtain Panels|*|08 44 00|Curtain Wall Panels|Area",
            "Curtain Wall Mullions|*|08 44 00|Curtain Wall Mullions|Length",
            "Doors|*|08 10 00|Doors and Frames|Count",
            "Windows|*|08 50 00|Windows|Count",
            "Stairs|concrete|03 30 00|Cast-in-Place Concrete - Stairs|Volume",
            "Stairs|*|05 51 00|Metal Stairs|Count",
            "Railings|*|05 52 00|Metal Railings|Length",
            "Top Rails|*|05 52 00|Metal Railings|Length",
            "Ramps|*|03 30 00|Cast-in-Place Concrete - Ramps|Volume",
            "Columns|*|09 00 00|Finishes - Architectural Columns|Count",
            "Casework|*|12 30 00|Casework|Count",
            "Furniture|*|12 50 00|Furniture|Count",
            "Specialty Equipment|*|11 00 00|Equipment|Count",
            "Plumbing Fixtures|*|22 40 00|Plumbing Fixtures|Count",
            "Pipe Fittings|*|22 11 16|Domestic Water Piping - Fittings|Count",
            "Pipe Accessories|*|22 05 23|Valves and Accessories for Plumbing|Count",
            "Pipes|*|22 11 16|Domestic Water Piping|Length",
            "Flex Pipes|*|22 11 16|Domestic Water Piping - Flexible|Length",
            "Sprinklers|*|21 13 13|Wet-Pipe Sprinkler Systems|Count",
            "Duct Fittings|*|23 31 13|Metal Ducts - Fittings|Count",
            "Duct Accessories|*|23 33 00|Air Duct Accessories|Count",
            "Flex Ducts|*|23 31 13|Flexible Ducts|Length",
            "Ducts|*|23 31 13|Metal Ducts|Length",
            "Air Terminals|*|23 37 13|Diffusers, Registers, and Grilles|Count",
            "Mechanical Equipment|*|23 00 00|HVAC Equipment|Count",
            "Cable Tray Fittings|*|26 05 36|Cable Trays - Fittings|Count",
            "Cable Trays|*|26 05 36|Cable Trays for Electrical Systems|Length",
            "Conduit Fittings|*|26 05 33|Raceways - Fittings|Count",
            "Conduits|*|26 05 33|Raceways and Boxes|Length",
            "Lighting Fixtures|*|26 51 00|Interior Lighting|Count",
            "Lighting Devices|*|26 27 26|Wiring Devices|Count",
            "Electrical Fixtures|*|26 27 26|Wiring Devices|Count",
            "Electrical Equipment|*|26 24 00|Switchboards and Panelboards|Count",
            "Communication Devices|*|27 00 00|Communications Devices|Count",
            "Data Devices|*|27 15 00|Communications Horizontal Cabling - Outlets|Count",
            "Fire Alarm Devices|*|28 31 00|Fire Detection and Alarm|Count",
            "Security Devices|*|28 10 00|Access Control / Security|Count",
            "Topography|*|31 00 00|Earthwork|Area",
            "Planting|*|32 90 00|Planting|Count",
            "Site|*|32 00 00|Exterior Improvements|Count",
            "Parking|*|32 17 00|Paving Specialties|Count",
            "Generic Models|*|01 00 00|Generic Model - classify manually|Count",
            "*|*|01 00 00|Unclassified - review|Count",
        };

        static List<CatalogRule> rules;

        public static List<CatalogRule> Rules
        {
            get { if (rules == null) rules = Load(); return rules; }
        }

        public static void Reload() { rules = null; }

        /// <summary>Loads the user's catalog file; writes the default one the first time.</summary>
        static List<CatalogRule> Load()
        {
            List<string> lines = new List<string>();
            try
            {
                if (!File.Exists(FilePath))
                {
                    Directory.CreateDirectory(SpotterState.DataFolder);
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("Category contains,Material/Family/Type contains (; separated, * = any),CSI Code,CSI Section,Quantity (Volume/Area/Length/Count)");
                    foreach (string r in DefaultRules) sb.AppendLine(string.Join(",", r.Split('|').Select(Csv)));
                    File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(true));
                }
                // shared read: the catalog may be open in Excel while the take-off runs
                using (FileStream fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (StreamReader sr = new StreamReader(fs, true))
                {
                    sr.ReadLine();
                    string ln;
                    while ((ln = sr.ReadLine()) != null) lines.Add(ln);
                }
            }
            catch (Exception ex)
            {
                Log.Error("catalog", ex);
                lines.AddRange(DefaultRules.Select(r => string.Join(",", r.Split('|'))));
            }

            List<CatalogRule> list = new List<CatalogRule>();
            foreach (string line in lines)
            {
                string[] c = SplitCsv(line);
                if (c.Length < 5 || string.IsNullOrWhiteSpace(c[2])) continue;
                QtyKind k;
                if (!Enum.TryParse(c[4].Trim(), true, out k)) k = QtyKind.Count;
                list.Add(new CatalogRule { Category = c[0].Trim(), Match = c[1].Trim(), Code = c[2].Trim(), Title = c[3].Trim(), Kind = k });
            }
            if (list.Count == 0) list.Add(new CatalogRule { Category = "*", Match = "*", Code = "01 00 00", Title = "Unclassified - review", Kind = QtyKind.Count });
            return list;
        }

        static bool Contains(string pattern, string text)
        {
            if (string.IsNullOrEmpty(pattern) || pattern == "*") return true;
            text = (text ?? "").ToLowerInvariant();
            foreach (string p in pattern.Split(';'))
            {
                string t = p.Trim().ToLowerInvariant();
                if (t.Length > 0 && text.Contains(t)) return true;
            }
            return false;
        }

        public static CatalogRule Match(ElementInfo e)
        {
            string text = (e.Material + " " + e.Family + " " + e.Type + " " + e.Name).Trim();
            foreach (CatalogRule r in Rules)
                if (Contains(r.Category, e.Category) && Contains(r.Match, text)) return r;
            return Rules[Rules.Count - 1];
        }

        static string Csv(string s) { return s.IndexOfAny(new[] { ',', '"' }) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\""; }

        static string[] SplitCsv(string line)
        {
            List<string> cells = new List<string>();
            StringBuilder cur = new StringBuilder();
            bool q = false;
            for (int i = 0; i < line.Length; i++)
            {
                char ch = line[i];
                if (ch == '"') { if (q && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; } else q = !q; }
                else if (ch == ',' && !q) { cells.Add(cur.ToString()); cur.Length = 0; }
                else cur.Append(ch);
            }
            cells.Add(cur.ToString());
            return cells.ToArray();
        }
    }

    public static class Takeoff
    {
        static readonly Regex MasterFormat = new Regex(@"^\s*(\d{2})\s?(\d{2})\s?(\d{2})");
        static int rawLogs;

        public static TakeoffResult Run(string zone, string model, List<ModelItem> items)
        {
            return Run(zone, model, items, null);
        }

        static string Join(string a, string b)
        {
            return string.IsNullOrEmpty(a) ? b : a + "; " + b;
        }

        /// <param name="shares">share of each element inside the zone (split mode), null = whole elements</param>
        public static TakeoffResult Run(string zone, string model, List<ModelItem> items, Dictionary<ModelItem, double> shares)
        {
            CsiCatalog.Reload();   // pick up edits made to the catalog file
            TakeoffResult r = new TakeoffResult { Zone = zone, Model = model };
            string ou = SpotterState.OutputUnitName.ToLowerInvariant();
            r.Imperial = ou == "feet" || ou == "inches";
            double mPerModel = SpotterState.MetersPer(SpotterState.UnitsName);
            if (mPerModel <= 0) mPerModel = 1;

            foreach (ModelItem it in items)
            {
                ElementInfo e;
                ElementInfo known;
                if (readCache != null && readCache.TryGetValue(it, out known) && known.Unit != null && (known.Unit == "EA" || r.Imperial == imperialCache)) e = known.Copy();
                else
                {
                    e = Read(it, mPerModel);
                    Classify(e, r.Imperial);
                    if (readCache != null) { readCache[it] = e.Copy(); imperialCache = r.Imperial; }
                }
                e.FullQty = e.Qty;
                if (double.IsNaN(e.ZBottom)) { double z0, z1; if (ZoneSelector.BoxOf(it, out z0, out z1)) { e.ZBottom = z0; e.ZTop = z1; } }
                double sh;
                if (shares != null && shares.TryGetValue(it, out sh) && sh < 0.999)
                {
                    if (sh < 0.001) continue;   // the box touched the zone but the element itself is outside
                    e.Share = sh;
                    string pct = (sh * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";
                    if (e.Kind == QtyKind.Count)
                    {
                        // a counted item is not cut: it belongs to the zone holding most of it
                        if (sh < 0.5) continue;
                        e.Note = Join(e.Note, "split: " + pct + " inside, counted here");
                    }
                    else
                    {
                        e.Qty *= sh;
                        e.Note = Join(e.Note, "split: " + pct + " inside");
                    }
                }
                e.Pool();
                r.Elements.Add(e);
            }

            Itemize(r, SpotterState.Settings.SplitItemsByFloor);
            Log.Info("take-off '" + zone + "': " + r.Elements.Count + " elements -> " + r.Items.Count + " items");
            return r;
        }

        // ------------------------------------------------------------------ properties

        static ElementInfo Read(ModelItem it, double mPerModel)
        {
            ElementInfo e = new ElementInfo { Item = it, Name = it.DisplayName };
            e.Category = Text(it, new[] { "Element" }, "Category") ?? Text(it, null, "Category") ?? it.ClassDisplayName ?? "";
            e.Family = Text(it, new[] { "Element" }, "Family") ?? Text(it, null, "Family", "Family Name") ?? "";
            e.Type = Text(it, new[] { "Element" }, "Type") ?? Text(it, null, "Type Name") ?? "";
            e.Material = Materials(it);
            e.AssemblyCode = Text(it, null, "Assembly Code") ?? "";
            e.AssemblyDesc = Text(it, null, "Assembly Description") ?? "";
            e.Keynote = Text(it, null, "Keynote") ?? "";
            e.TypeMark = Text(it, null, "Type Mark") ?? "";
            e.Level = LevelName(it) ?? "";
            e.ElementId = Text(it, new[] { "Element ID" }, "Value") ?? Text(it, new[] { "Element" }, "Id", "Element ID") ?? "";

            StringBuilder raw = new StringBuilder();
            e.Volume = Quantity(it, mPerModel, 3, raw, "Volume");
            e.Area = Quantity(it, mPerModel, 2, raw, "Area", "Surface Area");
            e.Length = Quantity(it, mPerModel, 1, raw, "Length", "Cut Length");
            e.RawNote = raw.ToString().Trim();
            if (rawLogs < 5 && raw.Length > 0)
            {
                rawLogs++;
                Log.Info("quantity check '" + e.Name + "': " + e.RawNote + " (model units " + SpotterState.UnitsName + ")");
            }
            // the raw values are shown only in the 'Elements: full' sheet (250 characters): not kept otherwise (memory on big models)
            if (SpotterState.Settings.ExportElements != "Full") e.RawNote = null;
            else if (e.RawNote != null && e.RawNote.Length > 250) e.RawNote = e.RawNote.Substring(0, 250);
            return e;
        }

        /// <summary>The Revit level an element is hosted on (Level / Base Constraint / Reference Level…), null if none.</summary>
        public static string LevelName(ModelItem it)
        {
            // the element first, then its parents (a geometry node carries no Revit properties)
            ModelItem p = it;
            for (int i = 0; p != null && i < 3; i++)
            {
                string l = null;
                try
                {
                    l = Text(p, new[] { "Element" }, LevelProps) ?? Text(p, new[] { "Constraints" }, LevelProps) ?? Text(p, null, LevelProps);
                }
                catch { }
                if (!string.IsNullOrEmpty(l) && !IsNone(l)) return l;
                try { p = p.Parent; } catch { p = null; }
            }
            return null;
        }

        /// <summary>One property as text (category display name, property display name), null when missing.</summary>
        public static string Prop(ModelItem it, string category, string name)
        {
            try { return Text(it, new[] { category }, name); } catch { return null; }
        }

        static readonly string[] LevelProps = { "Level", "Base Constraint", "Reference Level", "Schedule Level", "Base Level", "Associated Level", "Host Level" };

        static bool IsNone(string s)
        {
            string t = s.Trim();
            return t.Length == 0 || t == "-1" || string.Equals(t, "<none>", StringComparison.OrdinalIgnoreCase) || string.Equals(t, "none", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(t, "<Not associated>", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Several take-offs (sets, or one zone per level) as one list in CSI order, renumbered.</summary>
        public static TakeoffResult Merge(string zone, string model, List<TakeoffResult> parts)
        {
            TakeoffResult all = new TakeoffResult { Zone = zone, Model = model };
            foreach (TakeoffResult r in parts)
            {
                // elements whose zone was not given keep the part's zone name
                foreach (ElementInfo e in r.Elements) if (string.IsNullOrEmpty(e.ZoneName) && string.IsNullOrEmpty(e.Group)) e.Group = r.Zone;
                all.Elements.AddRange(r.Elements);
                all.Imperial = r.Imperial;
            }
            Itemize(all, SpotterState.Settings.SplitItemsByFloor);
            return all;
        }

        static string Pct(double share)
        {
            return (share * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";
        }

        static string StripSplit(string note)
        {
            if (string.IsNullOrEmpty(note) || note.IndexOf("split:", StringComparison.Ordinal) < 0) return note;
            return string.Join("; ", note.Split(new[] { "; " }, StringSplitOptions.None).Where(p => !p.StartsWith("split:", StringComparison.Ordinal)));
        }

        /// <summary>The zone an element is counted in: its zone, else the set / part it came from, else the take-off name.</summary>
        public static string ZoneOf(ElementInfo e, TakeoffResult r)
        {
            if (!string.IsNullOrEmpty(e.ZoneName)) return e.ZoneName;
            if (!string.IsNullOrEmpty(e.Group)) return e.Group;
            return r.Zone ?? "";
        }

        static string FloorKey(ElementInfo e)
        {
            return e.Floor ?? e.FloorFixed ?? "";
        }

        /// <summary>
        /// Itemized take-off: one line per zone / set / part (/ floor when byFloor) + CSI section + category + family + type +
        /// material + assembly code + unit, in CSI order, then zone, then floor (bottom to top).
        /// </summary>
        public static void Itemize(TakeoffResult r, bool byFloor)
        {
            Dictionary<string, int> order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (r.FloorList != null) foreach (FloorInfo fi in r.FloorList) if (!order.ContainsKey(fi.Name)) order[fi.Name] = fi.Order;
            var groups = r.Elements.GroupBy(e => string.Join("\u0001", new[]
            {
                ZoneOf(e, r), e.SetName ?? "", e.PartName ?? "", byFloor ? FloorKey(e) : "",
                e.CsiCode, e.Category, e.Family, e.Type, e.Material, e.AssemblyCode, e.Unit
            }));
            List<TakeoffItem> items = new List<TakeoffItem>();
            foreach (var g in groups)
            {
                ElementInfo f = g.First();
                List<string> ids = g.Select(e => string.IsNullOrEmpty(e.ElementId) ? e.Name : e.ElementId).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                // notes without the per-element split % (summarised once: "split: n cut, 12-96 % inside")
                List<string> notes = g.Select(e => StripSplit(e.Note)).Where(x => !string.IsNullOrEmpty(x)).Distinct().Take(20).ToList();
                List<ElementInfo> cut = g.Where(e => e.Share < 0.999).ToList();
                string range = cut.Count == 0 ? "" : cut.Count == 1 ? Pct(cut[0].Share) : Pct(cut.Min(e => e.Share)) + " – " + Pct(cut.Max(e => e.Share));
                if (cut.Count > 0) notes.Insert(0, "split: " + cut.Count + " cut, " + range + " inside");
                if (!string.IsNullOrEmpty(f.AssemblyDesc)) notes.Insert(0, f.AssemblyDesc);
                if (!string.IsNullOrEmpty(f.Keynote) && !MasterFormat.IsMatch(f.Keynote)) notes.Add("Keynote " + f.Keynote);
                string desc = !string.IsNullOrEmpty(f.Family) || !string.IsNullOrEmpty(f.Type)
                    ? (f.Family + (string.IsNullOrEmpty(f.Type) || f.Type == f.Family ? "" : " - " + f.Type)).Trim(' ', '-')
                    : f.Name;
                if (!string.IsNullOrEmpty(f.Material) && (desc ?? "").IndexOf(f.Material, StringComparison.OrdinalIgnoreCase) < 0)
                    desc += " (" + f.Material + ")";
                List<string> floors = g.Select(FloorKey).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string floor = floors.Count == 0 ? "" : floors.Count == 1 ? floors[0] : "Mixed (" + floors.Count + " floors)";
                int fo;
                if (floors.Count != 1 || !order.TryGetValue(floors[0], out fo)) fo = floors.Count > 1 ? -1 : int.MaxValue;
                string sources = string.Join(", ", g.Where(e => !string.IsNullOrEmpty(e.FloorSource)).GroupBy(e => e.FloorSource)
                                                    .OrderByDescending(x => x.Count()).Select(x => x.Key + " " + x.Count()));
                items.Add(new TakeoffItem
                {
                    CsiCode = f.CsiCode, CsiTitle = f.CsiTitle, Division = f.Division, Description = desc,
                    Unit = f.Unit, Quantity = g.Sum(e => e.Qty), Count = g.Count(), Zone = ZoneOf(f, r),
                    SetName = f.SetName ?? "", Part = f.PartName ?? "", Floor = floor, FloorOrder = fo, FloorSources = sources,
                    NoFloorCount = g.Count(e => e.Floor == FloorResolver.NoLevel),
                    ByHeightCount = g.Count(e => e.FloorSource == FloorResolver.SrcHeight),
                    CheckDiffCount = g.Count(e => e.LevelCheck == FloorResolver.CheckDiff),
                    InsideRange = range,
                    SplitCount = g.Count(e => e.Share < 0.999), FullQuantity = g.Sum(e => e.FullQty),
                    Category = f.Category, Family = f.Family, Type = f.Type, Material = f.Material, AssemblyCode = f.AssemblyCode,
                    Notes = string.Join("; ", notes),
                    Refs = (ids.Count > 25 ? string.Join(", ", ids.Take(25)) + " … +" + (ids.Count - 25) + " more" : string.Join(", ", ids)),
                });
            }
            r.Items = items.OrderBy(i => i.CsiCode, StringComparer.Ordinal).ThenBy(i => i.Zone, NaturalComparer.Instance)
                           .ThenBy(i => i.SetName, NaturalComparer.Instance).ThenBy(i => i.FloorOrder).ThenBy(i => i.Floor, NaturalComparer.Instance)
                           .ThenBy(i => i.Part, NaturalComparer.Instance).ThenBy(i => i.Category).ThenBy(i => i.Description).ToList();
            for (int i = 0; i < r.Items.Count; i++) r.Items[i].No = i + 1;
        }

        // ------------------------------------------------------------------ speed: one read of the properties per element

        /// <summary>
        /// The element's properties are listed once (category, property) and every lookup of that element uses the list:
        /// Navisworks builds new wrappers on each PropertyCategories access, which was most of the take-off time.
        /// </summary>
        static ModelItem snapItem;
        static List<KeyValuePair<string, DataProperty>> snap = new List<KeyValuePair<string, DataProperty>>();

        static List<KeyValuePair<string, DataProperty>> Snapshot(ModelItem it)
        {
            if (ReferenceEquals(it, snapItem)) return snap;
            List<KeyValuePair<string, DataProperty>> l = new List<KeyValuePair<string, DataProperty>>();
            foreach (PropertyCategory pc in it.PropertyCategories)
            {
                string cn = pc.DisplayName ?? "";
                foreach (DataProperty dp in pc.Properties) l.Add(new KeyValuePair<string, DataProperty>(cn, dp));
            }
            snapItem = it;
            snap = l;
            return l;
        }

        /// <summary>Batch runs (several zones / sets / slices): an element is read and classified once and reused.</summary>
        static Dictionary<ModelItem, ElementInfo> readCache;
        static bool imperialCache;
        public static void BeginBatch() { readCache = new Dictionary<ModelItem, ElementInfo>(); ZoneSelector.BeginBatch(); }
        public static void EndBatch()
        {
            if (readCache != null) Log.Info("batch: " + readCache.Count + " elements read once");
            readCache = null;
            snapItem = null;
            snap = new List<KeyValuePair<string, DataProperty>>();
            ZoneSelector.EndBatch();
        }

        static IEnumerable<DataProperty> Props(ModelItem it, string[] cats, string[] names)
        {
            foreach (KeyValuePair<string, DataProperty> kv in Snapshot(it))
            {
                if (cats != null && !cats.Any(c => string.Equals(c, kv.Key, StringComparison.OrdinalIgnoreCase))) continue;
                string dn = kv.Value.DisplayName;
                if (names.Any(n => string.Equals(n, dn, StringComparison.OrdinalIgnoreCase))) yield return kv.Value;
            }
        }

        static string Text(ModelItem it, string[] cats, params string[] names)
        {
            foreach (DataProperty dp in Props(it, cats, names))
            {
                string s = Display(dp.Value);
                if (!string.IsNullOrWhiteSpace(s)) return s.Trim();
            }
            return null;
        }

        static string Display(VariantData v)
        {
            if (v == null) return null;
            try
            {
                if (v.IsDisplayString) return v.ToDisplayString();
                if (v.IsIdentifierString) return v.ToIdentifierString();
                if (v.IsInt32) return v.ToInt32().ToString(CultureInfo.InvariantCulture);
                if (v.IsDouble) return v.ToDouble().ToString("0.###", CultureInfo.InvariantCulture);
                if (v.IsBoolean) return v.ToBoolean() ? "Yes" : "No";
            }
            catch { }
            return null;
        }

        /// <summary>Element material(s): element properties first, then its geometry children (Revit puts it there).</summary>
        static string Materials(ModelItem it)
        {
            string m = Text(it, new[] { "Element" }, "Structural Material", "Material") ?? Text(it, new[] { "Material" }, "Name");
            if (!string.IsNullOrEmpty(m)) return m;
            List<string> found = new List<string>();
            foreach (ModelItem ch in it.Descendants)
            {
                string s = Text(ch, new[] { "Item" }, "Material") ?? Text(ch, new[] { "Material" }, "Name");
                if (!string.IsNullOrEmpty(s) && !found.Contains(s)) found.Add(s);
                if (found.Count >= 4) break;
            }
            return string.Join(" / ", found);
        }

        /// <summary>
        /// Quantity in SI (m, m², m³). Numeric properties are in the model's internal units (feet for Revit
        /// models) and are converted with the model unit factor; text values like "12.5 m²" are parsed.
        /// </summary>
        static double Quantity(ModelItem it, double mPerModel, int power, StringBuilder raw, params string[] names)
        {
            foreach (DataProperty dp in Props(it, new[] { "Element" }, names).Concat(Props(it, null, names)))
            {
                VariantData v = dp.Value;
                if (v == null) continue;
                try
                {
                    double val = double.NaN;
                    if (v.IsDoubleVolume) val = v.ToDoubleVolume();
                    else if (v.IsDoubleArea) val = v.ToDoubleArea();
                    else if (v.IsDoubleLength) val = v.ToDoubleLength();
                    else if (v.IsDouble) val = v.ToDouble();
                    if (!double.IsNaN(val))
                    {
                        raw.Append(names[0]).Append(" raw=").Append(val.ToString("0.####", CultureInfo.InvariantCulture)).Append("  ");
                        return val * Math.Pow(mPerModel, power);
                    }
                    if (v.IsDisplayString)
                    {
                        string s = v.ToDisplayString();
                        double si = ParseWithUnit(s, power);
                        if (!double.IsNaN(si)) { raw.Append(names[0]).Append("='").Append(s).Append("'  "); return si; }
                    }
                }
                catch { }
            }
            return double.NaN;
        }

        static readonly Regex NumUnit = new Regex(@"^\s*([-+]?\d[\d,]*(?:\.\d+)?(?:[eE][-+]?\d+)?)\s*(.*)$");

        /// <summary>"12.5 m²", "3.2 m3", "120 ft²", "15 cu ft", "250 mm" ... -> SI. NaN when unknown.</summary>
        public static double ParseWithUnit(string s, int power)
        {
            if (string.IsNullOrWhiteSpace(s)) return double.NaN;
            Match m = NumUnit.Match(s);
            if (!m.Success) return double.NaN;
            double v;
            if (!double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return double.NaN;
            string u = m.Groups[2].Value.Trim().ToLowerInvariant().Replace("^", "").Replace("²", "2").Replace("³", "3").Replace(" ", "");
            u = u.Replace("sq", "").Replace("cu", "");
            double baseM;
            if (u.StartsWith("mm")) baseM = 0.001;
            else if (u.StartsWith("cm")) baseM = 0.01;
            else if (u.StartsWith("km")) baseM = 1000;
            else if (u.StartsWith("m")) baseM = 1;
            else if (u.StartsWith("ft") || u == "sf" || u == "cf" || u == "'") baseM = 0.3048;
            else if (u.StartsWith("in") || u == "\"") baseM = 0.0254;
            else if (u.StartsWith("yd") || u == "cy" || u == "sy") baseM = 0.9144;
            else return double.NaN;
            return v * Math.Pow(baseM, power);
        }

        // ------------------------------------------------------------------ classification

        static void Classify(ElementInfo e, bool imperial)
        {
            CatalogRule rule = CsiCatalog.Match(e);
            e.CsiCode = rule.Code;
            e.CsiTitle = rule.Title;

            // a MasterFormat number in the element's keynote / assembly code overrides the catalog section
            Match k = MasterFormat.Match(e.Keynote ?? "");
            if (!k.Success) k = MasterFormat.Match(e.AssemblyCode ?? "");
            if (k.Success)
            {
                e.CsiCode = k.Groups[1].Value + " " + k.Groups[2].Value + " " + k.Groups[3].Value;
                if (e.CsiCode.Substring(0, 2) != rule.Code.Substring(0, Math.Min(2, rule.Code.Length)))
                    e.CsiTitle = CsiCatalog.DivisionName(e.CsiCode).Replace("Division ", "Div. ");
                e.Note = "CSI from element keynote / assembly code";
            }
            e.Division = CsiCatalog.DivisionName(e.CsiCode);

            // quantity: the catalog's basis, else the best available one (noted)
            QtyKind kind = rule.Kind;
            double si = Value(e, kind);
            if (kind != QtyKind.Count && (double.IsNaN(si) || si <= 0))
            {
                QtyKind[] order = { QtyKind.Volume, QtyKind.Area, QtyKind.Length };
                QtyKind used = QtyKind.Count;
                foreach (QtyKind q in order)
                {
                    double v = Value(e, q);
                    if (!double.IsNaN(v) && v > 0) { used = q; si = v; break; }
                }
                Append(e, used == QtyKind.Count
                    ? "no " + kind + " property - counted as EA"
                    : "no " + kind + " property - measured by " + used);
                kind = used;
            }
            e.Kind = kind;
            switch (kind)
            {
                case QtyKind.Volume: e.Qty = imperial ? si / Math.Pow(0.3048, 3) : si; e.Unit = imperial ? "ft³" : "m³"; break;
                case QtyKind.Area: e.Qty = imperial ? si / Math.Pow(0.3048, 2) : si; e.Unit = imperial ? "ft²" : "m²"; break;
                case QtyKind.Length: e.Qty = imperial ? si / 0.3048 : si; e.Unit = imperial ? "ft" : "m"; break;
                default: e.Qty = 1; e.Unit = "EA"; break;
            }
        }

        static double Value(ElementInfo e, QtyKind k)
        {
            switch (k)
            {
                case QtyKind.Volume: return e.Volume;
                case QtyKind.Area: return e.Area;
                case QtyKind.Length: return e.Length;
                default: return 1;
            }
        }

        static void Append(ElementInfo e, string note)
        {
            e.Note = string.IsNullOrEmpty(e.Note) ? note : e.Note + "; " + note;
        }
    }
}
