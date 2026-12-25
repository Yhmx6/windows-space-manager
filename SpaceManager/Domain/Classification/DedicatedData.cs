using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SpaceManager
{
    internal sealed partial class LocalClassifier
    {
        internal const string ManagerId="product:Windows空间管理器-本机数据";
        internal const string OpenAIFamily="OpenAI.Codex_2p2nqsd0c76g0";
        private Installed desktopOpenAI,standaloneCli;
        private static readonly HashSet<string> AddedSignals=new HashSet<string>(Info.CI){
            "portable.mode","SpaceManager.exe","index.db","space.db",
            "XXMI_Launcher.exe","XXMI Launcher Config.json","d3dx.ini","d3d11.dll"
        };
        private void IndexOpenAI()
        {
            // 兼容包族名保留 Codex、开始菜单已改为 ChatGPT 的桌面版本。
            // 按包身份而非名称相似度匹配，不改程序名，也不把 CLI 入口写进桌面使用记录。
            var entries=apps.Values.Where(a=>!a.Offline && !a.OnlyManual &&
                (Kind.Is(a.Publisher,"OpenAI") || Kind.Is(a.Publisher,"OpenAI, L.L.C.") ||
                 Kind.Is(a.Publisher,"OpenAI, LLC"))).ToList();
            Installed Unique(Func<Installed,bool> accepts)
            {
                var matches=entries.Where(accepts).Take(2).ToList();
                return matches.Count==1?matches[0]:null;
            }
            desktopOpenAI=Unique(a=>Kind.Is(a.PackageFamily,OpenAIFamily) && Kind.Is(a.Id,"msix:"+OpenAIFamily) &&
                (Kind.Is(a.Name,"ChatGPT") || Kind.Is(a.Name,"Codex") || Kind.Is(a.Name,"OpenAI Codex")));
            standaloneCli=Unique(a=>string.IsNullOrEmpty(a.PackageFamily) && Kind.Is(Path.GetFileName(a.Exe),"codex.exe") &&
                (Kind.Is(a.Name,"Codex CLI") || Kind.Is(a.Name,"OpenAI Codex CLI")));
        }

        // 这些是本应用的存储文件名，必须在已验证的专属目录中成组出现。
        internal static bool IsManagerFile(string name)=>Regex.IsMatch(name??"",
            @"^(?:(?:space|index(?:-[a-f0-9]{32})?)\.db(?:-(?:shm|wal|journal))?|before-v\d+-\d+-(?:[0-9a-f]{6}|[0-9a-f]{32})\.db)$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        private bool DedicatedData(FolderFacts f,FolderFacts parent,List<IndexedChild> children)
        {
            if(children.Count==0)return false;
            verifiedPaths.TryGetValue(f.Path,out string code);
            bool Has(string name,bool folder)=>children.Any(c=>c.Folder==folder && Kind.Is(c.Name,name));
            if(code=="manager-store" || Kind.Is(f.Name,"Data"))
            {
                if(!Has("space.db",false) || !Has("index.db",false))return false;
                if(code!="manager-store" && !(EvidenceBelow(parent.Id,"portable.mode") &&
                    EvidenceBelow(parent.Id,"SpaceManager.exe")))return false;
                f.ManagerStore=f.Protect=true;
                return true; // 不吞掉同一文件夹里的其他个人文件。
            }
            string role=code switch {
                "codex-host" when Has("bin",true)&&Has("runtimes",true)=>"开发运行环境",
                "codex-web" when Has("web",true)=>"本机工作数据",
                "codex-runtime" when Has("codex-primary-runtime",true)=>"开发运行环境",
                "codex-work" when Has("sessions",true)&&(Has("skills",true)||Has("plugins",true))=>"本机工作数据",
                _=>null
            };
            if(role==null)return false;
            f.Protect=true;
            if(code=="codex-work" && desktopOpenAI!=null && standaloneCli!=null)
            {
                f.Boundary=Ownership.Shared("桌面版与命令行的工作数据",
                    "同时登记了桌面应用和独立 Codex CLI，公共配置与会话仅计一次。",
                    Ownership.MergeLinks(desktopOpenAI.Id,standaloneCli.Id),f.Path);
                return true;
            }
            var app=desktopOpenAI??(code=="codex-work"?standaloneCli:null);
            string reason=app==null?"当前账户的 Codex 工作目录与专用组件。没有唯一的桌面应用登记。":
                app==desktopOpenAI?"已核实 OpenAI 桌面应用的包身份和当前显示名。沿用 Codex 目录的会话、配置和扩展可能也由命令行使用。":
                "已登记的 Codex CLI 与专用工作目录。";
            f.Boundary=Identify(f,Kind.App,app?.Name??"Codex 工作数据",app?.Id??"local-app:Codex",role,reason);
            return true;
        }
        private bool ExternalMod(FolderFacts f,List<IndexedChild> members)
        {
            if(members.Count<3)return false;
            bool Has(string name,bool folder)=>members.Any(x=>x.Folder==folder && Kind.Is(x.Name,name));
            bool launcher=Has("XXMI_Launcher.exe",false) && Has("XXMI Launcher Config.json",false) && Has("Resources",true);
            bool files=!launcher && members.Count>=4 && Has("d3dx.ini",false) && Has("d3d11.dll",false) &&
                Has("Mods",true) && Has("ShaderFixes",true);
            if(!launcher && !files || Has(".git",true) || Has(".svn",true) || ProjectType(f,members)!="")return false;
            bool endfield=launcher && Kind.Is(f.Name,"XXMI-Endfield");
            var label=endfield?"终末地 Mod 整合包":launcher?"XXMI · "+Info.Clean(f.Name):Info.Clean(f.Name)+" · 外置 Mod";
            f.Boundary=Identify(f,Kind.Game,label,"game-mod:"+f.Key,"外置 Mod",
                launcher?"XXMI 启动程序、配置清单与资源目录同时存在，单独计量外置内容。":
                "Mod、着色器目录与配套配置、运行组件同时存在，未指定游戏本体。");
            if(endfield)f.Boundary.Related=CanonicalOwner(ProductCatalog.Endfield);
            f.Protect=true;
            return true;
        }
    }
}
