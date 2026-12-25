using System;
using System.Collections.Generic;
using System.Linq;

namespace SpaceManager
{
    // 请求仅由 UI 调度器合并。进行中的核对取走本批，后来的变更属于下一批。
    [Flags]
    internal enum RefreshOrigin
    {
        Watcher = 1, Directory = 2, Operation = 4, User = 8, FullScan = 16, Resume = 32
    }

    internal sealed class RefreshRequest
    {
        internal string Volume;
        internal RefreshOrigin Origin;
        internal bool Manual => (Origin & (RefreshOrigin.User | RefreshOrigin.FullScan)) != 0;
        internal bool Full => (Origin & RefreshOrigin.FullScan) != 0;
        internal bool Operation => (Origin & RefreshOrigin.Operation) != 0;
        internal bool Automatic => (Origin & ~(RefreshOrigin.Watcher|RefreshOrigin.Resume))==0;
        internal bool Resume => (Origin & RefreshOrigin.Resume)!=0;
        internal int Priority => Manual ? 0 : Operation ? 1 : 2;
        // 监听范围是父目录。文件操作的源/目标是对象，两类路径不得共用“再取一次父目录”的逻辑。
        internal readonly HashSet<string> Objects = new HashSet<string>(Info.CI);
        internal long Sequence;
        internal readonly HashSet<string> Paths=new HashSet<string>(Info.CI);
    }
    internal sealed class RefreshCoordinator
    {
        private readonly List<RefreshRequest> pending=new List<RefreshRequest>();
        private long sequence;
        internal int Count=>pending.Count;
        internal void Add(string volume, bool full, bool manual, IEnumerable<string> paths = null) =>
            Add(volume, full ? RefreshOrigin.FullScan : manual ? RefreshOrigin.User : RefreshOrigin.Watcher, paths);

        internal void Add(string volume, RefreshOrigin origin, IEnumerable<string> paths = null)
        {
            if (string.IsNullOrWhiteSpace(volume)) throw new ArgumentException("需要卷标识");
            var r = pending.FirstOrDefault(x => Info.CI.Equals(x.Volume, volume) || x.Volume == "*");
            if (r == null)
            {
                r = new RefreshRequest { Volume = volume };
                if (volume == "*")
                {
                    foreach (var item in pending)
                    {
                        r.Origin |= item.Origin;
                        r.Paths.UnionWith(item.Paths);
                        r.Objects.UnionWith(item.Objects);
                    }
                    pending.Clear();
                }
                pending.Add(r);
            }
            r.Origin |= origin;
            r.Sequence = ++sequence;
            if (paths == null) return;
            var set = (origin & RefreshOrigin.Operation) != 0 ? r.Objects : r.Paths;
            set.UnionWith(paths.Select(Ntfs.Normalize).Where(Ntfs.IsDrivePath));
        }
        internal RefreshRequest Take()
        {
            if (pending.Count == 0) return null;
            var item = pending.OrderBy(x => x.Priority).First();
            pending.Remove(item);
            return item;
        }
        internal static Snapshot PreserveOtherVolumes(Snapshot previous, Snapshot next, string active)
        {
            var map=next.Apps.ToDictionary(a=>a.Id,Info.CI);
            var keep=new HashSet<string>(previous.Volumes.Where(x=>x.Id!=active && x.Whole).Select(x=>x.Id),Info.CI);
            foreach(var a in next.Apps)a.Roots.RemoveAll(r=>keep.Contains(r.VolId));
            foreach(var old in previous.Apps)
            {
                var copy=old.Roots.Where(r=>keep.Contains(r.VolId)).Select(r=>r.Copy()).ToList();
                if(copy.Count==0) continue;
                if(!map.TryGetValue(old.Id,out var target))
                {
                    target=old.Copy();target.Roots.Clear();
                    next.Apps.Add(target);map.Add(target.Id,target);
                }
                target.Roots.AddRange(copy);
            }
            return next;
        }
    }
}
