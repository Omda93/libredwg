using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Navisworks.Api;
using NavisApp = Autodesk.Navisworks.Api.Application;

namespace PointSpotter
{
    [DataContract]
    public class SpotPoint
    {
        [DataMember] public int Number;
        [DataMember] public double X;
        [DataMember] public double Y;
        [DataMember] public double Z;
        [DataMember] public string Snap;
        [DataMember] public string Element;
        [DataMember] public string Viewpoint;
        [DataMember] public string Created;
        /// <summary>Removed from the drawing but kept in the list.</summary>
        [DataMember] public bool Hidden;
        /// <summary>Name given in an imported file (otherwise the ID is prefix + number).</summary>
        [DataMember] public string Name;
        /// <summary>Polyline / polygon the point belongs to (PL1, PG2…), null for a single point.</summary>
        [DataMember] public string Shape;
        /// <summary>The shape is closed (polygon / face outline).</summary>
        [DataMember] public bool Closed;

        /// <summary>Raw position in Navisworks model units (used for drawing / snapping).</summary>
        public V3 Position { get { return new V3(X, Y, Z); } }

        public SpotPoint Copy() { return (SpotPoint)MemberwiseClone(); }
    }

    [DataContract]
    class PointFile
    {
        [DataMember] public string Model;
        [DataMember] public string Units;
        [DataMember] public List<SpotPoint> Points;
    }

    public class SpotterSettings
    {
        public bool SnapEndpoint = true;
        public bool SnapMidpoint = true;
        public bool SnapEdge = true;
        public bool SnapIntersection = true;
        public bool SnapCenter = true;
        /// <summary>true = Navisworks' own Measure snapping, false = Spotter Takeoff Studio object snap.</summary>
        public bool NativeSnap = true;
        public double SnapRadiusPx = 12;
        public double FallbackTolerance = 0.05;
        public double FeatureAngle = 20;
        public double LabelScale = 1.0;
        public bool SaveViewpoints = true;
        public bool ShowMarkers = true;
        public bool LabelName = true;
        public bool LabelX, LabelY, LabelZ;
        // marker colours (#RRGGBB) so points stay readable on any drawing
        public string PointColor = "#DC1E1E";
        public string BoxColor = "#DC1E1E";
        public string TextColor = "#FFFFFF";
        public string ImportedColor = "#1E6EE6";
        public int TextSize = 15;
        public int BoxOpacity = 95;
        /// <summary>Move labels so close points do not cover each other.</summary>
        public bool AutoArrange = true;
        /// <summary>Visibility: false = absolute (always on top), true = relative (hidden behind elements).</summary>
        public bool HideBehind;
        public string OutputUnit = "Meters";
        public double OffsetX, OffsetY, OffsetZ;
        public string Prefix = "";
        public int Decimals = 3;
        public string Theme = "light";
        /// <summary>Imported zone lines: colour and width (px); drawn shapes: line width.</summary>
        public string ZoneLineColor = "#00AA8C";
        public double ZoneLineWidth = 2.5, ShapeLineWidth = 2.5;
        public bool SnapZones = true;
        /// <summary>Imported zone / selection set names: Layer, Layer + text, Text inside.</summary>
        public string ImportNaming = "Layer";
        /// <summary>Import: one selection set per layer (all ticked zones of the layer together).</summary>
        public bool SetPerLayer;
        /// <summary>Selection sets of a run: compact (a parent node instead of all its elements), the "All zones - floor" sets, the "cut (shared)" sets, the 00 Checks sets.</summary>
        public bool SetsCompact = true, SetsAllFloor, SetsCut = true, SetsChecks = true;
        // ---- take-off floors (v3.14)
        /// <summary>"Level property first" (Revit level, then model tree, then height) or "Height first".</summary>
        public string FloorPriority = "Level property first";
        /// <summary>Height rule: the element's Centre, Bottom or Top Z picks the level band.</summary>
        public string FloorHeightBasis = "Centre";
        /// <summary>Thin elements (slabs, finishes) whose top is within FloorSlabTol (m) of a level belong to that level.</summary>
        public bool FloorSlabRule = true;
        /// <summary>Floors between the zones: the zone Z is the top of its floor (else its bottom).</summary>
        public bool StackTop;
        /// <summary>Storey height (m) for a floor band with no zone / model level to close it (a single floor imported).</summary>
        public double FloorHeight = 4.0;
        public double FloorSlabTol = 0.15;
        /// <summary>Use the level / storey node of the model tree when there is no level property.</summary>
        public bool FloorUseTree = true;
        /// <summary>Take-off items: one line per floor (else one line per zone with "Mixed (n floors)").</summary>
        public bool SplitItemsByFloor = true;
        /// <summary>Take-off Excel: Elements sheet "Full", "Compact" (no raw property values), "CSV" (separate file) or "None"; one sheet per CSI division.</summary>
        public string ExportElements = "Compact";
        public bool ExportDivisions = true;
        /// <summary>Saved views / markup images: file type (PNG, JPEG, BMP, TIFF) and resolution.</summary>
        public string ImageFormat = "PNG";
        public int ImageDpi = 96;
        /// <summary>Elements crossing a zone outline: false = split by a sample of their box (fast), true = by their real geometry (1-2 s each).</summary>
        public bool PreciseSplit;
        /// <summary>Appended files left out of the take-off ('|' separated names): e.g. only AR + ID for a finishes take-off.</summary>
        public string ExcludedFiles = "";

        public bool IsExcluded(string file)
        {
            if (string.IsNullOrEmpty(ExcludedFiles) || string.IsNullOrEmpty(file)) return false;
            return ExcludedFiles.Split('|').Any(x => string.Equals(x, file, StringComparison.OrdinalIgnoreCase));
        }

        static string FilePath
        {
            get { return Path.Combine(SpotterState.DataFolder, "settings.txt"); }
        }

        public void Save()
        {
            try
            {
                CultureInfo ci = CultureInfo.InvariantCulture;
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("SnapEndpoint=" + SnapEndpoint);
                sb.AppendLine("SnapMidpoint=" + SnapMidpoint);
                sb.AppendLine("SnapEdge=" + SnapEdge);
                sb.AppendLine("SnapIntersection=" + SnapIntersection);
                sb.AppendLine("SnapCenter=" + SnapCenter);
                sb.AppendLine("NativeSnap=" + NativeSnap);
                sb.AppendLine("SnapRadiusPx=" + SnapRadiusPx.ToString(ci));
                sb.AppendLine("FallbackTolerance=" + FallbackTolerance.ToString(ci));
                sb.AppendLine("FeatureAngle=" + FeatureAngle.ToString(ci));
                sb.AppendLine("LabelScale=" + LabelScale.ToString(ci));
                sb.AppendLine("SaveViewpoints=" + SaveViewpoints);
                sb.AppendLine("ShowMarkers=" + ShowMarkers);
                sb.AppendLine("LabelName=" + LabelName);
                sb.AppendLine("LabelX=" + LabelX);
                sb.AppendLine("PointColor=" + PointColor);
                sb.AppendLine("BoxColor=" + BoxColor);
                sb.AppendLine("TextColor=" + TextColor);
                sb.AppendLine("ImportedColor=" + ImportedColor);
                sb.AppendLine("TextSize=" + TextSize);
                sb.AppendLine("BoxOpacity=" + BoxOpacity);
                sb.AppendLine("AutoArrange=" + AutoArrange);
                sb.AppendLine("HideBehind=" + HideBehind);
                sb.AppendLine("LabelY=" + LabelY);
                sb.AppendLine("LabelZ=" + LabelZ);
                sb.AppendLine("OutputUnit=" + OutputUnit);
                sb.AppendLine("OffsetX=" + OffsetX.ToString("R", ci));
                sb.AppendLine("OffsetY=" + OffsetY.ToString("R", ci));
                sb.AppendLine("OffsetZ=" + OffsetZ.ToString("R", ci));
                sb.AppendLine("Prefix=" + Prefix);
                sb.AppendLine("Decimals=" + Decimals);
                sb.AppendLine("Theme=" + Theme);
                sb.AppendLine("ZoneLineColor=" + ZoneLineColor);
                sb.AppendLine("ZoneLineWidth=" + ZoneLineWidth.ToString(ci));
                sb.AppendLine("ShapeLineWidth=" + ShapeLineWidth.ToString(ci));
                sb.AppendLine("SnapZones=" + SnapZones);
                sb.AppendLine("ImportNaming=" + ImportNaming);
                sb.AppendLine("SetPerLayer=" + SetPerLayer);
                sb.AppendLine("SetsCompact=" + SetsCompact);
                sb.AppendLine("SetsAllFloor=" + SetsAllFloor);
                sb.AppendLine("SetsCut=" + SetsCut);
                sb.AppendLine("SetsChecks=" + SetsChecks);
                sb.AppendLine("FloorPriority=" + FloorPriority);
                sb.AppendLine("FloorHeightBasis=" + FloorHeightBasis);
                sb.AppendLine("FloorSlabRule=" + FloorSlabRule);
                sb.AppendLine("FloorSlabTol=" + FloorSlabTol.ToString(ci));
                sb.AppendLine("FloorUseTree=" + FloorUseTree);
                sb.AppendLine("SplitItemsByFloor=" + SplitItemsByFloor);
                sb.AppendLine("ExportElements=" + ExportElements);
                sb.AppendLine("ExportDivisions=" + ExportDivisions);
                sb.AppendLine("ImageFormat=" + ImageFormat);
                sb.AppendLine("ImageDpi=" + ImageDpi);
                sb.AppendLine("PreciseSplit=" + PreciseSplit);
                sb.AppendLine("ExcludedFiles=" + ExcludedFiles);
                sb.AppendLine("StackTop=" + StackTop);
                sb.AppendLine("FloorHeight=" + FloorHeight.ToString(ci));
                Directory.CreateDirectory(SpotterState.DataFolder);
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch { }
        }

        /// <summary>Settings file shared with a colleague: the current settings written to file.</summary>
        public void ExportTo(string file)
        {
            Save();
            File.Copy(FilePath, file, true);
        }

        /// <summary>A settings file from a colleague becomes the settings (read again from it).</summary>
        public static SpotterSettings ImportFrom(string file)
        {
            Directory.CreateDirectory(SpotterState.DataFolder);
            File.Copy(file, FilePath, true);
            return Load();
        }

        public static SpotterSettings Load()
        {
            SpotterSettings s = new SpotterSettings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                CultureInfo ci = CultureInfo.InvariantCulture;
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq), v = line.Substring(eq + 1);
                    bool b; double d; int i;
                    switch (k)
                    {
                        case "SnapEndpoint": if (bool.TryParse(v, out b)) s.SnapEndpoint = b; break;
                        case "SnapMidpoint": if (bool.TryParse(v, out b)) s.SnapMidpoint = b; break;
                        case "SnapEdge": if (bool.TryParse(v, out b)) s.SnapEdge = b; break;
                        case "SnapIntersection": if (bool.TryParse(v, out b)) s.SnapIntersection = b; break;
                        case "SnapCenter": if (bool.TryParse(v, out b)) s.SnapCenter = b; break;
                        case "NativeSnap": if (bool.TryParse(v, out b)) s.NativeSnap = b; break;
                        case "SaveViewpoints": if (bool.TryParse(v, out b)) s.SaveViewpoints = b; break;
                        case "ShowMarkers": if (bool.TryParse(v, out b)) s.ShowMarkers = b; break;
                        case "ShowXyz":
                        case "LabelXyz": if (bool.TryParse(v, out b)) s.LabelX = s.LabelY = s.LabelZ = b; break;
                        case "LabelX": if (bool.TryParse(v, out b)) s.LabelX = b; break;
                        case "PointColor": s.PointColor = v; break;
                        case "BoxColor": s.BoxColor = v; break;
                        case "TextColor": s.TextColor = v; break;
                        case "ImportedColor": s.ImportedColor = v; break;
                        case "TextSize": if (int.TryParse(v, out i)) s.TextSize = Math.Max(9, Math.Min(32, i)); break;
                        case "AutoArrange": if (bool.TryParse(v, out b)) s.AutoArrange = b; break;
                        case "HideBehind": if (bool.TryParse(v, out b)) s.HideBehind = b; break;
                        case "BoxOpacity": if (int.TryParse(v, out i)) s.BoxOpacity = Math.Max(20, Math.Min(100, i)); break;
                        case "LabelY": if (bool.TryParse(v, out b)) s.LabelY = b; break;
                        case "LabelZ": if (bool.TryParse(v, out b)) s.LabelZ = b; break;
                        case "LabelName": if (bool.TryParse(v, out b)) s.LabelName = b; break;
                        case "OutputUnit": s.OutputUnit = v; break;
                        case "OffsetX": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.OffsetX = d; break;
                        case "OffsetY": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.OffsetY = d; break;
                        case "OffsetZ": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.OffsetZ = d; break;
                        case "SnapRadiusPx": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.SnapRadiusPx = d; break;
                        case "FallbackTolerance": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.FallbackTolerance = d; break;
                        case "FeatureAngle": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.FeatureAngle = d; break;
                        case "LabelScale": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.LabelScale = d; break;
                        case "Decimals": if (int.TryParse(v, out i)) s.Decimals = Math.Max(0, Math.Min(6, i)); break;
                        case "Prefix": s.Prefix = v; break;
                        case "Theme": s.Theme = v; break;
                        case "ZoneLineColor": s.ZoneLineColor = v; break;
                        case "ZoneLineWidth": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.ZoneLineWidth = Math.Max(0.5, Math.Min(12, d)); break;
                        case "ShapeLineWidth": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.ShapeLineWidth = Math.Max(0.5, Math.Min(12, d)); break;
                        case "SnapZones": if (bool.TryParse(v, out b)) s.SnapZones = b; break;
                        case "ImportNaming": if (Array.IndexOf(ZoneImport.NamingModes, v) >= 0) s.ImportNaming = v; break;
                        case "SetPerLayer": if (bool.TryParse(v, out b)) s.SetPerLayer = b; break;
                        case "SetsCompact": if (bool.TryParse(v, out b)) s.SetsCompact = b; break;
                        case "SetsAllFloor": if (bool.TryParse(v, out b)) s.SetsAllFloor = b; break;
                        case "SetsCut": if (bool.TryParse(v, out b)) s.SetsCut = b; break;
                        case "SetsChecks": if (bool.TryParse(v, out b)) s.SetsChecks = b; break;
                        case "FloorPriority": if (Array.IndexOf(FloorResolver.Priorities, v) >= 0) s.FloorPriority = v; break;
                        case "FloorHeightBasis": if (Array.IndexOf(FloorResolver.Bases, v) >= 0) s.FloorHeightBasis = v; break;
                        case "FloorSlabRule": if (bool.TryParse(v, out b)) s.FloorSlabRule = b; break;
                        case "FloorSlabTol": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.FloorSlabTol = Math.Max(0, Math.Min(2, d)); break;
                        case "FloorUseTree": if (bool.TryParse(v, out b)) s.FloorUseTree = b; break;
                        case "SplitItemsByFloor": if (bool.TryParse(v, out b)) s.SplitItemsByFloor = b; break;
                        case "ExportElements": if (Array.IndexOf(new[] { "Full", "Compact", "CSV", "None" }, v) >= 0) s.ExportElements = v; break;
                        case "ExportDivisions": if (bool.TryParse(v, out b)) s.ExportDivisions = b; break;
                        case "StackTop": if (bool.TryParse(v, out b)) s.StackTop = b; break;
                        case "FloorHeight": if (double.TryParse(v, NumberStyles.Float, ci, out d)) s.FloorHeight = Math.Max(2, Math.Min(12, d)); break;
                        case "ImageFormat": if (Array.IndexOf(new[] { "PNG", "JPEG", "BMP", "TIFF" }, v) >= 0) s.ImageFormat = v; break;
                        case "ImageDpi": { int n2; if (int.TryParse(v, out n2)) s.ImageDpi = Math.Max(96, Math.Min(600, n2)); break; }
                        case "PreciseSplit": if (bool.TryParse(v, out b)) s.PreciseSplit = b; break;
                        case "ExcludedFiles": s.ExcludedFiles = v ?? ""; break;
                    }
                }
            }
            catch { }
            return s;
        }
    }

    /// <summary>Shared state between the pick tool, the renderer and the panel.</summary>
    public static class SpotterState
    {
        public const string ViewpointFolder = "ZZ_Point Coordinate Spotter";

        public static readonly List<SpotPoint> Points = new List<SpotPoint>();
        public static SpotterSettings Settings = SpotterSettings.Load();
        public static SnapResult Hover;
        public static bool Picking;
        public static int SelectedNumber = -1;
        /// <summary>All rows selected in the list (for "Preview selected only").</summary>
        public static readonly HashSet<int> SelectedNumbers = new HashSet<int>();
        public static bool PreviewSelectedOnly;

        /// <summary>Raised after the point list changes (add / delete / clear / load).</summary>
        public static event EventHandler PointsChanged;
        /// <summary>Raised when the hover snap or picking mode changes.</summary>
        public static event EventHandler StatusChanged;

        public static string DataFolder
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PointSpotter");
            }
        }

        public static int NextNumber
        {
            get { return Points.Count == 0 ? 1 : Points.Max(p => p.Number) + 1; }
        }

        public static string Label(SpotPoint p)
        {
            if (!string.IsNullOrEmpty(p.Name)) return p.Name;
            return Settings.Prefix + p.Number.ToString("000");
        }

        // ------------------------------------------------------------------ output coordinate system

        public const string ModelUnitsChoice = "Model units";
        public static readonly string[] OutputUnits = { "Meters", "Millimeters", "Centimeters", "Feet", "Inches", ModelUnitsChoice };

        /// <summary>Length of one unit in metres; 0 when the name is unknown.</summary>
        public static double MetersPer(string unit)
        {
            switch ((unit ?? "").ToLowerInvariant())
            {
                case "meters": case "metres": return 1;
                case "millimeters": case "millimetres": return 0.001;
                case "centimeters": case "centimetres": return 0.01;
                case "kilometers": case "kilometres": return 1000;
                case "micrometers": case "micrometres": case "microns": return 1e-6;
                case "feet": return 0.3048;
                case "inches": return 0.0254;
                case "yards": return 0.9144;
                case "miles": return 1609.344;
                case "mils": return 2.54e-5;
                case "microinches": return 2.54e-8;
                default: return 0;
            }
        }

        /// <summary>Model units -> output units (Navisworks stores e.g. Revit models in feet internally).</summary>
        public static double UnitFactor
        {
            get
            {
                if (Settings.OutputUnit == ModelUnitsChoice) return 1;
                double from = MetersPer(UnitsName), to = MetersPer(Settings.OutputUnit);
                return from > 0 && to > 0 ? from / to : 1;
            }
        }

        public static string OutputUnitName
        {
            get { return Settings.OutputUnit == ModelUnitsChoice ? UnitsName : Settings.OutputUnit; }
        }

        /// <summary>Raw model point -> reported coordinate (units converted, then calibration shift added).</summary>
        public static V3 Out(V3 raw)
        {
            SpotterSettings s = Settings;
            return raw * UnitFactor + new V3(s.OffsetX, s.OffsetY, s.OffsetZ);
        }

        public static V3 Out(SpotPoint p) { return Out(p.Position); }

        /// <summary>Reported coordinate -> raw model point (inverse of Out).</summary>
        public static V3 In(V3 reported)
        {
            SpotterSettings s = Settings;
            return (reported - new V3(s.OffsetX, s.OffsetY, s.OffsetZ)) * (1.0 / UnitFactor);
        }

        /// <summary>Shift the output so that point p reports exactly the given true coordinates.</summary>
        public static void Calibrate(SpotPoint p, V3 truth)
        {
            V3 scaled = p.Position * UnitFactor;
            Settings.OffsetX = truth.X - scaled.X;
            Settings.OffsetY = truth.Y - scaled.Y;
            Settings.OffsetZ = truth.Z - scaled.Z;
            Settings.Save();
            OnPointsChanged();
        }

        public static void ResetCalibration()
        {
            Settings.OffsetX = Settings.OffsetY = Settings.OffsetZ = 0;
            Settings.Save();
            OnPointsChanged();
        }

        public static bool HasOffset
        {
            get { return Settings.OffsetX != 0 || Settings.OffsetY != 0 || Settings.OffsetZ != 0; }
        }

        /// <summary>Adds imported rows (reported coordinates) as markers; keeps the file's numbers when they are unique.</summary>
        public static int Import(List<ImportRow> rows, bool replace)
        {
            PushUndo();
            if (replace) { Points.Clear(); SelectedNumber = -1; }
            HashSet<int> used = new HashSet<int>(Points.Select(p => p.Number));
            List<int> fileNos = rows.Where(r => r.Number.HasValue).Select(r => r.Number.Value).ToList();
            bool keepNumbers = fileNos.Count == rows.Count && fileNos.Distinct().Count() == fileNos.Count && !fileNos.Any(used.Contains);
            int next = NextNumber;
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            foreach (ImportRow r in rows)
            {
                V3 raw = In(new V3(r.X, r.Y, r.Z));
                SpotPoint p = new SpotPoint();
                p.Number = keepNumbers ? r.Number.Value : next++;
                p.X = raw.X; p.Y = raw.Y; p.Z = raw.Z;
                p.Name = r.Name;
                p.Snap = "Imported";
                p.Element = "";
                p.Created = now;
                Points.Add(p);
            }
            Points.Sort((a, b) => a.Number.CompareTo(b.Number));
            OnPointsChanged();
            return rows.Count;
        }

        /// <summary>Remove every marker from the drawing but keep the list.</summary>
        public static void HideAll()
        {
            foreach (SpotPoint p in Points) p.Hidden = true;
            OnPointsChanged();
        }

        public static void SetHidden(IEnumerable<SpotPoint> pts, bool hidden)
        {
            foreach (SpotPoint p in pts) p.Hidden = hidden;
            OnPointsChanged();
        }

        public static void ShowAll()
        {
            foreach (SpotPoint p in Points) p.Hidden = false;
            OnPointsChanged();
        }

        public static string UnitsName
        {
            get
            {
                Document doc = NavisApp.ActiveDocument;
                return doc == null ? "" : doc.Units.ToString();
            }
        }

        // ------------------------------------------------------------------ draw mode of the Points tab

        public enum DrawMode { Point, Polyline, Polygon, Rectangle, Circle, Face, Edit }
        public static DrawMode Mode = DrawMode.Point;
        /// <summary>Shape being drawn (polyline / polygon), null when none.</summary>
        public static string CurrentShape;
        /// <summary>true: picks go to the zone being drawn (Draw Zones tab); false: numbered points.</summary>
        public static bool ZoneCapture;
        /// <summary>Raised with the shape id when a polyline / polygon / rectangle / circle / face outline is finished.</summary>
        public static event Action<string> ShapeFinished;

        static void RaiseShapeFinished(string id)
        {
            if (ShapeFinished == null || id == null) return;
            try { ShapeFinished(id); } catch (Exception ex) { Log.Error("shape finished", ex); }
        }

        public static string ShapePrefix(DrawMode m)
        {
            switch (m)
            {
                case DrawMode.Polyline: return "PL";
                case DrawMode.Polygon: return "PG";
                case DrawMode.Rectangle: return "RC";
                case DrawMode.Circle: return "CI";
                default: return null;
            }
        }

        /// <summary>The own pick tool is needed (face detection reads the clicked element).</summary>
        public static bool FaceMode
        {
            get { return ZoneCapture ? ZoneState.Shape == ZoneShape.Face : Mode == DrawMode.Face; }
        }

        /// <summary>Face detection and the edit mode read the clicked element / markers: they need the own pick tool.</summary>
        public static bool NeedsOwnTool { get { return FaceMode || Markups.Capturing || (!ZoneCapture && Mode == DrawMode.Edit); } }

        // ------------------------------------------------------------------ undo / redo (snapshots of the list)

        class Snapshot { public List<SpotPoint> Points; public string Shape; public List<ZoneDef> Imp; public List<List<V3>> ImpV, ImpP; }
        static readonly List<Snapshot> undoStack = new List<Snapshot>();
        static readonly List<Snapshot> redoStack = new List<Snapshot>();

        static Snapshot Take()
        {
            return new Snapshot
            {
                Points = Points.Select(p => p.Copy()).ToList(), Shape = CurrentShape,
                Imp = new List<ZoneDef>(ZoneState.Imported),
                ImpV = ZoneState.Imported.Select(z => new List<V3>(z.Vertices)).ToList(),
                ImpP = ZoneState.Imported.Select(z => new List<V3>(z.Picks)).ToList()
            };
        }

        /// <summary>Call before every change of the list: Undo goes back to this state.</summary>
        public static void PushUndo()
        {
            undoStack.Add(Take());
            if (undoStack.Count > 100) undoStack.RemoveAt(0);
            redoStack.Clear();
        }

        public static bool CanUndo { get { return undoStack.Count > 0 || Points.Count > 0; } }
        public static bool CanRedo { get { return redoStack.Count > 0; } }

        static void Restore(Snapshot sn)
        {
            PointEditor.Cancel();
            Points.Clear();
            Points.AddRange(sn.Points);
            CurrentShape = sn.Shape != null && Points.Any(p => p.Shape == sn.Shape) ? sn.Shape : null;
            if (sn.Imp != null)
            {
                bool changed = sn.Imp.Count != ZoneState.Imported.Count;
                for (int i = 0; i < sn.Imp.Count && !changed; i++)
                    changed = sn.Imp[i] != ZoneState.Imported[i] || !sn.ImpV[i].SequenceEqual(sn.Imp[i].Vertices) || !sn.ImpP[i].SequenceEqual(sn.Imp[i].Picks);
                if (changed)
                {
                    ZoneState.Imported.Clear();
                    for (int i = 0; i < sn.Imp.Count; i++)
                    {
                        sn.Imp[i].Vertices = new List<V3>(sn.ImpV[i]);
                        sn.Imp[i].Picks = new List<V3>(sn.ImpP[i]);
                        ZoneState.Imported.Add(sn.Imp[i]);
                    }
                    ZoneState.RaiseImportedEdited();
                }
            }
            OnPointsChanged();
        }

        public static void Redo()
        {
            if (redoStack.Count == 0) return;
            undoStack.Add(Take());
            Snapshot sn = redoStack[redoStack.Count - 1];
            redoStack.RemoveAt(redoStack.Count - 1);
            Restore(sn);
        }

        /// <summary>Face the cursor is over in face mode (preview), raw coordinates.</summary>
        public static List<V3> HoverOutline;
        /// <summary>One-line status for the panel (e.g. why a face could not be detected).</summary>
        public static string Message;

        /// <summary>End: keep what was drawn (the open polyline / polygon is finished) and stop picking.</summary>
        public static void EndCommand()
        {
            FinishShape();
            HoverOutline = null;
            PickTool.Stop();
            Message = null;
            OnStatusChanged();
        }

        /// <summary>Cancel: throw away the unfinished shape / zone and stop picking.</summary>
        public static void CancelCommand()
        {
            CancelShape();
            if (ZoneCapture && ZoneState.Active) ZoneState.Cancel();
            HoverOutline = null;
            PickTool.Stop();
            Message = null;
            OnStatusChanged();
        }

        public static string NewShapeId(string prefix)
        {
            int n = 0;
            foreach (SpotPoint p in Points)
            {
                int k;
                if (p.Shape != null && p.Shape.StartsWith(prefix) && int.TryParse(p.Shape.Substring(prefix.Length), out k)) n = Math.Max(n, k);
            }
            return prefix + (n + 1);
        }

        public static SpotPoint Add(SnapResult r)
        {
            PushUndo();
            SpotPoint p = new SpotPoint();
            p.Number = NextNumber;
            p.X = r.Point.X; p.Y = r.Point.Y; p.Z = r.Point.Z;
            p.Snap = r.Kind == SnapKind.Native ? "Navisworks" : r.Kind.ToString();
            p.Element = ElementName(r.Item);
            if (r.Zone != null) { p.Snap = "Zone " + r.Kind; p.Element = "Zone " + r.Zone; }
            p.Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            string prefix = ShapePrefix(Mode);
            if (prefix != null)
            {
                if (CurrentShape == null || !CurrentShape.StartsWith(prefix)) { FinishShape(); CurrentShape = NewShapeId(prefix); }
                p.Shape = CurrentShape;
            }
            if (Settings.SaveViewpoints) p.Viewpoint = SaveViewpoint(p);
            Points.Add(p);
            // rectangle: 2 opposite corners -> its 4 corners; circle: centre + a point on it. Both finish on the 2nd click
            if (prefix == "RC" || prefix == "CI")
            {
                List<SpotPoint> two = Points.Where(q => q.Shape == CurrentShape).ToList();
                if (two.Count >= 2)
                {
                    if (prefix == "RC") MakeRectangle(two);
                    FinishShape();
                    return p;
                }
            }
            OnPointsChanged();
            return p;
        }

        /// <summary>Replaces 2 picked corners by the 4 corners of the plan rectangle (axis-aligned, at the 1st corner's height).</summary>
        static void MakeRectangle(List<SpotPoint> two)
        {
            List<V3> c = ZoneState.Outline(new List<V3> { two[0].Position, two[1].Position }, ZoneShape.Rectangle);
            if (c.Count != 4) return;
            int at = Points.IndexOf(two[0]);
            foreach (SpotPoint q in two) Points.Remove(q);
            int n = two[0].Number;
            for (int i = 0; i < 4; i++)
                Points.Insert(at + i, new SpotPoint { Number = n + i, X = c[i].X, Y = c[i].Y, Z = c[i].Z, Snap = i == 0 || i == 2 ? two[i / 2].Snap : "Rectangle",
                                                      Element = two[0].Element, Created = two[0].Created, Shape = two[0].Shape, Viewpoint = i == 0 ? two[0].Viewpoint : null });
        }

        /// <summary>Ends the shape being drawn (a polygon / rectangle closes when it has 3+ points, a circle = centre + point on it).</summary>
        public static void FinishShape()
        {
            if (CurrentShape == null) return;
            string id = CurrentShape;
            List<SpotPoint> pts = Points.Where(p => p.Shape == id).ToList();
            bool close = (id.StartsWith("PG") || id.StartsWith("RC")) && pts.Count >= 3 || id.StartsWith("CI") && pts.Count == 2;
            foreach (SpotPoint p in pts)
            {
                p.Closed = close;
                if (pts.Count == 1) p.Shape = null;   // a lone point is just a point
            }
            CurrentShape = null;
            OnPointsChanged();
            if (pts.Count >= 2) RaiseShapeFinished(id);
        }

        /// <summary>Typed coordinates (raw) added as numbered points: one shape of the given mode, or single points.</summary>
        public static string AddTyped(List<V3> pts, DrawMode mode)
        {
            FinishShape();
            PushUndo();
            string prefix = ShapePrefix(mode);
            if (prefix == "RC" && pts.Count >= 2) pts = ZoneState.Outline(new List<V3> { pts[0], pts[1] }, ZoneShape.Rectangle);
            if (prefix == "CI" && pts.Count > 2) pts = pts.Take(2).ToList();
            if (pts.Count < 2) prefix = null;
            string id = prefix == null ? null : NewShapeId(prefix);
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            bool closed = id != null && ((prefix == "PG" || prefix == "RC") && pts.Count >= 3 || prefix == "CI");
            foreach (V3 v in pts)
                Points.Add(new SpotPoint { Number = NextNumber, X = v.X, Y = v.Y, Z = v.Z, Snap = "Typed", Element = "", Created = now, Shape = id, Closed = closed });
            OnPointsChanged();
            RaiseShapeFinished(id);
            return id;
        }

        /// <summary>Removes the points of the shape being drawn.</summary>
        public static void CancelShape()
        {
            if (CurrentShape == null) return;
            string id = CurrentShape;
            CurrentShape = null;
            Points.RemoveAll(p => p.Shape == id);
            OnPointsChanged();
        }

        /// <summary>A closed outline (detected face edges) added as numbered points of one polygon.</summary>
        public static string AddOutline(List<V3> loop, ModelItem item)
        {
            PushUndo();
            string id = NewShapeId("PG");
            string el = ElementName(item);
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            foreach (V3 v in loop)
                Points.Add(new SpotPoint { Number = NextNumber, X = v.X, Y = v.Y, Z = v.Z, Snap = "Face edge", Element = el, Created = now, Shape = id, Closed = true });
            OnPointsChanged();
            RaiseShapeFinished(id);
            return id;
        }

        /// <summary>A picked point: a zone corner while a zone is being drawn, otherwise a numbered point.</summary>
        public static string Capture(SnapResult r)
        {
            if (ZoneState.Active && ZoneCapture)
            {
                ZoneState.AddVertex(r.Point);
                return "zone corner " + ZoneState.Vertices.Count + " (" + r.Kind + ")";
            }
            SpotPoint p = Add(r);
            return "point " + p.Number + " " + r.Kind + (r.Note == null ? "" : " (" + r.Note + ")") + " on '" + p.Element + "'" +
                   (p.Shape == null ? "" : " [" + p.Shape + "]");
        }

        public static void Remove(SpotPoint p)
        {
            PushUndo();
            Points.Remove(p);
            OnPointsChanged();
        }

        /// <summary>Back one step (adding, moving, deleting, editing…). Without history: removes the last point.</summary>
        public static void Undo()
        {
            if (undoStack.Count > 0)
            {
                redoStack.Add(Take());
                Snapshot sn = undoStack[undoStack.Count - 1];
                undoStack.RemoveAt(undoStack.Count - 1);
                Restore(sn);
                return;
            }
            if (Points.Count == 0) return;
            redoStack.Add(Take());
            Points.RemoveAt(Points.Count - 1);
            OnPointsChanged();
        }

        public static void Clear()
        {
            PushUndo();
            PointEditor.Cancel();
            Points.Clear();
            CurrentShape = null;
            SelectedNumber = -1;
            OnPointsChanged();
        }

        /// <summary>Deletes the "ZZ_Point Coordinate Spotter" saved-viewpoint folder. Returns false if it could not.</summary>
        public static bool DeleteViewpointFolder()
        {
            try
            {
                Document doc = NavisApp.ActiveDocument;
                GroupItem folder = FindFolder(doc);
                if (folder == null) return true;
                // Remove's overloads differ between releases, so pick whichever exists
                object sv = doc.SavedViewpoints;
                foreach (System.Reflection.MethodInfo mi in sv.GetType().GetMethods())
                {
                    if (mi.Name != "Remove") continue;
                    System.Reflection.ParameterInfo[] ps = mi.GetParameters();
                    if (ps.Length == 1 && ps[0].ParameterType.IsAssignableFrom(folder.GetType()))
                    {
                        mi.Invoke(sv, new object[] { folder });
                        return FindFolder(doc) == null;
                    }
                    if (ps.Length == 2 && ps[0].ParameterType.IsAssignableFrom(typeof(GroupItem)) && ps[1].ParameterType.IsAssignableFrom(folder.GetType()))
                    {
                        mi.Invoke(sv, new object[] { doc.SavedViewpoints.RootItem, folder });
                        return FindFolder(doc) == null;
                    }
                }
            }
            catch { }
            return false;
        }

        /// <summary>Renumber 1..n in the current order.</summary>
        public static void Renumber()
        {
            PushUndo();
            for (int i = 0; i < Points.Count; i++) Points[i].Number = i + 1;
            OnPointsChanged();
        }

        /// <summary>Bumped on every list change (the occlusion test re-runs).</summary>
        public static int PointsVersion;

        public static void OnPointsChanged()
        {
            PointsVersion++;
            AutoSave();
            if (PointsChanged != null) PointsChanged(null, EventArgs.Empty);
            Redraw();
        }

        public static void OnStatusChanged()
        {
            if (StatusChanged != null) StatusChanged(null, EventArgs.Empty);
        }

        public static void Redraw()
        {
            try
            {
                Document doc = NavisApp.ActiveDocument;
                if (doc != null && doc.ActiveView != null)
                    doc.ActiveView.RequestDelayedRedraw(ViewRedrawRequests.OverlayRender);
            }
            catch { }
        }

        static string ElementName(ModelItem item)
        {
            if (item == null) return "";
            ModelItem it = item;
            // geometry leaves are often unnamed; walk up to the first named ancestor
            while (it != null && string.IsNullOrEmpty(it.DisplayName)) it = it.Parent;
            if (it == null) return item.ClassDisplayName ?? "";
            return it.DisplayName;
        }

        // ------------------------------------------------------------------ saved viewpoints

        static string SaveViewpoint(SpotPoint p)
        {
            try
            {
                Document doc = NavisApp.ActiveDocument;
                GroupItem folder = FindFolder(doc);
                if (folder == null)
                {
                    FolderItem f = new FolderItem();
                    f.DisplayName = ViewpointFolder;
                    doc.SavedViewpoints.AddCopy(f);
                    folder = FindFolder(doc);
                    if (folder == null) return null;
                }
                string name = Label(p) + "-PS View";
                SavedViewpoint sv = new SavedViewpoint(doc.CurrentViewpoint.ToViewpoint());
                sv.DisplayName = name;
                doc.SavedViewpoints.AddCopy(folder, sv);
                return name;
            }
            catch { return null; }
        }

        static GroupItem FindFolder(Document doc)
        {
            foreach (SavedItem si in doc.SavedViewpoints.RootItem.Children)
                if (si is GroupItem && si.DisplayName == ViewpointFolder) return (GroupItem)si;
            return null;
        }

        // ------------------------------------------------------------------ persistence

        /// <summary>Points are kept per model file under %APPDATA%\PointSpotter\sessions.</summary>
        static string SessionFile
        {
            get
            {
                Document doc = NavisApp.ActiveDocument;
                if (doc == null || string.IsNullOrEmpty(doc.FileName)) return null;
                using (SHA1 sha = SHA1.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(doc.FileName.ToLowerInvariant()));
                    string id = BitConverter.ToString(h, 0, 8).Replace("-", "");
                    return Path.Combine(Path.Combine(DataFolder, "sessions"),
                        Path.GetFileNameWithoutExtension(doc.FileName) + "_" + id + ".json");
                }
            }
        }

        static void AutoSave()
        {
            try
            {
                string f = SessionFile;
                if (f != null) SaveTo(f);
            }
            catch { }
        }

        public static void AutoLoad()
        {
            try
            {
                string f = SessionFile;
                if (f != null && File.Exists(f)) LoadFrom(f);
            }
            catch { }
        }

        public static void SaveTo(string file)
        {
            Document doc = NavisApp.ActiveDocument;
            PointFile pf = new PointFile();
            pf.Model = doc == null ? "" : doc.FileName;
            pf.Units = UnitsName;
            pf.Points = Points;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using (FileStream fs = File.Create(file))
                new DataContractJsonSerializer(typeof(PointFile)).WriteObject(fs, pf);
        }

        public static void LoadFrom(string file)
        {
            PointFile pf;
            using (FileStream fs = File.OpenRead(file))
                pf = (PointFile)new DataContractJsonSerializer(typeof(PointFile)).ReadObject(fs);
            PushUndo();
            PointEditor.Cancel();
            Points.Clear();
            if (pf.Points != null) Points.AddRange(pf.Points.OrderBy(p => p.Number));
            if (PointsChanged != null) PointsChanged(null, EventArgs.Empty);
            Redraw();
        }
    }
}
