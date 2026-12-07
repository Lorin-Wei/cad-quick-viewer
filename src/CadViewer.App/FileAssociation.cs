using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace CadViewer.App
{
    /// <summary>
    /// DWG / DXF 文件关联。只写当前用户的注册表（HKCU\Software\Classes），不需要管理员权限，取消关联时全部删除。
    /// Windows 10/11 不允许程序自己改"默认打开方式"，注册后需要用户在"打开方式"对话框里勾选一次"始终使用此应用"。
    /// </summary>
    public static class FileAssociation
    {
        public const string ProgId = "CADViewer.Drawing";
        private const string AppKey = @"Software\CADViewer";
        private const string Classes = @"Software\Classes";
        private static readonly string[] Extensions = { ".dwg", ".dxf" };

        public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "CADViewer.exe");

        /// <summary>是否已注册（ProgId 存在）</summary>
        public static bool IsRegistered()
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{Classes}\{ProgId}\shell\open\command");
            return k != null;
        }

        /// <summary>注册的程序路径是否就是当前这个 exe（绿色版挪了目录后要更新）</summary>
        public static bool PointsToThisExe()
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{Classes}\{ProgId}\shell\open\command");
            var v = k?.GetValue(null) as string;
            return v != null && v.Contains(ExePath, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>当前 .dwg 的默认打开方式是不是本程序</summary>
        public static bool IsDefaultForDwg()
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.dwg\UserChoice");
            return string.Equals(k?.GetValue("ProgId") as string, ProgId, StringComparison.OrdinalIgnoreCase);
        }

        public static void Register()
        {
            string exe = ExePath;
            string cmd = $"\"{exe}\" \"%1\"";
            using (var p = Registry.CurrentUser.CreateSubKey($@"{Classes}\{ProgId}"))
            {
                p.SetValue(null, "CAD 图纸");
                p.SetValue("FriendlyTypeName", "CAD 图纸");
                using (var ic = p.CreateSubKey("DefaultIcon")) ic.SetValue(null, $"\"{exe}\",0");
                using (var c = p.CreateSubKey(@"shell\open\command")) c.SetValue(null, cmd);
                using (var s = p.CreateSubKey(@"shell\open")) s.SetValue("FriendlyAppName", "CAD 快速看图");
            }
            foreach (var ext in Extensions)
            {
                using var o = Registry.CurrentUser.CreateSubKey($@"{Classes}\{ext}\OpenWithProgids");
                o.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
            }
            // "打开方式"列表里显示的程序信息
            using (var a = Registry.CurrentUser.CreateSubKey($@"{Classes}\Applications\CADViewer.exe"))
            {
                a.SetValue("FriendlyAppName", "CAD 快速看图");
                using (var c = a.CreateSubKey(@"shell\open\command")) c.SetValue(null, cmd);
                using (var st = a.CreateSubKey("SupportedTypes"))
                {
                    foreach (var ext in Extensions) st.SetValue(ext, string.Empty);
                }
            }
            // "默认应用"设置页里列出本程序
            using (var cap = Registry.CurrentUser.CreateSubKey($@"{AppKey}\Capabilities"))
            {
                cap.SetValue("ApplicationName", "CAD 快速看图");
                cap.SetValue("ApplicationDescription", "DWG / DXF 本地看图、测量、批注");
                using var fa = cap.CreateSubKey("FileAssociations");
                foreach (var ext in Extensions) fa.SetValue(ext, ProgId);
            }
            using (var ra = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications"))
            {
                ra.SetValue("CADViewer", $@"{AppKey}\Capabilities");
            }
            NotifyShell();
        }

        public static void Unregister()
        {
            // 默认程序是本软件的，先恢复成原来的
            try { RestorePreviousDefault(); } catch (Exception) { }
            var cu = Registry.CurrentUser;
            cu.DeleteSubKeyTree($@"{Classes}\{ProgId}", false);
            cu.DeleteSubKeyTree($@"{Classes}\Applications\CADViewer.exe", false);
            foreach (var ext in Extensions)
            {
                using var o = cu.OpenSubKey($@"{Classes}\{ext}\OpenWithProgids", true);
                o?.DeleteValue(ProgId, false);
            }
            cu.DeleteSubKeyTree($@"{AppKey}\Capabilities", false);
            using (var k = cu.OpenSubKey(AppKey))
            {
                if (k != null && k.SubKeyCount == 0 && k.ValueCount == 0) cu.DeleteSubKey(AppKey, false);
            }
            using (var ra = cu.OpenSubKey(@"Software\RegisteredApplications", true))
            {
                ra?.DeleteValue("CADViewer", false);
            }
            NotifyShell();
        }

        // ------------------------------------------------------------------ 设为默认打开程序

        private const string UserChoiceRoot = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";

        public static string CurrentDefault(string ext)
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{UserChoiceRoot}\{ext}\UserChoice");
            return k?.GetValue("ProgId") as string;
        }

        /// <summary>
        /// 注册并直接设为 .dwg / .dxf 的默认打开程序（写 UserChoice 和校验值，同其他看图软件的做法），记下原来的默认程序以便取消时恢复。
        /// 返回 false 时（系统拒绝或校验没通过）再让用户用"打开方式"对话框手动选。
        /// </summary>
        public static bool RegisterAsDefault()
        {
            Register();
            bool ok = true;
            foreach (var ext in Extensions)
            {
                string prev = CurrentDefault(ext);
                if (!string.Equals(prev, ProgId, StringComparison.OrdinalIgnoreCase))
                {
                    using var pk = Registry.CurrentUser.CreateSubKey($@"{AppKey}\PreviousDefault");
                    pk.SetValue(ext, prev ?? string.Empty);
                }
                ok &= SetUserChoice(ext, ProgId);
            }
            NotifyShell();
            return ok && IsDefaultForDwg() && ResolvesToThisExe(".dwg");
        }

        /// <summary>取消关联：默认程序是本软件时，恢复成原来的默认程序</summary>
        public static void RestorePreviousDefault()
        {
            foreach (var ext in Extensions)
            {
                if (!string.Equals(CurrentDefault(ext), ProgId, StringComparison.OrdinalIgnoreCase)) continue;
                string prev = null;
                using (var pk = Registry.CurrentUser.OpenSubKey($@"{AppKey}\PreviousDefault")) prev = pk?.GetValue(ext) as string;
                bool restored = false;
                if (!string.IsNullOrEmpty(prev))
                {
                    using var cls = Registry.ClassesRoot.OpenSubKey(prev);
                    if (cls != null) restored = SetUserChoice(ext, prev);
                }
                if (!restored)
                {
                    RegDeleteKey(HKEY_CURRENT_USER, $@"{UserChoiceRoot}\{ext}\UserChoice");
                }
            }
            Registry.CurrentUser.DeleteSubKeyTree($@"{AppKey}\PreviousDefault", false);
        }

        /// <summary>写 UserChoice（ProgId + Hash）。校验值和写入时间（精确到分钟）有关，跨分钟写入时重试一次</summary>
        public static bool SetUserChoice(string ext, string progId)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                // 离整分钟太近就等过这一分钟，避免计算和写入落在不同的分钟
                if (DateTime.Now.Second >= 58) System.Threading.Thread.Sleep((61 - DateTime.Now.Second) * 1000);
                string path = $@"{UserChoiceRoot}\{ext}\UserChoice";
                // 系统给 UserChoice 加了"禁止修改值"的权限，只能删掉整个键重建；
                // .NET 的删除会先申请写权限而被拒绝，直接调 RegDeleteKey（只需要删除权限）
                int rc = RegDeleteKey(HKEY_CURRENT_USER, path);
                if (rc != 0 && rc != 2 /* 不存在 */) return false;
                DateTime minute = TruncateToMinute(DateTime.Now);
                string hash = UserChoiceHash(ext, Sid(), progId, minute);
                using (var k = Registry.CurrentUser.CreateSubKey(path))
                {
                    k.SetValue("ProgId", progId);
                    k.SetValue("Hash", hash);
                }
                if (TruncateToMinute(KeyWriteTime(path)) == minute) return true;
            }
            return false;
        }

        private static readonly UIntPtr HKEY_CURRENT_USER = new UIntPtr(0x80000001u);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegDeleteKey(UIntPtr hKey, string subKey);

        private static DateTime TruncateToMinute(DateTime t) => new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, 0, t.Kind);

        private static string Sid() => System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? string.Empty;

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegQueryInfoKey(Microsoft.Win32.SafeHandles.SafeRegistryHandle hKey, IntPtr cls, IntPtr clsLen, IntPtr reserved,
            IntPtr subKeys, IntPtr maxSubKeyLen, IntPtr maxClassLen, IntPtr values, IntPtr maxValueNameLen, IntPtr maxValueLen,
            IntPtr securityDescriptor, out long lastWriteTime);

        private static DateTime KeyWriteTime(string path)
        {
            using var k = Registry.CurrentUser.OpenSubKey(path);
            if (k == null) return DateTime.MinValue;
            return RegQueryInfoKey(k.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out long ft) == 0 ? DateTime.FromFileTime(ft) : DateTime.MinValue;
        }

        /// <summary>shell32.dll 里的固定字符串，参与校验值计算</summary>
        private static string UserExperience()
        {
            const string fallback = "User Choice set via Windows User Experience {D18B6DD5-6124-4341-9318-804003BAFA0B}";
            try
            {
                string dll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SystemX86), "shell32.dll");
                if (!File.Exists(dll)) dll = Path.Combine(Environment.SystemDirectory, "shell32.dll");
                string text = System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(dll));
                int a = text.IndexOf("User Choice set via Windows User Experience", StringComparison.Ordinal);
                int b = a >= 0 ? text.IndexOf('}', a) : -1;
                return a >= 0 && b > a ? text.Substring(a, b - a + 1) : fallback;
            }
            catch (Exception)
            {
                return fallback;
            }
        }

        /// <summary>
        /// UserChoice 校验值：扩展名 + 用户 SID + ProgId + 写入时间（分钟，FILETIME 十六进制）+ 固定字符串，转小写后
        /// 做 MD5，再按 Windows 的两轮混合运算得到 8 字节，Base64 编码。算法与公开的 SetUserFTA / PS-SFTA 一致。
        /// </summary>
        public static string UserChoiceHash(string ext, string sid, string progId, DateTime minute)
        {
            long ft = minute.ToFileTime();
            string time = ((uint)(ft >> 32)).ToString("x8") + ((uint)ft).ToString("x8");
            string info = (ext + sid + progId + time + UserExperience()).ToLowerInvariant();
            byte[] data = System.Text.Encoding.Unicode.GetBytes(info + "\0");
            byte[] md5 = System.Security.Cryptography.MD5.HashData(data);
            int lengthBase = data.Length;
            int length = ((lengthBase & 4) == 0 ? 1 : 0) + (lengthBase >> 2) - 1;
            if (length <= 1) return string.Empty;
            byte[] buf = new byte[data.Length + 16];
            Array.Copy(data, buf, data.Length);
            uint W(int i) => BitConverter.ToUInt32(buf, i);
            uint m0 = BitConverter.ToUInt32(md5, 0) | 1, m1 = BitConverter.ToUInt32(md5, 4) | 1;
            int count = ((length - 2) >> 1) + 1;

            // 第一轮
            uint md51 = unchecked(m0 + 0x69FB0000u), md52 = unchecked(m1 + 0x13DB0000u);
            uint cache = 0, out1 = 0, out2 = 0;
            int p = 0;
            unchecked
            {
                for (int c = 0; c < count; c++)
                {
                    uint r0 = W(p) + out1;
                    uint r1 = W(p + 4);
                    p += 8;
                    uint r2a = r0 * md51 - 0x10FA9605u * (r0 >> 16);
                    uint r2b = 0x79F8A395u * r2a + 0x689B6B9Fu * (r2a >> 16);
                    uint r3 = 0xEA970001u * r2b - 0x3C101569u * (r2b >> 16);
                    uint r4 = r3 + r1;
                    uint r5 = cache + r3;
                    uint r6a = r4 * md52 - 0x3CE8EC25u * (r4 >> 16);
                    uint r6b = 0x59C3AF2Du * r6a - 0x2232E0F1u * (r6a >> 16);
                    out1 = 0x1EC90001u * r6b + 0x35BD1EC9u * (r6b >> 16);
                    out2 = r5 + out1;
                    cache = out2;
                }
            }
            uint a1 = out1, a2 = out2;

            // 第二轮
            cache = 0; out1 = 0; out2 = 0; p = 0;
            unchecked
            {
                for (int c = 0; c < count; c++)
                {
                    uint r0 = W(p) + out1;
                    p += 8;
                    uint r1a = r0 * m0;
                    uint r1b = 0xB1110000u * r1a - 0x30674EEFu * (r1a >> 16);
                    uint r2a = 0x5B9F0000u * r1b - 0x78F7A461u * (r1b >> 16);
                    uint r2b = 0x12CEB96Du * (r2a >> 16) - 0x46930000u * r2a;
                    uint r3 = 0x1D830000u * r2b + 0x257E1D83u * (r2b >> 16);
                    uint r4a = m1 * (r3 + W(p - 4));
                    uint r4b = 0x16F50000u * r4a - 0x5D8BE90Bu * (r4a >> 16);
                    uint r5a = 0x96FF0000u * r4b - 0x2C7C6901u * (r4b >> 16);
                    uint r5b = 0x2B890000u * r5a + 0x7C932B89u * (r5a >> 16);
                    out1 = 0x9F690000u * r5b - 0x405B6097u * (r5b >> 16);
                    out2 = out1 + cache + r3;
                    cache = out2;
                }
            }
            var result = new byte[8];
            BitConverter.GetBytes(out1 ^ a1).CopyTo(result, 0);
            BitConverter.GetBytes(out2 ^ a2).CopyTo(result, 4);
            return Convert.ToBase64String(result);
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern int AssocQueryString(int flags, int str, string assoc, string extra, System.Text.StringBuilder outBuf, ref int outLen);

        /// <summary>Windows 实际会用哪个程序打开这种文件（校验值不对时系统会忽略 UserChoice）</summary>
        public static string ResolvedExecutable(string ext)
        {
            var sb = new System.Text.StringBuilder(1024);
            int len = sb.Capacity;
            return AssocQueryString(0, 2 /* ASSOCSTR_EXECUTABLE */, ext, null, sb, ref len) == 0 ? sb.ToString() : null;
        }

        /// <summary>校验算法自检：用系统已有的 UserChoice（按键的写入时间）重算校验值，与系统写的比对。只读不写</summary>
        public static string VerifyExistingHashes()
        {
            var sb = new System.Text.StringBuilder();
            using var root = Registry.CurrentUser.OpenSubKey(UserChoiceRoot);
            int ok = 0, bad = 0;
            foreach (var ext in root?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                string path = $@"{UserChoiceRoot}\{ext}\UserChoice";
                using var k = Registry.CurrentUser.OpenSubKey(path);
                if (k?.GetValue("ProgId") is not string pid || k.GetValue("Hash") is not string h) continue;
                string mine = UserChoiceHash(ext, Sid(), pid, TruncateToMinute(KeyWriteTime(path)));
                if (mine == h) ok++; else bad++;
                if (ok + bad <= 12 || mine != h) sb.AppendLine($"{ext,-8} {pid,-36} 系统 {h}  计算 {mine}  {(mine == h ? "一致" : "不一致")}");
            }
            sb.AppendLine($"一致 {ok} 个，不一致 {bad} 个");
            return sb.ToString();
        }
        public static bool ResolvesToThisExe(string ext) => string.Equals(ResolvedExecutable(ext), ExePath, StringComparison.OrdinalIgnoreCase);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        private static void NotifyShell() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OPENASINFO
        {
            public string pcszFile;
            public string pcszClass;
            public int oaifInFlags;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHOpenWithDialog(IntPtr hwnd, ref OPENASINFO info);

        /// <summary>
        /// 弹出系统"打开方式"对话框，让用户选本程序并勾选"始终使用此应用打开 .dwg 文件"。
        /// sampleFile 必须是一个存在的 .dwg 文件。
        /// </summary>
        public static bool ShowOpenWith(IntPtr owner, string sampleFile)
        {
            if (string.IsNullOrEmpty(sampleFile) || !File.Exists(sampleFile))
            {
                // 对话框只看扩展名，用临时目录里的空文件代替
                try
                {
                    sampleFile = Path.Combine(Path.GetTempPath(), "CADViewer-关联示例.dwg");
                    if (!File.Exists(sampleFile)) File.WriteAllBytes(sampleFile, Array.Empty<byte>());
                }
                catch (Exception)
                {
                    return false;
                }
            }
            var info = new OPENASINFO { pcszFile = sampleFile, oaifInFlags = 0x1 | 0x2 /* ALLOW_REGISTRATION | REGISTER_EXT */ };
            return SHOpenWithDialog(owner, ref info) == 0;
        }

        /// <summary>打开 Windows 的"默认应用"设置页</summary>
        public static void OpenDefaultAppsSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true }); }
            catch (Exception) { }
        }
    }
}
