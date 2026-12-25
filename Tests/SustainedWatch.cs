using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void SustainedWatch()
        {
            var app=IsolatedApp();
            var home=Dir("持续变更");
            var hot=MakeFolder(home,"工作日志");
            var other=MakeFolder(home,"相册");
            string log=Blob(hot,"active.bin",4096);
            var disk=Ntfs.VolumeAt(home);
            var store=new Store(Dir("持续索引"));
            store.SaveSnapshot(new Snapshot{Volumes={disk}});
            var win=QAWindow(store);
            var loop=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(175)};
            loop.Tick+=(s,e)=>win.FlushVolumeChanges();
            try
            {
                win.IsolateIndex(new Dictionary<string,string>{{disk.Id,home}});
                var initial=win.RefreshAll();
                SpinUntil(()=>initial.IsCompleted,15000);initial.GetAwaiter().GetResult();
                Case("A02c • 真实持续写入超过 30 秒，其他目录单独收敛，不阻挡前台",()=>
                {
                    string id=disk.Id;
                    Volume Latest()=>win.Data.Drive(id);
                    int bars=0;
                    var generation=Latest().Generation;
                    long startRev=Latest().Revision;
                    win.ProgressArea.IsVisibleChanged+=(s,e)=>{if(win.ProgressArea.IsVisible)bars++;};
                    win.ToastBox.Visibility=Visibility.Collapsed;
                    var watch=Stopwatch.StartNew();
                    long coldAt=0,hotAt=0;
                    int writes=0;
                    loop.Start();
                    string cold=Blob(other,"照片.png",12288);
                    while(watch.ElapsedMilliseconds<33100)
                    {
                        using(var append=new FileStream(log,FileMode.Append,FileAccess.Write,FileShare.ReadWrite))
                            append.Write(new byte[4096],0,4096);
                        writes++;
                        Pump(340);
                        if(coldAt==0 && Latest().Files==2)coldAt=watch.ElapsedMilliseconds;
                        if(hotAt==0 && Latest().Measured>16384)hotAt=watch.ElapsedMilliseconds;
                        Require(!win.Busy && win.ProgressArea.Visibility==Visibility.Collapsed);
                    }
                    long finish=watch.ElapsedMilliseconds;
                    var bytes=Ntfs.Fact(log).Allocated+Ntfs.Fact(cold).Allocated;
                    SpinUntil(()=>Latest().Measured==bytes && !win.Synchronizing && !win.TestFeed(id).HasPending,10000);
                    Console.WriteLine($"HOT writes={writes} durationMs={finish} quietDirAtMs={coldAt} hotDirAtMs={hotAt} settledAfterMs={watch.ElapsedMilliseconds-finish} batches={Latest().Revision-startRev} bars={bars}");
                    Require(coldAt>=2500 && coldAt<10000);
                    Require(hotAt>=29000 && hotAt<33000);
                    Eq(bars,0);Eq(Latest().Generation,generation);
                    Eq(Latest().Measured,bytes);
                    Require(Latest().Revision-startRev<=4 && !win.ToastBox.IsVisible);
                });
            }
            finally{loop.Stop();win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
