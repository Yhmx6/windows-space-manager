using System;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;

namespace SpaceManager
{
    internal sealed class PeriodComparison
    {
        public DateTime PreviousStart, PreviousEnd, Start, End;
        public int Days;
        public long PreviousMs, CurrentMs;
        public string PreviousLabel;
        public bool Comparable;
        public string Reason;
        public string Text
        {
            get
            {
                if (!Comparable)
                    return Reason ?? "";
                var diff = CurrentMs - PreviousMs;
                string delta = diff == 0 ? "时长相同" : (diff > 0 ? "多 " : "少 ") + Info.Duration(Math.Abs(diff));
                if (PreviousMs > 0 && diff != 0)
                    delta += "（" + (diff > 0 ? "+" : "") + ((double)diff / PreviousMs).ToString("P1", CultureInfo.GetCultureInfo("zh-CN")) + "）";
                return $"前 {Days} 个完整日比{PreviousLabel}同期" + delta;
            }
        }
    }
    internal static class ObservationQuality
    {
        public static long ExpectedMilliseconds(DateTime date, string zoneId)
        {
            try
            {
                var zone = zoneId == TimeZoneInfo.Local.Id ? TimeZoneInfo.Local : TimeZoneInfo.FindSystemTimeZoneById(zoneId);
                var from = DateTime.SpecifyKind(date.Date, DateTimeKind.Unspecified);
                var a = TimeZoneInfo.ConvertTimeToUtc(from, zone);
                var b = TimeZoneInfo.ConvertTimeToUtc(from.AddDays(1), zone);
                return (b - a).Ticks / TimeSpan.TicksPerMillisecond;
            }
            catch (Exception e) when (e is InvalidTimeZoneException || e is TimeZoneNotFoundException || e is ArgumentException)
            {
                return 0;
            }
        }
        public static bool CompleteDay(Cover c, DateTime day, bool needStarts = false)
        {
            if (c == null || c.Missing > 0 || c.Unknown > 0 || needStarts && c.StartMissing > 0)
                return false;
            long expected = ExpectedMilliseconds(day, c.Zone);
            long observed = c.Recorded + c.Inactive + c.Excluded;
            // 只容忍毫秒截断和极小时钟漂移，不用任意的“记录满若干小时”代替覆盖证据。
            return expected > 0 && Math.Abs(expected - observed) <= 2000;
        }
        public static PeriodComparison Compare(string period, DateTime localToday, DateTime? enabled, Batch data)
        {
            var r = new PeriodComparison();
            if (period != "本周" && period != "上周" && period != "本月" && period != "上月")
                return r;
            var bounds = Report.Bounds(period, localToday);
            bool weekly = period.EndsWith("周", StringComparison.Ordinal);
            r.Start = bounds.Start;
            r.PreviousStart = weekly ? r.Start.AddDays(-7) : r.Start.AddMonths(-1);
            r.PreviousLabel = period == "上周" ? "前一周" : period == "上月" ? "前一月" : weekly ? "上周" : "上月";
            r.Days = Math.Min((r.Start - r.PreviousStart).Days, (bounds.End - r.Start).Days + (bounds.End.Date == localToday.Date ? 0 : 1));
            if (r.Days < 1)
            {
                r.Reason = "本期首日尚未结束，暂不比较";
                return r;
            }
            r.End = r.Start.AddDays(r.Days - 1);
            r.PreviousEnd = r.PreviousStart.AddDays(r.Days - 1);
            if (!enabled.HasValue || enabled.Value > r.PreviousStart)
            {
                r.Reason = "上个同期未完整记录，暂不比较";
                return r;
            }
            var lookup = data.Coverage.ToLookup(c => c.Day);
            string zone = null;
            for (int i = 0; i < r.Days; i++)
            {
                foreach (bool prior in new[] { true, false })
                {
                    var date = (prior ? r.PreviousStart : r.Start).AddDays(i);
                    var rows = lookup[Info.Day(date)].ToList();
                    if (rows.Count != 1 || !CompleteDay(rows[0], date) || rows[0].Excluded > 0 || zone != null && zone != rows[0].Zone)
                    {
                        r.Reason = "两期覆盖不完整或范围不同，暂不比较";
                        return r;
                    }
                    zone = rows[0].Zone;
                    if (prior)
                        r.PreviousMs += rows[0].Recorded;
                    else
                        r.CurrentMs += rows[0].Recorded;
                }
            }
            r.Comparable = true;
            return r;
        }
    }
}
