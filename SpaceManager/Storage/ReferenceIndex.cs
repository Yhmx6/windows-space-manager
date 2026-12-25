using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Diagnostics;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        internal const string ReferenceSchema=@"
CREATE TABLE IF NOT EXISTS reference_cache(vol TEXT NOT NULL,k TEXT NOT NULL,path TEXT NOT NULL,
 changed INTEGER NOT NULL,checked INTEGER NOT NULL,doc TEXT NOT NULL, PRIMARY KEY(vol,k)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS by_reference_time ON reference_cache(checked);
CREATE INDEX IF NOT EXISTS by_kind ON decision(g,kind,t);";
        private readonly SemaphoreSlim graphGate=new SemaphoreSlim(1,1);
        private RelationMap latestGraph;
        private sealed class Probe
        {
            internal CatalogEntry File,Subject;
            internal ReferenceDocument Doc;
        }
        private static string GraphKey(Snapshot data)=>string.Join(";",data.Volumes.OrderBy(x=>x.Id,Info.CI)
            .Select(v=>string.Join("|",v.Id,v.Generation,v.Revision,v.Online,v.Root,v.IndexError)))+"|"+data.Saved;

        internal RelationRead Relations(Snapshot data,CatalogEntry focus,CancellationToken ct,bool full=false,bool force=false)
        {
            if(focus==null || focus.Key=="")throw new IOException("没有可核对的文件身份。");
            graphGate.Wait(ct);
            try
            {
                string stamp=GraphKey(data);
                var writes=new List<Probe>();
                RelationRead result;
                using(var db=Read())
                using(var cancellation=db.CancelOn(ct))
                {
                    var v=data.Drive(focus.Volume);
                    var center=ByKey(db,v,focus.Key,focus.Path)??throw new IOException("此对象已离开索引，请重新核对所在磁盘。");
                    if(!center.Offline && !center.MatchesCurrent())throw new IOException("文件身份已变化，请先刷新对应磁盘。");
                    if(force || latestGraph==null || latestGraph.Fingerprint!=stamp || full && !latestGraph.Full ||
                        latestGraph.Limited && !latestGraph.Focused.Contains(center.Identity))
                    {
                        var builder=new ReferenceBuilder(db,data,ct,center,full,force,writes);
                        var graph=builder.Build();
                        graph.Fingerprint=stamp;graph.Full=full;
                        latestGraph=graph;
                    }
                    CatalogEntry Resolve(SavedLocation saved)
                    {
                        var disk=data.Drive(saved.Volume);
                        if(disk==null || disk.IndexError!=null)return null;
                        var entry=ByKey(db,disk,saved.Key,saved.Path);
                        return entry?.Folder==saved.Folder?entry:null;
                    }
                    if(center.Folder && center.Kind==Kind.Project)
                    {
                        var project=v.Breakdown.FirstOrDefault(p=>p.Kind==Kind.Project && p.Owner==center.Owner);
                        if(project!=null)center.Poster=ProjectPoster(db,v,project);
                    }
                    result=latestGraph.Read(center,store,Resolve);
                    foreach(var hit in result.Items)
                    {
                        ct.ThrowIfCancellationRequested();
                        if(hit.Other.Offline || hit.Missing)continue;
                        if(!hit.Other.MatchesCurrent())
                        {
                            // 不把已复用的老路径当成本次可用的文件。
                            hit.Missing=true;
                        }
                    }
                }
                if(writes.Count>0 && !ct.IsCancellationRequested)SaveReferences(writes,ct);
                return result;
            }
            finally{graphGate.Release();}
        }
        private void SaveReferences(List<Probe> writes,CancellationToken ct)
        {
            if(!Monitor.TryEnter(writer))return;
            try
            {
                using var db=Write();
                using var cancel=db.CancelOn(ct);
                db.Begin();
                foreach(var entry in writes)
                {
                    var raw=Info.Json(entry.Doc);
                    if(raw.Length>150000)continue;
                    var f=entry.File;
                    db.Exec("INSERT OR REPLACE INTO reference_cache VALUES($0,$1,$2,$3,$4,$5)",
                        f.Volume,f.Key,f.Path,f.Changed,entry.Doc.ReadAt,raw);
                }
                db.Exec("DELETE FROM reference_cache WHERE checked<$0",DateTime.UtcNow.AddDays(-30).Ticks);
                db.Exec(@"DELETE FROM reference_cache WHERE (vol,k) IN (
SELECT vol,k FROM reference_cache ORDER BY checked DESC LIMIT -1 OFFSET 4096)");
                db.Commit();
            }
            catch(Exception e) when(Discovery.Recoverable(e) || e is Microsoft.Data.Sqlite.SqliteException)
            { /* 索引缓存写不进去时仍允许只读查看。 */ }
            finally{Monitor.Exit(writer);}
        }

        private sealed class ReferenceBuilder
        {
            private readonly IndexSql db;
            private readonly Snapshot data;
            private readonly CancellationToken ct;
            private readonly bool full,force,cache;
            private readonly CatalogEntry focus;
            private readonly List<Probe> writes;
            private readonly RelationMap graph=new RelationMap();
            private readonly Dictionary<string,CatalogEntry> paths=new Dictionary<string,CatalogEntry>(Info.CI);
            private readonly Dictionary<string,List<CatalogEntry>> owners=new Dictionary<string,List<CatalogEntry>>(Info.CI);
            private readonly Dictionary<string,List<CatalogEntry>> documents=new Dictionary<string,List<CatalogEntry>>(Info.CI);
            private readonly Dictionary<string,List<CatalogEntry>> instances=new Dictionary<string,List<CatalogEntry>>(Info.CI);
            private readonly Dictionary<string,List<CatalogEntry>> tools=new Dictionary<string,List<CatalogEntry>>(Info.CI);
            private readonly HashSet<string> visited=new HashSet<string>(Info.CI);
            private readonly List<Probe> records=new List<Probe>();
            private readonly Volume[] volumes;
            private readonly Stopwatch time=Stopwatch.StartNew();
            private int opened,images;
            private long readBytes;
            internal const string FileFilter=@"(lower(substr(e.name,-4)) IN ('.mlt','.obj','.mtl','.xmp','.sln')
 OR lower(substr(e.name,-5)) IN ('.otio','.gltf','.usda','.slnx')
 OR lower(substr(e.name,-7)) IN ('.fcpxml','.csproj','.vbproj','.fsproj','.vcproj')
 OR lower(substr(e.name,-8))='.vcxproj' OR lower(substr(e.name,-9))='.kdenlive'
 OR lower(substr(e.name,-15))='.code-workspace' OR e.name='package.json' COLLATE NOCASE)";
            internal const string ImageFilter=@"(lower(substr(e.name,-4)) IN ('.jpg','.png') OR lower(substr(e.name,-5))='.jpeg')";

            internal ReferenceBuilder(IndexSql db,Snapshot data,CancellationToken ct,CatalogEntry center,bool full,bool force,List<Probe> writes)
            {
                this.db=db;this.data=data;this.ct=ct;focus=center;this.full=full;this.force=force;this.writes=writes;
                volumes=data.Volumes.Where(d=>d.Generation>0 && d.IndexError==null)
                    .GroupBy(d=>d.Id,Info.CI).Select(g=>g.First()).OrderByDescending(d=>d.Id==center.Volume).ThenByDescending(d=>d.Online).ToArray();
                cache=db.Long("SELECT 1 FROM sqlite_master WHERE type='table' AND name='reference_cache'")!=0;
                graph.Focused.Add(focus.Identity);
            }
            private CatalogEntry Indexed(string path,string volume=null)
            {
                if(!Ntfs.IsDrivePath(path) || path.Length<=3)return null;
                var possible=volumes.Where(x=>(volume==null || volume==x.Id) && Ntfs.Under(path,x.IndexRoot)).ToList();
                // 盘符复用时，不能从引用的字符串推定应由其中哪一块盘接管。
                if(possible.Count!=1)return null;
                var v=possible[0];
                string key=v.Id+"|"+path;
                if(!paths.TryGetValue(key,out var result))paths[key]=result=AtPath(db,v,path);
                return result;
            }
            private static void Record(Dictionary<string,List<CatalogEntry>> map,string id,CatalogEntry entry)
            {
                if(id=="" || entry==null)return;
                if(!map.TryGetValue(id,out var rows))map.Add(id,rows=new List<CatalogEntry>());
                if(!rows.Any(x=>x.Identity==entry.Identity))rows.Add(entry);
            }
            private CatalogEntry Project(CatalogEntry file)
            {
                if(file==null || file.Kind!=Kind.Project || file.Folder || !owners.TryGetValue(file.Owner,out var items))return file;
                return items.FirstOrDefault(x=>x.Folder && x.Volume==file.Volume && Ntfs.Under(file.Path,x.Path))??file;
            }
            private void Roots()
            {
                var associations=new List<(CatalogEntry Source,string To,string Reason,long At)>();
                foreach(var v in volumes)
                {
                    ct.ThrowIfCancellationRequested();
                    Active(db,v);
                    foreach(var part in v.Breakdown.Where(p=>p.Kind is Kind.Project or Kind.App or Kind.Game)
                        .OrderByDescending(x=>x.Owner==focus.Owner))
                    {
                        ct.ThrowIfCancellationRequested();
                        if(owners.Count>6000){graph.Limited=true;break;}
                        string[] places;
                        if(part.Path!="")places=new[]{part.Path};
                        else
                        {
                            var expanded=new List<string>();
                            db.Read(@"SELECT DISTINCT d.origin FROM decision d JOIN roll r ON r.g=d.g AND r.n=1 AND r.t=d.t
WHERE d.g=$0 AND d.owner=$1 AND d.kind=$2 AND d.origin<>'' LIMIT 64",r=>expanded.Add(r.GetString(0)),v.Generation,part.Owner,part.Kind);
                            places=expanded.ToArray();
                        }
                        foreach(var path in places)
                        {
                            var entry=Indexed(path,v.Id);
                            if(entry==null)continue;
                            if(part.Kind==Kind.Project && entry.Folder && (entry.Identity==focus.Identity || owners.Count<24))
                                entry.Poster=ProjectPoster(db,v,part);
                            Record(owners,part.Owner,entry);
                            if(part.Kind==Kind.App && (part.Role=="应用本体" || data.Get(part.Owner)!=null))
                                Record(tools,part.Title,entry);
                            foreach(var other in (part.Association??"").Split('|').Where(x=>x!="" && x!=part.Owner))
                                associations.Add((entry,other,part.Reason,v.SweepTime));
                        }
                    }
                }
                foreach(var bucket in owners.Values.Where(x=>x.Count>1))
                {
                    var main=bucket.OrderByDescending(x=>x.Role is "应用本体" or "游戏本体").ThenByDescending(x=>x.Bytes).First();
                    foreach(var item in bucket.Where(x=>x!=main))
                    {
                        string role=item.Kind==Kind.Project?"工程成员":"程序归属";
                        graph.Connect(main,item,role,"主归属标识一致 · "+item.Role+"。"+item.Reason,
                            item.Path,data.Drive(item.Volume).SweepTime);
                    }
                }
                foreach(var item in associations)
                {
                    if(!owners.TryGetValue(item.To,out var list))continue;
                    var target=list.OrderByDescending(x=>x.Role is "游戏本体" or "应用本体").First();
                    graph.Connect(item.Source,target,"归属线索",item.Reason,item.Source.Path,item.At,
                        !item.Reason.Contains("人工"));
                }
            }
            private CatalogEntry Sidecar(CatalogEntry source)
            {
                string direct=Path.ChangeExtension(source.Path,null);
                var exact=Indexed(direct,source.Volume);
                if(exact!=null && !exact.Folder && exact.Kind is not (Kind.System or Kind.App or Kind.Game))return exact;
                var disk=data.Drive(source.Volume);
                var parent=FindFolder(db,disk.Generation,Path.GetDirectoryName(source.Path));
                if(parent==null)return null;
                string prefix=Path.GetFileName(direct)+".";
                var candidates=new List<CatalogEntry>();
                db.Read("SELECT "+CatalogColumns+" FROM entry e INDEXED BY by_parent "+CatalogJoins+@"
WHERE e.g=$0 AND e.p=$1 AND e.folder=0 AND e.skip IS NULL AND e.k<>'' AND e.k<>$2
AND substr(e.name,1,length($3))=$3 COLLATE NOCASE AND d.kind IN ('媒体','项目','文档') LIMIT 3",
                    r=>candidates.Add(ReadEntry(r,disk)),disk.Generation,parent.Id,source.Key,prefix);
                return candidates.Count==1?candidates[0]:null;
            }
            private ReferenceDocument Load(CatalogEntry file)
            {
                if(cache && (!force || file.Offline))
                {
                    var value=db.Text(@"SELECT doc FROM reference_cache
WHERE vol=$0 AND k=$1 AND path=$2 AND changed=$3 AND checked>=$4",
                        file.Volume,file.Key,file.Path,file.Changed,DateTime.UtcNow.AddDays(-30).Ticks);
                    if(value!="" && value.Length<=150000)
                    {
                        try
                        {
                            var doc=Info.Read<ReferenceDocument>(value);
                            if(doc?.Version=="4" && doc.References!=null && doc.Tools!=null)return doc;
                        }
                        catch(Exception){ /* 放弃不可用的可重建缓存 */ }
                    }
                }
                if(file.Offline)return null;
                if(opened>=(full?2400:600) || readBytes+ReferenceReader.MaxRead(file)>(full?112L:24L)*1024*1024)
                {graph.Limited=true;return null;}
                if(ReferenceReader.Photo(file.Type) && ++images>(full?360:60)){graph.Limited=true;return null;}
                opened++;readBytes+=ReferenceReader.MaxRead(file);
                var result=ReferenceReader.Read(file);
                if(result!=null && (!ReferenceReader.Photo(file.Type) || result.Note==""))
                    writes.Add(new Probe{File=file,Doc=result});
                return result;
            }
            private void Inspect(CatalogEntry file)
            {
                ct.ThrowIfCancellationRequested();
                if(!ReferenceReader.Eligible(file) || !visited.Add(file.Identity))return;
                try
                {
                    var parsed=Load(file);
                    if(parsed==null){graph.Skipped++;return;}
                    graph.Sources++;
                    if(parsed.Truncated)graph.Limited=true;
                    if(parsed.Note!="")
                    {
                        if(!ReferenceReader.Photo(file.Type))graph.Skipped++;
                        graph.Notices[file.Identity]=parsed.Note;return;
                    }
                    bool image=ReferenceReader.Photo(file.Type),sidecar=file.Type=="XMP";
                    var subject=sidecar?Sidecar(file):image?file:Project(file);
                    if(subject==null){graph.Skipped++;graph.Miss(file,"XMP 旁车文件没有唯一可核对的原件。");return;}
                    graph.Focused.Add(subject.Identity);
                    Record(documents,parsed.Document,subject);
                    Record(instances,parsed.Instance,subject);
                    records.Add(new Probe{File=file,Subject=subject,Doc=parsed});
                }
                catch(Exception e) when(Discovery.Recoverable(e) || e is InvalidDataException or System.Xml.XmlException)
                {graph.Skipped++;graph.Notices[file.Identity]="文件当前无法读取或正在变化";}
            }
            private void Gather(Volume volume,bool photos,int limit)
            {
                // 先由索引筛出候选，再做有界的本地读取。旧版索引不必重新扫描磁盘。
                var rows=new List<CatalogEntry>();
                bool marked=db.Text("SELECT marker FROM entry WHERE g=$0 AND n=1",volume.Generation)=="ref:root3";
                string filter=marked?"e.marker IS NOT NULL AND e.marker='"+(photos?"ref:photo":"ref:doc")+"'":photos?ImageFilter:FileFilter;
                string hint=marked?" INDEXED BY markers ":" ";
                db.Read("SELECT "+CatalogColumns+" FROM entry e "+hint+CatalogJoins+@"
WHERE e.g=$0 AND e.folder=0 AND e.skip IS NULL AND e.k<>'' AND e.logical>0
AND "+filter+@" AND d.kind NOT IN ('应用','游戏','系统','共享占用')
ORDER BY e.n LIMIT $1",r=>rows.Add(ReadEntry(r,volume)),volume.Generation,limit+1);
                if(rows.Count>limit)graph.Limited=true;
                foreach(var item in rows.Take(limit))
                {
                    if(time.ElapsedMilliseconds>(full?40000:11000)){graph.Limited=true;break;}
                    Inspect(item);
                }
            }
            private void Preferred()
            {
                Inspect(focus);
                var v=data.Drive(focus.Volume);
                if(focus.Folder)
                {
                    var folder=FindFolder(db,v.Generation,focus.Path);
                    if(folder==null)return;
                    var direct=new List<CatalogEntry>();
                    db.Read("SELECT "+CatalogColumns+" FROM entry e INDEXED BY by_parent "+CatalogJoins+@"
WHERE e.g=$0 AND e.p=$1 AND e.folder=0 AND e.skip IS NULL AND e.k<>'' AND "+FileFilter+" LIMIT 128",
                        r=>direct.Add(ReadEntry(r,v)),v.Generation,folder.Id);
                    foreach(var file in direct)Inspect(file);
                }
                else if(focus.Type!="XMP")
                {
                    foreach(var p in new[]{focus.Path+".xmp",Path.ChangeExtension(focus.Path,".xmp")})
                    {
                        var metadata=Indexed(p,focus.Volume);if(metadata!=null)Inspect(metadata);
                    }
                }
            }
            private void Connect(Probe p,CatalogEntry target,string kind,string proof,bool tentative)
            {
                if(target==null)return;
                string note=proof;
                if(p.File.Offline || target.Offline)note+="\n磁盘离线，依据来自上次本机记录。";
                graph.Connect(p.Subject,target,kind,note,p.File.Path,p.Doc.ReadAt,tentative);
                // 选中工程描述文件本身时也能查看来源。反向投影保留工程根，避免同一个工程出现两遍。
                if(!p.Subject.Folder || p.File.Identity==p.Subject.Identity || p.File.Identity==target.Identity)return;
                graph.Forward(p.File,target,kind,note,p.File.Path,p.Doc.ReadAt,tentative);
            }
            private void Trace(Probe p,ReferenceHint hint)
            {
                var byPath=hint.Path==""?null:Indexed(hint.Path);
                List<CatalogEntry> byId=null;
                if(hint.Instance!="")instances.TryGetValue(hint.Instance,out byId);
                if(byId==null && hint.Document!="")documents.TryGetValue(hint.Document,out byId);
                if(byPath!=null)
                {
                    bool conflict=byId!=null && !byId.Any(x=>x.Identity==byPath.Identity);
                    string evidence=hint.Field+" 明确记录了此路径。";
                    if(conflict)evidence+=" 记录中的标识与路径不一致，请手动核实。";
                    if(!byPath.Folder && byPath.Kind==Kind.Project &&
                        (byPath.Role=="工程文件" || ReferenceReader.Supported(byPath) && !ReferenceReader.Photo(byPath.Type)))
                    {
                        var main=Project(byPath);
                        if(main!=byPath)evidence+=" 工程文件为 "+byPath.Name+"。";
                        byPath=main;
                    }
                    Connect(p,byPath,hint.Type,evidence,conflict);
                    if(!conflict)return;
                }
                if(byId==null)
                {
                    string what=hint.Path==""?"没有匹配的来源标识":Path.GetFileName(hint.Path)+" 未在对应位置找到";
                    graph.Miss(p.Subject,hint.Field+" · "+what);return;
                }
                bool many=byId.Count>1 || byPath!=null;
                foreach(var other in byId.Take(12))
                {
                    string basis=hint.Field+" 与"+(hint.Instance!=""?"版本记录":"文档标识")+"对应。";
                    if(many)basis+=" 有多个可能的来源，需要核实。";
                    Connect(p,other,hint.Type,basis,many);
                }
                if(byId.Count>12)graph.Limited=true;
            }
            private void AssociateTools(Probe probe)
            {
                foreach(string tool in probe.Doc.Tools)
                {
                    if(!tools.TryGetValue(tool,out var matches))continue;
                    var owners=matches.GroupBy(m=>m.Owner,Info.CI).ToArray();
                    if(owners.Length!=1){graph.Miss(probe.Subject,"工具名称对应多个程序，无法确定归属。");continue;}
                    var target=matches.OrderByDescending(x=>x.Role=="应用本体").ThenByDescending(x=>x.Bytes).First();
                    Connect(probe,target,"创建工具","XMP 的创建或编辑工具记录为“"+tool+"”。仅连接作品与工具，不推断作品属于同一批。",false);
                }
            }
            private void Context()
            {
                if(!focus.Folder && owners.TryGetValue(focus.Owner,out var folders))
                {
                    var ancestor=folders.Where(f=>f.Volume==focus.Volume && f.Folder && Ntfs.Under(focus.Path,f.Path))
                        .OrderByDescending(x=>x.Path.Length).FirstOrDefault();
                    if(ancestor!=null)
                        graph.Connect(ancestor,focus,focus.Kind==Kind.Project?"工程成员":"程序归属",
                            "本地核算记录 · "+focus.Role+"。"+focus.Reason,focus.Path,data.Drive(focus.Volume).SweepTime);
                }
                // 只连接已核实的真实主归属，不按名称、扩展名或时间猜测其他文件。
                foreach(var v in volumes)
                foreach(var target in v.Breakdown.Where(x=>x.Association!="" && x.Path!="" &&
                    x.Kind is Kind.Media or Kind.Project or Kind.Shared))
                {
                    if(target.Association==null)continue;
                    foreach(string id in target.Association.Split('|'))
                    {
                        if(id=="" || !owners.TryGetValue(id,out var partners))continue;
                        var self=Indexed(target.Path,v.Id);
                        if(self==null)continue;
                        var program=partners.OrderByDescending(x=>x.Role is "游戏本体" or "应用本体").First();
                        graph.Connect(self,program,target.Kind==Kind.Shared?"共享位置":"归属线索",target.Reason,
                            target.Path,v.SweepTime,!target.Reason.Contains("人工"));
                    }
                }
            }
            internal RelationMap Build()
            {
                Roots();
                Preferred();
                foreach(var v in volumes)Gather(v,false,full?3200:900);
                foreach(var v in volumes)Gather(v,true,full?1024:192);
                int seen=0;
                foreach(var probe in records)
                {
                    ct.ThrowIfCancellationRequested();
                    foreach(var link in probe.Doc.References)
                    {
                        ct.ThrowIfCancellationRequested();
                        if(++seen>18000){graph.Limited=true;break;}
                        Trace(probe,link);
                    }
                    AssociateTools(probe);
                    if(seen>18000)break;
                }
                Context();
                return graph;
            }
        }
    }
}
