using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;

namespace SpaceManager
{
    public sealed class UsageRow
    {
        public string App
        {
            get; set;
        }
        public string Name
        {
            get; set;
        }
        public long Millis
        {
            get; set;
        }
        public long Launches
        {
            get; set;
        }
        public int Days
        {
            get; set;
        }
        public DateTime? Last
        {
            get; set;
        }
        public string Time => Info.Duration(Millis);
        public string Recently => Last?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Info.Display) ?? "未观察到";
        public double Share
        {
            get; set;
        }
        public double Relative
        {
            get; set;
        }
        public string Rate => Share.ToString("P1", Info.Display);
        public int Rank
        {
            get; set;
        }
    }
    public sealed class UsageDay
    {
        public DateTime Date
        {
            get; set;
        }
        public long Millis
        {
            get; set;
        }
        public long Launches
        {
            get; set;
        }
        public long Unknown
        {
            get; set;
        }
        public long Missing
        {
            get; set;
        }
        public long Inactive
        {
            get; set;
        }
        public bool Observed
        {
            get; set;
        }
        public bool Partial
        {
            get; set;
        }
        public string Label => Date.ToString("M/d ddd", CultureInfo.GetCultureInfo("zh-CN"));
        public string Time => !Observed ? "未记录" : Info.Duration(Millis);
        public string StartText => !Observed ? "—" : Launches.ToString("N0", Info.Display);
        public string State => !Observed ? "未记录" : Partial ? "有缺口" : Date == DateTime.Today ? "进行中" : "已记录";
        public double Height
        {
            get; set;
        }
    }
    internal sealed class Report
    {
        public DateTime Start, End;
        public List<UsageRow> Items = new List<UsageRow>();
        public List<UsageDay> Days = new List<UsageDay>();
        public string[] Zones = Array.Empty<string>();
        public long TotalMs => Items.Sum(i => i.Millis);
        public long Launches => Items.Sum(i => i.Launches);
        public Cover Total = new Cover();
        public PeriodComparison Comparison;
        public int Incomplete => Days.Count(d => d.Partial || !d.Observed);
        public int Covered => Days.Count(d => d.Observed);
        public static DateTime Monday(DateTime date) => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        public static DateTime First(DateTime date) => new DateTime(date.Year, date.Month, 1);
        public static (DateTime Start, DateTime End) Bounds(string period, DateTime date, DateTime? since = null)
        {
            var today = date.Date;
            var week = Monday(today);
            var month = First(today);
            return period switch
            {
                "昨天" => (today.AddDays(-1), today.AddDays(-1)),
                "本周" => (week, today),
                "上周" => (week.AddDays(-7), week.AddDays(-1)),
                "本月" => (month, today),
                "上月" => (month.AddMonths(-1), month.AddDays(-1)),
                "近 7 天" => (today.AddDays(-6), today),
                "近 30 天" => (today.AddDays(-29), today),
                "累计" => (since.HasValue && since.Value.Date <= today ? since.Value.Date : today, today),
                _ => (today, today)
            };
        }
        private static bool Within(string day, string first, string last) => string.CompareOrdinal(day, first) >= 0 && string.CompareOrdinal(day, last) <= 0;
        public static Report Build(Batch data, DateTime start, DateTime end, Func<string, string> name, string sort = "前台时长", string app = null, DateTime? enabled = null)
        {
            start = start.Date;
            end = end.Date;
            if (start > end)
                throw new ArgumentException("开始日期不能晚于结束日期");
            if ((end - start).TotalDays > 20000)
                throw new ArgumentException("请缩短查询的日期范围");
            var r = new Report { Start = start, End = end };
            string a = Info.Day(start), b = Info.Day(end);
            var rows = data.Counts.Where(x => Within(x.Day, a, b) && (app == null || x.App == app)).ToList();
            var covers = data.Coverage.Where(c => Within(c.Day, a, b)).ToList();
            foreach (var c in covers)
                r.Total.Add(c);
            r.Zones = covers.Select(c => c.Zone).Distinct().ToArray();
            foreach (var g in rows.GroupBy(x => x.App))
            {
                long time = g.Sum(x => x.Millis), launches = g.Sum(x => x.Launches);
                if (time == 0 && launches == 0)
                    continue;
                long max = g.Max(x => x.LastUtc);
                r.Items.Add(new UsageRow
                {
                    App = g.Key,
                    Name = name(g.Key),
                    Millis = time,
                    Launches = launches,
                    Days = g.Where(x => x.Millis > 0).Select(x => x.Day).Distinct().Count(),
                    Last = max > 0 ? new DateTime(max, DateTimeKind.Utc) : (DateTime?)null
                });
            }
            Func<UsageRow, long> pick = sort switch
            {
                "启动次数" => x => x.Launches,
                "活跃天数" => x => x.Days,
                "最近使用" => x => x.Last?.Ticks ?? 0,
                _ => x => x.Millis
            };
            r.Items = r.Items.OrderByDescending(pick).ThenByDescending(x => x.Millis).ThenBy(x => x.Name).ToList();
            long highest = r.Items.Count > 0 ? Math.Max(1, pick(r.Items[0])) : 1;
            int rank = 0;
            long sum = r.TotalMs;
            foreach (var x in r.Items)
            {
                x.Rank = ++rank;
                x.Share = sum > 0 ? (double)x.Millis / sum : 0;
                x.Relative = (double)pick(x) / highest;
            }
            var groups = rows.ToLookup(x => x.Day);
            var byDay = covers.ToLookup(x => x.Day);
            for (var day = start; day <= end; day = day.AddDays(1))
            {
                var key = Info.Day(day);
                var c = new Cover { Zone = byDay[key].FirstOrDefault()?.Zone };
                foreach (var item in byDay[key])
                    c.Add(item);
                var row = new UsageDay
                {
                    Date = day,
                    Millis = groups[key].Sum(x => x.Millis),
                    Launches = groups[key].Sum(x => x.Launches),
                    Missing = c.Missing,
                    Unknown = c.Unknown,
                    Inactive = c.Inactive,
                    Observed = c.Recorded + c.Inactive + c.Unknown + c.Excluded > 0,
                    Partial = c.Missing > 0 || c.StartMissing > 0 || c.Unknown > 0 || byDay[key].Count() > 1 ||
                        (day < DateTime.Today && !ObservationQuality.CompleteDay(c, day, true)) ||
                        (enabled.HasValue && day == enabled.Value.Date && enabled.Value.TimeOfDay > TimeSpan.Zero)
                };
                r.Days.Add(row);
            }
            long peak = Math.Max(1, r.Days.Max(x => x.Millis));
            foreach (var d in r.Days)
                d.Height = d.Millis * 100d / peak;
            return r;
        }
    }

    internal sealed class RareChoice
    {
        public Installed App;
        public long? Bytes;
        public string Reason;
        public bool Eligible;
        public DateTime? Last;
        public int Days;
        public bool Seen;
    }

    internal static class UsageRules
    {
        public static List<RareChoice> Assess(IEnumerable<Installed> apps, Dictionary<string, Preference> preferences,
            Batch history, DateTime now, DateTime? enabledUtc, int window, string volume, bool running,
            Func<string, long> exclusionReset = null)
        {
            var from = now.Date.AddDays(-window);
            string begin = Info.Day(from), end = Info.Day(now);
            // 只比较已经结束的本地自然日。今天如果已使用，也应立即排除。
            string reason = null;
            if (!enabledUtc.HasValue || enabledUtc.Value.ToLocalTime() > from)
                reason = "观察期不足";
            else if (!running)
                reason = "记录已暂停或关闭";
            var coverage = history.Coverage.Where(c => string.CompareOrdinal(c.Day, begin) >= 0 && string.CompareOrdinal(c.Day, end) <= 0).ToLookup(c => c.Day);
            if (reason == null)
            {
                for (var day = from; day < now.Date; day = day.AddDays(1))
                {
                    var cover = coverage[Info.Day(day)].ToList();
                    if (cover.Count != 1 || cover[0].Missing > 0 || cover[0].Unknown > 0)
                    {
                        reason = "记录有缺口";
                        break;
                    }
                    if (!ObservationQuality.CompleteDay(cover[0], day))
                    {
                        reason = "覆盖未核实";
                        break;
                    }
                }
                if (coverage[end].Any(c => c.Missing > 0 || c.Unknown > 0))
                    reason = "今天有记录缺口";
            }
            var byApp = history.Counts.Where(x => x.Millis > 0).ToLookup(c => c.App, Info.CI);
            var result = new List<RareChoice>();
            foreach (var app in apps)
            {
                if (!app.On(volume))
                    continue;
                var pref = preferences.TryGetValue(app.Id, out var p) ? p : null;
                var list = byApp[app.Id].ToList();
                var last = list.Count > 0 ? list.Max(x => x.LastUtc) : 0;
                int used = list.Where(x => string.CompareOrdinal(x.Day, begin) >= 0 && string.CompareOrdinal(x.Day, end) <= 0).Select(x => x.Day).Distinct().Count();
                var r = new RareChoice { App = app, Bytes = app.SizeOn(volume), Days = used, Last = last > 0 ? new DateTime(last, DateTimeKind.Utc) : (DateTime?)null, Seen = last > 0 };
                if (pref?.Keep == true)
                    r.Reason = "已标记保留";
                else if (pref?.Excluded == true)
                    r.Reason = "已排除统计";
                else if (app.Background)
                    r.Reason = "后台组件不适用";
                else if (!r.Bytes.HasValue || r.Bytes == 0 || app.Offline)
                    r.Reason = "容量未核实";
                else if (app.HasGap(volume))
                    r.Reason = "占用不完整";
                else if (used != 0)
                    r.Reason = "期内使用 " + used + " 天";
                else if (reason != null)
                    r.Reason = reason;
                else if (app.Discovered <= 0 || new DateTime(app.Discovered, DateTimeKind.Utc).ToLocalTime() > from)
                    r.Reason = "发现时间不足";
                else if ((exclusionReset?.Invoke(app.Id) ?? 0) > from.ToUniversalTime().Ticks)
                    r.Reason = "统计范围曾变更";
                else
                {
                    r.Reason = "近 " + window + " 个完整日未观察到使用";
                    r.Eligible = true;
                }
                result.Add(r);
            }
            return result.OrderByDescending(x => x.Eligible).ThenByDescending(x => x.Bytes).ThenBy(x => x.App.Name).ToList();
        }
    }
}
