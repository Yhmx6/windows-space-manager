using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace SpaceManager
{
    internal static class PortableFiles
    {
        // 识别 PortableApps.com 目录结构。只开放受控复制，不把自述清单视为运行许可。
        internal static bool IsCandidate(string root,out string note)
        {
            note="";
            if(!Ntfs.SafeParents(root,out _) || !Directory.Exists(root))return false;
            string descriptor=Path.Combine(root,@"App\AppInfo\appinfo.ini");
            if(!Ntfs.SafeParents(descriptor,out _) || !File.Exists(descriptor))return false;
            using var handle=Ntfs.Open(descriptor,Ntfs.ReadData|Ntfs.ReadAttributes,Ntfs.ShareRead);
            var fact=Ntfs.Fact(handle,descriptor);
            if(fact.Size is <15 or >65536 || fact.Links!=1 || fact.Folder || !Ntfs.Same(Ntfs.FinalName(handle),descriptor))
                throw new IOException("便携应用清单不符合要求。");
            using var stream=new StreamReader(new FileStream(handle,FileAccess.Read),Encoding.UTF8,true);
            string group="",type="",id="",start="";
            var seen=new HashSet<string>(Info.CI);
            while(stream.ReadLine() is string raw)
            {
                var line=raw.Trim();
                if(line.StartsWith("[") && line.EndsWith("]")){group=line.Trim('[',']');continue;}
                int eq=line.IndexOf('=');
                if(eq<=0 || line.StartsWith(";"))continue;
                string key=group+"/"+line.Substring(0,eq).Trim(),value=line.Substring(eq+1).Trim();
                if(!seen.Add(key))throw new IOException("便携清单存在重复字段。");
                if(Kind.Is(key,"Format/Type"))type=value;
                if(Kind.Is(key,"Details/AppID"))id=value;
                if(Kind.Is(key,"Control/Start"))start=value;
            }
            if(!Kind.Is(type,"PortableApps.comFormat") || id.Length is <4 or >100 ||
                !id.All(c=>char.IsLetterOrDigit(c) || c is '_' or '-') ||
                !Kind.Is(start,id+".exe") || !start.EndsWith("Portable.exe",StringComparison.OrdinalIgnoreCase))
                throw new IOException("便携程序的格式标记或主程序无法核实。");
            string entry=Path.Combine(root,start);
            if(!Ntfs.SafeParents(entry,out _) || !File.Exists(entry) || !LocalProgram.IsMainExecutable(entry))
                throw new IOException("缺少可核实的便携入口。");
            note="已匹配 PortableApps.com 目录与入口";
            return true;
        }
        internal static void NotRunning(PlanItem item,CancellationToken token)
        {
            var paths=item.Files.Where(x=>!x.Folder && x.Relative.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                .Select(x=>x.Original(item.Source)).ToArray();
            if(paths.Length is 0 or >64)throw new IOException("程序入口过多或缺失，请保留原目录。");
            foreach(var path in paths)
            {
                token.ThrowIfCancellationRequested();
                var list=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path));
                try
                {
                    foreach(var process in list)
                    {
                        string actual;
                        try{actual=process.MainModule?.FileName;}
                        catch{throw new IOException("无法排除同名运行进程，请先退出便携程序。");}
                        if(string.IsNullOrEmpty(actual) || Ntfs.Same(actual,path) || Ntfs.Under(actual,item.Source))
                            throw new IOException("便携程序正在运行，请退出后重试。");
                    }
                }
                finally{foreach(var process in list)process.Dispose();}
            }
        }
    }

    internal sealed partial class FileIndex
    {
        internal (int Incoming,string Example,bool Limited) Incoming(Snapshot data,CatalogEntry entry,IEnumerable<ManifestFile> input,CancellationToken token)
        {
            var graph=latestGraph;
            if(graph==null || !graph.Full || graph.Fingerprint!=GraphKey(data))
            {
                Relations(data,entry,token,true);
                graph=latestGraph;
            }
            var sources=new HashSet<string>(Info.CI);string example="";
            foreach(var file in input)
            {
                token.ThrowIfCancellationRequested();
                foreach(var edge in graph.Linked(entry.Volume+"|"+file.Key))
                {
                    if(!edge.Incoming || edge.Type is "程序归属" or "工程成员" or "归属线索" ||
                        Ntfs.Inside(edge.Other.Path,entry.Path))continue;
                    sources.Add(edge.Other.Identity);
                    if(example=="")example=edge.Other.Name;
                }
            }
            return(sources.Count,example,graph.Limited);
        }
    }
    internal sealed partial class Transfers
    {
        private FileIndex evidence;
        private static readonly HashSet<string> ProjectFiles=new HashSet<string>(
            (".blend .blend1 .max .ma .mb .c4d .sldasm .sldprt .skp .rvt .3dm .hip .gltf .glb .mtl .obj .usd .usda .usdc .abc .3ds "+
            ".drp .dra .prproj .aep .veg .fcpxml .kdenlive .mlt .otio .osp .edl .psd .psb .ai .indd .afdesign .cdr .fig "+
            ".sln .slnx .csproj .fsproj .vbproj .vcxproj .uproject .godot .code-workspace .xcodeproj").Split(' '),Info.CI);
        private static readonly HashSet<string> Builds=new HashSet<string>(
            "package.json pyproject.toml setup.py Cargo.toml go.mod pom.xml CMakeLists.txt build.gradle tsconfig.json".Split(' '),Info.CI);

        private static string AuditProject(PlanItem item,CancellationToken token)
        {
            var files=item.Files.Where(x=>!x.Folder).Select(d=>(file:d,path:d.Original(item.Source))).ToArray();
            var docs=files.Where(x=>ProjectFiles.Contains(Path.GetExtension(x.path)) || Builds.Contains(Path.GetFileName(x.path))).ToArray();
            bool repository=item.Files.Any(x=>x.Folder && Kind.Is(Path.GetFileName(x.Relative),".git"));
            if(docs.Length==0 && !repository)return "";
            item.Project=true;
            if(!item.Folder)return "单独的工程文件可能引用外部资源，请保留原件或复制。";
            if(repository || docs.Length is 0 or >64)return "工程含版本库、缺少完整引用清单或工程数量超出核对范围。";
            var inside=new HashSet<string>(files.Select(t=>t.path),Info.CI);
            int count=0;long total=0;
            foreach(var pair in docs)
            {
                token.ThrowIfCancellationRequested();
                string ext=Path.GetExtension(pair.path).ToLowerInvariant();
                if(ext is not (".gltf" or ".obj" or ".mtl"))
                    return "项目可能包含外部依赖，当前仅自动核验带本地相对资源的 glTF、OBJ 和 MTL 工程。";
                total+=pair.file.Size;
                if(total>16L*1024*1024)return "待核实的工程描述总量超过 16 MiB。";
                var file=new CatalogEntry{Path=pair.path,Key=pair.file.Key,Volume=item.SourceVolume,
                    Logical=pair.file.Size,Changed=pair.file.Changed,Flags=pair.file.Flags};
                var doc=ReferenceReader.Read(file);
                if(doc==null || doc.Note!="" || doc.Incomplete || doc.Truncated || doc.References.Count==0)
                    return "描述文件或第三方扩展不能完整解析，保留原工程。";
                foreach(var hint in doc.References)
                {
                    if(hint.Absolute)return "工程使用绝对路径，移动后可能失效。";
                    if(hint.Path=="" || !Ntfs.Under(hint.Path,item.Source) || !inside.Contains(hint.Path))
                        return "工程引用了目录外或未找到的素材。";
                    count++;
                }
            }
            item.Impact="已在所选目录内核对 "+count+" 条相对资源引用。程序不会改写工程内容。";
            return "";
        }
        private void AssessDependencies(PlanItem item,WorkPlan plan,CancellationToken token)
        {
            if(item.PortableCopy){PortableFiles.NotRunning(item,token);return;}
            string caution=AuditProject(item,token);
            if(caution!="")
            {
                item.Impact=caution;
                if(plan.Type==WorkType.Move){item.ReviewOnly=true;throw new IOException("暂不支持直接移动，请使用复制或原位合集。");}
            }
            if(plan.Type!=WorkType.Move)return;
            var disk=policy.Catalog?.Drive(item.SourceVolume);
            if(disk==null || disk.Generation==0 || disk.IndexError!=null)
            {
                if(item.Project){item.ReviewOnly=true;throw new IOException("该盘还没有可核对的工程索引。请先扫描，或只复制。");}
                if(item.Impact=="")item.Impact="没有完整的磁盘索引，外部引用未知。";
                return;
            }
            evidence??=new FileIndex(store);
            try
            {
                var source=evidence.AtPath(disk,item.Source);
                if(source==null || source.Key!=item.Files[0].Key)
                {
                    if(item.Project){item.ReviewOnly=true;throw new IOException("工程位置与索引不一致，请重新扫描。");}
                    item.Impact="索引尚未覆盖此位置，外部引用未知。";return;
                }
                if(source.Kind is Kind.App or Kind.Game or Kind.System or Kind.Shared)
                    throw new IOException("来源属于程序、游戏、系统或共享位置，不能按普通资料搬家。");
                var risk=evidence.Incoming(policy.Catalog,source,item.Files,token);
                if(risk.Incoming>0)
                {
                    item.Impact="另有 "+risk.Incoming+" 个对象引用所选内容，例如“"+risk.Example+"”。移动后原路径会失效。";
                    if(item.Project || source.Kind==Kind.Project)
                    {
                        item.ReviewOnly=true;throw new IOException("项目或素材仍有外部引用，请先复制或加入合集。");
                    }
                }
                else if(risk.Limited)
                {
                    item.Impact+=" 关联核对范围有限，仍可能存在外部引用。";
                    if(item.Project){item.ReviewOnly=true;throw new IOException("未能完整核对工程引用，只支持复制或加入合集。");}
                }
                if(!item.Project && source.Kind==Kind.Project)
                {
                    item.Impact+=" 原件属于工程“"+source.Title+"”，单独移动可能使工程无法打开。";
                    item.ReviewOnly=true;throw new IOException("请按完整工程核对，或只复制当前成员。");
                }
            }
            catch(Microsoft.Data.Sqlite.SqliteException){throw new IOException("本机索引暂时无法读取，移动已暂停。");}
        }

        private static void ReviewBeforeTransfer(PlanItem item,WorkPlan plan,CancellationToken token)
        {
            if(item.PortableCopy)
            {
                if(plan.Type!=WorkType.Copy || !PortableFiles.IsCandidate(item.Source,out _))throw new IOException("便携程序清单已经变化。");
                PortableFiles.NotRunning(item,token);
            }
            if(item.Project && plan.Type==WorkType.Move)
            {
                // 再读直接引用，避免依赖检查和提交之间的更改被忽略。
                string reason=AuditProject(item,token);
                if(reason!="")throw new IOException(reason);
                foreach(var m in item.Files.Where(x=>!x.Folder))
                {
                    token.ThrowIfCancellationRequested();
                    using var exclusive=Ntfs.Open(m.Original(item.Source),Ntfs.ReadData,0);
                    if(Ntfs.Fact(exclusive,m.Original(item.Source)).TagKey!=m.Key)throw new IOException("项目文件已被替换。");
                }
            }
        }
    }
}
