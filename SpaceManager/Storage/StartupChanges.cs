using System;
using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Diagnostics;

namespace SpaceManager
{
    internal sealed partial class FileIndex
    {
        // 日志不可读时仅比较已发布目录的身份和变更时间。此方法永不声明整个卷已经同步。
        // 每次优先查看浅层目录和用户合集中的位置，再从上次目录游标继续，避免始终检查同一批。
        internal string[] SpotChanges(Volume disk,CancellationToken token)
        {
            if(!Exists || disk?.Supported!=true || disk.Generation<=0 || disk.IndexError!=null ||
                !Ntfs.Same(Ntfs.Root(disk.IndexRoot),disk.Root) || !Ntfs.SafeParents(disk.IndexRoot,out _) ||
                Ntfs.VolumeAt(disk.IndexRoot).Id!=disk.Id)return Array.Empty<string>();
            using var db=Read();using var cancel=db.CancelOn(token);
            var g=Active(db,disk);
            var prefix="auditCursor."+disk.Id;
            long start=store.Number(prefix,0);
            var rows=new Dictionary<long,(string Path,string Key,long Changed)>();
            void Fetch(string sql,params object[] args)=>db.Read(sql,r=>{
                long key=r.GetInt64(0);
                if(!rows.ContainsKey(key))rows.Add(key,(r.GetString(1),r.GetString(2),r.GetInt64(3)));
            },args);
            Fetch(@"SELECT n,dir,k,changed FROM entry INDEXED BY by_level WHERE g=$0 AND folder=1 AND depth<=2
AND skip IS NULL AND k<>'' AND changed>0 ORDER BY depth,n LIMIT 96",g);
            foreach(var path in store.MemberFolders(disk.Id))
            {
                token.ThrowIfCancellationRequested();
                if(Ntfs.Inside(path,disk.IndexRoot))Fetch(@"SELECT n,dir,k,changed FROM entry INDEXED BY by_directory
WHERE g=$0 AND folder=1 AND dir=$1 COLLATE NOCASE AND skip IS NULL AND k<>'' AND changed>0",g,path);
            }
            Fetch(@"SELECT n,dir,k,changed FROM entry INDEXED BY by_level WHERE g=$0 AND folder=1 AND skip IS NULL
AND k<>'' AND changed>0 ORDER BY depth,n LIMIT 384 OFFSET $1",g,start);
            var result=new HashSet<string>(Info.CI);
            var watch=Stopwatch.StartNew();
            int seen=0;
            foreach(var pair in rows)
            {
                token.ThrowIfCancellationRequested();
                if(watch.ElapsedMilliseconds>850 || result.Count>=12)break;
                var row=pair.Value;
                seen++;
                if(!Ntfs.Inside(row.Path,disk.IndexRoot) || Ntfs.Inside(row.Path,store.DirectoryPath))continue;
                try
                {
                    if(!Ntfs.SafeParents(row.Path,out _))
                    {
                        if(!Ntfs.Same(row.Path,disk.IndexRoot) && IsMissing(row.Path))result.Add(Path.GetDirectoryName(row.Path));
                        continue;
                    }
                    using var handle=Ntfs.Open(row.Path);
                    var now=Ntfs.Fact(handle,row.Path);
                    if(!now.Folder || !Ntfs.Same(Ntfs.FinalName(handle),row.Path))continue;
                    if(now.TagKey!=row.Key)
                    {
                        if(pair.Key==1)throw new InvalidDataException("原索引根的身份变化，需要手动核对。");
                        result.Add(Path.GetDirectoryName(row.Path));
                    }
                    else if(now.Changed!=row.Changed)result.Add(row.Path);
                }
                catch(Exception e) when(Discovery.Recoverable(e) && pair.Key!=1){ /* 保留受限位置的旧读数。 */ }
            }
            if(seen>0 && !token.IsCancellationRequested)
                store.Set(prefix,(seen<384 && seen==rows.Count?0:start+Math.Min(384,seen)).ToString(Info.Display));
            return new List<string>(result).ToArray();
        }
    }
    internal sealed partial class Store
    {
        internal string[] MemberFolders(string volume)
        {
            var paths=new HashSet<string>(Info.CI);
            Query(@"SELECT path,folder FROM members WHERE vol=$0 ORDER BY added DESC LIMIT 32",r=>{
                var path=r.GetString(0);
                if(Ntfs.IsDrivePath(path))paths.Add(r.GetInt64(1)==1?path:Path.GetDirectoryName(path));
            },volume);
            return new List<string>(paths).ToArray();
        }
    }
}
