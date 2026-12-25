using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static long LengthOrZero(string path)
        {
            try{return new FileInfo(path).Length;}catch{return 0;}
        }
        private static void IndexScale()
        {
            var app=IsolatedApp();
            try
            {
                foreach(var count in new[]{10000,100000,2000000})
                {
                    Case("PERF • 索引、局部更新与查询 "+count.ToString("N0"),()=>
                    {
                        string root=Dir("容量样本-"+count);
                        string local=MakeFolder(root,"实际增量");
                        var source=new Snapshot{Volumes={Ntfs.VolumeAt(root)}};
                        using var db=new Store(Dir("规模库-"+count));
                        var idx=new FileIndex(db);
                        var prefs=db.Preferences();var vol=source.Volumes.Single();
                        double peak=0,worst=0;long wal=0;int ticks=0;
                        var beats=new List<double>();int gc2=GC.CollectionCount(2),maxGC=0;string phase="insert",maximumAt="",peakAt="";
                        var clock=Stopwatch.StartNew();var prev=clock.Elapsed.TotalMilliseconds;
                        var timer=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(50)};
                        var process=Process.GetCurrentProcess();
                        timer.Tick+=(s,e)=>
                        {
                            var now=clock.Elapsed.TotalMilliseconds;double interval=now-prev;beats.Add(interval);
                            if(interval>worst){maximumAt=phase;maxGC=GC.CollectionCount(2)-gc2;}
                            gc2=GC.CollectionCount(2);worst=Math.Max(worst,interval);prev=now;
                            process.Refresh();double working=process.WorkingSet64/1048576d;
                            if(working>peak){peakAt=phase;peak=working;}
                            wal=Math.Max(wal,LengthOrZero(idx.FileName+"-wal"));ticks++;
                        };
                        timer.Start();
                        var task=Task.Run(()=>
                        {
                            var time=Stopwatch.StartNew();
                            using var sql=idx.Write();
                            long epoch=DateTime.UtcNow.Ticks;
                            sql.Exec("INSERT INTO scan(vol,root,full) VALUES($0,$1,$2)",vol.Id,root,epoch);
                            long g=sql.Long("SELECT last_insert_rowid()");
                            sql.Begin();
                            var home=ScanPath.From(root,Ntfs.Fact(root));home.Id=1;home.Insert(sql,g);
                            var real=ScanPath.From(local,Ntfs.Fact(local));real.Id=2;real.Parent=1;real.Depth=1;real.Insert(sql,g);
                            int seq=2;int parent=0;
                            string[] ext={".txt",".bin",".mov",".ts",".pdf",".zip",".png",".dat",".wav",".docx"};
                            for(int i=0;i<count;i++)
                            {
                                if(i%100==0)
                                {
                                    var top=new ScanPath{Name="批次-"+i/100,Parent=1,Id=++seq,Key="folder-"+i,
                                        Directory=Path.Combine(root,"批次-"+i/100),Depth=1,Links=1,Flags=16};
                                    top.Insert(sql,g);parent=seq;
                                }
                                var fake=new FileFact(new FileKey(123,(ulong)i+1,0),3000,4096,epoch,epoch,epoch,32,1);
                                new ScanPath{Id=++seq,Parent=parent,Depth=2,Name="样本文件-"+i+ext[i%10],Key=fake.TagKey,
                                    Flags=fake.Flags,Bytes=4096,Logical=fake.Size,Changed=fake.Changed,Links=1}.Insert(sql,g);
                                if(i%2048==2047)
                                {
                                    sql.Commit();sql.Begin();
                                    if(i%131072==131071)Console.WriteLine("inserted="+(i+1)+" elapsed="+time.ElapsedMilliseconds);
                                }
                            }
                            var inserted=time.ElapsedMilliseconds;phase="classify";
                            sql.Commit();sql.Begin();FileIndex.BeginWork(sql);
                            var rules=new LocalClassifier(source,vol,root,prefs,db.Reviews());
                            FileIndex.Assign(sql,g,rules,new Definitions(sql,g),true,true,default,null);
                            vol.LastFull=vol.SweepTime=DateTime.UtcNow.Ticks;vol.Revision=1;vol.IndexRoot=root;
                            vol.RulesVersion=FileIndex.InputStamp(source,vol.Id,prefs,0);
                            phase="verify";FileIndex.Account(sql,g,source,vol,true);
                            Eq(vol.Measured,4096L*count);Eq(vol.Files,(long)count);
                            sql.Exec("UPDATE scan SET checked=$0,rev=1,doc=$1,stamp=$2 WHERE g=$3",vol.SweepTime,Info.Json(vol),vol.RulesVersion,g);
                            sql.Exec("INSERT INTO head VALUES($0,$1)",vol.Id,g);sql.Commit();
                            db.SaveSnapshot(source);sql.Checkpoint();
                            return (inserted,total:time.ElapsedMilliseconds);
                        });
                        try{SpinUntil(()=>task.IsCompleted,1800000);}finally{timer.Stop();}
                        var times=task.GetAwaiter().GetResult();
                        var w=Stopwatch.StartNew();
                        var saved=db.ReadSnapshot();idx.Restore(saved);
                        var restored=w.ElapsedMilliseconds;w.Restart();
                        Eq(vol.Breakdown.Sum(x=>x.Bytes),vol.Measured);
                        foreach(var item in vol.Breakdown.Where(x=>x.Owner.StartsWith("more:")).Take(1))
                        {
                            var more=idx.BrowsePage(new NavFrame{Volume=vol.Id,Owner=item.Owner,Category=item.Kind,Size=25,Bytes=item.Bytes},vol,default);
                            Eq(more.Total,count/100-FileIndex.PositionLimit);
                            Require(more.Items.Count==25);
                        }
                        w.Restart();
                        var page=idx.BrowsePage(new NavFrame{Size=20,Volume=vol.Id,Path=root,Mode="folder"},vol,default);
                        Eq(page.Total,count/100);var read=w.ElapsedMilliseconds;w.Restart();
                        var found=idx.Search(new NavFrame{Size=20,Volume=vol.Id,Query="样本文件-9999."},saved,prefs,default);
                        Eq(found.Total,1);var lookup=w.ElapsedMilliseconds;
                        w.Restart();
                        var media=idx.CategoryFiles(saved.Volumes,Kind.Media,0,20,default);
                        Eq(media.Rows.Count,20);Require(media.HasMore);
                        var topTime=w.ElapsedMilliseconds;w.Restart();
                        var later=idx.CategoryFiles(saved.Volumes,Kind.Media,200,20,default);
                        Eq(later.Rows.Count,20);Require(!later.Rows.Any(e=>media.Rows.Any(m=>e.Identity==m.Identity)));
                        var laterTime=w.ElapsedMilliseconds;w.Restart();
                        var picker=idx.BrowseCatalog(saved.Volumes,"批次-99/样本文件-9999.",0,20,default);
                        Eq(picker.Rows.Count,1);var pickTime=w.ElapsedMilliseconds;
                        Console.WriteLine($"CATALOG rows={count} top20Ms={topTime} next20Ms={laterTime} pathMs={pickTime}");
                        w.Restart();
                        var center=idx.AtPath(saved.Drive(vol.Id),local);
                        var links=idx.Relations(saved,center,default);
                        Console.WriteLine($"GRAPH rows={count} lookupMs={w.ElapsedMilliseconds} skipped={links.Skipped} limited={links.Limited}");
                        Blob(local,"增量.txt",8192);w.Restart();
                        var changed=idx.Update(saved,vol.Id,prefs,default,testRoot:root,changed:new[]{local});
                        long merge=w.ElapsedMilliseconds;
                        Eq(changed.Volumes[0].Measured,4096L*count+8192);
                        w.Restart();
                        var samples=idx.ReviewCandidates(changed,vol.Id,"balanced",0,15,default);
                        Require(samples.Length>0);
                        var suggest=w.ElapsedMilliseconds;
                        Console.WriteLine($"SCALE rows={count} insertMs={times.inserted} totalMs={times.total} sizeBytes={LengthOrZero(idx.FileName)} WALPeakBytes={wal} workingPeakMiB={peak:F1} peakAt={peakAt} restoreMs={restored} folderMs={read} searchMs={lookup} incrementalMs={merge} suggestionsMs={suggest} UI50MsWorstInterval={worst:F1} ticks={ticks}");
                        Require(ticks>0);
                        beats.Sort();Console.WriteLine($"HEARTBEAT rows={count} p95={beats[(int)(beats.Count*.95)]:F1} p99={beats[(int)(beats.Count*.99)]:F1} longestAt={maximumAt} Gen2DuringLongest={maxGC}");
                    });
                }
            }
            finally{app.Shutdown();}
        }
    }
}
