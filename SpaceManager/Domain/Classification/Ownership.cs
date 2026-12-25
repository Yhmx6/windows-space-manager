using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace SpaceManager
{
    internal static class Kind
    {
        internal const string App="应用",Game="游戏",Project="项目",Media="媒体",Docs="文档",
            Downloads="下载与安装包",Archive="备份与归档",System="系统",Pending="待确认",
            Shared="共享占用",Residual="占用差额";
        // 展示名称独立于索引值，旧数据库、人工归属和跨盘核对继续使用原标识。
        internal static readonly string[] Main={App,Game,Project,Docs,Media,Downloads,Archive};
        internal static string Display(string name) => name switch {
            Media=>"照片视频音乐", Downloads=>"下载", System=>"Windows 系统", Pending=>"已找到，尚未分类", Residual=>"文件统计以外的占用", _=>name
        };
        internal static string FromDisplay(string label)=>label=="照片视频音乐"?Media:label=="下载"?Downloads:label;
        internal static bool Personal(string name)=>Main.Contains(name);
        internal static bool OnHome(string name)=>Personal(name)||name==System;
        internal static bool Paged(string name)=>OnHome(name) || name is Pending or Shared;
        internal static bool ByFile(string name)=>name is Docs or Media or Downloads or Archive or Pending;
        internal static readonly string[] Selectable={Game,App,Project,Media,Docs,Downloads,Archive,Pending};
        internal static bool Is(string s,string name)=>Info.CI.Equals(s,name);
    }
    internal sealed class Ownership
    {
        internal string Category="",Owner="",Title="",Role="",Reason="",Related="",Origin="";
        internal Ownership AsRole(string role,string evidence=null,string link=null)
        {
            var copy=(Ownership)MemberwiseClone();
            copy.Role=role; if(evidence!=null)copy.Reason=evidence;
            if(!string.IsNullOrEmpty(link))copy.Related=MergeLinks(copy.Related,link);
            return copy;
        }
        internal static string MergeLinks(params string[] values)=>string.Join("|",values.Where(x=>!string.IsNullOrEmpty(x))
            .SelectMany(x=>x.Split('|')).Where(x=>x!="").Distinct(Info.CI).OrderBy(x=>x,Info.CI));
        internal static Ownership Shared(string role,string evidence,string parties,string origin="")=>new Ownership{
            Category=Kind.Shared,Owner="share:"+Info.Id(role+"|"+parties+"|"+origin),Title=role,
            Reason=evidence,Role=role,Related=parties,Origin=origin};
        internal static Ownership FromRule(ReviewRule rule,Ownership prior,string path)
        {
            if(rule.Kind=="" && prior!=null)return prior.AsRole(prior.Role,prior.Reason+" · 人工关联",rule.Association);
            if(rule.Kind=="")return prior;
            return new Ownership{Category=rule.Kind,Owner=rule.Owner,Title=rule.Title,Role=rule.Role!=""?rule.Role:"已确认",
                Reason=rule.Origin+"确认 · "+(rule.Subtree?"目录及其内容":"仅此对象"),Origin=path,
                Related=MergeLinks(rule.Association,prior?.Related,prior?.Owner!=rule.Owner?prior?.Owner:"")};
        }
    }
    internal sealed class FolderFacts
    {
        internal long Id,Parent;
        internal string Path,Key,Scope,Mark="";
        internal bool Protect,ManagerStore;
        internal bool? PrivateScope;
        internal string ScopeLabel;
        internal string Extra="";
        internal Ownership Boundary;
        internal string Name=>Path.Length>3?System.IO.Path.GetFileName(Path):Path;
    }
    internal sealed class IndexedChild
    {
        internal long Id,Tag,Bill;
        internal string Key,Name,Marker;
        internal bool Folder;
    }
    internal sealed class Definitions
    {
        private readonly IndexSql sql;
        private readonly long generation;
        private readonly Dictionary<(string,string,string,string,string,string,string),long> ids=new Dictionary<(string,string,string,string,string,string,string),long>();
        private readonly Dictionary<long,Ownership> facts=new Dictionary<long,Ownership>();
        private const string SelectDefinition = "SELECT t,kind,owner,title,role,why,related,origin FROM decision ";
        private readonly bool lazy;
        private readonly HashSet<string> loaded = new HashSet<string>(StringComparer.Ordinal);
        internal Definitions(IndexSql db,long g,bool incremental=false)
        {
            sql=db;generation=g;
            lazy=incremental && db.Long("SELECT 1 FROM decision INDEXED BY by_owner WHERE g=$0 LIMIT 1 OFFSET 2048",g)!=0;
            if(!lazy)db.Read(SelectDefinition+"WHERE g=$0",Remember,g);
        }
        private void Remember(Microsoft.Data.Sqlite.SqliteDataReader r)
        {
            var o=new Ownership{Category=r.GetString(1),Owner=r.GetString(2),Title=r.GetString(3),Role=r.GetString(4),
                Reason=r.GetString(5),Related=r.GetString(6),Origin=r.GetString(7)};
            var t=r.GetInt64(0);
            facts[t]=o;
            ids[Key(o)]=t;
        }
        private static (string,string,string,string,string,string,string) Key(Ownership x)=>(x.Category,x.Owner,x.Title,x.Role,x.Reason,x.Related,x.Origin);
        internal Ownership Get(long id)
        {
            if(id==0)return null;
            if(lazy && !facts.ContainsKey(id))sql.Read(SelectDefinition+"WHERE g=$0 AND t=$1",Remember,generation,id);
            if(!facts.TryGetValue(id,out var found))throw new InvalidDataException("缺少已计量对象的归属依据。");
            return found;
        }
        internal long Index(Ownership o)
        {
            if(o==null)return 0;
            var key=Key(o);
            if(ids.TryGetValue(key,out var id))return id;
            if(lazy && loaded.Add(o.Owner))
            {
                sql.Read(SelectDefinition+"INDEXED BY by_owner WHERE g=$0 AND owner=$1",Remember,generation,o.Owner);
                if(ids.TryGetValue(key,out id))return id;
            }
            sql.Exec("INSERT INTO decision(g,kind,owner,title,role,why,related,origin) VALUES($0,$1,$2,$3,$4,$5,$6,$7)",
                generation,o.Category,o.Owner,o.Title,o.Role,o.Reason,o.Related,o.Origin);
            id=sql.Long("SELECT last_insert_rowid()");
            facts[id]=o;ids.Add(key,id);return id;
        }
    }
    internal sealed partial class LocalClassifier
    {
        internal const string Edition="local-7.0.0";
        private readonly Dictionary<string,List<(Installed App,RootInfo Root)>> roots=new Dictionary<string,List<(Installed,RootInfo)>>(Info.CI);
        private readonly Dictionary<string,ReviewRule> rules;
        private readonly Dictionary<string,Preference> preferences;
        private readonly Dictionary<string,Installed> apps;
        private readonly Dictionary<string,Dictionary<string,Ownership>> loose=new Dictionary<string,Dictionary<string,Ownership>>(Info.CI);
        private readonly string root;
        private static HashSet<string> Set(string values)=>new HashSet<string>(values.Split(' '),Info.CI);
        private static readonly HashSet<string> Media=Set(".mp4 .mov .mkv .avi .m4v .wmv .mxf .braw .flv .webm .ts .mpeg .mpg .mp3 .wav .aac .m4a .flac .ogg .opus .aiff .wma .jpg .jpeg .heic .heif .tiff .tif .bmp .png .avif .webp .gif .cr2 .nef .arw .raw .dng .svg .jxl .jfif .m2ts .mts .mka .m4b .aif .oga .alac .av1 .h264 .h265 .r3d .orf .raf .rw2 .cr3");
        private static readonly HashSet<string> Docs=Set(".doc .docx .docm .pdf .rtf .txt .xls .xlsx .xlsm .xlsb .ppt .pptx .pptm .md .markdown .csv .tsv .wps .epub .odt .odp .ods .mobi .one .xps .oxps .et .dps .pages .numbers .key .tex .odg .odf .azw3 .fb2 .html .htm .xhtml .mht .mhtml .adoc .rst .eml .ics");
        private static readonly HashSet<string> Zip=Set(".zip .7z .tar .rar .gz .tgz .xz .bak .backup .bz2 .cab .wim .vhd .vhdx .zst .zstd .txz .tbz .tbz2 .tzst .lz4 .lzma .lzh .bzip2 .gzip .cpio .zipx .arj .cbz .cbr .esd .tib .tibx .mrimg");
        private static readonly HashSet<string> Installer=Set(".msi .msix .appx .msixbundle .iso .img .apk .appxbundle .msu .deb .rpm .crdownload .partdownload .appinstaller");
        internal LocalClassifier(Snapshot snap,Volume volume,string root,Dictionary<string,Preference> prefs,IEnumerable<ReviewRule> reviews, ClassificationAreas areas=null)
        {
            this.root=root;preferences=prefs;
            apps=snap.Apps.ToDictionary(a=>a.Id,Info.CI);
            rules=reviews.Where(x=>x.Volume==volume.Id).GroupBy(x=>x.Key).Select(g=>g.Last()).Where(x=>!x.Disabled).ToDictionary(x=>x.Key,Info.CI);
            FindProducts();IndexProducts();IndexCompanions();
            RegisterCompanions(snap,areas??new ClassificationAreas());
            foreach(var a in snap.Apps)
            foreach(var r in a.Roots.Where(x=>x.VolId==volume.Id && !x.RequiresReview && !x.Historical && Ntfs.Inside(x.Path,root)))
            {
                if(r.FromIndex)continue;
                if(!roots.TryGetValue(r.Path,out var list))roots.Add(r.Path,list=new List<(Installed,RootInfo)>());
                list.Add((a,r));
            }
        }
        private Ownership Known(string path,string key)
        {
            if(!roots.TryGetValue(path,out var candidates))return null;
            var valid=candidates.Where(x=>!x.Root.Manual || x.Root.ConfirmedIdentity=="" || x.Root.ConfirmedIdentity==key)
                .OrderByDescending(x=>x.Root.Manual).ToList();
            if(valid.Count==0)return null;
            var chosen=valid[0];
            var owners=valid.Where(x=>x.Root.Manual==chosen.Root.Manual).Select(x=>x.App.Id).Distinct(Info.CI).ToArray();
            if(owners.Length>1 && splitLaunchers.TryGetValue(path,out var launcher))
            {
                var assigned=AppPurpose.Resolve(launcher,preferences.TryGetValue(launcher.Id,out var tag)?tag:null);
                return new Ownership{Category=assigned.Name,Owner=launcher.Id,Title=launcher.Name,Role="游戏启动器",Origin=path,
                    Reason="安装登记重叠，已核对独立游戏目录，启动器仅计其余组件"};
            }
            if(owners.Length>1)return Ownership.Shared("共用安装目录","多个软件登记指向同一目录，容量只记一次。",Ownership.MergeLinks(owners),path);
            preferences.TryGetValue(chosen.App.Id,out var pref);
            var purpose=AppPurpose.Resolve(chosen.App,pref);
            var product=ProductCatalog.Registered(chosen.App);
            bool identified=product!=null && !chosen.Root.Manual && chosen.Root.Role=="应用本体";
            return new Ownership{Category=purpose.Name,Owner=chosen.App.Id,Title=chosen.App.Name,
                Role=identified && (purpose.Name==Kind.Game || product==ProductCatalog.Music)?ProductCatalog.Role(product):chosen.Root.Role,
                Reason=chosen.Root.Manual?"人工关联的已核验目录":identified?purpose.Reason+" · "+chosen.Root.Source:"软件登记 · "+chosen.Root.Source,Origin=path};
        }
        private static string Leaf(string p)=>p.Length>3?Path.GetFileName(p):p.Substring(0,2)+" 根目录";
        internal string Extra(FolderFacts f,FolderFacts parent)=>rules.TryGetValue(f.Key,out var rule) && rule.Kind==""?
            Ownership.MergeLinks(parent?.Extra,rule.Association):parent?.Extra??"";
        internal string Location(FolderFacts f,FolderFacts parent)
        {
            if(parent==null || parent.Path==root || Kind.Is(parent.Name,"Users"))return f.Path;
            // parent.Path 已是规范绝对路径。这里只比较上一级的文件夹名，避免重新规范化整条长路径。
            int last=parent.Path.LastIndexOf('\\');
            if(last>=6 && parent.Path[last-6]=='\\' &&
                string.Compare(parent.Path,last-5,"Users",0,5,StringComparison.OrdinalIgnoreCase)==0)return f.Path;
            return parent.Scope;
        }
        internal void DecideFolder(FolderFacts f,FolderFacts parent,List<IndexedChild> children)
        {
            f.Scope=Location(f,parent);
            f.Extra=parent?.Extra??"";
            var known=Known(f.Path,f.Key);
            f.Boundary=known??parent?.Boundary;
            if(Kind.Is(f.Path,Discovery.Windows))f.Boundary=new Ownership{Category=Kind.System,Owner="windows",Title="Windows",Role="系统文件",Origin=f.Path,Reason="Windows 系统目录"};
            if (packageRoots.TryGetValue(f.Id,out var package))
            {
                f.Protect=true;
                if (known?.Reason.StartsWith("人工",StringComparison.Ordinal)!=true) f.Boundary=package;
            }
            else if (known!=null || parent?.Boundary?.Role is not ("应用包" or "应用框架" or "应用资源包"))
                Detect(f,parent,children,known);
            if(rules.TryGetValue(f.Key,out var rule) && rule.Subtree)
            {
                f.Boundary=Ownership.FromRule(rule,f.Boundary,f.Path);
                if(rule.Kind=="")f.Extra=Ownership.MergeLinks(f.Extra,rule.Association);
            }
        }
        internal Ownership DecideFile(FolderFacts folder,IndexedChild file)
        {
            // 没有登记根的卷只在人工规则需要时生成完整路径。
            string path=roots.Count==0?null:Ntfs.Combine(folder.Path,file.Name);
            var result=path==null?folder.Boundary:Known(path,file.Key)??folder.Boundary;
            result=FileRole(folder,file,result)??Plain(folder,file.Name);
            if(rules.TryGetValue(file.Key,out var rule))result=Ownership.FromRule(rule,result,path??Ntfs.Combine(folder.Path,file.Name));
            if(folder.Extra!="" && result!=null)result=result.AsRole(result.Role,null,folder.Extra);
            return result;
        }
        private Ownership Plain(FolderFacts dir,string name)
        {
            string ext=Path.GetExtension(name);
            string type=Media.Contains(ext)?Kind.Media:Docs.Contains(ext)?Kind.Docs:Zip.Contains(ext)?Kind.Archive:
                Installer.Contains(ext)?Kind.Downloads:Kind.Pending;
            // 缺少脚本或样式时，单凭入口文件名无法划出网页工程的边界。
            if(Kind.Is(name,"index.html") || Kind.Is(name,"index.htm"))type=Kind.Pending;
            if(dir.Path==root && SystemRoots.Contains(name))type=Kind.System;
            dir.ScopeLabel??=Leaf(dir.Scope);
            dir.PrivateScope??=dir.Path.IndexOf(@"\AppData\",StringComparison.OrdinalIgnoreCase)>=0 ||
                Kind.Is(dir.ScopeLabel,"Program Files") || Kind.Is(dir.ScopeLabel,"Program Files (x86)") || Kind.Is(dir.ScopeLabel,"ProgramData");
            if(dir.PrivateScope.Value)type=Kind.Pending;
            if(type==Kind.Pending && (Kind.Is(dir.Name,"Downloads") || Kind.Is(dir.Name,"下载") || Kind.Is(dir.Name,"迅雷下载") ||
                Kind.Is(dir.Name,"LeStoreDownload")) && Kind.Is(ext,".exe"))type=Kind.Downloads;
            if(!loose.TryGetValue(dir.Scope,out var kinds))
                loose[dir.Scope]=kinds=new Dictionary<string,Ownership>(Info.CI);
            if(!kinds.TryGetValue(type,out var o))
            {
                string bucket=type+"|"+dir.Scope;
                o=new Ownership{Category=type,Title=dir.ScopeLabel,Owner="location:"+Info.Id(bucket),Role=type==Kind.Pending?"归属不明":type,
                    Origin=dir.Scope,Reason=type==Kind.Pending?"缺少可靠的归属依据":type==Kind.System?"系统根文件":"文件类型与位置"};
                kinds.Add(type,o);
            }
            return o;
        }
        private static readonly HashSet<string> SystemRoots=Set("pagefile.sys swapfile.sys hiberfil.sys bootmgr bootnxt memory.dmp dumpstack.log.tmp");
        private partial void Detect(FolderFacts f,FolderFacts parent,List<IndexedChild> children,Ownership known);
        private partial Ownership FileRole(FolderFacts dir,IndexedChild file,Ownership current);
    }
}
