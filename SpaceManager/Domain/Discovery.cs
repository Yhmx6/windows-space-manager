using System;
using System.Globalization;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Security;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Runtime.InteropServices;
using System.Text;
using System.Diagnostics;
using Microsoft.Win32;

namespace SpaceManager
{
    /// <summary>不执行卸载字符串，不调用会触发安装修复的 Win32_Product。</summary>
    internal static class Discovery
    {
        private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        internal static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        internal static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        internal static readonly string Profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        internal static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        internal static readonly string ProgramFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        internal static readonly string ProgramFiles32 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        internal static readonly string Common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        internal static readonly string Programs = Path.Combine(Local, "Programs");
        internal static readonly string Downloads = GetDownloadsFolder();
        internal static readonly string[] General ={ Local,Roaming,Profile,Windows,ProgramFiles,ProgramFiles32,Common,Programs,
            Path.GetDirectoryName(Local),Path.GetDirectoryName(Profile),Environment.SystemDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),Path.Combine(Profile,"Downloads"),Downloads,
            Path.Combine(ProgramFiles,"Common Files"),Path.Combine(ProgramFiles32,"Common Files"),Path.Combine(ProgramFiles,"WindowsApps") };
        internal static bool Recoverable(Exception e) => e is Win32Exception || e is InvalidDataException || e is IOException ||
            e is SecurityException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException ||
            e is InvalidOperationException || e is COMException || e is FormatException || e is OverflowException;
        internal static bool ReasonableRoot(string p)
        {
            if (!Ntfs.IsDrivePath(p) || p.Length <= 3 || !Ntfs.LocalDrive(p) || General.Any(s => Ntfs.Same(p, s)) || Ntfs.Inside(p, Windows))
                return false;
            if (GenericName(Path.GetFileName(p)))
                return false;
            return !Ntfs.Inside(p, Path.Combine(Ntfs.Root(p), "$Recycle.Bin")) && !Ntfs.Inside(p, Path.Combine(Ntfs.Root(p), "System Volume Information"));
        }
        private static readonly HashSet<string> GenericFolders = new HashSet<string>(new[] { "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "AppData", "Local", "Roaming", "Common Files", "WindowsApps", "Packages", "System32", "SysWOW64", "$Recycle.Bin", "System Volume Information", "Temp", "TMP", "Programs", "apps", "app", "application", "applications", "tools", "games", "data", "download", "downloads", "movies", "pictures", "documents", "music", "desktop", "public", "软件", "工具", "游戏", "应用", "程序", "下载", "下载目录", "文档", "桌面", "工作", "资料", "电脑软件", "常用软件", "电脑游戏", "我的游戏", "软件安装", "工作目录", "Program", "Software", "SteamLibrary", "steamapps", "common", "Libraries" }, Info.CI);
        private static bool GenericName(string name) => !string.IsNullOrEmpty(name) && GenericFolders.Contains(name);
        private static string Simplify(string text) => new string((text ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        private static bool NameMatches(string a, string b)
        {
            string aa = Simplify(a), bb = Simplify(b);
            if (aa.Length < 2 || bb.Length < 2)
                return false;
            if (aa == bb)
                return true;
            if (aa.Length < 4 && aa.All(c => c < 128))
                return false;
            return bb.Contains(aa);
        }
        private static bool MatchesExe(string name, string exe)
        {
            if (string.IsNullOrEmpty(exe) || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return false;
            var stem = Path.GetFileNameWithoutExtension(exe);
            string small = stem.ToLowerInvariant();
            if (new[] { "install", "setup", "remove", "unins", "update", "launcher", "redist", "helper" }.Any(s => small.Contains(s)))
                return false;
            if (NameMatches(stem, name))
                return true;
            try
            {
                var meta = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
                if (NameMatches(meta.ProductName, name) || NameMatches(name, meta.ProductName) || NameMatches(meta.FileDescription, name))
                    return true;
            }
            catch (Exception e) when (Recoverable(e)) { }
            return false;
        }
        private static string CandidateDirectory(string name, string exe, bool fromIcon)
        {
            if (string.IsNullOrEmpty(exe) || Ntfs.Inside(exe, Path.GetTempPath()) || Ntfs.Inside(exe, Common) || Ntfs.Inside(exe, Path.Combine(ProgramFiles, "Common Files")) || Ntfs.Inside(exe, Path.Combine(ProgramFiles32, "Common Files")))
                return "";
            var parent = Path.GetDirectoryName(exe);
            if (parent == null)
                return "";
            bool program = Ntfs.Under(parent, ProgramFiles) || Ntfs.Under(parent, ProgramFiles32) || Ntfs.Under(parent, Programs);
            var directories = new[] { "bin", "bin64", "bin32", "x64", "x86", "win64", "win32", "Application", "app", "current", "uninstall", "uninstaller", "installer", "binaries", "amd64", "release", "client" };
            for (int i = 0; i < 3 && parent?.Length > 3; i++)
            {
                string leaf = Path.GetFileName(parent);
                if (directories.Contains(leaf, Info.CI) || Version.TryParse(leaf, out _))
                {
                    parent = Path.GetDirectoryName(parent);
                    continue;
                }
                if (!ReasonableRoot(parent) || GenericName(leaf))
                    return "";
                bool labeled = NameMatches(leaf, name);
                if (labeled || (program && fromIcon && MatchesExe(name, exe)) || (program && !fromIcon && i == 0))
                    return parent;
                if (fromIcon && i == 0 && parent.Split('\\').Length >= 3 && MatchesExe(name, exe) && NameMatches(leaf, Path.GetFileNameWithoutExtension(exe)))
                    return parent;
                break;
            }
            return "";
        }
        private static string Value(RegistryKey k, string name) => k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        [DllImport("shell32.dll", ExactSpelling = true)]
        private static extern int SHGetKnownFolderPath(ref Guid guid, uint opts, IntPtr token, out IntPtr path);
        private static string GetDownloadsFolder()
        {
            var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            IntPtr ptr = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(ref id, 0x4000, IntPtr.Zero, out ptr) >= 0 && ptr != IntPtr.Zero)
                {
                    string path = Ntfs.Normalize(Marshal.PtrToStringUni(ptr));
                    if (path.Length > 3)
                        return path;
                }
            }
            finally { if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr); }
            return Path.Combine(Profile, "Downloads");
        }
        [DllImport("msi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint MsiGetProductInfoW(string code, string prop, StringBuilder value, ref uint count);
        private static string InstallerRoot(string product)
        {
            if (!Guid.TryParseExact(product, "B", out var guid))
                return "";
            var buffer = new StringBuilder(2048);
            uint count = (uint)buffer.Capacity;
            return MsiGetProductInfoW(guid.ToString("B").ToUpperInvariant(), "InstallLocation", buffer, ref count) == 0 ? Ntfs.Normalize(buffer.ToString()) : "";
        }
        // App Paths 只作为补充证据。必须能唯一匹配到本机可执行文件，不用模糊同名合并条目。
        internal static Dictionary<string, string> RegisteredPaths(CancellationToken token)
        {
            var paths = new Dictionary<string, string>(Info.CI);
            var seen = new HashSet<string>(Info.CI);
            void Add(string text, string value)
            {
                string key = Simplify(text);
                if (key.Length < 3)
                    return;
                if (paths.TryGetValue(key, out var first) && !Info.CI.Equals(first, value))
                    paths[key] = "";
                else
                    paths[key] = value;
            }
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
                {
                    try
                    {
                        using var b = RegistryKey.OpenBaseKey(hive, view);
                        using var p = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths");
                        if (p == null)
                            continue;
                        foreach (string name in p.GetSubKeyNames())
                        {
                            token.ThrowIfCancellationRequested();
                            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                                continue;
                            try
                            {
                                using var k = p.OpenSubKey(name);
                                if (k == null)
                                    continue;
                                string file = Executable(Value(k, ""));
                                if (file == "" || !Info.CI.Equals(Path.GetFileName(file), name) || !seen.Add(file))
                                    continue;
                                string stem = Path.GetFileNameWithoutExtension(name);
                                if (stem.IndexOf("uninst", StringComparison.OrdinalIgnoreCase) >= 0 || stem.IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0)
                                    continue;
                                Add(stem, file);
                                var info = FileVersionInfo.GetVersionInfo(file);
                                Add(info.ProductName, file);
                                Add(info.FileDescription, file);
                            }
                            catch (Exception e) when (Recoverable(e)) { }
                        }
                    }
                    catch (Exception e) when (Recoverable(e)) { }
                }
            return paths;
        }
        private static string Executable(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return "";
            string raw = Environment.ExpandEnvironmentVariables(value.Trim());
            int last = raw.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (last < 0)
                return "";
            if (last + 4 < raw.Length && !" ,\"".Contains(raw[last + 4]))
                return "";
            var path = Ntfs.Normalize(raw.Substring(0, last + 4));
            if (path.Length < 5 || !Ntfs.LocalDrive(path) || Ntfs.Inside(path, Windows) || !Ntfs.SafeParents(path, out _) || !File.Exists(path))
                return "";
            return path;
        }
        // A registered icon is a display resource only. It must not turn into
        // an executable identity, a measured root, or an uninstall command.
        internal static int ResourceIndex(string value)
        {
            int split=value?.LastIndexOf(',')??-1;
            return split>0 && int.TryParse(value.Substring(split+1).Trim(),out var idx) && idx>=-65535 && idx<=65535?idx:0;
        }
        internal static string RegisteredIcon(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            try
            {
                string path = Environment.ExpandEnvironmentVariables(value.Trim());
                int splitter = path.LastIndexOf(',');
                if (splitter > 0 && int.TryParse(path.Substring(splitter + 1).Trim(), out _))
                    path = path.Substring(0, splitter).Trim();
                path = Ntfs.Normalize(path.Trim('"'));
                if (string.IsNullOrEmpty(path) || !Ntfs.SafeParents(path,out _) || !File.Exists(path))return "";
                string ext=Path.GetExtension(path).ToLowerInvariant();
                if(ext is ".dll" or ".exe")return path;
                if(ext is not (".png" or ".jpg" or ".jpeg" or ".ico"))return "";
                long length = new FileInfo(path).Length;
                return length > 0 && length < 4194304 ? path : "";
            }
            catch (Exception ex) when (Recoverable(ex)) { return ""; }
        }
        private static bool Background(string name)
        {
            string n = name.ToLowerInvariant();
            return new[]{"redistributable","runtime","driver","service pack","webview2","shared framework","targeting pack",
                "sdk ","hosting bundle","update for","update health","visual c++","hotfix","helper","elevation service",
                "synchronization","onedrive","sync client","驱动","运行库","语言包","更新程序","同步助手","服务组件"}.Any(s => n.Contains(s));
        }
        private static List<Installed> RegistryApps(List<string> warnings, CancellationToken ct)
        {
            var apps = new List<Installed>();
            int skipped = 0;
            var registered = RegisteredPaths(ct);
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using var b = RegistryKey.OpenBaseKey(hive, view);
                        using var group = b.OpenSubKey(Uninstall);
                        if (group == null)
                            continue;
                        foreach (var sub in group.GetSubKeyNames())
                        {
                            ct.ThrowIfCancellationRequested();
                            try
                            {
                                using var k = group.OpenSubKey(sub);
                                if (k == null)
                                    continue;
                                var name = Info.Clean(Value(k, "DisplayName"));
                                if (name.Length == 0 || Convert.ToString(k.GetValue("SystemComponent"), CultureInfo.InvariantCulture) == "1" || !string.IsNullOrWhiteSpace(Value(k, "ParentKeyName")))
                                    continue;
                                string publisher = Info.Clean(Value(k, "Publisher"));
                                string version = Info.Clean(Value(k, "DisplayVersion"), 100);
                                var install = Ntfs.Normalize(Environment.ExpandEnvironmentVariables(Value(k, "InstallLocation")));
                                string displayIcon = Value(k, "DisplayIcon");
                                string icon = Executable(displayIcon);
                                string resource = icon.Length == 0 ? RegisteredIcon(displayIcon) : "";
                                string reg = "reg:" + hive + ":" + sub;
                                string sid = sub.StartsWith("Steam App ", StringComparison.OrdinalIgnoreCase) ? sub.Substring(10).Trim() : "";
                                if (!Steam.Number(sid))
                                    sid = "";
                                if (!ReasonableRoot(install))
                                    install = "";
                                string src = (hive == RegistryHive.CurrentUser ? "当前用户" : "本机") + "登记" + (view == RegistryView.Registry64 ? " · 64 位" : " · 32 位");
                                string evidence = "安装位置登记";
                                if (install == "" && sid == "" && Convert.ToString(k.GetValue("WindowsInstaller"), CultureInfo.InvariantCulture) == "1")
                                {
                                    var path = InstallerRoot(sub);
                                    if (ReasonableRoot(path))
                                    {
                                        install = path;
                                        evidence = "Windows Installer 产品登记";
                                    }
                                }
                                if (sid == "" && icon == "" && registered.TryGetValue(Simplify(name), out var found) && found != "")
                                {
                                    icon = found;
                                    src += " / App Paths";
                                }
                                if (install == "" && sid == "")
                                {
                                    string exe = icon;
                                    if (exe == "")
                                        exe = Executable(Value(k, "UninstallString"));
                                    if (exe != "" && !Background(name))
                                        install = CandidateDirectory(name, exe, icon != "");
                                    if (install != "")
                                        evidence = icon != "" ? "应用图标与目录匹配（推断）" : "独立卸载程序目录（推断）";
                                }
                                if (sid != "" && install != "" && install.Replace('/', '\\').IndexOf(@"\steamapps\common\", StringComparison.OrdinalIgnoreCase) < 0)
                                    install = "";
                                string key = sid != "" ? "steam:" + sid : "app:" + Info.Id(reg + "|" + publisher);
                                var a = new Installed
                                {
                                    Id = key,
                                    Name = name,
                                    Publisher = publisher,
                                    Version = version,
                                    Kind = sid != "" ? "Steam 游戏" : "桌面应用",
                                    Source = src,
                                    Exe = icon,
                                    SteamId = sid,
                                    Background = Background(name),
                                    IconPath = resource.Length > 0 ? resource : icon,
                                    IconNumber = ResourceIndex(displayIcon),
                                    Keys = { key }
                                };
                                if (install != "")
                                    a.Roots.Add(new RootInfo { Path = install, Role = sid != "" ? "游戏本体" : "应用本体", Source = evidence });
                                if (install == "")
                                {
                                    a.Note = "没有可靠的安装目录，可手动关联";
                                    if (sid == "" && !a.Background && MatchesExe(name, icon))
                                    {
                                        a.Roots.Add(new RootInfo { Path = icon, Role = "已知主程序", Source = "仅确认程序文件，非完整安装量" });
                                        a.Note = "当前只计入已识别的可执行文件";
                                    }
                                }
                                if (long.TryParse(Convert.ToString(k.GetValue("EstimatedSize"), CultureInfo.InvariantCulture), out var kb) && kb > 0 && kb <= long.MaxValue / 1024)
                                    a.Estimate = kb * 1024;
                                apps.Add(a);
                            }
                            catch (Exception e) when (Recoverable(e)) { skipped++; }
                        }
                    }
                    catch (Exception e) when (Recoverable(e)) { warnings.Add("部分应用登记项不可访问"); }
                }
            if (skipped > 0)
                warnings.Add("有 " + skipped + " 条应用记录无法读取");
            return apps;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static List<Installed> UserPackages(List<string> warnings, CancellationToken ct)
        {
            var result = new List<Installed>();
            int skipped = 0;
            var manager = new global::Windows.Management.Deployment.PackageManager();
            foreach (var p in manager.FindPackagesForUser(string.Empty))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (p.IsFramework || p.IsResourcePackage || p.IsBundle)
                        continue;
                    var family = p.Id.FamilyName;
                    if (string.IsNullOrWhiteSpace(family))
                        continue;
                    string d = "", name = "", publisher = "";
                    try
                    {
                        d = Ntfs.Normalize(p.InstalledLocation?.Path);
                    }
                    catch (Exception e) when (PackageCatalog.OptionalField(e)) { }
                    if (Ntfs.Inside(d, Path.Combine(Windows, "SystemApps")))
                        continue;
                    try
                    {
                        name = Info.Clean(p.DisplayName);
                        publisher = Info.Clean(p.PublisherDisplayName);
                    }
                    catch (Exception e) when (PackageCatalog.OptionalField(e)) { }
                    if (name.Length == 0 || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase))
                        name = p.Id.Name;
                    var v = p.Id.Version;
                    string id = "msix:" + family;
                    var item = new Installed
                    {
                        Id = id,
                        Name = name,
                        Publisher = publisher,
                        Kind = "商店应用",
                        Source = "当前用户应用包",
                        PackageFamily = family,
                        Keys = { id },
                        Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                        Background = Background(name)
                    };
                    if (ReasonableRoot(d))
                        item.Roots.Add(new RootInfo { Path = d, Source = "系统包安装目录" });
                    try
                    {
                        var logo = p.Logo;
                        if (logo != null && logo.IsFile && Ntfs.Under(logo.LocalPath, d) && logo.LocalPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            item.IconPath = Ntfs.Normalize(logo.LocalPath);
                    }
                    catch (Exception e) when (PackageCatalog.OptionalField(e)) { }
                    var folder = Path.Combine(Local, "Packages", family);
                    if (Ntfs.SafeParents(folder, out _) && Directory.Exists(folder))
                        item.Roots.Add(new RootInfo { Path = folder, Role = "应用数据", Source = "当前用户包族标识" });
                    if (item.Roots.Count == 0)
                        item.Note = "系统包未提供可访问位置";
                    result.Add(item);
                }
                catch (Exception ex) when (PackageCatalog.OptionalField(ex)) { skipped++; }
            }
            if (skipped != 0)
                warnings.Add("有 " + skipped + " 个应用包未能完整读取");
            return result;
        }

        private static void KnownFolders(Installed app)
        {
            string file = Path.GetFileName(app.Exe ?? "").ToLowerInvariant();
            string name = app.Name.ToLowerInvariant();
            void Guess(string location, string role)
            {
                if (ReasonableRoot(location) && Ntfs.SafeParents(location, out _) && Directory.Exists(location) && !app.Roots.Any(x => Ntfs.Same(x.Path, location)))
                    app.Roots.Add(new RootInfo { Path = location, Role = role, Source = "本机目录与应用身份匹配（推断）" });
            }
            void CacheAt(string location)
            {
                if (Ntfs.SafeParents(location, out _) && Directory.Exists(location) && !app.Roots.Any(r => Ntfs.Same(location, r.Path)))
                    app.Roots.Add(new RootInfo { Path = location, Role = "缓存（只读）", Source = "已识别的应用缓存目录，仅计量，不直接回收" });
            }
            void BrowserData(string location)
            {
                Guess(location, "浏览器数据");
                if (!Ntfs.SafeParents(location, out _))
                    return;
                try
                {
                    foreach (var folder in Ntfs.Enumerate(location).Where(x => x.Directory && !x.Indirect))
                    {
                        string profile = Path.GetFileName(folder.Path);
                        if (!Info.CI.Equals(profile, "Default") && (!profile.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase) || !int.TryParse(profile.Substring(8), out _)))
                            continue;
                        foreach (var sub in new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache" })
                            CacheAt(Path.Combine(folder.Path, sub));
                    }
                }
                catch (Exception e) when (Recoverable(e)) { }
            }
            if (file == "chrome.exe" && name.Contains("chrome") && !name.Contains("beta") && !name.Contains("canary") && !name.Contains("dev"))
                BrowserData(Path.Combine(Local, @"Google\Chrome\User Data"));
            if (file == "msedge.exe" && name == "microsoft edge")
                BrowserData(Path.Combine(Local, @"Microsoft\Edge\User Data"));
            if (file == "code.exe" && name.Contains("visual studio code"))
            {
                Guess(Path.Combine(Roaming, "Code"), "应用数据");
                foreach (var sub in new[] { "CachedData", "Code Cache", "GPUCache", @"Cache\Cache_Data" })
                    CacheAt(Path.Combine(Roaming, "Code", sub));
            }
            if (file == "firefox.exe" && name.Contains("firefox"))
            {
                Guess(Path.Combine(Local, @"Mozilla\Firefox"), "应用数据");
                Guess(Path.Combine(Roaming, @"Mozilla\Firefox"), "应用数据");
            }
            if (file == "steam.exe" && name == "steam")
            {
                var baseDir = Path.GetDirectoryName(app.Exe);
                CacheAt(Path.Combine(baseDir, @"appcache\httpcache"));
                foreach (var r in app.Roots.Where(r => Ntfs.Same(r.Path, baseDir)))
                    r.Source = "Steam 客户端，游戏库单列";
            }
        }

        internal static void AddOrMerge(Dictionary<string, Installed> byKey, Installed app)
        {
            if (!byKey.TryGetValue(app.Id, out var target))
            {
                target = byKey.Values.FirstOrDefault(t => app.SteamId == "" && t.SteamId == "" && !t.OnlyManual && !app.OnlyManual &&
                    Info.CI.Equals(t.Name, app.Name) && t.Roots.Count > 0 && app.Roots.Count > 0 &&
                    Ntfs.Same(t.Roots[0].Path, app.Roots[0].Path) &&
                    (string.IsNullOrEmpty(t.Publisher) || string.IsNullOrEmpty(app.Publisher) || Info.CI.Equals(t.Publisher, app.Publisher)));
                if (target == null)
                {
                    byKey.Add(app.Id, app);
                    return;
                }
            }
            if (app.SteamId == "" && target.SteamId == "" && !Info.CI.Equals(app.Name, target.Name) &&
                !target.Roots.Any(t => app.Roots.Any(r => Ntfs.Same(t.Path, r.Path))))
            {
                app.Id += ":" + Info.Id(app.Name);
                if (!byKey.ContainsKey(app.Id))
                    byKey.Add(app.Id, app);
                return;
            }
            foreach (var r in app.Roots)
                if (!target.Roots.Any(t => Ntfs.Same(t.Path, r.Path)))
                    target.Roots.Add(r);
            if (!target.Source.Contains(app.Source))
                target.Source += " / " + app.Source;
            if (target.Exe == "")
                target.Exe = app.Exe;
            if (target.IconPath == "")
            {
                target.IconPath = app.IconPath;
                target.IconNumber = app.IconNumber;
            }
            if (target.Version == "")
                target.Version = app.Version;
            if (target.Publisher == "" || target.Publisher == "Steam")
                target.Publisher = app.Publisher;
            if (target.Roots.Count > 0)
                target.Note = "";
            if (!target.Estimate.HasValue)
                target.Estimate = app.Estimate;
            target.Keys = target.Keys.Concat(app.Keys).Distinct(Info.CI).ToList();
        }
        public static Snapshot Discover(Snapshot last, Dictionary<string, Preference> preferences, CancellationToken ct,
            IProgress<ProgressInfo> progress = null,bool manualOnly=false)
        {
            void Report(string title) => progress?.Report(new ProgressInfo { Stage = "发现本机应用", Detail = title });
            var result = new Snapshot { Volumes = Ntfs.Drives(), DiscoveryOnly = true };
            var now = DateTime.UtcNow.Ticks;
            foreach (var v in last.Volumes)
            {
                var current = result.Drive(v.Id);
                if (current == null)
                {
                    var d = v.Copy();
                    d.Online = false;
                    result.Volumes.Add(d);
                }
                else
                {
                    var backup = v.Copy();
                    backup.CaptureSummary(last.Saved);
                    backup.AdoptSpace(current);
                    result.Volumes[result.Volumes.IndexOf(current)] = backup;
                }
            }
            var map = new Dictionary<string, Installed>(Info.CI);
            if(!manualOnly)
            {
                Report("读取 Steam 本地清单");
                foreach (var x in Steam.Read(Steam.InstallRoots(), result.Warnings, ct))
                    AddOrMerge(map, x);
                Report("检查当前用户与本机应用登记");
                foreach (var x in RegistryApps(result.Warnings, ct))
                    AddOrMerge(map, x);
                Report("核对当前用户的商店应用");
                try
                {
                    foreach (var x in UserPackages(result.Warnings, ct))
                        AddOrMerge(map, x);
                }
                catch (Exception e) when (!(e is OperationCanceledException)) { result.Warnings.Add("当前用户的商店应用未能全部读取。" + Info.ShortError(e)); }
            }
            foreach (var m in preferences.Values.Where(p => p.Portable))
            {
                ct.ThrowIfCancellationRequested();
                if (map.ContainsKey(m.Id))
                    continue;
                var a = new Installed { Id = m.Id, Name = Info.Clean(m.ManualName), OnlyManual = true, Kind = "便携应用", Source = "手动添加", Keys = { m.Id } };
                map[a.Id] = a;
            }
            var previous = last.Apps.ToDictionary(a => a.Id, Info.CI);
            var volumes = result.Volumes.Where(v => v.Online).ToDictionary(v => v.Root, Info.CI);
            foreach (var a in map.Values)
            {
                ct.ThrowIfCancellationRequested();
                if (!a.OnlyManual)
                    KnownFolders(a);
                previous.TryGetValue(a.Id, out var old);
                a.Discovered = old?.Discovered > 0 ? old.Discovered : now;
                if (preferences.TryGetValue(a.Id, out var pref))
                {
                    foreach (var path in pref.Folders)
                    {
                        var anchor = pref.Anchors?.FirstOrDefault(x => Ntfs.Same(x.Path, path));
                        string mapped = anchor?.Mapped(result.Volumes);
                        var normalized = Ntfs.Normalize(mapped ?? path);
                        if (normalized.Length <= 3 || a.Roots.Any(r => Ntfs.Same(r.Path, normalized)))
                            continue;
                        bool main = a.OnlyManual && (Ntfs.Same(path, pref.ManualExe) || Ntfs.Same(path, Path.GetDirectoryName(pref.ManualExe)));
                        bool rejected = anchor != null && (mapped == null || !Ntfs.SafeParents(normalized, out _) || Ntfs.TryTag(normalized) != anchor.Entity);
                        if (main && !rejected && Ntfs.IsDrivePath(pref.ManualExe))
                        {
                            a.Exe = Ntfs.Root(normalized) + pref.ManualExe.Substring(3);
                            a.IconPath = a.Exe;
                        }
                        a.Roots.Add(new RootInfo
                        {
                            Path = normalized,
                            SourcePath = path,
                            Role = main ? (Ntfs.Same(path, pref.ManualExe) ? "已知主程序" : "便携目录") : "关联资料",
                            Source = "手动确认",
                            Manual = true,
                            VolId = anchor?.Volume ?? "",
                            ConfirmedIdentity = anchor?.Entity ?? "",
                            RequiresReview = rejected,
                            Historical = rejected,
                            Status = rejected ? (mapped == null ? "已关联的磁盘未连接" : "原位置不可用或身份已变化，请重新确认") : "待扫描"
                        });
                    }
                }
                for (int i = 0; i < a.Roots.Count; i++)
                {
                    var r = a.Roots[i];
                    var v = volumes.TryGetValue(Ntfs.Root(r.Path), out var disk) ? disk : null;
                    var lastRoot = old?.Roots.FirstOrDefault(t => t.Manual == r.Manual && (Ntfs.Same(t.Path, r.Path) || (r.Manual && r.ConfirmedIdentity != "" && r.ConfirmedIdentity == t.ConfirmedIdentity)));
                    if (r.RequiresReview)
                    {
                        if (lastRoot != null)
                        {
                            r.Bytes = lastRoot.Bytes;
                            r.Count = lastRoot.Count;
                            r.Logical = lastRoot.Logical;
                            r.Scanned = lastRoot.Scanned;
                        }
                        continue;
                    }
                    if (lastRoot != null && !string.IsNullOrEmpty(lastRoot.VolId) && (v == null || v.Id != lastRoot.VolId) && result.Drive(lastRoot.VolId)?.Online != true)
                    {
                        var hist = lastRoot.Copy();
                        hist.Historical = true;
                        hist.Status = "磁盘离线或盘符已更换";
                        a.Roots[i] = hist;
                        continue;
                    }
                    r.VolId = v?.Id ?? "";
                    if (lastRoot != null && v?.Id == lastRoot.VolId && lastRoot.Scanned > 0)
                    {
                        r.Bytes = lastRoot.Bytes;
                        r.Count = lastRoot.Count;
                        r.Skip = lastRoot.Skip;
                        r.Logical = lastRoot.Logical;
                        r.Status = lastRoot.Status;
                        r.Scanned = lastRoot.Scanned;
                        r.LinkCount = lastRoot.LinkCount;
                    }
                    if (v == null)
                    {
                        r.Status = "位置暂不可用";
                        r.Historical = true;
                    }
                    else if (!v.Supported)
                        r.Status = "仅核算 NTFS 卷";
                }
                if (old != null)
                {
                    foreach (var r in old.Roots.Where(x => !x.Manual && result.Drive(x.VolId)?.Online == false))
                    {
                        if (a.Roots.Any(t => t.VolId == r.VolId && Ntfs.Same(t.Path, r.Path)))
                            continue;
                        var history = r.Copy();
                        history.Historical = true;
                        a.Roots.Add(history);
                    }
                }
                if (a.Roots.Any(r => r.Role != "已知主程序"))
                    a.Note = "";
                if (a.OnlyManual && a.Roots.Count > 0 && a.Roots.All(r => r.Historical))
                    a.Offline = true;
            }
            foreach (var old in last.Apps.Where(a => !a.OnlyManual && !map.ContainsKey(a.Id)))
            {
                if (old.Roots.Count == 0 || old.Roots.Any(r => result.Drive(r.VolId)?.Online != false))
                    continue;
                var history = old.Copy();
                history.Offline = true;
                foreach (var r in history.Roots)
                    r.Historical = true;
                map[old.Id] = history;
            }
            result.Apps = map.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            result.Saved = last.Saved;
            return result;
        }
    }
}
