using System;
using System.Linq;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void SystemSpace()
        {
            const long gb=1L<<30;
            Volume Demo()=>new Volume{Id="demo-volume",Generation=2,Revision=7,Format="NTFS",Online=true,
                Root=@"Q:\",IndexRoot=@"Q:\",Total=140*gb,Free=40*gb,Available=40*gb,Measured=88*gb,
                Files=3,SweepTime=100,LastMeasuredReserve=4*gb,LastMeasuredUsed=100*gb,
                Capacity=new DiskCapacity{Reserved=4*gb,StorageReserve=3*gb,FileSystemUsed=96*gb,Native=true},
                Breakdown={
                    new StoragePart{Owner="demo-personal",Kind=Kind.Docs,Bytes=60*gb,Files=1,Title="普通文档"},
                    new StoragePart{Owner="windows",Kind=Kind.System,Bytes=20*gb,Files=1,Title="系统文件",Path=@"Q:\Windows"},
                    new StoragePart{Owner="other",Kind=Kind.Pending,Bytes=8*gb,Files=1,Title="尚未分类"}
                }};
            DriveData Map(Volume v)=>new DriveData(v,new Snapshot{Volumes={v}},new Dictionary<string,Preference>());
            Case("SYS01 • 100 GiB 主账对照 60 + 24 + 16，另有 3 GiB 证据时未知为 5",()=>{
                var disk=Demo();VolumeLedger.Verify(disk);
                var data=Map(disk);var amounts=data.Split;
                Eq(amounts.Visible,84*gb);Eq(amounts.Personal,60*gb);Eq(amounts.Measured,88*gb);
                Eq(disk.Breakdown.Sum(x=>x.Bytes),88*gb);Eq(disk.Breakdown.Count,3);
                Eq(amounts.Gap,8*gb);Eq(amounts.Other,16*gb);Eq(amounts.SystemTotal,24*gb);
                Eq(data.PrimaryBytes,84*gb);Eq(data.AccountingOnly.Sum(x=>x.Bytes),16*gb);
                Eq(data.Groups.Sum(x=>x.Bytes),100*gb);Eq(data.Group(Kind.System).Items.Length,2);
                var report=new SpaceEvidence{Disk=disk,ExtraBytes=2*gb,ProtectedBytes=gb};
                var review=new GapReview(data.SourceDisks,new[]{report});
                Eq(review.Unknown,5*gb);Eq(review.Supplement,3*gb);Eq(report.Numbers.Residual,5*gb);
                Eq(new GapReview(data.SourceDisks).Unknown,8*gb);
                Console.WriteLine($"U={amounts.Used}, A={amounts.Personal}, S={amounts.SystemFiles}, R={amounts.Reserved}, F={amounts.Measured}, B={amounts.OutsideFiles}, other={amounts.Other}, unknown={review.Unknown}");
            });
            Case("SYS02 • 预留无路径、同卷去重、比例分母、系统只读且不可人工选择",()=>{
                var a=Demo();var b=Demo();b.Id="b";b.Root=@"R:\";
                var both=new Snapshot{Volumes={a,b,b.Copy()}};
                var all=new DriveData(both,new Dictionary<string,Preference>());
                Eq(all.Group(Kind.System).Bytes,48*gb);Eq(all.Split.Other,32*gb);
                Require(Kind.OnHome(Kind.System)&&!Kind.Personal(Kind.System)&&!Kind.Selectable.Contains(Kind.System));
                foreach(var leaf in all.Group(Kind.System).Items)
                {
                    var item=ObjectAccount.Read(both,VolumeScreen.EveryDisk,leaf);
                    Eq(item.CategoryBytes,48*gb);Eq(item.UsedBytes,200*gb);Eq(item.Bytes,leaf.Bytes);
                    Eq(item.CategoryRatio,item.Bytes/(48d*gb));
                    Require(MapSelection.FromTile(a,SpaceNode.One(leaf))==null);
                    if(leaf.Source is VolumeReserve)Require(item.Pieces.Count==0 && item.File==null && item.Files==0);
                }
                var single=Map(a).Group(Kind.System);
                var node=single.Items.First(x=>x.Source is VolumeReserve);
                Eq(ObjectAccount.Read(both,a.Id,node).CategoryBytes,24*gb);
                Require(MapSelection.FromTile(a,single)==null && !MapSelection.Allows(Kind.System));
            });
            Case("SYS03 • 仅有预留、无预留、配额、索引不完整与预留缺项",()=>{
                var a=Demo();
                a.Breakdown.RemoveAt(1);a.Measured-=20*gb;a.Files--;
                Eq(Map(a).Group(Kind.System).Bytes,4*gb);
                a.Capacity.Reserved=null;
                Require(Map(a).Group(Kind.System)==null);Eq(Map(a).Split.MissingReserve,1);
                var b=Demo();b.Capacity.Reserved=null;
                Eq(Map(b).Group(Kind.System).Bytes,20*gb);
                b.Capacity.CallerOnly=true;Require(Map(b).Split.Other==null && new GapReview(new[]{b}).Unknown==null);
                b=Demo();b.IndexError="模拟索引不可用";Require(!Map(b).Split.Complete && Map(b).Split.Other==null);
                b.IndexError=null;b.Generation=0;Require(!Map(b).Split.Complete && Map(b).Split.Other==null);
                b=Demo();b.Capacity.StorageReserve=5*gb;Require(!UsageSplit.ReserveOf(b).HasValue);
                b=Demo();b.Capacity.FileSystemUsed=1;Require(!UsageSplit.ReserveOf(b).HasValue);
                b=Demo();b.Online=false;Require(!Map(b).Split.Used.HasValue);
            });
            Case("SYS04 • 逐盘负差与额外核对冲突不互相抵消，过期报告不合并",()=>{
                var a=Demo();var b=Demo();b.Id="b";b.Free=49*gb;b.Capacity.FileSystemUsed=87*gb;
                var split=new UsageSplit(new[]{a,b});
                Require(split.Inconsistent && !split.Gap.HasValue && !split.Other.HasValue);
                Eq(new UsageSplit(new[]{b}).Gap,-gb);Require(new GapReview(new[]{a,b}).Unknown==null);
                b=Demo();b.Id="b";b.Footprint=new ManagerFootprint{Index=9*gb};
                var conflict=new GapReview(new[]{a,b});
                Require(conflict.Conflict&&!conflict.Unknown.HasValue);
                var old=a.Copy();old.Revision--;
                Require(new GapReview(new[]{a},new[]{new SpaceEvidence{Disk=old}}).Conflict);
                var report=new SpaceEvidence{Disk=a,Own=new ManagerFootprint{Index=gb}};
                Eq(new GapReview(new[]{a},new[]{report}).Unknown,7*gb);
                report.Restricted.Amounts["受限文件"]=2*gb;report.Restricted.Count=1;Eq(new GapReview(new[]{a},new[]{report}).Unknown,5*gb);
                Eq(Map(a).Group(Kind.System).Bytes,24*gb);
            });
            Case("SYS05 • 新旧空间变化同口径比较，历史分组不会制造新增或释放",()=>{
                var v=Demo();var old=SpaceHistory.Sample(v);
                v.SweepTime++;v.LastMeasuredReserve=6*gb;
                var current=SpaceHistory.Sample(v);
                var changes=SpaceHistory.Compare(old,current,"category");
                Eq(changes.Single().Item.Id,Kind.System);Eq(changes.Single().Delta,2*gb);
                old.VerifiedReserve=null;
                Eq(SpaceHistory.Compare(old,current,"category").Count,0);
                Eq(current.Items.Where(i=>i.Group=="category").Sum(i=>i.Size),current.Counted);
            });
        }
    }
}
