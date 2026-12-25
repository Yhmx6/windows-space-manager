using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    // 预览与所有权彻底分离。优先最新的可见请求，限制排队、并发和位图总量。
    internal static class ContentPreview
    {
        private sealed class Work
        {
            internal CatalogEntry Entry;
            internal string Key;
            internal int Size;
            internal long Epoch;
            internal readonly TaskCompletionSource<ImageSource> Result=new TaskCompletionSource<ImageSource>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }
        private sealed class Cached
        {
            internal ImageSource Image;
            internal long Bytes,At;
            internal string Folder;
            internal LinkedListNode<string> Node;
        }
        private static readonly object gate=new object();
        private static readonly LinkedList<Work> pending=new LinkedList<Work>();
        private static readonly Dictionary<string,Work> busy=new Dictionary<string,Work>(StringComparer.Ordinal);
        private static readonly LinkedList<string> age=new LinkedList<string>();
        private static readonly Dictionary<string,Cached> saved=new Dictionary<string,Cached>(StringComparer.Ordinal);
        private static long memory,epoch;
        internal const long Limit=48L*1024*1024;
        internal static long Used { get {lock(gate)return memory;} }
        internal static int Pending { get {lock(gate)return pending.Count;} }
        private static int started;
        internal static int Pixels(double width,double dpi)=>width*dpi>352?640:width*dpi>150?352:160;
        internal static void Reset()
        {
            lock(gate)
            {
                epoch++;
                foreach(var w in pending)w.Result.TrySetResult(null);
                saved.Clear();age.Clear();memory=0;busy.Clear();pending.Clear();
            }
        }
        internal static void Expire(IEnumerable<string> directories,bool all)
        {
            if(all){Reset();return;}
            var paths=new HashSet<string>(directories??Array.Empty<string>(),Info.CI);
            if(paths.Count==0)return;
            lock(gate)
            {
                foreach(string key in saved.Where(x=>paths.Contains(x.Value.Folder)).Select(x=>x.Key).ToList())Remove(key);
                // 过期的在途位图不能写回，其他目录的工作继续完成。
                foreach(var work in busy.Values.Where(x=>paths.Contains(Path.GetDirectoryName(x.Entry.Path))).ToArray())
                {
                    work.Epoch=-1;
                    work.Result.TrySetResult(null);
                    busy.Remove(work.Key);
                    pending.Remove(work);
                }
            }
        }
        private static void Remove(string key)
        {
            if(!saved.TryGetValue(key,out var item))return;
            memory-=item.Bytes;
            saved.Remove(key);
            age.Remove(item.Node);
        }
        internal static Task<ImageSource> Get(CatalogEntry entry,int pixels)
        {
            if(entry==null || entry.Offline || entry.Folder || entry.Logical<=0 || !Ntfs.IsDrivePath(entry.Path) ||
                entry.Key.Length==0 || Ntfs.Indirect((uint)entry.Flags) || (entry.Flags&Ntfs.Encrypted)!=0 ||
                LocalClassifier.IsPrivateData(entry.Path) || !LocalDecoder.Supports(entry.Type))
                return Task.FromResult<ImageSource>(null);
            int size=pixels<=160?160:pixels<=352?352:640;
            string key=entry.Identity+"|"+entry.Changed+"|"+entry.Logical+"|"+size+"|"+entry.Path;
            lock(gate)
            {
                if(saved.TryGetValue(key,out var item))
                {
                    if(item.Image!=null || LocalProgram.GetTickCount64()-item.At<15000)
                    {
                        age.Remove(item.Node);
                        age.AddFirst(item.Node);
                        return Task.FromResult(item.Image);
                    }
                    Remove(key);
                }
                if(busy.TryGetValue(key,out var old))return old.Result.Task;
                if(started==0)
                {
                    for(int i=0;i<2;i++)
                    {
                        var worker=new Thread(Loop){IsBackground=true,Name="本地缩略图 "+(i+1),Priority=ThreadPriority.BelowNormal};
                        worker.SetApartmentState(ApartmentState.STA);
                        worker.Start();
                        started++;
                    }
                }
                if(pending.Count>=96)
                {
                    var stale=pending.Last.Value;
                    pending.RemoveLast();busy.Remove(stale.Key);stale.Result.TrySetResult(null);
                }
                var job=new Work{Entry=entry,Key=key,Size=size,Epoch=epoch};
                busy.Add(key,job);
                pending.AddFirst(job);
                Monitor.Pulse(gate);
                return job.Result.Task;
            }
        }
        private static void Loop()
        {
            while(true)
            {
                Work next;
                lock(gate)
                {
                    while(pending.Count==0)Monitor.Wait(gate);
                    next=pending.First.Value;pending.RemoveFirst();
                }
                BitmapSource image=null;
                try{image=LocalDecoder.Decode(next.Entry,next.Size);}
                catch(Exception){ /* 非必要的本机解码失败只影响当前缩略图。 */ }
                lock(gate)
                {
                    if(next.Epoch!=epoch){next.Result.TrySetResult(null);continue;}
                    busy.Remove(next.Key);
                    var item=new Cached{Image=image,Bytes=image==null?0:(long)image.PixelWidth*image.PixelHeight*4,
                        Node=age.AddFirst(next.Key),At=LocalProgram.GetTickCount64(),Folder=Path.GetDirectoryName(next.Entry.Path)};
                    memory+=item.Bytes;saved.Add(next.Key,item);
                    while(memory>Limit || saved.Count>320)Remove(age.Last.Value);
                    next.Result.TrySetResult(image);
                }
            }
        }
    }

    internal sealed partial class FileIndex
    {
        // 仅采用同一项目内有明确用途的作品图，不把通用工具图标或第一张贴图当封面。
        private static readonly string[] PosterNames={"cover","preview","poster","thumbnail","封面","作品预览","预览图","缩略图","logo"};
        internal static CatalogEntry ProjectPoster(IndexSql db,Volume v,StoragePart part)
        {
            if(part.Kind!=Kind.Project || !v.Online || v.IndexError!=null || v.Generation==0 ||
                string.IsNullOrWhiteSpace(part.Path) || !Ntfs.Under(part.Path,v.IndexRoot))return null;
            long g=Active(db,v);
            var folder=FindFolder(db,g,part.Path);
            if(folder==null || folder.Skip!=null)return null;
            var candidates=new List<CatalogEntry>();
            const string filter=@" WHERE e.g=$0 AND e.p=$1 AND e.folder=0 AND e.k<>'' AND e.skip IS NULL AND d.owner=$2
AND lower(substr(e.name,-4)) IN ('.png','.jpg','.bmp','.gif','jpeg','webp') ORDER BY e.n LIMIT 250";
            void Search(long id) => db.Read("SELECT "+CatalogColumns+" FROM entry e INDEXED BY by_parent "+CatalogJoins+filter,
                r=>candidates.Add(ReadEntry(r,v)),g,id,part.Owner);
            Search(folder.Id);
            string name=Path.GetFileName(part.Path);
            int Rank(CatalogEntry e)
            {
                string stem=Path.GetFileNameWithoutExtension(e.Name);
                if(Kind.Is(stem,name))return 1;
                int pos=Array.FindIndex(PosterNames,n=>Kind.Is(stem,n));
                return pos>=0?pos:100;
            }
            var children=new List<long>();
            if(!candidates.Any(e=>Rank(e)<5))
            {
                db.Read(@"SELECT n FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1 AND folder=1 AND skip IS NULL
AND name COLLATE NOCASE IN ('assets','images','docs','public','preview','预览','封面') LIMIT 6",
                    r=>children.Add(r.GetInt64(0)),g,folder.Id);
                foreach(var id in children)Search(id);
            }
            return candidates.Where(x=>Rank(x)<100 && x.Logical>0 && x.Logical<=67108864)
                .OrderBy(x=>Rank(x)).ThenBy(x=>x.Path.Length).FirstOrDefault();
        }
        internal void LoadPosters(IEnumerable<SpaceLeaf> items,Snapshot snapshot,string scope,CancellationToken token)
        {
            if(!Exists)return;
            using var db=Read();
            using var cancel=db.CancelOn(token);
            foreach(var leaf in items.Where(x=>x.Category==Kind.Project && x.Source is StoragePart))
            {
                token.ThrowIfCancellationRequested();
                var part=(StoragePart)leaf.Source;
                var v=snapshot.Drive(string.IsNullOrEmpty(leaf.Origin)?scope:leaf.Origin);
                if(v==null || !v.Online || v.Generation<=0 || v.IndexError!=null)continue;
                var copy=part.Copy();
                copy.Poster=ProjectPoster(db,v,copy);
                leaf.Source=copy;
            }
        }
    }
}
