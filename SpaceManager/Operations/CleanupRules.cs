using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SpaceManager
{
    internal enum CleanupLevel { Verified, AppManaged, WindowsManaged, Keep }

    // 这是编译时准入表。产品归属、应用标签、模型输出和用户输入都不能追加匹配位置。
    internal sealed class CleanupRule
    {
        internal readonly string Id,Name,Version,Format,Scope,Verified,Kept,Effect,Reference,Cost,Invalid;
        internal readonly CleanupLevel Level;
        internal const string CheckedOn="2026-12-24";
        internal const string ReviewedBy="空间管理器 · 内置规则";
        private CleanupRule(string id,string name,string version,string format,string scope,string proof,
            string kept,string effect,string source,string cost,string invalid,CleanupLevel level=CleanupLevel.Verified)
        {
            Id=id;Name=name;Version=version;Format=format;Scope=scope;Verified=proof;Kept=kept;
            Effect=effect;Reference=source;Cost=cost;Invalid=invalid;Level=level;
        }
        private static CleanupRule Web(string id,string name,string source) =>
            new CleanupRule(id,name+" 网页缓存","2","Windows 159 · blockfile v3",
                @"标准安装的 Default 或编号配置下 Cache\Cache_Data，按配置整组核对",
                "已核对安装版本、后台进程、块链、索引与资源引用",
                "保留账户、密码、历史、书签、站点存储和下载",
                "下次访问时，部分网页资源需要重新下载。",source,"需要网络，可从系统回收站核实原件",
                "浏览器重新运行、安装或配置变化、未知成员、资源引用不完整、无法回收时停止");
        private static readonly CleanupRule[] rules={
            Web(BrowserCache.Chrome,"Chrome","https://support.google.com/chrome/answer/2392709"),
            Web(BrowserCache.Edge,"Edge","https://support.microsoft.com/en-us/edge/view-and-delete-browser-history-in-microsoft-edge"),
            new CleanupRule(CacheBook.Rule,"NuGet.org 下载缓存","2","公共源 HTTP v3 · 版本清单或包",
                "标准 v3-cache 的官方公共源直系文件，逐份确认",
                "已核对公共源、缓存标记、文件头、构建占用和 24 小时保留期",
                "保留全局包、配置、私有源、项目及最近更新的文件",
                "下次还原项目可能重新下载依赖，离线工作时建议保留。",
                "https://learn.microsoft.com/en-us/nuget/consume-packages/managing-the-nuget-cache",
                "需要原软件源可用，原件可在系统回收站核实",
                "自定义路径、构建进程、临时写入、格式不符、时间异常或空间不足时停止")
        };
        private static CleanupRule Managed(string id,string name,string scope,string effect,string kept,string reference,CleanupLevel level)
        {
            if(level==CleanupLevel.Verified)throw new ArgumentException("维护说明不能注册执行器。");
            return new CleanupRule(id,name,"1","只读说明",scope,"无程序回收权限",kept,effect,reference,
                "取决于原应用或系统的维护选项","禁止通过清理清单执行",level);
        }
        internal static readonly IReadOnlyList<CleanupRule> Guidance=Array.AsReadOnly(new[]
        {
            Managed("Windows.Storage","Windows 存储设置","临时文件、传递优化、缩略图和更新",
                "交给 Windows 维护，操作前逐项查看。请保留 DirectX 着色器缓存。","系统预留、驱动与回滚文件不作直接处理",
                "https://support.microsoft.com/en-us/windows/experience/storage-filemanagement/manage-drive-space-with-storage-sense",CleanupLevel.WindowsManaged),
            Managed("Apps.Browser","浏览器与离线网页","Cookie、站点存储、离线网页和 WebView2",
                "按站点在浏览器内部管理，清除站点数据可能需要重新登录。","账户、收藏、密码和下载文件保留",
                "https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder",CleanupLevel.AppManaged),
            Managed("Apps.Steam","Steam 下载缓存","仅供说明，需在 Steam 客户端中操作",
                "需要时在 Steam 的下载设置中管理，可能需要重新登录。","保留游戏、创意工坊、截图和存档",
                "https://help.steampowered.com/en/faqs/view/6AD7-820D-8BE5-E51F",CleanupLevel.AppManaged),
            Managed("Developer.Tools","开发工具与创作应用","SDK、依赖、容器和代理媒体",
                "由项目工具判断是否仍被引用。离线包、剪辑代理和本地历史可能无法重建。","保留全局包、虚拟磁盘、项目和工程备份",
                "https://learn.microsoft.com/en-us/nuget/consume-packages/managing-the-nuget-cache",CleanupLevel.AppManaged),
            Managed("Graphics.Keep","着色器与图形缓存","GPU、DirectX、NVIDIA 和游戏图形缓存",
                "只读计量。保留已编译的资源，避免重新编译影响加载和流畅度。","不提供自动清理和移动入口",
                "https://www.nvidia.com/content/Control-Panel-Help/vLatest/en-us/mergedProjects/nv3d/Manage_3D_Settings_%28reference%29.htm",CleanupLevel.Keep),
            Managed("Personal.Keep","个人与应用资料","消息、账户、存档、工程、模型、下载和普通临时目录",
                "即使占用很大或长时间未变更，也不进入可清理合计。","保留用户状态、唯一原件和无法证明可重建的资料",
                "https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-getfiletime",CleanupLevel.Keep)
        });
        internal static IEnumerable<CleanupRule> All => rules.Where(r=>r.Level==CleanupLevel.Verified);
        internal static CleanupRule Get(string id) => All.SingleOrDefault(r=>r.Id==id);
    }

    internal sealed partial class CacheBook
    {
        private readonly bool normalLocations;
        private readonly Func<bool> busy;
        private readonly Func<bool> overrideLocation;

        private static readonly HashSet<string> BuildProcesses=new HashSet<string>(
            new[]{"nuget","dotnet","MSBuild","devenv"},StringComparer.OrdinalIgnoreCase);

        internal static bool BuildActive()
        {
            // 一次快照比对四个进程名，不查命令行或应用窗口。不能确认状态时由 PublicFeedReady 拒绝。
            var list=Process.GetProcesses();
            try
            {
                if(list.Length==0)throw new IOException("未取得运行状态");
                foreach(var proc in list)
                    if(BuildProcesses.Contains(proc.ProcessName))return true;
                return false;
            }
            finally {foreach(var proc in list)proc.Dispose();}
        }

        // 只在一次只读预检或确认前的复核中显式传递。此对象不存入清单，不跨线程或操作保留。
        // 每 64 次询问或 100 ms 取最早者再查，发布给用户前强制读一次。一次失败使本批失效。
        internal sealed class FeedReview
        {
            private readonly CacheBook owner;
            private readonly Stopwatch watch=new Stopwatch();
            private string blocked="";
            private int left;
            internal FeedReview(CacheBook book){owner=book;}
            internal bool Ready(CacheBook current,out string why,bool final=false)
            {
                if(!ReferenceEquals(current,owner))throw new InvalidOperationException("预检来源已变化。");
                if(blocked=="" && (final || left==0 || watch.ElapsedMilliseconds>=100))
                {
                    if(!owner.PublicFeedReady(out string error))
                        blocked=string.IsNullOrWhiteSpace(error)?"当前无法确认构建状态":error;
                    left=64;
                    watch.Restart();
                }
                if(left>0)left--;
                why=blocked;
                return why=="";
            }
        }
        internal bool ReadReady(FeedReview review,out string why) =>
            review==null?PublicFeedReady(out why):review.Ready(this,out why);

        internal bool PublicFeedReady(out string why)
        {
            why="";
            try
            {
                if(overrideLocation()){why="检测到自定义 HTTP 缓存路径，保留原件";return false;}
                if(busy()){why="可能有构建或包还原进程正在运行";return false;}
            }
            catch(Exception ex) when(Discovery.Recoverable(ex))
            {why="无法确认 NuGet 的构建状态";return false;}
            return true;
        }

        internal string VersionStamp(string id,FeedReview review=null)
        {
            var rule=CleanupRule.Get(id)??throw new IOException("规则未获准或已失效");
            if(id==Rule)
            {
                if(!ReadReady(review,out var error))throw new IOException(error);
                return rule.Id+"|"+rule.Version+"|"+Leaf;
            }
            var browser=Browser(id)??throw new IOException("缺少可用的浏览器规则");
            if(!browser.Ready(out var why))throw new IOException(why);
            return rule.Id+"|"+rule.Version+"|"+browser.VersionIdentity;
        }

        internal bool InScope(string path,string id)
        {
            if(id==Rule)return Ntfs.Same(Ntfs.Normalize(path),path) && Ntfs.Same(Path.GetDirectoryName(path),Root) &&
                Package.IsMatch(Path.GetFileName(path));
            return Browser(id)?.Matches(path)==true;
        }

        private static bool HeaderValid(FileStream input,bool archive)
        {
            int length=(int)Math.Min(archive?41:192,input.Length);
            var b=new byte[length];
            for(int offset=0;offset<length;)
            {
                int read=input.Read(b,offset,length-offset);
                if(read==0)return false;
                offset+=read;
            }
            if(archive)
            {
                // 仅接收经验证的 NuGet Office Open Packaging 关系头。普通 ZIP 魔数不足以证明来源。
                if(length!=41 || BitConverter.ToUInt32(b,0)!=0x04034b50u ||
                    (BitConverter.ToUInt16(b,6)&1)!=0 || BitConverter.ToUInt16(b,26)!=11 ||
                    Encoding.ASCII.GetString(b,30,11)!="_rels/.rels")return false;
                int method=BitConverter.ToUInt16(b,8);
                long stored=BitConverter.ToUInt32(b,18);
                return (method==0 || method==8) && stored>0 && 41L+BitConverter.ToUInt16(b,28)+stored<input.Length;
            }
            string prefix=new UTF8Encoding(false,true).GetString(b).TrimStart('\uFEFF');
            return Regex.IsMatch(prefix,@"\A\s*\{\s*""versions""\s*:\s*\[\s*(?:""[0-9][0-9A-Za-z.+-]{0,120}""|\])",
                RegexOptions.CultureInvariant);
        }
    }
}
