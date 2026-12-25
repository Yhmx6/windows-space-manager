using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void CrossFlow()
        {
            var app=IsolatedApp();
            var local=Dir("双盘索引流程");
            var target=Path.Combine(SecondaryRoot,"WSM-Flow-QA-"+RunId);
            Require(!File.Exists(target) && !Directory.Exists(target));
            Directory.CreateDirectory(target);
            var key=Ntfs.Fact(target).TagKey;
            var v=Ntfs.VolumeAt(local);var w=Ntfs.VolumeAt(target);
            var f1=Blob(local,"WSM-QA-文档-"+RunId+".pdf",16384);
            var f2=Blob(local,"WSM-QA-素材-"+RunId+".mov",65536);
            var first=Ntfs.Fact(f1).Allocated;var second=Ntfs.Fact(f2).Allocated;
            var db=new Store(Dir("双盘数据库"));
            db.SaveSnapshot(new Snapshot{Volumes={v,w}});
            var win=QAWindow(db);
            var sink=new DispatcherBin();
            var created=new Dictionary<string,string>();
            void Finish(Task task)
            {
                SpinUntil(()=>task.IsCompleted,30000);
                task.GetAwaiter().GetResult();Pump(90);
                Require(!win.Busy,"后台索引仍在执行。");
            }
            try
            {
                win.IsolateIndex(new Dictionary<string,string>{{v.Id,local},{w.Id,target}});
                Finish(win.RefreshAll());
                win.Db.Toggle("watchIndex",false);
                Eq(win.Data.Drive(v.Id).Measured,first+second);Eq(win.Data.Drive(w.Id).Measured,0L);
                Case("REF-06a • 操作完成清单触发两卷核对，系统回收样本还原后再计量",()=>
                {
                    var engine=new Transfers(db,new FilePolicy(win.Data,db.DirectoryPath),sink);
                    var job=Preview(engine,f1,WorkType.Move,target);
                    Finish(win.ExecutePlan(engine,job));
                    string path=job.Items[0].Target;
                    Require(Ntfs.Under(path,target) && File.Exists(path));
                    created[path]=Ntfs.Fact(path).TagKey;
                    Require(!File.Exists(f1));Eq(job.State,"已完成");
                    Require(job.IndexNote.Contains("已复核操作位置") && win.Db.Job(job.Id).IndexNote==job.IndexNote);
                    Eq(win.Data.Drive(v.Id).Measured,second);Eq(win.Data.Drive(w.Id).Measured,first);
                    sink.Bin.Restore();win.HideDrawer();
                    Require(File.Exists(f1));Pump(250);
                    Finish(win.RefreshDisk(win.Data.Drive(v.Id)));
                    Eq(win.Data.Drive(v.Id).Measured,first+second);
                    Eq(win.Data.Drive(w.Id).Measured,first);
                });
                Case("REF-06b • 复制成功、模拟源回收失败，两卷按实际存在的副本计量",()=>
                {
                    var engine=new Transfers(db,new FilePolicy(win.Data,db.DirectoryPath),new NoBin());
                    var job=Preview(engine,f2,WorkType.Move,target);
                    Finish(win.ExecutePlan(engine,job));
                    string path=job.Items[0].Target;
                    Require(Ntfs.Under(path,target) && File.Exists(path));
                    created[path]=Ntfs.Fact(path).TagKey;
                    Require(File.Exists(f2) && job.Items[0].Submitted && !job.Items[0].Recycled);
                    Eq(win.Data.Drive(v.Id).Measured,first+second);Eq(win.Data.Drive(w.Id).Measured,first+second);
                    Eq(win.Db.Jobs().Count,2);Require(UsesSystemHistory(win));
                });
            }
            finally
            {
                if(win.IsLoaded)win.ForceExit();Pump();
                sink.Bin.Restore();
                if(Ntfs.SafeParents(target,out _) && Ntfs.TryTag(target)==key)
                {
                    foreach(var file in created)
                        if(Ntfs.Under(file.Key,target) && Ntfs.TryTag(file.Key)==file.Value)File.Delete(file.Key);
                    if(!Directory.EnumerateFileSystemEntries(target).Any())Directory.Delete(target);
                }
                app.Shutdown();
            }
        }
    }
}
