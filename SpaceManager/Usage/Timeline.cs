using System;
using System.Collections.Generic;
using System.Linq;

namespace SpaceManager
{
    internal enum Presence
    {
        Active, Inactive, Excluded, Unknown, Missing
    }

    internal sealed class DayCount
    {
        public string App
        {
            get; set;
        }
        public string Day
        {
            get; set;
        }
        public string Zone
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
        public long LastUtc
        {
            get; set;
        }
        public DayCount Copy() => (DayCount)MemberwiseClone();
    }
    internal sealed class Cover
    {
        public string Day
        {
            get; set;
        }
        public string Zone
        {
            get; set;
        }
        public long Recorded
        {
            get; set;
        }
        public long Inactive
        {
            get; set;
        }
        public long Excluded
        {
            get; set;
        }
        public long Missing
        {
            get; set;
        }
        public long Unknown
        {
            get; set;
        }
        public long StartMissing
        {
            get; set;
        }
        public Cover Copy() => (Cover)MemberwiseClone();
        public void Add(Cover r)
        {
            Recorded += r.Recorded;
            Inactive += r.Inactive;
            Excluded += r.Excluded;
            Missing += r.Missing;
            Unknown += r.Unknown;
            StartMissing += r.StartMissing;
        }
    }
    internal sealed class Batch
    {
        private readonly Dictionary<(string id, string day, string zone), DayCount> counts = new Dictionary<(string, string, string), DayCount>();
        private readonly Dictionary<(string day, string zone), Cover> coverage = new Dictionary<(string, string), Cover>();
        public IEnumerable<DayCount> Counts => counts.Values;
        public IEnumerable<Cover> Coverage => coverage.Values;
        public bool Empty => counts.Count == 0 && coverage.Count == 0;
        public DayCount Row(string id, string day, string zone)
        {
            var key = (id, day, zone);
            if (!counts.TryGetValue(key, out var count))
                counts[key] = count = new DayCount { App = id, Day = day, Zone = zone };
            return count;
        }
        public Cover Period(string day, string zone)
        {
            var key = (day, zone);
            if (!coverage.TryGetValue(key, out var c))
                coverage[key] = c = new Cover { Day = day, Zone = zone };
            return c;
        }
        public void Merge(Batch other, DateTime? start = null, DateTime? end = null)
        {
            string a = start.HasValue ? Info.Day(start.Value) : null, b = end.HasValue ? Info.Day(end.Value) : null;
            bool Has(string day) => (a == null || string.CompareOrdinal(day, a) >= 0) && (b == null || string.CompareOrdinal(day, b) <= 0);
            foreach (var x in other.Counts)
            {
                if (!Has(x.Day))
                    continue;
                var r = Row(x.App, x.Day, x.Zone);
                r.Millis += x.Millis;
                r.Launches += x.Launches;
                r.LastUtc = Math.Max(r.LastUtc, x.LastUtc);
            }
            foreach (var c in other.Coverage)
                if (Has(c.Day))
                    Period(c.Day, c.Zone).Add(c);
        }
        public Batch Copy()
        {
            var r = new Batch();
            r.Merge(this);
            return r;
        }
        public void Clear()
        {
            counts.Clear();
            coverage.Clear();
        }
    }

    internal sealed class Observation
    {
        public DateTime Utc;
        public long Tick;
        public long LastInput;
        public Presence State;
        public string App;
        public bool Always;
        public bool StartEvidence = true;
        public bool NewLaunch;
        public TimeZoneInfo Zone;
        public Observation Copy() => (Observation)MemberwiseClone();
    }

    /// <summary>仅聚合时长与次数。相邻事件的左端点独占区间，不记录窗口内容。</summary>
    internal sealed class Timeline
    {
        public const long IdleMs = 300000;
        public readonly Batch Buffer = new Batch();
        public Observation Current
        {
            get; private set;
        }
        public bool Idle => Current != null && !Current.Always && Current.State == Presence.Active && Current.Tick - Current.LastInput >= IdleMs;
        public void Reset()
        {
            Current = null;
            Buffer.Clear();
        }
        public static DateTime WholeMs(DateTime when) => new DateTime(when.Ticks - when.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);

        // 距离下一个本地日界的 UTC 时刻。在夏令时异常日按 UTC 逐段找到首个不同的本地日期。
        private static DateTime NextLocalDay(DateTime utc, TimeZoneInfo zone)
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(utc, zone);
            var next = DateTime.SpecifyKind(local.Date.AddDays(1), DateTimeKind.Unspecified);
            if (!zone.IsInvalidTime(next) && !zone.IsAmbiguousTime(next))
            {
                var value = TimeZoneInfo.ConvertTimeToUtc(next, zone);
                if (value > utc)
                    return value;
            }
            long lo = utc.Ticks / 10000, hi = lo + 36 * 3600000L;
            while (hi - lo > 1)
            {
                long mid = (lo + hi) / 2;
                if (TimeZoneInfo.ConvertTimeFromUtc(new DateTime(mid * 10000, DateTimeKind.Utc), zone).Date == local.Date)
                    lo = mid;
                else
                    hi = mid;
            }
            return new DateTime(hi * 10000, DateTimeKind.Utc);
        }
        public static void AddPeriod(Batch result, DateTime start, long millis, TimeZoneInfo zone, Presence state,
            string app = null, bool startEvidence = true)
        {
            if (millis <= 0)
                return;
            if (zone == null)
                zone = TimeZoneInfo.Local;
            if (state == Presence.Active && string.IsNullOrEmpty(app))
                state = Presence.Unknown;
            var utc = WholeMs(start);
            long remaining = millis;
            while (remaining > 0)
            {
                string day = Info.Day(TimeZoneInfo.ConvertTimeFromUtc(utc, zone));
                long segment = remaining;
                var end = utc.AddMilliseconds(remaining - 1);
                if (remaining > 86400000L || TimeZoneInfo.ConvertTimeFromUtc(end, zone).Date != TimeZoneInfo.ConvertTimeFromUtc(utc, zone).Date)
                {
                    segment = Math.Min(remaining, Math.Max(1, (NextLocalDay(utc, zone).Ticks - utc.Ticks) / 10000));
                }
                var cover = result.Period(day, zone.Id);
                switch (state)
                {
                    case Presence.Active:
                        var row = result.Row(app, day, zone.Id);
                        row.Millis += segment;
                        row.LastUtc = Math.Max(row.LastUtc, utc.Ticks + segment * 10000 - 1);
                        cover.Recorded += segment;
                        if (!startEvidence)
                            cover.StartMissing += segment;
                        break;
                    case Presence.Inactive:
                        cover.Inactive += segment;
                        break;
                    case Presence.Missing:
                        cover.Missing += segment;
                        break;
                    case Presence.Excluded:
                        cover.Excluded += segment;
                        break;
                    case Presence.Unknown:
                        cover.Unknown += segment;
                        break;
                }
                remaining -= segment;
                utc = utc.AddMilliseconds(segment);
            }
        }
        public void Step(Observation now, bool gap = false)
        {
            now.Utc = WholeMs(now.Utc);
            now.Zone ??= TimeZoneInfo.Local;
            now.LastInput = Math.Min(now.Tick, now.LastInput);
            var prev = Current;
            if (prev != null)
            {
                if (now.Tick < prev.Tick)
                    return;
                long dt = now.Tick - prev.Tick;
                long wall = (now.Utc.Ticks - prev.Utc.Ticks) / 10000;
                if (gap || Math.Abs(wall - dt) > 5000 || prev.Zone.Id != now.Zone.Id)
                {
                    // 不把休眠、时钟跳变或崩溃后的整段时间记在旧前台名下。
                    long uncertain = wall > 0 && wall < 3660L * 86400000 ? wall : dt;
                    AddPeriod(Buffer, prev.Utc, Math.Min(uncertain, 3660L * 86400000), prev.Zone, Presence.Missing);
                }
                else if (dt > 0)
                {
                    if (prev.State == Presence.Missing || prev.State == Presence.Inactive || prev.Always)
                        AddPeriod(Buffer, prev.Utc, dt, prev.Zone, prev.State, prev.App, prev.StartEvidence);
                    else
                    {
                        long cut = Math.Max(prev.Tick, Math.Min(now.Tick, prev.LastInput + IdleMs));
                        long resume = now.Tick;
                        if (now.LastInput > prev.LastInput && now.LastInput >= prev.Tick)
                            resume = Math.Max(cut, now.LastInput);
                        AddPeriod(Buffer, prev.Utc, cut - prev.Tick, prev.Zone, prev.State, prev.App, prev.StartEvidence);
                        AddPeriod(Buffer, prev.Utc.AddMilliseconds(cut - prev.Tick), resume - cut, prev.Zone, Presence.Inactive);
                        AddPeriod(Buffer, prev.Utc.AddMilliseconds(resume - prev.Tick), now.Tick - resume, prev.Zone, prev.State, prev.App, prev.StartEvidence);
                    }
                }
            }
            Current = now;
            if (now.NewLaunch && now.StartEvidence && now.State == Presence.Active && !Idle && !string.IsNullOrEmpty(now.App))
            {
                var day = Info.Day(TimeZoneInfo.ConvertTimeFromUtc(now.Utc, now.Zone));
                Buffer.Row(now.App, day, now.Zone.Id).Launches++;
            }
        }
    }

    internal sealed class LaunchBook
    {
        private readonly Dictionary<(int pid, long birth), long> observed = new Dictionary<(int, long), long>();
        private long begin;
        public void Begin(long startedUtc)
        {
            begin = startedUtc;
            observed.Clear();
        }
        public bool Observe(int pid, long birth, long now, bool foreground, bool eligible)
        {
            if (!foreground || pid <= 0 || birth <= 0 || birth > now || !eligible)
                return false;
            var key = (pid, birth);
            if (observed.ContainsKey(key))
                return false;
            observed[key] = now;
            if (observed.Count > 8192)
                foreach (var removed in observed.Where(x => x.Value < now - TimeSpan.TicksPerDay).ToArray())
                    observed.Remove(removed.Key);
            if (birth < begin || now - birth > TimeSpan.TicksPerMinute * 2)
                return false;
            return true;
        }
    }
}
