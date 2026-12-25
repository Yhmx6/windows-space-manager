using System;
using System.IO;

namespace SpaceManager
{
    // 只保存上一修订到当前修订的汇总。文件路径及逐实体对比只在本次事务中使用。
    public sealed class VolumeChanges
    {
        public long FromGeneration { get; set; }
        public long FromRevision { get; set; }
        public long ComparedAt { get; set; }
        public string Mode { get; set; } = "";
        public long NewFiles { get; set; }
        public long NewBytes { get; set; }
        public long GoneFiles { get; set; }
        public long GoneBytes { get; set; }
        public long Moved { get; set; }
        public long Reassigned { get; set; }
        public long ReassignedBytes { get; set; }
        public long Resized { get; set; }
        public long ResizedBytes { get; set; }
        public long CoveredFiles { get; set; }
        public long CoveredBytes { get; set; }
        public long? ReservedChange { get; set; }
        public long? UsedChange { get; set; }
        public long PendingChange { get; set; }
        public long ScopeChange { get; set; }
        public bool Comparable { get; set; }
        internal VolumeChanges Copy() => (VolumeChanges)MemberwiseClone();

        internal static void Begin(IndexSql db, bool full)
        {
            db.Exec("CREATE TEMP TABLE newly_covered(k TEXT PRIMARY KEY) WITHOUT ROWID;");
            if (full) return;
            // 仅在发生首次变更时捕获该实体原来的计费行。新增别名也要先检查原来有无主路径。
            db.Exec(@"CREATE TEMP TABLE prior(k TEXT PRIMARY KEY, amount INTEGER, t INTEGER, parent INTEGER, name TEXT) WITHOUT ROWID;
CREATE TEMP TRIGGER before_new BEFORE INSERT ON main.entry WHEN NEW.folder=0 AND NEW.k<>'' AND NEW.skip IS NULL BEGIN
  INSERT OR IGNORE INTO prior SELECT k,bytes,bill,p,name FROM entry INDEXED BY by_identity
    WHERE g=NEW.g AND k=NEW.k AND k<>'' AND bill>0;
  INSERT OR IGNORE INTO prior(k) VALUES(NEW.k);
END;
CREATE TEMP TRIGGER before_gone BEFORE DELETE ON main.entry WHEN OLD.bill>0 BEGIN
  INSERT OR IGNORE INTO prior VALUES(OLD.k,OLD.bytes,OLD.bill,OLD.p,OLD.name);
END;
CREATE TEMP TRIGGER before_adjust BEFORE UPDATE OF bill,bytes ON main.entry
  WHEN OLD.bill>0 AND (OLD.bill<>NEW.bill OR OLD.bytes<>NEW.bytes) BEGIN
  INSERT OR IGNORE INTO prior VALUES(OLD.k,OLD.bytes,OLD.bill,OLD.p,OLD.name);
END;");
        }
        internal static void Covered(IndexSql db,long g,long start,long end)
        {
            if (end <= start) return;
            db.Exec(@"INSERT OR IGNORE INTO newly_covered SELECT k FROM entry
WHERE g=$0 AND n>$1 AND n<=$2 AND folder=0 AND skip IS NULL AND k<>''",g,start,end);
        }

        internal static VolumeChanges Compare(IndexSql db,Volume before,Volume after,bool full,bool metadata)
        {
            var change = new VolumeChanges
            {
                FromGeneration=before.Generation, FromRevision=before.Revision, ComparedAt=DateTime.UtcNow.Ticks,
                Mode=metadata?"归属更新":full?"完整核对":"增量核对",
                Comparable=before.Generation>0 && before.IndexError==null && Ntfs.Same(before.IndexRoot,after.IndexRoot),
                PendingChange=after.PendingBytes-before.PendingBytes, ScopeChange=after.Skipped-before.Skipped
            };
            if (!change.Comparable) return change;
            change.ReservedChange=after.LastMeasuredReserve-before.LastMeasuredReserve;
            change.UsedChange=after.LastMeasuredUsed-before.LastMeasuredUsed;
            // 两个完整代用各自的计费路径比较；增量只访问发生过写入的键。
            string previous=full ? @"SELECT e.k,e.bytes amount,e.bill t,p.dir parent,e.name FROM entry e
LEFT JOIN entry p ON p.g=e.g AND p.n=e.p WHERE e.g=$1 AND e.bill>0" :
                "SELECT k,amount,t,parent,name FROM prior WHERE $1>0";
            string parent=full?"np.dir":"n.p";
            string sql=@"WITH old AS ("+previous+@")
SELECT o.amount,n.bytes,o.parent IS NOT "+parent+@" OR o.name IS NOT n.name,
       a.owner IS NOT b.owner OR a.kind IS NOT b.kind OR a.role IS NOT b.role, c.k IS NOT NULL
FROM old o LEFT JOIN entry n INDEXED BY by_identity ON n.g=$0 AND n.k=o.k AND n.k<>'' AND n.bill>0
"+(full?"LEFT JOIN entry np ON np.g=n.g AND np.n=n.p":"")+@"
LEFT JOIN decision a ON a.t=o.t LEFT JOIN decision b ON b.t=n.bill
LEFT JOIN newly_covered c ON c.k=o.k
WHERE o.amount IS NOT n.bytes OR o.parent IS NOT "+parent+@" OR o.name IS NOT n.name
   OR a.owner IS NOT b.owner OR a.kind IS NOT b.kind OR a.role IS NOT b.role";
            if(full) sql+=@"
UNION ALL SELECT NULL,n.bytes,0,0,c.k IS NOT NULL FROM entry n
LEFT JOIN newly_covered c ON c.k=n.k
WHERE n.g=$0 AND n.bill>0 AND NOT EXISTS(
 SELECT 1 FROM entry e INDEXED BY by_identity WHERE e.g=$1 AND e.k=n.k AND e.k<>'' AND e.bill>0)";
            db.Read(sql,r=>
            {
                if (r.IsDBNull(0))
                {
                    if (r.IsDBNull(1)) return;
                    if (r.GetInt32(4)!=0) {change.CoveredFiles++; change.CoveredBytes+=r.GetInt64(1);}
                    else {change.NewFiles++; change.NewBytes+=r.GetInt64(1);}
                }
                else if(r.IsDBNull(1)) {change.GoneFiles++;change.GoneBytes+=r.GetInt64(0);}
                else
                {
                    if(r.GetInt32(2)!=0)change.Moved++;
                    if(r.GetInt32(3)!=0){change.Reassigned++;change.ReassignedBytes+=r.GetInt64(1);}
                    long delta=r.GetInt64(1)-r.GetInt64(0);
                    if(delta!=0){change.Resized++;change.ResizedBytes+=delta;}
                }
            },after.Generation,before.Generation);
            // 汇总有误则不展示推测的变化；首要计量仍由独立的单实体守恒校验保护。
            change.Comparable=after.Measured-before.Measured==change.NewBytes+change.CoveredBytes-change.GoneBytes+change.ResizedBytes &&
                after.Files-before.Files==change.NewFiles+change.CoveredFiles-change.GoneFiles;
            return change;
        }
    }
}
