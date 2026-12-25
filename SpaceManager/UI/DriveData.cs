using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceManager
{
    internal sealed partial class DriveData
    {
        public readonly Volume Disk;
        public readonly List<SpaceNode> Groups = new List<SpaceNode>();
        public readonly List<SpaceLeaf> Applications = new List<SpaceLeaf>();
        public readonly long Assigned;
        public readonly bool Stale;
        public readonly bool Classified;
        public DriveData(Volume disk,Snapshot snap,Dictionary<string,Preference> prefs)
        {
            Disk=disk;
            SourceDisks=new[]{disk};
            if(disk.Generation>0)
            {
                Classified=true;
                var known=snap.Apps.ToDictionary(x=>x.Id,Info.CI);
                var items=new List<SpaceLeaf>();
                foreach(var part in disk.Breakdown)
                {
                    if(part.Bytes<=0)continue;
                    var leaf=new SpaceLeaf{Id=part.Owner,Name=part.Title,Category=part.Kind,Subcategory=part.Role,Bytes=part.Bytes,Source=part};
                    if((part.Kind==Kind.App || part.Kind==Kind.Game) && known.TryGetValue(part.Owner,out var app))
                    {
                        prefs.TryGetValue(app.Id,out var pref);
                        leaf.Source=new AppRow(app,snap,pref,disk.Id,null,false);
                        Applications.Add(leaf);
                    }
                    else if (part.Kind is Kind.App or Kind.Game)
                        leaf.ArtworkCatalog=snap;
                    items.Add(leaf);
                }
                Assigned=items.Where(i=>i.Category==Kind.App||i.Category==Kind.Game).Sum(i=>i.Bytes??0);
                var reserve=UsageSplit.ReserveOf(disk);
                if(reserve>0)items.Add(new SpaceLeaf{Id="volume-reserve|"+disk.Id,Name="Windows 预留空间",Category=Kind.System,
                    Origin=disk.Id,OriginLabel=disk.Name,Source=new VolumeReserve(disk),Bytes=reserve});
                long? gap=disk.Difference-(reserve??0);
                Stale=disk.NeedsCheck || disk.IndexError!=null || gap<0;
                if(gap>0)items.Add(new SpaceLeaf{Id="residual",Name="文件统计以外的占用",Category=Kind.Residual,Bytes=gap});
                foreach(var group in items.GroupBy(x=>x.Category))
                    Groups.Add(SpaceNode.Group("section:"+group.Key,group.Key,group));
                Groups=Groups.OrderByDescending(g=>g.Bytes).ThenBy(g=>g.Name).ToList();
                return;
            }
            foreach(var app in snap.Apps.Where(a=>a.On(disk.Id)))
            {
                prefs.TryGetValue(app.Id,out var pref);
                var row=new AppRow(app,snap,pref,disk.Id,null,false);
                if(!row.Bytes.HasValue)continue;
                var item=SpaceLeaf.FromApp(row,true);
                item.Category=row.Purpose.Name;
                Applications.Add(item);
            }
            Assigned=Applications.Sum(i=>i.Bytes??0);
            var counters=new List<SpaceLeaf>(Applications);
            Classified=disk.Whole && disk.Breakdown!=null && (disk.Other==0 || disk.Breakdown.Count>0);
            int count=0;
            if(Classified)
            {
                foreach(var part in disk.Breakdown)
                {
                    if(part.Bytes<=0)continue;
                    string name=string.IsNullOrEmpty(part.Path)?"其余位置":part.Path.Length==3?disk.Name+" 根目录":Path.GetFileName(part.Path);
                    counters.Add(new SpaceLeaf{Id="loc:"+(count++),Name=name,Category=part.Kind,Bytes=part.Bytes,Source=part});
                }
            }
            if (disk.Legacy && disk.Other>0 && (disk.Breakdown==null || disk.Breakdown.Count==0))
                counters.Add(new SpaceLeaf{Id="legacy:other",Name="旧版其他已用",Category=DiskBreakdown.Other,Bytes=disk.Other});
            long sum=counters.Sum(i=>i.Bytes??0);
            long anchor = disk.Legacy && disk.HistoricalUsed.HasValue ? disk.HistoricalUsed.Value : disk.Used;
            Stale = sum>anchor && disk.Total>0;
            long remaining=Math.Max(0,anchor-sum);
            if(disk.Shared>0 && remaining>0)
            {
                long shared=Math.Min(remaining,disk.Shared);
                counters.Add(new SpaceLeaf{Id="shared",Name="共享占用",Category=Kind.Shared,Bytes=shared});
                remaining-=shared;
            }
            if(remaining>0)
                counters.Add(new SpaceLeaf{Id="residual",Name=Classified?"未归属及系统开销":"尚未细分",Category=Kind.Residual,Bytes=remaining});
            foreach(var g in counters.GroupBy(v=>v.Category))
                Groups.Add(SpaceNode.Group("section:"+g.Key,g.Key,g));
            Groups=Groups.OrderByDescending(g=>g.Bytes).ThenBy(g=>g.Name).ToList();
        }
        internal readonly Volume[] SourceDisks;
        internal bool ReserveChanged()
        {
            var shown=Group(Kind.System)?.Items.Where(x=>x.Source is VolumeReserve).ToArray()??Array.Empty<SpaceLeaf>();
            var actual=SourceDisks.Where(d=>UsageSplit.ReserveOf(d)>0).ToArray();
            return shown.Length!=actual.Length || actual.Any(d=>!shown.Any(t=>t.Source is VolumeReserve r &&
                Info.CI.Equals(r.VolumeId,d.Id) && t.Bytes==UsageSplit.ReserveOf(d) && r.Storage==d.Capacity?.StorageReserve));
        }
        internal UsageSplit Split=>new UsageSplit(SourceDisks);
        internal List<SpaceNode> Primary=>Groups.Where(x=>Kind.OnHome(x.Name)).ToList();
        internal IEnumerable<SpaceNode> AccountingOnly=>Groups.Where(x=>!Kind.OnHome(x.Name));
        internal long PrimaryBytes=>Groups.Where(x=>Kind.OnHome(x.Name)).Sum(x=>x.Bytes??0);
        public SpaceNode Group(string name) => Groups.FirstOrDefault(c=>c.Name==name);
        public static List<SpaceNode> Visible(SpaceNode group,int cap)
        {
            var result=new List<SpaceNode>();
            if(group==null)return result;
            int take=group.Items.Length<=cap?group.Items.Length:Math.Max(1,cap-1);
            for(int i=0;i<take;i++)result.Add(SpaceNode.One(group.Items[i]));
            if(take<group.Items.Length)
            {
                string noun=group.Name==DiskBreakdown.Games?" 个游戏":group.Name==DiskBreakdown.Apps?" 个应用":group.Name==Kind.Project?" 个项目":group.Name=="当前目录"?" 项":" 个位置";
                result.Add(SpaceNode.Group("tail","其他 "+(group.Items.Length-take)+noun,group.Items.Skip(take)));
            }
            return result;
        }
    }
}

