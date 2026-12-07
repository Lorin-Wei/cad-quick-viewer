using System;
using System.Runtime.CompilerServices;
using CSMath;

namespace CadViewer.Core.Geometry
{
    /// <summary>
    /// 三维仿射变换（3x4 行主序，列向量约定：p' = M * p）。
    /// 块参照、OCS 等都在三维中组合，最终投影到 XY 平面显示。
    /// </summary>
    public readonly struct Affine3
    {
        public readonly double M00, M01, M02, M03;
        public readonly double M10, M11, M12, M13;
        public readonly double M20, M21, M22, M23;

        public Affine3(double m00, double m01, double m02, double m03,
                       double m10, double m11, double m12, double m13,
                       double m20, double m21, double m22, double m23)
        {
            M00 = m00; M01 = m01; M02 = m02; M03 = m03;
            M10 = m10; M11 = m11; M12 = m12; M13 = m13;
            M20 = m20; M21 = m21; M22 = m22; M23 = m23;
        }

        public static readonly Affine3 Identity = new Affine3(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0);

        public static Affine3 Translation(double x, double y, double z) => new Affine3(1, 0, 0, x, 0, 1, 0, y, 0, 0, 1, z);
        public static Affine3 Scale(double sx, double sy, double sz) => new Affine3(sx, 0, 0, 0, 0, sy, 0, 0, 0, 0, sz, 0);

        public static Affine3 RotationZ(double a)
        {
            double c = Math.Cos(a), s = Math.Sin(a);
            return new Affine3(c, -s, 0, 0, s, c, 0, 0, 0, 0, 1, 0);
        }

        /// <summary>由 OCS 法向量求 OCS→WCS 变换（AutoCAD 任意轴算法）</summary>
        public static Affine3 FromOcs(XYZ normal)
        {
            double nx = normal.X, ny = normal.Y, nz = normal.Z;
            double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            if (len < 1e-12 || (Math.Abs(nx) < 1e-12 && Math.Abs(ny) < 1e-12 && nz > 0))
            {
                return Identity;
            }
            nx /= len; ny /= len; nz /= len;
            double ax, ay, az;
            if (Math.Abs(nx) < 1.0 / 64 && Math.Abs(ny) < 1.0 / 64)
            {
                // Ax = Wy × N
                ax = nz; ay = 0; az = -nx;
            }
            else
            {
                // Ax = Wz × N
                ax = -ny; ay = nx; az = 0;
            }
            double al = Math.Sqrt(ax * ax + ay * ay + az * az);
            ax /= al; ay /= al; az /= al;
            // Ay = N × Ax
            double bx = ny * az - nz * ay;
            double by = nz * ax - nx * az;
            double bz = nx * ay - ny * ax;
            return new Affine3(ax, bx, nx, 0, ay, by, ny, 0, az, bz, nz, 0);
        }

        public static bool IsDefaultNormal(XYZ n) => Math.Abs(n.X) < 1e-12 && Math.Abs(n.Y) < 1e-12 && n.Z > 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Affine3 operator *(in Affine3 a, in Affine3 b)
        {
            return new Affine3(
                a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20,
                a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21,
                a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22,
                a.M00 * b.M03 + a.M01 * b.M13 + a.M02 * b.M23 + a.M03,
                a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20,
                a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21,
                a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22,
                a.M10 * b.M03 + a.M11 * b.M13 + a.M12 * b.M23 + a.M13,
                a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20,
                a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21,
                a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22,
                a.M20 * b.M03 + a.M21 * b.M13 + a.M22 * b.M23 + a.M23);
        }

        /// <summary>变换点并投影到 XY</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vec2 Apply(double x, double y, double z = 0)
        {
            return new Vec2(M00 * x + M01 * y + M02 * z + M03, M10 * x + M11 * y + M12 * z + M13);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vec2 Apply(Vec2 p) => new Vec2(M00 * p.X + M01 * p.Y + M03, M10 * p.X + M11 * p.Y + M13);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vec2 Apply(XYZ p) => Apply(p.X, p.Y, p.Z);

        /// <summary>只变换方向（不含平移），投影到 XY</summary>
        public Vec2 ApplyVector(double x, double y, double z = 0) => new Vec2(M00 * x + M01 * y + M02 * z, M10 * x + M11 * y + M12 * z);

        /// <summary>XY 平面内的面积缩放系数（行列式），负数表示镜像</summary>
        public double Det2D => M00 * M11 - M01 * M10;

        /// <summary>XY 平面内的平均缩放</summary>
        public double ScaleXY => Math.Sqrt(Math.Abs(Det2D));

        public static Affine3 FromMatrix4(Matrix4 m)
        {
            return new Affine3(m.M00, m.M01, m.M02, m.M03, m.M10, m.M11, m.M12, m.M13, m.M20, m.M21, m.M22, m.M23);
        }

        public Affine3 Inverse()
        {
            double det = M00 * (M11 * M22 - M12 * M21) - M01 * (M10 * M22 - M12 * M20) + M02 * (M10 * M21 - M11 * M20);
            if (Math.Abs(det) < 1e-300)
            {
                return Identity;
            }
            double id = 1.0 / det;
            double i00 = (M11 * M22 - M12 * M21) * id;
            double i01 = (M02 * M21 - M01 * M22) * id;
            double i02 = (M01 * M12 - M02 * M11) * id;
            double i10 = (M12 * M20 - M10 * M22) * id;
            double i11 = (M00 * M22 - M02 * M20) * id;
            double i12 = (M02 * M10 - M00 * M12) * id;
            double i20 = (M10 * M21 - M11 * M20) * id;
            double i21 = (M01 * M20 - M00 * M21) * id;
            double i22 = (M00 * M11 - M01 * M10) * id;
            double t0 = -(i00 * M03 + i01 * M13 + i02 * M23);
            double t1 = -(i10 * M03 + i11 * M13 + i12 * M23);
            double t2 = -(i20 * M03 + i21 * M13 + i22 * M23);
            return new Affine3(i00, i01, i02, t0, i10, i11, i12, t1, i20, i21, i22, t2);
        }
    }
}
