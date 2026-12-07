using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CadViewer.Core.Markup
{
    /// <summary>
    /// 批注存储：保存在 %LOCALAPPDATA%\CADViewer\Markups 下，按图纸完整路径区分，不修改原图纸，也不在图纸目录写文件。
    /// </summary>
    public static class MarkupStore
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = true };

        /// <summary>自检等场景下改用其他目录，避免影响正常批注</summary>
        public static string FolderOverride { get; set; }

        public static string Folder
        {
            get
            {
                string dir = FolderOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CADViewer", "Markups");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string PathFor(string drawingPath)
        {
            string key = Path.GetFullPath(drawingPath).ToLowerInvariant();
            byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(key));
            return Path.Combine(Folder, Convert.ToHexString(hash) + ".json");
        }

        public static MarkupDocument Load(string drawingPath)
        {
            string file = PathFor(drawingPath);
            if (File.Exists(file))
            {
                try
                {
                    var doc = JsonSerializer.Deserialize<MarkupDocument>(File.ReadAllText(file, Encoding.UTF8), Options);
                    if (doc != null)
                    {
                        doc.Measure ??= new MeasureSettings();
                        doc.Items ??= new System.Collections.Generic.List<MarkupItem>();
                        return doc;
                    }
                }
                catch (Exception)
                {
                    // 文件损坏：备份后从空白开始，避免覆盖丢失
                    try { File.Copy(file, file + ".bak", true); } catch (Exception) { }
                }
            }
            var fi = new FileInfo(drawingPath);
            return new MarkupDocument
            {
                DrawingPath = fi.FullName,
                DrawingSize = fi.Exists ? fi.Length : 0,
                DrawingTime = fi.Exists ? fi.LastWriteTime : DateTime.MinValue,
            };
        }

        public static void Save(MarkupDocument doc)
        {
            if (doc?.DrawingPath == null) return;
            string file = PathFor(doc.DrawingPath);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(doc, Options), Encoding.UTF8);
            File.Move(tmp, file, true);
        }

        /// <summary>导出到指定文件（便于分享或备份）</summary>
        public static void Export(MarkupDocument doc, string path)
        {
            File.WriteAllText(path, JsonSerializer.Serialize(doc, Options), Encoding.UTF8);
        }

        public static MarkupDocument Import(string path)
        {
            return JsonSerializer.Deserialize<MarkupDocument>(File.ReadAllText(path, Encoding.UTF8), Options);
        }
    }
}
