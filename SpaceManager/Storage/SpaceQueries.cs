using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Security.Cryptography;

namespace SpaceManager
{
    internal sealed class InsightItem
    {
        internal string Volume,Key,Path,Owner,Title,Role,Category,Group,Reason;
        internal long Size,Logical,Changed;
        internal bool IsFolder,Protected,Kept;
        internal string Name=>System.IO.Path.GetFileName(Path);
        internal AnalysisRow AsRow()=>new AnalysisRow{Key=Key,Path=Path,Volume=Volume,Name=Name,Owner=Owner,
            Category=Category,Role=Role,Bytes=Size,Logical=Logical,Directory=IsFolder,Blocked=Protected||Kept};
    }
    internal sealed class InsightResult
    {
        internal List<InsightItem> Items=new List<InsightItem>();
        internal int Skipped,SelectedVolumes,Included,Compared,Sets;
        internal long CheckedBytes;
        internal bool Limited;
        internal readonly List<string> Notes=new List<string>();
    }

    internal sealed partial class FileIndex
    {
        private const string TopFiles=@"SELECT e.k,e.name,e.bytes,e.logical,e.changed,e.links,p.dir,d.kind,d.owner,d.title,d.role,d.why
FROM entry e {0}
CROSS JOIN entry p ON p.g=e.g AND p.n=e.p
CROSS JOIN decision d ON d.t=e.bill AND d.g=e.g
WHERE e.g=$0 AND e.folder=0 AND e.skip IS NULL AND e.bill>0 AND e.bytes>=$1
AND p.skip IS NULL AND e.k<>'' {1}
ORDER BY e.bytes DESC,e.n LIMIT $2";
        private const string TopFolders=@"SELECT e.k,e.dir,sum(r.bytes) amount,sum(r.logical),e.changed,
CASE WHEN count(DISTINCT d.kind)=1 THEN min(d.kind) ELSE '' END,
CASE WHEN count(DISTINCT d.owner)=1 THEN min(d.owner) ELSE '' END,
CASE WHEN count(DISTINCT d.title)=1 THEN min(d.title) ELSE '' END,
CASE WHEN count(DISTINCT d.role)=1 THEN min(d.role) ELSE '多类用途' END,
count(DISTINCT d.kind)
FROM entry e INDEXED BY by_level
CROSS JOIN roll r ON r.g=e.g AND r.n=e.n
CROSS JOIN decision d ON d.t=r.t AND d.g=e.g
WHERE e.g=$0 AND e.folder=1 AND e.n<>1 AND e.skip IS NULL AND e.k<>'' {0}
GROUP BY e.n HAVING amount>=$1 ORDER BY amount DESC,e.n LIMIT $2";
        private const string ArchiveFilter=@" AND (d.kind IN ('下载与安装包','备份与归档') OR lower(e.name) GLOB '*.zip'
 OR lower(e.name) GLOB '*.rar' OR lower(e.name) GLOB '*.7z' OR lower(e.name) GLOB '*.iso' OR lower(e.name) GLOB '*.msi'
 OR lower(e.name) GLOB '*.msix' OR lower(e.name) GLOB '*.cab' OR lower(e.name) GLOB '*.tar*'
 OR lower(e.name) GLOB '*setup*.exe' OR lower(e.name) GLOB '*install*.exe' OR e.name GLOB '*安装*.exe')";
        private static bool Archive(InsightItem x)
        {
            var ext=Path.GetExtension(x.Name).ToLowerInvariant();
            if(ext is ".zip" or ".rar" or ".7z" or ".iso" or ".msi" or ".msix" or ".cab" or ".tar" or ".gz" or ".xz" or ".bz2" or ".tgz")return true;
            return ext==".exe" && (x.Category==Kind.Downloads || x.Name.Contains("安装") ||
                x.Name.IndexOf("setup",StringComparison.OrdinalIgnoreCase)>=0 || x.Name.IndexOf("install",StringComparison.OrdinalIgnoreCase)>=0);
        }

        // 分析页查询只用当前发布代。先排索引，再逐项做身份核对；任何命令仍须走原有目录和移动预检。
        internal InsightResult Insights(Snapshot data,string scope,string mode,long minimum,CancellationToken ct)
        {
            if(minimum<0)throw new ArgumentOutOfRangeException(nameof(minimum));
            var result=new InsightResult();
            var tags=store.FileTags();
            var policy=new FilePolicy(data,store.DirectoryPath);
            var selected=DriveData.Online(data).Where(d=>scope==VolumeScreen.EveryDisk||scope==d.Id).ToArray();
            result.SelectedVolumes=selected.Length;
            bool folder=mode is "folders" or "pending" or "projects";
            int cap=mode=="duplicates"?3000:mode=="move"?1000:500;
            foreach(var disk in selected)
            {
                ct.ThrowIfCancellationRequested();
                if(!disk.Supported || disk.Generation<=0 || disk.IndexError!=null || !Exists)
                {result.Notes.Add(disk.Name+" "+(!disk.Supported?"不支持索引":"尚需扫描"));continue;}
                if((mode=="move"||mode=="duplicates")&&!disk.CanChange)
                {result.Notes.Add(disk.Name+" 移动设备已跳过");continue;}
                try
                {
                    var past=mode=="former"?SpacePoints(disk,ct):null;
                    using var sql=Read();
                    using var cancellation=sql.CancelOn(ct);
                    long g=Active(sql,disk);
                    var entries=new List<InsightItem>();
                    if(mode=="former")
                    {
                        var products=new HashSet<string>(data.Apps.Where(a=>!string.IsNullOrEmpty(a.Id)).Select(a=>Info.Id(a.Id)),Info.CI);
                        var known=new HashSet<string>(Info.CI);
                        foreach(var point in past.Where(p=>Ntfs.Same(p.Root,disk.IndexRoot)&&p.Installs!=null))
                        foreach(var prior in point.Installs)
                        {
                            ct.ThrowIfCancellationRequested();
                            if(prior==null||string.IsNullOrEmpty(prior.Key)||products.Contains(prior.Product)||!known.Add(prior.Key))continue;
                            sql.Read(@"SELECT e.dir,e.changed,sum(r.bytes),sum(r.logical)
FROM entry e INDEXED BY by_identity CROSS JOIN roll r ON e.g=r.g AND e.n=r.n
CROSS JOIN decision d ON d.g=r.g AND d.t=r.t
WHERE e.g=$0 AND e.k=$1 AND e.k<>'' AND e.folder=1 AND e.skip IS NULL
GROUP BY e.n HAVING sum(r.bytes)>=$2 AND max(d.kind IN ('应用','游戏','共享占用','系统'))=0",r=>
                            {
                                string path=r.GetString(0);
                                if(LocalClassifier.IsPrivateData(path) || data.Apps.Any(a=>a.Roots.Any(root=>!root.Historical && Ntfs.Inside(path,root.Path))))return;
                                entries.Add(new InsightItem{Volume=disk.Id,Path=path,Key=prior.Key,IsFolder=true,Size=r.GetInt64(2),
                                    Logical=r.GetInt64(3),Changed=r.GetInt64(1),Owner="",Title=prior.Label,Role="原登记已变化",
                                    Category=Kind.Pending,Protected=true,Reason="上次匹配 "+point+"。同一目录仍有文件，当前登记未匹配。版本升级、便携化或登记变更也可能造成这个结果。"});
                            },g,prior.Key,minimum);
                        }
                        entries=entries.OrderByDescending(t=>t.Size).ToList();
                        if(!past.Any(p=>p.Installs?.Count>0))result.Notes.Add(disk.Name+" 暂无既往安装目录的可靠身份记录");
                    }
                    else if(folder)
                    {
                        var filter=mode=="projects"?" AND d.kind='项目'":mode=="pending"?" AND d.kind='待确认'":"";
                        sql.Read(string.Format(TopFolders,filter),r=>
                        {
                            var record=new InsightItem{IsFolder=true,Volume=disk.Id,Key=r.GetString(0),Path=r.GetString(1),Size=r.GetInt64(2),
                                Logical=r.GetInt64(3),Changed=r.GetInt64(4),Category=r.GetString(5),Owner=r.GetString(6),
                                Title=r.GetString(7),Role=r.GetString(8),Reason=r.GetInt32(9)+" 类归属"};
                            entries.Add(record);
                        },g,minimum,cap+1);
                    }
                    else
                    {
                        bool indexed=minimum>=LargeMinimum && sql.Long("SELECT 1 FROM sqlite_master WHERE name='by_large' AND type='index'")!=0;
                        string filter=mode=="archives"?ArchiveFilter:mode is "move" or "duplicates"?
                            " AND e.links=1 AND d.kind IN ('文档','媒体','项目','备份与归档','下载与安装包')":"";
                        if(indexed)filter+=" AND e.bytes>=104857600";
                        var query=string.Format(TopFiles,indexed?"INDEXED BY by_large":"",filter);
                        sql.Read(query,r=>
                        {
                            var item=new InsightItem{Volume=disk.Id,Key=r.GetString(0),Path=Ntfs.Combine(r.GetString(6),r.GetString(1)),
                                Size=r.GetInt64(2),Logical=r.GetInt64(3),Changed=r.GetInt64(4),Protected=r.GetInt64(5)!=1,
                                Category=r.GetString(7),Owner=r.GetString(8),Title=r.GetString(9),Role=r.GetString(10),Reason=r.GetString(11)};
                            entries.Add(item);
                        },g,minimum,cap+1);
                    }
                    result.Included++;
                    result.Limited|=entries.Count>cap;
                    foreach(var item in entries.Take(cap))
                    {
                        ct.ThrowIfCancellationRequested();
                        if(string.IsNullOrEmpty(item.Path)||!Ntfs.Inside(item.Path,disk.IndexRoot) || mode=="archives" && !Archive(item))continue;
                        item.Protected|=policy.ProtectedReason(item.Path)!="" || LocalClassifier.IsPrivateData(item.Path) ||
                            item.Category is Kind.System or Kind.Game or Kind.App or Kind.Shared;
                        item.Kept=tags.TryGetValue(item.Key,out string labels)&&Transfers.IsKept(labels);
                        if(mode is "move" or "duplicates")
                        {
                            if(item.Protected || item.Kept || !MapSelection.Ordinary(item.Category))
                            {result.Skipped++;continue;}
                            if(mode=="move")
                            {
                                try
                                {
                                    policy.Guard(item.Path);
                                    var fact=Ntfs.Fact(item.Path);
                                    if(fact.TagKey!=item.Key||fact.Changed!=item.Changed || fact.Allocated!=item.Size || fact.Folder)
                                        throw new IOException("文件已变化");
                                    FilePolicy.Inspect(item.Path,fact,true);
                                }
                                catch(Exception ex) when(Discovery.Recoverable(ex)){result.Skipped++;continue;}
                            }
                        }
                        result.Items.Add(item);
                    }
                }
                catch(Exception ex) when(Discovery.Recoverable(ex)||ex is Microsoft.Data.Sqlite.SqliteException)
                {ct.ThrowIfCancellationRequested();result.Notes.Add(disk.Name+" "+Info.ShortError(ex));}
            }
            result.Items=result.Items.OrderByDescending(x=>x.Size).ThenBy(x=>x.Path,Info.CI).ToList();
            return result;
        }
        internal InsightResult ResolveDuplicates(Snapshot snap,InsightResult candidates,CancellationToken ct,IProgress<ProgressInfo> progress=null)
        {
            var policy=new FilePolicy(snap,store.DirectoryPath);
            var result=new InsightResult{Limited=candidates.Limited,Skipped=candidates.Skipped,Included=candidates.Included,SelectedVolumes=candidates.SelectedVolumes};
            result.Notes.AddRange(candidates.Notes);
            var groups=candidates.Items.Where(x=>!x.Protected && !x.Kept && !x.IsFolder && x.Logical>0 && MapSelection.Ordinary(x.Category))
                .GroupBy(x=>x.Key,Info.CI).Select(g=>g.First()).GroupBy(x=>x.Logical).Where(g=>g.Count()>1).ToList();
            var tags=store.FileTags();
            long total=groups.Sum(g=>(long)g.Count());long position=0;
            foreach(var group in groups)
            {
                var matches=new Dictionary<string,List<InsightItem>>();
                foreach(var x in group)
                {
                    ct.ThrowIfCancellationRequested();position++;
                    if(tags.TryGetValue(x.Key,out string labels) && Transfers.IsKept(labels) || LocalClassifier.IsPrivateData(x.Path))
                    {result.Skipped++;continue;}
                    try
                    {
                        policy.Guard(x.Path);
                        using var h=Ntfs.Open(x.Path,Ntfs.ReadData,Ntfs.ShareRead);
                        var f=Ntfs.Fact(h,x.Path);
                        if(f.Folder || f.Links!=1 || f.TagKey!=x.Key || f.Changed!=x.Changed || f.Size!=x.Logical ||
                            f.Allocated!=x.Size || !Ntfs.Same(Ntfs.FinalName(h),x.Path))throw new IOException("身份改变");
                        FilePolicy.Inspect(x.Path,f,false);
                        using var stream=new FileStream(h,FileAccess.Read,262144);
                        using var hash=SHA256.Create();
                        byte[] buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(524288);
                        try
                        {
                            int n;long read=0;
                            while((n=stream.Read(buffer,0,buffer.Length))>0)
                            {
                                ct.ThrowIfCancellationRequested();
                                hash.TransformBlock(buffer,0,n,null,0);read+=n;
                                if(read==n || read%(16L<<20)==0)
                                    progress?.Report(new ProgressInfo{Stage="在本机核对内容",Detail=x.Name,Count=position,
                                        Progress=(position-1+Math.Min(1,(double)read/f.Size))/total});
                            }
                            hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
                            if(read!=f.Size||Ntfs.Fact(h,x.Path).Changed!=f.Changed)throw new IOException("内容读数变化");
                            string digest=Convert.ToBase64String(hash.Hash);
                            if(!matches.TryGetValue(digest,out var same))matches.Add(digest,same=new List<InsightItem>());
                            same.Add(x);result.CheckedBytes+=read;result.Compared++;
                        }
                        finally{System.Buffers.ArrayPool<byte>.Shared.Return(buffer,true);}
                    }
                    catch(Exception ex) when(Discovery.Recoverable(ex)){result.Skipped++;}
                }
                foreach(var match in matches.Values.Where(set=>set.Count>1))
                {
                    var valid=match.Where(x=>
                    {
                        try{return Ntfs.SafeParents(x.Path,out _) && Ntfs.TryTag(x.Path)==x.Key && Ntfs.Fact(x.Path).Changed==x.Changed;}
                        catch{return false;}
                    }).ToList();
                    if(valid.Count<2)continue;
                    string label="同内容组 "+(++result.Sets)+" · "+valid.Count+" 份";
                    foreach(var x in valid){x.Group=label;result.Items.Add(x);}
                }
            }
            return result;
        }
    }
}
