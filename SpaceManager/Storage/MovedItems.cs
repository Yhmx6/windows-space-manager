using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace SpaceManager
{
    internal sealed partial class Store
    {
        // 更新只跟随本次已提交并核实的移动。复制、源保留和未核实的任务永不改写成员。
        internal void RebindOfficialRoot(PlatformTicket ticket)
        {
            if(!ticket.VerifiedLocation || ticket.ConfirmedAt==0 || ticket.Abandoned ||
                !Ntfs.SafeParents(ticket.Observed,out _) || Ntfs.TryTag(ticket.Observed)!=ticket.ObservedKey ||
                Ntfs.VolumeAt(ticket.Observed).Id!=ticket.TargetVolume)throw new IOException("目标已变化，保留原有合集引用。");
            var item=new PlanItem{Submitted=true,Relocated=true,SourceVolume=ticket.PreviousVolume,
                Source=ticket.PreviousPath,Target=ticket.Observed,Folder=true,
                Files={new ManifestFile{Relative="",Folder=true,Key=ticket.PreviousKey,NewKey=ticket.ObservedKey}}};
            RebindOrganizedItems(item,ticket.TargetVolume);
        }
        private void RebindOrganizedItems(PlanItem item,string targetVolume)
        {
            if(!item.Submitted || !(item.Relocated || item.Recycled) || item.Files.Count==0 || string.IsNullOrEmpty(targetVolume))
                return;
            var map=new Dictionary<string,(string Key,string Path)>(Info.CI);
            foreach(var file in item.Files)
            {
                if(string.IsNullOrEmpty(file.Key) || string.IsNullOrEmpty(file.NewKey))throw new IOException("缺少移动后的文件身份。");
                map[file.Key]=(file.NewKey,file.Original(item.Target));
            }
            lock(gate)
            {
                var affected=new List<(string Shelf,string Entity)>();
                Query("SELECT shelf,entity FROM members WHERE vol=$0",r=>{
                    if(map.ContainsKey(r.GetString(1)))affected.Add((r.GetString(0),r.GetString(1)));
                },item.SourceVolume);
                var links=new List<(string A,string B,RelationRule Value)>();
                bool Update(SavedLocation location)
                {
                    if(location==null || location.Volume!=item.SourceVolume || !map.TryGetValue(location.Key,out var fresh))return false;
                    location.Path=fresh.Path;location.Key=fresh.Key;location.Volume=targetVolume;
                    return true;
                }
                Query("SELECT a,b,doc FROM link_choices",r=>{
                    if(!r.GetString(0).StartsWith(item.SourceVolume+"|",StringComparison.Ordinal) &&
                        !r.GetString(1).StartsWith(item.SourceVolume+"|",StringComparison.Ordinal))return;
                    var rule=Info.Read<RelationRule>(r.GetString(2));
                    bool a=Update(rule.From),b=Update(rule.To);
                    if(a || b)links.Add((r.GetString(0),r.GetString(1),rule));
                });
                var corrections=item.Relocated?Array.Empty<ReviewRule>():Reviews(item.SourceVolume).GroupBy(r=>r.Key,Info.CI)
                    .Select(g=>g.Last()).Where(r=>!r.Disabled && map.ContainsKey(r.Key)).ToArray();
                var tags=item.Relocated?FileTags():null;
                Transaction(tx=>{
                    foreach(var m in affected)
                    {
                        var newFile=map[m.Entity];
                        Execute(@"UPDATE members SET vol=$0,entity=$1,path=$2 WHERE shelf=$3 AND vol=$4 AND entity=$5",
                            tx,targetVolume,newFile.Key,newFile.Path,m.Shelf,item.SourceVolume,m.Entity);
                    }
                    foreach(var edge in links)
                    {
                        var ids=PairIds(edge.Value.From.Identity,edge.Value.To.Identity);
                        Execute("DELETE FROM link_choices WHERE a=$0 AND b=$1",tx,edge.A,edge.B);
                        Execute("INSERT INTO link_choices(a,b,doc) VALUES($0,$1,$2)",tx,ids.a,ids.b,Info.Json(edge.Value));
                    }
                    if(tags!=null)
                        foreach(string key in tags.Keys.Where(map.ContainsKey))
                            Execute("UPDATE filetags SET path=$0 WHERE entity=$1",tx,map[key].Path,key);
                    foreach(var correction in corrections)
                    {
                        var moved=correction.Copy();
                        moved.Key=map[correction.Key].Key;moved.Volume=targetVolume;
                        moved.Seq=moved.Prior=0;moved.Changed=DateTime.UtcNow.Ticks;
                        moved.Origin="人工归属随已核实的移动保留";
                        // 同一结果被复核多次时，不覆盖后来在目标上作出的更正。
                        Execute(@"INSERT INTO review_log(vol,entity,doc) SELECT $0,$1,$2
WHERE NOT EXISTS(SELECT 1 FROM review_log WHERE vol=$0 AND entity=$1)",tx,moved.Volume,moved.Key,Info.Json(moved));
                    }
                });
            }
        }
    }
}
