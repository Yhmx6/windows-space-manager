using System;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    /// <summary>
    /// 按卷建立互不重叠的遍历入口。目录中若存在另一个独立根，在父任务跳过它。
    /// 普通 NTFS 文件只经过一个目录项。只为多硬链接实体保留内存账本。
    /// </summary>
    internal static class Scanner
    {
        private sealed class Owner
        {
            public string Id;
            public string Name;
            public string Path;
            public long Bytes, Logical, Count, Skip;
            public string Error;
            public bool Measured;
            public bool IsShared;
            public bool Orphan;
            public List<RootInfo> Roots = new List<RootInfo>();
            public void Add(long bytes, long logical, int amount = 1)
            {
                Bytes += bytes * amount;
                Logical += logical * amount;
                Count += amount;
            }
        }
        private sealed class Link
        {
            public StoragePart Part;
            public Owner Owner;
            public long Size, Allocated;
            public bool Shared;
        }
        private static bool Expected(Exception e) => e is Win32Exception || e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException;
        public static Snapshot Measure(Snapshot source, bool whole, CancellationToken token, IProgress<ProgressInfo> report = null,
            string onlyVolume = null, string dataDirectory = null)
        {
            var next = source.Copy();
            var timer = Stopwatch.StartNew();
            var volumes = next.Volumes.Where(v => v.Supported && (onlyVolume == null || v.Id == onlyVolume)).ToList();
            long allFiles = 0, allBytes = 0;
            int completed = 0;
            var sync = new object();
            var warn = new List<string>();
            long clock = 0;
            void Status(string message, bool force = false)
            {
                if (!force && timer.ElapsedMilliseconds - Interlocked.Read(ref clock) < 180)
                    return;
                lock (sync)
                {
                    long now = timer.ElapsedMilliseconds;
                    if (!force && now - clock < 180)
                        return;
                    clock = now;
                    report?.Report(new ProgressInfo
                    {
                        Stage = whole ? "扫描本机文件" : "核算应用目录",
                        Detail = message,
                        Count = Interlocked.Read(ref allFiles),
                        Bytes = Interlocked.Read(ref allBytes)
                    });
                }
            }
            var start = DateTime.UtcNow.Ticks;
            Parallel.ForEach(volumes, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 2 }, volume =>
            {
                var backup = volume.Copy();
                var roots = new Dictionary<string, List<(Installed app, RootInfo info)>>(Info.CI);
                foreach (var a in next.Apps)
                {
                    foreach (var r in a.Roots.Where(x => Info.CI.Equals(x.VolId, volume.Id) && !x.FromIndex && Info.CI.Equals(Ntfs.Root(x.Path), volume.Root)))
                    {
                        token.ThrowIfCancellationRequested();
                        if (r.RequiresReview)
                        {
                            r.Historical = true;
                            r.Skip = 1;
                            continue;
                        }
                        r.Reset();
                        if (!Ntfs.SafeParents(r.Path, out var why))
                        {
                            r.Status = why;
                            r.Skip = 1;
                            continue;
                        }
                        try
                        {
                            using var h = Ntfs.Open(r.Path);
                            if (r.Manual && r.ConfirmedIdentity != "" && Ntfs.Fact(h, r.Path).TagKey != r.ConfirmedIdentity)
                            {
                                r.Status = "关联位置已被替换，请重新确认";
                                r.Skip = 1;
                                r.Historical = true;
                                r.RequiresReview = true;
                                continue;
                            }
                            string canon = Ntfs.Normalize(Ntfs.FinalName(h));
                            if (canon.Length <= 3 || !Info.CI.Equals(Ntfs.Root(canon), volume.Root))
                            {
                                r.Status = "只接受当前卷的独立目录";
                                r.Skip = 1;
                                continue;
                            }
                            if (!roots.TryGetValue(canon, out var list))
                                roots.Add(canon, list = new List<(Installed, RootInfo)>());
                            list.Add((a, r));
                        }
                        catch (Exception ex) when (Expected(ex)) { r.Status = Info.ShortError(ex); r.Skip = 1; }
                    }
                }
                var work = new List<Owner>();
                foreach (var pair in roots)
                {
                    var candidates = pair.Value.OrderByDescending(x => x.info.Manual).ThenByDescending(x => x.info.Role == "缓存").ToList();
                    var first = candidates[0];
                    bool manual = candidates.Any(x => x.info.Manual);
                    bool shared = candidates.Where(x => x.info.Manual == manual).Select(x => x.app.Id).Distinct(Info.CI).Take(2).Count() > 1;
                    var owner = new Owner { Id = shared ? "#shared" : first.app.Id, Name = first.app.Name, Path = pair.Key, IsShared = shared };
                    foreach (var entry in candidates)
                    {
                        if (manual && !entry.info.Manual)
                        {
                            entry.info.Status = "已由手动关联的目录记账";
                            continue;
                        }
                        if (!shared && owner.Roots.Count != 0)
                        {
                            entry.info.Status = "重复目录已合并";
                            continue;
                        }
                        owner.Roots.Add(entry.info);
                    }
                    work.Add(owner);
                }
                var sharedOwner = new Owner { Id = "#shared", IsShared = true };
                var other = new Owner { Id = "#other", Path = volume.Root, Orphan = true, Name = "其余可读文件" };
                var detail = whole ? new DiskBreakdown() : null;
                var unassignedLibraries = new List<string>();
                if (whole)
                    work.Add(other);
                var links = new Dictionary<FileKey, Link>();
                volume.Files = 0;
                volume.Skipped = 0;
                volume.Measured = 0;
                volume.Shared = 0;
                volume.SharedCount = 0;
                volume.Other = 0;
                volume.ScanError = null;
                long localCount = 0, localBytes = 0, localSteps = 0;
                void Flush()
                {
                    Interlocked.Add(ref allFiles, localCount);
                    Interlocked.Add(ref allBytes, localBytes);
                    localCount = localBytes = 0;
                }
                void AddFile(string file, Owner owner)
                {
                    try
                    {
                        var f = Ntfs.Fact(file);
                        if (f.Folder)
                        {
                            owner.Skip++;
                            return;
                        }
                        if (f.Links > 1)
                        {
                            if (links.TryGetValue(f.Key, out var old))
                            {
                                if (!old.Shared && !Info.CI.Equals(old.Owner.Id, owner.Id))
                                {
                                    old.Owner.Add(old.Allocated, old.Size, -1);
                                    if (old.Part!=null){ old.Part.Bytes-=old.Allocated; old.Part.Files--; old.Part=null; }
                                    sharedOwner.Add(old.Allocated, old.Size);
                                    old.Shared = true;
                                    foreach (var r in old.Owner.Roots)
                                        r.LinkCount++;
                                }
                                foreach (var r in owner.Roots)
                                    r.LinkCount++;
                                return;
                            }
                            links.Add(f.Key, new Link { Owner = owner, Size = f.Size, Allocated = f.Allocated, Shared = owner.IsShared,
                                Part = owner.Orphan ? detail.Add(file,f.Allocated) : null });
                        }
                        else if (owner.Orphan) detail.Add(file,f.Allocated);
                        owner.Add(f.Allocated, f.Size);
                        localCount++;
                        localBytes += f.Allocated;
                    }
                    catch (Exception x) when (Expected(x)) { owner.Skip++; if (owner.Error == null) owner.Error = Info.ShortError(x); }
                }
                foreach (var owner in work)
                {
                    token.ThrowIfCancellationRequested();
                    string msg = volume.Name + "  " + owner.Name;
                    Status(msg);
                    var pending = new Stack<string>();
                    pending.Push(owner.Path);
                    if (owner.Orphan)
                        foreach (var library in unassignedLibraries)
                            pending.Push(library);
                    while (pending.Count > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        string current = pending.Pop();
                        try
                        {
                            if (!Ntfs.TryFlags(current, out uint dflags) || Ntfs.Indirect(dflags))
                            {
                                owner.Skip++;
                                if (owner.Error == null)
                                    owner.Error = "路径不可读取或已重定向";
                                continue;
                            }
                            if ((dflags & Ntfs.DirectoryFlag) == 0)
                            {
                                if (current == owner.Path)
                                {
                                    AddFile(current, owner);
                                    owner.Measured = owner.Count > 0;
                                }
                                else
                                    owner.Skip++;
                                continue;
                            }
                            foreach (var item in Ntfs.Enumerate(current))
                            {
                                token.ThrowIfCancellationRequested();
                                if ((++localSteps & 127) == 0)
                                {
                                    Flush();
                                    Status(msg);
                                }
                                if (item.Indirect)
                                {
                                    owner.Skip++;
                                    continue;
                                }
                                if (roots.ContainsKey(item.Path))
                                    continue;
                                if (!owner.Orphan && item.Directory && Info.CI.Equals(Path.GetFileName(item.Path), "steamapps")
                                    && Info.CI.Equals(owner.Name, "Steam"))
                                {
                                    if (whole)
                                        unassignedLibraries.Add(item.Path);
                                    continue;
                                }
                                if (item.Directory)
                                {
                                    if (current.Length == 3 && (Info.CI.Equals(Path.GetFileName(item.Path), "$Recycle.Bin") ||
                                        Info.CI.Equals(Path.GetFileName(item.Path), "System Volume Information")))
                                    {
                                        owner.Skip++;
                                        continue;
                                    }
                                    if (!string.IsNullOrWhiteSpace(dataDirectory) && Ntfs.Same(item.Path, dataDirectory))
                                    {
                                        owner.Skip++;
                                        continue;
                                    }
                                    pending.Push(item.Path);
                                }
                                else
                                    AddFile(item.Path, owner);
                            }
                            if (current == owner.Path)
                                owner.Measured = true;
                        }
                        catch (Exception x) when (Expected(x))
                        {
                            owner.Skip++;
                            if (owner.Error == null)
                                owner.Error = Info.ShortError(x);
                        }
                    }
                    Flush();
                }
                token.ThrowIfCancellationRequested();
                foreach (var owner in work)
                {
                    volume.Skipped += owner.Skip;
                    volume.Measured += owner.Bytes;
                    volume.Files += owner.Count;
                    if (owner.IsShared)
                    {
                        volume.Shared += owner.Bytes;
                        volume.SharedCount += owner.Count;
                    }
                    foreach (var r in owner.Roots)
                    {
                        r.Count = owner.Count;
                        r.Skip = owner.Skip;
                        r.Logical = owner.Logical;
                        r.Scanned = start;
                        if (owner.IsShared)
                        {
                            r.Status = "多款应用共用，计入共享";
                            r.Bytes = null;
                        }
                        else if (!owner.Measured && owner.Count == 0)
                        {
                            r.Status = owner.Error ?? "目录未核实";
                            r.Bytes = null;
                        }
                        else
                        {
                            r.Bytes = owner.Count == 0 && owner.Skip > 0 ? (long?)null : owner.Bytes;
                            r.Status = owner.Skip > 0 ? "部分可读，跳过 " + owner.Skip.ToString("N0", Info.Display) + " 项" : "实测";
                            if (r.LinkCount > 0)
                                r.Status += "，已合并 " + r.LinkCount.ToString("N0", Info.Display) + " 个链接";
                        }
                    }
                }
                volume.Shared += sharedOwner.Bytes;
                volume.SharedCount += sharedOwner.Count;
                volume.Measured += sharedOwner.Bytes;
                volume.Files += sharedOwner.Count;
                volume.Other = other.Bytes;
                volume.Breakdown=detail?.Results()??new List<StoragePart>();
                volume.Skipped += next.Apps.SelectMany(x => x.Roots).LongCount(x => x.VolId == volume.Id && x.Skip > 0 && x.Scanned == 0);
                volume.Whole = whole;
                volume.SweepTime = DateTime.UtcNow.Ticks;
                try
                {
                    var current = Ntfs.VolumeAt(volume.Root);
                    if (!Info.CI.Equals(current.Id, backup.Id))
                        throw new IOException("扫描期间磁盘已更换");
                    volume.AdoptSpace(current);
                    volume.HistoricalStamp=0;
                    volume.HistoricalUsed=null;
                }
                catch (Exception ex) when (Expected(ex))
                {
                    lock (sync)
                        warn.Add(backup.Name + " 已离线，保留上次结果");
                    volume.AdoptSpace(backup);
                    volume.Online = false;
                    volume.SweepTime = backup.SweepTime;
                    volume.Measured = backup.Measured;
                    volume.Shared = backup.Shared;
                    volume.SharedCount = backup.SharedCount;
                    volume.Other = backup.Other;
                    volume.Breakdown = backup.Breakdown;
                    volume.Files = backup.Files;
                    volume.Skipped = backup.Skipped;
                    volume.Whole = backup.Whole;
                    foreach (var a in next.Apps)
                    {
                        var previous = source.Get(a.Id);
                        for (int idx = 0; idx < a.Roots.Count; idx++)
                        {
                            var r = a.Roots[idx];
                            if (r.VolId != volume.Id)
                                continue;
                            var old = previous?.Roots.FirstOrDefault(p => p.VolId == volume.Id && Ntfs.Same(r.Path, p.Path));
                            if (old == null)
                            {
                                r.Reset();
                                r.Historical = true;
                                continue;
                            }
                            r.Bytes = old.Bytes;
                            r.Scanned = old.Scanned;
                            r.Logical = old.Logical;
                            r.Count = old.Count;
                            r.Status = old.Status;
                            r.Skip = old.Skip;
                            r.LinkCount = old.LinkCount;
                            r.Historical = true;
                        }
                    }
                }
                Interlocked.Increment(ref completed);
                Status("已完成 " + completed + " / " + volumes.Count + " 个卷", true);
            });
            token.ThrowIfCancellationRequested();
            next.Warnings.AddRange(warn);
            next.DiscoveryOnly = false;
            next.Saved = DateTime.UtcNow.Ticks;
            next.Whole = whole && next.Volumes.Where(d=>d.Supported).All(d=>d.Whole);
            next.DurationMs = timer.ElapsedMilliseconds;
            return next;
        }
    }
}
