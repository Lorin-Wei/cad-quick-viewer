using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CadViewer.Core.Scene;
using CadViewer.Render;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;

namespace CadProbe
{
    /// <summary>用隐藏窗口的 OpenGL 上下文离屏渲染场景并保存为 PNG（验证真实渲染管线）</summary>
    internal static class OffscreenRenderer
    {
        /// <summary>批量生成"打开即见"的缩略图拼版，用于检查全图定位是否正确</summary>
        public static void ThumbSheets(System.Collections.Generic.List<string> files, string outDir, int cols = 6, int rows = 5, int tw = 320, int th = 220)
        {
            Directory.CreateDirectory(outDir);
            var nws = new NativeWindowSettings { ClientSize = new Vector2i(tw, th), StartVisible = false, APIVersion = new Version(3, 3), Profile = ContextProfile.Core, Flags = ContextFlags.ForwardCompatible };
            using var win = new NativeWindow(nws);
            win.MakeCurrent();
            int msFbo = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, msFbo);
            int c1 = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, c1);
            GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, 4, RenderbufferStorage.Rgba8, tw, th);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, c1);
            int d1 = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, d1);
            GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, 4, RenderbufferStorage.Depth24Stencil8, tw, th);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, d1);
            int fbo = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
            int c2 = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, c2);
            GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, tw, th);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, c2);

            var index = new System.Text.StringBuilder();
            int per = cols * rows;
            var typeface = new Typeface("Microsoft YaHei");
            for (int sheet = 0; sheet * per < files.Count; sheet++)
            {
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.Black, null, new System.Windows.Rect(0, 0, cols * tw, rows * th));
                    for (int k = 0; k < per && sheet * per + k < files.Count; k++)
                    {
                        int fi = sheet * per + k;
                        string f = files[fi];
                        string note;
                        BitmapSource tile = null;
                        try
                        {
                            var scene = CadViewer.Core.DrawingLoader.Load(f, new SceneBuildOptions { LoadXrefs = false });
                            var r = new SceneRenderer();
                            r.Init();
                            r.SetScene(scene);
                            var sp = scene.Model;
                            var v = new ViewState { WidthPx = tw, HeightPx = th };
                            v.Fit(sp.ViewExtents);
                            GL.BindFramebuffer(FramebufferTarget.Framebuffer, msFbo);
                            r.Render(v, null);
                            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, msFbo);
                            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, fbo);
                            GL.BlitFramebuffer(0, 0, tw, th, 0, 0, tw, th, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
                            GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
                            var px = new byte[tw * th * 4];
                            GL.ReadPixels(0, 0, tw, th, OpenTK.Graphics.OpenGL4.PixelFormat.Bgra, PixelType.UnsignedByte, px);
                            var fl = new byte[px.Length];
                            for (int y = 0; y < th; y++) System.Buffer.BlockCopy(px, (th - 1 - y) * tw * 4, fl, y * tw * 4, tw * 4);
                            for (int i = 3; i < fl.Length; i += 4) fl[i] = 255;
                            tile = BitmapSource.Create(tw, th, 96, 96, PixelFormats.Bgra32, null, fl, tw * 4);
                            r.Dispose();
                            var e = sp.Extents;
                            var ve = sp.ViewExtents;
                            double ratio = (ve.Width * ve.Height) / Math.Max(1e-9, e.Width * e.Height);
                            note = $"全图占完整范围 {ratio:P1}";
                        }
                        catch (Exception ex)
                        {
                            note = "失败 " + ex.Message;
                        }
                        double x = (k % cols) * tw, yy = (k / cols) * th;
                        if (tile != null) dc.DrawImage(tile, new System.Windows.Rect(x, yy, tw, th));
                        dc.DrawRectangle(null, new Pen(Brushes.DimGray, 1), new System.Windows.Rect(x, yy, tw, th));
                        var ft = new FormattedText($"{fi + 1}", System.Globalization.CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight, typeface, 16, Brushes.Yellow, 1.0);
                        dc.DrawText(ft, new System.Windows.Point(x + 4, yy + 2));
                        index.AppendLine($"{fi + 1}\t{note}\t{f}");
                        Console.WriteLine($"{fi + 1}/{files.Count} {note} {Path.GetFileName(f)}");
                    }
                }
                var rtb = new RenderTargetBitmap(cols * tw, rows * th, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(outDir, $"sheet{sheet + 1:00}.png"));
                enc.Save(fs);
            }
            File.WriteAllText(Path.Combine(outDir, "index.txt"), index.ToString(), new System.Text.UTF8Encoding(true));
        }

        public static void RenderToPng(DrawingScene scene, int spaceIdx, int w, int h, string png, double zoom, double fx, double fy, uint background = 0x212830)
        {
            var nws = new NativeWindowSettings
            {
                ClientSize = new Vector2i(w, h),
                StartVisible = false,
                APIVersion = new Version(3, 3),
                Profile = ContextProfile.Core,
                Flags = ContextFlags.ForwardCompatible,
            };
            using var win = new NativeWindow(nws);
            win.MakeCurrent();

            int msFbo = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, msFbo);
            int msColor = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, msColor);
            GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, 4, RenderbufferStorage.Rgba8, w, h);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, msColor);
            int msDepth = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, msDepth);
            GL.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, 4, RenderbufferStorage.Depth24Stencil8, w, h);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, msDepth);
            var status = GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
            if (status != FramebufferErrorCode.FramebufferComplete) throw new InvalidOperationException("FBO 不完整: " + status);

            var renderer = new SceneRenderer();
            renderer.Settings.Background = background;
            // 诊断：CADVIEWER_LW=每毫米像素数 时显示线宽
            if (double.TryParse(Environment.GetEnvironmentVariable("CADVIEWER_LW"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double lwpx) && lwpx > 0)
            {
                renderer.Settings.ShowLineWeight = true;
                renderer.Settings.LineWeightPxPerMm = lwpx;
            }
            renderer.Init();
            renderer.SetScene(scene);
            renderer.ActiveSpaceIndex = Math.Clamp(spaceIdx, 0, scene.Spaces.Count - 1);
            var space = renderer.ActiveSpace;
            var lt = System.Diagnostics.Stopwatch.StartNew();
            if (scene.EnsureBuilt(space)) Console.WriteLine($"构建布局 {space.Name} {lt.Elapsed.TotalMilliseconds:F0} ms");
            var view = new ViewState { WidthPx = w, HeightPx = h };
            view.Fit(space.ViewExtents);
            if (zoom != 1)
            {
                var e = space.ViewExtents;
                view.CenterX = e.MinX + e.Width * fx;
                view.CenterY = e.MinY + e.Height * fy;
                view.Scale *= zoom;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            renderer.Render(view, null);
            GL.Finish();
            double first = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            for (int i = 0; i < 10; i++) renderer.Render(view, null);
            GL.Finish();
            Console.WriteLine($"首帧(含上传) {first:F0} ms, 后续每帧 {sw.Elapsed.TotalMilliseconds / 10:F1} ms");

            int fbo = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
            int color = GL.GenRenderbuffer();
            GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, color);
            GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, w, h);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, color);
            GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, msFbo);
            GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, fbo);
            GL.BlitFramebuffer(0, 0, w, h, 0, 0, w, h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
            var pixels = new byte[w * h * 4];
            GL.ReadPixels(0, 0, w, h, OpenTK.Graphics.OpenGL4.PixelFormat.Bgra, PixelType.UnsignedByte, pixels);

            // OpenGL 行序自下而上，翻转后保存
            var flipped = new byte[pixels.Length];
            int stride = w * 4;
            for (int y = 0; y < h; y++)
            {
                System.Buffer.BlockCopy(pixels, (h - 1 - y) * stride, flipped, y * stride, stride);
            }
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, flipped, stride);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png)));
            using var fs = File.Create(png);
            enc.Save(fs);
            renderer.Dispose();
        }
    }
}
