using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        private static bool IsMissing(string path)
        {
            if(Ntfs.TryFlags(path,out _))return false;
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error() is 2 or 3;
        }
        private static void TouchBranch(IndexSql sql,long g,long n)
        {
            sql.Exec(@"WITH RECURSIVE branch(n) AS (VALUES($1) UNION ALL
 SELECT e.n FROM branch b CROSS JOIN entry e INDEXED BY by_parent ON e.g=$0 AND e.p=b.n AND e.folder=1 AND e.skip IS NULL)
INSERT OR REPLACE INTO work SELECT n,1 FROM branch",g,n);
        }
        private static void RemoveBranch(IndexSql sql,long g,long n,bool folder,string key)
        {
            if(!folder)
            {
                if(!string.IsNullOrEmpty(key))sql.Exec("INSERT OR IGNORE INTO touched VALUES($0)",key);
                sql.Exec("DELETE FROM entry WHERE g=$0 AND n=$1",g,n);
                return;
            }
            sql.Exec(@"CREATE TEMP TABLE IF NOT EXISTS removed(n INTEGER PRIMARY KEY);
DELETE FROM removed;
WITH RECURSIVE branch(n) AS (VALUES($1) UNION ALL SELECT e.n FROM branch b CROSS JOIN entry e INDEXED BY by_parent ON e.g=$0 AND e.p=b.n)
INSERT INTO removed SELECT n FROM branch;
INSERT OR IGNORE INTO touched SELECT e.k FROM removed b CROSS JOIN entry e ON e.g=$0 AND e.n=b.n WHERE e.k<>'' AND e.folder=0;
DELETE FROM roll WHERE g=$0 AND n IN (SELECT n FROM removed);
DELETE FROM entry WHERE g=$0 AND n IN (SELECT n FROM removed);",g,n);
        }
        private static void ExpandNew(IndexSql db,long g,ScanPath start,TreeReader reader)
        {
            var pending=new Stack<ScanPath>();
            pending.Push(start);
            while(pending.Count>0)
            {
                var current=pending.Pop();
                db.Exec("INSERT OR REPLACE INTO work VALUES($0,1)",current.Id);
                foreach(var child in reader.Children(current))
                {
                    child.Insert(db,g);
                    if(child.Folder && child.Skip==null)pending.Push(child);
                }
            }
        }
        private static ScanPath FindFolder(IndexSql sql,long g,string path)
        {
            ScanPath row=null;
            sql.Read("SELECT n,p,depth,k,dir,skip FROM entry INDEXED BY by_directory WHERE g=$0 AND folder=1 AND dir=$1 COLLATE NOCASE",r=>
            {
                row=new ScanPath{Id=r.GetInt64(0),Parent=r.GetInt64(1),Depth=r.GetInt32(2),Key=r.GetString(3),
                    Directory=r.GetString(4),Skip=r.IsDBNull(5)?null:r.GetString(5)};
            },g,path);
            return row;
        }
        // 全量扫描已有一份完整的可读区枚举。补扫中的单个临时失败不能抹掉整盘结果。
        // 每个范围独立回滚，保留初次扫描读数和待检查标记。增量单独运行时仍按原事务整体回滚。
        internal static List<string> ReplayDuringScan(IndexSql sql,long g,TreeReader reader,IEnumerable<string> paths)
        {
            var deferred=new List<string>();
            foreach(string candidate in paths.Where(p=>Ntfs.Inside(p,reader.Root) && !Ntfs.Inside(p,reader.Data))
                .Distinct(Info.CI).OrderBy(p=>p.Length))
            {
                reader.Token.ThrowIfCancellationRequested();
                sql.Exec("SAVEPOINT changed_folder");
                try
                {
                    Reconcile(sql,g,reader,new[]{candidate});
                    sql.Exec("RELEASE changed_folder");
                }
                catch(Exception ex) when(ex is System.UnauthorizedAccessException or System.ComponentModel.Win32Exception or
                    IOException or ArgumentException or NotSupportedException)
                {
                    sql.Exec("ROLLBACK TO changed_folder; RELEASE changed_folder;");
                    reader.Token.ThrowIfCancellationRequested();
                    reader.CheckVolume();
                    deferred.Add(candidate);
                }
            }
            return deferred;
        }
        internal static string[] Scope(IndexSql db, long generation, TreeReader reader, IEnumerable<string> paths)
        {
            var result = new HashSet<string>(Info.CI);
            foreach (var raw in paths.Select(Ntfs.Normalize).Where(Ntfs.IsDrivePath).Distinct(Info.CI))
            {
                reader.Token.ThrowIfCancellationRequested();
                if (!Ntfs.Inside(raw, reader.Root) || Ntfs.Inside(raw, reader.Data)) continue;
                string path = raw;
                while (true)
                {
                    var item = FindFolder(db, generation, path);
                    if (item?.Skip is "系统保留或回收站" or "本程序数据库" or "本程序未提交的暂存项目" or "链接、脱机文件或云占位") break;
                    if (item != null && item.Skip == null && !IsMissing(path) && Ntfs.SafeParents(path, out _) && Ntfs.TryTag(path) == item.Key)
                    {
                        result.Add(path);
                        break;
                    }
                    if (Ntfs.Same(path, reader.Root)) throw new IOException("索引根已变化，需要完整核对。");
                    path = Path.GetDirectoryName(path);
                    if (!Ntfs.Inside(path, reader.Root)) throw new IOException("目录已超出所选卷的索引范围。");
                }
            }
            // 目录刷新只覆盖直接成员，不能简单按前缀吞掉另一个发生写入的子目录。
            return result.OrderBy(x => x.Length).ThenBy(x => x, Info.CI).ToArray();
        }
        private static void Reconcile(IndexSql sql,long g,TreeReader reader,IEnumerable<string> pending)
        {
            var done=new HashSet<string>(Info.CI);
            foreach(var candidate in pending.Distinct(Info.CI).OrderBy(x=>x.Length))
            {
                reader.Token.ThrowIfCancellationRequested();
                string path=Ntfs.Normalize(candidate);
                if(!Ntfs.Inside(path,reader.Root) || Ntfs.Inside(path,reader.Data))continue;
                ScanPath dir;
                bool excluded=false;
                while(true)
                {
                    dir=FindFolder(sql,g,path);
                    if(dir?.Skip is "系统保留或回收站" or "本程序数据库" or "本程序未提交的暂存项目" or "链接、脱机文件或云占位")
                    {excluded=true;break;}
                    if(dir!=null && dir.Skip==null && !IsMissing(path) && Ntfs.SafeParents(path,out _) && Ntfs.TryTag(path)==dir.Key)break;
                    if(Ntfs.Same(path,reader.Root))throw new IOException("索引根已变化，需要完整核对。");
                    path=Path.GetDirectoryName(path);
                }
                if(excluded || !done.Add(path))continue;
                var old=new Dictionary<string,(long N,string Key,bool Folder,string Skip,long Changed,long Bytes,long Logical,long Links,long Flags)>(StringComparer.Ordinal);
                sql.Read("SELECT n,name,k,folder,skip,changed,bytes,ifnull(logical,0),ifnull(links,0),ifnull(flags,0) FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1",
                    r=>old.Add(r.GetString(1),(r.GetInt64(0),r.GetString(2),r.GetInt32(3)!=0,r.IsDBNull(4)?null:r.GetString(4),
                         r.IsDBNull(5)?0:r.GetInt64(5),r.IsDBNull(6)?0:r.GetInt64(6),r.GetInt64(7),r.GetInt64(8),r.GetInt64(9))),g,dir.Id);
                // 枚举失败时外层事务整体回滚。不能把不可访问的旧路径当作已经删除。
                bool treeChange=false;
                var found=reader.Children(dir).ToList();
                var stat=Ntfs.Fact(dir.Directory);
                if(stat.TagKey!=dir.Key)throw new IOException("核对期间目录身份已变化。");
                sql.Exec("UPDATE entry SET changed=$2 WHERE g=$0 AND n=$1",g,dir.Id,stat.Changed);
                sql.Exec("INSERT OR REPLACE INTO work VALUES($0,1)",dir.Id);
                foreach(var row in found)
                {
                    if(old.TryGetValue(row.Name,out var before))
                    {
                        old.Remove(row.Name);
                        if(row.Folder && row.Key==before.Key && before.Skip!=null && row.Skip==null)
                        {
                            // 有读取属性的权限，不一定能枚举子项。只在恢复访问后替换受限边界。
                            try { _=Ntfs.Enumerate(row.Directory).Take(1).ToList(); }
                            catch(Exception ex) when(ex is UnauthorizedAccessException or System.ComponentModel.Win32Exception or IOException){continue;}
                        }
                        if(before.Skip==null && row.Skip!=null && row.Skip!="链接、脱机文件或云占位")
                            throw new IOException("存在暂时无法读取的项目，保留上次结果。");
                        if(before.Key==row.Key && before.Folder==row.Folder && before.Skip==row.Skip &&
                            (row.Folder || row.Changed==before.Changed && (row.Bytes??0)==before.Bytes &&
                                (row.Logical??0)==before.Logical && row.Links==before.Links && row.Flags==before.Flags))
                        {
                            if(row.Folder && row.Changed!=before.Changed)
                                sql.Exec("UPDATE entry SET changed=$2 WHERE g=$0 AND n=$1",g,before.N,row.Changed);
                            continue;
                        }
                        RemoveBranch(sql,g,before.N,before.Folder,before.Key);
                    }
                    row.Insert(sql,g);
                    if(row.Folder && row.Skip==null)
                    {
                        long start=reader.Next;
                        ExpandNew(sql,g,row,reader);
                        if (before.Skip != null) VolumeChanges.Covered(sql,g,start,reader.Next);
                    }
                    else if (!row.Folder && before.Skip != null && row.Skip == null)
                        VolumeChanges.Covered(sql,g,row.Id-1,row.Id);
                    treeChange|=LocalClassifier.AffectsBoundary(row.Name,row.Folder);
                }
                foreach(var absent in old)
                {
                    reader.Token.ThrowIfCancellationRequested();
                    RemoveBranch(sql,g,absent.Value.N,absent.Value.Folder,absent.Value.Key);
                    treeChange|=LocalClassifier.AffectsBoundary(absent.Key,absent.Value.Folder);
                }
                if(treeChange && dir.Id!=1)
                {
                    TouchBranch(sql,g,dir.Id);
                    var parentPath=Path.GetDirectoryName(path);
                    var leaf=Path.GetFileName(path);
                    if(dir.Parent>1 && (LocalClassifier.GameLibraryName(leaf) || Kind.Is(leaf,"www") ||
                        Kind.Is(leaf,"pending") && Kind.Is(Path.GetFileName(parentPath),"antigravity-updater") ||
                        Kind.Is(leaf,"bin") && Path.GetFileName(parentPath).StartsWith("jdk-",StringComparison.OrdinalIgnoreCase) ||
                        leaf.EndsWith("_Data",StringComparison.OrdinalIgnoreCase)))
                        TouchBranch(sql,g,dir.Parent);
                    else if(dir.Parent>1 && LocalClassifier.GameLibraryName(Path.GetFileName(parentPath)))
                    {
                        long platform=sql.Long("SELECT p FROM entry WHERE g=$0 AND n=$1",g,dir.Parent);
                        if(platform>1)TouchBranch(sql,g,platform);
                    }
                }
                if((Kind.Is(Path.GetFileName(path),"rail_files") || Kind.Is(Path.GetFileName(path),"WeGameLauncher")) && dir.Parent>0)
                {
                    TouchBranch(sql,g,dir.Parent);
                    long lib=sql.Long("SELECT p FROM entry WHERE g=$0 AND n=$1",g,dir.Parent);
                    if(lib>1)TouchBranch(sql,g,lib);
                }
                if(dir.Parent>1 && Kind.Is(Path.GetFileName(Path.GetDirectoryName(path)),"WeGameApps"))
                    TouchBranch(sql,g,dir.Parent);
            }
        }
    }
}
