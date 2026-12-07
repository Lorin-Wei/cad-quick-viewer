using System;
using System.Runtime.CompilerServices;

namespace CadViewer.Core.Geometry
{
    /// <summary>二维双精度向量（世界坐标）</summary>
    public readonly struct Vec2 : IEquatable<Vec2>
    {
        public readonly double X;
        public readonly double Y;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vec2(double x, double y) { X = x; Y = y; }

        public static readonly Vec2 Zero = new Vec2(0, 0);

        public double Length => Math.Sqrt(X * X + Y * Y);
        public double LengthSquared => X * X + Y * Y;

        public Vec2 Normalized()
        {
            double l = Length;
            return l > 1e-300 ? new Vec2(X / l, Y / l) : new Vec2(1, 0);
        }

        /// <summary>逆时针旋转 90°</summary>
        public Vec2 Perp => new Vec2(-Y, X);

        public double Angle => Math.Atan2(Y, X);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vec2 operator +(Vec2 a, Vec2 b) => new Vec2(a.X + b.X, a.Y + b.Y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vec2 operator -(Vec2 a, Vec2 b) => new Vec2(a.X - b.X, a.Y - b.Y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vec2 operator -(Vec2 a) => new Vec2(-a.X, -a.Y);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vec2 operator *(Vec2 a, double s) => new Vec2(a.X * s, a.Y * s);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vec2 operator *(double s, Vec2 a) => new Vec2(a.X * s, a.Y * s);
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vec2 operator /(Vec2 a, double s) => new Vec2(a.X / s, a.Y / s);

        public static bool operator ==(Vec2 a, Vec2 b) => a.X == b.X && a.Y == b.Y;
        public static bool operator !=(Vec2 a, Vec2 b) => !(a == b);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double Dot(Vec2 a, Vec2 b) => a.X * b.X + a.Y * b.Y;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double Cross(Vec2 a, Vec2 b) => a.X * b.Y - a.Y * b.X;
        public static double Distance(Vec2 a, Vec2 b) => (a - b).Length;
        public static Vec2 Lerp(Vec2 a, Vec2 b, double t) => new Vec2(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        public static Vec2 FromAngle(double a, double len = 1) => new Vec2(Math.Cos(a) * len, Math.Sin(a) * len);

        public Vec2 Rotate(double angle)
        {
            double c = Math.Cos(angle), s = Math.Sin(angle);
            return new Vec2(X * c - Y * s, X * s + Y * c);
        }

        public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);

        public bool Equals(Vec2 other) => this == other;
        public override bool Equals(object obj) => obj is Vec2 v && v == this;
        public override int GetHashCode() => HashCode.Combine(X, Y);
        public override string ToString() => $"({X:0.###}, {Y:0.###})";
    }

    /// <summary>二维轴对齐包围盒</summary>
    public struct Box2
    {
        public double MinX, MinY, MaxX, MaxY;

        public static Box2 Empty => new Box2 { MinX = double.MaxValue, MinY = double.MaxValue, MaxX = double.MinValue, MaxY = double.MinValue };

        public Box2(double minX, double minY, double maxX, double maxY)
        {
            MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
        }

        public bool IsEmpty => MinX > MaxX || MinY > MaxY;
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public Vec2 Center => new Vec2((MinX + MaxX) * 0.5, (MinY + MaxY) * 0.5);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(double x, double y)
        {
            if (x < MinX) MinX = x;
            if (x > MaxX) MaxX = x;
            if (y < MinY) MinY = y;
            if (y > MaxY) MaxY = y;
        }

        public void Add(Vec2 p) => Add(p.X, p.Y);

        public void Add(Box2 b)
        {
            if (b.IsEmpty) return;
            Add(b.MinX, b.MinY);
            Add(b.MaxX, b.MaxY);
        }

        public bool Intersects(in Box2 b) => !(b.MinX > MaxX || b.MaxX < MinX || b.MinY > MaxY || b.MaxY < MinY);
        public bool Contains(Vec2 p) => p.X >= MinX && p.X <= MaxX && p.Y >= MinY && p.Y <= MaxY;

        public Box2 Inflate(double d) => new Box2(MinX - d, MinY - d, MaxX + d, MaxY + d);

        public override string ToString() => IsEmpty ? "(empty)" : $"[{MinX:0.##},{MinY:0.##} - {MaxX:0.##},{MaxY:0.##}]";
    }
}
