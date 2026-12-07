using System;
using CadViewer.Core.Geometry;

namespace CadViewer.Render
{
    /// <summary>二维视图：视图中心（世界坐标）与缩放（像素/单位），y 轴向上</summary>
    public sealed class ViewState
    {
        public double CenterX;
        public double CenterY;
        /// <summary>每个世界单位对应的像素数</summary>
        public double Scale = 1;
        public int WidthPx = 1;
        public int HeightPx = 1;

        public ViewState Clone() => (ViewState)MemberwiseClone();

        /// <summary>屏幕像素坐标（左上角为原点，y 向下）→ 世界坐标</summary>
        public Vec2 ScreenToWorld(double sx, double sy)
        {
            return new Vec2(CenterX + (sx - WidthPx / 2.0) / Scale, CenterY - (sy - HeightPx / 2.0) / Scale);
        }

        public Vec2 WorldToScreen(Vec2 w)
        {
            return new Vec2((w.X - CenterX) * Scale + WidthPx / 2.0, HeightPx / 2.0 - (w.Y - CenterY) * Scale);
        }

        public Box2 VisibleWorld()
        {
            var a = ScreenToWorld(0, HeightPx);
            var b = ScreenToWorld(WidthPx, 0);
            return new Box2(a.X, a.Y, b.X, b.Y);
        }

        /// <summary>缩放到包含给定范围（留边距）</summary>
        public void Fit(Box2 box, double margin = 0.04)
        {
            if (box.IsEmpty)
            {
                CenterX = CenterY = 0;
                Scale = 1;
                return;
            }
            double w = Math.Max(box.Width, 1e-9), h = Math.Max(box.Height, 1e-9);
            double sx = WidthPx * (1 - 2 * margin) / w;
            double sy = HeightPx * (1 - 2 * margin) / h;
            Scale = Math.Min(sx, sy);
            if (!(Scale > 0) || double.IsInfinity(Scale)) Scale = 1;
            CenterX = (box.MinX + box.MaxX) / 2;
            CenterY = (box.MinY + box.MaxY) / 2;
        }

        /// <summary>以屏幕点为中心缩放</summary>
        public void ZoomAt(double sx, double sy, double factor)
        {
            var before = ScreenToWorld(sx, sy);
            Scale = Math.Clamp(Scale * factor, 1e-12, 1e12);
            var after = ScreenToWorld(sx, sy);
            CenterX += before.X - after.X;
            CenterY += before.Y - after.Y;
        }

        public void PanPixels(double dx, double dy)
        {
            CenterX -= dx / Scale;
            CenterY += dy / Scale;
        }
    }
}
