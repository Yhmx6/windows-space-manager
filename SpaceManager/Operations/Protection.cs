using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.ComponentModel;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    internal sealed partial class CacheBook
    {
        // 仅限官方 NuGet.org 公共源的 V3 HTTP 缓存。其他源、重定向、工具包及用户目录从不扩展。
        public const string Rule = "NuGet.HttpV3.1";
        public const string Leaf = "670c1461c29885f9aa22c281d8b7da90845b38e4$ps_api.nuget.org_v3_index.json";
        private static readonly Regex Package = new Regex(@"^(?:nupkg_[a-z0-9][a-z0-9_.-]{1,185}\.[0-9][a-z0-9_.+-]{0,56}|list_[a-z0-9][a-z0-9_.-]{0,185})\.dat$", RegexOptions.CultureInvariant);
        public string Root
        {
            get;
        }
        public CacheBook() : this(Path.Combine(Discovery.Local, "NuGet", "v3-cache"), true) { }
        internal CacheBook(string root, bool normal,Func<bool> isBuilding=null,Func<bool> redirected=null)
        {
            normalLocations=normal;
            Root=Path.Combine(Ntfs.Normalize(root),Leaf);
            busy=isBuilding??(normal?(Func<bool>)BuildActive:()=>false);
            overrideLocation=redirected??(()=>normal && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NUGET_HTTP_CACHE_PATH")));
        }
        public bool Candidate(string path, out string why, FeedReview review=null)
        {
            why = "";
            string normalized = Ntfs.Normalize(path);
            if (!ReadReady(review,out why)) return false;
            if (!Ntfs.Same(path, normalized) || !Ntfs.Same(Path.GetDirectoryName(path), Root) || !Package.IsMatch(Path.GetFileName(path)))
            {
                why = "不符合已验证的 NuGet HTTP 缓存规则";
                return false;
            }
            if (!Ntfs.SafeParents(path, out why))
                return false;
            try
            {
                if(Ntfs.TryFlags(path+"-new",out _) || Marshal.GetLastWin32Error() is not (2 or 3))
                {why="可能有新的缓存写入，暂时跳过";return false;}
                using var h = Ntfs.Open(path, Ntfs.ReadData, Ntfs.ShareRead);
                var f = Ntfs.Fact(h, path);
                if (f.Folder || f.Links != 1 || f.Size < 4 || !Ntfs.Same(Ntfs.FinalName(h), path))
                {
                    why = "缓存身份不匹配";
                    return false;
                }
                FilePolicy.Inspect(path,f,false);
                if (f.Modified<=0 || DateTime.FromFileTimeUtc(f.Modified) > DateTime.UtcNow.AddDays(-1))
                {
                    why = "保留最近 24 小时更新的缓存";
                    return false;
                }
                using var input = new FileStream(h, FileAccess.Read, 1);
                if (!HeaderValid(input,Path.GetFileName(path).StartsWith("nupkg_",StringComparison.Ordinal)))
                {
                    why = "实际格式和缓存记录不匹配";
                    return false;
                }
                return true;
            }
            catch (Exception e) when (Discovery.Recoverable(e)) { why = Info.ShortError(e); return false; }
        }
        public List<string> Find(CancellationToken token, out string info)
        {
            var list = new List<string>();
            if (!PublicFeedReady(out info)) return list;
            if (!Ntfs.SafeParents(Root, out _))
            {
                info = "当前未找到符合规则的官方源缓存目录";
                return list;
            }
            int skipped = 0;
            try
            {
                foreach (var f in Ntfs.Enumerate(Root))
                {
                    token.ThrowIfCancellationRequested();
                    if (f.Directory || f.Indirect || !Candidate(f.Path, out _))
                    {
                        skipped++;
                        continue;
                    }
                    list.Add(f.Path);
                }
                info = $"可预览 {list.Count:N0} 项，跳过 {skipped:N0} 项。保留近 24 小时更新的缓存。";
            }
            catch (Exception e) when (Discovery.Recoverable(e)) { info = Info.ShortError(e); }
            return list;
        }
    }

    internal sealed class FilePolicy
    {
        private readonly List<string> hard = new List<string>(), protectedRoots = new List<string>();
        private readonly HashSet<string> boundary = new HashSet<string>(Info.CI);
        internal CacheBook Cache
        {
            get;
        }
        private static readonly string[] ForbiddenNames = { "$recycle.bin", "system volume information", "$windows.~bt", "recovery", "boot", "efi", "$winreagent", "windows.old", "config.msi", "windowsapps", "program files", "program files (x86)", "appdata", "programdata", "msocache", "windows", "perflogs", "steamapps", "steamlibrary", "wpsystem", "xboxgames", "msixvc" };
        private static readonly HashSet<string> UnmanagedFiles = new HashSet<string>(new[] { ".exe", ".msi", ".dll", ".sys", ".ocx", ".msix", ".appx", ".lnk", ".url", ".com", ".scr", ".cpl", ".vhd", ".vhdx" }, Info.CI);
        internal readonly Snapshot Catalog;
        public FilePolicy(Snapshot snapshot, string dataDirectory, CacheBook rules = null)
        {
            Catalog=snapshot;
            Cache = rules ?? new CacheBook();
            foreach (var path in new[]{Discovery.Windows,Discovery.Common,Discovery.ProgramFiles,Discovery.ProgramFiles32,
                Path.GetDirectoryName(Discovery.Local),dataDirectory,AppDomain.CurrentDomain.BaseDirectory})
                if (!string.IsNullOrEmpty(path))
                    hard.Add(Ntfs.Normalize(path));
            foreach (var path in Discovery.General.Where(p => !string.IsNullOrEmpty(p)))
                boundary.Add(Ntfs.Normalize(path));
            boundary.Add(Path.Combine(Discovery.Profile, "Videos"));
            boundary.Add(Path.Combine(Discovery.Profile, "Music"));
            var system = new HashSet<string>(Info.CI);
            foreach (var a in snapshot.Apps)
            {
                foreach (var root in a.Roots)
                    if (!root.FromIndex && root.Role != "关联资料" && Ntfs.IsDrivePath(root.Path))
                        system.Add(root.Path);
                if (Ntfs.IsDrivePath(a.Exe))
                    system.Add(a.Exe);
            }
            foreach(var disk in snapshot.Volumes.Where(x=>x.Online))
                foreach(string path in disk.VerifiedProtected??new List<string>())
                    if(Ntfs.IsDrivePath(path) && Info.CI.Equals(Ntfs.Root(path),disk.Root))system.Add(path);
            protectedRoots.AddRange(system);
        }
        public static string CleanInput(string value)
        {
            var safe = Ntfs.Normalize(value);
            if (safe.Length < 3 || !Info.CI.Equals(value.TrimEnd('\\'), safe.TrimEnd('\\')) || value.Length > 32760)
                throw new IOException("路径不是规范的本机绝对路径");
            if (safe.Split('\\').Skip(1).Any(p => p.EndsWith(" ", StringComparison.Ordinal) || p.EndsWith(".", StringComparison.Ordinal)))
                throw new IOException("含不支持的路径名称");
            return safe;
        }
        private static readonly HashSet<string> ShaderFolders = new HashSet<string>(new[]
        {
            "shadercache","shader cache","shadercaches","shaderscache","dxcache","glcache","d3dscache",
            "computecache","optixcache","gpucache","vulkancache","dxcachestorage","dawnwebgpucache",
            "dawngraphitecache","shader-cache","shader_cache","grshadercache","d3dshadercache","nvidiaglcache"
        },Info.CI);
        internal static bool ShaderData(string path) => !string.IsNullOrEmpty(path) &&
            (path.Split('\\').Any(ShaderFolders.Contains) || path.EndsWith(".dxvk-cache",StringComparison.OrdinalIgnoreCase));
        private static bool Special(string path) => path.Split('\\').Skip(1).Any(s => ForbiddenNames.Contains(s, Info.CI) || s.StartsWith(".WSM-", StringComparison.OrdinalIgnoreCase));
        internal string ProtectedReason(string normalized, bool target = false)
        {
            if (!Ntfs.IsDrivePath(normalized) || (!target && normalized.Length <= 3))
                return "不能处理整个磁盘";
            if (ShaderData(normalized)) return "着色器或图形缓存只读，保留原件";
            if (Special(normalized))
                return "系统、应用或临时工作位置受保护";
            if (!target && boundary.Contains(normalized))
                return "不能处理用户库或公共根目录，请选择其中的资料";
            if (hard.Any(h => Ntfs.Inside(normalized, h) || (!target && Ntfs.Under(h, normalized))))
                return "系统、程序或数据库所在位置受保护";
            if (protectedRoots.Any(h => Ntfs.Inside(normalized, h) || (!target && Ntfs.Under(h, normalized))))
                return "含应用或游戏本体，请进入官方管理页";
            return "";
        }
        public void Guard(string path, bool target = false, bool cache = false, string rule = null,CancellationToken token=default,CacheBook.FeedReview review=null)
        {
            string normal = CleanInput(path);
            if (ShaderData(normal)) throw new IOException("着色器或图形缓存只读");
            if (!Ntfs.SafeParents(normal, out var reason))
                throw new IOException(reason);
            if (cache)
            {
                if (!Cache.Approved(normal, rule, out reason, token,review))
                    throw new IOException(reason == "" ? "没有适用的缓存规则" : reason);
            }
            else
            {
                string blocked = ProtectedReason(normal, target);
                if (blocked != "")
                    throw new IOException(blocked);
            }
            using var handle = Ntfs.Open(normal);
            if (!Ntfs.Same(Ntfs.FinalName(handle), normal))
                throw new IOException("实际路径不一致，可能是别名或重定向");
            var attrs = Ntfs.Fact(handle, normal);
            if (target && !attrs.Folder)
                throw new IOException("目标必须是现有文件夹");
            if ((attrs.Flags & (Ntfs.Reparse | Ntfs.Encrypted | Ntfs.Compressed | Ntfs.Offline)) != 0 && normal.Length > 3)
                throw new IOException("暂不支持链接、压缩、脱机或加密路径");
            if (!Ntfs.VolumeAt(normal).CanChange)
                throw new IOException("仅可处理本机 NTFS 固定卷，移动设备只读");
        }
        public static void Inspect(string path, FileFact fact, bool moving,bool portableCopy=false)
        {
            if (ShaderData(path)) throw new IOException("所选范围包含着色器或图形缓存，原件保留");
            if (path.Length > 248)
                throw new IOException("路径超过首版系统回收长度限制");
            if (!fact.Folder && fact.Links != 1)
                throw new IOException("硬链接或引用计数不明");
            if (!fact.Folder && UnmanagedFiles.Contains(Path.GetExtension(path)) &&
                !(portableCopy && Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".dll"))
                throw new IOException("跳过应用、快捷方式、系统组件及磁盘映像");
            const uint allowed = 0x10 | 0x20 | 0x80 | 0x2000;
            if ((fact.Flags & ~allowed) != 0)
                throw new IOException("只处理普通可读写资料，不处理隐藏、系统、只读、压缩或加密对象");
            if (Path.GetFileName(path).StartsWith(".WSM-", StringComparison.OrdinalIgnoreCase))
                throw new IOException("临时工作项目需要单独核对");
            if (Ntfs.OtherStreams(path))
                throw new IOException("文件含附加数据流，无法保证元数据一致");
            // 不放宽自定义访问控制。普通继承权限在目标目录按 Windows 规则重新继承。
            if (moving)
            {
                FileSystemSecurity acl = fact.Folder ? (FileSystemSecurity)Directory.GetAccessControl(path, AccessControlSections.Access) : File.GetAccessControl(path, AccessControlSections.Access);
                if (acl.AreAccessRulesProtected || acl.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count > 0)
                    throw new IOException("检测到自定义访问权限，首版保留原位置");
            }
        }
    }
}
