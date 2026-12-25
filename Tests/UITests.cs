using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Interop;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void Pump(int milliseconds = 60)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        private static string Captures;
        private static void DeclineInTestWindow(MainWindow host, string title, Action trigger, bool expectPlan = true)
        {
            bool opened = false, closed = false, hasPlan = false;
            string observed = "";
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(80) };
            timer.Tick += (s, e) =>
            {
                var popup = host.OwnedWindows.OfType<Window>().FirstOrDefault(w => w.IsVisible);
                if (popup == null || opened)
                    return;
                opened = true;
                observed = popup.Title;
                hasPlan = Ui.FindChild<PlanList>(popup) != null;
                timer.Stop();
                popup.DialogResult = false;
                closed = true;
            };
            timer.Start();
            try
            {
                trigger();
                SpinUntil(() => closed, 8000);
                Pump(85);
                Require(opened && closed && observed.Contains(title) && hasPlan == expectPlan, "预览状态不符，期望 " + title + " 结果 " + observed);
            }
            finally { timer.Stop(); }
        }
        private static void Shot(FrameworkElement visual, string name, double scale = 1)
        {
            visual.UpdateLayout();
            Pump(60);
            visual.UpdateLayout();
            var grid = new RenderTargetBitmap((int)Math.Ceiling(visual.ActualWidth * scale), (int)Math.Ceiling(visual.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            grid.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(grid));
            using var f = File.Create(Path.Combine(Captures, name + ".png"));
            png.Save(f);
        }
        private static void Click(Button b)
        {
            Require(b.IsEnabled, "控件不可操作");
            var peer = new ButtonAutomationPeer(b);
            var provider = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke);
            provider.Invoke();
            Pump(65);
        }
        private static Snapshot SampleData()
        {
            long gb = 1073741824L;
            var volumes = new List<Volume>();
            int index = 0;
            foreach (var v in new[] { "C", "D", "E" })
            {
                long capacity = new[] { 238, 476, 931 }[index] * gb, free = new[] { 42, 193, 328 }[index] * gb;
                var d = new Volume
                {
                    Root = v + ":\\",
                    Format = "NTFS",
                    Label = new[] { "系统", "工作区", "影像与游戏" }[index],
                    Id = "demo:" + v,
                    Total = capacity,
                    Available = free,
                    Free = free,
                    Online = true,
                    SweepTime = DateTime.UtcNow.Ticks,
                    Measured = 0
                };
                index++;
                volumes.Add(d);
            }
            var apps = new List<Installed>();
            void Add(string name, string vendor, string type, int c, int d, int e)
            {
                string id = "sample:" + apps.Count;
                var r = new Installed { Id = id, Name = name, Publisher = vendor, Version = "2.3.1", Kind = type, Source = type == "Steam 游戏" ? "Steam 本地清单" : "当前用户登记", Discovered = DateTime.UtcNow.AddDays(-100).Ticks };
                int i = 0;
                foreach (var amount in new[] { c, d, e })
                {
                    if (amount > 0)
                    {
                        long size = amount * gb;
                        var disk = volumes[i];
                        disk.Measured += size;
                        disk.Files += amount * 145;
                        r.Roots.Add(new RootInfo
                        {
                            Path = disk.Root + "Apps\\" + name,
                            Source = "独立安装目录",
                            Role = i == 0 ? "应用本体" : "关联资料",
                            Bytes = size,
                            Logical = size - 256,
                            Count = amount * 145,
                            VolId = disk.Id,
                            Status = "实测",
                            Scanned = DateTime.UtcNow.Ticks
                        });
                    }
                    i++;
                }
                apps.Add(r);
            }
            Add("光帧剪辑 Studio", "Lightframe", "桌面应用", 8, 12, 20);
            Add("深空航线", "Orbit", "Steam 游戏", 0, 60, 5);
            Add("序曲音乐", "Octave", "商店应用", 3, 0, 11);
            Add("星轨计划", "Horizon", "Steam 游戏", 0, 0, 36);
            Add("构图工坊", "Frame Works", "桌面应用", 4, 18, 0);
            Add("微澜浏览器", "Ripple", "桌面应用", 8, 0, 0);
            Add("Vector Studio", "Vector Lab", "桌面应用", 6, 20, 0);
            Add("Stone & Paper", "Kraft", "便携应用", 0, 12, 0);
            Add("像素画布", "Canvas", "商店应用", 2, 0, 3);
            Add("浮光相册", "Bright", "桌面应用", 1, 0, 9);
            Add("日常事务", "Tasks", "桌面应用", 0, 0, 0);
            for (int i = 0; i < 26; i++)
                Add("本地测试工具 " + i, "示例", "桌面应用", 1, i % 4, 0);
            return new Snapshot { Apps = apps, Volumes = volumes, Saved = DateTime.UtcNow.Ticks, DurationMs = 15000 };
        }
        private static void UITests(string[] args)
        {
            Captures = Path.Combine(Environment.CurrentDirectory, "views");
            Directory.CreateDirectory(Captures);
            using var trace = new TextWriterTraceListener(Path.Combine(Captures, "binding.txt"));
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
            PresentationTraceSources.DataBindingSource.Listeners.Add(trace);
            var app = new Application();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SpaceManager;component/Theme.xaml", UriKind.Relative) });
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.DispatcherUnhandledException += (s, e) => { Console.Error.WriteLine("UI failure " + e.Exception); e.Handled = true; Failed++; };
            string path = Dir("UI 数据");
            var db = new Store(path);
            var data = SampleData();
            db.SaveSnapshot(data);
            db.SavePreference(new Preference { Id = "sample:0", Keep = true, Tags = "工作，常用" });
            var win = new MainWindow(db, true)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -8200,
                Top = -7800,
                Width = 1270,
                Height = 824
            };
            try
            {
                Console.WriteLine("Showing isolated QA view");
                win.Show();
                Pump(220);
                if (win.History == null)
                    throw new Exception("UI 未成功初始化");
                Console.WriteLine("WPF rendered at " + win.ActualWidth + "x" + win.ActualHeight);
                Case("T13a • 存储概览、应用图、搜索、排序与单盘列表", () =>
                {
                    Require(win.Home.IsMap && win.Home.Surface.IsVisible);
                    CheckMap(win.Home.Surface, 3);
                    Shot(win.Frame, "01-home");
                    Shot(win.Frame, "home-native", 1.25);
                    win.Navigate(PageId.Apps);
                    Pump();
                    Eq(win.Home.Rows.Items.Count,data.Apps.Count(a=>AppPurpose.Resolve(a).Name==Kind.App));
                    win.Home.FindBox.Text = "光帧";
                    Pump(260);
                    Eq(win.Home.Rows.Items.Count, 1);
                    win.Home.FindBox.Clear();
                    Pump(250);
                    Eq(win.Home.Rows.Items.Count,data.Apps.Count(a=>AppPurpose.Resolve(a).Name==Kind.App));
                    win.Navigate(PageId.Home);
                    Pump();
                    var board = win.Home.Surface;
                    CheckMap(board,3);
                    Shot(win.Frame,"02-columns");
                    Shot(win.Frame,"columns-native",1.25);
                    Click(board.Map.Tiles.Single(t=>t.Node.Name==DiskBreakdown.Apps));
                    Eq(board.Level,DiskBreakdown.Apps);
                    CheckMap(board,3);
                    var item=board.Map.Tiles.First(t=>t.Node.Leaf?.App?.Id=="sample:0");
                    Click(item);
                    Require(win.Shade.IsVisible);
                    win.HideDrawer();
                    win.Navigate(PageId.Apps);win.Home.ChooseDrive("demo:D");Pump();
                    Require(win.Home.Rows.Items.Count>0 && win.Home.Rows.Items.Count<37);
                    Require(win.Home.Rows.Items.Cast<AppRow>().All(x=>x.VolumeId=="demo:D"));
                    Shot(win.Frame,"03-drive");
                    win.Home.ChooseDrive("");win.Home.ChooseCategory(Kind.Game);Pump();
                    Require(win.Home.Rows.Items.Cast<AppRow>().All(x=>x.TagText==Kind.Game));
                    win.Home.ChooseCategory(Kind.App);Pump();
                    win.Home.SortBox.SelectedItem = "按名称排序";
                    Eq((string)win.Home.SortBox.SelectedItem, "按名称排序");
                    win.Home.SortBox.SelectedIndex = 0;
                    win.Navigate(PageId.Apps);
                    Pump();
                    win.Home.ExplainAggregate(data.Apps.First());
                    Pump();
                    Require(win.Shade.IsVisible && db.Jobs().Count == 0);
                    win.HideDrawer();
                    win.ToastBox.Visibility = Visibility.Collapsed;
                    win.InspectApp(data.Apps.First());
                    Pump();
                    Shot(win.Frame, "04-detail");
                    Shot(win.Frame, "detail-native", 1.25);
                    var system = Descendants<Button>(win.PaneFoot).Single(b => AutomationProperties.GetName(b) == "系统卸载入口");
                    DeclineInTestWindow(win, "应用和功能", () => Click(system), false);
                    Require(db.Jobs().Count == 0);
                    win.HideDrawer();
                    win.ScanReport();
                    Shot(win.Frame, "05-scan");
                    win.HideDrawer();
                });
                Case("T03/T13b • 隐私默认和导航", () =>
                {
                    win.Navigate(PageId.Stats);
                    Pump();
                    Require(UsesSystemHistory(win) && !db.Flag("tracking"));
                    Shot(win.Frame, "06-stats-empty");
                    Require(!Enum.GetNames(typeof(PageId)).Contains("Clean"));
                    Require(typeof(MainWindow).Assembly.GetType("SpaceManager.CleanView")==null);
                    win.Navigate(PageId.Jobs);
                    Pump();
                    Shot(win.Frame, "09-jobs");
                    win.Navigate(PageId.Settings);
                    Pump();
                    Shot(win.Frame, "10-settings");
                });
                Case("T15 • 小窗与应用浏览", () =>
                {
                    win.Navigate(PageId.Home);
                    win.Width = 900;
                    win.Height = 580;
                    Pump(240);
                    Shot(win.Frame, "11-small");
                    Shot(win.Frame, "11-small-150", 1.5);
                    win.Navigate(PageId.Home);
                    Pump();
                    Shot(win.Frame, "12-small-columns");
                    win.Navigate(PageId.Apps);
                    win.Width = 1270;
                    win.Height = 824;
                    Pump(240);
                });
                Case("T16 • 文件整理入口与只读浏览", () =>
                {
                    string folder = Dir("资料演示");
                    foreach (string n in new[] { "旅行照片", "项目交付", "作品素材", "文档", "素材归档" })
                        Directory.CreateDirectory(Path.Combine(folder, n));
                    Blob(folder, "样本.jpg", 1048576);
                    Blob(folder, "镜头 01.mov", 12 * 1048576);
                    Blob(folder, "笔记.md", 12288);
                    var folders = Directory.GetDirectories(folder).OrderBy(p => p).ToList();
                    for (int j = 0; j < folders.Count; j++)
                        Blob(folders[j], "示例数据.bin", 4096 << (j * 3));
                    win.Navigate(PageId.Files);
                    win.Files.Go(folder);
                    Pump(400);
                    for (int n = 0; n < 20 && win.Files.Listing.Items.Count == 0; n++)
                        Pump(75);
                    if (win.Files.Listing.Items.Count == 0)
                        Console.WriteLine("file view: " + win.Files.FileMessage.Text);
                    Eq(win.Files.Listing.Items.Count, 8);
                    Require(win.Files.ListMode.IsChecked==true && win.Files.Listing.IsVisible);
                    win.Files.SelectScope("files");Eq(win.Files.Listing.SelectedItems.Count,3);
                    win.Files.SelectScope("invert");Eq(win.Files.Listing.SelectedItems.Count,5);
                    win.Files.Listing.UnselectAll();
                    win.Files.Listing.SelectedIndex = 0;
                    Pump();
                    var testPath = win.Files.Address.Text;
                    win.Files.Address.Text = @"D:\演示样本\资料整理";
                    Shot(win.Frame, "13-files");
                    Shot(win.Frame, "files-native", 1.25);
                    win.Files.Address.Text = testPath;
                    win.Files.ListMode.IsChecked = true;
                    Pump();
                    Shot(win.Frame, "13b-list");
                    win.Files.TileMode.IsChecked = true;
                    Pump();
                    win.Files.ListMode.IsChecked = true;
                    Pump();
                    Click(win.Files.MeasureHere);
                    for (int retry = 0; retry < 40 && win.Busy; retry++)
                        Pump(60);
                    Require(win.Files.Listing.Items.Cast<FileRow>().All(f => f.Measured), "所有文件及目录均应有核算状态");
                    Require(win.Files.Listing.Items.Cast<FileRow>().Select(x=>x.Allocation).Distinct().Count()>=4);
                    win.ToastBox.Visibility = Visibility.Collapsed;
                    win.Files.Address.Text = @"D:\演示样本\资料整理";
                    Shot(win.Frame, "13c-measured");
                    win.Files.Address.Text = testPath;
                    win.Files.Search.Text = "旅行";
                    Pump(230);
                    Eq(win.Files.Listing.Items.Count, 1);
                    win.Files.Search.Clear();
                    Pump(190);
                });
                if (args.Contains("twovol"))
                    Case("T16b • 键盘和投放处理均先预览，取消后没有写入", () =>
                {
                    var view = win.Files;
                    var item = view.Listing.Items.Cast<FileRow>().First(f => !f.Folder);
                    var before = File.ReadAllBytes(item.Path);
                    view.Listing.SelectedItem = item;
                    Pump();
                    DeclineInTestWindow(win, "回收站预览", () =>
                    {
                        var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(view), Environment.TickCount, System.Windows.Input.Key.Delete)
                        {
                            RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent
                        };
                        view.Listing.RaiseEvent(key);
                    });
                    DeclineInTestWindow(win, "回收站预览", () => view.HandleInternalDrop(null, new List<FileRow> { item }));
                    DeclineInTestWindow(win, "回收站预览", () => Click(view.TrashSelected));
                        var drive = Ntfs.VolumeAt(SecondaryRoot);
                    string target = Path.Combine(drive.Root, "WSM-QA-" + RunId);
                    Require(!Directory.Exists(target) && !File.Exists(target));
                    Directory.CreateDirectory(target);
                    string targetId = Ntfs.TryTag(target);
                    var picker = view.PickFolder;
                    try
                    {
                        view.PickFolder = (o, caption, initial) => target;
                        DeclineInTestWindow(win, "跨盘移动预览", () => view.HandleInternalDrop(drive, new List<FileRow> { item }));
                        DeclineInTestWindow(win, "跨盘移动预览", () => Click(view.MoveSelected));
                        Eq(Directory.GetFileSystemEntries(target).Length, 0);
                        Require(File.ReadAllBytes(item.Path).SequenceEqual(before));
                        Require(db.Jobs().Count == 0);
                    }
                    finally
                    {
                        view.PickFolder = picker;
                        if (targetId != "" && Ntfs.TryTag(target) == targetId && Path.GetFileName(target) == "WSM-QA-" + RunId)
                            Directory.Delete(target, false);
                    }
                });
                Case("T38b • 一万两千个方块仅实例化可视范围", () =>
                {
                    win.Files.TileMode.IsChecked = true;
                    Pump();
                    var box = win.Files.Listing;
                    var items = Enumerable.Range(1, 12000).Select(n => new FileRow { Name = "示例图像 " + n + ".jpg", Length = 512 * n, Stamp = DateTime.Today, Path = "虚拟样本 " + n }).ToList();
                    var sw = Stopwatch.StartNew();
                    box.ItemsSource = items;
                    Pump(180);
                    var first = box.ItemContainerGenerator.ContainerFromIndex(0);
                    var last = box.ItemContainerGenerator.ContainerFromIndex(items.Count - 1);
                    Require(first != null && last == null, "方块未按视区虚拟化");
                    var scroller = Ui.FindChild<ScrollViewer>(box);
                    scroller.ScrollToEnd();
                    Pump(180);
                    last = box.ItemContainerGenerator.ContainerFromIndex(items.Count - 1);
                    Require(last != null && box.ItemContainerGenerator.ContainerFromIndex(0) == null, "滚动至末尾未回收旧容器");
                    int visible = Enumerable.Range(0, 100).Count(i => box.ItemContainerGenerator.ContainerFromIndex(items.Count - i - 1) != null);
                    Require(visible > 0 && visible < 100);
                    Console.WriteLine("realized near end=" + visible + " elapsed incl. two waits=" + sw.ElapsedMilliseconds + "ms");
                    win.Files.Go(Dir("资料演示"));
                    Pump(300);
                });
                Case("T16c • 移动预览和回收清单完整渲染", () =>
                {
                    var folder = Dir(@"资料演示\旅行照片");
                    var file = Blob(folder, "海边 01.jpg", 8448);
                    var proc = new Transfers(db, new FilePolicy(data, db.DirectoryPath), new NoBin());
                    var list = proc.Prepare(new[] { folder }, WorkType.Recycle, "", Conflict.Skip, default);
                    Eq(list.JobCount, 1);
                    var preview = win.BuildPreview(list, decision => { throw new Exception("测试只检查预览"); });
                    preview.WindowStartupLocation = WindowStartupLocation.Manual;
                    preview.Left = -8200;
                    preview.Top = -7400;
                    preview.ShowActivated = false;
                    preview.ShowInTaskbar = false;
                    try
                    {
                        preview.Show();
                        Pump(80);
                        var all = Ui.FindChild<PlanList>(preview);
                        Eq(all.Items.Count, 1);
                        var expander = Ui.FindChild<Expander>(all);
                        Require(expander != null);
                        expander.IsExpanded = true;
                        Pump();
                        Shot((FrameworkElement)preview.Content, "19-preview");
                        Require(File.Exists(file) && db.Jobs().Count == 0);
                    }
                    finally { preview.Close(); }
                    var task = win.ExecutePlan(proc, list);
                    for (int i = 0; i < 120 && !task.IsCompleted; i++)
                        Pump(50);
                    Require(task.IsCompleted);
                    task.GetAwaiter().GetResult();
                    Require(File.Exists(file) && db.Jobs().Single().Status == "已停止");
                    Pump(130);
                    Shot(win.Frame, "20-operation");
                    win.HideDrawer();
                    win.Navigate(PageId.Jobs);
                    Pump();
                    Shot(win.Frame, "21-history");
                });
                win.ForceExit();
                Pump();
                var db2 = new Store(path);
                var synthetic = new Batch();
                var local = DateTime.Today;
                db2.Set("enabledSince", local.AddDays(-40).ToUniversalTime().Ticks.ToString());
                for (int day = 0; day < 31; day++)
                    for (int i = 0; i < 8; i++)
                    {
                        var then = local.AddDays(-day).AddHours(day == 0 ? 0.25 + i * .40 : 8 + i * 1.45);
                        var duration = ((31 - day + i * 3) % 8 + 1) * (day == 0 ? 83091L : (224553L + day % 5 * 82113L));
                        Timeline.AddPeriod(synthetic, then.ToUniversalTime(), duration, TimeZoneInfo.Local, Presence.Active, "sample:" + i);
                        synthetic.Row("sample:" + i, Info.Day(then), TimeZoneInfo.Local.Id).Launches = i % 3 + 1;
                    }
                foreach (var c in synthetic.Coverage)
                {
                    var dt = DateTime.ParseExact(c.Day, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                    c.Inactive = (dt == DateTime.Today ? (long)DateTime.Now.TimeOfDay.TotalMilliseconds : 86400000L) - c.Recorded;
                }
                db2.SaveUsage(synthetic, DateTime.UtcNow, "disabled");
                win = new MainWindow(db2, true) { WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false, Left = -8200, Top = -7800, Width = 1270, Height = 824 };
                win.Show();
                Pump(190);
                Case("T13c • 系统历史筛选、详情、窄窗及旧统计隔离", () =>
                {
                    win.Navigate(PageId.Stats);
                    var stats = (StatsView)win.ContentArea.Content;
                    Pump();
                    Eq(db2.Jobs().Count, 1);
                    Eq(stats.Leaders.Items.Count,0);
                    HistoryFixture(win,8);stats.RefreshSystem();
                    stats.Scope.SelectedIndex=1;
                    Pump(120);
                    Require(stats.Leaders.Items.Count>0 && stats.Leaders.Items.Cast<HistoryItem>().All(r=>r.Source==Kind.App));
                    Eq(stats.Leaders.Items.Count,win.History.Items.Count(r=>r.Source==Kind.App));
                    Shot(win.Frame, "14-week");
                    stats.Scope.SelectedIndex=0;
                    stats.Sort.SelectedIndex=1;
                    Pump();
                    Shot(win.Frame, "15-month");
                    Shot(win.Frame, "month-native", 1.25);
                    stats.OpenApp(win.Data.Apps.ElementAt(3).Id);
                    Pump();
                    Shot(win.Frame, "16-days");
                    win.HideDrawer();
                    win.Width = 880;
                    win.Height = 565;
                    Pump(240);
                    Shot(win.Frame, "17-small-month");
                    win.Navigate(PageId.Files);
                    Pump();
                    Shot(win.Frame, "18-small-files");
                });
            }
            finally
            {
                if (win.IsLoaded)
                    win.ForceExit();
                trace.Flush();
                PresentationTraceSources.DataBindingSource.Listeners.Remove(trace);
                app.Shutdown();
            }
        }
    }
}
