using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void LedgerTests()
        {
            Case("L01 • 三盘应用独立实占 8、12、20 GiB，合计 40，两个分母各自可核对",()=>{
                const long gib=1L<<30;
                var data=new Snapshot();
                var prefs=new Dictionary<string,Preference>();
                var app=new Installed{Id="registered",Name="北斗工作室"};
                data.Apps.Add(app);
                foreach(var item in new[]{("C",8L),("D",12L),("E",20L)})
                {
                    string root=item.Item1+@":\";
                    var volume=new Volume{Id=item.Item1,Root=root,Online=true,Format="NTFS",Total=gib*128,Free=gib*64,
                        Generation=1,IndexRoot=root,Measured=gib*(item.Item2+7),Files=4};
                    data.Volumes.Add(volume);
                    volume.Breakdown.Add(new StoragePart{Kind=Kind.App,Owner=app.Id,Title=app.Name,Bytes=gib*item.Item2,Files=2,Path=root+"Studio"});
                    volume.Breakdown.Add(new StoragePart{Kind=Kind.App,Owner="app-"+item.Item1,Title="另一套工具",Bytes=5*gib,Files=1});
                    volume.Breakdown.Add(new StoragePart{Kind=Kind.Shared,Owner="s",Title="共享",Bytes=2*gib,Files=1});
                    var balance=new VolumeLedger(volume);
                    Eq(balance.Visible+balance.Other+balance.Difference,volume.Used);
                    VolumeLedger.Verify(volume);
                    app.Roots.Add(new RootInfo{VolId=item.Item1,Path=root+"Studio",Bytes=gib*item.Item2});
                }
                var together=new DriveData(data,prefs);
                var one=together.Group(Kind.App).Items.Single(x=>x.Id==app.Id);
                var all=ObjectAccount.Read(data,VolumeScreen.EveryDisk,one);
                Eq(one.Bytes,40*gib);Eq(all.Bytes,40*gib);Eq(all.CategoryBytes,55*gib);Eq(all.UsedBytes,192*gib);
                Eq(all.Pieces.Count,3);Eq(all.Files,6L);Eq(all.CategoryRatio,(double?)40/55);Eq(all.UsedRatio,(double?)40/192);
                foreach(var v in data.Volumes)
                {
                    var leaf=new DriveData(v,data,prefs).Group(Kind.App).Items.Single(x=>x.Id==app.Id);
                    var local=ObjectAccount.Read(data,v.Id,leaf);
                    Eq(local.Bytes,v.Measured-7*gib);Eq(local.Pieces.Count(p=>p.InScope),1);
                    Eq(local.CategoryBytes,local.Bytes+5*gib);Eq(local.UsedBytes,64*gib);
                }
                data.Drive("C").Online=false;
                var online=ObjectAccount.Read(data,VolumeScreen.EveryDisk,one);
                Eq(online.Bytes,32*gib);Eq(online.Pieces.Count(x=>x.InScope),2);
                Eq(new DriveData(data,prefs).Group(Kind.App).Items.Single(x=>x.Id==app.Id).Bytes,32*gib);
                data.Drive("E").Breakdown[1].Bytes--;
                Require(!new VolumeLedger(data.Drive("E")).Consistent);
            });
            var root=Dir("分账");
            var photos=MakeFolder(root,"100%_花园");
            var raw=Blob(photos,"瀑布.jpeg",65536);
            var other=Blob(photos,"封面.tif",16384);
            var linked=Path.Combine(photos,"别名.jpg");
            Require(CreateHardLinkW(linked,raw,IntPtr.Zero));
            Blob(photos,"封面副本.tif",16384);
            var docs=MakeFolder(root,"论文");Blob(docs,"计划.txt",4096);
            var project=MakeFolder(root,"风景短片");Blob(project,"风景.fcpxml",8192);
            Blob(MakeFolder(project,"素材"),"拍摄.mp4",12288);
            var vol=Ntfs.VolumeAt(root);
            using var store=new Store(Dir("核算库"));
            var idx=new FileIndex(store);
            var prefs2=store.Preferences();
            var snap=idx.Update(new Snapshot{Volumes={vol}},vol.Id,prefs2,default,full:true,testRoot:root);
            Volume Disk()=>snap.Drive(vol.Id);
            Case("L02 • 具体文件排序分页与稳定身份，项目内媒体与硬链接不重复",()=>{
                var first=idx.CategoryFiles(snap.Volumes,Kind.Media,0,2,default);
                var second=idx.CategoryFiles(snap.Volumes,Kind.Media,2,2,default);
                Eq(first.Rows.Count,2);Eq(second.Rows.Count,1);Require(first.HasMore&&!second.HasMore);
                Eq(first.Rows[0].Bytes,65536L);Eq(first.TotalBytes,98304L);
                var items=first.Rows.Concat(second.Rows).ToArray();
                Eq(items.Select(x=>x.Key).Distinct().Count(),3);Eq(items.Sum(x=>x.Bytes),first.TotalBytes);
                Eq(Disk().Breakdown.Single(x=>x.Kind==Kind.Project).Bytes,20480L);
                Eq(Disk().Files,6L);Require(items.All(x=>x.MatchesCurrent(true)));
                var one=first.Rows[0];
                var account=ObjectAccount.Read(snap,vol.Id,new SpaceLeaf{Source=one.ToPart(),Category=Kind.Media});
                Eq(account.Bytes,65536L);Eq(account.CategoryBytes,98304L);
                Eq(idx.AtPath(Disk(),raw).Key,idx.AtPath(Disk(),linked).Key);
                Eq(idx.BrowseCatalog(snap.Volumes,"100%_花园/封面",0,10,default).Rows.Count,2);
                Eq(idx.BrowseCatalog(snap.Volumes,"",0,20,default,parentPath:photos).Rows.Count,4);
                Eq(idx.BrowseCatalog(snap.Volumes,"",0,10,default,kind:Kind.Project).Rows.Count(x=>!x.Folder),2);
                Eq(idx.BrowseCatalog(snap.Volumes,"%",0,10,default).Rows.Single().Path,photos);
                try{idx.CategoryFiles(snap.Volumes,Kind.Media,0,10,new CancellationToken(true));throw new Exception("应取消");}
                catch(OperationCanceledException){}
            });
            Case("L03 • 改名与旧位同名替换，按原实体保留人工纠正，重扫守恒",()=>{
                string tag=idx.AtPath(Disk(),other).Key;
                long before=Disk().Measured;
                var renamed=Path.Combine(photos,"原图.tif");
                File.Move(other,renamed);Blob(photos,"封面.tif",32768);
                snap=idx.Update(snap,vol.Id,prefs2,default,changed:new[]{photos},testRoot:root);
                Require(idx.AtPath(Disk(),other).Key!=tag);
                using(var db=idx.Read())Eq(FileIndex.ByKey(db,Disk(),tag,other).Path,renamed);
                store.SaveReviews(new[]{new ReviewRule{Volume=vol.Id,Key=tag,Kind=Kind.Docs,Owner="manual:photo",
                    Title="扫描件",Role="扫描文档",Batch="correct"}});
                snap=idx.Update(snap,vol.Id,prefs2,default,metadataOnly:true,testRoot:root);
                Eq(Disk().Measured,before+32768L);Eq(idx.AtPath(Disk(),other).Kind,Kind.Media);
                Eq(idx.AtPath(Disk(),renamed).Kind,Kind.Docs);
                snap=idx.Update(snap,vol.Id,prefs2,default,full:true,testRoot:root);
                Eq(Disk().Measured,before+32768L);Eq(idx.AtPath(Disk(),renamed).Kind,Kind.Docs);
                VolumeLedger.Verify(Disk());
            });
            Case("L04 • 断盘保留、不同卷复用盘符、原卷换盘符时阻止旧路径接管",()=>{
                var copy=snap.Copy();
                var alias=vol.Copy();alias.Id="another";
                copy.RefreshOnline(new[]{alias});
                var old=copy.Drive(vol.Id);
                Require(!old.Online && old.Measured==Disk().Measured && copy.Drive("another").Generation==0);
                var historical=idx.AtPath(old,raw);Require(historical.Offline && !historical.MatchesCurrent());
                var reconnected=vol.Copy();reconnected.Root=vol.Root==@"X:\"?@"Y:\":@"X:\";
                copy.RefreshOnline(new[]{reconnected});
                Require(old.Online && old.NeedsCheck && old.IndexError!=null);
                try{idx.AtPath(old,raw);throw new Exception("应拒绝旧盘符");}catch(IOException){}
            });
            Case("L05 • 仅重放覆盖到的日志上界，部分目录更新不跳过离线缺口",()=>{
                Disk().Journal=10;Disk().Cursor=500;
                snap=idx.Update(snap,vol.Id,prefs2,default,changed:new[]{photos},testRoot:root);
                Eq(Disk().Cursor,500L);
                snap=idx.Update(snap,vol.Id,prefs2,default,changed:new[]{photos},testRoot:root,replayed:(11,600));
                Eq(Disk().Cursor,500L);
                snap=idx.Update(snap,vol.Id,prefs2,default,changed:new[]{photos},testRoot:root,replayed:(10,550));
                Eq(Disk().Cursor,550L);
            });
            Case("L06 • 工程按已确认标识跨盘汇总，同名异主保持独立",()=>{
                var pair=new Snapshot();
                foreach(string name in new[]{"C","D","E"})
                {
                    var v=new Volume{Id=name,Root=name+@":\",Generation=1,Online=true,Total=100,Free=50};
                    v.Breakdown.Add(new StoragePart{Owner=name=="E"?"project:another":"project:same",Kind=Kind.Project,
                        Title="同名作品",Path=v.Root+"同名作品",Bytes=10,Files=1});
                    pair.Volumes.Add(v);
                }
                var items=new DriveData(pair,prefs2).Group(Kind.Project).Items;
                Eq(items.Length,2);Eq(items.First().Bytes,20L);Eq(items.Last().Bytes,10L);
                Eq(ObjectAccount.Read(pair,VolumeScreen.EveryDisk,items[0]).Pieces.Count,2);
            });
        }
    }
}
