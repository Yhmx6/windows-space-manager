using System;
using System.IO;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;

namespace SpaceManager
{
    internal sealed class ScanPath
    {
        internal long Id,Parent,Changed,Links,Flags;
        internal int Depth;
        internal long? Bytes,Logical;
        internal string Name,Key="",Directory,Skip,Marker;
        internal bool Folder=>Directory!=null;
        internal static ScanPath From(string path,FileFact f)=>new ScanPath{
            Name=path.Length>3?Path.GetFileName(path):path,Key=f.TagKey,Directory=f.Folder?path:null,
            Bytes=f.Folder?null:(long?)f.Allocated,Logical=f.Folder?null:(long?)f.Size,
            Changed=f.Changed,Links=f.Links,Flags=f.Flags
        };
        internal void Insert(IndexSql s,long g)
        {
            // 复用已有标记索引。枚举只看文件名，结构化字段留到进入详情或画板时再读取。
            if(Marker==null && Skip==null)
                Marker=Folder?(Id==1 && Parent==0?"ref:root3":null):ReferenceReader.IndexMarker(Name);
            s.Exec(@"INSERT INTO entry(g,n,p,depth,name,k,folder,dir,bytes,logical,changed,links,flags,skip,marker)
VALUES($0,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14)",g,Id,Parent,Depth,Name,Key,Folder?1:0,Directory,Bytes,Logical,Changed,Links,Flags,Skip,Marker);
        }
    }
    // 只枚举本机已确认的卷。完整扫描走有界队列，局部复核使用同一个目录读取器。
    internal sealed partial class TreeReader
    {
        internal readonly Volume Disk;
        internal readonly string Root;
        internal readonly string Data;
        internal readonly CancellationToken Token;
        internal long Next;
        internal bool VerifyFinalPaths;
        internal bool Sequential;
        private readonly string rootKey;
        internal TreeReader(Volume disk,string root,string data,CancellationToken token,long lastId=0)
        {
            Disk=disk;Data=data;Token=token;Next=lastId;
            Root=Ntfs.Normalize(root);
            if(!disk.Supported || !Ntfs.Inside(Root,disk.Root) || !Ntfs.SafeParents(Root,out _) ||
               Ntfs.VolumeAt(Root).Id!=Disk.Id || Ntfs.Inside(Root,Data))throw new IOException("目标卷不可核对。");
            var fact=Ntfs.Fact(Root);
            if(!fact.Folder)throw new IOException("索引范围必须为目录。");
            rootKey=fact.TagKey;
        }
        internal Volume CheckVolume()
        {
            var now=Ntfs.VolumeAt(Root);
            if(now.Id!=Disk.Id || !Ntfs.SafeParents(Root,out _) || Ntfs.Fact(Root).TagKey!=rootKey)
                throw new IOException("核对期间磁盘或根目录已被替换。");
            return now;
        }
        private static bool Expected(Exception ex)=>ex is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or NotSupportedException;
        private static string Reason(Exception ex)=>ex is UnauthorizedAccessException || ex is Win32Exception {NativeErrorCode:5} ?
            "没有访问权限" : ex is Win32Exception { NativeErrorCode: 32 } ? "文件正被占用" :
            ex is Win32Exception { NativeErrorCode: 33 } ? "文件已锁定" : ex is PathTooLongException ? "路径过长" : "无法读取或正在变化";
        private ScanPath Inspect(DiskItem item)
        {
            var name=Path.GetFileName(item.Path);
            string skip=null;
            if(item.Indirect)skip="链接、脱机文件或云占位";
            else if(Ntfs.Same(item.Path,Data))skip="本程序数据库";
            else if(name.Length==42 && name.StartsWith(".WSM-",StringComparison.OrdinalIgnoreCase) && name.EndsWith(".part",StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParseExact(name.Substring(5,32),"N",out _))skip="本程序未提交的暂存项目";
            else if(item.Directory && Info.CI.Equals(Path.GetDirectoryName(item.Path),Disk.Root) &&
                (Info.CI.Equals(name,"$Recycle.Bin") || Info.CI.Equals(name,"System Volume Information")))skip="系统保留或回收站";
            if(skip==null)
            {
                try
                {
                    using var handle = Ntfs.Open(item.Path);
                    if (VerifyFinalPaths && !Ntfs.Same(Ntfs.FinalName(handle),item.Path))
                        throw new IOException("受限位置最终路径不符。");
                    var f=Ntfs.Fact(handle,item.Path);
                    if(f.Folder!=item.Directory)throw new IOException();
                    var row=ScanPath.From(item.Path,f);
                    if(!f.Folder)row.Marker=ReadMarker(item.Path,f);
                    return row;
                }
                catch(Exception ex) when(Expected(ex)){skip=Reason(ex);}
            }
            return new ScanPath{Name=name,Flags=item.Flags,Directory=item.Directory?item.Path:null,Skip=skip};
        }
        private static partial string ReadMarker(string path,FileFact fact);
        // 完整扫描只在同一目录的较大批次内并行读取属性。顺序编号、归属和 SQLite 写入
        // 仍由单个线程依次完成。小目录、增量复核和严格路径核验沿用顺序读取。
        private sealed class Batch
        {
            internal readonly DiskItem[] Files=new DiskItem[256];
            internal readonly ScanPath[] Results=new ScanPath[256];
            internal readonly ParallelOptions Options;
            internal Batch(CancellationToken stop,int degree)
            {
                Options=new ParallelOptions{CancellationToken=stop,MaxDegreeOfParallelism=degree};
            }
            internal void Inspect(int count,TreeReader reader,ScanPath parent)
            {
                var stop=Options.CancellationToken;
                if(count>=48 && Options.MaxDegreeOfParallelism>1 && !reader.VerifyFinalPaths)
                {
                    if(Ntfs.TryTag(parent.Directory)!=parent.Key)
                        throw new IOException("读取期间目录身份发生变化。");
                    try
                    {
                        Parallel.For(0,count,Options,i=>Results[i]=reader.Inspect(Files[i]));
                    }
                    catch(AggregateException error)when(error.Flatten().InnerExceptions.All(Expected))
                    {throw new IOException("部分目录属性无法读取。",error);}
                }
                else for(int i=0;i<count;i++)
                {
                    stop.ThrowIfCancellationRequested();
                    Results[i]=reader.Inspect(Files[i]);
                }
                for(int i=0;i<count;i++)
                {
                    var row=Results[i];
                    row.Id=++reader.Next;row.Parent=parent.Id;row.Depth=parent.Depth+1;
                }
            }
        }
        internal IEnumerable<ScanPath> Children(ScanPath folder)
            =>Children(folder,null,Token);
        private IEnumerable<ScanPath> Children(ScanPath folder,Batch batch,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(!Ntfs.SafeParents(folder.Directory,out _) || Ntfs.TryTag(folder.Directory)!=folder.Key)
                throw new IOException("目录边界已变化。");
            int count=0;
            foreach(var item in Ntfs.Enumerate(folder.Directory))
            {
                stop.ThrowIfCancellationRequested();
                if(batch!=null)
                {
                    batch.Files[count++]=item;
                    if(count<batch.Files.Length)continue;
                    batch.Inspect(count,this,folder);
                    for(int i=0;i<count;i++)yield return batch.Results[i];
                    count=0;
                    continue;
                }
                var row=Inspect(item);
                row.Id=++Next;row.Parent=folder.Id;row.Depth=folder.Depth+1;
                yield return row;
            }
            if(count!=0)
            {
                batch.Inspect(count,this,folder);
                for(int i=0;i<count;i++)yield return batch.Results[i];
            }
            if(Ntfs.TryTag(folder.Directory)!=folder.Key)throw new IOException("枚举期间目录已变化。");
        }
        internal int Parallelism=>Sequential || Disk.Removable || VerifyFinalPaths?1:Math.Max(1,Math.Min(3,Environment.ProcessorCount/3));
        internal void Walk(Action<ScanPath> accept,CancellationToken stop,int? workers=null)
        {
            int count=workers??Parallelism;
            if(count<1 || count>4)throw new ArgumentOutOfRangeException(nameof(workers));
            var batch=count>1?new Batch(stop,count):null;
            var top=ScanPath.From(Root,Ntfs.Fact(Root));
            top.Id=++Next;accept(top);
            var todo=new Stack<ScanPath>();
            todo.Push(top);
            while(todo.Count>0)
            {
                stop.ThrowIfCancellationRequested();
                var parent=todo.Pop();
                try
                {
                    foreach(var item in Children(parent,batch,stop))
                    {
                        stop.ThrowIfCancellationRequested();
                        accept(item);
                        if(item.Folder && item.Skip==null)todo.Push(item);
                    }
                }
                catch(Exception ex) when(Expected(ex) && parent!=top)
                {
                    // 不修改已经入队的对象，避免在写线程之前发布半更新的状态。
                    accept(new ScanPath{Id=parent.Id,Skip=Reason(ex)});
                }
            }
        }
        internal void Populate(IndexSql db,long g,IProgress<ProgressInfo> progress)
        {
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(Token);
            using var queue=new BlockingCollection<ScanPath[]>(5);
            var producer=Task.Run(()=>
            {
                try
                {
                    var rows=new List<ScanPath>(2048);
                    Walk(row=>{
                        rows.Add(row);
                        if(rows.Count<2048)return;
                        queue.Add(rows.ToArray(),linked.Token);rows.Clear();
                    },linked.Token);
                    if(rows.Count>0)queue.Add(rows.ToArray(),linked.Token);
                }
                finally{queue.CompleteAdding();}
            });
            var timer=Stopwatch.StartNew();
            var space=Stopwatch.StartNew();
            long files=0,bytes=0;
            try
            {
                foreach(var rows in queue.GetConsumingEnumerable(Token))
                {
                    if(space.Elapsed.TotalSeconds>1.5)
                    {
                        FileIndex.CheckStorage(Data);
                        space.Restart();
                    }
                    db.Begin();
                    foreach(var row in rows)
                    {
                        if(row.Name==null)db.Exec("UPDATE entry SET skip=$2 WHERE g=$0 AND n=$1",g,row.Id,row.Skip);
                        else
                        {
                            row.Insert(db,g);
                            if(row.Bytes!=null){files++;bytes+=row.Bytes.Value;}
                        }
                    }
                    db.Commit();
                    if(timer.ElapsedMilliseconds>=220)
                    {
                        progress?.Report(new ProgressInfo{Stage="建立文件索引",Detail=Disk.Name+"  ·  正在读取属性，尚未去重",Count=files,Bytes=bytes});
                        timer.Restart();
                    }
                }
                producer.GetAwaiter().GetResult();
            }
            finally
            {
                linked.Cancel();
                try{producer.GetAwaiter().GetResult();}catch{ /* 前一异常或取消优先 */ }
            }
        }
    }
}
