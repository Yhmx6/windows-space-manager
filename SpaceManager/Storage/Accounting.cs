using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Diagnostics;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        internal static void BeginWork(IndexSql db)
        {
            db.Exec(@"CREATE TEMP TABLE IF NOT EXISTS work(n INTEGER PRIMARY KEY,assign INTEGER NOT NULL);
CREATE TEMP TABLE IF NOT EXISTS touched(k TEXT PRIMARY KEY) WITHOUT ROWID;
DELETE FROM work; DELETE FROM touched;");
        }
        private static void Parents(IndexSql db,long g)
        {
            db.Exec(@"WITH RECURSIVE ancestors(n) AS (
 SELECT n FROM work UNION SELECT e.p FROM ancestors a CROSS JOIN entry e ON e.g=$0 AND e.n=a.n WHERE e.p>0)
INSERT OR IGNORE INTO work SELECT n,0 FROM ancestors",g);
        }
        internal static void Assign(IndexSql db,long g,LocalClassifier classifier,Definitions defs,bool all,bool staging,
            CancellationToken token,IProgress<ProgressInfo> progress)
        {
            if(all)db.Exec("INSERT OR REPLACE INTO work SELECT n,1 FROM entry INDEXED BY by_level WHERE g=$0 AND folder=1 AND k<>''",g);
            else Parents(db,g);
            classifier.UseEvidence(db,g);
            classifier.LoadGameEvidence(db,g);
            classifier.LoadPlatforms(db,g);
            classifier.LoadPackageEvidence(db,g);
            if (all && db.Long("SELECT count(*) FROM sqlite_master WHERE name='package_root' AND type='table'")>0)
                db.Exec(@"INSERT OR IGNORE INTO work SELECT e.p,0 FROM package_root b JOIN entry e ON b.g=e.g AND b.n=e.n WHERE b.g=$0 AND b.attached=1",g);
            var ordered=new List<(int Depth,long Id,bool Assign)>();
            db.Read(@"SELECT e.depth,e.n,w.assign FROM work w CROSS JOIN entry e ON e.g=$0 AND e.n=w.n WHERE e.folder=1 AND e.k<>'' ORDER BY e.depth,e.n",
                r=>ordered.Add((r.GetInt32(0),r.GetInt64(1),r.GetInt32(2)==1)),g);
            var context=new Dictionary<long,FolderFacts>();
            var children=new List<IndexedChild>();
            var timer=Stopwatch.StartNew();
            int count=0,steps=0;
            foreach(var item in ordered)
            {
                token.ThrowIfCancellationRequested();
                var folder=new FolderFacts{Id=item.Id};
                long lastTag=0;
                db.Read("SELECT p,dir,k,tag,marker FROM entry WHERE g=$0 AND n=$1",r=>{
                    folder.Parent=r.GetInt64(0);folder.Path=r.GetString(1);folder.Key=r.GetString(2);lastTag=r.GetInt64(3);
                    if(!r.IsDBNull(4))folder.Mark=r.GetString(4);
                },g,item.Id);
                context.TryGetValue(folder.Parent,out var parent);
                context[folder.Id]=folder;
                if(!item.Assign)
                {
                    folder.Boundary=defs.Get(lastTag);
                    folder.Scope=classifier.Location(folder,parent);
                    folder.Extra=classifier.Extra(folder,parent);
                    continue;
                }
                children.Clear();
                db.Read(@"SELECT n,name,k,folder,tag,bill,marker FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1 AND skip IS NULL ORDER BY n",r=>
                {
                    if((children.Count&255)==0)token.ThrowIfCancellationRequested();
                    children.Add(new IndexedChild{Id=r.GetInt64(0),Name=r.GetString(1),Key=r.GetString(2),Folder=r.GetInt32(3)==1,
                        Tag=r.GetInt64(4),Bill=r.GetInt64(5),Marker=r.IsDBNull(6)?"":r.GetString(6)});
                },g,item.Id);
                classifier.DecideFolder(folder,parent,children);
                if(folder.Protect!=(folder.Mark=="protect"))db.Exec("UPDATE entry SET marker=$2 WHERE g=$0 AND n=$1",g,item.Id,folder.Protect?"protect":null);
                long dirTag=defs.Index(folder.Boundary);
                if(dirTag!=lastTag)db.Exec("UPDATE entry SET tag=$2 WHERE g=$0 AND n=$1",g,item.Id,dirTag);
                foreach(var child in children)
                {
                    if(child.Folder)continue;
                    if((steps++ & 255)==0)token.ThrowIfCancellationRequested();
                    var tag=defs.Index(classifier.DecideFile(folder,child));
                    if(tag==0)throw new InvalidDataException("未生成文件分类。");
                    if(child.Tag!=tag || all && child.Bill!=tag)
                    {
                        db.Exec("UPDATE entry SET tag=$2,bill=$2 WHERE g=$0 AND n=$1",g,child.Id,tag);
                        if(!all)db.Exec("INSERT OR IGNORE INTO touched VALUES($0)",child.Key);
                    }
                    if(staging && steps>=8000){db.Commit();db.Begin();steps=0;}
                }
                count++;
                if(timer.ElapsedMilliseconds>220)
                {
                    progress?.Report(new ProgressInfo{Stage="在本机识别归属",Caption=count.ToString("N0")+" / "+ordered.Count.ToString("N0")+" 个目录",Progress=(double)count/ordered.Count});
                    timer.Restart();
                }
            }
            ResolveLinks(db,g,defs,all,token);
            if(!all)Parents(db,g);
            Summarize(db,g,staging,token,progress);
        }
        private static void ResolveLinks(IndexSql db,long g,Definitions defs,bool all,CancellationToken token)
        {
            if(all)db.Exec(@"INSERT OR IGNORE INTO touched SELECT k FROM entry INDEXED BY by_identity WHERE g=$0 AND k<>'' AND folder=0 AND skip IS NULL GROUP BY k HAVING count(*)>1",g);
            var keys=new List<string>();
            db.Read("SELECT k FROM touched WHERE k<>''",r=>keys.Add(r.GetString(0)));
            var links=new List<(long Id,long Parent,long Tag,long Bytes,long Bill,long Changed,long Logical,long Links)>();
            foreach(string key in keys)
            {
                token.ThrowIfCancellationRequested();
                links.Clear();
                db.Read(@"SELECT n,p,tag,bytes,bill,changed,logical,links FROM entry INDEXED BY by_identity WHERE g=$0 AND k=$1 AND k<>'' AND folder=0 AND skip IS NULL ORDER BY n",
                    r=>links.Add((r.GetInt64(0),r.GetInt64(1),r.GetInt64(2),r.GetInt64(3),r.GetInt64(4),r.GetInt64(5),r.GetInt64(6),r.GetInt64(7))),g,key);
                if(links.Count==0)continue;
                long bill=links[0].Tag;
                if(links.Count>1)
                {
                    var uses=links.Select(l=>defs.Get(l.Tag)).ToArray();
                    if(uses.Any(x=>x==null))throw new InvalidDataException("硬链接归属缺失。");
                    if(uses.Select(x=>x.Owner).Distinct(Info.CI).Count()>1)
                    {
                        var parties=Ownership.MergeLinks(uses.SelectMany(x=>x.Category==Kind.Shared?new[]{x.Related}:new[]{x.Owner}).ToArray());
                        bill=defs.Index(Ownership.Shared("同一文件多个路径","同卷文件标识相同，跨对象只记一次。",parties));
                    }
                }
                // 后写入的路径可能只有别名。把最新属性同步到所有路径，原主记账行也要重新汇总。
                var latest=links.OrderByDescending(x=>x.Changed).ThenByDescending(x=>x.Id).First();
                foreach(var link in links)
                {
                    var charge=link.Id==links[0].Id?bill:0;
                    if(charge==link.Bill && link.Bytes==latest.Bytes && link.Logical==latest.Logical && link.Links==latest.Links &&
                       link.Changed==latest.Changed)continue;
                    db.Exec("UPDATE entry SET bill=$2,bytes=$3,logical=$4,changed=$5,links=$6 WHERE g=$0 AND n=$1",
                        g,link.Id,charge,latest.Bytes,latest.Logical,latest.Changed,latest.Links);
                    db.Exec("INSERT OR IGNORE INTO work VALUES($0,0)",link.Parent);
                }
            }
        }
        private static void Summarize(IndexSql db,long g,bool staging,CancellationToken token,IProgress<ProgressInfo> progress)
        {
            var ids=new List<long>();
            db.Read(@"SELECT e.n FROM work w CROSS JOIN entry e ON e.g=$0 AND e.n=w.n WHERE e.folder=1 ORDER BY e.depth DESC",
                r=>ids.Add(r.GetInt64(0)),g);
            var sw=Stopwatch.StartNew();int count=0;
            foreach(var dir in ids)
            {
                token.ThrowIfCancellationRequested();
                db.Exec(@"DELETE FROM roll WHERE g=$0 AND n=$1;
INSERT INTO roll(g,n,t,bytes,logical,files)
SELECT $0,$1,t,sum(bytes),sum(logical),sum(files) FROM (
 SELECT bill t,bytes,logical,1 files FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1 AND bill>0
 UNION ALL
 SELECT r.t,r.bytes,r.logical,r.files FROM entry c INDEXED BY by_parent CROSS JOIN roll r ON r.g=c.g AND r.n=c.n
 WHERE c.g=$0 AND c.p=$1 AND c.folder=1
) GROUP BY t;",g,dir);
                if(staging && ++count%4000==0){db.Commit();db.Begin();}
                if(sw.ElapsedMilliseconds>240)
                {
                    progress?.Report(new ProgressInfo{Stage="核对目录与磁盘用量",Detail="按文件身份去重",Caption="正在汇总目录"});
                    sw.Restart();
                }
            }
        }
        internal const int PositionLimit=180;
        private static IEnumerable<StoragePart> Compact(IEnumerable<StoragePart> original)
        {
            // 汇总快照不随顶层文件夹数无限膨胀。尾部的每一项仍保存在卷索引，可按需分页。
            foreach(var bucket in original.GroupBy(x=>x.Kind))
            {
                var loose=new List<StoragePart>();
                foreach(var part in bucket)
                {
                    if(part.Owner.StartsWith("location:",StringComparison.Ordinal) || part.Owner.StartsWith("candidate:",StringComparison.Ordinal))loose.Add(part);
                    else yield return part;
                }
                var ordered=loose.OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Owner,StringComparer.Ordinal).ToArray();
                foreach(var part in ordered.Take(PositionLimit))yield return part;
                if(ordered.Length<=PositionLimit)continue;
                var tail=ordered.Skip(PositionLimit).ToArray();
                yield return new StoragePart{Owner="more:"+bucket.Key,Title="其余 "+tail.Length.ToString("N0")+" 个位置",Kind=bucket.Key,
                    Files=tail.Sum(x=>x.Files),Bytes=tail.Sum(x=>x.Bytes),Reason="按位置汇总，展开查看所有目录"};
            }
        }
        private const string OverviewRows = @"SELECT d.kind,d.owner,d.title,d.role,d.why,d.related,d.origin,r.bytes,r.files,r.logical FROM roll r
JOIN decision d ON d.g=r.g AND d.t=r.t WHERE r.g=$0 AND r.n=1";
        // 大量零散位置的尾项在 SQL 中归并，保持与 More 的排序、分页和字节口径一致。
        private const string Loose = "(d.owner LIKE 'location:%' OR d.owner LIKE 'candidate:%')";
        private const string BoundedOverview = @"WITH positions AS (
SELECT d.kind,d.owner,min(d.t) t,sum(r.bytes) amount,sum(r.files) files,sum(r.logical) logical,
 CASE WHEN min(d.origin)=max(d.origin) THEN min(d.origin) ELSE '' END origin
FROM roll r CROSS JOIN decision d ON d.t=r.t AND d.g=r.g
WHERE r.g=$0 AND r.n=1 AND "+Loose+@" GROUP BY d.kind,d.owner),
ranked AS (SELECT *,row_number() OVER(PARTITION BY kind ORDER BY amount DESC,owner) num FROM positions)
SELECT d.kind,d.owner,d.title,d.role,d.why,d.related,x.origin,x.amount,x.files,x.logical
FROM ranked x CROSS JOIN decision d ON x.t=d.t WHERE num<=$1
UNION ALL SELECT kind,'more:'||kind,'其余 '||count(*)||' 个位置','','按位置汇总，展开查看所有目录','','',
sum(amount),sum(files),sum(logical) FROM ranked WHERE num>$1 GROUP BY kind
UNION ALL "+OverviewRows+" AND NOT "+Loose+" ORDER BY 8 DESC";
        internal static void Account(IndexSql db,long g,Snapshot snapshot,Volume v,bool verifyAll)
        {
            var parts=new Dictionary<(string,string),StoragePart>();
            v.VerifiedProtected.Clear();
            db.Read("SELECT dir FROM entry INDEXED BY markers WHERE g=$0 AND folder=1 AND marker='protect' AND marker IS NOT NULL",r=>v.VerifiedProtected.Add(r.GetString(0)),g);
            var appMap=snapshot.Apps.ToDictionary(a=>a.Id,Info.CI);
            foreach(var app in snapshot.Apps)app.Roots.RemoveAll(r=>r.FromIndex && r.VolId==v.Id);
            var roots=snapshot.Apps.ToDictionary(a=>a.Id,a=>a.Roots.Where(r=>r.VolId==v.Id && !r.RequiresReview && !r.Historical).ToList(),Info.CI);
            foreach(var rr in roots.Values.SelectMany(x=>x))
            {
                rr.Reset();rr.Scanned=v.SweepTime;rr.Status="索引中未核实";
                if(rr.Manual && rr.ConfirmedIdentity!="" && db.Text(@"SELECT k FROM entry INDEXED BY by_directory WHERE g=$0 AND folder=1 AND dir=$1 COLLATE NOCASE",g,rr.Path)!=rr.ConfirmedIdentity &&
                    (!Ntfs.SafeParents(rr.Path,out _) || Ntfs.TryTag(rr.Path)!=rr.ConfirmedIdentity))
                {rr.RequiresReview=true;rr.Historical=true;rr.Status="原目录已替换，请重新确认";rr.Skip=1;}
            }
            long classified=0,files=0,measured=0;
            v.PendingBytes=v.ConflictBytes=v.SharedCount=v.Shared=v.UnresolvedGames=0;
            bool bounded=db.Long("SELECT 1 FROM roll WHERE g=$0 AND n=1 LIMIT 1 OFFSET 4096",g)!=0;
            db.Read(bounded?BoundedOverview:OverviewRows+" ORDER BY r.bytes DESC",r=>
            {
                var kind=r.GetString(0);var id=r.GetString(1);var title=r.GetString(2);var role=r.GetString(3);
                var why=r.GetString(4);var links=r.GetString(5);var path=r.GetString(6);
                var amount=r.GetInt64(7);var count=r.GetInt64(8);var length=r.GetInt64(9);
                if(amount<0 || count<0)throw new InvalidDataException("容量或文件计数无效。");
                files+=count;measured=checked(measured+amount);
                if(kind==Kind.Shared)
                {
                    v.Shared+=amount;v.SharedCount+=count;
                    if(role=="共用安装目录")v.ConflictBytes+=amount;
                    foreach(string party in links.Split('|'))
                        if(roots.TryGetValue(party,out var members))
                            foreach(var m in members.Where(m=>Ntfs.Same(m.Path,path)))m.Status="登记冲突，容量计入共享";
                }
                else if(kind==Kind.Pending)v.PendingBytes+=amount;
                else classified+=amount;
                if(role=="待识别游戏")v.UnresolvedGames+=amount;
                if((kind==Kind.App||kind==Kind.Game) && roots.TryGetValue(id,out var list))
                {
                    var root=list.FirstOrDefault(rr=>Ntfs.Same(rr.Path,path) && !rr.Historical);
                    if(root==null && Ntfs.IsDrivePath(path) && !list.Any(rr=>rr.RequiresReview && Ntfs.Same(rr.Path,path)))
                    {
                        root=new RootInfo{Path=path,Role=role,Source=why,VolId=v.Id,FromIndex=true,Scanned=v.SweepTime};
                        list.Add(root);appMap[id].Roots.Add(root);
                        if(appMap[id].Note=="没有可靠的安装目录，可手动关联")appMap[id].Note="已由文件索引核对所在位置";
                    }
                    if(root!=null)
                    {
                        root.Bytes=(root.Bytes??0)+amount;root.Count+=count;root.Logical+=length;root.Status="索引实测";
                    }
                }
                if(!parts.TryGetValue((kind,id),out var part))
                {
                    part=new StoragePart{Kind=kind,Owner=id,Title=title,Path=path,Reason=why,Role=role,Association=links};
                    parts.Add((kind,id),part);
                }
                if(!Info.CI.Equals(part.Path,path))part.Path="";
                part.Bytes+=amount;part.Files+=count;
            },bounded?new object[]{g,PositionLimit}:new object[]{g});
            // 某些游戏的卸载登记指向平台根。已按已验证的子目录结算时，空父登记不再表示漏测。
            foreach(var app in snapshot.Apps)
            {
                if(ProductCatalog.Platform(ProductCatalog.Registered(app))==null)continue;
                var nodes=app.Roots.Where(x=>x.VolId==v.Id && !x.Historical && !x.RequiresReview).ToArray();
                foreach(var parent in nodes.Where(x=>!x.Bytes.HasValue && !x.Manual && !x.FromIndex))
                {
                    if(!nodes.Any(n=>n.FromIndex && n.Bytes>0 && Ntfs.Under(n.Path,parent.Path)))continue;
                    parent.Status="平台登记入口，游戏已按下方独立目录计量";parent.Bytes=0;
                }
            }
            if(verifyAll)
            {
                long raw=db.Long("SELECT coalesce(sum(bytes),0) FROM entry WHERE g=$0 AND bill>0",g);
                long entities=db.Long("SELECT count(*) FROM (SELECT k FROM entry INDEXED BY by_identity WHERE g=$0 AND k<>'' AND folder=0 AND skip IS NULL GROUP BY k)",g);
                if(raw!=measured || entities!=files)throw new InvalidDataException("文件实体与目录汇总不符，保留上次索引。");
            }
            if(measured!=checked(classified+v.Shared+v.PendingBytes))throw new InvalidDataException("分类空间账不一致。");
            v.Measured=measured;v.Files=files;
            v.Breakdown=Compact(parts.Values).OrderByDescending(x=>x.Bytes).ToList();
            ProductArtwork.Match(db,v,g,v.Breakdown);
            foreach (var part in v.Breakdown.Where(p=>p.Kind is Kind.Game or Kind.App))
            {
                if(!appMap.TryGetValue(part.Owner,out var app))continue;
                part.ArtworkFamily=app.PackageFamily;
                part.ArtworkSteamId=app.SteamId;
                part.ArtworkVersion=app.Version;
                if (!string.IsNullOrEmpty(app.PackageFamily)) part.PackageLocations=ProductArtwork.PackageLocations(app);
            }
            v.Other=measured-v.Shared-parts.Values.Where(x=>x.Kind==Kind.App || x.Kind==Kind.Game).Sum(x=>x.Bytes);
            v.Skipped=db.Long("SELECT count(*) FROM entry INDEXED BY skipped WHERE g=$0 AND skip IS NOT NULL",g);
            PackageTotals(db,g,v);
            v.ScanError=v.WholeVolumeKnown && v.Used<measured?"扫描期间空间读数变化，需复核":null;
            v.Whole=true;v.Generation=g;
            VolumeLedger.Verify(v);
        }
    }
}
