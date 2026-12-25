using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Web.Script.Serialization;
using System.Globalization;

namespace SpaceManager
{
    internal sealed partial class TreeReader
    {
        // 唯一新增的文件正文读取点。仅接受已核验目录内、固定命名、限制大小的公开游戏标识。
        private static partial string ReadMarker(string path,FileFact fact)
        {
            if(!path.EndsWith(@"\rail_files\rail_game_identify.json",StringComparison.OrdinalIgnoreCase) ||
                fact.Size<2 || fact.Size>65536 || fact.Links!=1 || (fact.Flags&Ntfs.Encrypted)!=0)return null;
            try
            {
                if(!Ntfs.SafeParents(path,out _))return null;
                using var handle=Ntfs.Open(path,Ntfs.ReadData|Ntfs.ReadAttributes,Ntfs.ShareRead);
                if(Ntfs.Fact(handle,path).TagKey!=fact.TagKey || !Ntfs.Same(Ntfs.FinalName(handle),path))return null;
                using var file=new FileStream(handle,FileAccess.Read);
                if(file.Length!=fact.Size)return null;
                var bytes=new byte[(int)fact.Size];int offset=0;
                while(offset<bytes.Length)
                {
                    int got=file.Read(bytes,offset,bytes.Length-offset);
                    if(got==0)return null;
                    offset+=got;
                }
                var json=new JavaScriptSerializer{MaxJsonLength=65536,RecursionLimit=8};
                var doc=json.DeserializeObject(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF')) as Dictionary<string,object>;
                if(doc!=null && doc.TryGetValue("game_id",out var value) &&
                    ulong.TryParse(Convert.ToString(value,CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out var id) && id>0)
                    return "rail:"+id.ToString(CultureInfo.InvariantCulture);
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception or FormatException or OverflowException) { }
            return null;
        }
    }
    internal sealed partial class LocalClassifier
    {
        private readonly Dictionary<long,string> games=new Dictionary<long,string>();
        private readonly HashSet<long> libraries=new HashSet<long>();
        private Installed wegame,resolve,qq;
        private readonly Dictionary<string,Installed> generatedNames=new Dictionary<string,Installed>(Info.CI);
        private void FindProducts()
        {
            Installed Identify(params string[] names)
            {
                var hits=apps.Values.Where(a=>names.Any(s=>Kind.Is(a.Name,s) || Kind.Is(Path.GetFileNameWithoutExtension(a.Exe??""),s))).Take(2).ToArray();
                return hits.Length==1?hits[0]:null;
            }
            wegame=Identify("WeGame","腾讯WeGame","WeGameLauncher");
            resolve=Identify("DaVinci Resolve","DaVinci Resolve Studio","Resolve");
            qq=Identify("QQ音乐","QQ 音乐","QQMusic");
            foreach(var group in apps.Values.Where(a=>!a.Offline && a.Name.Length>=5 && a.Name.Length<=90 && !a.OnlyManual)
                .GroupBy(a=>a.Name,Info.CI).Where(g=>g.Count()==1))
                generatedNames[group.Key]=group.Single();
        }
        internal void LoadGameEvidence(IndexSql db,long g)
        {
            db.Read(@"SELECT app.n,app.p,mark.marker,lib.name,EXISTS(
 SELECT 1 FROM entry l INDEXED BY by_parent CROSS JOIN entry exe INDEXED BY by_parent ON exe.g=l.g AND exe.p=l.n
 WHERE l.g=$0 AND l.p=app.n AND l.name='WeGameLauncher' COLLATE NOCASE AND exe.name='launcher.exe' COLLATE NOCASE AND exe.skip IS NULL AND exe.folder=0)
 FROM entry mark INDEXED BY markers CROSS JOIN entry rail ON rail.g=mark.g AND rail.n=mark.p
 JOIN entry app ON app.g=rail.g AND app.n=rail.p JOIN entry lib ON lib.g=app.g AND lib.n=app.p
 WHERE mark.g=$0 AND mark.marker IS NOT NULL AND mark.marker LIKE 'rail:%' AND mark.skip IS NULL
 AND rail.name='rail_files' COLLATE NOCASE AND rail.skip IS NULL AND app.skip IS NULL",r=>
            {
                if(r.GetInt32(4)==0 && !(wegame!=null && Kind.Is(r.GetString(3),"WeGameApps")))return;
                games[r.GetInt64(0)]=r.GetString(2).Substring(5);
                if(Kind.Is(r.GetString(3),"WeGameApps"))libraries.Add(r.GetInt64(1));
            },g);
        }
        private static readonly HashSet<string> Patches=Set("patch patches updates update downloading download temp 更新包 补丁");
        private static readonly HashSet<string> PublicLib=Set("common redist _commonredist runtime runtimes commonredist 公共组件");
        private static readonly HashSet<string> Saves=Set("save saves savedgames savedata savegames 存档 游戏存档");
        private static readonly HashSet<string> Proxies=Set("ProxyMedia Proxies Proxy 代理 代理媒体");
        private static readonly HashSet<string> Renders=Set("CacheClip RenderCache 渲染缓存 OptimizedMedia");
        private static readonly HashSet<string> MediaBins=Set("footage original raw sources clips 素材 原始素材 原片 媒体 照片 贴图 textures");
        private static readonly HashSet<string> Deliveries=Set("renders export exports delivery 交付 成片 导出 输出 成品");
        private static readonly HashSet<string> Backups=Set("backups backup archive archives 归档 备份 历史备份");
        private static readonly HashSet<string> Dependencies=Set("node_modules vendor .venv venv __pycache__ site-packages .gradle .nuget packages .yarn bower_components .pnpm-store .cargo 第三方依赖");
        private static readonly HashSet<string> Derived=Set("dist build bin obj target .next .cache .vs .vite coverage intermediate .git .svn __MACOSX");
        private static readonly HashSet<string> CacheNames=Set("GPUCache CodeCache Cache_Data cache temp Caches 缓存");
        private static readonly HashSet<string> Exchange=Set(".max .blend .sldasm .sldprt .c4d .ma .mb .hip .rvt .skp .3dm .gltf .glb .usd .usda .usdc .abc .3ds");
        private static readonly HashSet<string> Editing=Set(".drp .dra .prproj .aep .veg .fcpxml .kdenlive .mlt .otio .osp .edl");
        private static readonly HashSet<string> Design=Set(".psd .psb .ai .afdesign .cdr .indd .fig");
        private static readonly HashSet<string> Solutions=Set(".sln .slnx .csproj .vbproj .fsproj .vcxproj .uproject .xcodeproj .code-workspace .godot");
        private static readonly HashSet<string> BuildSpec=Set("package.json pyproject.toml setup.py vite.config.ts Cargo.toml go.mod pom.xml CMakeLists.txt requirements.txt build.gradle tsconfig.json");
        private static readonly HashSet<string> ProjectSignals=Set("src source app public assets scenes materials models media maps assets_data sourceimages 资源 数据 源码 projects sequences sequences textures footage 贴图");
        private static readonly HashSet<string> Generic=Set("Users Desktop Downloads Documents Music Videos Pictures 项目 下载 文档 桌面 新建文件夹 项目合集 工程 工作 资料 Projects Work Workspace OneDrive GitHub GitHubProjects ProgramData Windows Temp");
        internal static bool AffectsBoundary(string name,bool directory)
        {
            string ext=Path.GetExtension(name);
            return directory || TouchEvidence(name) || ProductCatalog.Affects(name) || Media.Contains(ext) || Solutions.Contains(ext) || Exchange.Contains(ext)||Editing.Contains(ext)||Design.Contains(ext)||
                BuildSpec.Contains(name)||Kind.Is(name,".git")||Kind.Is(name,"rail_game_identify.json")||Kind.Is(name,"launcher.exe")||Kind.Is(name,"project.db") || Kind.Is(name,"index.html")||Kind.Is(name,"index.htm")||Kind.Is(name,"workflow.json")||
                Kind.Is(ext,".js")||Kind.Is(ext,".css")||Kind.Is(ext,".cache")||Kind.Is(ext,".cs")||Kind.Is(ext,".py")||Kind.Is(ext,".fbx")||Kind.Is(ext,".obj");
        }
        private static bool InPath(string path,HashSet<string> components)=>path.Split('\\').Any(components.Contains);
        private static Ownership Identify(FolderFacts f,string category,string title,string id,string role,string evidence,Installed related=null)=>
            new Ownership {Category=category,Title=title,Owner=id,Origin=f.Path,Role=role,Reason=evidence,Related=related?.Id??""};
        private static Ownership Product(FolderFacts f,Installed app,string role,string why)=>
            Identify(f,Kind.App,app.Name,app.Id,role,why);
        private static string ProjectType(FolderFacts f,List<IndexedChild> members)
        {
            if(Generic.Contains(f.Name) || f.Parent==0 || Dependencies.Contains(f.Name))return "";
            var folders=new HashSet<string>(members.Where(x=>x.Folder).Select(x=>x.Name),Info.CI);
            var files=new HashSet<string>(members.Where(x=>!x.Folder).Select(x=>x.Name),Info.CI);
            var ext=new HashSet<string>(members.Select(x=>Path.GetExtension(x.Name)),Info.CI);
            bool media=folders.Overlaps(MediaBins)||folders.Overlaps(ProjectSignals)||folders.Overlaps(Deliveries)||folders.Overlaps(Renders)||folders.Overlaps(Proxies);
            if(ext.Overlaps(Editing) && (media || ext.Overlaps(Media)))return "剪辑工程";
            if(ext.Overlaps(Exchange) && (media || ext.Contains(".fbx") || ext.Contains(".obj") || files.Count(x=>Exchange.Contains(Path.GetExtension(x)))>=2))return "建模工程";
            if(ext.Overlaps(Design) && (media || folders.Contains("links")))return "设计工程";
            if((folders.Contains("workflows") || files.Contains("workflow.json")) &&
               (folders.Contains("models") || folders.Contains("custom_nodes")) && (files.Overlaps(BuildSpec)||folders.Contains(".venv")))return "AI 工作流";
            if(folders.Contains(".git") || files.Contains(".git") && files.Overlaps(BuildSpec))return "开发工程";
            if(ext.Overlaps(Solutions) && (folders.Overlaps(ProjectSignals) || ext.Overlaps(Set(".cs .cpp .fs .vb .ts .h")) || ext.Contains(".sln") && folders.Count>0))return "开发工程";
            if(files.Overlaps(BuildSpec) && (folders.Contains("src") || folders.Contains("app") || folders.Contains("source") ||
                ext.Overlaps(Set(".py .tsx .jsx .ts .cpp .go .rs .vue"))))return "开发工程";
            if((files.Contains("index.html")||files.Contains("index.htm")) && (ext.Contains(".js")||folders.Contains("js")) && (ext.Contains(".css")||folders.Contains("css")))return "网页工程";
            if(f.Name.EndsWith(".dra",StringComparison.OrdinalIgnoreCase) && (folders.Contains("MediaFiles") || ext.Contains(".drp")))return "剪辑归档";
            return "";
        }
    }
}
