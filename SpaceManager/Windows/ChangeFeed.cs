using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    // 监听回调只产生待核对范围。事件可能重复或乱序，最终状态始终重新枚举。
    internal sealed class ChangeFeed:IDisposable
    {
        private readonly object gate=new object();
        private readonly string ignore;
        internal readonly string Root,Volume;
        private FileSystemWatcher watcher;
        internal const int QuietMs = 3000, MaxWaitMs = 30000;
        internal const int BatchIntervalMs = 6000;
        private long nextBatch;
        private readonly Func<long> clock;
        private readonly Dictionary<string, (long First, long Last)> pending =
            new Dictionary<string, (long, long)>(Info.CI);
        private long lost, retryAt;
        private int failures;
        internal int Count { get { lock (gate) return pending.Count; } }
        internal bool Listening { get { lock (gate) return !disposed && watcher?.EnableRaisingEvents == true; } }
        private bool disposed,continuous;
        private const int MaxFolders=2048;
        internal ChangeFeed(Volume v,string ignore,string testRoot=null,Func<long> monotonic=null)
        {
            Root=testRoot??v.Root;Volume=v.Id;this.ignore=ignore;
            clock = monotonic ?? LocalProgram.GetTickCount64;
            if(!v.Supported)return;
            try
            {
                if(Ntfs.VolumeAt(Root).Id!=v.Id || !Ntfs.SafeParents(Root,out _))return;
                watcher=new FileSystemWatcher(Root){
                    IncludeSubdirectories=true,InternalBufferSize=32768,
                    NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|NotifyFilters.LastWrite|NotifyFilters.Attributes
                };
                watcher.Changed+=Changed;watcher.Deleted+=Changed;watcher.Created+=Changed;
                watcher.Renamed+=(s,e)=>{Queue(e.OldFullPath);Queue(e.FullPath);};
                watcher.Error+=(s,e)=>Lost();
                watcher.EnableRaisingEvents=true;
            }
            catch {watcher?.Dispose();watcher=null;}
        }
        internal long Epoch {get{lock(gate)return lost;}}
        internal bool Reliable {get{lock(gate)return !disposed && continuous && watcher?.EnableRaisingEvents==true;}}
        internal bool HasPending {get{lock(gate)return pending.Count>0;}}
        internal void Acknowledge(long epoch)
        {
            lock (gate) { if (epoch == lost && !disposed) continuous = true; failures = 0; retryAt = 0; }
        }
        internal void Lost()
        {
            // 可能已丢失部分事件。留下已知范围，缺口必须由日志或人工补扫消除。
            lock (gate) { continuous = false; lost++; }
        }
        private void Changed(object sender,FileSystemEventArgs e)=>Queue(e.FullPath);
        internal void Queue(string path)
        {
            if(string.IsNullOrEmpty(path)||Ntfs.Inside(path,ignore) || !Ntfs.Under(path,Root))return;
            try
            {
                var parent=Path.GetDirectoryName(path);
                if(!Ntfs.Inside(parent,Root))return;
                lock(gate)
                {
                    if(disposed)return;
                    long now = clock();
                    if (pending.TryGetValue(parent, out var times))
                        pending[parent] = (times.First, now);
                    else if (pending.Count < MaxFolders)
                        pending.Add(parent, (now, now));
                    else if (continuous) Lost();
                    else { lost++; }
                }
            }
            catch {Lost();}
        }
        internal void Requeue(IEnumerable<string> directories)
        {
            lock (gate)
            {
                if (disposed) return;
                long now = clock();
                failures = Math.Min(failures + 1, 5);
                retryAt = now + Math.Min(300000, 15000 << failures - 1);
                foreach (var folder in directories)
                {
                    if (!Ntfs.Inside(folder, Root) || Ntfs.Inside(folder, ignore) || pending.ContainsKey(folder)) continue;
                    if (pending.Count >= MaxFolders) { Lost(); break; }
                    pending.Add(folder, (now, now));
                }
            }
        }
        internal void Completed()
        {
            lock (gate) { failures = 0; retryAt = 0; }
        }
        // 不同目录错峰写入时，将同一卷上已安静的目录一起交给索引。
        // 用户刷新、操作完成和 30 秒内仍在写入的热点目录不受额外间隔影响。
        internal string[] TakeForPublication()
        {
            lock(gate)
            {
                if(disposed || pending.Count==0)return Array.Empty<string>();
                long now=clock();
                if(now<nextBatch && !pending.Values.Any(x=>now-x.First>=MaxWaitMs))
                    return Array.Empty<string>();
                var ready=Take(false);
                if(ready.Length>0)nextBatch=now+BatchIntervalMs;
                return ready;
            }
        }
        internal string[] Take(bool immediate)
        {
            lock (gate)
            {
                if (disposed || pending.Count == 0) return Array.Empty<string>();
                long now = clock();
                if (!immediate && now < retryAt) return Array.Empty<string>();
                var due = pending.Where(x => immediate || now - x.Value.Last >= QuietMs ||
                    now - x.Value.First >= MaxWaitMs).Select(x => x.Key).ToArray();
                foreach (var dir in due) pending.Remove(dir);
                return due;
            }
        }
        public void Dispose()
        {
            lock(gate){disposed=true;pending.Clear();}
            watcher?.Dispose();
        }
    }

    // 仅尝试读取已有 NTFS 日志，不创建日志、不提权。版本、范围或权限不满足就返回 false。
    internal static class ChangeJournal
    {
        private const uint Query=0x000900F4,Read=0x000900BB;
        [DllImport("kernel32", CharSet=CharSet.Unicode,SetLastError=true)]
        private static extern SafeFileHandle CreateFileW(string file,uint access,uint share,IntPtr sa,uint mode,uint flags,IntPtr template);
        [DllImport("kernel32",SetLastError=true)]
        private static extern bool DeviceIoControl(SafeFileHandle file,uint code,byte[] input,int length,[Out] byte[] output,int capacity,out int returned,IntPtr overlapped);
        private static SafeFileHandle Open(Volume v)=>CreateFileW(@"\\.\"+v.Root.Substring(0,2),0x80000000,7,IntPtr.Zero,3,0,IntPtr.Zero);
        private static bool Cursor(SafeFileHandle h,out long id,out long first,out long next)
        {
            id=first=next=0;
            var buffer=new byte[128];
            if(h.IsInvalid || !DeviceIoControl(h,Query,null,0,buffer,buffer.Length,out int count,IntPtr.Zero) || count<56)return false;
            id=BitConverter.ToInt64(buffer,0);first=Math.Max(BitConverter.ToInt64(buffer,8),BitConverter.ToInt64(buffer,24));
            next=BitConverter.ToInt64(buffer,16);return next>=first && id!=0;
        }
        internal static (long Id,long Next) Current(Volume v)
        {
            if(!v.Supported)return default;
            using var h=Open(v);
            return Cursor(h,out var id,out _,out var next)?(id,next):default;
        }
        internal static bool Replay(Volume v,FileIndex index,HashSet<string> output,CancellationToken ct,
            out (long Id,long Next)? replayed)
        {
            replayed=null;
            if(v.Journal==0 || v.Cursor<=0 || !v.Supported || !index.Exists || v.Generation==0)return false;
            using var h=Open(v);
            if(!Cursor(h,out var id,out var first,out var end) || id!=v.Journal || v.Cursor<first || v.Cursor>end)return false;
            if(v.Cursor==end){replayed=(id,end);return true;}
            var folders=new HashSet<ulong>();
            long cursor=v.Cursor;
            var input=new byte[40];var bytes=new byte[65536];
            BitConverter.GetBytes(uint.MaxValue).CopyTo(input,8);
            BitConverter.GetBytes(id).CopyTo(input,32);
            int calls=0;
            while(cursor<end)
            {
                ct.ThrowIfCancellationRequested();
                BitConverter.GetBytes(cursor).CopyTo(input,0);
                if(++calls>256 || !DeviceIoControl(h,Read,input,input.Length,bytes,bytes.Length,out int got,IntPtr.Zero) || got<8)return false;
                long next=BitConverter.ToInt64(bytes,0);
                if(next<=cursor)return false;
                for(int i=8;i<got;)
                {
                    if(i+60>got || BitConverter.ToUInt16(bytes,i+4)!=2)return false;
                    int size=BitConverter.ToInt32(bytes,i);
                    if(size<60 || size>got-i)return false;
                    if(BitConverter.ToInt64(bytes,i+24)<end)
                        folders.Add(BitConverter.ToUInt64(bytes,i+16));
                    if(folders.Count>2048)return false;
                    i+=size;
                }
                cursor=next;
            }
            using var db=index.Read();
            using var cancel=db.CancelOn(ct);
            if(FileIndex.Head(db,v.Id)!=v.Generation)return false;
            db.Read("SELECT k,dir,skip FROM entry WHERE g=$0 AND folder=1",r=>{
                var key=r.GetString(0);
                if(key.Length<49 || !ulong.TryParse(key.Substring(33,16),System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture,out var frn) || !folders.Remove(frn))return;
                if(r.IsDBNull(2))output.Add(r.GetString(1));
                else if(r.GetString(2) is not ("系统保留或回收站" or "本程序数据库" or "链接、脱机文件或云占位"))folders.Add(frn);
            },v.Generation);
            if(folders.Count!=0)return false;
            replayed=(id,end);
            return true;
        }
    }
}
