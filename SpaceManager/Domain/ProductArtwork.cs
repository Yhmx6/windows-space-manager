using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SpaceManager
{
    // 图标只参与显示，不能用作应用安装根、使用统计身份或文件操作证据。
    public sealed class IconCandidate
    {
        public string Path {get;set;}="";
        public string Key {get;set;}="";
        public string Volume {get;set;}="";
        public int Number {get;set;}
        public int Rank {get;set;}
        public long Changed {get;set;}
        public string Source {get;set;}="";
    }

    internal static class ProductArtwork
    {
        private const string Types=@"folder=0 AND skip IS NULL AND
(lower(substr(name,-4)) IN ('.ico','.exe') OR lower(name) IN ('icon.png','appicon.png','gameicon.png','game_icon.png','app_icon.png','icon.jpg','app.ico'))";
        internal const string CreateIndex="CREATE INDEX IF NOT EXISTS by_artwork ON entry(g,tag,n) WHERE "+Types;
        internal static string NormalizeName(string title)
        {
            if(string.IsNullOrWhiteSpace(title))return "";
            var chars=new StringBuilder();
            foreach(char c in title)if(char.IsLetterOrDigit(c))chars.Append(char.ToLowerInvariant(c));
            return chars.ToString();
        }
        internal static bool Ignore(string file)
        {
            string s=Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            return s.StartsWith("unins") || s.StartsWith("uninstall") || s.StartsWith("setup") || s.Contains("crash") ||
                s.Contains("updater") || s=="gameoverlayui" || s=="steamwebhelper" || s=="dllhost" || s=="applicationframehost" || s.Contains("uninst") || s.Contains("reporter") || s.Contains("redist") ||
                s.EndsWith("helper") || s.EndsWith("service") || s.Contains("installer") || s.Contains("repair") ||
                s.Contains("diagnostic") || s.Contains("anticheat") || s.Contains("bootstrapper") ||
                s.Contains("webview") || s.Contains("squirrel") || s.Contains("cefsub") || s=="update" || s=="cmd" ||
                s=="powershell" || s=="rundll32" || s=="msiexec";
        }
        private static readonly HashSet<string> EmbeddedFolders=new HashSet<string>(Info.CI){
            "plugins","plug-ins","extensions","node_modules","vendor","examples","sample","samples","demo",
            "third_party","3rdparty","__pycache__","site-packages","cache","caches",".sandbox-bin",".plugin-appserver"
        };
        internal static bool ForeignArtwork(string path)=>!string.IsNullOrEmpty(path) &&
            path.Split('\\','/').Any(EmbeddedFolders.Contains);
        internal static bool NotGameClient(string title,string file)
        {
            string name=Path.GetFileNameWithoutExtension(file)??"";
            return (name.EndsWith("launcher",StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("starter",StringComparison.OrdinalIgnoreCase)) &&
                (title??"").IndexOf("启动器",StringComparison.Ordinal)<0 &&
                (title??"").IndexOf("launcher",StringComparison.OrdinalIgnoreCase)<0;
        }
        internal static int Score(string title,string owner,string kind,string root,string directory,string file)
        {
            if(!Ntfs.IsDrivePath(root) || !Ntfs.Inside(directory,root) || Ignore(file))return 0;
            if(owner==LocalClassifier.ManagerId || owner=="local-app:Codex" || owner.StartsWith("game-mod:",StringComparison.Ordinal) ||
                kind==Kind.Game && NotGameClient(title,file))return 0;
            string relative=directory.Substring(Math.Min(root.Length,directory.Length)).Trim('\\');
            if(ForeignArtwork(relative))return 0;
            string name=NormalizeName(Path.GetFileNameWithoutExtension(file));
            var product=ProductCatalog.Hint(title);
            if(product!=null && ProductCatalog.ClientCode(file)==product)return 142;
            if(product==ProductCatalog.Brown && (Kind.Is(file,"BrownDust II.exe")||Kind.Is(file,"BrownDust2.exe")))return 132;
            if(product==ProductCatalog.Silver && Kind.Is(file,"SilverPalaceClient.exe"))return 132;
            if(product==ProductCatalog.Music && Kind.Is(file,"cloudmusic.exe"))return 131;
            if(product==ProductCatalog.Nte && Kind.Is(file,"NTEGame.exe"))return 141;
            if(product==ProductCatalog.Nte && Kind.Is(file,"HTGame.exe") && Kind.Is(Path.GetFileName(directory),"Win64"))return 139;
            if(owner=="local-app:Java 开发工具包" && Kind.Is(relative,"bin") &&
                (Kind.Is(file,"javaw.exe")||Kind.Is(file,"java.exe")))return Kind.Is(file,"javaw.exe")?122:120;
            int depth=relative==""?0:1+relative.Count(c=>c=='\\');
            if(depth>5)return 0;
            var parent=Path.GetFileName(directory);
            bool direct=depth==0;
            bool exact=name.Length>1 && (name==NormalizeName(title) || name==NormalizeName(Path.GetFileName(root)));
            bool game=kind==Kind.Game;
            bool wegame=owner.StartsWith("wegame:",StringComparison.OrdinalIgnoreCase);
            bool executable=Kind.Is(Path.GetExtension(file),".exe");
            if(!executable)
            {
                if(exact)return 117-depth;
                if(!(direct || Kind.Is(parent,"icons") || Kind.Is(parent,"icon") || Kind.Is(parent,"WeGameLauncher") ||
                    Kind.Is(parent,"rail_files") || Kind.Is(parent,"resources") || Kind.Is(parent,"assets")))return 0;
                if(name is "icon" or "app" or "gameicon" or "appicon" or "game" or "launcher" or "logo")
                    return (wegame?114:91)-depth;
                return 0;
            }
            if(exact)return 108-depth;
            if(game && file.EndsWith("-Win64-Shipping.exe",StringComparison.OrdinalIgnoreCase))return 87-depth;
            if(direct && name=="launcher")return 69;
            if(direct && game && name=="game" && owner.StartsWith("local-game:",StringComparison.Ordinal))return 63;
            if(!game && direct && name.Length>=4 && NormalizeName(title).StartsWith(name,StringComparison.Ordinal))return 62;
            return 0;
        }
        internal static void Match(IndexSql db,Volume volume,long g,IEnumerable<StoragePart> parts)
        {
            var byOwner=parts.Where(x=>x.Kind is Kind.Game or Kind.App).GroupBy(x=>(x.Kind,x.Owner)).ToDictionary(x=>x.Key,x=>x.First());
            if(byOwner.Count==0 || db.Long("SELECT count(*) FROM sqlite_master WHERE name='by_artwork' AND type='index'")==0)return;
            // 仅查询属于该对象的可信目录项。显式使用小型局部索引，刷新时不枚举文件系统。
            db.Read(@"WITH artwork AS (
SELECT g,n,p,name,k,tag,changed FROM entry INDEXED BY by_artwork WHERE g=$0 AND "+Types+@")
SELECT d.kind,d.owner,d.origin,parent.dir,e.name,e.k,e.changed,d.role,
CASE WHEN d.kind='游戏' AND d.role='游戏本体' AND lower(substr(e.name,-4))='.exe' AND d.origin=parent.dir COLLATE NOCASE
 THEN EXISTS(SELECT 1 FROM entry f INDEXED BY by_parent WHERE f.g=e.g AND f.p=e.p AND f.folder=1 AND f.skip IS NULL
            AND f.name=(substr(e.name,1,length(e.name)-4)||'_Data') COLLATE NOCASE)
 AND EXISTS(SELECT 1 FROM entry u INDEXED BY by_parent WHERE u.g=e.g AND u.p=e.p AND u.folder=0 AND u.skip IS NULL
            AND u.name='UnityPlayer.dll' COLLATE NOCASE) ELSE 0 END
 FROM artwork e
CROSS JOIN decision d ON d.t=e.tag AND d.g=e.g
CROSS JOIN entry parent ON parent.g=e.g AND parent.n=e.p
WHERE d.kind IN ('应用','游戏') AND parent.dir IS NOT NULL AND e.k<>''",r=>
            {
                string category=r.GetString(0),owner=r.GetString(1),root=r.GetString(2),directory=r.GetString(3),file=r.GetString(4);
                if(!byOwner.TryGetValue((category,owner),out var part))return;
                if(r.GetString(7) is "会话与用户资料" or "本机工作数据" or "扩展组件" or "用户资料" or
                    "聊天附件" or "聊天与用户资料" or "应用缓存（只读）" or "游戏存档" or "外置 Mod")return;
                int rank=Score(part.Title,owner,category,root,directory,file);
                // 本体文件名和中文安装目录可能不同。使用同名 Unity 数据目录与运行库交叉确认。
                if(r.GetInt32(8)!=0 && !Ignore(file) && !NotGameClient(part.Title,file))
                    rank=Math.Max(rank,124);
                if(rank<=0)return;
                part.Art??=new List<IconCandidate>();
                var path=Ntfs.Combine(directory,file);
                if(part.Art.Any(x=>Ntfs.Same(x.Path,path)))return;
                part.Art.Add(new IconCandidate{Path=path,Volume=volume.Id,Key=r.GetString(5),Changed=r.IsDBNull(6)?0:r.GetInt64(6),Rank=rank,Source="已核验的本机安装目录"});
                part.Art=part.Art.OrderByDescending(x=>x.Rank).ThenBy(x=>x.Path.Length).ThenBy(x=>x.Path,Info.CI).Take(5).ToList();
            },g);
        }
        internal static string[] PackageLocations(Installed app) => app?.Roots
            .Where(r=>!r.Historical && !r.RequiresReview && !r.Manual && r.Source=="系统包安装目录" && Ntfs.IsDrivePath(r.Path))
            .Select(r=>r.Path).Distinct(Info.CI).Take(3).ToArray() ?? Array.Empty<string>();
        internal static IEnumerable<IconCandidate> Sources(Installed app,Snapshot data)
        {
            if(app==null)yield break;
            bool game=AppPurpose.Resolve(app,null).Name==Kind.Game;
            if(!string.IsNullOrWhiteSpace(app.IconPath) && !Ignore(app.IconPath) && !(game && NotGameClient(app.Name,app.IconPath)) &&
                (string.IsNullOrEmpty(app.SteamId) || !Kind.Is(Path.GetFileName(app.IconPath),"steam.exe")))
                yield return new IconCandidate{Path=app.IconPath,Number=app.IconNumber,Rank=121,Source="软件登记图标"};
            if(!string.IsNullOrWhiteSpace(app.Exe) && !Ignore(app.Exe) && !(game && NotGameClient(app.Name,app.Exe)) &&
                (string.IsNullOrEmpty(app.SteamId) || !Kind.Is(Path.GetFileName(app.Exe),"steam.exe")))
                yield return new IconCandidate{Path=app.Exe,Rank=100,Source="软件主程序"};
            if (string.IsNullOrEmpty(app.SteamId) && Kind.Is(app.Name,"Steam") && Kind.Is(app.Publisher,"Valve Corporation"))
                foreach(var root in app.Roots.Where(r=>!r.Manual && !r.Historical && !r.RequiresReview && r.Role=="应用本体" && Ntfs.IsDrivePath(r.Path)))
                    yield return new IconCandidate{ Path=Ntfs.Combine(root.Path,"steam.exe"),Volume=root.VolId,Rank=104,Source="Steam 客户端登记目录" };
            if(data!=null)
                foreach(var disk in data.Volumes.Where(x=>x.Online))
                foreach(var part in disk.Breakdown.Where(p=>p.Owner==app.Id && p.Art!=null))
                foreach(var art in part.Art)yield return art;
        }

        // 仅使用与 AppID 精确匹配的本机 Steam 缓存。不会按标题猜测远程 URL。
        internal static IEnumerable<string> SteamIcons(string appId,IEnumerable<string> installs)
        {
            if(!Steam.Number(appId))yield break;
            foreach(var path in installs)
            {
                if(!Ntfs.IsDrivePath(path))continue;
                var cache=Path.Combine(path,@"appcache\librarycache");
                if(!Ntfs.SafeParents(cache,out _))continue;
                string sub=Ntfs.Combine(cache,appId);
                if(Ntfs.SafeParents(sub,out _))
                {
                    foreach(string icon in new[]{"icon.jpg","icon.png","icon.ico"})
                        yield return Ntfs.Combine(sub,icon);
                    foreach(var item in Ntfs.Enumerate(sub).Take(160))
                    {
                        if(item.Directory || item.Indirect)continue;
                        var name=Path.GetFileName(item.Path);
                        if(name.Length==44 && name.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase) && name.Take(40).All(Uri.IsHexDigit))
                            yield return item.Path;
                    }
                }
                yield return Ntfs.Combine(cache,appId+"_icon.jpg");
                yield return Ntfs.Combine(cache,appId+"_icon.png");
            }
        }
    }
}
