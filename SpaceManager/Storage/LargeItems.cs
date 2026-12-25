using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace SpaceManager
{
    internal sealed class LargeFile
    {
        internal string Path,Key,Volume;
        internal long Allocated;
        internal DateTime ModifiedUtc;

        internal static bool Current(string path,string volume,string key,long size,out FileFact fact)
        {
            fact=default;
            if(!Ntfs.SafeParents(path,out _) || FilePolicy.ShaderData(path) || Ntfs.VolumeAt(path).Id!=volume)return false;
            using var handle=Ntfs.Open(path);
            if(!Ntfs.Same(Ntfs.FinalName(handle),path))return false;
            fact=Ntfs.Fact(handle,path);
            return !fact.Folder && fact.Links==1 && fact.TagKey==key && fact.Allocated==size;
        }
    }

    internal sealed class LargePage
    {
        internal readonly List<LargeFile> Items=new List<LargeFile>();
        internal int Skipped;
        internal bool Next;
    }

    internal sealed partial class FileIndex
    {
        internal const long LargeMinimum=100L*1024*1024;
        private const string LargeFilter="folder=0 AND skip IS NULL AND bill>0 AND bytes>=104857600";
        internal const string LargeIndex="CREATE INDEX IF NOT EXISTS by_large ON entry(g,bytes DESC,n) WHERE "+LargeFilter;
        internal LargePage LargeItems(Volume disk,FilePolicy policy,long minimum,int page,int size,CancellationToken token)
        {
            if(disk?.Supported!=true || disk.Generation<=0)throw new IOException("所选盘暂时没有在线索引。");
            if(size is <1 or >100 || minimum<LargeMinimum || page is <0 or >100000)throw new ArgumentOutOfRangeException();
            using var db=Read();
            using var registration=db.CancelOn(token);
            var g=Active(db,disk);
            var result=new LargePage();
            string hint=db.Long("SELECT 1 FROM sqlite_master WHERE type='index' AND name='by_large'")!=0?" INDEXED BY by_large ":" ";
            // 旧版索引第一次写入前也可用，只降级为受取消保护的只读查询。
            string sql=@"WITH ranked AS (SELECT n,p,k,bytes,name,bill FROM entry"+hint+@" WHERE g=$0 AND "+LargeFilter+@" AND bytes>=$1 AND links=1)
SELECT e.k,e.name,e.bytes,p.dir FROM ranked e
CROSS JOIN entry p ON p.g=$0 AND p.n=e.p
CROSS JOIN decision d ON d.t=e.bill AND d.g=$0
WHERE d.kind NOT IN ('系统','共享占用','应用','游戏') AND p.skip IS NULL ORDER BY e.bytes DESC,e.n";
            int skip=page*size, visited=0;
            // 已过滤的可选页按真实身份取当前修改时间。读满一页即停止，不枚举用户目录树。
            using var command=db.Db.CreateCommand();
            command.Transaction=db.Transaction;
            command.CommandText=sql;
            command.Parameters.AddWithValue("$0",g);
            command.Parameters.AddWithValue("$1",minimum);
            using var rows=command.ExecuteReader();
            while(rows.Read())
            {
                token.ThrowIfCancellationRequested();
                string key=rows.GetString(0), path=Ntfs.Combine(rows.GetString(3),rows.GetString(1));
                long amount=rows.GetInt64(2);
                if(policy.ProtectedReason(path)!="" || FilePolicy.ShaderData(path) || LocalClassifier.IsPrivateData(path))
                {result.Skipped++;continue;}
                if(skip>0){skip--;continue;}
                if(visited++==size){result.Next=true;break;}
                try
                {
                    if (!LargeFile.Current(path,disk.Id,key,amount,out var fact) || fact.Modified<=0)
                    {result.Skipped++;continue;}
                    result.Items.Add(new LargeFile{Path=path,Key=key,Volume=disk.Id,Allocated=fact.Allocated,
                        ModifiedUtc=DateTime.FromFileTimeUtc(fact.Modified)});
                }
                catch(Exception ex) when(Discovery.Recoverable(ex)){result.Skipped++;}
            }
            return result;
        }
    }
}
