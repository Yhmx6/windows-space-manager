using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpaceManager
{
    internal sealed class SpaceSample
    {
        public long Time {get;set;}
        public string Root {get;set;}
        public string Stamp {get;set;}
        public long Total {get;set;}
        public long? Used {get;set;}
        public long Available {get;set;}
        public long Counted {get;set;}
        // 独立保存卷预留。旧样本缺省为未知，不能把首次有读数当作容量增长。
        public long? VerifiedReserve {get;set;}
        public long Skipped {get;set;}
        public List<KnownInstall> Installs {get;set;}=new List<KnownInstall>();
        public List<SpaceCounter> Items {get;set;}=new List<SpaceCounter>();
        public bool MoreRoots {get;set;}
        public bool MoreParts {get;set;}
        internal DateTime Local=>new DateTime(Time,DateTimeKind.Utc).ToLocalTime();
        public override string ToString()=>Local.ToString("yyyy-MM-dd HH:mm:ss",Info.Display);
    }
    internal sealed class KnownInstall
    {
        public string Key {get;set;}
        public string Product {get;set;}
        public string Label {get;set;}
    }
    internal sealed class SpaceCounter
    {
        public string Group {get;set;}
        public string Id {get;set;}
        public string Name {get;set;}
        public long Size {get;set;}
    }
    internal sealed class CounterChange
    {
        internal SpaceCounter Item;
        internal long Delta;
        internal bool New,Gone;
    }
    internal static class SpaceHistory
    {
        internal const string Init="CREATE TABLE IF NOT EXISTS space_points(vol TEXT NOT NULL,at INTEGER NOT NULL,doc TEXT NOT NULL,PRIMARY KEY(vol,at)) WITHOUT ROWID";
        internal static SpaceSample Sample(Volume v)
        {
            var value=new SpaceSample{Time=v.SweepTime,Root=v.IndexRoot,Stamp=v.RulesVersion,Total=v.Total,
                Available=v.Available,Used=v.LastMeasuredUsed,Counted=v.Measured,Skipped=v.Skipped,
                VerifiedReserve=v.LastMeasuredReserve>=0 && v.LastMeasuredReserve<=v.LastMeasuredUsed?v.LastMeasuredReserve:null};
            foreach(var category in v.Breakdown.GroupBy(p=>p.Kind))
                value.Items.Add(new SpaceCounter{Group="category",Id=category.Key,Name=Kind.Display(category.Key),Size=category.Sum(p=>p.Bytes)});
            var parts=v.Breakdown.Where(p=>!string.IsNullOrWhiteSpace(p.Owner) && !p.Owner.StartsWith("more:",StringComparison.Ordinal))
                .GroupBy(p=>p.Kind+"|"+p.Owner,Info.CI)
                .Select(g=>new SpaceCounter{Group="owner",Id=Info.Id(g.Key),Name=Info.Clean(g.First().Title,100),Size=g.Sum(p=>p.Bytes)})
                .OrderByDescending(p=>p.Size).Take(161).ToList();
            value.MoreParts=parts.Count>160 || v.Breakdown.Any(p=>p.Owner?.StartsWith("more:",StringComparison.Ordinal)==true);
            value.Items.AddRange(parts.Take(160));
            return value;
        }
        internal static void Record(IndexSql sql,Volume v,long generation,Snapshot products,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var point=Sample(v);
            // 只记录第一级子目录，不扫描正文。按真实文件身份追踪同一目录的改名。
            var roots=new List<SpaceCounter>();
            sql.Read(@"SELECT e.k,e.name,sum(r.bytes) amount FROM entry e INDEXED BY by_level
CROSS JOIN roll r ON r.g=e.g AND r.n=e.n
WHERE e.g=$0 AND e.folder=1 AND e.depth=1 AND e.k<>'' AND e.skip IS NULL
GROUP BY e.n ORDER BY amount DESC,e.n LIMIT 129",row=>
            {
                roots.Add(new SpaceCounter{Group="dir",Id=row.GetString(0),Name=Info.Clean(row.GetString(1),120),Size=row.GetInt64(2)});
            },generation);
            point.MoreRoots=roots.Count>128;
            point.Items.AddRange(roots.Take(128));
            // 有本机登记、索引中的目录身份且不属于用户手动填写项时才留存，不按目录名称推断曾经安装。
            var known=products.Apps.Where(x=>!x.OnlyManual && !x.Offline && !string.IsNullOrWhiteSpace(x.Id))
                .SelectMany(app=>app.Roots.Where(r=>r.VolId==v.Id && !r.Manual && !r.Historical && !r.RequiresReview && !r.FromIndex &&
                    r.Role is "应用本体" or "游戏本体" && Ntfs.Under(r.Path,v.IndexRoot) && !LocalClassifier.IsPrivateData(r.Path))
                    .Select(r=>(app,root:r))).OrderByDescending(x=>x.root.Bytes).Take(300);
            foreach(var (app,root) in known)
            {
                ct.ThrowIfCancellationRequested();
                string identity=sql.Text(@"SELECT k FROM entry INDEXED BY by_directory WHERE folder=1 AND g=$0
AND dir=$1 COLLATE NOCASE AND skip IS NULL AND k<>'' LIMIT 1",generation,root.Path);
                if(identity!="")point.Installs.Add(new KnownInstall{Key=identity,Product=Info.Id(app.Id),Label=Info.Clean(app.Name,90)});
            }
            Save(sql,v.Id,point);
        }
        internal static void Save(IndexSql sql,string volume,SpaceSample sample)
        {
            sql.Exec("INSERT OR REPLACE INTO space_points(vol,at,doc) VALUES($0,$1,$2)",volume,sample.Time,Info.Json(sample));
            // 始终保留最近两次。近 48 小时每小时留一个，更早每天一个，最多保留 45 天。
            sql.Exec(@"DELETE FROM space_points WHERE vol=$0 AND at NOT IN (
  SELECT at FROM space_points WHERE vol=$0 ORDER BY at DESC LIMIT 2)
AND (at<$1 OR at NOT IN (
  SELECT max(at) FROM space_points WHERE vol=$0 GROUP BY
  CASE WHEN at>=$2 THEN at/$3 ELSE -(at/$4) END))",
                volume,sample.Time-45*TimeSpan.TicksPerDay,sample.Time-2*TimeSpan.TicksPerDay,TimeSpan.TicksPerHour,TimeSpan.TicksPerDay);
        }
        internal static bool Comparable(SpaceSample before,SpaceSample after)=>before!=null && after!=null &&
            before.Time<after.Time && !string.IsNullOrEmpty(before.Root) && Ntfs.Same(before.Root,after.Root) && before.Total==after.Total;
        internal static List<CounterChange> Compare(SpaceSample before,SpaceSample after,string group)
        {
            if(!Comparable(before,after))throw new InvalidOperationException("记录范围、容量或时间顺序不一致，无法比较。");
            var prior=before.Items.Where(x=>x.Group==group).GroupBy(x=>x.Id,Info.CI).ToDictionary(g=>g.Key,g=>g.First(),Info.CI);
            var now=after.Items.Where(x=>x.Group==group).GroupBy(x=>x.Id,Info.CI).ToDictionary(g=>g.Key,g=>g.First(),Info.CI);
            if(group=="category" && before.VerifiedReserve.HasValue && after.VerifiedReserve.HasValue)
            {
                void WithReserve(Dictionary<string,SpaceCounter> byId,long size)
                {
                    if(size<=0)return;
                    byId.TryGetValue(Kind.System,out var file);
                    byId[Kind.System]=new SpaceCounter{Group=group,Id=Kind.System,Name=Kind.Display(Kind.System),
                        Size=checked((file?.Size??0)+size)};
                }
                WithReserve(prior,before.VerifiedReserve.Value);WithReserve(now,after.VerifiedReserve.Value);
            }
            var rows=new List<CounterChange>();
            bool Limited(SpaceSample p)=>group=="dir"?p.MoreRoots:group=="owner"&&p.MoreParts;
            foreach(string id in prior.Keys.Union(now.Keys,Info.CI))
            {
                prior.TryGetValue(id,out var a);now.TryGetValue(id,out var b);
                if(a==null && Limited(before)||b==null && Limited(after))continue;
                long change=(b?.Size??0)-(a?.Size??0);
                if(change!=0)rows.Add(new CounterChange{Item=b??a,Delta=change,New=a==null,Gone=b==null});
            }
            return rows.OrderByDescending(r=>Math.Abs(r.Delta)).ToList();
        }
    }
    internal sealed partial class FileIndex
    {
        internal List<SpaceSample> SpacePoints(Volume disk,CancellationToken token)
        {
            var results=new List<SpaceSample>();
            if(!Exists || disk==null)return results;
            using var sql=Read();
            using var cancellation=sql.CancelOn(token);
            if(sql.Long("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='space_points'")==0)return results;
            sql.Read("SELECT doc,at FROM space_points WHERE vol=$0 ORDER BY at DESC LIMIT 110",r=>
            {
                token.ThrowIfCancellationRequested();
                string doc=r.GetString(0);if(doc.Length>1500000)return;
                try
                {
                    var sample=Info.Read<SpaceSample>(doc);
                    if(sample!=null && sample.Time>0 && sample.Time<=DateTime.MaxValue.Ticks && sample.Time==r.GetInt64(1) &&
                        sample.Items!=null && sample.Items.Count<400 && sample.Items.All(p=>p!=null && p.Id!=null && p.Size>=0))results.Add(sample);
                }
                catch(ArgumentException){}
            },disk.Id);
            return results;
        }
    }
}
