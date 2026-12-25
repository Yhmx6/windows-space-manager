using System;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace SpaceManager
{
    internal sealed class RestrictedFiles
    {
        internal readonly Dictionary<string,long> Amounts=new Dictionary<string,long>(Info.CI);
        internal int Candidates,Unverified,Duplicates,Count;
        internal bool Limited;
        internal long Bytes=>Amounts.Values.Sum();
        internal void Include(IEnumerable<DirectoryAllocation> entries,Func<string,bool> counted,long maximum)
        {
            foreach(var group in entries.GroupBy(x=>x.Identity,Info.CI))
            {
                var first=group.First();
                if(group.Any(e=>e.Bytes!=first.Bytes || e.Key!=first.Key || e.Changed!=first.Changed) ||
                    first.Bytes<0 || first.Bytes>maximum-Bytes)
                {
                    Unverified+=group.Count();continue;
                }
                if(counted(first.Identity)){Duplicates+=group.Count();continue;}
                Duplicates+=group.Count()-1;
                string label=group.All(e=>e.Label==first.Label)?first.Label:"其他受限文件";
                Amounts.TryGetValue(label,out long prior);
                Amounts[label]=checked(prior+first.Bytes);
                Count++;
            }
        }
    }
    internal sealed partial class FileIndex
    {
        private static RestrictedFiles InspectRestricted(IndexSql db,Volume disk,HashSet<string> seen,CancellationToken token)
        {
            var result=new RestrictedFiles();
            var folders=new Dictionary<(string Directory,string Key),HashSet<string>>();
            db.Read(@"SELECT p.dir,p.k,e.name,e.flags FROM entry e INDEXED BY skipped
 CROSS JOIN entry p ON p.g=e.g AND p.n=e.p
 WHERE e.g=$0 AND e.skip IS NOT NULL AND e.folder=0 AND e.bill=0
 AND e.skip IN ('没有访问权限','文件正被占用','文件已锁定') AND p.skip IS NULL AND p.dir IS NOT NULL AND p.k<>'' LIMIT 8193",r=>
            {
                token.ThrowIfCancellationRequested();
                if(result.Candidates>=8192){result.Limited=true;return;}
                if(r.IsDBNull(3) || Ntfs.Indirect(unchecked((uint)r.GetInt64(3))))return;
                var id=(r.GetString(0),r.GetString(1));
                if(!Ntfs.Inside(id.Item1,disk.IndexRoot))return;
                if(!folders.TryGetValue(id,out var names))
                {
                    if(folders.Count>=384){result.Limited=true;return;}
                    folders[id]=names=new HashSet<string>(StringComparer.Ordinal);
                }
                if(names.Add(r.GetString(2)))result.Candidates++;
            },disk.Generation);
            if(result.Candidates==0)return result;
            var items=new List<DirectoryAllocation>();
            foreach(var entry in folders)
            {
                token.ThrowIfCancellationRequested();
                var parent=entry.Key.Directory;
                try
                {
                    items.AddRange(DirectoryAllocation.Read(parent,entry.Key.Key,entry.Value,
                        Ntfs.Same(parent,disk.Root),token));
                }
                catch(Exception ex)when(Discovery.Recoverable(ex) || ex is EntryPointNotFoundException || ex is InvalidOperationException)
                { /* 目录仍受限、正在变化或系统不支持时，保留未核对的差额。 */ }
            }
            result.Unverified=result.Candidates-items.Count;
            // 即使时间戳恰好变化，也按卷和 128 位文件号排除已计量的其他路径。
            var other=new HashSet<string>(seen.Where(s=>s.Length>=49).Select(s=>s.Substring(0,49)),Info.CI);
            result.Include(items,id=>{
                token.ThrowIfCancellationRequested();
                return other.Contains(id) || db.Long(@"SELECT 1 FROM entry INDEXED BY by_identity
 WHERE g=$0 AND k<>'' AND k>=$1 AND k<$2 AND bill>0 LIMIT 1",disk.Generation,id+"-",id+".")!=0;
            },disk.Total);
            return result;
        }
    }
}
