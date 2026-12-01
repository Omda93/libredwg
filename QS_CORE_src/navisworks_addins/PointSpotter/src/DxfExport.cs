using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace PointSpotter
{
    public class DxfOptions
    {
        public double TextHeight = 0.25;
        public bool Names = true;
        public bool Coordinates = true;
        /// <summary>AutoCAD point display ($PDMODE): 2 = "+" cross, 3 = "x" cross.</summary>
        public int PointMode = 2;
        public bool Flatten;      // Z = 0 for plan drawings
        public bool VisibleOnly;  // skip points hidden from the model
        public int Decimals = 3;
    }

    /// <summary>
    /// Writes the points as an AutoCAD R12 ASCII DXF (opens in every CAD program) at their reported
    /// coordinates (selected units + calibration). Layers: PCS_POINTS (cross points), PCS_NAMES (bottom-left
    /// on the point), PCS_COORDS.
    /// </summary>
    public static class DxfExport
    {
        const string LayerPoints = "PCS_POINTS", LayerNames = "PCS_NAMES", LayerCoords = "PCS_COORDS", LayerShapes = "PCS_SHAPES";
        static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

        /// <summary>A text height that reads well at building scale (about 0.25 m) in the given units.</summary>
        public static double DefaultTextHeight(string unit)
        {
            switch ((unit ?? "").ToLowerInvariant())
            {
                case "millimeters": case "millimetres": return 250;
                case "centimeters": case "centimetres": return 25;
                case "feet": return 0.8;
                case "inches": return 10;
                default: return 0.25;
            }
        }

        public static int Write(string file, IList<SpotPoint> points, DxfOptions o)
        {
            StringBuilder sb = new StringBuilder();
            Pair(sb, 999, "Spotter Takeoff Studio - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));

            Pair(sb, 0, "SECTION"); Pair(sb, 2, "HEADER");
            Pair(sb, 9, "$ACADVER"); Pair(sb, 1, "AC1009");
            // points display as a cross, sized like the text so it plots at a sensible size
            Pair(sb, 9, "$PDMODE"); Pair(sb, 70, o.PointMode.ToString(Ci));
            Pair(sb, 9, "$PDSIZE"); Pair(sb, 40, Num(o.TextHeight * 0.8));
            Pair(sb, 0, "ENDSEC");

            Pair(sb, 0, "SECTION"); Pair(sb, 2, "TABLES");
            Pair(sb, 0, "TABLE"); Pair(sb, 2, "LTYPE"); Pair(sb, 70, "1");
            Pair(sb, 0, "LTYPE"); Pair(sb, 2, "CONTINUOUS"); Pair(sb, 70, "0"); Pair(sb, 3, "Solid line");
            Pair(sb, 72, "65"); Pair(sb, 73, "0"); Pair(sb, 40, "0.0");
            Pair(sb, 0, "ENDTAB");
            Pair(sb, 0, "TABLE"); Pair(sb, 2, "LAYER"); Pair(sb, 70, "4");
            Layer(sb, LayerPoints, 1);  // red
            Layer(sb, LayerNames, 7);   // white / black
            Layer(sb, LayerCoords, 2);  // yellow
            Layer(sb, LayerShapes, 4);  // cyan
            Pair(sb, 0, "ENDTAB");
            Pair(sb, 0, "ENDSEC");

            Pair(sb, 0, "SECTION"); Pair(sb, 2, "ENTITIES");
            double h = o.TextHeight;
            string f = "F" + o.Decimals;
            int n = 0;
            foreach (SpotPoint p in points)
            {
                if (o.VisibleOnly && p.Hidden) continue;
                V3 c = SpotterState.Out(p);
                double z = o.Flatten ? 0 : c.Z;

                Pair(sb, 0, "POINT"); Pair(sb, 8, LayerPoints);
                Xyz(sb, 10, c.X, c.Y, z);

                // the number's bottom-left corner is attached to the point
                string name = SpotterState.Label(p);
                if (o.Names) BottomLeftText(sb, LayerNames, c.X, c.Y, z, h, name);

                // coordinates to the right of the number, top line level with the number's top
                if (o.Coordinates)
                {
                    double ch = h * 0.7, gap = ch * 1.5;
                    double tx = c.X + (o.Names ? name.Length * h * 0.9 + h * 0.6 : h * 0.6);
                    double ty = c.Y + (o.Names ? h - ch : 0);
                    Text(sb, LayerCoords, tx, ty, z, ch, "E " + c.X.ToString(f, Ci)); ty -= gap;
                    Text(sb, LayerCoords, tx, ty, z, ch, "N " + c.Y.ToString(f, Ci)); ty -= gap;
                    Text(sb, LayerCoords, tx, ty, z, ch, "Z " + c.Z.ToString(f, Ci));
                }
                n++;
            }

            // polylines / polygons drawn in the Points tab (and detected face outlines)
            Dictionary<string, List<SpotPoint>> shapes = new Dictionary<string, List<SpotPoint>>();
            foreach (SpotPoint p in points)
            {
                if (p.Shape == null || (o.VisibleOnly && p.Hidden)) continue;
                List<SpotPoint> l;
                if (!shapes.TryGetValue(p.Shape, out l)) shapes[p.Shape] = l = new List<SpotPoint>();
                l.Add(p);
            }
            foreach (List<SpotPoint> l in shapes.Values)
            {
                if (l.Count < 2) continue;
                if (l[0].Shape.StartsWith("CI") && l.Count == 2)
                {
                    // circle shape: centre + a point on it
                    V3 c0 = SpotterState.Out(l[0]), c1 = SpotterState.Out(l[1]);
                    double rad = System.Math.Sqrt((c1.X - c0.X) * (c1.X - c0.X) + (c1.Y - c0.Y) * (c1.Y - c0.Y));
                    Pair(sb, 0, "CIRCLE"); Pair(sb, 8, LayerShapes); Xyz(sb, 10, c0.X, c0.Y, o.Flatten ? 0 : c0.Z);
                    Pair(sb, 40, rad.ToString("0.########", Ci));
                    continue;
                }
                bool closed = l[0].Closed && l.Count >= 3;
                Pair(sb, 0, "POLYLINE"); Pair(sb, 8, LayerShapes); Pair(sb, 66, "1");
                Xyz(sb, 10, 0, 0, 0);
                Pair(sb, 70, ((closed ? 1 : 0) + (o.Flatten ? 0 : 8)).ToString(Ci));
                foreach (SpotPoint p in l)
                {
                    V3 c = SpotterState.Out(p);
                    Pair(sb, 0, "VERTEX"); Pair(sb, 8, LayerShapes); Xyz(sb, 10, c.X, c.Y, o.Flatten ? 0 : c.Z);
                    if (!o.Flatten) Pair(sb, 70, "32");
                }
                Pair(sb, 0, "SEQEND"); Pair(sb, 8, LayerShapes);
            }
            Pair(sb, 0, "ENDSEC");
            Pair(sb, 0, "EOF");

            // R12 DXF is plain ASCII / ANSI
            File.WriteAllText(file, sb.ToString(), Encoding.Default);
            return n;
        }

        static void Layer(StringBuilder sb, string name, int color)
        {
            Pair(sb, 0, "LAYER"); Pair(sb, 2, name); Pair(sb, 70, "0"); Pair(sb, 62, color.ToString(Ci)); Pair(sb, 6, "CONTINUOUS");
        }

        static void Text(StringBuilder sb, string layer, double x, double y, double z, double h, string text)
        {
            Pair(sb, 0, "TEXT"); Pair(sb, 8, layer);
            Xyz(sb, 10, x, y, z);
            Pair(sb, 40, Num(h));
            Pair(sb, 1, Clean(text));
        }

        /// <summary>
        /// TEXT justified Bottom Left (72 = 0, 73 = 1) with insertion AND alignment point on (x, y, z).
        /// A reader that ignores group 73 falls back to Left, which uses the same insertion point.
        /// </summary>
        static void BottomLeftText(StringBuilder sb, string layer, double x, double y, double z, double h, string text)
        {
            Pair(sb, 0, "TEXT"); Pair(sb, 8, layer);
            Xyz(sb, 10, x, y, z);
            Pair(sb, 40, Num(h));
            Pair(sb, 1, Clean(text));
            Pair(sb, 72, "0");
            Xyz(sb, 11, x, y, z);
            Pair(sb, 73, "1");
        }

        static void Xyz(StringBuilder sb, int code, double x, double y, double z)
        {
            Pair(sb, code, Num(x)); Pair(sb, code + 10, Num(y)); Pair(sb, code + 20, Num(z));
        }

        // full precision: the drawing must carry the exact coordinates, not the display rounding
        static string Num(double v) { return v.ToString("0.0#########", Ci); }

        static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder b = new StringBuilder();
            foreach (char ch in s) b.Append(ch < 32 ? ' ' : ch > 126 ? '?' : ch);
            return b.ToString();
        }

        static void Pair(StringBuilder sb, int code, string value)
        {
            sb.Append(code.ToString(Ci).PadLeft(3)).Append("\r\n").Append(value).Append("\r\n");
        }
    }
}
