using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceManager
{
    internal sealed partial class LocalClassifier
    {
        private readonly Dictionary<string,Installed> splitLaunchers=new Dictionary<string,Installed>(Info.CI);
        private readonly Dictionary<long,string> libraryGroups=new Dictionary<long,string>();
        private readonly Dictionary<long,string> launcherRoots=new Dictionary<long,string>();
        private readonly Dictionary<long,(string Title,string Platform,string Reason)> clients=new Dictionary<long,(string,string,string)>();
        private readonly HashSet<long> verifiedWebGames=new HashSet<long>();
        private string CanonicalOwner(string title)=>products.TryGetValue(title,out var app)?app.Id:"product:"+title;

        internal static bool GameLibraryName(string name)=>Kind.Is(name,"games")||Kind.Is(name,"game library");
        private static string VerifiedClient(IEnumerable<string> files,IEnumerable<string> dirs,string folder,string platform)
        {
            var names=new HashSet<string>(files,Info.CI);
            var tree=new HashSet<string>(dirs,Info.CI);
            foreach(var exe in names.Where(n=>n.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)))
            {
                string title=ProductCatalog.ClientCode(exe);
                if(title==null || platform!=null && ProductCatalog.Platform(title)!=platform)continue;
                bool unity=tree.Contains(Path.GetFileNameWithoutExtension(exe)+"_Data") && names.Contains("UnityPlayer.dll");
                if(unity || (ProductCatalog.Hint(folder)==title && names.Contains("verify_files.json") && names.Contains("UnityPlayer.dll")))return title;
            }
            return null;
        }
        // 在归属决策前检查安装记录共同指向的根以及每个子游戏，不能只凭发行商或同一父目录合并。
        private const string PlatformFilter = @"folder=1 AND skip IS NULL AND
(lower(name) IN ('games','game library','www','hypergryph launcher','hypergryphlauncher','mihoyo launcher','hoyoplay','鹰角启动器','米哈游启动器'))";
        internal const string CreatePlatformIndex = "CREATE INDEX IF NOT EXISTS by_platform ON entry(g,n) WHERE " + PlatformFilter;
        internal const string PlatformQuery = "SELECT n,p,name,dir FROM entry INDEXED BY by_platform WHERE g=$0 AND " + PlatformFilter;
        internal void LoadPlatforms(IndexSql db,long g)
        {
            var locations=new List<(long Id,long Parent,string Name,string Path)>();
            db.Read(PlatformQuery,
                r=>locations.Add((r.GetInt64(0),r.GetInt64(1),r.GetString(2),r.GetString(3))),g);
            List<(long Id,string Name,bool Dir)> Members(long id)
            {
                var list=new List<(long,string,bool)>();
                db.Read(@"SELECT n,name,folder FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1 AND skip IS NULL",
                    r=>list.Add((r.GetInt64(0),r.GetString(1),r.GetInt32(2)==1)),g,id);
                return list;
            }
            foreach(var lib in locations.Where(item=>GameLibraryName(item.Name)))
            {
                var parent=Path.GetDirectoryName(lib.Path);
                if(string.IsNullOrEmpty(parent))continue;
                string platform=ProductCatalog.Hint(Path.GetFileName(parent));
                roots.TryGetValue(parent,out var claims);
                var registered=claims?.Where(x=>!x.Root.Manual && ProductCatalog.Registered(x.App) is ProductCatalog.Hyper or ProductCatalog.MiHoYo)
                    .Select(x=>x.App).Distinct().ToList();
                if(registered?.Count==1)platform=ProductCatalog.Registered(registered[0]);
                if(platform is not (ProductCatalog.Hyper or ProductCatalog.MiHoYo))continue;
                if(!Members(lib.Parent).Any(a=>!a.Dir && Kind.Is(a.Name,"launcher.exe")))continue;
                libraryGroups[lib.Id]=platform;
                launcherRoots[lib.Parent]=platform;
                var identified=new HashSet<string>(Info.CI);
                foreach(var child in Members(lib.Id).Where(x=>x.Dir))
                {
                    var members=Members(child.Id);
                    string title=VerifiedClient(members.Where(m=>!m.Dir).Select(m=>m.Name),members.Where(m=>m.Dir).Select(m=>m.Name),child.Name,platform);
                    if(title!=null)
                    {
                        clients[child.Id]=(title,platform,"游戏主程序、引擎与专用数据目录匹配");
                        identified.Add(title);continue;
                    }
                    // 未建词条的游戏也可根据独立客户端与配套数据识别，身份按实体保存，不按公司名称聚合。
                    var unity=members.Where(m=>!m.Dir && m.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                        !ProductArtwork.Ignore(m.Name) && members.Any(d=>d.Dir && Kind.Is(d.Name,Path.GetFileNameWithoutExtension(m.Name)+"_Data"))).ToArray();
                    if(unity.Length==1 && members.Any(m=>!m.Dir && Kind.Is(m.Name,"UnityPlayer.dll")) &&
                        !members.Any(m=>m.Dir && Kind.Is(m.Name,".git")) && ProductCatalog.Hint(child.Name)==null)
                        clients[child.Id]=(null,platform,"已核验游戏平台内的独立程序与 Unity 数据目录，名称来自安装文件夹");
                }
                if(registered?.Count!=1 || claims.Any(x=>x.Root.Manual))continue;
                var platformApp=registered[0];
                if(claims.Where(x=>x.App.Id!=platformApp.Id).All(x=>identified.Contains(ProductCatalog.Registered(x.App))))
                    splitLaunchers[parent]=platformApp;
            }
            // 已打包的 NW.js 游戏含 index.html 和 js，须优先于普通网页工程识别。
            foreach(var www in locations.Where(x=>Kind.Is(x.Name,"www")))
            {
                var baseFiles=Members(www.Parent);
                if(!baseFiles.Any(x=>Kind.Is(x.Name,"Game.exe")) || !baseFiles.Any(x=>Kind.Is(x.Name,"nw.dll")) ||
                    baseFiles.Any(x=>Kind.Is(x.Name,".git")))continue;
                var content=new HashSet<string>(Members(www.Id).Select(x=>x.Name),Info.CI);
                if(IsGameWebTree(content))verifiedWebGames.Add(www.Parent);
            }
        }
        private static bool IsGameWebTree(HashSet<string> all)=>all.Contains("index.html") && all.Contains("js") &&
            all.Contains("data") && all.Contains("img") && all.Contains("audio") && all.Contains("package.json") &&
            !all.Contains(".git") && !all.Contains("Game.rpgproject") && !all.Contains("game.rmmzproject");

        private bool DetectPlatform(FolderFacts f,FolderFacts parent,List<IndexedChild> members,Ownership known)
        {
            if(known?.Category==Kind.Shared || known?.Reason.StartsWith("人工",StringComparison.Ordinal)==true ||
                parent.Boundary?.Category is Kind.Project or Kind.System or Kind.Shared || parent.Boundary?.Reason.StartsWith("人工",StringComparison.Ordinal)==true)return false;
            if(launcherRoots.TryGetValue(f.Id,out var platform))
            {
                if(known==null)
                    f.Boundary=Identify(f,Kind.Game,platform,CanonicalOwner(platform),"游戏启动器","平台程序与 games 游戏库边界");
                f.Protect=true;return true;
            }
            if(libraryGroups.TryGetValue(f.Id,out platform))
            {
                f.Boundary=parent.Boundary?.AsRole("平台公共组件",platform+" · 游戏库中的独立作品分别计量");
                return true;
            }
            bool matched=clients.TryGetValue(f.Id,out var game);
            if(!matched && ProductCatalog.Platform(ProductCatalog.Hint(f.Name))!=null)
            {
                var title=VerifiedClient(members.Where(c=>!c.Folder).Select(c=>c.Name),members.Where(c=>c.Folder).Select(c=>c.Name),f.Name,null);
                if(title!=null){matched=true;game=(title,ProductCatalog.Platform(title),"独立游戏程序和专用数据结构");}
            }
            if(matched)
            {
                var name=game.Title??Info.Clean(f.Name);
                var owner=game.Title==null?"local-game:"+f.Key:CanonicalOwner(name);
                if(known!=null && known.Owner!=owner)return false;
                string category=known?.Category??Kind.Game;
                if(game.Title!=null && products.TryGetValue(name,out var registered))
                    category=AppPurpose.Resolve(registered,preferences.TryGetValue(registered.Id,out var pref)?pref:null).Name;
                var o=Identify(f,category,name,owner,"游戏本体",game.Platform+" · "+game.Reason);
                o.Related=CanonicalOwner(game.Platform);
                f.Boundary=o;f.Protect=true;return true;
            }
            if(known!=null)return false;
            if(libraryGroups.TryGetValue(parent.Id,out platform))
            {
                bool publicData=PublicLib.Contains(f.Name)||Patches.Contains(f.Name);
                if(publicData)f.Boundary=parent.Boundary?.AsRole(Patches.Contains(f.Name)?"补丁与下载":"平台公共组件");
                else
                {
                    f.Boundary=Identify(f,Kind.Pending,Info.Clean(f.Name),"library-unknown:"+f.Key,"游戏库待核对",platform+" · 缺少独立客户端证据");
                    f.Boundary.Related=CanonicalOwner(platform);
                }
                return true;
            }
            if(parent.Boundary?.Category is Kind.Game or Kind.App or Kind.Shared)return false;
            if(ExternalMod(f,members))return true;
            bool pack=f.Name.IndexOf("mod",StringComparison.OrdinalIgnoreCase)>=0 && members.Any(x=>x.Folder && Kind.Is(x.Name,"XXMI-Endfield")) &&
                members.Any(x=>!x.Folder && x.Name.StartsWith("XXMI-Endfield",StringComparison.OrdinalIgnoreCase) && x.Name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase));
            if(pack)
            {
                f.Boundary=Identify(f,Kind.Game,"终末地 Mod 整合包","game-mod:"+f.Key,"外置 Mod","独立 Mod 目录与对应组件匹配，和游戏本体分开计量");
                f.Boundary.Related=CanonicalOwner(ProductCatalog.Endfield);f.Protect=true;return true;
            }
            if(verifiedWebGames.Contains(f.Id) || members.Any(x=>!x.Folder && Kind.Is(x.Name,"Game.exe")) &&
               members.Any(x=>!x.Folder && Kind.Is(x.Name,"nw.dll")) && IsGameWebTree(new HashSet<string>(members.Select(x=>x.Name),Info.CI)))
            {
                if(members.Any(x=>x.Name.EndsWith(".rpgproject",StringComparison.OrdinalIgnoreCase) ||
                    x.Name.EndsWith(".rmmzproject",StringComparison.OrdinalIgnoreCase) || Kind.Is(x.Name,".git")))return false;
                f.Boundary=Identify(f,Kind.Game,Info.Clean(f.Name),"local-game:"+f.Key,"独立游戏","打包的 NW.js 客户端、数据与音画资源结构");
                f.Protect=true;return true;
            }
            return false;
        }
    }
}
