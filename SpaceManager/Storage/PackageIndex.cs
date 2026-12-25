using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpaceManager
{
    public sealed class PackageCoverage
    {
        public long CheckedAt { get; set; }
        public int Registered { get; set; }
        public int Unreadable { get; set; }
        public bool Incomplete { get; set; }
        public int Covered { get; set; }
        public int Supplemental { get; set; }
        public long Bytes { get; set; }
        public long Files { get; set; }
        internal PackageCoverage Copy() => (PackageCoverage)MemberwiseClone();
    }

    internal sealed partial class FileIndex
    {
        internal const string PackageSchema = @"CREATE TABLE IF NOT EXISTS package_root(
g INTEGER NOT NULL, n INTEGER NOT NULL, family TEXT NOT NULL, fullname TEXT NOT NULL, title TEXT NOT NULL,
role TEXT NOT NULL, attached INTEGER NOT NULL, PRIMARY KEY(g,n)) WITHOUT ROWID;";

        // WindowsApps 本身可能无法打开。只枚举系统明确给出的直属路径，受限父行继续保留原跳过原因。
        internal static void MergeRegistered(IndexSql db, long g, TreeReader reader, PackageCatalog catalog,
            IProgress<ProgressInfo> progress = null)
        {
            var disk = reader.Disk;
            var rows = catalog.Entries.Where(x=>x.BelongsTo(reader.Root))
                .GroupBy(x=>x.Location,Info.CI).Select(x=>x.First()).ToDictionary(x=>x.Location,Info.CI);
            var stats = disk.Packages = new PackageCoverage { Registered=rows.Count, Incomplete=!catalog.Complete };
            var old = new Dictionary<string,(long N,long Parent,bool Attached,string Identity)>(Info.CI);
            db.Exec(@"DELETE FROM package_root WHERE g=$0 AND NOT EXISTS(
SELECT 1 FROM entry e WHERE e.g=package_root.g AND e.n=package_root.n AND e.folder=1)",g);
            db.Read(@"SELECT e.dir,e.n,e.p,p.attached,p.fullname FROM package_root p
JOIN entry e ON e.g=p.g AND e.n=p.n WHERE p.g=$0",r=>
                old[r.GetString(0)]=(r.GetInt64(1),r.GetInt64(2),r.GetInt32(3)!=0,r.GetString(4)),g);
            foreach (var prev in old)
            {
                reader.Token.ThrowIfCancellationRequested();
                if (rows.ContainsKey(prev.Key) || !catalog.Complete) continue;
                db.Exec("DELETE FROM package_root WHERE g=$0 AND n=$1",g,prev.Value.N);
                if (prev.Value.Attached)
                {
                    RemoveBranch(db,g,prev.Value.N,true,"");
                    db.Exec("INSERT OR IGNORE INTO work VALUES($0,0)",prev.Value.Parent);
                }
                else TouchBranch(db,g,prev.Value.N);
            }
            int i=0;
            foreach (var pkg in rows.Values)
            {
                reader.Token.ThrowIfCancellationRequested();
                if ((i++ & 15)==0) progress?.Report(new ProgressInfo { Stage="核对当前账户的应用包",
                    Detail=disk.Name+" · 仅读取登记位置",Caption=i+" / "+rows.Count });
                db.Exec("SAVEPOINT one_package");
                try
                {
                    var parent=FindFolder(db,g,Path.GetDirectoryName(pkg.Location));
                    if (parent==null || parent.Skip!=null && parent.Skip!="没有访问权限" && parent.Skip!="无法读取或正在变化")
                        throw new IOException("没有可核对的应用包父位置。");
                    var fact=pkg.Inspect(disk,reader.Root);
                    var existing=FindFolder(db,g,pkg.Location);
                    bool attached=old.TryGetValue(pkg.Location,out var match) && match.Attached && match.N==existing?.Id;
                    bool changed=existing==null || existing.Key!=fact.TagKey || existing.Skip!=null;
                    if (!changed && attached)
                        changed=db.Long("SELECT changed FROM entry WHERE g=$0 AND n=$1",g,existing.Id)!=fact.Changed;
                    if (changed)
                    {
                        if (existing!=null)
                        {
                            RemoveBranch(db,g,existing.Id,true,existing.Key);
                            db.Exec("DELETE FROM package_root WHERE g=$0 AND n=$1",g,existing.Id);
                        }
                        long start=reader.Next;
                        existing=ScanPath.From(pkg.Location,fact);
                        existing.Id=++reader.Next;
                        existing.Parent=parent.Id;
                        existing.Depth=parent.Depth+1;
                        existing.Insert(db,g);
                        reader.VerifyFinalPaths=true;
                        try { ExpandNew(db,g,existing,reader); }
                        finally { reader.VerifyFinalPaths=false; }
                        attached=parent.Skip!=null;
                        if (attached) VolumeChanges.Covered(db,g,start,reader.Next);
                    }
                    else if (match.N!=existing.Id || match.Identity!=pkg.FullName) TouchBranch(db,g,existing.Id);
                    if (pkg.Inspect(disk,reader.Root).TagKey!=fact.TagKey)
                        throw new IOException("核对期间应用已更新。");
                    db.Exec(@"INSERT OR REPLACE INTO package_root(g,n,family,fullname,title,role,attached)
VALUES($0,$1,$2,$3,$4,$5,$6)",g,existing.Id,pkg.Family,pkg.FullName,pkg.Title,pkg.Role,attached?1:0);
                    db.Exec("RELEASE one_package");
                }
                catch (Exception ex) when (Discovery.Recoverable(ex))
                {
                    db.Exec("ROLLBACK TO one_package; RELEASE one_package");
                    reader.CheckVolume();
                    stats.Unreadable++;
                }
            }
            stats.CheckedAt=DateTime.UtcNow.Ticks;
        }

        internal static void PackageTotals(IndexSql db,long g,Volume disk)
        {
            if(disk.Packages==null || db.Long("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='package_root'")==0)return;
            var p=disk.Packages;
            p.Covered=0;p.Supplemental=0;p.Bytes=0;p.Files=0;
            db.Read(@"SELECT b.attached,coalesce(sum(r.bytes),0),coalesce(sum(r.files),0)
FROM package_root b JOIN entry e ON e.g=b.g AND e.n=b.n
LEFT JOIN roll r ON r.g=b.g AND r.n=b.n WHERE b.g=$0 GROUP BY b.n",r=>
            {
                p.Covered++;
                if(r.GetInt32(0)==0)return;
                p.Supplemental++;p.Bytes+=r.GetInt64(1);p.Files+=r.GetInt64(2);
            },g);
        }
    }

    internal sealed partial class LocalClassifier
    {
        private readonly Dictionary<long,Ownership> packageRoots=new Dictionary<long,Ownership>();
        internal void LoadPackageEvidence(IndexSql db,long g)
        {
            if(db.Long("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='package_root'")==0)return;
            db.Read(@"SELECT b.n,b.family,b.title,b.role,e.dir FROM package_root b JOIN entry e ON b.g=e.g AND b.n=e.n
WHERE b.g=$0 AND e.skip IS NULL",r=>
            {
                var family=r.GetString(1);
                var role=r.GetString(3);
                bool shared=role=="应用框架";
                string owner=(shared?"framework:":"msix:")+family;
                string title=apps.TryGetValue(owner,out var app)?app.Name:r.GetString(2);
                packageRoots[r.GetInt64(0)]=new Ownership
                {
                    Category=shared?Kind.Shared:Kind.App,Owner=owner,Title=title,Role=role,
                    Reason="Windows 当前账户的包族与实际安装位置一致，硬链接按实体去重",Origin=r.GetString(4)
                };
            },g);
        }
    }
}
