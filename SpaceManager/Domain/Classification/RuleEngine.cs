using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;

namespace SpaceManager
{
    internal sealed partial class LocalClassifier
    {
        private static bool IsPublicAssets(string name)=>Kind.Is(name,"公共素材") || Kind.Is(name,"公共素材库") ||
            Kind.Is(name,"Shared Media") || Kind.Is(name,"Stock Footage") || Kind.Is(name,"公共贴图");
        private static bool LooksLikeAppData(FolderFacts f)
        {
            var parent=Path.GetDirectoryName(f.Path);
            return parent!=null && (Kind.Is(parent,Discovery.Local) || Kind.Is(parent,Discovery.Roaming)
                || Kind.Is(parent,Discovery.Common) || parent.EndsWith(@"\AppData\Local",StringComparison.OrdinalIgnoreCase)
                || parent.EndsWith(@"\AppData\Roaming",StringComparison.OrdinalIgnoreCase));
        }
        private partial void Detect(FolderFacts f,FolderFacts parent,List<IndexedChild> children,Ownership known)
        {
            if(parent==null)return;
            string name=f.Name;
            bool Has(string n)=>children.Any(c=>Kind.Is(c.Name,n));
            bool AnyExt(HashSet<string> ext)=>children.Any(x=>!x.Folder && ext.Contains(Path.GetExtension(x.Name)));
            var upper=parent.Boundary;
            // 自建的自动化样本包含完整的模拟游戏平台和工程结构。
            // 仅在同时命中测试父目录、专用前缀和独立运行编号时识别该边界，保留全部文件计量。
            if(known==null && upper?.Role=="测试样本" && upper.Owner=="internal:qa-fixtures")return;
            const string runPrefix="空间 测试 ";
            if(known==null && Kind.Is(parent.Name,"qa-samples") && name.StartsWith(runPrefix,StringComparison.Ordinal) &&
               Guid.TryParseExact(name.Substring(runPrefix.Length),"N",out _))
            {
                f.Boundary=Identify(f,Kind.Project,"空间管理器 · 测试数据","internal:qa-fixtures","测试样本","专用测试目录与运行编号，内部的模拟游戏、应用不列为真实安装");
                return;
            }
            if(DetectPlatform(f,parent,children,known))return;
            if(known!=null && (known.Category==Kind.Shared || known.Category==Kind.Game || known.Reason.StartsWith("人工")))return;
            if(known==null && upper==null && DedicatedData(f,parent,children))return;
            if(Companion(f,parent,children,known))return;
            if(DetectProduct(f,parent,children,known))return;
            if(VerifiedCompanion(f,parent,children,known))return;
            if(games.TryGetValue(f.Id,out string game))
            {
                string title=name;
                var suffix="("+game+")";
                if(name.EndsWith(suffix,StringComparison.Ordinal))title=name.Substring(0,name.Length-suffix.Length).TrimEnd();
                if(title.Length==0 || ulong.TryParse(title,out _))title="WeGame 游戏 "+game;
                f.Protect=true;
                f.Boundary=Identify(f,Kind.Game,title,"wegame:"+game,"游戏本体","WeGame · 游戏标识 "+game+" 与启动器或已登记平台匹配，名称取自安装目录",wegame);
                return;
            }
            if(libraries.Contains(f.Id))
            {
                f.Protect=true;
                f.Boundary=Identify(f,Kind.Pending,"WeGame · 库内待核实","wegame-lib:"+f.Key,"平台目录","已找到独立游戏，其他内容按目录另行核对。",wegame);
                return;
            }
            if(libraries.Contains(parent.Id))
            {
                if(PublicLib.Contains(name) || Patches.Contains(name))
                {
                    var role=PublicLib.Contains(name)?"公共运行库":"补丁与下载";
                    f.Boundary=Identify(f,Kind.App,wegame?.Name??"WeGame 平台",wegame?.Id??"platform:wegame",role,"已确认游戏库内的平台组件，不能推断可清理。");
                }
                else if(Has("WeGameLauncher") && (Has("rail_files") || Has("Content")) && children.Count>=2)
                {
                    f.Protect=true;
                    f.Boundary=Identify(f,Kind.Game,"WeGame · 待识别游戏","wegame-candidate:"+f.Key,"待识别游戏","已知游戏库和启动器结构，缺少可信的游戏编号。",wegame);
                }
                else if(Saves.Contains(name))
                    f.Boundary=Identify(f,Kind.Pending,"WeGame · 存档待确认","saves:"+f.Key,"游戏存档","仅确认库位置，具体作品未确认。",wegame);
                return;
            }
            if(upper?.Category==Kind.Game && known==null)
            {
                string role=Saves.Contains(name)?"游戏存档":Patches.Contains(name)?"补丁与下载":PublicLib.Contains(name)?"公共运行库":
                    Kind.Is(name,"shadercache")?"着色器缓存":Kind.Is(name,"WeGameLauncher")?"启动器":null;
                if(role!=null)f.Boundary=upper.AsRole(role);
                return;
            }
            if(known!=null || upper?.Category==Kind.System || upper?.Category==Kind.Shared)return;
            if(upper?.Category==Kind.Project)
            {
                if(Dependencies.Contains(name)){f.Boundary=upper.AsRole("项目依赖");return;}
                if(Derived.Contains(name)){f.Boundary=upper.AsRole(Kind.Is(name,".git")?"版本历史":"构建产物");return;}
                if(upper.Role is "项目依赖" or "构建产物" or "版本历史")return;
            }
            if(IsPublicAssets(name) && (AnyExt(Media) || children.Any(x=>x.Folder && MediaBins.Contains(x.Name))))
            {
                f.Boundary=Identify(f,Kind.Media,name,"library:"+f.Key,"公共素材库","公共素材目录及媒体结构。引用关系不重复计量。");
                return;
            }
            if(upper?.Role=="公共素材库")return;
            bool project=upper?.Category==Kind.Project;
            if(!project && (Kind.Is(name,"Resolve Disk Database") || Kind.Is(name,"Resolve Projects") ||
                    Kind.Is(name,"Project Library")) && (Has("Users")||Has("Projects")||Has("project.db")||Has("Resolve Projects")))
            {
                f.Protect=true;
                f.Boundary=Identify(f,Kind.Project,name,"project:"+f.Key,"工程数据库","剪辑工程库结构 · 受保护",resolve);
                return;
            }
            if(upper?.Role=="工程数据库")return;
            if(upper?.Category!=Kind.App && (!project || Has(".git")) && !Derived.Contains(name) &&
                !InPath(f.Path.Substring(root.Length),Dependencies) && !InPath(f.Path.Substring(root.Length),Derived))
            {
                string type=ProjectType(f,children);
                if(type!="")
                {
                    f.Boundary=Identify(f,Kind.Project,name,"project:"+f.Key,type,
                        type+" · "+(Has(".git")?"独立仓库边界":"工程文件与配套目录结构"),
                        type.StartsWith("剪辑")&&(Has("CacheClip") || children.Any(x=>Kind.Is(Path.GetExtension(x.Name),".drp")))?resolve:null);
                    return;
                }
            }
            if(project)
            {
                string role=Proxies.Contains(name)?"代理媒体":Renders.Contains(name)?"渲染缓存":
                    MediaBins.Contains(name)?"原始素材":Deliveries.Contains(name)?"导出成品":Backups.Contains(name)?"工程备份":null;
                if(role!=null)f.Boundary=upper.AsRole(role);
                return;
            }
            if(upper?.Category==Kind.App)
            {
                if(CacheNames.Contains(name))f.Boundary=upper.AsRole("应用缓存（只读）");
                if(Kind.Is(name,"User Data") || Kind.Is(name,"Profiles"))f.Boundary=upper.AsRole("用户资料");
                return;
            }
            if(Kind.Is(name,"QQMusicCache") && qq!=null && (Has("Cache") || Has("Lyric") || Has("Cover") ||
                children.Any(x=>!x.Folder && Kind.Is(Path.GetExtension(x.Name),".cache"))))
            {
                f.Boundary=Product(f,qq,"音乐缓存候选","QQ 音乐登记与缓存结构匹配，离线歌曲另行保留。");
                f.Protect=true;
                return;
            }
            if(resolve!=null && (Proxies.Contains(name) || Renders.Contains(name)) &&
                (parent.Name.IndexOf("DaVinci",StringComparison.OrdinalIgnoreCase)>=0 || Kind.Is(parent.Name,"Resolve") ||
                    upper?.Owner==resolve.Id) && (AnyExt(Media)||Has("Audio")||Has("Video")||children.Any(x=>x.Folder)))
            {
                f.Protect=true;
                f.Boundary=Product(f,resolve,Proxies.Contains(name)?"代理媒体":"渲染缓存","软件登记及剪辑目录结构吻合，可能包含仅存副本。");
                return;
            }
            if(LooksLikeAppData(f) && generatedNames.TryGetValue(name,out var owner) &&
                (Has("User Data") || Has("Cache") || Has("Code Cache") || Has("Preferences") || Has("GPUCache") || Has("Profiles")))
            {
                f.Boundary=Product(f,owner,"应用数据","软件全名与应用数据位置及目录结构匹配。");
                return;
            }
            if(upper==null && (Exchange.Contains(Path.GetExtension(name)) || name.EndsWith(".dra",StringComparison.OrdinalIgnoreCase)))
                f.Boundary=Identify(f,Kind.Pending,name,"candidate:"+f.Key,"疑似项目","仅凭扩展名无法确认工程边界。");
        }
        private partial Ownership FileRole(FolderFacts dir,IndexedChild file,Ownership current)
        {
            var ext=Path.GetExtension(file.Name);
            if(current==null)
            {
                if(dir.ManagerStore && IsManagerFile(file.Name))
                    return Identify(dir,Kind.App,"Windows 空间管理器",ManagerId,"其他数据目录",
                        "已核实安装数据位置或便携程序、模式文件和配套数据库。只计索引和记录，不读取数据库内容。");
                if(Exchange.Contains(ext)||Editing.Contains(ext)||Design.Contains(ext)||Solutions.Contains(ext))
                    return Identify(dir,Kind.Pending,Leaf(dir.Path),"candidate:"+dir.Key,"疑似项目","发现工程文件，配套资源不足。");
                return null;
            }
            if(current.Role=="高光编辑资料" && (Kind.Is(ext,".mp4") || Kind.Is(ext,".mov") || Kind.Is(ext,".mkv")))
                return new Ownership{Category=Kind.Media,Title="高光录像",Role="个人录像",Owner="media:aclos:"+Info.Id(current.Origin),
                    Origin=current.Origin,Reason="核实依据 · 高光工程中的录像格式，保留原件并关联录制工具",Related=current.Owner};
            if(MusicRole(dir,file,current) is Ownership music)return music;
            if(qq!=null && current.Owner==qq.Id && (current.Role=="音乐缓存候选" || current.Origin.EndsWith("QQMusicCache",StringComparison.OrdinalIgnoreCase)))
            {
                if(Media.Contains(ext) && !Kind.Is(ext,".jpg") && !Kind.Is(ext,".png") || ext.StartsWith(".qmc",StringComparison.OrdinalIgnoreCase) || Kind.Is(ext,".mflac") || Kind.Is(ext,".mgg"))
                    return new Ownership{Category=Kind.Media,Title="QQ 音乐 · 歌曲与离线资料",Role="歌曲与离线资料",Owner="music:"+qq.Id,
                        Origin=current.Origin,Reason="存在音频或离线歌曲格式，保留用户资料。",Related=qq.Id};
                if(Kind.Is(ext,".lrc")||Kind.Is(ext,".jpg")||Kind.Is(ext,".png"))return current.AsRole("歌词与封面");
                if(!Kind.Is(ext,".cache") && !Kind.Is(ext,".tmp") && dir.Path.IndexOf(@"\downloadproxyNew\tp2p",StringComparison.OrdinalIgnoreCase)<0)
                    return Identify(dir,Kind.Pending,"QQ 音乐 · 待确认","qq-pending:"+qq.Id,"待确认","缓存位置中存在未知格式，不能确认可再生成。",qq);
                return current.AsRole("音乐缓存（只读）");
            }
            if(current.Category==Kind.Project)
            {
                if(current.Role is "项目依赖" or "构建产物" or "版本历史" or "工程数据库" or "导出成品" or "代理媒体" or "渲染缓存" or "工程备份")return current;
                if(Exchange.Contains(ext) || Editing.Contains(ext) || Design.Contains(ext) || Solutions.Contains(ext))return current.AsRole("工程文件");
                if(Media.Contains(ext))return current.AsRole("原始素材");
                if(Zip.Contains(ext))return current.AsRole("工程备份");
            }
            return current;
        }
    }
}
