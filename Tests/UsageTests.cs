using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void UsageTests()
        {
            DateTime start = new DateTime(2026, 5, 31, 8, 0, 0, DateTimeKind.Utc);
            Observation Frame(int seconds, string app = "browser", int idle = 0, bool launch = false, Presence state = Presence.Active, bool always = false) =>
                new Observation
                {
                    App = app,
                    Zone = TimeZoneInfo.Utc,
                    Utc = start.AddSeconds(seconds),
                    Tick = seconds * 1000L,
                    LastInput = (seconds - idle) * 1000L,
                    State = state,
                    Always = always,
                    NewLaunch = launch
                };
            Case("T17 • 150 分钟排他计时，跨盘不重复", () =>
            {
                var l = new Timeline();
                for (int sec = 0; sec <= 9000; sec += 30)
                    l.Step(Frame(sec, sec >= 1200 && sec < 8400 ? "game" : "browser", 0, sec == 0 || sec == 1200));
                var report = Report.Build(l.Buffer, start, start, id => id);
                Eq(report.TotalMs, 9000000L);
                Eq(report.Items.Single(x => x.App == "browser").Millis, 1800000L);
                Eq(report.Items.First().Millis, 7200000L);
                Eq(report.Launches, 2L);
                Eq(l.Buffer.Coverage.Sum(x => x.Recorded), 9000000L);
            });
            Case("T18 • 新实例、启动证据、十次切回及 PID 复用", () =>
            {
                var book = new LaunchBook();
                book.Begin(start.Ticks);
                Require(!book.Observe(10, start.AddDays(-1).Ticks, start.Ticks, true, true));
                int count = 0;
                for (int i = 1; i <= 3; i++)
                {
                    var birth = start.AddMinutes(i);
                    for (int n = 0; n < 11; n++)
                        if (book.Observe(12, birth.Ticks, birth.AddSeconds(n).Ticks, true, true))
                            count++;
                    Require(!book.Observe(13, birth.Ticks, birth.AddSeconds(2).Ticks, true, false));
                    Require(!book.Observe(14, birth.Ticks, birth.AddSeconds(2).Ticks, false, true));
                }
                Eq(count, 3);
                Require(!book.Observe(15, start.AddMinutes(1).Ticks, start.AddMinutes(5).Ticks, true, true));
            });
            Case("T19 • 空闲阈值、例外、锁屏和恢复", () =>
            {
                foreach (bool always in new[] { false, true })
                {
                    var l = new Timeline();
                    l.Step(Frame(0, always: always));
                    l.Step(Frame(420, idle: 420, always: always, state: Presence.Inactive));
                    l.Step(Frame(600));
                    l.Step(Frame(610));
                    Eq(l.Buffer.Counts.Sum(c => c.Millis), always ? 430000L : 310000L);
                    Eq(l.Buffer.Coverage.Sum(c => c.Inactive), always ? 180000L : 300000L);
                }
                var resume = new Timeline();
                resume.Step(Frame(0));
                resume.Step(Frame(420, idle: 420));
                resume.Step(Frame(425, idle: 2));
                resume.Step(Frame(427));
                Eq(resume.Buffer.Counts.Sum(c => c.Millis), 304000L);
            });
            Case("T20 • 跨周和月界，两日各 30 秒", () =>
            {
                var l = new Timeline();
                l.Step(Frame(57570, launch: true));
                l.Step(Frame(57630));
                Eq(l.Buffer.Counts.Count(), 2);
                Require(l.Buffer.Counts.All(x => x.Millis == 30000));
                Eq(l.Buffer.Counts.Sum(x => x.Launches), 1L);
                var a = Report.Bounds("本周", start);
                var b = Report.Bounds("本月", start.AddDays(1));
                var ar = Report.Build(l.Buffer, a.Start, a.End, x => x);
                var br = Report.Build(l.Buffer, b.Start, b.End, x => x);
                Eq(ar.TotalMs, 30000L);
                Eq(br.TotalMs, 30000L);
                Eq(ar.Launches, 1L);
                Eq(br.Launches, 0L);
            });
            Case("T21 • 停采与时钟跳变不补时", () =>
            {
                var l = new Timeline();
                l.Step(Frame(0));
                l.Step(Frame(15, state: Presence.Missing));
                l.Step(Frame(172815));
                l.Step(Frame(172825));
                var wrong = Frame(172840);
                wrong.Utc = wrong.Utc.AddHours(1);
                l.Step(wrong);
                Eq(l.Buffer.Counts.Sum(c => c.Millis), 25000L);
                Require(l.Buffer.Coverage.Sum(c => c.Missing) > 172800000L);
                Require(Report.Build(l.Buffer, start, start.AddDays(2), x => x).Incomplete >= 2);
            });
            Case("T22 • 少用推荐需完整覆盖并排除保留、后台和近期安装", () =>
            {
                var today = DateTime.Today;
                var b = new Batch();
                foreach (int day in Enumerable.Range(1, 90))
                {
                    var dt = today.AddDays(-day);
                    b.Period(Info.Day(dt), TimeZoneInfo.Local.Id).Recorded = 86400000;
                }
                var list = Enumerable.Range(0, 6).Select(i => new Installed
                {
                    Id = i.ToString(),
                    Name = i.ToString(),
                    Discovered = today.AddDays(-120).ToUniversalTime().Ticks,
                    Roots = { new RootInfo { VolId = "X", Bytes = 1234 + i }, new RootInfo { VolId = "Y", Bytes = 11111 - i } }
                }).ToList();
                list[2].Background = true;
                list[3].Discovered = DateTime.UtcNow.Ticks;
                var pref = new Dictionary<string, Preference> { { "4", new Preference { Keep = true } }, { "5", new Preference { Excluded = true } } };
                var r = UsageRules.Assess(list, pref, b, today, today.AddDays(-100).ToUniversalTime(), 90, "X", true);
                Eq(r.Count(x => x.Eligible), 2);
                Eq(r[0].App.Id, "1");
                Eq(UsageRules.Assess(list, pref, b, today, today.AddDays(-100).ToUniversalTime(), 90, "Y", true)[0].App.Id, "0");
                b.Coverage.First().Missing = 1;
                Require(!UsageRules.Assess(list, pref, b, today, today.AddDays(-100).ToUniversalTime(), 90, "X", true).Any(x => x.Eligible));
            });
            Case("T23 • 隐私、增量写入、异常重开与清空", () =>
            {
                string path = Dir("usage_store");
                var l = new Timeline();
                using (var db = new Store(path))
                {
                    db.StartRecording(start);
                    l.Step(Frame(0, launch: true));
                    l.Step(Frame(15, state: Presence.Excluded));
                    l.Step(Frame(45, state: Presence.Unknown));
                    db.SaveUsage(l.Buffer, start.AddSeconds(45), "active");
                    l.Buffer.Clear();
                    l.Step(Frame(60));
                    l.Step(Frame(70));
                    db.SaveUsage(l.Buffer, start.AddSeconds(70), "active");
                    l.Buffer.Clear();
                    Eq(db.ReadUsage(start, start).Counts.Single().Millis, 25000L);
                    Eq(db.ReadUsage(start, start).Coverage.Single().Excluded, 30000L);
                    Eq(db.ReadUsage(start, start).Coverage.Single().Unknown, 15000L);
                }
                using (var db = new Store(path))
                {
                    db.StartRecording(start.AddDays(2));
                    var b = db.ReadUsage(start, start.AddDays(3));
                    Eq(b.Counts.Single().Millis, 25000L);
                    Eq(b.Coverage.Sum(x => x.Missing), 172730000L);
                    db.ClearUsage();
                    Eq(db.Number("enabledSince"), 0L);
                    Require(db.ReadUsage(start, start.AddDays(3)).Empty);
                }
                using (var db = new Store(path))
                {
                    Require(db.ReadUsage(start, start.AddDays(3)).Empty);
                }
            });
            Case("T25 • 仅启动一次，每天都有活动", () =>
            {
                var b = new Batch();
                var first = start.AddDays(1);
                for (int i = 0; i < 7; i++)
                    Timeline.AddPeriod(b, first.AddDays(i), 60000, TimeZoneInfo.Utc, Presence.Active, "tool");
                b.Counts.First().Launches = 1;
                var r = Report.Build(b, first, first.AddDays(6), k => k);
                Eq(r.Items.Single().Days, 7);
                Eq(r.Launches, 1L);
                Eq(r.TotalMs, 420000L);
                Eq(r.Days.Sum(d => d.Millis), r.TotalMs);
            });
            Case("计时精度 • 夏令时短日、长日与月末", () =>
            {
                var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
                var data = new Batch();
                Timeline.AddPeriod(data, new DateTime(2026, 3, 8, 8, 0, 0, DateTimeKind.Utc), 86400000, zone, Presence.Active, "tool");
                Eq(data.Counts.First(x => x.Day == "2026-03-08").Millis, 23 * 3600000L);
                Eq(data.Counts.First(x => x.Day == "2026-03-09").Millis, 3600000L);
                data.Clear();
                Timeline.AddPeriod(data, new DateTime(2026, 11, 1, 7, 0, 0, DateTimeKind.Utc), 26 * 3600000, zone, Presence.Active, "tool");
                Eq(data.Counts.First(x => x.Day == "2026-11-01").Millis, 25 * 3600000L);
                Eq(data.Counts.Sum(x => x.Millis), 26 * 3600000L);
            });
            Case("报告 • 周月同期、缺口与离线导出", () =>
            {
                var b = new Batch();
                var today = new DateTime(2026, 4, 16);
                foreach (var date in Enumerable.Range(0, 46).Select(i => new DateTime(2026, 3, 1).AddDays(i)))
                {
                    long ms = date.Month == 3 ? 3600000 : 7200000;
                    var c = b.Period(Info.Day(date), "UTC");
                    c.Recorded = ms;
                    c.Inactive = 86400000 - ms;
                    var row = b.Row("abc", Info.Day(date), "UTC");
                    row.Millis = ms;
                    row.Launches = 1;
                }
                var cmp = ObservationQuality.Compare("本月", today, today.AddDays(-60), b);
                Require(cmp.Comparable);
                Eq(cmp.Days, 15);
                Eq(cmp.CurrentMs, 15 * 7200000L);
                Eq(cmp.PreviousMs, 15 * 3600000L);
                var wk = ObservationQuality.Compare("本周", today, today.AddDays(-60), b);
                Require(wk.Comparable);
                Eq(wk.Days, 3);
                b.Coverage.First().Missing = 1;
                Require(!ObservationQuality.Compare("本月", today, today.AddDays(-60), b).Comparable);
                var r = Report.Build(b, new DateTime(2026, 4, 1), today.AddDays(-1), x => "应用 <script>alert(1)</script> & 文稿");
                string file = Path.Combine(Dir("导出"), "使用报告.html");
                ReportExport.Save(r, file);
                var html = File.ReadAllText(file);
                Require(html.Contains("&lt;script&gt;") && !html.Contains("<script>") && html.Contains("30:00:00") && !html.Contains(Root));
                try
                {
                    ReportExport.Save(r, file);
                    throw new Exception("导出应拒绝覆盖");
                }
                catch (IOException) { }
                Eq(File.ReadAllText(file), html);
            });
        }
    }
}
