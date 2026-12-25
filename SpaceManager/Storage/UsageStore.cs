using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    internal sealed partial class Store
    {
        public void SetRecordingState(bool enabled, bool paused)
        {
            Transaction(tx => { Put("tracking", enabled ? "1" : "0", tx); Put("paused", paused ? "1" : "0", tx); });
        }
        public void SaveUsage(Batch data, DateTime until, string state, string note = "", bool startSession = false)
        {
            Transaction(tx =>
            {
                foreach (var r in data.Counts)
                {
                    Execute(@"INSERT INTO counts(app,day,zone,millis,launches,lastUtc) VALUES ($0,$1,$2,$3,$4,$5)
ON CONFLICT(app,day,zone) DO UPDATE SET millis=millis+excluded.millis,launches=launches+excluded.launches,lastUtc=max(lastUtc,excluded.lastUtc)",
                        tx, r.App, r.Day, r.Zone, r.Millis, r.Launches, r.LastUtc);
                }
                foreach (var c in data.Coverage)
                {
                    Execute(@"INSERT INTO cover(day,zone,recorded,inactive,missing,excluded,unknown,startMissing) VALUES ($0,$1,$2,$3,$4,$5,$6,$7)
ON CONFLICT(day,zone) DO UPDATE SET recorded=recorded+excluded.recorded,inactive=inactive+excluded.inactive,missing=missing+excluded.missing,excluded=cover.excluded+excluded.excluded,unknown=unknown+excluded.unknown,startMissing=startMissing+excluded.startMissing",
                        tx, c.Day, c.Zone, c.Recorded, c.Inactive, c.Missing, c.Excluded, c.Unknown, c.StartMissing);
                }
                Put("confirmed", until.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture), tx);
                Put("collectorState", state, tx);
                if (startSession)
                {
                    Execute("INSERT OR IGNORE INTO meta(k,v) VALUES('enabledSince',$0)", tx, until.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Put("savedZone", TimeZoneInfo.Local.Id, tx);
                    Put("tracking", "1", tx);
                    Put("paused", "0", tx);
                }
                if (state == "disabled" || state == "paused")
                {
                    Put("tracking", state == "paused" ? "1" : "0", tx);
                    Put("paused", state == "paused" ? "1" : "0", tx);
                }
                if (!string.IsNullOrEmpty(note))
                    Execute("INSERT OR REPLACE INTO gaps(stamp,untilUtc,reason) VALUES ($0,$0,$1)", tx, until.Ticks, Info.Clean(note, 80));
            });
        }
        public void StartRecording(DateTime utc)
        {
            var last = Number("confirmed");
            var start = Number("enabledSince");
            var savedZone = Get("savedZone");
            string prior = Get("collectorState");
            var data = new Batch();
            if (start > 0 && last > 0 && last < utc.Ticks && last > DateTime.MinValue.Ticks && last < DateTime.MaxValue.Ticks)
            {
                var zone = TimeZoneInfo.Local;
                if (savedZone.Length > 0)
                    try
                    {
                        zone = TimeZoneInfo.FindSystemTimeZoneById(savedZone);
                    }
                    catch (TimeZoneNotFoundException) { }
                    catch (InvalidTimeZoneException) { }
                var delta = Math.Min((utc.Ticks - last) / 10000, 3660L * 86400000);
                Timeline.AddPeriod(data, utc.AddMilliseconds(-delta), delta, zone, Presence.Missing);
            }
            SaveUsage(data, utc, "active", start <= 0 ? "首次启用" : prior == "paused" ? "恢复记录" : "开始新会话", true);
        }
        public Batch ReadUsage(DateTime start, DateTime end)
        {
            var data = new Batch();
            string a = Info.Day(start), b = Info.Day(end);
            lock (gate)
            {
                Query("SELECT app,day,zone,millis,launches,lastUtc FROM counts WHERE day>=$0 AND day<=$1", r =>
                {
                    var item = data.Row(r.GetString(0), r.GetString(1), r.GetString(2));
                    item.Millis = r.GetInt64(3);
                    item.Launches = r.GetInt64(4);
                    item.LastUtc = r.GetInt64(5);
                }, a, b);
                Query("SELECT day,zone,recorded,inactive,missing,excluded,unknown,startMissing FROM cover WHERE day>=$0 AND day<=$1", r =>
                {
                    var c = data.Period(r.GetString(0), r.GetString(1));
                    c.Recorded = r.GetInt64(2);
                    c.Inactive = r.GetInt64(3);
                    c.Missing = r.GetInt64(4);
                    c.Excluded = r.GetInt64(5);
                    c.Unknown = r.GetInt64(6);
                    c.StartMissing = r.GetInt64(7);
                }, a, b);
            }
            return data;
        }
        public List<(DateTime Stamp, string Note)> RecentChanges()
        {
            var result = new List<(DateTime, string)>();
            Query("SELECT stamp,reason FROM gaps ORDER BY stamp DESC LIMIT 40", r => result.Add((new DateTime(r.GetInt64(0), DateTimeKind.Utc), r.GetString(1))));
            return result;
        }
        public void ClearUsage()
        {
            Transaction(tx =>
            {
                Execute("DELETE FROM counts;DELETE FROM cover;DELETE FROM gaps;", tx);
                Execute("DELETE FROM meta WHERE k IN ('confirmed','collectorState','enabledSince','savedZone','tracking','paused','usageHistoryReset') OR k LIKE 'excludeSince.%'", tx);
            });
            Execute("PRAGMA wal_checkpoint(TRUNCATE)");
        }
    }
}
