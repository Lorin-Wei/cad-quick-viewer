using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace CadViewer.App
{
    /// <summary>程序设置（%LOCALAPPDATA%\CADViewer\settings.json）。只保存界面偏好和最近文件路径。</summary>
    public sealed class AppSettings
    {
        public List<string> RecentFiles { get; set; } = new List<string>();
        public uint Background { get; set; } = 0x212830;
        public bool Snap { get; set; } = true;
        public uint MarkupColor { get; set; } = 0xFF3B30;
        public double MarkupWidth { get; set; } = 2;
        public double MarkupTextPx { get; set; } = 18;
        public bool MarkupFill { get; set; }
        public double WindowWidth { get; set; } = 1440;
        public double WindowHeight { get; set; } = 900;
        public bool Maximized { get; set; }
        public bool SidePanel { get; set; } = true;
        public bool RibbonCollapsed { get; set; }
        public bool ShowLineWeight { get; set; }
        /// <summary>打开加速缓存</summary>
        public bool CacheEnabled { get; set; } = true;
        /// <summary>缓存目录，空 = 程序目录下的 Cache</summary>
        public string CacheFolder { get; set; } = string.Empty;
        public int CacheMaxMB { get; set; } = 1024;

        /// <summary>默认缓存目录：程序目录下的 Cache；程序目录不可写时退回 %LOCALAPPDATA%\CADViewer\Cache</summary>
        public static string DefaultCacheFolder()
        {
            string dir = Path.Combine(AppContext.BaseDirectory, "Cache");
            try
            {
                Directory.CreateDirectory(dir);
                string probe = Path.Combine(dir, ".write-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return dir;
            }
            catch (Exception)
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CADViewer", "Cache");
            }
        }

        public string EffectiveCacheFolder => string.IsNullOrWhiteSpace(CacheFolder) ? DefaultCacheFolder() : CacheFolder;

        /// <summary>把缓存设置交给读图模块</summary>
        public void ApplyCache()
        {
            Core.Scene.SceneCache.Enabled = CacheEnabled;
            Core.Scene.SceneCache.FolderOverride = EffectiveCacheFolder;
            Core.Scene.SceneCache.MaxTotalBytes = Math.Max(100, CacheMaxMB) * 1024L * 1024;
        }
        public List<string> RecentCommands { get; set; } = new List<string>();
        public List<string> FontDirectories { get; set; } = new List<string>();

        private static string FilePath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CADViewer");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        public static AppSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new AppSettings();
                }
            }
            catch (Exception)
            {
            }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            }
            catch (Exception)
            {
            }
        }

        public void AddRecent(string path)
        {
            RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            RecentFiles.Insert(0, path);
            if (RecentFiles.Count > 20) RecentFiles.RemoveRange(20, RecentFiles.Count - 20);
        }
    }
}
