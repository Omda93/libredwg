using System;
using Autodesk.Navisworks.Api;

namespace PointSpotter
{
    /// <summary>Small double-precision vector used for all snapping maths.</summary>
    public struct V3
    {
        public double X, Y, Z;

        public V3(double x, double y, double z) { X = x; Y = y; Z = z; }

        public static V3 operator +(V3 a, V3 b) { return new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static V3 operator -(V3 a, V3 b) { return new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V3 operator *(V3 a, double s) { return new V3(a.X * s, a.Y * s, a.Z * s); }

        public double Dot(V3 b) { return X * b.X + Y * b.Y + Z * b.Z; }
        public V3 Cross(V3 b) { return new V3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X); }
        public double Length { get { return Math.Sqrt(X * X + Y * Y + Z * Z); } }
        public double DistanceTo(V3 b) { return (this - b).Length; }

        public V3 Normalized()
        {
            double l = Length;
            return l > 0 ? this * (1.0 / l) : this;
        }

        public static V3 From(Point3D p) { return new V3(p.X, p.Y, p.Z); }
        public Point3D ToPoint3D() { return new Point3D(X, Y, Z); }

        /// <summary>Closest point to p on segment ab.</summary>
        public static V3 ClosestOnSegment(V3 p, V3 a, V3 b)
        {
            V3 ab = b - a;
            double len2 = ab.Dot(ab);
            if (len2 <= 0) return a;
            double t = (p - a).Dot(ab) / len2;
            if (t < 0) t = 0; else if (t > 1) t = 1;
            return a + ab * t;
        }
    }

    /// <summary>Exact-equality key for mesh vertices (same float input => same double output).</summary>
    public struct VKey : IEquatable<VKey>
    {
        readonly double x, y, z;

        public VKey(V3 v) { x = v.X; y = v.Y; z = v.Z; }

        public bool Equals(VKey o) { return x == o.x && y == o.y && z == o.z; }
        public override bool Equals(object obj) { return obj is VKey && Equals((VKey)obj); }

        public override int GetHashCode()
        {
            unchecked
            {
                int h = x.GetHashCode();
                h = h * 397 ^ y.GetHashCode();
                return h * 397 ^ z.GetHashCode();
            }
        }
    }
}
