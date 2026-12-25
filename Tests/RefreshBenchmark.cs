using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 相同的合成工作负载在两个版本中执行。只有测试入口不同，旧版程序文件保持原样。
        private static void RefreshBenchmark(bool oldBuild)
        {
            var app = IsolatedApp();
            var state = Dir("刷新观测库");
            var scope = Dir("刷新观测卷");
            var steamRoot = MakeFolder(scope, "Steam");
            var install = Path.Combine(steamRoot, "steam.exe");
            File.Copy(typeof(MainWindow).Assembly.Location, install);
            var package = MakeFolder(scope, @"WindowsApps\Lab.ShareTarget_1.0.0.0_x64__0123456789abc");
            var logo = Path.Combine(MakeFolder(package, "Assets"), "Square150x150Logo.png");
            var icons = new Snapshot { Apps = { new Installed { Name="演示图标" } } };
            AttachPreviewIcons(icons);
            File.Copy(icons.Apps[0].IconPath, logo);
            File.WriteAllText(Path.Combine(package,"AppxManifest.xml"),
                "<Package xmlns='http://schemas.microsoft.com/appx/manifest/foundation/windows10' xmlns:uap='http://schemas.microsoft.com/appx/manifest/uap/windows10'>" +
                "<Identity Name='Lab.ShareTarget' Version='1.0.0.0'/><Applications><Application Id='ShareTarget'><uap:VisualElements DisplayName='WorkBuddy' AppListEntry='none' Square150x150Logo='Assets\\Square150x150Logo.png'/></Application></Applications></Package>");
            var a = MakeFolder(scope, "持续写入");
            var b = MakeFolder(scope, "改名目标");
            var vol = Ntfs.VolumeAt(scope);
            var steam = Fixture("Steam",steamRoot,vol);
            steam.Exe = steam.IconPath = Path.Combine(steamRoot,"uninstall.exe");
            steam.Publisher = "Valve Corporation";
            var wb = Fixture("WorkBuddy", package, vol);
            wb.PackageFamily = "Lab.ShareTarget_0123456789abc";
            wb.Id = "msix:" + wb.PackageFamily;
            wb.Version = "1.0.0.0";
            wb.Kind = "商店应用";
            wb.Roots[0].Source = "系统包安装目录";
            var db = new Store(state);
            var sample = new Snapshot { Volumes={vol}, Apps={steam,wb} };
            vol.Whole = true;
            vol.SweepTime = DateTime.UtcNow.AddDays(-1).Ticks;
            vol.Other = vol.Measured = 32768;
            vol.Breakdown.Add(new StoragePart { Kind=DiskBreakdown.Other, Path=a, Bytes=32768, Files=4 });
            db.SaveSnapshot(sample);
            var win=QAWindow(db);
            var surface=win.Home.Surface;
            Volume Latest()=>win.Data.Drive(vol.Id);
            try
            {
                win.IsolateIndex(new Dictionary<string,string>{{vol.Id,scope}});
                Case("A01 • 历史汇总保留来源，记录升级前后口径",()=>
                {
                    var old = new DriveData(Latest(),win.Data,win.Prefs);
                    Console.WriteLine("legacyPending=" + (old.Group(Kind.Pending)?.Bytes??0)+" labels="+string.Join("|",old.Groups.Select(x=>x.Name)));
                    Eq(old.Group(Kind.Pending)!=null,oldBuild);
                    Shot(win.Frame,"audit-legacy");
                });
                var first=win.RefreshAll();
                SpinUntil(()=>first.IsCompleted,15000);
                first.GetAwaiter().GetResult();
                Require(Latest().Generation>0);
                surface.Level=Kind.App;
                surface.Render(false);
                Pump(300);
                Case("A10 • 无菜单分享组件与卸载器登记的客户端",()=>
                {
                    var client=surface.Map.Tiles.Single(t=>t.Node.Name=="Steam");
                    var share=surface.Map.Tiles.Single(t=>t.Node.Name=="WorkBuddy");
                    SpinUntil(()=>client.HasArtwork,10000);
                    var req=Icons.ForApp(win.Data.Get(wb.Id),win.Data);
                    SpinUntil(()=>req.IsCompleted,10000);
                    Pump(150);
                    Console.WriteLine("renderedSteam="+client.HasArtwork+" renderedShare="+share.HasArtwork+" decodedShare="+(req.Result!=null));
                    if(oldBuild) Require(!share.HasArtwork && req.Result==null);
                    else Require(share.HasArtwork && req.Result!=null);
                    Shot(win.Frame,"audit-icons");
                });
                Case("A02 • 100 次目录变化、重命名、切页、缩放、抽屉与图标任务",()=>
                {
                    int bars=0,focus=0,resets=0,drawerReloads=0,toasts=0;
                    long revision=Latest().Revision, gen=Latest().Generation;
                    var sentinel=Icons.Get(logo);
                    SpinUntil(()=>sentinel.IsCompleted);
                    Require(sentinel.Result!=null);
                    var intervals=new List<double>();
                    var proc=Process.GetCurrentProcess();
                    var cpu=proc.TotalProcessorTime;
                    long peak=proc.WorkingSet64;
                    var clock=Stopwatch.StartNew();
                    double last=0;
                    bool observing=false;
                    var heartbeat=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(25)};
                    heartbeat.Tick+=(s,e)=>
                    {
                        double now=clock.Elapsed.TotalMilliseconds;
                        intervals.Add(now-last);last=now;
                        proc.Refresh();peak=Math.Max(peak,proc.WorkingSet64);
                    };
                    win.ProgressArea.IsVisibleChanged+=(s,e)=>{if(observing && win.ProgressArea.IsVisible)bars++;};
                    win.ToastBox.IsVisibleChanged+=(s,e)=>{if(observing && win.ToastBox.IsVisible)toasts++;};
                    win.AddHandler(Keyboard.GotKeyboardFocusEvent,new KeyboardFocusChangedEventHandler((s,e)=>{if(observing)focus++;}),true);
                    win.ToastBox.Visibility=Visibility.Collapsed;
                    var tick=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(175)};
                    tick.Tick+=(s,e)=>win.FlushVolumeChanges();
                    tick.Start();heartbeat.Start();
                    try
                    {
                        for(int wave=0;wave<10;wave++)
                        {
                            observing=false;
                            if(wave==1)win.InspectApp(win.Data.Get(steam.Id));
                            if(wave==4){win.HideDrawer();win.Navigate(PageId.Stats);}
                            if(wave==6)win.Navigate(PageId.Home);
                            if(wave==8)win.Width=1090;
                            if(wave==9)win.Height=655;
                            Pump(80);
                            var before=win.PaneContent.Content;
                            observing=true;
                            for(int j=0;j<9;j++)Blob(a,"样本"+wave+"-"+j+".bin",4096*(j+1));
                            File.Move(Path.Combine(a,"样本"+wave+"-0.bin"),Path.Combine(b,"改名"+wave+".bin"));
                            Pump(1090);
                            if(before!=null && win.PaneContent.Content!=before)drawerReloads++;
                            var again=Icons.Get(logo);
                            if(!ReferenceEquals(again,sentinel)){resets++;sentinel=again;}
                        }
                        Pump(3800);
                        SpinUntil(()=>!win.Busy && Latest().Revision>revision,10000);
                    }
                    finally {observing=false;heartbeat.Stop();tick.Stop();}
                    clock.Stop();proc.Refresh();
                    intervals.Sort();
                    double elapsed=clock.Elapsed.TotalMilliseconds;
                    Console.WriteLine($"WATCH legacy={oldBuild} changes=100 batches={Latest().Revision-revision} elapsedMs={elapsed:F0} progressShows={bars} focusEvents={focus} drawerReopens={drawerReloads} iconSentinelReloads={resets} toasts={toasts} cpuMs={(proc.TotalProcessorTime-cpu).TotalMilliseconds:F0} peakMiB={peak/1048576d:F2} ui25msP95={intervals[(int)(intervals.Count*.95)]:F1} ui25msMax={intervals.Last():F1}");
                    var all=Directory.EnumerateFiles(scope,"*",SearchOption.AllDirectories).Select(Ntfs.Fact).ToArray();
                    Eq(Latest().Generation,gen);
                    Eq(Latest().Files,(long)all.Length);
                    Eq(Latest().Measured,all.Sum(f=>f.Allocated));
                    using var fresh=new Store(Dir("独立全量对照"));
                    var fs=new FileIndex(fresh);
                    var full=fs.Update(sample,vol.Id,fresh.Preferences(),default,full:true,testRoot:scope).Drive(vol.Id);
                    Eq(full.Measured,Latest().Measured);Eq(full.PendingBytes,Latest().PendingBytes);Eq(full.Files,Latest().Files);
                    using var sql=win.Index.Read();
                    using var copy=fs.Read();
                    string Keys(IndexSql d,long g)
                    {
                        var keys=new List<string>();
                        d.Read("select e.k,e.name,p.dir,e.bytes from entry e join entry p on p.g=e.g and p.n=e.p where e.g=$0 and e.bill>0 order by e.k",
                            r=>keys.Add(r.GetString(0)+"|"+r.GetString(1)+"|"+r.GetString(2)+"|"+r.GetInt64(3)),g);
                        return string.Join("\n",keys);
                    }
                    Eq(Keys(sql,gen),Keys(copy,full.Generation));
                    Console.WriteLine($"CONVERGED files={all.Length} bytes={full.Measured} pendingBytes={full.PendingBytes} exactPaths=True");
                    if(oldBuild)Require(bars>0 && resets>0);
                    else {Eq(bars,0);Eq(resets,0);Eq(focus,0);Eq(drawerReloads,0);Eq(toasts,0);Require(Latest().Revision-revision<=3);}
                });
                win.Navigate(PageId.Apps);Pump(150);
                Shot(win.Frame,"audit-catalog");
            }
            finally {win.ForceExit();Pump(80);app.Shutdown();}
        }
    }
}
