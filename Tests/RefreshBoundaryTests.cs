using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class ScopeProgress : IProgress<ProgressInfo>
        {
            public string Message = "";
            public void Report(ProgressInfo p) { if (p.Stage == "核对变化的目录") Message = p.Detail; }
        }

        private static void RefreshBoundaries()
        {
            var app = IsolatedApp();
            var root = Dir("队列与中断");
            string quiet = MakeFolder(root,"单独目录"), hot = MakeFolder(root,@"热点\子目录");
            string file = Blob(quiet, "未改.bin", 4096);
            var disk = Ntfs.VolumeAt(root);
            var db = new Store(Dir("队列状态"));
            db.SaveSnapshot(new Snapshot { Volumes={disk} });
            var win = QAWindow(db);
            string id = disk.Id;
            Volume V() => win.Data.Drive(id);
            void Finish(Task task)
            {
                SpinUntil(() => task.IsCompleted,20000);
                task.GetAwaiter().GetResult();
                Pump(65);
            }
            try
            {
                win.IsolateIndex(new Dictionary<string,string>{{id,root}});
                Finish(win.RefreshAll());
                Case("A02b • 热点独立退避、持续三十秒、静止后收敛、忽略自身和重复事件", () =>
                {
                    long ms=0;
                    using var feed = new ChangeFeed(disk, db.DirectoryPath, root, () => ms);
                    feed.Acknowledge(feed.Epoch);
                    feed.Queue(Path.Combine(db.DirectoryPath,"index.db-wal"));
                    Require(!feed.HasPending);
                    feed.Queue(file);
                    for (int second=0;second<30;second++)
                    {
                        ms = second * 1000;
                        for(int j=0;j<100;j++) feed.Queue(Path.Combine(hot,"A.tmp"));
                        var paths=feed.Take(false);
                        if (second == 3) Eq(paths.Single(),quiet); else Eq(paths.Length,0);
                    }
                    ms=30000; Eq(feed.Take(false).Single(),hot);
                    feed.Queue(Path.Combine(hot,"A.tmp")); ms=32999; Eq(feed.Take(false).Length,0);
                    ms=33000;Eq(feed.Take(false).Single(),hot);
                    feed.Requeue(new[]{hot}); ms+=3500;Eq(feed.Take(false).Length,0);
                    Eq(feed.Take(true).Single(),hot);
                    var stamp=feed.Epoch;
                    for(int i=0;i<=2048;i++)feed.Queue(Path.Combine(root,"变化"+i,"记录"));
                    feed.Acknowledge(stamp);
                    Require(!feed.Reliable && feed.Count<=2048);
                });
                Case("A02d • 错峰变更按卷合并，不丢目录，主动刷新不等待", () =>
                {
                    long ms=0;int sent=0;
                    using var feed = new ChangeFeed(disk, db.DirectoryPath, root, () => ms);
                    var received=new HashSet<string>(Info.CI);
                    for(int i=0;i<68;i++)
                    {
                        ms=i*1000;
                        if(i<60)feed.Queue(Path.Combine(root,"写入"+i,"a.txt"));
                        var paths=feed.TakeForPublication();
                        if(paths.Length>0)sent++;
                        received.UnionWith(paths);
                    }
                    Eq(received.Count,60);Require(sent<=11 && !feed.HasPending);
                    feed.Queue(file);Eq(feed.Take(true).Single(),quiet);
                    Console.WriteLine("COALESCE staggered=60 delivered="+received.Count+" publications="+sent);
                });
                Case("A03a • 按卷合并请求，操作和 F5 语义不丢失", () =>
                {
                    var q=new RefreshCoordinator();
                    q.Add("b",RefreshOrigin.Watcher,new[]{root});
                    q.Add("a",RefreshOrigin.Watcher,new[]{hot,hot.ToUpperInvariant(),hot+"\\",quiet});
                    q.Add("a",RefreshOrigin.Operation,new[]{file});
                    q.Add("a",RefreshOrigin.User);
                    var r=q.Take();
                    Require(r.Manual && r.Operation && !r.Full && !r.Automatic);
                    Eq(r.Paths.Count,2); Eq(r.Objects.Single(),file); Eq(q.Take().Volume,"b");
                    q.Add("a",RefreshOrigin.Operation,new[]{file});
                    q.Add("*",RefreshOrigin.FullScan);
                    var combined=q.Take(); Require(combined.Operation && combined.Full && combined.Manual);
                });
                Case("A03b • 内存和已存范围去重，浅层父目录不吞掉子目录", () =>
                {
                    var sub=MakeFolder(quiet,"子层");
                    Blob(sub,"新.dat",4096);
                    Finish(win.RefreshDisk(V(),new[]{quiet},RefreshOrigin.Directory));
                    using var scratch = new Store(Dir("报告计数"));
                    var index = new FileIndex(scratch);
                    var seed=index.Update(new Snapshot{Volumes={disk}},id,scratch.Preferences(),default,full:true,testRoot:root);
                    var paths=new[]{quiet,sub,quiet+"\\",sub.ToUpperInvariant(),Path.Combine(quiet,"不存在")};
                    index.MarkDirty(id,paths,2);
                    var report=new ScopeProgress();
                    var data=index.Update(seed,id,scratch.Preferences(),default,report,changed:paths,testRoot:root);
                    Eq(data.Drive(id).LastScopeCount,2);
                    Require(report.Message.EndsWith("2 处"),report.Message);
                    Eq(index.Pending(id).Length,0);
                    using var sql=index.Read();
                    var plan=new List<string>();
                    sql.Read("EXPLAIN QUERY PLAN "+LocalClassifier.PlatformQuery,r=>plan.Add(r.GetString(3)),data.Drive(id).Generation);
                    Require(plan.Any(x=>x.Contains("by_platform")));
                    Console.WriteLine("PLATFORM QUERY "+string.Join(" ",plan));
                });
                Case("A03c • 活跃后台任务期间排入 F5，短任务不闪烁，关闭自动后操作仍复查",()=>
                {
                    int pops=0;
                    win.ProgressArea.IsVisibleChanged+=(s,e)=>{if(win.ProgressArea.IsVisible)pops++;};
                    long rev=V().Revision;
                    var file2=Blob(hot,"一.bin",8192);
                    using(var locked=win.Index.Write())
                    {
                        locked.Begin();
                        var background=win.RefreshDisk(V(),new[]{hot},RefreshOrigin.Watcher);
                        SpinUntil(()=>win.Synchronizing);
                        var manual=win.RefreshDisk(V());
                        Require(!win.Busy && !win.ProgressArea.IsVisible);
                        locked.Commit();
                        Finish(Task.WhenAll(background,manual));
                    }
                    Require(V().Revision>=rev+2);
                    int before=pops;
                    Finish(win.Run("快速操作",(ct,p)=>"OK",delayMs:500));
                    Pump(560);Eq(pops,before);
                    win.Db.Toggle("watchIndex",false);
                    long measured=V().Measured;
                    var extra=Blob(hot,"二.bin",16384);
                    Finish(win.RefreshDisk(V(),new[]{extra}));
                    Eq(V().Measured,measured+Ntfs.Fact(extra).Allocated);
                    Eq(pops,before);
                    win.Db.Toggle("watchIndex",true);
                });
                Case("A03d • F5 耗时增长可取消，保留原发布代，重试后核实", () =>
                {
                    long old=V().Revision,gen=V().Generation;
                    using(var l=win.Index.Write())
                    {
                        l.Begin();
                        var task=win.RefreshDisk(V());
                        SpinUntil(()=>win.ProgressArea.IsVisible);
                        Require(win.CancelWork.IsEnabled);Click(win.CancelWork);
                        l.Commit();Finish(task);
                    }
                    Eq(V().Revision,old);Eq(V().Generation,gen);
                    Require(V().NeedsCheck && !win.ProgressArea.IsVisible);
                    Finish(win.RefreshDisk(V()));Require(V().Generation>gen && win.TestFeed(id).Reliable);
                });
                Case("A04 • 监听失去连续性时处理已知范围，不假报同步，不执行后台全扫", () =>
                {
                    var feed=win.TestFeed(id);
                    var gen=V().Generation;
                    feed.Lost();
                    var f=Blob(hot,"缺口后的文件.bin",4096);
                    Finish(win.RefreshDisk(V(),new[]{hot},RefreshOrigin.Watcher));
                    Eq(V().Generation,gen);Require(V().NeedsCheck && !feed.Reliable);
                    Require(V().CheckNote.Contains("补充"));
                    long old=V().Revision;
                    for(int i=0;i<5;i++)win.FlushVolumeChanges();
                    Pump(200);
                    Eq(V().Revision,old);
                    V().Online=false;
                    win.FlushVolumeChanges(); Pump();
                    Eq(V().Generation,gen);
                    V().Online=true;
                    Finish(win.RefreshDisk(V()));
                    Require(V().Generation>gen && win.TestFeed(id).Reliable);
                    Require(File.Exists(f) && !V().NeedsCheck);
                    Eq(db.Jobs().Count,0);
                });
            }
            finally { win.ForceExit();Pump();app.Shutdown(); }
        }
    }
}
