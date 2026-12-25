using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using Gameloop.Vdf;
using Gameloop.Vdf.Linq;

namespace SpaceManager.Evaluation
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Contains("vdf"))
                return SteamCases();
            if (args.Contains("grid"))
                return GridCase(args.Contains("plain"));
            Console.WriteLine("Use vdf, grid plain, or grid virtual.");
            return 0;
        }
        private static readonly string[] good = Enumerable.Range(1, 5000).Select(i =>
            "\"AppState\"\n{\n \"appid\" \"" + i + "\"\n \"name\" \"Sample 图像 " + i + "\"\n \"installdir\" \"Example-" + i + "\"\n " +
            "\"StateFlags\" \"4\"\n \"SizeOnDisk\" \"4294967296\"\n \"InstalledDepots\" { \"100\" { \"manifest\" \"0\" } }\n}\n").ToArray();
        private static string Local(string s)
        {
            var obj = LocalKv.Parse(s).Child("AppState");
            return obj == null ? null : obj.Value("appid") + "/" + obj.Value("name") + "/" + obj.Value("installdir");
        }
        private static string Library(string s)
        {
            VProperty root = VdfConvert.Deserialize(s);
            if (root?.Key != "AppState" || root.Value is not VObject v)
                return null;
            return v["appid"]?.ToString() + "/" + v["name"]?.ToString() + "/" + v["installdir"]?.ToString();
        }
        private static double Trial(Func<string, string> fn)
        {
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < good.Length; i++)
            {
                string check = fn(good[i]);
                int n = i + 1;
                if (check != n + "/Sample 图像 " + n + "/Example-" + n)
                    throw new Exception("解析结果不一致");
            }
            return sw.Elapsed.TotalMilliseconds;
        }
        private static string Probe(Func<string, string> fn, string text)
        {
            try
            {
                return string.IsNullOrEmpty(fn(text)) ? "未提取" : "已解析";
            }
            catch (Exception) { return "拒绝"; }
        }
        private static int SteamCases()
        {
            var timesA = new List<double>();
            var timesB = new List<double>();
            Trial(Local);
            Trial(Library);
            for (int i = 0; i < 7; i++)
            {
                if (i % 2 == 0)
                {
                    timesA.Add(Trial(Local));
                    timesB.Add(Trial(Library));
                }
                else
                {
                    timesB.Add(Trial(Library));
                    timesA.Add(Trial(Local));
                }
            }
            Console.WriteLine("5000 张合成清单，各预热一轮后七轮，交替先后顺序。");
            Console.WriteLine("受限读取器 " + string.Join(", ", timesA.Select(n => n.ToString("F2"))) + " ms median=" + timesA.OrderBy(x => x).ElementAt(3).ToString("F2"));
            Console.WriteLine("Gameloop " + string.Join(", ", timesB.Select(n => n.ToString("F2"))) + " ms median=" + timesB.OrderBy(x => x).ElementAt(3).ToString("F2"));
            foreach (var pair in new[]{
                ("普通中文清单",good[0]),
                ("添加行注释",good[0].Replace("\"StateFlags\"","// 备注\n\"StateFlags\"")),
                ("缺少结束括号",good[0].Substring(0,good[0].Length-3)),
                ("重复标识字段",good[0].Replace("\"appid\"","\"appid\" \"99\" \"appid\"")),
                ("同一文档拼接两份 AppState",good[0]+good[1]),
                ("额外外部指令","#include \"extra\"\n"+good[0]),
                ("30 层嵌套",good[0].Replace("\"StateFlags\" \"4\"",string.Concat(Enumerable.Repeat("\"n\" { ",30))+new string('}',30)))})
                Console.WriteLine(pair.Item1 + " / local " + Probe(Local, pair.Item2) + " / library " + Probe(Library, pair.Item2));
            return 0;
        }
        private static void Pump(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
        private static int GridCase(bool plain)
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SpaceManager;component/Theme.xaml", UriKind.Relative) });
            string folder = System.IO.Path.Combine(Environment.CurrentDirectory, "compare-" + Guid.NewGuid().ToString("N"));
            var db = new Store(folder);
            var win = new MainWindow(db, true)
            {
                Width = 1270,
                Height = 824,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -8200,
                Top = -7800,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            try
            {
                win.Show();
                Pump(100);
                win.Navigate(PageId.Files);
                Pump(400);
                var view = win.Files;
                if (!view.TileMode.IsChecked.GetValueOrDefault())
                    throw new Exception("方块布局尚未载入");
                var lb = view.Listing;
                if (plain)
                {
                    var factory = new FrameworkElementFactory(typeof(WrapPanel));
                    factory.SetValue(WrapPanel.ItemWidthProperty, 169.0);
                    factory.SetValue(WrapPanel.ItemHeightProperty, 141.0);
                    lb.ItemsPanel = new ItemsPanelTemplate(factory);
                }
                var rows = Enumerable.Range(0, 1200).Select(i => new FileRow { Path = "测试", Name = "样本 " + i + ".jpg", Length = 2048, Stamp = DateTime.Today }).ToList();
                lb.ItemsSource = rows.Take(30).ToList();
                Pump(80);
                lb.ItemsSource = null;
                Pump(60);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                var self = Process.GetCurrentProcess();
                self.Refresh();
                var mem = self.PrivateMemorySize64;
                var watch = Stopwatch.StartNew();
                lb.ItemsSource = rows;
                win.UpdateLayout();
                watch.Stop();
                Pump(100);
                self.Refresh();
                int materialized = Enumerable.Range(0, rows.Count).Count(i => lb.ItemContainerGenerator.ContainerFromIndex(i) != null);
                Console.WriteLine("layout=" + (plain ? "WrapPanel" : "VirtualizingWrapPanel") + " items=" + rows.Count +
                    " created=" + materialized + " layoutMs=" + watch.Elapsed.TotalMilliseconds.ToString("F2") +
                    " privateDeltaMiB=" + ((self.PrivateMemorySize64 - mem) / 1048576.0).ToString("F1"));
                if (plain && materialized != 1200 || !plain && materialized > 100)
                    return 4;
            }
            finally { win.ForceExit(); app.Shutdown(); }
            return 0;
        }
    }
}
