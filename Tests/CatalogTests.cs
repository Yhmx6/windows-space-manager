using System;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Collections.Generic;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void CatalogTests()
        {
            Case("T35a • 只生成系统设置和 Steam 详情链接", () =>
            {
                Eq(Shell.ManageUri(new Installed { SteamId = "321" }), "steam://nav/games/details/321");
                Eq(Shell.ManageUri(new Installed { SteamId = "12/path", Exe = "not-used.exe" }), "ms-settings:appsfeatures");
                Eq(Shell.ManageUri(new Installed()), "ms-settings:appsfeatures");
                try
                {
                    Shell.ManageUri(new Installed { OnlyManual = true });
                    throw new Exception("便携条目不能卸载");
                }
                catch (InvalidOperationException) { }
            });
            Case("T10a • Steam 新旧多库和断开路径", () =>
            {
                string a = Dir("Steam A"), b = Dir("Steam B"), s1 = Dir(@"Steam A\steamapps"), s2 = Dir(@"Steam B\steamapps");
                string quote(string p) => p.Replace(@"\", @"\\");
                File.WriteAllText(Path.Combine(s1, "libraryfolders.vdf"), "\"libraryfolders\" { \"0\" \"" + quote(a) + "\" // old\n \"1\" { \"path\" \"" + quote(b) + "\" \"apps\" { \"123\" \"0\" } } }");
                string demo = "\"AppState\" {\"appid\" \"123\" \"name\" \"游戏 测试\" \"installdir\" \"Sample\"}";
                foreach (var folder in new[] { s1, s2 })
                {
                    File.WriteAllText(Path.Combine(folder, "appmanifest_123.acf"), demo);
                    Directory.CreateDirectory(Path.Combine(folder, @"common\Sample"));
                }
                File.WriteAllText(Path.Combine(s2, "appmanifest_456.acf"), demo.Replace("123", "456").Replace("Sample", "Missing"));
                File.WriteAllText(Path.Combine(s2, "appmanifest_789.acf"), demo.Replace("123", "789").Replace("Sample", @"..\..\escape"));
                var warnings = new List<string>();
                var result = Steam.Read(new[] { a }, warnings, default);
                Eq(result.Count, 2);
                Eq(result.First(x => x.SteamId == "123").Roots.Count, 2);
                Eq(result.First(x => x.SteamId == "456").Roots.Count, 0);
                Require(warnings.Count > 0);
            });
            Case("T10b • 清单截断及重复关键字段", () =>
            {
                foreach (var text in new[] { "\"a\" {", "#include \"x\"", "\"AppState\" {\"appid\" \"1\" \"appid\" \"2\"}", "\"path\" \"open" })
                {
                    try
                    {
                        LocalKv.Parse(text);
                        throw new Exception("格式错误被接受");
                    }
                    catch (InvalidDataException) { }
                }
            });
            Case("T11a • 登记项去重和重名隔离", () =>
            {
                var set = new Dictionary<string, Installed>();
                var d = Ntfs.VolumeAt(Root);
                var x = Fixture("A", Path.Combine(Root, "a"), d);
                var y = Fixture("A", Path.Combine(Root, "b"), d);
                y.Id = "other";
                var z = x.Copy();
                z.Id = "third";
                Discovery.AddOrMerge(set, x);
                Discovery.AddOrMerge(set, y);
                Discovery.AddOrMerge(set, z);
                Eq(set.Count, 2);
            });
        }
        private sealed class CountsProgress : IProgress<ProgressInfo>
        {
            private readonly Stopwatch timer = Stopwatch.StartNew();
            private long last;
            public void Report(ProgressInfo sample)
            {
                if (timer.ElapsedMilliseconds - last < 30000)
                    return;
                last = timer.ElapsedMilliseconds;
                Console.WriteLine("seconds=" + timer.Elapsed.TotalSeconds.ToString("F0") + " files=" + sample.Count + " workingMiB=" + (Process.GetCurrentProcess().WorkingSet64 >> 20));
            }
        }
        private static void WholeDiskCounts()
        {
            Case("T38 • 本机完整扫描，仅输出统计", () =>
            {
                var stop = new CancellationTokenSource(TimeSpan.FromMinutes(18));
                var w = Stopwatch.StartNew();
                var catalog = Discovery.Discover(new Snapshot(), new Dictionary<string, Preference>(), stop.Token);
                var snap = Scanner.Measure(catalog, true, stop.Token, new CountsProgress());
                foreach (var d in snap.Volumes)
                {
                    bool same = d.Measured == d.Shared + d.Other + snap.Apps.Sum(a => a.SizeOn(d.Id) ?? 0);
                    Console.WriteLine("drive=" + d.Name + " files=" + d.Files + " skipped=" + d.Skipped + " readFix=" + d.Online + " balanced=" + same);
                    var view=new DriveData(d,snap,new Dictionary<string,Preference>());
                    Console.WriteLine("sections="+view.Groups.Count+" shared="+d.SharedCount+" extra-count="+d.Breakdown.Count+" extrasBalanced="+(d.Breakdown.Sum(p=>p.Bytes)==d.Other));
                    Eq(d.Breakdown.Sum(p=>p.Bytes),d.Other);
                    Require(d.Breakdown.All(p=>p.Bytes>=0 && p.Files>0));
                    Eq(view.Groups.Sum(g=>g.Bytes??0),Math.Max(d.Used,view.Assigned+d.Other));
                    Require(same && d.Online);
                }
                Console.WriteLine("elapsed=" + w.Elapsed.TotalSeconds.ToString("F2") + " total=" + snap.Volumes.Sum(d => d.Files) + " peakMiB=" + (Process.GetCurrentProcess().PeakWorkingSet64 >> 20));
            });
        }
        private static void ReadOnlyDiscovery(bool measure)
        {
            Case("T11b • 当前用户只读发现，不输出应用名和路径", () =>
            {
                var watch = Stopwatch.StartNew();
                var snap = Discovery.Discover(new Snapshot(), new Dictionary<string, Preference>(), default);
                Console.WriteLine("Discovery ms=" + watch.ElapsedMilliseconds + " count=" + snap.Apps.Count + " roots=" + snap.Apps.Sum(a => a.Roots.Count) +
                    " unknown=" + snap.Apps.Count(a => a.Roots.Count == 0) + " warnings=" + snap.Warnings.Count);
                foreach (var g in snap.Apps.GroupBy(a => a.Kind))
                    Console.WriteLine(g.Key + "=" + g.Count() + ", noRoot=" + g.Count(a => a.Roots.Count == 0) + ", noRootWithExe=" + g.Count(a => a.Roots.Count == 0 && a.Exe != "") + ", noRootBackground=" + g.Count(a => a.Roots.Count == 0 && a.Background) + ", inferred=" + g.Count(a => a.Roots.Any(r => r.Source.Contains("推断"))));
                foreach (var r in snap.Apps.SelectMany(a => a.Roots).GroupBy(a => a.Path, Info.CI).Where(g => g.Count() > 1))
                    Console.WriteLine("sharedRoot " + r.First().Drive + " : " + r.Count() + " owners, depth=" + r.Key.Split('\\').Length);
                foreach (var group in snap.Apps.SelectMany(a => a.Roots).GroupBy(r => r.Drive))
                    Console.WriteLine("roots " + group.Key + ": " + group.Count() + " shallow=" + group.Count(a => a.Path.Split('\\').Length <= 2));
                foreach (var note in snap.Warnings)
                    Console.WriteLine("note category: " + note.Split('。')[0]);
                Require(snap.Apps.Count > 0);
                Require(snap.Apps.Select(a => a.Id).Distinct(Info.CI).Count() == snap.Apps.Count);
                if (!measure)
                    return;
                var next = Scanner.Measure(snap, false, default);
                if (Environment.GetEnvironmentVariable("WSM_QA_SHAPE") == "1")
                {
                    var shape = next.Volumes.Where(v => v.Online).Select(d => new { drive = d.Name, fraction = Math.Round((double)d.Used / d.Total, 4), sizes = next.Apps.Where(x => x.SizeOn(d.Id).HasValue).Select(x => x.SizeOn(d.Id) / 1048576d).OrderByDescending(x => x).ToArray() }).ToArray();
                    File.WriteAllText("shape.json", Info.Json(shape));
                    foreach (var v in next.Volumes.Where(v => v.Online))
                    {
                        var known = next.Apps.Where(a => a.SizeOn(v.Id).HasValue).ToList();
                        Console.WriteLine(v.Name + " " + known.Count + " | " + string.Join(" · ", known.GroupBy(a => AppPurpose.Resolve(a).Name).Select(g => g.Key + " " + g.Count() + " (" + Info.Bytes(g.Sum(a => a.SizeOn(v.Id) ?? 0)) + ")")));
                    }
                    Console.WriteLine("无读数 " + string.Join(" · ", next.Apps.Where(a => !a.SizeOn().HasValue).GroupBy(a => AppPurpose.Resolve(a).Name).Select(g => g.Key + " " + g.Count())));
                }
                foreach (var d in next.Volumes)
                    Console.WriteLine("Disk=" + d.Name + " files=" + d.Files + " skipped=" + d.Skipped + " sharedLinks=" + d.SharedCount + " accounting=" + (d.Measured == d.Shared + d.Other + next.Apps.Sum(a => a.SizeOn(d.Id) ?? 0)));
                Console.WriteLine("totalMS=" + watch.ElapsedMilliseconds + " peakMiB=" + (Process.GetCurrentProcess().PeakWorkingSet64 >> 20));
                Require(next.Volumes.All(d => d.Measured == d.Shared + d.Other + next.Apps.Sum(a => a.SizeOn(d.Id) ?? 0)));
            });
        }
    }
}
