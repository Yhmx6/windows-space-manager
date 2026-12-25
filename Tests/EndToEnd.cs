using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static MainWindow QAWindow(Store db)
        {
            var w = new MainWindow(db, true)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -8340,
                Top = -7560,
                Width = 1270,
                Height = 824
            };
            w.Show();
            Pump(100);
            return w;
        }
        private static void SpinUntil(Func<bool> check, int limitMs = 6000)
        {
            var timer = Stopwatch.StartNew();
            while (!check() && timer.ElapsedMilliseconds < limitMs)
                Pump(40);
            if (!check())
                throw new TimeoutException("异步任务未在预期时间内结束");
        }
        private sealed class DispatcherBin : IRecycler
        {
            public readonly OwnBin Bin = new OwnBin();
            public readonly Dispatcher Dispatcher = Dispatcher.CurrentDispatcher;
            public bool CanUse(Volume v, long bytes, out string reason) => Bin.CanUse(v, bytes, out reason);
            public BinResult Move(string file, Func<bool> validate) => Dispatcher.Invoke(() => Bin.Move(file, validate));
        }
        private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T x)
                    yield return x;
                foreach (var item in Descendants<T>(child))
                    yield return item;
            }
        }
        internal static void NativeWindowChecks(MainWindow win)
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            Require(hwnd!=IntPtr.Zero && UsesSystemHistory(win),"只读历史产品初始化失败");
            var own = Foreground.WindowProcess(hwnd);
            Eq(own.Pid, Process.GetCurrentProcess().Id);
            Require(own.Birth > 0 && !string.IsNullOrWhiteSpace(own.Path));
            var clock = Foreground.GetTickCount64();
            var hash = Info.Id(own.Path);
            Eq(new AppResolver(new[] { new Installed { Id = hash, Exe = own.Path, Name = "窗口测试" } }).Resolve(own), hash,"兼容识别器须以产品主程序而非测试宿主判断自身");
            Require(!AppResolver.LaunchEligible(@"C:\Apps\test\updater.exe") && !AppResolver.LaunchEligible(@"C:\Windows\System32\dllhost.exe"));
            var ambiguous = new AppResolver(new[] { new Installed { Id = "first", Exe = own.Path, Name = "A" }, new Installed { Id = "second", Exe = own.Path, Name = "B" } });
            Require(ambiguous.Resolve(own) == null,"同一可执行文件有多条登记，不能强行归属");
            // 不注册全桌面监控。只检查本进程窗口句柄、进程创建时间及本进程限定的事件订阅。
            Foreground.HookProc nothing = (a, b, c, d, e, f, g) => { };
            var hook = Foreground.SetWinEventHook(3, 3, IntPtr.Zero, nothing, (uint)own.Pid, 0, 0);
            Require(hook != IntPtr.Zero, "前台切换订阅失败");
            Require(Foreground.UnhookWinEvent(hook));
            GC.KeepAlive(nothing);
            Require(Foreground.WTSRegisterSessionNotification(hwnd, 0), "WTS 会话订阅失败");
            Require(Foreground.WTSUnRegisterSessionNotification(hwnd));
            Require(Foreground.GetTickCount64() >= clock);
            Require(UsesSystemHistory(win) && !win.Db.Flag("tracking"));
        }
        private static void EndToEnd()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SpaceManager;component/Theme.xaml", UriKind.Relative) });
            Captures = Path.Combine(Environment.CurrentDirectory, "views");
            Directory.CreateDirectory(Captures);
            var drive = Ntfs.VolumeAt(SecondaryRoot);
            Require(drive.CanChange && drive.Root != Ntfs.Root(Root));
            string target = Path.Combine(drive.Root, "WSM-QA-" + RunId);
            if (Directory.Exists(target) || File.Exists(target))
                throw new IOException();
            Directory.CreateDirectory(target);
            var tkey = Ntfs.Fact(target).TagKey;
            var sink = new DispatcherBin();
            string state = Dir("端到端数据库");
            MainWindow win = null;
            try
            {
                var iconFolder = Dir("自建程序");
                var support = Dir("WSM-QA-个人项目");
                var exe = Path.Combine(iconFolder, "QA-App.exe");
                File.Copy(Assembly.GetExecutingAssembly().Location, exe);
                var sample = Blob(support, "测试文稿.bin", 178685);
                var original = File.ReadAllBytes(sample);
                string previous = Ntfs.TryTag(sample);
                var db = new Store(state);
                var pref = new Preference
                {
                    Id = "portable:" + Info.Id(exe),
                    ManualName = "验收用本机应用",
                    ManualExe = exe,
                    Portable = true,
                    Folders = { iconFolder, support },
                    Tags = "演示，跨盘",
                    Keep = true
                };
                db.SavePreference(pref);
                db.Tag(previous, sample, "验收文稿");
                var catalog = Discovery.Discover(new Snapshot(), db.Preferences(), default,manualOnly:true);
                catalog.Apps.RemoveAll(x => x.Id != pref.Id);
                var first = Scanner.Measure(catalog, false, default);
                db.SaveSnapshot(first);
                DateTime local = DateTime.Today.AddDays(-1).AddHours(12);
                var start = local.ToUniversalTime();
                var observation = new Timeline();
                for (int s = 0; s <= 1800; s += 60)
                    observation.Step(new Observation
                    {
                        Utc = start.AddSeconds(s),
                        Tick = 1000L * s,
                        LastInput = 1000L * s,
                        App = pref.Id,
                        NewLaunch = s == 0,
                        State = Presence.Active,
                        Zone = TimeZoneInfo.Local
                    });
                db.Set("enabledSince", start.Ticks.ToString());
                db.SaveUsage(observation.Buffer, start.AddMinutes(30), "disabled");
                win = QAWindow(db);
                Case("T24a • 旧版兼容测试限本进程窗口，正式程序不包含主动记录器", () => NativeWindowChecks(win));
                Case("T39a • 发现并计量，同一界面只读系统历史及详情，旧日报不混入", () =>
                {
                    win.Navigate(PageId.Apps);
                    Pump();
                    Eq(win.Home.Rows.Items.Count, 1);
                    var row = (AppRow)win.Home.Rows.Items[0];
                    Require(row.Bytes.HasValue && row.Bytes > original.Length && !row.Hint.Contains("长期保留"));
                    win.InspectApp(row.App);
                    Pump();
                    Require(win.Shade.IsVisible);
                    win.HideDrawer();
                    win.Navigate(PageId.Stats);
                    var stats = (StatsView)win.ContentArea.Content;
                    Eq(stats.Leaders.Items.Count,0);
                    HistoryFixture(win,1);stats.RefreshSystem();
                    stats.Scope.SelectedIndex=1;
                    Pump();
                    Eq(stats.Leaders.Items.Count, 1);
                    Eq(((HistoryItem)stats.Leaders.Items[0]).Millis, 4725000L);
                });
                Case("T39b • 目录、移动预览、完整提交与自动重扫", () =>
                {
                    win.OpenFiles(Root);
                    SpinUntil(() => win.Files.Listing.Items.Cast<FileRow>().Any(f => Ntfs.Same(f.Path, support)));
                    var folder = win.Files.Listing.Items.Cast<FileRow>().Single(f => Ntfs.Same(f.Path, support));
                    win.Files.Listing.SelectedItem = folder;
                    Require(win.Files.MoveSelected.IsEnabled);
                    var engine = new Transfers(win.Db, new FilePolicy(win.Data, win.Db.DirectoryPath), sink);
                    var job = Preview(engine, support, WorkType.Move, target);
                    var decision = "";
                    var p = win.BuildPreview(job, d => decision = d);
                    p.WindowStartupLocation = WindowStartupLocation.Manual;
                    p.Left = -8600;
                    p.Top = -7900;
                    p.ShowInTaskbar = false;
                    p.ShowActivated = false;
                    p.ContentRendered += (s, e) => p.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        try
                        {
                            var buttons = Descendants<Button>(p).ToList();
                            var yes = buttons.Single(b => AutomationProperties.GetName(b) == "确认移动");
                            Require(yes.IsEnabled);
                            Shot((FrameworkElement)p.Content, "22-confirm");
                            var peer = new ButtonAutomationPeer(yes);
                            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                        }
                        catch (Exception ex) { Console.Error.WriteLine(ex.Message); p.DialogResult = false; }
                    }));
                    p.ShowDialog();
                    Eq(decision, "ok");
                    var task = win.ExecutePlan(engine, job);
                    SpinUntil(() => task.IsCompleted, 150000);
                    task.GetAwaiter().GetResult();
                    Require(!win.Busy);
                    Eq(job.State, "已完成");
                    Require(!Directory.Exists(support));
                    string newFolder = Path.Combine(target, Path.GetFileName(support));
                    string moved = Path.Combine(newFolder, Path.GetFileName(sample));
                    Require(File.ReadAllBytes(moved).SequenceEqual(original));
                    Eq(win.Db.FileTags()[Ntfs.TryTag(moved)], "验收文稿");
                    Require(win.Data.Get(pref.Id).Roots.Any(r => r.Path == newFolder && r.VolId == drive.Id && r.Bytes > 0));
                    Require(win.Db.Preferences()[pref.Id].Folders.Contains(newFolder));
                    win.HideDrawer();
                    win.Navigate(PageId.Jobs);
                    Pump();
                    Require(win.Db.Jobs().Single().Status == "已完成");
                    win.ForceExit();
                    Pump(100);
                });
                if (win.IsLoaded)
                    win.ForceExit();
                Pump(80);
                win = QAWindow(new Store(state));
                Case("T39c • 重启核对位置、标签、历史、记录和完整性", () =>
                {
                    var restored = win.Data.Get(pref.Id);
                    Require(restored != null);
                    Require(restored.SizeOn(drive.Id) > 0 && restored.SizeOn(Ntfs.VolumeAt(Root).Id) > 0);
                    Require(win.GetPref(pref.Id).Keep && win.GetPref(pref.Id).TagList.Count() == 2);
                    var hist = win.Db.ReadUsage(local, local);
                    Eq(hist.Counts.Single().Millis, 1800000L);
                    Eq(hist.Counts.Single().Launches, 1L);
                    Require(Info.CI.Equals(win.Db.Integrity(), "ok"));
                    Eq(win.Db.Jobs().Single().Status, "已完成");
                    Require(UsesSystemHistory(win));
                });
            }
            finally
            {
                if (win != null && win.IsLoaded)
                    win.ForceExit();
                sink.Bin.Restore();
                Pump(100);
                if (Ntfs.Same(Path.GetDirectoryName(target), drive.Root) && Path.GetFileName(target) == "WSM-QA-" + RunId &&
                   Ntfs.SafeParents(target, out _) && Ntfs.Fact(target).TagKey == tkey)
                    ClearOwnFixture(target, target);
                app.Shutdown();
            }
        }
    }
}
