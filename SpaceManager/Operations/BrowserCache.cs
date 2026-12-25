using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Threading;

namespace SpaceManager
{
    /// <summary>
    /// 仅适配验证过的 Chromium 159 Windows blockfile 后端。入口严格限定在本机默认安装路径下
    /// 每个真实用户配置的 Cache\Cache_Data。整个索引和块文件一起处理，不触及配置、Cookie 或历史。
    /// </summary>
    internal sealed class BrowserCache
    {
        public const string Chrome = "Chrome.Blockfile159.1";
        public const string Edge = "Edge.Blockfile159.1";
        public const int SupportedMajor = 159;
        public string Rule
        {
            get;
        }
        public string Name => Rule == Chrome ? "Google Chrome" : "Microsoft Edge";
        public string Location
        {
            get;
        }
        private readonly Func<bool> inUse;
        private readonly Func<int> major;
        private string versionIdentity = "";
        internal string VersionIdentity => versionIdentity;
        private static readonly Regex Numbered = new Regex(@"^Profile [1-9][0-9]{0,3}$", RegexOptions.CultureInvariant);
        private static readonly Regex Block = new Regex(@"^data_(?:0|[1-9][0-9]{0,2})$", RegexOptions.CultureInvariant);
        private static readonly Regex External = new Regex(@"^f_[0-9a-f]{6,7}$", RegexOptions.CultureInvariant);
        public BrowserCache(string type)
        {
            if (type != Chrome && type != Edge)
                throw new ArgumentException("未知缓存类型");
            Rule = type;
            string product = Rule == Chrome ? @"Google\Chrome" : @"Microsoft\Edge";
            string stem = Rule == Chrome ? "chrome" : "msedge";
            Location = Path.Combine(Discovery.Local, product, "User Data");
            inUse = () =>
            {
                var list = Process.GetProcessesByName(stem);
                try
                {
                    return list.Length != 0;
                }
                finally { foreach (var p in list) p.Dispose(); }
            };
            major = () =>
            {
                int current = 0;
                versionIdentity = "";
                foreach (string basePath in new[] { Discovery.ProgramFiles, Discovery.ProgramFiles32, Discovery.Local }.Distinct(Info.CI))
                {
                    string path = Path.Combine(basePath, product, "Application", stem + ".exe");
                    if (!Ntfs.SafeParents(path, out _) || !File.Exists(path))
                        continue;
                    using var file = Ntfs.Open(path,Ntfs.ReadAttributes,Ntfs.ShareRead|Ntfs.ShareWrite);
                    var meta=Ntfs.Fact(file,path);
                    if(meta.Folder || !Ntfs.Same(Ntfs.FinalName(file),path))return 0;
                    var v = FileVersionInfo.GetVersionInfo(path);
                    if(!Info.CI.Equals(v.ProductName,Name) || current!=0 && current!=v.FileMajorPart)return 0;
                    current=v.FileMajorPart;
                    versionIdentity+=meta.TagKey+"|"+meta.Changed+"|"+v.FileVersion+";";
                }
                return current;
            };
        }
        internal BrowserCache(string rule, string path, Func<int> version, Func<bool> running,Func<string> stamp=null)
        {
            Rule = rule;
            Location = path;
            major = () => { versionIdentity=stamp?.Invoke()??"isolated";return version(); };
            inUse = running;
        }
        public bool Matches(string path)
        {
            string safe = Ntfs.Normalize(path);
            if (!Ntfs.Same(safe, path) || !Ntfs.Under(safe, Location))
                return false;
            string rel = safe.Substring(Location.TrimEnd('\\').Length + 1);
            var parts = rel.Split('\\');
            return parts.Length == 3 && Profile(parts[0]) && parts[1] == "Cache" && parts[2] == "Cache_Data";
        }
        private static bool Profile(string name) => name == "Default" || Numbered.IsMatch(name);
        public bool Ready(out string why)
        {
            try
            {
                int version = major();
                if (version != SupportedMajor)
                {
                    why = version == 0 ? "未在标准位置发现 " + Name : "仅验证了 " + Name + " " + SupportedMajor + "，当前版本暂不处理";
                    return false;
                }
                if (inUse())
                {
                    why = Name + " 或其后台进程仍在运行。请自行完全退出后再检查。";
                    return false;
                }
                why = "";
                return true;
            }
            catch (Exception e) when (Discovery.Recoverable(e)) { why = "不能确认浏览器版本或运行状态"; return false; }
        }
        internal bool ProfileReady(string path,out string why)
        {
            why="浏览器用户配置的实际路径或结构未能核实";
            if(!Matches(path))return false;
            string profile=Path.GetDirectoryName(Path.GetDirectoryName(path));
            foreach(string p in new[]{Path.Combine(Location,"Local State"),Path.Combine(profile,"Preferences")})
            {
                if(!Ntfs.SafeParents(p,out _))return false;
                using var h=Ntfs.Open(p,Ntfs.ReadAttributes,Ntfs.ShareAll);
                var f=Ntfs.Fact(h,p);
                if(f.Folder || f.Links!=1 || !Ntfs.Same(Ntfs.FinalName(h),p))return false;
            }
            why="";return true;
        }
        public bool Inspect(string folder,out string why,out long bytes,out int count,CancellationToken token=default)
        {
            bytes=0;count=0;why="";
            try
            {
                token.ThrowIfCancellationRequested();
                if(!Matches(folder)){why="不在已验证的浏览器缓存范围";return false;}
                if(!Ready(out why) || !Ntfs.SafeParents(folder,out why) || !ProfileReady(folder,out why))return false;
                var version=versionIdentity;
                using var root=Ntfs.Open(folder,Ntfs.ReadAttributes,Ntfs.ShareRead|Ntfs.ShareWrite);
                var start=Ntfs.Fact(root,folder);
                if(!start.Folder || !Ntfs.Same(Ntfs.FinalName(root),folder)){why="网页缓存位置不一致";return false;}
                FilePolicy.Inspect(folder,start,false);
                using var format=new BlockCacheFormat(folder,token);
                format.LoadIndex();
                int found=0;
                foreach(var file in Ntfs.Enumerate(folder))
                {
                    token.ThrowIfCancellationRequested();
                    if(file.Directory || file.Indirect || (file.Flags & ~(0x20u|0x80u|0x2000u))!=0)
                    {why="存在子目录、链接或特殊文件，保留整个配置组";return false;}
                    var name=Path.GetFileName(file.Path);
                    using var h=Ntfs.Open(file.Path,Ntfs.ReadAttributes,Ntfs.ShareRead);
                    var fact=Ntfs.Fact(h,file.Path);
                    FilePolicy.Inspect(file.Path,fact,false);
                    if(fact.Folder || fact.Size!=file.Length || !Ntfs.Same(Ntfs.FinalName(h),file.Path))
                    {why="缓存成员在检查时发生变化";return false;}
                    if(name=="index")found++;
                    else if(Block.IsMatch(name))format.AddBlock(int.Parse(name.Substring(5),CultureInfo.InvariantCulture),file.Path);
                    else if(External.IsMatch(name))format.AddExternal(name,fact.Size);
                    else {why="存在未知文件，已保留整组";return false;}
                    bytes=checked(bytes+fact.Size);
                    if(++count>=100000){why="网页缓存超过逐项复核上限";return false;}
                }
                if(found!=1){why="没有唯一可信索引";return false;}
                format.Validate();
                var after=Ntfs.Fact(root,folder);
                if(after.TagKey!=start.TagKey || after.Changed!=start.Changed)
                {why="目录内容发生变化，请重新检查";return false;}
                if(!Ready(out why))return false;
                if(version!=versionIdentity){why="检查时浏览器版本发生变化";return false;}
                return true;
            }
            catch(Exception ex) when(Discovery.Recoverable(ex)){why=Info.ShortError(ex);return false;}
        }
        public List<(string Folder, string Profile, long Bytes, int Count)> Find(CancellationToken token, out string note)
        {
            var found = new List<(string, string, long, int)>();
            if (!Ready(out note))
                return found;
            if (!Ntfs.SafeParents(Location, out _))
            {
                note = "默认用户目录不存在或已重定向。";
                return found;
            }
            int missed = 0;
            string reason = "";
            foreach (var f in Ntfs.Enumerate(Location))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(f.Path);
                if (!f.Directory || f.Indirect || !Profile(name))
                    continue;
                var dir = Path.Combine(f.Path, "Cache", "Cache_Data");
                if (Inspect(dir, out string skipped, out var bytes, out int n, token))
                    found.Add((dir, name, bytes, n));
                else
                {
                    missed++;
                    if (reason == "")
                        reason = skipped;
                }
            }
            note = "可预览 " + found.Count + " 组网页缓存" + (missed > 0 ? "，跳过 " + missed + " 组。" + reason : "。");
            return found;
        }
    }

    internal sealed partial class CacheBook
    {
        private readonly Dictionary<string, BrowserCache> web = new Dictionary<string, BrowserCache>(StringComparer.Ordinal);
        public BrowserCache Browser(string id)
        {
            if (id == BrowserCache.Chrome || id == BrowserCache.Edge)
            {
                if (!web.TryGetValue(id, out var rule))
                {
                    if (!normalLocations) return null;
                    web[id] = rule = new BrowserCache(id);
                }
                return rule;
            }
            return null;
        }
        internal void AddFixture(BrowserCache rule) => web[rule.Rule] = rule;
        public string Identify(string path)
        {
            if (InScope(path, Rule))
                return Rule;
            foreach (var code in new[] { BrowserCache.Chrome, BrowserCache.Edge })
                if (Browser(code)?.Matches(path)==true)
                    return code;
            return "";
        }
        public bool Approved(string path, string id, out string reason, CancellationToken token=default,FeedReview review=null)
        {
            if (CleanupRule.Get(id)==null){reason="规则未获准或已失效";return false;}
            if (id == Rule)
                return Candidate(path, out reason,review);
            var b = Browser(id);
            if (b == null)
            {
                reason = "不在已验证缓存规则中";
                return false;
            }
            return b.Inspect(path, out reason, out _, out _,token);
        }
        public static string Label(string id) => CleanupRule.Get(id)?.Name??"未验证规则";
    }
}
