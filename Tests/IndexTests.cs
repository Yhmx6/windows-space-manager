using System;
using System.Linq;
using System.Threading;
using System.IO;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class StopAtAnalysis:IProgress<ProgressInfo>
        {
            internal readonly CancellationTokenSource Stop=new CancellationTokenSource();
            public void Report(ProgressInfo info){if(info.Stage=="准备归属分析")Stop.Cancel();}
        }
        private static void IndexTests()
        {
            var vol=Ntfs.VolumeAt(Root);
            var root=Dir("索引样本");
            var a=Dir(@"索引样本\程序甲");
            var b=Dir(@"索引样本\程序乙");
            var c=Dir(@"索引样本\共用目录");
            var one=Blob(a,"内容.bin");var alias=Path.Combine(b,"引用.bin");
            Require(CreateHardLinkW(Path.Combine(a,"本地别名.bin"),one,IntPtr.Zero));
            Require(CreateHardLinkW(alias,one,IntPtr.Zero));
            var shared=Blob(c,"引擎.bin",131072);
            var u=Blob(root,"待确认.bin",8192);
            var photo=Blob(root,"图像.jpg",16384);
            var data=new Snapshot{Volumes={vol},Apps={Fixture("程序甲",a,vol),Fixture("程序乙",b,vol),Fixture("工具甲",c,vol),Fixture("工具乙",c,vol)}};
            using var store=new Store(Dir("索引数据库"));
            var index=new FileIndex(store);
            var prefs=store.Preferences();
            Snapshot Scan(bool full,params string[] dirs)=>index.Update(data,vol.Id,prefs,default,full:full,changed:dirs,testRoot:root);
            Case("IDX-01 • 三条硬链接与两个所有者，只记一个实体",()=>
            {
                data=Scan(true);
                var disk=data.Drive(vol.Id);
                Eq(disk.Shared,196608L);Eq(disk.ConflictBytes,131072L);
                Eq(disk.Files,4L);Eq(disk.Measured,221184L);Eq(disk.PendingBytes,8192L);
                Eq(disk.Breakdown.Sum(p=>p.Bytes),disk.Measured);
                using var sql=index.Read();
                Eq(sql.Long("SELECT count(*) FROM entry WHERE k=$0",Ntfs.TryTag(one)),3L);
                Eq(sql.Long("SELECT count(*) FROM entry WHERE k=$0 AND bill>0",Ntfs.TryTag(one)),1L);
            });
            Case("IDX-07 • 从另一个硬链接写入，主记账路径也更新大小",()=>
            {
                using(var append=new FileStream(alias,FileMode.Append,FileAccess.Write))append.Write(new byte[16384],0,16384);
                data=Scan(false,b);
                long expected=Ntfs.Fact(one).Allocated;
                long actual=data.Drive(vol.Id).Shared-131072;
                using(var reset=new FileStream(alias,FileMode.Open,FileAccess.Write))reset.SetLength(65536);
                data=Scan(true);
                Eq(actual,expected);
            });
            Case("IDX-02 • 共用目录更正、撤销与守恒",()=>
            {
                var rule=new ReviewRule{Volume=vol.Id,Key=Ntfs.TryTag(c),Subtree=true,Owner=data.Apps[2].Id,Title="工具甲",Kind=Kind.App,Batch="one"};
                store.SaveReviews(new[]{rule});
                data=Scan(false);
                Eq(data.Drive(vol.Id).Shared,65536L);Eq(data.Drive(vol.Id).Measured,221184L);
                Eq(data.Apps[2].SizeOn(),(long?)131072);
                Eq(store.UndoReviews("one").Length,1);data=Scan(false);
                Eq(data.Drive(vol.Id).Shared,196608L);
                Require(File.Exists(shared));
            });
            Case("REF-02 • 删除一个链接、外部移动并还原，增量与完整核对相同",()=>
            {
                File.Delete(alias);
                var moved=Path.Combine(b,"图像.jpg");
                File.Move(photo,moved);
                data=Scan(false,b,root);
                Eq(data.Drive(vol.Id).Files,4L);Eq(data.Drive(vol.Id).Shared,131072L);
                Eq(data.Apps[0].SizeOn(),(long?)65536);
                Eq(data.Apps[1].SizeOn(),(long?)16384);
                var expected=data.Drive(vol.Id).Measured;
                File.Move(moved,photo);
                data=Scan(false,b,root);Eq(data.Drive(vol.Id).Measured,expected);
                var check=Scan(true);
                Eq(check.Drive(vol.Id).Measured,expected);data=check;
            });
            Case("IDX-03 • 取消、失败代、缺失主库指针、重启安全恢复",()=>
            {
                var last=data.Drive(vol.Id);
                using(var db=index.Write())
                {
                    db.Exec("INSERT INTO scan(vol,root,full) VALUES($0,$1,0)",vol.Id,root);
                    db.Begin();
                    db.Exec("DELETE FROM entry WHERE g=$0",last.Generation);
                    // 未提交事务退出连接，模拟索引写入中断。
                }
                try{index.Update(data,vol.Id,prefs,new CancellationToken(true),full:true,testRoot:root);throw new Exception();}
                catch(OperationCanceledException){}
                var old=data.Copy();old.Drive(vol.Id).Generation=0;old.Drive(vol.Id).Measured=0;index.Restore(old);
                Eq(old.Drive(vol.Id).Measured,last.Measured);Eq(old.Drive(vol.Id).Generation,last.Generation);
                Require(old.Drive(vol.Id).NeedsCheck);
                data=Scan(true);
                using var sql=index.Read();Eq(sql.Text("PRAGMA quick_check"),"ok");
            });
            Case("REF-05 • 离线期间的子树新增和改名，持久化变更重放",()=>
            {
                string original=Dir(@"索引样本\新增\多层");
                Blob(original,"新增.txt",32768);
                index.MarkDirty(vol.Id,new[]{root},1);
                data=Scan(false);
                Eq(data.Drive(vol.Id).Files,5L);Eq(index.Pending(vol.Id).Length,0);
                var before=data.Drive(vol.Id).Measured;
                Directory.Move(Path.GetDirectoryName(original),Path.Combine(root,"改名"));
                data=Scan(false,root);Eq(data.Drive(vol.Id).Measured,before);
                File.Delete(u);data=Scan(false,root);Eq(data.Drive(vol.Id).PendingBytes,0L);
                var priorSize=data.Drive(vol.Id).Measured;
                data=Scan(true);Eq(priorSize,data.Drive(vol.Id).Measured);
            });
            Case("REF-07 • 实际目录监听、忽略数据目录、丢失历史时降级",()=>
            {
                using var feed=new ChangeFeed(vol,store.DirectoryPath,root);
                var stamp=feed.Epoch;feed.Acknowledge(stamp);Require(feed.Reliable);
                var extra=Blob(root,"监听.txt",8192);
                Require(SpinWait.SpinUntil(()=>feed.HasPending,3000));
                Require(feed.Take(true).Any(p=>Ntfs.Same(p,root)));
                feed.Lost();feed.Acknowledge(stamp);Require(!feed.Reliable);
                File.Delete(extra);
            });
            Case("IDX-05 • 新版空间图不重复累计应用、共享和差额",()=>
            {
                var disk=data.Drive(vol.Id);
                var view=new DriveData(disk,data,prefs);
                Eq(view.Groups.Sum(x=>x.Bytes??0),disk.Used);
                Eq(view.Group(Kind.Shared).Bytes,(long?)disk.Shared);
                long reserved=UsageSplit.ReserveOf(disk)??0;
                Eq(view.Group(Kind.Residual)?.Bytes??0,disk.Used-disk.Measured-reserved);
                Eq(view.Group(Kind.System)?.Bytes??0,disk.Breakdown.Where(x=>x.Kind==Kind.System).Sum(x=>x.Bytes)+reserved);
                Eq(view.PrimaryBytes+view.Split.Other,disk.Used);
            });
            Case("IDX-09 • 已写暂存代时取消，模拟 SQLite 写满后仍读到原代",()=>
            {
                var cancel=new StopAtAnalysis();
                long before=data.Drive(vol.Id).Generation;
                try
                {
                    index.Update(data,vol.Id,prefs,cancel.Stop.Token,cancel,full:true,testRoot:root);
                    throw new Exception("应取消");
                }
                catch(OperationCanceledException){}
                Require(cancel.Stop.IsCancellationRequested);
                using(var sql=index.Write())
                {
                    Eq(FileIndex.Head(sql,vol.Id),before);
                    Require(sql.Long("SELECT count(*) FROM scan WHERE g>$0",before)>0);
                    long pages=sql.Long("PRAGMA page_count");
                    sql.Exec("PRAGMA max_page_count="+pages);
                    bool full=false;
                    try
                    {
                        sql.Begin();
                        sql.Exec("DELETE FROM head");
                        sql.Exec("INSERT INTO ai_cache VALUES('capacity',zeroblob(4194304),0)");
                        sql.Commit();
                    }
                    catch(SqliteException ex) when(ex.SqliteErrorCode==13){full=true;}
                    Require(full,"未复现 SQLITE_FULL");
                }
                using(var check=index.Read())Eq(FileIndex.Head(check,vol.Id),before);
                data=Scan(true);Require(data.Drive(vol.Id).Generation>before);
            });
            Case("IDX-11 • 原生 SQLite 长查询响应取消，连接能安全回收",()=>
            {
                using var sql=index.Read();using var stop=new CancellationTokenSource();
                using var registration=sql.CancelOn(stop.Token);
                var timer=System.Diagnostics.Stopwatch.StartNew();
                stop.CancelAfter(45);
                bool stopped=false;
                try {sql.Long("WITH RECURSIVE t(x) AS (VALUES(1) UNION ALL SELECT x+1 FROM t WHERE x<100000000) SELECT sum(x) FROM t");}
                catch(OperationCanceledException){stopped=true;}
                Require(stopped && timer.ElapsedMilliseconds<3000,"取消信号未打断 SQL 读取");
            });
            Case("IDX-12 • 子树遍历必须使用卷和父目录复合索引",()=>
            {
                using var sql=index.Read();
                var trace=new List<string>();
                sql.Read(@"EXPLAIN QUERY PLAN WITH RECURSIVE branch(n) AS (VALUES(1) UNION ALL SELECT e.n FROM branch b
CROSS JOIN entry e INDEXED BY by_parent ON e.g=1 AND e.p=b.n AND e.folder=1) SELECT count(*) FROM branch",r=>trace.Add(r.GetString(3)));
                Require(trace.Any(x=>x.Contains("by_parent") && x.Contains("g=? AND p=?")),string.Join(" ",trace));
            });
            Case("IDX-08 • 损坏索引时保留原文件、偏好和主库",()=>
            {
                using var safe=new Store(Dir("损坏恢复"));
                safe.SavePreference(new Preference{Id="retained",Keep=true});
                var idx=new FileIndex(safe);
                var old=idx.FileName;
                File.WriteAllText(old,"unrecognized sqlite data");
                Require(idx.RecoverIfDamaged());
                Require(idx.FileName!=old && File.ReadAllText(old)=="unrecognized sqlite data");
                Require(safe.Preferences()["retained"].Keep);Eq(safe.Integrity(),"ok");
                Require(!idx.RecoverIfDamaged());
            });
            Case("REL-01 • v2 主库事务升级与可验证备份",()=>
            {
                string legacy=Dir("迁移样本");
                using(var db=new Store(legacy)){db.SaveSnapshot(data);db.SavePreference(new Preference{Id="p",Tags="保留",Keep=true});}
                using(var c1=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(legacy,"space.db"),Pooling=false}.ToString()))
                {
                    c1.Open();using var cmd=c1.CreateCommand();cmd.CommandText="DROP TABLE review_log;PRAGMA user_version=2";cmd.ExecuteNonQuery();
                }
                using var now=new Store(legacy);
                Require(now.Preferences()["p"].Keep);Eq(now.Integrity(),"ok");
                Eq(now.ReadSnapshot().Apps.Count,4);Eq(now.Reviews().Count,0);Eq(Directory.GetFiles(legacy,"before-v4-*.db").Length,1);
            });
        }
    }
}
