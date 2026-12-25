using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        [DllImport("user32.dll", SetLastError=true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd,out TestRect rect);
        [StructLayout(LayoutKind.Sequential)]
        private struct TestRect { public int Left,Top,Right,Bottom; }

        private static void VerifyScale(MainWindow window)
        {
            var screens=Forms.Screen.AllScreens;
            var h=new WindowInteropHelper(window).Handle;
            int y=screens.Min(s=>s.Bounds.Top)-3300;
            var scales=new HashSet<uint>();
            foreach(var screen in screens.Concat(screens.Take(1)))
            {
                var bounds=screen.Bounds;
                int x=bounds.Left+(bounds.Width-1300)/2;
                // 保持在所有屏幕可见范围之外，仅移动自己的 QA 窗口。SWP_NOACTIVATE 和 SWP_NOZORDER。
                Require(SetWindowPos(h,IntPtr.Zero,x,y,1300,850,0x14));
                Pump(260);
                Require(GetWindowRect(h,out var r)&&r.Bottom<screens.Min(s=>s.Bounds.Top));
                uint dpi=GetDpiForWindow(h);
                var wpf=VisualTreeHelper.GetDpi(window);
                scales.Add(dpi);
                Console.WriteLine($"monitor bounds={bounds.Width}x{bounds.Height} Win32 DPI={dpi} WPF={wpf.PixelsPerInchX:F1} window={window.ActualWidth:F0}x{window.ActualHeight:F0}");
                Require(Math.Abs(wpf.PixelsPerInchX-dpi)<1);
                window.Navigate(PageId.Apps);Pump();
                Require(window.Home.Rows.ActualWidth>500&&window.Home.FindBox.ActualWidth>95);
                window.Navigate(PageId.Home);Pump();
                CheckMap(window.Home.Surface,3);
                window.Navigate(PageId.Apps);Pump();
            }
            window.Hide();
            Pump(70);
            Require(!IsWindowVisible(h));
            foreach (var display in screens.Concat(screens.Take(1)))
            {
                var area=display.Bounds;
                Require(SetWindowPos(h,IntPtr.Zero,area.Left+22,area.Top+15,1200,760,0x14));
                Pump(150);Require(!IsWindowVisible(h));
                var native=GetDpiForWindow(h);var dpi=VisualTreeHelper.GetDpi(window);
                scales.Add(native);
                Console.WriteLine("hidden monitor dpi="+native+" WPF="+dpi.PixelsPerInchX);
                Require(Math.Abs(dpi.PixelsPerInchX-native)<1);
            }
            Require(SetWindowPos(h,IntPtr.Zero,-8200,-7800,1320,845,0x14));
            Pump(90);
            Require(GetWindowRect(h,out var old) && old.Bottom<screens.Min(s=>s.Bounds.Top));
            window.Show();Pump(80);
            Console.WriteLine("DPI observations="+string.Join(",",scales));
            foreach(double scale in new[]{1.0,1.25,1.5})
            {
                window.Width=1536/scale;window.Height=910/scale;
                window.Left=-8100;window.Top=-8500;
                Pump(220);
                Require(window.Home.Rows.ActualHeight>210&&window.Home.Start.IsVisible);
                var origin=window.Home.Start.TransformToAncestor(window.Frame).Transform(new Point());
                Require(origin.X>=0&&origin.X+window.Home.Start.ActualWidth<=window.Frame.ActualWidth+1);
                Shot(window.Frame,"scale-"+(int)(scale*100),scale);
                window.Navigate(PageId.Home); Pump(120);
                CheckMap(window.Home.Surface,3);
                Shot(window.Frame,"well-scale-"+(int)(scale*100),scale);
                window.Navigate(PageId.Apps); Pump(60);
            }
        }

        private static void SoakUi(bool longRun)
        {
            Captures=Path.Combine(Environment.CurrentDirectory,"views");
            Directory.CreateDirectory(Captures);
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/SpaceManager;component/Theme.xaml",UriKind.Relative)});
            app.DispatcherUnhandledException+=(s,e)=>{Console.Error.WriteLine("Unexpected UI exception: "+e.Exception.GetType().Name);e.Handled=true;Failed++;};
            var baseData=SampleData();
            var db=new Store(Dir("长时交互"));
            db.SaveSnapshot(baseData);
            var window=QAWindow(db);
            try
            {
                Case("T15b • 双屏缩放与等效 100%、125%、150% 布局",()=>VerifyScale(window));
                if(!longRun)return;
                var data=baseData.Copy();
                for(int i=0;i<420;i++)
                {
                    var one=data.Apps[i%32].Copy();
                    one.Name="受控条目 "+i.ToString("D3")+" "+one.Name;
                    one.Id="batch:"+i;
                    data.Apps.Add(one);
                }
                var fake=new Batch();
                DateTime start=DateTime.Today.AddDays(-95);
                db.Set("enabledSince",start.ToUniversalTime().Ticks.ToString());
                for(int i=0;i<95;i++)
                {
                    var d=start.AddDays(i);
                    var cov=fake.Period(Info.Day(d),TimeZoneInfo.Local.Id);
                    for(int j=0;j<42;j++)
                    {
                        var r=fake.Row(data.Apps[(i*7+j)%data.Apps.Count].Id,cov.Day,cov.Zone);
                        r.Millis=(j+4)*4703+(i%12)*397;
                        r.Launches=j%3+1;
                        r.LastUtc=d.AddHours(1+j*.5).ToUniversalTime().Ticks;
                        cov.Recorded+=r.Millis;
                    }
                    cov.Inactive=86400000-cov.Recorded;
                }
                db.SaveSnapshot(data);
                db.SaveUsage(fake,DateTime.UtcNow,"disabled");
                window.ForceExit();Pump(90);
                window=QAWindow(new Store(db.DirectoryPath));
                var elapsed=Stopwatch.StartNew();
                var self=Process.GetCurrentProcess();
                int cycles=90;
                string count=Environment.GetEnvironmentVariable("WSM_QA_LOOPS");
                if(int.TryParse(count,out var requested)&&requested>=1&&requested<=2000)cycles=requested;
                int seen=0;
                double peak=0;
                for(int i=0;i<cycles;i++)
                {
                    window.Width=i%3==0?916:i%3==1?1230:1530;
                    window.Height=i%3==0?604:870;
                    window.Navigate(PageId.Home);Pump(35);
                    window.Home.SortBox.SelectedIndex=i%4;
                    window.Navigate(PageId.Home);Pump(45);
                    window.Home.Surface.SelectDrive(window.Data.Volumes[i%3].Id);Pump(25);
                    CheckMap(window.Home.Surface,3);
                    window.Home.ChooseDrive("demo:D");Pump(40);
                    window.InspectApp(data.Apps[(i+21)%data.Apps.Count]);Pump(40);
                    window.HideDrawer();window.Navigate(PageId.Apps);Pump(55);
                    window.Navigate(PageId.Stats);var stats=(StatsView)window.ContentArea.Content;
                    stats.Scope.SelectedIndex=1;stats.Sort.SelectedIndex=i%4;Pump(45);
                    stats.Scope.SelectedIndex=i%3;Pump(45);
                    window.Navigate(PageId.Apps);Pump(40);
                    window.Home.ChooseCategory(Kind.Game);Pump(40);
                    window.Home.ChooseCategory(Kind.App);Pump(40);
                    window.Navigate(PageId.Settings);Pump(40);
                    window.Navigate(PageId.Files);Pump(65);
                    window.Files.ListMode.IsChecked=true;Pump(25);
                    window.Files.TileMode.IsChecked=true;Pump(25);
                    window.Files.ListMode.IsChecked=true;Pump(25);
                    window.Navigate(PageId.Jobs);Pump(40);
                    window.Navigate(PageId.Collections);Pump(40);
                    Require(UsesSystemHistory(window)&&window.Db.ReadUsage(start,DateTime.Today).Counts.Count()==3990);
                    seen+=16;
                    if(i%10==9||i==0||i==cycles-1)
                    {
                        Pump(150);GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                        self.Refresh();
                        double working=self.WorkingSet64/1048576d;peak=Math.Max(peak,working);
                        Console.WriteLine($"cycle={i+1} elapsed={elapsed.Elapsed.TotalSeconds:F2} workingMiB={working:F2} privateMiB={self.PrivateMemorySize64/1048576d:F2} managedMiB={GC.GetTotalMemory(false)/1048576d:F2} handles={self.HandleCount}");
                        Require(working<520&&self.HandleCount<2400,"资源增长超过本次 QA 的保护上限");
                    }
                }
                Require(Failed==0);
                Console.WriteLine("UI iterations completed="+cycles+" approxActions="+seen+" peakSampleMiB="+peak.ToString("F2"));
                Console.WriteLine("OK UI-SOAK • 持续交互轮次及资源保护阈值");
                Passed++;
            }
            finally
            {
                if(window.IsLoaded)window.ForceExit();app.Shutdown();
            }
        }
    }
}
