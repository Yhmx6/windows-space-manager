using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    internal sealed class FileLabel
    {
        public string Entity
        {
            get; set;
        }
        public string Path
        {
            get; set;
        }
        public string Tag
        {
            get; set;
        }
        public string Name => System.IO.Path.GetFileName(Path);
    }
    /// <summary>单用户本地数据库。每次写入均在同一连接串行化，跨表更改放入事务。</summary>
    internal sealed partial class Store : IDisposable
    {
        private static readonly Lazy<bool> Native = new Lazy<bool>(() =>
        {
            SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_e_sqlite3());
            SQLitePCL.raw.FreezeProvider();
            return true;
        }, LazyThreadSafetyMode.ExecutionAndPublication);
        private readonly object gate = new object();
        private readonly SqliteConnection db;
        private bool disposed;
        private bool fallbackSnapshot;
        public string DirectoryPath
        {
            get;
        }
        public string SQLiteVersion
        {
            get;
        }
        public Store(string directory)
        {
            _ = Native.Value;
            DirectoryPath = Path.GetFullPath(directory);
            Directory.CreateDirectory(DirectoryPath);
            var con = new SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(DirectoryPath, "space.db"),
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = false,
                DefaultTimeout = 5
            };
            db = new SqliteConnection(con.ToString());
            try
            {
                db.Open();
                SQLiteVersion = (string)Scalar("SELECT sqlite_version()");
                var version=Convert.ToInt64(Scalar("PRAGMA user_version"), System.Globalization.CultureInfo.InvariantCulture);
                Execute("PRAGMA busy_timeout=5000; PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON;");
                if (version > 4)
                    throw new InvalidOperationException("数据由较新版本创建。请使用新版程序打开，原数据已保留。");
                if(version==0 && Convert.ToInt64(Scalar("SELECT count(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%'"))>0)
                    throw new InvalidDataException("同名数据文件缺少版本标识，未写入。请先核对数据目录。");
                if(version is 1 or 2 or 3)
                {
                    // 不重写旧快照。只有可独立打开的迁移备份完成后才能更新版本。
                    string prior=Path.Combine(DirectoryPath,"before-v4-"+DateTime.UtcNow.ToString("yyyyMMddHHmmssfff")+"-"+Guid.NewGuid().ToString("N").Substring(0,6)+".db");
                    BackupTo(prior,true);
                    UpgradeSource=prior;
                }
                Execute("PRAGMA busy_timeout=5000; PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA secure_delete=ON;");
                Transaction(tx => Execute(@"
CREATE TABLE IF NOT EXISTS meta (k TEXT NOT NULL PRIMARY KEY, v TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS preferences (app TEXT PRIMARY KEY, doc TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS filetags (entity TEXT PRIMARY KEY, path TEXT NOT NULL, tag TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS jobs (id TEXT PRIMARY KEY, stamp INTEGER NOT NULL, state TEXT NOT NULL, doc TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS jobs_by_stamp ON jobs(stamp DESC);
CREATE TABLE IF NOT EXISTS jobparts (job TEXT NOT NULL REFERENCES jobs(id) ON DELETE CASCADE, source TEXT NOT NULL, doc TEXT NOT NULL, PRIMARY KEY(job,source));
CREATE TABLE IF NOT EXISTS counts (app TEXT NOT NULL, day TEXT NOT NULL, zone TEXT NOT NULL, millis INTEGER NOT NULL, launches INTEGER NOT NULL, lastUtc INTEGER NOT NULL, PRIMARY KEY(app,day,zone));
CREATE INDEX IF NOT EXISTS counts_by_day ON counts(day,app);
CREATE TABLE IF NOT EXISTS cover (day TEXT NOT NULL, zone TEXT NOT NULL, recorded INTEGER NOT NULL, inactive INTEGER NOT NULL, missing INTEGER NOT NULL, excluded INTEGER NOT NULL, unknown INTEGER NOT NULL, startMissing INTEGER NOT NULL, PRIMARY KEY(day,zone));
CREATE TABLE IF NOT EXISTS gaps (stamp INTEGER PRIMARY KEY, untilUtc INTEGER NOT NULL, reason TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS review_log (seq INTEGER PRIMARY KEY AUTOINCREMENT,vol TEXT NOT NULL,entity TEXT NOT NULL,doc TEXT NOT NULL);
CREATE INDEX IF NOT EXISTS review_identity ON review_log(vol,entity,seq);
PRAGMA user_version=4;"+CollectionsSchema+RelationSchema, tx));
            }
            catch { db.Dispose(); throw; }
        }

        private SqliteCommand Command(string sql, SqliteTransaction tx, params object[] args)
        {
            if (disposed)
                throw new ObjectDisposedException("数据文件");
            var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            cmd.Transaction = tx;
            for (int i = 0; i < args.Length; i++)
                cmd.Parameters.AddWithValue("$" + i, args[i] ?? DBNull.Value);
            return cmd;
        }
        private int Execute(string sql, SqliteTransaction tx = null, params object[] args)
        {
            lock (gate)
            {
                using var cmd = Command(sql, tx, args);
                return cmd.ExecuteNonQuery();
            }
        }
        private object Scalar(string sql, params object[] args)
        {
            lock (gate)
            {
                using var cmd = Command(sql, null, args);
                return cmd.ExecuteScalar();
            }
        }
        private void Query(string sql, Action<SqliteDataReader> read, params object[] args)
        {
            lock (gate)
            {
                using var cmd = Command(sql, null, args);
                using var rows = cmd.ExecuteReader();
                while (rows.Read())
                    read(rows);
            }
        }
        private void Transaction(Action<SqliteTransaction> action)
        {
            lock (gate)
            {
                using var tx = db.BeginTransaction();
                action(tx);
                tx.Commit();
            }
        }
        private void Put(string key, string value, SqliteTransaction tx)
        {
            Execute("INSERT OR REPLACE INTO meta(k,v) VALUES ($0,$1)", tx, key, value ?? "");
        }
        public void Set(string key, string value) => Put(key, value, null);
        public string Get(string key, string fallback = "") => (Scalar("SELECT v FROM meta WHERE k=$0", key) as string) ?? fallback;
        public bool Flag(string key, bool fallback = false) => Get(key, fallback ? "1" : "0") == "1";
        public void Toggle(string key, bool value) => Set(key, value ? "1" : "0");
        public long Number(string key, long fallback = 0) => long.TryParse(Get(key), out var v) ? v : fallback;

        private static Snapshot DecodeSnapshot(string doc)
        {
            var snap = Info.Read<Snapshot>(doc);
            if (snap == null || snap.Apps == null || snap.Volumes == null || snap.Warnings == null ||
               snap.Apps.Any(a => a == null || string.IsNullOrEmpty(a.Id) || string.IsNullOrEmpty(a.Name) || a.Roots == null ||
                  a.Roots.Any(r => r == null || !Ntfs.IsDrivePath(r.Path) || r.Bytes < 0)) ||
               snap.Apps.GroupBy(a => a.Id, Info.CI).Any(g => g.Count() > 1) ||
               snap.Volumes.Any(v => v == null || string.IsNullOrEmpty(v.Id) || !Ntfs.IsDrivePath(v.Root)))
                throw new InvalidDataException("扫描快照缺失必要信息。");
            return snap;
        }
        public Snapshot ReadSnapshot()
        {
            lock (gate)
            {
                string doc = Get("snapshot");
                if (doc.Length == 0)
                    return new Snapshot();
                try
                {
                    return DecodeSnapshot(doc);
                }
                catch (Exception error) when (Discovery.Recoverable(error) || error is InvalidCastException)
                {
                    fallbackSnapshot = true;
                    string previous = Get("previousSnapshot");
                    if (previous == "")
                        throw new InvalidDataException("本机快照格式异常。数据库仍保留，请先备份后进行修复。", error);
                    var restored = DecodeSnapshot(previous);
                    restored.Warnings.Insert(0, "本次快照不可读，已恢复上一份完整结果。建议重新扫描。");
                    return restored;
                }
            }
        }
        public void SaveSnapshot(Snapshot now, CancellationToken token = default)
        {
            var json = Info.Json(now);
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                Transaction(tx =>
                {
                    token.ThrowIfCancellationRequested();
                    if (!fallbackSnapshot)
                        Execute("INSERT OR REPLACE INTO meta(k,v) SELECT 'previousSnapshot',v FROM meta WHERE k='snapshot'", tx);
                    Put("snapshot", json, tx);
                    token.ThrowIfCancellationRequested();
                });
                fallbackSnapshot = false;
            }
        }
        public Dictionary<string, Preference> Preferences()
        {
            var values = new Dictionary<string, Preference>(Info.CI);
            Query("SELECT app,doc FROM preferences", r => values[r.GetString(0)] = Info.Read<Preference>(r.GetString(1)));
            return values;
        }
        public void SavePreference(Preference p)
        {
            if (string.IsNullOrWhiteSpace(p.Id))
                throw new ArgumentException("未识别应用");
            p.BindAdded();
            p.Tags = string.Join("，", p.TagList);
            Execute("INSERT OR REPLACE INTO preferences(app,doc) VALUES($0,$1)", null, p.Id, Info.Json(p));
        }
        public void RemovePreference(string id) => Execute("DELETE FROM preferences WHERE app=$0", null, id);
        public void Tag(string entity, string path, string text)
        {
            if (string.IsNullOrEmpty(entity))
                throw new InvalidDataException("无法确认文件身份，未保存标签。");
            if (string.IsNullOrWhiteSpace(text))
                Execute("DELETE FROM filetags WHERE entity=$0", null, entity);
            else
                Execute("INSERT OR REPLACE INTO filetags(entity,path,tag) VALUES ($0,$1,$2)", null, entity, path, Info.Clean(text, 180));
        }
        public Dictionary<string, string> FileTags()
        {
            var dict = new Dictionary<string, string>(Info.CI);
            Query("SELECT entity,tag FROM filetags", r => dict[r.GetString(0)] = r.GetString(1));
            return dict;
        }
        public List<FileLabel> TaggedFiles()
        {
            var list = new List<FileLabel>();
            Query("SELECT entity,path,tag FROM filetags ORDER BY tag COLLATE NOCASE,path COLLATE NOCASE",
                r => list.Add(new FileLabel { Entity = r.GetString(0), Path = r.GetString(1), Tag = r.GetString(2) }));
            return list;
        }
        public void ObserveTagLocations(IList<FileLabel> moved)
        {
            if (moved.Count == 0)
                return;
            Transaction(tx =>
            {
                foreach (var item in moved)
                    Execute("UPDATE filetags SET path=$0 WHERE entity=$1", tx, item.Path, item.Entity);
            });
        }
        public void TransferTags(IEnumerable<(string From, string To, string Path, bool RemoveOriginal)> moves)
        {
            var tagged = FileTags();
            if (tagged.Count == 0)
                return;
            Transaction(tx =>
            {
                foreach (var t in moves)
                {
                    if (string.IsNullOrEmpty(t.From) || !tagged.ContainsKey(t.From) || string.IsNullOrEmpty(t.To) || Info.CI.Equals(t.To, t.From))
                        continue;
                    Execute("INSERT OR REPLACE INTO filetags(entity,path,tag) SELECT $0,$1,tag FROM filetags WHERE entity=$2", tx, t.To, t.Path, t.From);
                    if (t.RemoveOriginal)
                        Execute("DELETE FROM filetags WHERE entity=$0", tx, t.From);
                }
            });
        }
        public string Integrity() => Convert.ToString(Scalar("PRAGMA quick_check"), System.Globalization.CultureInfo.InvariantCulture);
        internal string UpgradeSource {get;private set;}="";
        public void BackupTo(string file)=>BackupTo(file,false);
        private void BackupTo(string file,bool beforeUpgrade)
        {
            string dest = FilePolicy.CleanInput(file);
            if (!dest.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                throw new IOException("请选择 .db 文件");
            if (!Ntfs.SafeParents(dest, out var why, false))
                throw new IOException(why);
            if (!Ntfs.VolumeAt(dest).CanChange)
                throw new IOException("请将备份存入本机 NTFS 固定卷");
            // CreateNew 拒绝覆盖任何用户文件。保持句柄直至校验结束，期间不能替换目标文件。
            using var reservation = new FileStream(dest, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.ReadWrite);
            var cfg = new SqliteConnectionStringBuilder { DataSource = dest, Mode = SqliteOpenMode.ReadWrite, Pooling = false };
            using var target = new SqliteConnection(cfg.ToString());
            target.Open();
            lock (gate)
            {
                if (disposed)
                    throw new ObjectDisposedException("本机数据库");
                db.BackupDatabase(target);
            }
            using var cmd = target.CreateCommand();
            // 自动升级副本保留原库状态。用户导出的可携带备份另行剔除服务授权和历史采集开关。
            cmd.CommandText=beforeUpgrade?"PRAGMA trusted_schema=OFF;PRAGMA journal_mode=DELETE;PRAGMA synchronous=FULL;":
                @"PRAGMA trusted_schema=OFF;PRAGMA journal_mode=DELETE;PRAGMA synchronous=FULL;PRAGMA secure_delete=ON;
BEGIN IMMEDIATE;
UPDATE meta SET v='0' WHERE k IN ('tracking','paused');
UPDATE meta SET v='disabled' WHERE k='collectorState';
DELETE FROM meta WHERE k IN ('aiProfile','credentialIdentity','credentialProvider','aiUsage');
COMMIT;";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "PRAGMA integrity_check";
            if (!Info.CI.Equals(Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture), "ok"))
                throw new IOException("备份未通过数据库完整性检查");
            if(beforeUpgrade)
            {
                cmd.CommandText="PRAGMA user_version";
                if(Convert.ToInt64(cmd.ExecuteScalar())!=Convert.ToInt64(Scalar("PRAGMA user_version")))
                    throw new IOException("备份与原库版本不一致，已停止升级。");
                cmd.CommandText="SELECT count(*) FROM sqlite_master WHERE type='table' AND name='meta'";
                if(Convert.ToInt64(cmd.ExecuteScalar())!=1)throw new IOException("找不到旧版主库标识，未升级。");
            }
            target.Close();
            reservation.Flush(true);
        }
        public void FinishMapping(PlanItem item, string targetVolume)
        {
            // 只对本次清单内确切移动的关联根改写归属。单个文件不会自动认领整个目标父目录。
            var known = FileTags();
            var labels = item.Files.Where(f => known.ContainsKey(f.Key)).Select(f => (f.Key, f.NewKey, f.Original(item.Target), item.Recycled)).ToList();
            if (!item.Recycled && !item.Relocated)
            {
                TransferTags(labels);
                return;
            }
            RebindOrganizedItems(item,targetVolume);
            var mapping = item.Files.Where(f => f.Folder).ToDictionary(f => f.Original(item.Source), f => f, Info.CI);
            if (labels.Count == 0 && mapping.Count == 0)
                return;
            lock (gate)
            {
                var prefs = mapping.Count == 0 ? null : Preferences();
                Transaction(tx =>
                {
                    foreach (var pair in labels)
                    {
                        if (string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.NewKey) || Info.CI.Equals(pair.Key, pair.NewKey))
                            continue;
                        Execute("INSERT OR REPLACE INTO filetags(entity,path,tag) SELECT $0,$1,tag FROM filetags WHERE entity=$2", tx, pair.NewKey, pair.Item3, pair.Key);
                        Execute("DELETE FROM filetags WHERE entity=$0", tx, pair.Key);
                    }
                    if (prefs == null)
                        return;
                    foreach (var p in prefs.Values)
                    {
                        bool changed = false;
                        for (int i = 0; i < p.Folders.Count; i++)
                        {
                            var anchor = p.Anchors.FirstOrDefault(a => Ntfs.Same(a.Path, p.Folders[i]));
                            if (!mapping.TryGetValue(p.Folders[i], out var file))
                                file = anchor == null ? null : mapping.Values.FirstOrDefault(f => f.Key == anchor.Entity);
                            if (file == null || anchor != null && anchor.Entity != file.Key)
                                continue;
                            string dest = file.Original(item.Target);
                            if (anchor != null)
                                p.Anchors.Remove(anchor);
                            p.Anchors.Add(new FolderAnchor { Path = dest, Entity = file.NewKey, Volume = targetVolume });
                            p.Folders[i] = dest;
                            changed = true;
                        }
                        if (changed)
                            Execute("INSERT OR REPLACE INTO preferences(app,doc) VALUES($0,$1)", tx, p.Id, Info.Json(p));
                    }
                });
            }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                    return;
                try
                {
                    Execute("PRAGMA wal_checkpoint(TRUNCATE)");
                }
                catch (SqliteException) { }
                disposed = true;
                db.Dispose();
            }
        }
    }
}
