using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SpaceManager
{
    // 使用已知文件夹而非任意路径片段。离线样本可显式提供同一测试根内的目录结构。
    internal sealed class ClassificationAreas
    {
        internal readonly string Profile, Local, Roaming, LocalLow, Common, Programs, AppData, Account;
        internal ClassificationAreas(string profile=null, string common=null, string programs=null)
        {
            Profile=profile??Discovery.Profile;
            Account=Path.GetFileName(Profile);
            AppData=profile==null?Path.GetDirectoryName(Discovery.Local):Path.Combine(profile,"AppData");
            Local=profile==null?Discovery.Local:Path.Combine(AppData,"Local");
            Roaming=profile==null?Discovery.Roaming:Path.Combine(AppData,"Roaming");
            LocalLow=Path.Combine(Profile,@"AppData\LocalLow");
            Common=common??Discovery.Common;
            Programs=programs??Discovery.ProgramFiles;
        }
    }

    internal sealed partial class LocalClassifier
    {
        private readonly Dictionary<string,string> verifiedPaths=new Dictionary<string,string>(Info.CI);
        private readonly HashSet<string> verifiedGames=new HashSet<string>(Info.CI);
        private IndexSql evidenceDb;
        private long evidenceGeneration;
        internal void UseEvidence(IndexSql db,long generation)
        {
            evidenceDb=db;
            evidenceGeneration=generation;
        }
        private void RegisterCompanions(Snapshot data, ClassificationAreas areas)
        {
            void Anchor(string dir,string relative,string code) =>
                verifiedPaths[Path.Combine(dir,relative)] = code;

            Anchor(areas.Roaming,@"Tencent\xwechat","wechat");
            Anchor(areas.Roaming,@"QQEX","qqex");
            Anchor(areas.Roaming,@"QQ","qq");
            Anchor(areas.AppData,@"ACLOS\aclos-highlight","highlight");
            Anchor(areas.Common,Path.Combine(areas.Account,"Figma"),"figma");
            Anchor(areas.Common,@"Microsoft\Windows Defender","defender");
            Anchor(areas.Local,"antigravity-updater","antigravity");
            Anchor(areas.Local,@"Programs\CumoraLocal","cumora");
            Anchor(areas.Local,"Programs","programs");
            Anchor(areas.Programs,@"NVIDIA Corporation\Installer2","nvidia");
            Anchor(areas.Profile,@".cache\puppeteer","puppeteer");
            Anchor(areas.Local,@"Microsoft\Windows\Explorer","explorer");
            Anchor(areas.Common,@"Blackmagic Design\DaVinci Resolve","resolve");
            Anchor(areas.LocalLow,@"Hypergryph\Endfield","endfield");
            Anchor(areas.Local,"JetBrains","jetbrains");
            Anchor(areas.Common,@"Tencent\WeType","wetype-maintenance");
            Anchor(areas.LocalLow,@"Tencent\WeType","wetype");
            Anchor(areas.Local,@"NVIDIA\GLCache","opengl");
            Anchor(areas.Local,"D3DSCache","direct3d");
            Anchor(areas.Local,@"Programs\Python","python");
            Anchor(areas.Local,@"YHMX\SpaceManager","manager-store");
            Anchor(areas.Profile,@".codex","codex-work");
            Anchor(areas.Profile,@".cache\codex-runtimes","codex-runtime");
            Anchor(areas.Roaming,"Codex","codex-web");
            Anchor(areas.Local,@"OpenAI\Codex","codex-host");
            IndexOpenAI();

            foreach(var p in data.Volumes.Where(v=>v.Online && v.IndexError==null).SelectMany(v=>v.Breakdown)
                .Where(p=>p.Kind==Kind.Game && p.Role=="游戏本体" && p.Owner=="product:"+p.Title))
                verifiedGames.Add(p.Title);

            void Exact(string label,Func<Installed,bool> accepts)
            {
                var matches=apps.Values.Where(a=>!a.Offline && !a.OnlyManual && accepts(a)).Take(2).ToArray();
                if(matches.Length==1)companionApps[label]=matches[0];
                else companionApps.Remove(label);
            }
            Exact("Filee",a=>Kind.Is(a.Name,"Filee") && Kind.Is(Path.GetFileName(a.Exe),"Filee.exe"));
            Exact("微信输入法",a=>Kind.Is(a.Name,"微信输入法") && Kind.Is(Path.GetFileName(a.Exe),"wetype_server.exe"));
            Exact("Antigravity",a=>
                Regex.IsMatch(a.Name??"", @"^(?:Google )?Antigravity(?: \d+(?:\.\d+){1,3})?$",RegexOptions.IgnoreCase) &&
                Kind.Is(Path.GetFileName(a.Exe),"Antigravity.exe") &&
                ((a.Publisher??"").IndexOf("Google",StringComparison.OrdinalIgnoreCase)>=0));
        }

        // 只在具有产品线索的少量目录上查其子项，沿用父目录复合索引。重新分类不读取本机文件正文。
        private bool EvidenceBelow(long folder, params string[] members)
        {
            if (evidenceDb==null) return false;
            long parent=folder;
            for (int i=0;i<members.Length;i++)
            {
                parent=evidenceDb.Long(@"SELECT n FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1
AND name=$2 COLLATE NOCASE AND folder=$3 AND skip IS NULL AND k<>'' LIMIT 1",
                    evidenceGeneration,parent,members[i],i==members.Length-1?0:1);
                if(parent==0)return false;
            }
            return true;
        }

        private static readonly HashSet<string> EvidenceNames = Set("javac.exe java.exe release .rels UnityPlayer.dll boot.config globalgamemanagers Figma.exe Update.exe Filee.exe Filee.Core.dll Filee.runtimeconfig.json installer.exe chrome-headless-shell.exe chrome.exe electron_wer.dll pyvenv.cfg python.exe pythonw.exe jetbrainsd.exe");
        internal static bool TouchEvidence(string name) => EvidenceNames.Contains(name) || AddedSignals.Contains(name) ||
            name.EndsWith(".idx",StringComparison.OrdinalIgnoreCase) || name.EndsWith(".val",StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("iconcache_",StringComparison.OrdinalIgnoreCase) || name.StartsWith("thumbcache_",StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Cumora ",StringComparison.OrdinalIgnoreCase) || Kind.Is(name,"icudtl.dat") ||
            Kind.Is(name,"system_core_deploy.log") || Kind.Is(name,"server_config.ini") || Kind.Is(name,"update-info.json") ||
            Kind.Is(name,"Antigravity-x64.exe") || Kind.Is(name,"Antigravity-arm64.exe");

        private bool VerifiedCompanion(FolderFacts f,FolderFacts parent,List<IndexedChild> children,Ownership known)
        {
            if(known!=null || parent==null || parent.Boundary!=null || children.Count==0 || f.Name==".git")return false;
            string name=f.Name;
            verifiedPaths.TryGetValue(f.Path,out var code);
            verifiedPaths.TryGetValue(parent.Path,out var parentCode);
            bool Folder(string child)=>children.Any(x=>x.Folder && Kind.Is(x.Name,child));
            bool File(string child)=>children.Any(x=>!x.Folder && Kind.Is(x.Name,child));
            bool App(string name,string role,string why,bool installed=true)
            {
                companionApps.TryGetValue(name,out var app);
                if (installed && (app==null || app.OnlyManual || app.Offline))return false;
                f.Boundary=Identify(f,Kind.App,app?.Name??name,app?.Id??"local-app:"+name,role,"核实依据 · "+why);
                f.Protect=true;
                return true;
            }
            bool SystemData(string title,string id,string role,string why)
            {
                f.Boundary=Identify(f,Kind.System,title,"system:"+id,role,"核实依据 · "+why);
                f.Protect=true;
                return true;
            }
            switch(code)
            {
                case "wechat" when Folder("XPlugin") && Folder("xplayer") && Folder("ilink") && (Folder("config") || Folder("All Users")):
                    return App("微信","微信组件与账户资料","微信登记、腾讯漫游位置、XPlugin 与播放器。登录和消息资料保留");
                case "qqex" when Folder("users") && Folder("Features") && Folder("Network") && (Folder("IndexedDB") || Folder("Session Storage")):
                    return App("QQ","QQEX 账户组件","QQ 登记与专用用户、功能和站点存储结构。会话只读");
                case "qq" when Folder("qqex") && Folder("auth") && Folder("Partitions") && (Folder("dynamic_module") || Folder("security")):
                    return App("QQ","QQ 配置与会话","QQ 登记、登录模块、数据分区和 QQEX 配套目录");
                case "figma" when File("Figma.exe") && File("Update.exe") && Folder("packages") &&
                    children.Any(x=>x.Folder && x.Name.StartsWith("app-",StringComparison.OrdinalIgnoreCase) && Version.TryParse(x.Name.Substring(4),out _)):
                    return App("Figma","版本与安装组件","Figma 登记、账户安装位置、主程序及版本化安装包");
                case "defender" when Folder("Definition Updates") && Folder("Platform") && (Folder("Quarantine") || Folder("Scans") || Folder("Payloads") && Folder("Snapshots")):
                    return SystemData("Microsoft Defender","defender","系统安全组件","系统安全位置、定义更新、平台和配套维护目录。由 Windows 维护");
                case "antigravity" when File("installer.exe") && Folder("pending") &&
                    EvidenceBelow(f.Id,"pending","update-info.json") &&
                    (EvidenceBelow(f.Id,"pending","Antigravity-x64.exe")||EvidenceBelow(f.Id,"pending","Antigravity-arm64.exe")):
                    return App("Antigravity","更新与回滚组件","产品登记、安装器和专用更新包并存，未判断更新任务结束");
                case "nvidia" when Folder("InstallerCore") && children.Any(x=>x.Folder &&
                    Regex.IsMatch(x.Name,@"^(?:Display\.Driver|HDAudio\.Driver)\.\{[0-9a-fA-F-]{36}\}$")):
                    return App("NVIDIA 图形驱动程序","驱动安装维护","已登记显卡驱动、安装核心及设备安装组件。仅计量");
                case "explorer" when children.Any(x=>!x.Folder && Regex.IsMatch(x.Name,@"^iconcache_[\w-]+\.db$",RegexOptions.IgnoreCase)) &&
                    children.Any(x=>!x.Folder && Regex.IsMatch(x.Name,@"^thumbcache_[\w-]+\.db$",RegexOptions.IgnoreCase)):
                    return SystemData("文件资源管理器","explorer","图标与缩略图索引","当前用户 Windows 目录下的两组资源管理器数据库");
                case "resolve" when Folder("Support") && Folder("Fusion") && Folder("Preferences"):
                    return App("DaVinci Resolve","剪辑软件支持组件","对应产品登记、Fusion、偏好与支持目录。保留剪辑工程与素材");
                case "endfield" when Folder("ClientData") && Folder("sdkdata") && Folder("sdklogs") &&
                    !ambiguous.Contains(ProductCatalog.Endfield) && (products.ContainsKey(ProductCatalog.Endfield) ||
                    products.ContainsKey(ProductCatalog.Hyper) || verifiedGames.Contains(ProductCatalog.Endfield)):
                    f.Boundary=Identify(f,Kind.Game,ProductCatalog.Endfield,CanonicalOwner(ProductCatalog.Endfield),
                        "客户端与账户资料","核实依据 · 对应平台或客户端、LocalLow 的专用产品位置和三组客户端数据。保留存档");
                    f.Boundary.Related=CanonicalOwner(ProductCatalog.Hyper);
                    f.Protect=true;
                    return true;
                case "wetype" when Folder("Dict") && Folder("ImeDir") && Folder("MMKV") && Folder("Business_Server"):
                    return App("微信输入法","输入法词典与本机资料","独立输入法登记、词典、输入法模块和本地存储");
                case "wetype-maintenance" when Folder("patch") && Folder("patch_reports") && (Folder("patch_exec") || File("server_config.ini") && File("system_core_deploy.log")):
                    return App("微信输入法","输入法维护组件","输入法服务登记和专用补丁、执行与报告目录");
            }
            if(parentCode=="highlight" && name.Length>=5 && Folder("cover") && Folder("record") && Folder("edit") &&
                (Folder("snapshot")||Folder("videoExportTmp")))
                return App("ACLOS","高光编辑资料","录制工具专用位置、录像、封面、快照与剪辑记录",false);
            if(parentCode=="cumora" && Version.TryParse(name,out _) && File("Cumora AI聊天群.exe") &&
                File("electron_wer.dll") && Folder("resources") && Folder("locales"))
                return App("Cumora","本地应用组件","独立版本目录、Cumora 主程序和配套语言与运行库。未据此推定卸载状态",false);
            if(parentCode=="programs" && name.StartsWith("Filee.old-",StringComparison.OrdinalIgnoreCase) &&
                Version.TryParse(name.Substring("Filee.old-".Length),out _) && File("Filee.exe") && File("Filee.Core.dll") &&
                File("Filee.runtimeconfig.json") && Folder("engines"))
                return App("Filee","旧版程序线索","Filee 登记和旧版主程序、版本、核心库及引擎。未判断能否清理");
            if(parentCode=="jetbrains")
            {
                if(Regex.IsMatch(name,@"^PyCharm\d{4}\.\d+(?:\.\d+)?(?:_old_caches_[\w-]+)?$",RegexOptions.IgnoreCase) &&
                    Folder("LocalHistory") && Folder("index") && (Folder("python_stubs") || Folder("caches")))
                    return App("PyCharm","开发工具索引与本地历史","PyCharm 登记、版本化位置、历史与 Python 索引。保留恢复资料");
                if(Kind.Is(name,"Daemon") && Folder("bundles") && Folder("data") && Folder("logs") && Folder("cache") &&
                    apps.Values.Any(x=>!x.Offline && (x.Publisher??"").IndexOf("JetBrains",StringComparison.OrdinalIgnoreCase)>=0))
                    return App("JetBrains","共享开发工具服务","JetBrains 登记与独立后台组件结构，不分摊给单一 IDE",false);
            }
            if(parentCode=="direct3d" && name.Length>=8 &&
                children.Any(x=>!x.Folder && x.Name.EndsWith(".idx",StringComparison.OrdinalIgnoreCase) &&
                    File(Path.ChangeExtension(x.Name,".val"))))
                return SystemData("Direct3D","d3d-shaders","着色器缓存（只读）","本机 D3DSCache 专用位置和配对索引。保留");
            if(parentCode=="python" && name.StartsWith("Python",StringComparison.OrdinalIgnoreCase) &&
                File("python.exe") && File("pythonw.exe") && Folder("Lib") && Folder("DLLs"))
                return App("Python","开发运行环境","标准版本化安装位置、解释器和模块树",false);
            if(name.StartsWith("jdk-",StringComparison.OrdinalIgnoreCase) && File("release") &&
                Folder("jmods") && Folder("bin") && Folder("lib") && Folder("include") &&
                EvidenceBelow(f.Id,"bin","java.exe") && EvidenceBelow(f.Id,"bin","javac.exe"))
                return App("Java 开发工具包","JDK 运行与编译环境","版本目录、模块库、发布标记、Java 启动器和编译器",false);

            if (name.Length==16 && parent.Name.Length==32 && name.All(Uri.IsHexDigit) && parent.Name.All(Uri.IsHexDigit) &&
                verifiedPaths.TryGetValue(Path.GetDirectoryName(parent.Path)??"", out var graphics) && graphics=="opengl" &&
                children.Any(x=>!x.Folder && Kind.Is(Path.GetExtension(x.Name),".toc") && File(Path.ChangeExtension(x.Name,".bin"))))
                return App("NVIDIA 图形驱动程序","着色器缓存（只读）","显卡驱动登记与已知 OpenGL 缓存的索引和数据配对");
            if (File("chrome-headless-shell.exe") || File("chrome.exe"))
            {
                string product=Path.GetDirectoryName(parent.Path);
                string home=product==null?null:Path.GetDirectoryName(product);
                if(home!=null && verifiedPaths.TryGetValue(home,out var anchor) && anchor=="puppeteer" &&
                    (Regex.IsMatch(parent.Name,@"^win(?:32|64)-\d+\.\d+\.\d+\.\d+$",RegexOptions.IgnoreCase) ||
                    Version.TryParse(parent.Name,out var ver) && ver.Revision>=0 && Regex.IsMatch(name,@"^chrome(?:-headless-shell)?-win(?:32|64)$",RegexOptions.IgnoreCase)) &&
                    ((Kind.Is(Path.GetFileName(product),"chrome-headless-shell") && File("chrome-headless-shell.exe")) ||
                     (Kind.Is(Path.GetFileName(product),"chrome") && File("chrome.exe"))) && File("icudtl.dat") && Folder("locales"))
                    return App("Puppeteer","自动化浏览器运行环境","Puppeteer 专用位置、平台版本、浏览器程序和语言资源",false);
            }
            if (ProductCatalog.Hint(f.Name)==null && File("UnityPlayer.dll") && (Folder("MonoBleedingEdge") || File("GameAssembly.dll")) &&
                !Folder(".git") && !Folder("ProjectSettings") && !Folder("Assets") && !children.Any(x=>!x.Folder && Solutions.Contains(Path.GetExtension(x.Name))))
            {
                var executables=children.Where(x=>!x.Folder && x.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                    !ProductArtwork.Ignore(x.Name) && Folder(Path.GetFileNameWithoutExtension(x.Name)+"_Data")).Take(2).ToArray();
                if(executables.Length==1)
                {
                    var product=Path.GetFileNameWithoutExtension(executables[0].Name);
                    var assets=product+"_Data";
                    if(!EvidenceBelow(f.Id,assets,"boot.config") || !EvidenceBelow(f.Id,assets,"globalgamemanagers"))return false;
                    f.Boundary=Identify(f,Kind.App,Info.Clean(product,90),"unity:"+f.Key,"独立 Unity 应用",
                        "核实依据 · 独立主程序、同名资源树、运行库、引擎配置与发布结构。未推断作品类型");
                    f.Protect=true;return true;
                }
            }
            return false;
        }
    }
}
