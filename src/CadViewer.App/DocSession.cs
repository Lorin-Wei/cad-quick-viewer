using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using CadViewer.Core.Geometry;
using CadViewer.Core.Markup;
using CadViewer.Core.Scene;
using CadViewer.Render;

namespace CadViewer.App
{
    /// <summary>一个打开的图纸标签页：场景、GPU 缓冲、视图、批注和撤销记录</summary>
    public sealed class DocSession
    {
        public string Path;
        public DrawingScene Scene;
        public MarkupDocument Markups;
        public SceneRenderer Renderer = new SceneRenderer();
        public readonly Dictionary<int, ViewState> Views = new Dictionary<int, ViewState>();
        public ViewState View = new ViewState();
        public readonly List<List<MarkupItem>> Undo = new List<List<MarkupItem>>();
        public readonly List<List<MarkupItem>> Redo = new List<List<MarkupItem>>();
        public MarkupItem Selected;
        public SceneText SearchMark;
        public List<Vec2> BlockMarks;
        public double UploadMs = -1;
        public double FirstShownMs;
        public Stopwatch OpenWatch;
        public bool XrefLoading;
        public string Status;
        public bool FromCache;

        public string Title => Path == null ? string.Empty : System.IO.Path.GetFileName(Path);
    }
}
