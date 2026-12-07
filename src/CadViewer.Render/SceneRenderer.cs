using System;
using System.Collections.Generic;
using CadViewer.Core.Geometry;
using CadViewer.Core.Scene;
using OpenTK.Graphics.OpenGL4;

namespace CadViewer.Render
{
    /// <summary>渲染设置</summary>
    public sealed class RenderSettings
    {
        /// <summary>背景色（0xRRGGBB）</summary>
        public uint Background = 0x212830;
        /// <summary>点的像素大小</summary>
        public float PointSize = 2f;
        /// <summary>单色显示（所有颜色按前景色）</summary>
        public bool Monochrome;
        /// <summary>显示线宽（线宽 > 0.25 mm 的线条按宽度画）</summary>
        public bool ShowLineWeight;
        /// <summary>线宽换算：每毫米多少像素（屏幕约 3.78 × DPI 缩放；打印按出图分辨率）</summary>
        public double LineWeightPxPerMm = 3.78;

        public bool IsLightBackground
        {
            get
            {
                double r = (Background >> 16) & 0xFF, g = (Background >> 8) & 0xFF, b = Background & 0xFF;
                return 0.299 * r + 0.587 * g + 0.114 * b > 128;
            }
        }

        public uint Foreground => IsLightBackground ? 0x000000u : 0xFFFFFFu;
    }

    /// <summary>叠加层几何（批注、测量、捕捉标记等），世界坐标</summary>
    public sealed class OverlayGeometry
    {
        public readonly List<GpuVertex> Lines = new List<GpuVertex>();
        public readonly List<GpuVertex> Triangles = new List<GpuVertex>();
        public readonly List<GpuVertex> ScreenLines = new List<GpuVertex>();

        public void Clear()
        {
            Lines.Clear();
            Triangles.Clear();
            ScreenLines.Clear();
        }
    }

    /// <summary>
    /// OpenGL 3.3 场景渲染器。静态几何一次上传，平移缩放只改 uniform；
    /// 绘制次序写在 z 中，用深度测试保证后绘制的对象在上层。
    /// </summary>
    public sealed class SceneRenderer : IDisposable
    {
        private sealed class Buffer
        {
            public int Vao, Vbo, Count;
            public LayerRange[] Ranges = Array.Empty<LayerRange>();
        }

        private sealed class SpaceGpu
        {
            public Buffer Lines, Tris, Points;
        }

        private int _program;
        private int _uRow0, _uRow1, _uDepth, _uFg, _uBg, _uPoint, _uMono, _uLight, _uAlpha;
        // 粗线：同一顶点着色器 + 几何着色器把线段扩成屏幕宽度的四边形
        private int _wide, _wRow0, _wRow1, _wDepth, _wFg, _wBg, _wMono, _wLight, _wAlpha, _wViewport, _wWidth;
        private float[] _row0 = new float[3], _row1 = new float[3];
        private float _depthScale;
        private ViewState _curView;
        private DrawingScene _scene;
        private readonly Dictionary<SceneSpace, SpaceGpu> _gpu = new Dictionary<SceneSpace, SpaceGpu>();
        private Buffer _ovLines, _ovTris, _ovScreen;
        private bool _initialized;

        public RenderSettings Settings { get; set; } = new RenderSettings();

        public DrawingScene Scene => _scene;

        public int ActiveSpaceIndex { get; set; }

        public SceneSpace ActiveSpace => _scene != null && ActiveSpaceIndex >= 0 && ActiveSpaceIndex < _scene.Spaces.Count ? _scene.Spaces[ActiveSpaceIndex] : null;

        // 注意：着色器源码只能用 ASCII，部分显卡驱动遇到中文注释会编译失败。
        // 浅色背景时把过亮的颜色压暗（uLight），保证白底下可读。
        private const string VertexSrc = @"#version 330 core
layout(location = 0) in vec3 aPos;
layout(location = 1) in vec4 aColor;
uniform vec3 uRow0;
uniform vec3 uRow1;
uniform float uDepthScale;
uniform float uPointSize;
uniform vec4 uFg;
uniform vec4 uBg;
uniform int uMono;
uniform int uLight;
uniform float uAlpha;
out vec4 vColor;
void main()
{
    vec3 p = vec3(aPos.xy, 1.0);
    float z = clamp(aPos.z * uDepthScale, 0.0, 1.0) * 2.0 - 1.0;
    gl_Position = vec4(dot(uRow0, p), dot(uRow1, p), z, 1.0);
    gl_PointSize = uPointSize;
    vec4 c;
    if (aColor.a < 0.002) c = uFg;
    else if (aColor.a < 0.006) c = uBg;
    else c = aColor;
    if (uMono == 1 && aColor.a > 0.006) c = uFg;
    if (uLight == 1 && aColor.a > 0.006)
    {
        float l = dot(c.rgb, vec3(0.299, 0.587, 0.114));
        if (l > 0.82) c.rgb *= 0.55;
    }
    vColor = vec4(c.rgb, c.a * uAlpha);
}";

        private const string FragmentSrc = @"#version 330 core
in vec4 vColor;
out vec4 FragColor;
void main()
{
    FragColor = vColor;
}";

        private const string WideGeomSrc = @"#version 330 core
layout(lines) in;
layout(triangle_strip, max_vertices = 4) out;
in vec4 vColorV[];
out vec4 vColor;
uniform vec2 uViewport;
uniform float uWidth;
void main()
{
    vec4 p0 = gl_in[0].gl_Position;
    vec4 p1 = gl_in[1].gl_Position;
    vec2 d = (p1.xy - p0.xy) * uViewport;
    float l = length(d);
    vec2 dir = l > 1e-6 ? d / l : vec2(1.0, 0.0);
    vec2 nrm = vec2(-dir.y, dir.x);
    vec2 h = vec2(uWidth) / uViewport;
    vec2 off = nrm * h;
    vec2 ext = dir * h;
    gl_Position = vec4(p0.xy - ext + off, p0.zw); vColor = vColorV[0]; EmitVertex();
    gl_Position = vec4(p0.xy - ext - off, p0.zw); vColor = vColorV[0]; EmitVertex();
    gl_Position = vec4(p1.xy + ext + off, p1.zw); vColor = vColorV[1]; EmitVertex();
    gl_Position = vec4(p1.xy + ext - off, p1.zw); vColor = vColorV[1]; EmitVertex();
    EndPrimitive();
}";

        /// <summary>粗线着色器的错误信息（为空表示可用）</summary>
        public static string WideError { get; private set; }

        public bool WideAvailable => _wide != 0;

        private void InitWide()
        {
            int vs = Compile(ShaderType.VertexShader, VertexSrc.Replace("out vec4 vColor;", "out vec4 vColorV;").Replace("vColor = vec4", "vColorV = vec4"));
            int gs = Compile(ShaderType.GeometryShader, WideGeomSrc);
            int fs = Compile(ShaderType.FragmentShader, FragmentSrc);
            _wide = GL.CreateProgram();
            GL.AttachShader(_wide, vs);
            GL.AttachShader(_wide, gs);
            GL.AttachShader(_wide, fs);
            GL.LinkProgram(_wide);
            GL.GetProgram(_wide, GetProgramParameterName.LinkStatus, out int ok);
            GL.DeleteShader(vs);
            GL.DeleteShader(gs);
            GL.DeleteShader(fs);
            if (ok == 0)
            {
                WideError = "链接失败: " + GL.GetProgramInfoLog(_wide);
                GL.DeleteProgram(_wide);
                _wide = 0; // 不支持几何着色器时退回细线
                return;
            }
            _wRow0 = GL.GetUniformLocation(_wide, "uRow0");
            _wRow1 = GL.GetUniformLocation(_wide, "uRow1");
            _wDepth = GL.GetUniformLocation(_wide, "uDepthScale");
            _wFg = GL.GetUniformLocation(_wide, "uFg");
            _wBg = GL.GetUniformLocation(_wide, "uBg");
            _wMono = GL.GetUniformLocation(_wide, "uMono");
            _wLight = GL.GetUniformLocation(_wide, "uLight");
            _wAlpha = GL.GetUniformLocation(_wide, "uAlpha");
            _wViewport = GL.GetUniformLocation(_wide, "uViewport");
            _wWidth = GL.GetUniformLocation(_wide, "uWidth");
        }

        /// <summary>线宽（1/100 mm）对应的屏幕像素宽度；不到 1.5 像素按细线画</summary>
        private float WeightPx(int weight) => weight <= 25 ? 0f : (float)(weight / 100.0 * Settings.LineWeightPxPerMm);

        private bool IsWideRange(in LayerRange r) => Settings.ShowLineWeight && _wide != 0 && WeightPx(r.Weight) >= 1.5f;

        public void Init()
        {
            if (_initialized) return;
            int vs = Compile(ShaderType.VertexShader, VertexSrc);
            int fs = Compile(ShaderType.FragmentShader, FragmentSrc);
            _program = GL.CreateProgram();
            GL.AttachShader(_program, vs);
            GL.AttachShader(_program, fs);
            GL.LinkProgram(_program);
            GL.GetProgram(_program, GetProgramParameterName.LinkStatus, out int ok);
            if (ok == 0) throw new InvalidOperationException("着色器链接失败: " + GL.GetProgramInfoLog(_program));
            GL.DeleteShader(vs);
            GL.DeleteShader(fs);
            _uRow0 = GL.GetUniformLocation(_program, "uRow0");
            _uRow1 = GL.GetUniformLocation(_program, "uRow1");
            _uDepth = GL.GetUniformLocation(_program, "uDepthScale");
            _uFg = GL.GetUniformLocation(_program, "uFg");
            _uBg = GL.GetUniformLocation(_program, "uBg");
            _uPoint = GL.GetUniformLocation(_program, "uPointSize");
            _uMono = GL.GetUniformLocation(_program, "uMono");
            _uLight = GL.GetUniformLocation(_program, "uLight");
            _uAlpha = GL.GetUniformLocation(_program, "uAlpha");
            _ovLines = CreateBuffer();
            _ovTris = CreateBuffer();
            _ovScreen = CreateBuffer();
            try { InitWide(); }
            catch (Exception ex) { _wide = 0; WideError = ex.Message; }
            _initialized = true;
        }

        private static int Compile(ShaderType type, string src)
        {
            int s = GL.CreateShader(type);
            GL.ShaderSource(s, src);
            GL.CompileShader(s);
            GL.GetShader(s, ShaderParameter.CompileStatus, out int ok);
            if (ok == 0) throw new InvalidOperationException("着色器编译失败: " + GL.GetShaderInfoLog(s));
            return s;
        }

        private static Buffer CreateBuffer()
        {
            var b = new Buffer { Vao = GL.GenVertexArray(), Vbo = GL.GenBuffer() };
            GL.BindVertexArray(b.Vao);
            GL.BindBuffer(BufferTarget.ArrayBuffer, b.Vbo);
            GL.EnableVertexAttribArray(0);
            GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, GpuVertex.SizeInBytes, 0);
            GL.EnableVertexAttribArray(1);
            GL.VertexAttribPointer(1, 4, VertexAttribPointerType.UnsignedByte, true, GpuVertex.SizeInBytes, 12);
            GL.BindVertexArray(0);
            return b;
        }

        private static Buffer Upload(PrimitiveBuffer pb)
        {
            var b = CreateBuffer();
            GL.BindBuffer(BufferTarget.ArrayBuffer, b.Vbo);
            GL.BufferData(BufferTarget.ArrayBuffer, pb.VertexCount * GpuVertex.SizeInBytes, pb.Vertices, BufferUsageHint.StaticDraw);
            b.Count = pb.VertexCount;
            b.Ranges = pb.Ranges;
            return b;
        }

        private static void DeleteBuffer(Buffer b)
        {
            if (b == null) return;
            GL.DeleteBuffer(b.Vbo);
            GL.DeleteVertexArray(b.Vao);
        }

        public void SetScene(DrawingScene scene)
        {
            ReleaseScene();
            _scene = scene;
            ActiveSpaceIndex = 0;
        }

        /// <summary>释放场景的 CPU 顶点数组（上传后不再需要）</summary>
        public bool ReleaseCpuCopies { get; set; } = true;

        private SpaceGpu Gpu(SceneSpace s)
        {
            if (_gpu.TryGetValue(s, out var g)) return g;
            g = new SpaceGpu { Lines = Upload(s.Lines), Tris = Upload(s.Triangles), Points = Upload(s.Points) };
            if (ReleaseCpuCopies)
            {
                s.Lines.Vertices = Array.Empty<GpuVertex>();
                s.Triangles.Vertices = Array.Empty<GpuVertex>();
                s.Points.Vertices = Array.Empty<GpuVertex>();
            }
            _gpu[s] = g;
            return g;
        }

        public void ReleaseScene()
        {
            foreach (var g in _gpu.Values)
            {
                DeleteBuffer(g.Lines);
                DeleteBuffer(g.Tris);
                DeleteBuffer(g.Points);
            }
            _gpu.Clear();
            _scene = null;
        }

        private static float R(uint rgb) => ((rgb >> 16) & 0xFF) / 255f;
        private static float G(uint rgb) => ((rgb >> 8) & 0xFF) / 255f;
        private static float B(uint rgb) => (rgb & 0xFF) / 255f;

        private void SetCommonUniforms()
        {
            uint bg = Settings.Background, fg = Settings.Foreground;
            GL.Uniform4(_uFg, R(fg), G(fg), B(fg), 1f);
            GL.Uniform4(_uBg, R(bg), G(bg), B(bg), 1f);
            GL.Uniform1(_uPoint, Settings.PointSize);
            GL.Uniform1(_uMono, Settings.Monochrome ? 1 : 0);
            GL.Uniform1(_uLight, Settings.IsLightBackground ? 1 : 0);
            GL.Uniform1(_uAlpha, 1f);
        }

        /// <summary>设置 世界(相对 origin) → NDC 的变换</summary>
        private void SetTransform(ViewState v, Vec2 origin, double[] extra = null)
        {
            // 局部点 p → 世界 w = p + origin（或经 extra 仿射）→ NDC
            double sx = 2.0 * v.Scale / v.WidthPx, sy = 2.0 * v.Scale / v.HeightPx;
            double a = 1, b = 0, c = origin.X, d = 0, e = 1, f = origin.Y;
            if (extra != null)
            {
                // extra 作用于世界坐标：w' = E * w
                double ea = extra[0], eb = extra[1], ec = extra[2], ed = extra[3], ee = extra[4], ef = extra[5];
                a = ea; b = eb; c = ea * origin.X + eb * origin.Y + ec;
                d = ed; e = ee; f = ed * origin.X + ee * origin.Y + ef;
            }
            _row0 = new[] { (float)(a * sx), (float)(b * sx), (float)((c - v.CenterX) * sx) };
            _row1 = new[] { (float)(d * sy), (float)(e * sy), (float)((f - v.CenterY) * sy) };
            _curView = v;
            GL.Uniform3(_uRow0, _row0[0], _row0[1], _row0[2]);
            GL.Uniform3(_uRow1, _row1[0], _row1[1], _row1[2]);
        }

        private void DrawBuffer(Buffer b, PrimitiveType type, HashSet<int> hiddenExtra)
        {
            if (b == null || b.Count == 0) return;
            GL.BindVertexArray(b.Vao);
            var layers = _scene.Layers;
            foreach (var r in b.Ranges)
            {
                if (r.Layer < layers.Count && !layers[r.Layer].Visible) continue;
                if (hiddenExtra != null && hiddenExtra.Contains(r.Layer)) continue;
                if (type == PrimitiveType.Lines && IsWideRange(r)) continue; // 粗线在 DrawWide 里画
                GL.DrawArrays(type, r.Start, r.Count);
            }
        }

        /// <summary>按线宽画粗线（几何着色器），画完切回普通着色器</summary>
        private void DrawWide(Buffer b, HashSet<int> hiddenExtra)
        {
            if (b == null || b.Count == 0 || !Settings.ShowLineWeight || _wide == 0 || _curView == null) return;
            var layers = _scene.Layers;
            bool any = false;
            foreach (var r in b.Ranges)
            {
                if (IsWideRange(r)) { any = true; break; }
            }
            if (!any) return;
            GL.UseProgram(_wide);
            uint bg = Settings.Background, fg = Settings.Foreground;
            GL.Uniform4(_wFg, R(fg), G(fg), B(fg), 1f);
            GL.Uniform4(_wBg, R(bg), G(bg), B(bg), 1f);
            GL.Uniform1(_wMono, Settings.Monochrome ? 1 : 0);
            GL.Uniform1(_wLight, Settings.IsLightBackground ? 1 : 0);
            GL.Uniform1(_wAlpha, 1f);
            GL.Uniform3(_wRow0, _row0[0], _row0[1], _row0[2]);
            GL.Uniform3(_wRow1, _row1[0], _row1[1], _row1[2]);
            GL.Uniform1(_wDepth, _depthScale);
            GL.Uniform2(_wViewport, (float)_curView.WidthPx, (float)_curView.HeightPx);
            GL.BindVertexArray(b.Vao);
            foreach (var r in b.Ranges)
            {
                if (!IsWideRange(r)) continue;
                if (r.Layer < layers.Count && !layers[r.Layer].Visible) continue;
                if (hiddenExtra != null && hiddenExtra.Contains(r.Layer)) continue;
                GL.Uniform1(_wWidth, WeightPx(r.Weight));
                GL.DrawArrays(PrimitiveType.Lines, r.Start, r.Count);
            }
            GL.UseProgram(_program);
        }

        private void DrawSpace(SceneSpace s, ViewState v, double[] extra, HashSet<int> hidden)
        {
            var g = Gpu(s);
            SetTransform(v, s.Origin, extra);
            _depthScale = 1f / Math.Max(1, s.MaxOrder + 1);
            GL.Uniform1(_uDepth, _depthScale);
            DrawBuffer(g.Tris, PrimitiveType.Triangles, hidden);
            DrawBuffer(g.Lines, PrimitiveType.Lines, hidden);
            DrawWide(g.Lines, hidden);
            DrawBuffer(g.Points, PrimitiveType.Points, hidden);
        }

        /// <summary>渲染当前空间和叠加层（调用前已绑定目标帧缓冲）</summary>
        public void Render(ViewState v, OverlayGeometry overlay)
        {
            Init();
            GL.Viewport(0, 0, v.WidthPx, v.HeightPx);
            uint bg = Settings.Background;
            GL.ClearColor(R(bg), G(bg), B(bg), 1f);
            GL.ClearDepth(0.0);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            GL.Enable(EnableCap.ProgramPointSize);
            GL.Disable(EnableCap.CullFace);
            GL.Enable(EnableCap.Blend);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            GL.UseProgram(_program);
            SetCommonUniforms();

            var space = ActiveSpace;
            if (space != null)
            {
                _scene.EnsureBuilt(space);
                GL.Enable(EnableCap.DepthTest);
                GL.DepthFunc(DepthFunction.Gequal);
                if (!space.IsModel && _scene.Model != null)
                {
                    DrawPaper(space, v);
                    foreach (var vp in space.Viewports)
                    {
                        DrawViewport(space, vp, v);
                    }
                    GL.Disable(EnableCap.ScissorTest);
                    GL.Clear(ClearBufferMask.DepthBufferBit);
                }
                DrawSpace(space, v, null, null);
                GL.Disable(EnableCap.DepthTest);
            }

            if (overlay != null)
            {
                DrawOverlay(overlay, v, space?.Origin ?? Vec2.Zero);
            }
            GL.BindVertexArray(0);
            GL.UseProgram(0);
        }

        private void DrawPaper(SceneSpace space, ViewState v)
        {
            var b = space.PaperBounds;
            if (b.IsEmpty) return;
            b = b.Inflate(Math.Max(b.Width, b.Height) * 0.01);
            uint frame = Settings.IsLightBackground ? 0xFF808080u : 0xFF606060u;
            var o = space.Origin;
            var pts = new List<GpuVertex>
            {
                V(b.MinX - o.X, b.MinY - o.Y, frame), V(b.MaxX - o.X, b.MinY - o.Y, frame),
                V(b.MaxX - o.X, b.MinY - o.Y, frame), V(b.MaxX - o.X, b.MaxY - o.Y, frame),
                V(b.MaxX - o.X, b.MaxY - o.Y, frame), V(b.MinX - o.X, b.MaxY - o.Y, frame),
                V(b.MinX - o.X, b.MaxY - o.Y, frame), V(b.MinX - o.X, b.MinY - o.Y, frame),
            };
            GL.Disable(EnableCap.DepthTest);
            UploadDynamic(_ovLines, pts);
            SetTransform(v, o);
            GL.Uniform1(_uDepth, 0f);
            GL.BindVertexArray(_ovLines.Vao);
            GL.DrawArrays(PrimitiveType.Lines, 0, pts.Count);
            GL.Enable(EnableCap.DepthTest);
        }

        private static GpuVertex V(double x, double y, uint c) => new GpuVertex((float)x, (float)y, 0, c);

        private void DrawViewport(SceneSpace paper, SceneViewport vp, ViewState v)
        {
            var model = _scene.Model;
            // 视口矩形 → 屏幕像素裁剪
            var p0 = v.WorldToScreen(new Vec2(vp.PaperCenter.X - vp.PaperWidth / 2, vp.PaperCenter.Y - vp.PaperHeight / 2));
            var p1 = v.WorldToScreen(new Vec2(vp.PaperCenter.X + vp.PaperWidth / 2, vp.PaperCenter.Y + vp.PaperHeight / 2));
            int x0 = (int)Math.Floor(Math.Min(p0.X, p1.X)), x1 = (int)Math.Ceiling(Math.Max(p0.X, p1.X));
            int yTop = (int)Math.Floor(Math.Min(p0.Y, p1.Y)), yBot = (int)Math.Ceiling(Math.Max(p0.Y, p1.Y));
            x0 = Math.Max(0, x0);
            x1 = Math.Min(v.WidthPx, x1);
            yTop = Math.Max(0, yTop);
            yBot = Math.Min(v.HeightPx, yBot);
            if (x1 <= x0 || yBot <= yTop) return;
            GL.Enable(EnableCap.ScissorTest);
            GL.Scissor(x0, v.HeightPx - yBot, x1 - x0, yBot - yTop);
            GL.Clear(ClearBufferMask.DepthBufferBit);
            DrawSpace(model, v, vp.ModelToPaper(), vp.FrozenLayers);
            GL.Disable(EnableCap.ScissorTest);
        }

        private static void UploadDynamic(Buffer b, List<GpuVertex> verts)
        {
            GL.BindBuffer(BufferTarget.ArrayBuffer, b.Vbo);
            var arr = verts.ToArray();
            GL.BufferData(BufferTarget.ArrayBuffer, arr.Length * GpuVertex.SizeInBytes, arr, BufferUsageHint.StreamDraw);
            b.Count = arr.Length;
        }

        private void DrawOverlay(OverlayGeometry ov, ViewState v, Vec2 origin)
        {
            GL.Disable(EnableCap.DepthTest);
            GL.Uniform1(_uDepth, 0f);
            GL.Uniform1(_uMono, 0);
            GL.Uniform1(_uLight, 0);
            SetTransform(v, origin);
            if (ov.Triangles.Count > 0)
            {
                UploadDynamic(_ovTris, ov.Triangles);
                GL.BindVertexArray(_ovTris.Vao);
                GL.DrawArrays(PrimitiveType.Triangles, 0, _ovTris.Count);
            }
            if (ov.Lines.Count > 0)
            {
                UploadDynamic(_ovLines, ov.Lines);
                GL.BindVertexArray(_ovLines.Vao);
                GL.DrawArrays(PrimitiveType.Lines, 0, _ovLines.Count);
            }
            if (ov.ScreenLines.Count > 0)
            {
                // 屏幕像素坐标（左上原点）
                double sx = 2.0 / v.WidthPx, sy = -2.0 / v.HeightPx;
                GL.Uniform3(_uRow0, (float)sx, 0f, -1f);
                GL.Uniform3(_uRow1, 0f, (float)sy, 1f);
                UploadDynamic(_ovScreen, ov.ScreenLines);
                GL.BindVertexArray(_ovScreen.Vao);
                GL.DrawArrays(PrimitiveType.Lines, 0, _ovScreen.Count);
            }
        }

        public void Dispose()
        {
            if (!_initialized) return;
            ReleaseScene();
            DeleteBuffer(_ovLines);
            DeleteBuffer(_ovTris);
            DeleteBuffer(_ovScreen);
            GL.DeleteProgram(_program);
            _initialized = false;
        }
    }
}
