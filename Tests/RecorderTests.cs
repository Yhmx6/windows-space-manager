using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class SimulatedSession : ISessionReader
        {
            public DateTime Start = DateTime.Today.AddDays(-3).AddHours(11).ToUniversalTime();
            public long Clock = 0;
            public long Input = 0;
            public long Epoch = -300;
            public int Active = 1, ReadCount;
            public bool Secure, NoSignal;
            public DateTime UtcNow => Start.AddMilliseconds(Clock);
            public long Monotonic => Clock + 864000000;
            public bool IsInteractive() => !Secure;
            public bool TryLast(long tick, out long last)
            {
                last = Input + 864000000;
                return !NoSignal;
            }
            public IntPtr CurrentWindow() => new IntPtr(Active);
            public ProcessFact ReadWindow(IntPtr window, DateTime _)
            {
                ReadCount++;
                int id = (int)window;
                return id == 0 ? default : new ProcessFact(id, Start.AddSeconds(Epoch).Ticks, @"D:\受控样本\PrivateProbeName" + id + ".exe", "");
            }
            public void Next(Collector c, int sec, bool idle = false)
            {
                for (int i = 0; i < sec; i++)
                {
                    Clock += 1000;
                    if (!idle)
                        Input = Clock;
                    c.Poll();
                }
            }
        }
        private static void RecorderTests()
        {
            var list = new[]{new Installed{Id="A",Name="样本一",Exe=@"D:\受控样本\PrivateProbeName1.exe"},
                new Installed{Id="B",Name="样本二",Exe=@"D:\受控样本\PrivateProbeName2.exe"}};
            var prefs = new Dictionary<string, Preference>();
            Case("记录器 • 无真实窗口的启停、排除和隐私测试", () =>
            {
                var s = new SimulatedSession();
                var today = s.UtcNow.ToLocalTime().Date;
                string dest = Dir("使用记录器");
                using (var db = new Store(dest))
                {
                    using (var c = new Collector(db, IntPtr.Zero, s))
                    {
                        c.Configure(list, prefs);
                        c.Restore();
                        s.Next(c, 5);
                        Eq(s.ReadCount, 0);
                        Require(!c.Running && !db.Flag("tracking"));
                        c.Start();
                        Require(c.Running && db.Flag("tracking"));
                        s.Next(c, 20);
                        Eq(c.ActiveApp, "A");
                        s.Active = 2;
                        s.Epoch = 24;
                        c.Poll();
                        s.Next(c, 10);
                        Eq(c.ActiveApp, "B");
                        for (int i = 0; i < 10; i++)
                        {
                            s.Active = 1;
                            s.Epoch = -300;
                            c.Poll();
                            s.Active = 2;
                            s.Epoch = 24;
                            c.Poll();
                        }
                        var r = c.Read(today, today);
                        Eq(r.Counts.Single(x => x.App == "A").Millis, 20000L);
                        Eq(r.Counts.Single(x => x.App == "B").Millis, 10000L);
                        Eq(r.Counts.Sum(x => x.Launches), 1L);
                        Require(c.Read(today.AddDays(-1), today.AddDays(-1)).Empty);
                        c.Pause();
                        int previous = s.ReadCount;
                        s.Next(c, 50);
                        Eq(s.ReadCount, previous);
                        Require(c.Paused && db.Flag("paused"));
                        c.Start();
                        s.Next(c, 10);
                        var seen = c.Read(today, today);
                        Eq(seen.Coverage.Single().Missing, 50000L);
                        Eq(seen.Counts.Sum(x => x.Launches), 1L);
                        prefs["B"] = new Preference { Id = "B", Excluded = true };
                        c.RecordSettingChange(true, "B");
                        c.Configure(list, prefs);
                        s.Next(c, 20);
                        s.Secure = true;
                        c.Poll();
                        s.Next(c, 61);
                        s.Secure = false;
                        s.Active = 0;
                        c.Poll();
                        s.Next(c, 8);
                        s.NoSignal = true;
                        c.Poll();
                        s.Next(c, 3);
                        s.NoSignal = false;
                        s.Active = 1;
                        c.Poll();
                        s.Next(c, 420, true);
                        Eq(c.ActiveApp, null);
                        Require(c.CurrentText.Contains("空闲"));
                        var check = c.Read(today, today).Coverage.Single();
                        Eq(check.Excluded, 20000L);
                        Eq(check.Inactive, 181000L);
                        Eq(check.Unknown, 8000L);
                        Eq(check.Missing, 53000L);
                        Eq(check.Recorded, 340000L);
                        prefs["A"] = new Preference { Id = "A", Always = true };
                        c.Configure(list, prefs);
                        s.Next(c, 70, true);
                        Eq(c.ActiveApp, "A");
                        c.Disable();
                        Require(!c.Running && !db.Flag("tracking"));
                        Eq(db.ReadUsage(today, today).Counts.Sum(x => x.Millis), 410000L);
                    }
                    using (var c = new Collector(db, IntPtr.Zero, s))
                    {
                        c.Configure(list, prefs);
                        c.Restore();
                        Require(!c.Running);
                        s.Next(c, 40);
                        Eq(c.Read(today, today).Coverage.Single().Missing, 93000L);
                    }
                }
                string contents = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dest, "space.db")));
                Require(!contents.Contains("PrivateProbeName") && !contents.Contains("受控样本"));
                using (var db = new Store(dest))
                using (var c = new Collector(db, IntPtr.Zero, s))
                {
                    c.Clear();
                    Require(!c.Running && c.SinceUtc == null && c.Read(today, today).Empty);
                }
            });
            Case("记录器 • 退出后仅恢复已启用状态，权限缺口与长停顿不补时", () =>
            {
                var s = new SimulatedSession();
                string path = Dir("录制重开");
                var date = s.UtcNow.ToLocalTime().Date;
                using (var db = new Store(path))
                using (var c = new Collector(db, IntPtr.Zero, s))
                {
                    c.Configure(list, new Dictionary<string, Preference>());
                    c.Start();
                    s.Next(c, 12);
                    Eq(db.ReadUsage(date, date).Counts.Sum(r => r.Millis), 10000L);
                    Eq(c.Read(date, date).Counts.Sum(r => r.Millis), 12000L);
                }
                s.Clock += 25000;
                s.Input = s.Clock;
                using (var db = new Store(path))
                using (var c = new Collector(db, IntPtr.Zero, s))
                {
                    c.Configure(list, new Dictionary<string, Preference>());
                    c.Restore();
                    Require(c.Running);
                    s.Next(c, 5);
                    s.Clock += 30000;
                    c.Poll();
                    s.Next(c, 3);
                    var data = c.Read(date, date);
                    Eq(data.Counts.Sum(x => x.Millis), 20000L);
                    Eq(data.Coverage.Single().Missing, 55000L);
                    c.Pause();
                }
                using (var db = new Store(path))
                using (var c = new Collector(db, IntPtr.Zero, s))
                {
                    c.Restore();
                    Require(!c.Running && c.Paused);
                }
            });
            Case("记录器 • 存储不可写时的暂停仍可生效", () =>
            {
                var s = new SimulatedSession();
                var db = new Store(Dir("录制异常"));
                using var c = new Collector(db, IntPtr.Zero, s);
                c.Configure(list, new Dictionary<string, Preference>());
                c.Start();
                s.Next(c, 2);
                db.Dispose();
                c.Pause();
                int n = s.ReadCount;
                s.Next(c, 15);
                Require(!c.Running && n == s.ReadCount && !string.IsNullOrEmpty(c.Issue));
            });
            Case("记录器 • 十二万次随机事件的区间守恒", () =>
            {
                var line = new Timeline();
                var rnd = new Random(2831);
                long tick = 0, idle = 0;
                var d = new DateTime(2026, 10, 31, 18, 0, 0, DateTimeKind.Utc);
                var zone = TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time");
                for (int i = 0; i < 120000; i++)
                {
                    if (i > 0)
                        tick += rnd.Next(0, 7564);
                    if (rnd.Next(120) == 0)
                        idle = tick;
                    int p = rnd.Next(9);
                    line.Step(new Observation
                    {
                        Tick = tick,
                        LastInput = idle,
                        App = p % 3 == 0 ? "A" : "B",
                        Zone = zone,
                        Utc = d.AddMilliseconds(tick),
                        Always = i % 17 == 0,
                        State = p < 5 ? Presence.Active : p == 5 ? Presence.Inactive :
                            p == 6 ? Presence.Excluded : p == 7 ? Presence.Missing : Presence.Unknown
                    });
                }
                var cover = line.Buffer.Coverage;
                Eq(cover.Sum(x => x.Inactive + x.Excluded + x.Missing + x.Unknown + x.Recorded), tick);
                Eq(line.Buffer.Counts.Sum(x => x.Millis), cover.Sum(x => x.Recorded));
                Require(line.Buffer.Counts.All(x => x.Millis >= 0));
            });
        }
    }
}
