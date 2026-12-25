using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void CrossIndexTests()
        {
            Case("IDX-06 • 两个隔离 NTFS 卷的项目合并、关联、复制与移除，以及单盘复核",()=>
            {
                var a=Dir("甲卷");
                var destination=Path.Combine(SecondaryRoot,"WSM-Index-QA-"+RunId);
                if(Directory.Exists(destination) || File.Exists(destination))throw new IOException("样本目录不可复用。");
                Directory.CreateDirectory(destination);
                string stamp=Ntfs.TryTag(destination);
                string copy=Path.Combine(destination,"测试镜头.mov");
                string image=Path.Combine(destination,"工作资料.psd");
                string copyKey="",imageKey="";
                try
                {
                    var dir=MakeFolder(a,"独立工程");MakeFolder(dir,"素材");Blob(dir,"演示.drp",4096);
                    string video=Blob(Path.Combine(dir,"素材"),"演示.mov",131072);
                    var v=Ntfs.VolumeAt(a);var w=Ntfs.VolumeAt(destination);
                    Require(v.Id!=w.Id);
                    var data=new Snapshot{Volumes={v,w}};
                    using var db=new Store(Dir("跨盘库"));
                    var idx=new FileIndex(db);
                    var prefs=db.Preferences();
                    data=idx.Update(data,v.Id,prefs,default,full:true,testRoot:a);
                    long count=data.Drive(v.Id).Measured;
                    var project=data.Drive(v.Id).Breakdown.Single(p=>p.Kind==Kind.Project);
                    using(var stream=new FileStream(image,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read))stream.Write(new byte[16384],0,16384);
                    imageKey=Ntfs.TryTag(image);
                    data=idx.Update(data,w.Id,prefs,default,full:true,testRoot:destination);
                    long size=data.Drive(w.Id).Measured;
                    db.SaveReviews(new[]{new ReviewRule{Volume=w.Id,Key=imageKey,Kind=Kind.Project,Owner=project.Owner,Title=project.Title,Role="工程文件",Batch="merge"}});
                    data=idx.Update(data,w.Id,prefs,default,metadataOnly:true,testRoot:destination);
                    Eq(idx.Connections(project.Owner).Where(x=>x.Owner==project.Owner).Sum(x=>x.Bytes),count+size);
                    Eq(data.Drive(w.Id).Breakdown.Single().Bytes,size);
                    File.Copy(video,copy,false);copyKey=Ntfs.TryTag(copy);
                    data=idx.Update(data,w.Id,prefs,default,changed:new[]{destination},testRoot:destination);
                    Eq(data.Drive(v.Id).Measured,count);Eq(data.Drive(w.Id).Measured,size+131072);
                    Eq(data.Drive(v.Id).Revision,1L);
                    var other=MakeFolder(a,@"WindowsApps\Remote_1.0");
                    Blob(other,"组件.dat",4096);
                    var packages=new PackageCatalog();
                    packages.Entries.Add(new RegisteredPackage{Family="Remote_xyz",FullName="Remote_1.0",Location=other,Title="跨盘组件"});
                    var outside=idx.VerifySpace(data.Drive(w.Id),packages,default,false);
                    Eq(outside.ExtraFiles,0);Eq(outside.ExtraBytes,0L);
                    var inside=idx.VerifySpace(data.Drive(v.Id),packages,default,false);
                    Eq(inside.ExtraFiles,1);Eq(inside.ExtraBytes,4096L);
                    Console.WriteLine("A06b 包位置只计入实际所属的本机 NTFS 卷。");
                    Require(Ntfs.Under(video,Root));File.Delete(video);
                    data=idx.Update(data,v.Id,prefs,default,changed:new[]{Path.GetDirectoryName(video)},testRoot:a);
                    Eq(data.Drive(v.Id).Measured,count-131072);Eq(data.Drive(w.Id).Measured,size+131072);
                    Eq(idx.Search(new NavFrame{Size=9,Query="测试镜头"},data,prefs,default).Items.Single().Volume,w.Id);
                    Eq(idx.Search(new NavFrame{Size=9,Query="独立工程"},data,prefs,default).Items.Count(x=>x.Mode=="places"),2);
                }
                finally
                {
                    if(stamp!="" && Ntfs.SafeParents(destination,out _) && Ntfs.TryTag(destination)==stamp)
                    {
                        if(copyKey!="" && Ntfs.TryTag(copy)==copyKey)File.Delete(copy);
                        if(imageKey!="" && Ntfs.TryTag(image)==imageKey)File.Delete(image);
                        if(!Directory.EnumerateFileSystemEntries(destination).Any())Directory.Delete(destination);
                    }
                }
            });
        }
    }
}
