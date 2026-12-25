using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void CapacityTests()
        {
            AllocationCases();
            Case("A01b • 无新代时首次取消、失败、恢复和重试，旧汇总身份保持",()=>
            {
                string root=Dir("旧版兼容卷");
                var v=Ntfs.VolumeAt(root);
                Blob(root,"未确认.bin",12288);
                v.Whole=true;v.Generation=0;v.SweepTime=DateTime.UtcNow.AddDays(-1).Ticks;
                long stamp=v.SweepTime;
                v.Other=v.Measured=90000;
                v.Breakdown.Add(new StoragePart{Kind=DiskBreakdown.Other,Path=root,Bytes=v.Other,Files=5});
                var data=new Snapshot{Volumes={v},Whole=true,Saved=stamp};
                using var db=new Store(Dir("历史库"));
                var index=new FileIndex(db);db.SaveSnapshot(data);
                void Legacy()
                {
                    var saved=db.ReadSnapshot();index.Restore(saved);
                    var disk=saved.Drive(v.Id);
                    var chart=new DriveData(disk,saved,db.Preferences());
                    Eq(disk.SummaryTime.Value.Ticks,stamp);
                    Require(disk.Legacy && chart.Group(Kind.Pending)==null && disk.Difference==null);
                    Eq(chart.Group(DiskBreakdown.Other).Bytes,(long?)90000L);
                }
                Legacy();
                var old=db.ReadSnapshot();
                var newer=v.Copy();newer.Free-=1048576;
                old.RefreshOnline(new[]{newer});
                Eq(old.Drive(v.Id).HistoricalUsed,(long?)v.Used);
                Eq(old.Drive(v.Id).SummaryTime.Value.Ticks,stamp);
                old.Drive(v.Id).Breakdown.Clear();
                Eq(new DriveData(old.Drive(v.Id),old,db.Preferences()).Group(DiskBreakdown.Other).Bytes,(long?)v.Other);
                Require(old.Drive(v.Id).Used!=v.Used);
                var stop=new StopAtAnalysis();
                try {index.Update(data,v.Id,db.Preferences(),stop.Stop.Token,stop,true,testRoot:root);throw new Exception("取消未生效");}
                catch(OperationCanceledException){}
                Legacy();
                try {index.Update(data,v.Id,db.Preferences(),default,full:true,testRoot:Path.Combine(root,"不存在"));throw new Exception("缺失卷未阻断");}
                catch(IOException){}
                Legacy();
                var fresh=index.Update(data,v.Id,db.Preferences(),default,full:true,testRoot:root).Drive(v.Id);
                Require(!fresh.Legacy && fresh.Generation>0 && !fresh.Changes.Comparable);
                Eq(fresh.PendingBytes,12288L);
            });
            Case("A05a • 配额与卷保留的包含关系、回退、溢出、负差额及实盘接口",()=>
            {
                var d=new Volume{Generation=1,Measured=800*4096L};
                var units=new DiskReading.Units {Total=1024,Free=120,Used=804,Reserved=100,StorageReserve=80,
                    CallerTotal=512,Available=75,SectorsPerUnit=8,BytesPerSector=512};
                Require(DiskReading.Apply(d,units));
                Eq(d.Free,120*4096L);Eq(d.Available,75*4096L);Eq(d.Used,904*4096L);
                var b=new Balance(d.Used,d.Measured,d.Capacity.Reserved,4096,8192);
                Eq(b.Residual,(long?)4096);Eq(b.Confirmed,103*4096L);
                Require(new Balance(500,600,0,0,0).Inconsistent);
                Eq(new Balance(500,600,0,0,0).Residual,(long?)-100L);
                Require(new Balance(700,690,20,0,0).Inconsistent);
                units.StorageReserve=101;Require(DiskReading.Apply(d,units) && !d.Capacity.Reserved.HasValue);
                units.Total=ulong.MaxValue;Require(!DiskReading.Apply(d,units));
                d.Total=512*4096;DiskReading.Fallback(d,"模拟不支持");
                Require(!d.WholeVolumeKnown && !d.Difference.HasValue && !d.Capacity.Reserved.HasValue);
                var live=Ntfs.VolumeAt(Root);
                if(live.Capacity.Reserved.HasValue)
                {
                    Eq(live.Total,live.Free+live.Capacity.Reserved.Value+live.Capacity.FileSystemUsed.Value);
                    Require(live.Capacity.StorageReserve<=live.Capacity.Reserved);
                }
                Console.WriteLine("BALANCE native="+live.Capacity.Native+" checkedReserve="+live.Capacity.Reserved.HasValue);
            });
            Case("A05b • 按实体区分新增、移出、改名、扩容、重分类和完整代",()=>
            {
                string root=Dir("变化比较");
                using var db=new Store(Dir("变化库"));
                var idx=new FileIndex(db);var disk=Ntfs.VolumeAt(root);
                var data=new Snapshot{Volumes={disk}};
                var old=Blob(root,"old.dat",4096);var grow=Blob(root,"grow.dat",8192);
                var gone=Blob(root,"gone.dat",12288);
                Volume Update(bool full=false,bool metadata=false)
                {
                    data=idx.Update(data,disk.Id,db.Preferences(),default,full:full,testRoot:root,changed:new[]{root},metadataOnly:metadata);
                    return data.Drive(disk.Id);
                }
                Update(true);var renamed=Path.Combine(root,"new.dat");
                File.Move(old,renamed);File.Delete(gone);
                using(var f=new FileStream(grow,FileMode.Append))f.Write(new byte[4096],0,4096);
                Blob(root,"added.bin",16384);
                var change=Update().Changes;
                Require(change.Comparable);Eq(change.Moved,1L);Eq(change.NewBytes,16384L);Eq(change.GoneBytes,12288L);
                Eq(change.ResizedBytes,4096L);
                var rule=new ReviewRule{Key=Ntfs.TryTag(renamed),Kind=Kind.Docs,Title="自选",Owner="user-doc",Volume=disk.Id,Batch=RunId};
                db.SaveReviews(new[]{rule});
                var classified=Update(metadata:true);
                Require(classified.Changes.Comparable && classified.Changes.Reassigned>0);
                Eq(classified.Changes.NewBytes,0L);Eq(classified.Changes.GoneBytes,0L);
                var prior=classified.Measured;
                var rescan=Update(true);
                Require(rescan.Changes.Comparable);
                Eq(rescan.Changes.Moved,0L);Eq(rescan.Measured,prior);
            });
            Case("A06a • 受限父级、框架及应用、跨包硬链接、原计费路径、重复核对与升级卸载",()=>
            {
                string root=Dir("受限包卷"), apps=MakeFolder(root, "WindowsApps");
                var disk=Ntfs.VolumeAt(root);var snap=new Snapshot{Volumes={disk}};
                var same=Blob(root,"已在主账.bin",8192);
                using var db=new Store(Dir("包库"));var idx=new FileIndex(db);
                snap=idx.Update(snap,disk.Id,db.Preferences(),default,full:true,testRoot:root);
                Volume V()=>snap.Drive(disk.Id);
                using(var s=idx.Write())
                    s.Exec("UPDATE entry SET k='',skip='没有访问权限' WHERE g=$0 AND dir=$1",V().Generation,apps);
                var set=new PackageCatalog();
                RegisteredPackage Add(string title, string version="1",string role="应用包")
                {
                    var name=title+"_"+version+"_x64__0123456789abc";
                    var pkg=new RegisteredPackage{Location=MakeFolder(apps,name),Family=title+"_0123456789abc",FullName=name,Title=title,Role=role};
                    set.Entries.Add(pkg);return pkg;
                }
                var one=Add("Lab.A");var two=Add("Lab.B");var framework=Add("Lab.F","1","应用框架");
                var first=Blob(one.Location,"资源.bin",4096);
                Blob(two.Location,"独占.bin",12288);
                Blob(framework.Location,"运行库.bin",16384);
                Require(CreateHardLinkW(Path.Combine(two.Location,"相同资源.bin"),first,IntPtr.Zero));
                Require(CreateHardLinkW(Path.Combine(one.Location,"已有引用.bin"),same,IntPtr.Zero));
                set.Entries.Add(new RegisteredPackage{Location=Path.Combine(apps,"missing"),FullName="missing",Family="missing"});
                set.Entries.Add(new RegisteredPackage{Location=Path.Combine(Dir("范围外"),@"WindowsApps\other"),FullName="other",Family="other"});
                void More()=>snap=idx.Update(snap,disk.Id,db.Preferences(),default,testRoot:root,registered:set);
                var probe=idx.VerifySpace(V(),set,default,false);
                Eq(probe.ExtraFiles,3);Eq(probe.Aliases,1);Eq(probe.Overlap,1);Eq(probe.ExtraBytes,32768L);
                Eq(db.ReadSnapshot().Drive(disk.Id).Revision,V().Revision);
                More();Eq(V().Files,4L);Eq(V().Measured,40960L);
                Require(V().Changes.Comparable);Eq(V().Changes.CoveredBytes,32768L);
                var bridge=idx.BrowsePage(new NavFrame{Volume=disk.Id,Path=apps,Size=10},V(),default);
                Require(bridge.Total>=2 && bridge.Note.Contains("已登记"));
                Eq(V().Packages.Covered,3);Eq(V().Packages.Unreadable,1);Eq(V().Packages.Bytes,32768L);
                Require(V().Breakdown.Any(p=>p.Kind==Kind.Shared && p.Role=="应用框架"));
                var after=idx.VerifySpace(V(),set,default,false);
                Eq(after.ExtraBytes,0L);Eq(after.Overlap,4);
                More();Eq(V().Measured,40960L);Eq(V().Changes.CoveredBytes,0L);
                var reload=idx.Update(snap,disk.Id,db.Preferences(),default,metadataOnly:true,testRoot:root);
                Eq(reload.Drive(disk.Id).Measured,V().Measured);snap=reload;
                set.Entries.Remove(two);
                var replacement=Add("Lab.B","2");Blob(replacement.Location,"升级.bin",20480);
                More();Eq(V().Measured,49152L);
                set.Entries.Clear();More();Eq(V().Measured,8192L);Eq(V().Files,1L);
                Require(File.Exists(first) && File.Exists(same));
            });
            Case("A07 • 自身主库、索引、日志和备份分列，硬链接与 WAL 轮转不重复",()=>
            {
                string root=Dir("含数据库"),area=MakeFolder(root,"本机数据");
                var outside=Blob(root,"原计费.dat",4096);
                using var db=new Store(area);
                var idx=new FileIndex(db);var disk=Ntfs.VolumeAt(root);
                var snap=idx.Update(new Snapshot{Volumes={disk}},disk.Id,db.Preferences(),default,full:true,testRoot:root);
                var v=snap.Drive(disk.Id);
                string history="index-"+Guid.NewGuid().ToString("N")+".db";
                var backup=Blob(area,"before-v3-20261224012012000-"+Guid.NewGuid().ToString("N")+".db",12288);
                var log=Blob(area,history+"-wal",8192);
                Require(CreateHardLinkW(Path.Combine(area,history),outside,IntPtr.Zero));
                var a=idx.VerifySpace(v,new PackageCatalog(),default,false);
                Eq(a.Own.Archives,12288L);Eq(a.Own.AlreadyCounted,4096L);
                Require(a.Own.Journals>=8192 && a.Own.Main>0 && a.Own.Index>0 && a.Health.Contains("通过"));
                Eq(a.Own.Additional,a.Own.Main+a.Own.Index+a.Own.Journals+a.Own.Archives);
                File.Delete(log);
                var b=idx.VerifySpace(v,new PackageCatalog(),default,false);
                Require(b.Own.Journals<a.Own.Journals && File.Exists(backup));
                Eq(db.ReadSnapshot().Drive(disk.Id).Revision,v.Revision);
                Eq(idx.Pending(disk.Id).Length,0);
            });
            Case("A08 • 初始化、拒绝访问、文件共享冲突、不同存储卷和可选诊断取消",()=>
            {
                var noName=System.Runtime.InteropServices.Marshal.GetExceptionForHR(unchecked((int)0x80070490));
                Require(PackageCatalog.OptionalField(noName));
                Require(!PackageCatalog.OptionalField(new OperationCanceledException()));
                Require(ShadowEvidence.Failure(0x80041014).Contains("初始化"));
                Require(ShadowEvidence.Failure(0x80041003).Contains("无权"));
                Require(Ntfs.Message(5)!=Ntfs.Message(32) && Ntfs.Message(32)!=Ntfs.Message(33));
                var id=Guid.NewGuid().ToString("B");
                Require(ShadowEvidence.SameVolume(@"\\?\Volume"+id+"-1234","Win32_Volume.DeviceID=Volume"+id));
                Require(!ShadowEvidence.SameVolume(@"\\?\Volume"+id,"Volume"+Guid.NewGuid().ToString("B")));
                var token=new CancellationToken(true);
                Require(token.IsCancellationRequested);
                string path=Dir("取消核对");
                using var db=new Store(Dir("取消库"));var idx=new FileIndex(db);
                var disk=Ntfs.VolumeAt(path);
                var d=idx.Update(new Snapshot{Volumes={disk}},disk.Id,db.Preferences(),default,full:true,testRoot:path).Drive(disk.Id);
                try {idx.VerifySpace(d,new PackageCatalog(),token,false);throw new Exception("预期取消");}
                catch(OperationCanceledException){}
                Eq(db.ReadSnapshot().Drive(disk.Id).Revision,d.Revision);
            });
        }
    }
}
