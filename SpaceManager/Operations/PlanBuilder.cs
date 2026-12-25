using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    internal sealed partial class Transfers
    {
        private readonly Store store;
        private readonly FilePolicy policy;
        private readonly IRecycler recycle;
        internal Action<string, PlanItem> Checkpoint;
        public Transfers(Store database, FilePolicy protection, IRecycler bin = null)
        {
            store = database;
            policy = protection;
            recycle = bin ?? new SystemBin();
        }
        private static string TargetName(string parent, string name, Conflict mode, HashSet<string> reserved)
        {
            string path = Path.Combine(parent, name);
            string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
            int n = 2;
            while (reserved.Contains(path) || Ntfs.TryFlags(path, out _))
            {
                if (mode == Conflict.Skip)
                    return null;
                if (n > 10000)
                    throw new IOException("重名项过多，请换一个位置");
                path = Path.Combine(parent, stem + " (" + (n++) + ")" + ext);
            }
            if (path.Length > 248)
                throw new IOException("目标路径过长");
            reserved.Add(path);
            return path;
        }
        // 可用于设置比卷当前可用量更低的本次操作预算，不能越过实际卷限制。
        internal long SpaceCeiling { get; set; } = long.MaxValue;
        private long AvailableForCopy(Volume volume)=>Math.Min(volume.Available,SpaceCeiling);
        private void VerifyRoom(string volumePath, string expected, long bytes)
        {
            var info = Ntfs.VolumeAt(volumePath);
            if (!Info.CI.Equals(info.Id, expected) || !info.CanChange)
                throw new IOException("卷身份已改变或目标离线");
            if (AvailableForCopy(info) < bytes)
                throw new IOException("空间不足，需要 " + Info.Bytes(bytes) + "，当前可用 " + Info.Bytes(AvailableForCopy(info)));
        }
        private static void ReadInventory(PlanItem item, bool moving, CancellationToken token, Action<int, long> progress)
        {
            var pending = new Stack<string>();
            pending.Push(item.Source);
            var list = new List<ManifestFile>();
            long logical = 0, allocated = 0;
            int total = 0;
            while (pending.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var path = pending.Pop();
                string relative = path.Length == item.Source.Length ? "" : path.Substring(item.Source.Length + 1);
                if (path.Length > 248 || (moving && (relative.Length > 0 ? item.Target.Length + 1 + relative.Length : item.Target.Length) > 248))
                    throw new IOException("路径过长，暂不支持此资料夹");
                if (!Ntfs.TryFlags(path, out uint attr) || Ntfs.Indirect(attr))
                    throw new IOException("包含链接、占位或不可读取的文件");
                bool folder = (attr & Ntfs.DirectoryFlag) != 0;
                try
                {
                    using var handle = Ntfs.Open(path, folder ? Ntfs.ReadAttributes : Ntfs.ReadData, Ntfs.ShareRead);
                    var f = Ntfs.Fact(handle, path);
                    if (f.Folder != folder || !Ntfs.Same(Ntfs.FinalName(handle), path))
                        throw new IOException("实际文件或目录已改变");
                    FilePolicy.Inspect(path, f, true,item.PortableCopy);
                    if (relative == "")
                        item.Folder = folder;
                    list.Add(new ManifestFile
                    {
                        Key = f.TagKey,
                        Relative = relative,
                        Flags = f.Flags,
                        Size = folder ? 0 : f.Size,
                        Allocated = folder ? 0 : f.Allocated,
                        Created = f.Created,
                        Modified = f.Modified,
                        Changed = f.Changed,
                        Folder = folder
                    });
                    if (list.Count > 100000)
                        throw new IOException("一次只核对十万个文件及目录，请选择更小的范围");
                    if (folder)
                    {
                        foreach (var fitem in Ntfs.Enumerate(path))
                        {
                            token.ThrowIfCancellationRequested();
                            if (fitem.Indirect)
                                throw new IOException("含联接、链接或云端占位文件");
                            if (fitem.Path.EndsWith(".", StringComparison.Ordinal) || fitem.Path.EndsWith(" ", StringComparison.Ordinal))
                                throw new IOException("含系统无法保真的文件名");
                            pending.Push(fitem.Path);
                        }
                    }
                    else
                    {
                        logical = checked(logical + f.Size);
                        allocated = checked(allocated + f.Allocated);
                        total++;
                    }
                    if ((list.Count & 63) == 0)
                        progress?.Invoke(total, logical);
                }
                catch (Exception e) when (Discovery.Recoverable(e))
                {
                    string name = relative == "" ? "" : Info.Clean(relative, 110) + "　";
                    throw new IOException(name + Info.ShortError(e));
                }
            }
            item.Files = list;
            item.Count = total;
            item.Length = logical;
            item.Allocated = allocated;
        }

        public WorkPlan Prepare(IEnumerable<string> selected, WorkType type, string destination, Conflict conflict, CancellationToken token,
            IProgress<ProgressInfo> progress = null)
        {
            if (type != WorkType.Move && type != WorkType.Recycle && type != WorkType.Cache && type != WorkType.Copy)
                throw new ArgumentException("未知操作");
            var job = new WorkPlan { Type = type, Conflict = conflict };
            var move = type is WorkType.Move or WorkType.Copy;
            long destinationCluster = 0;
            var roots = selected.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(Info.CI).ToList();
            if (roots.Count == 0)
                throw new IOException("先选择要处理的项目");
            if (type == WorkType.Cache)
            {
                job.RuleId = policy.Cache.Identify(roots[0]);
                job.RuleVersion = CleanupRule.Get(job.RuleId)?.Version??"";
            }
            if (roots.Count > 10000)
                throw new IOException("请分批处理，单次至多选择一万项");
            if (move)
            {
                job.Destination = FilePolicy.CleanInput(destination);
                policy.Guard(job.Destination, true);
                var v = Ntfs.VolumeAt(job.Destination);
                using var h = Ntfs.Open(job.Destination, Ntfs.ReadAttributes | 2 | 4);
                job.DestinationKey = Ntfs.Fact(h, job.Destination).TagKey;
                job.Available = AvailableForCopy(v);
                job.DestinationVolume = v.Id;
                destinationCluster = v.Cluster;
            }
            var review = type==WorkType.Cache && job.RuleId==CacheBook.Rule && roots.Count>1
                ? new CacheBook.FeedReview(policy.Cache) : null;
            var watch = Stopwatch.StartNew();
            long count = 0, total = 0, allocated = 0;
            int entries = 0;
            void Notify(int n, long bytes, string label)
            {
                if (watch.ElapsedMilliseconds < 130)
                    return;
                watch.Restart();
                progress?.Report(new ProgressInfo { Stage = "准备操作清单", Detail = label, Count = count + n, Bytes = total + bytes });
            }
            var reserved = new HashSet<string>(Info.CI);
            var selectedSet = new HashSet<string>(roots.Select(Ntfs.Normalize).Where(Ntfs.IsDrivePath),Info.CI);
            var uniqueSources=new HashSet<string>(Info.CI);
            var subfolders=new Dictionary<string,string>(Info.CI);
            var origins=new Dictionary<string,Volume>(Info.CI);
            foreach (var raw in roots)
            {
                token.ThrowIfCancellationRequested();
                var item = new PlanItem { Source = raw };
                job.Items.Add(item);
                try
                {
                    string p = FilePolicy.CleanInput(raw);
                    if(!uniqueSources.Add(p))throw new IOException("同一来源已在清单中。");
                    if (p.Length <= 3)
                        throw new IOException("不能处理整个盘符");
                    for (var q = Path.GetDirectoryName(p); !string.IsNullOrEmpty(q) && q.Length > 3; q = Path.GetDirectoryName(q))
                        if (selectedSet.Contains(q))
                            throw new IOException("选择的上级目录已包含此项");
                    policy.Guard(p, false, type == WorkType.Cache, job.RuleId,token,review);
                    if(type==WorkType.Cache)
                    {
                        var stamp=policy.Cache.VersionStamp(job.RuleId,review);
                        if(job.FormatStamp!="" && stamp!=job.FormatStamp)throw new IOException("预检期间产品版本发生变化");
                        job.FormatStamp=stamp;
                    }
                    var v = Ntfs.VolumeAt(p);
                    item.Source = p;
                    item.SourceVolume = v.Id;
                    origins[v.Id]=v;
                    if (move)
                    {
                        item.LocalMove=type==WorkType.Move && Info.CI.Equals(v.Id,job.DestinationVolume);
                        string sourceParent=Path.GetDirectoryName(p);
                        item.ParentKey=Ntfs.Fact(sourceParent).TagKey;
                        if(item.LocalMove && Ntfs.Same(sourceParent,job.Destination) && conflict!=Conflict.Folders)
                            throw new IOException("已在目标目录中，不重复移动。");
                        if (Ntfs.Inside(job.Destination, p))
                            throw new IOException("不能将目标设在源目录内部");
                        string destinationFolder=job.Destination;
                        if(conflict==Conflict.Folders)
                        {
                            if(!subfolders.TryGetValue(sourceParent,out destinationFolder))
                            {
                                string name=Ntfs.Root(sourceParent).Substring(0,1)+"盘 · "+
                                    (sourceParent.Length<=3?"根目录":Path.GetFileName(sourceParent));
                                destinationFolder=TargetName(job.Destination,name,Conflict.Both,reserved);
                                subfolders.Add(sourceParent,destinationFolder);
                            }
                            item.Subfolder=destinationFolder;
                        }
                        item.Target = TargetName(destinationFolder, Path.GetFileName(p), conflict, reserved) ?? "";
                        if (item.Target == "")
                            throw new IOException("目标已重名，保留现有文件");
                        if (policy.ProtectedReason(item.Target, true) != "")
                            throw new IOException("目标位置受保护");
                    }
                    else
                    {
                        using var parent = Ntfs.Open(Path.GetDirectoryName(p), Ntfs.ReadAttributes | 2 | 4);
                        job.Available = AvailableForCopy(v);
                        var parentPath=Path.GetDirectoryName(p);
                        if(!Ntfs.Same(Ntfs.FinalName(parent),parentPath))throw new IOException("缓存或资料的上级目录已变更");
                        item.ParentKey=Ntfs.Fact(parent,parentPath).TagKey;
                    }
                    if(move && PortableFiles.IsCandidate(item.Source,out string candidate))
                    {
                        if(type==WorkType.Move)
                        {
                            item.ReviewOnly=true;
                            throw new IOException("便携程序需保留原位置。请选复制，核对启动与配置后再处理。");
                        }
                        item.PortableCopy=true;
                        item.Impact=candidate+" · 将核对程序是否退出，仅复制，不执行程序。";
                    }
                    ReadInventory(item, move, token, (n, b) => Notify(n, b, item.Name));
                    if(move)AssessDependencies(item,job,token);
                    if(type==WorkType.Cache)
                    {
                        CheckCacheContract(job,item,token,review);
                        if (!policy.Cache.Approved(item.Source,job.RuleId,out var again,token,review)) throw new IOException(again);
                        ValidateSource(item,token);
                    }
                    if (entries + item.Files.Count > 100000)
                        throw new IOException("本批项目过多，请分批操作");
                    if (type!=WorkType.Copy && !item.LocalMove && !recycle.CanUse(v, item.Length, out var why))
                        throw new IOException(why);
                    item.Projected = item.LocalMove?0:Projection(item.Files, move ? destinationCluster : v.Cluster);
                    if (!move && AvailableForCopy(v) < RequiredSpace(item))
                        throw new IOException("空间不足，无法建立临时保护副本");
                    count += item.Count;
                    total = checked(total + item.Length);
                    allocated = checked(allocated + item.Projected);
                    entries += item.Files.Count;
                    if (!move)
                        job.Required = Math.Max(job.Required, RequiredSpace(item));
                    if (move && !Info.CI.Equals(Path.GetFileName(item.Target), item.Name))
                        item.Note = "保留两份，使用新名称";
                    if (!move)
                        item.Target = "系统回收站";
                    Notify(0, 0, item.Name);
                }
                catch (Exception e) when (Discovery.Recoverable(e))
                {
                    item.Step = ItemStep.Skipped;
                    item.Note = Info.ShortError(e);
                    item.Files.Clear();
                }
            }
            if (move)
            {
                job.Required = 0; // 完成整批保护校验后再按可执行项计费。
            }
            // 对同卷的整批回收量再次预检，防止单项都小但合计超过回收站上限。
            foreach (var group in job.Items.Where(i => i.Included && !i.LocalMove).GroupBy(i => i.SourceVolume).ToArray())
            {
                var v = Ntfs.VolumeAt(group.First().Source);
                if (!Info.CI.Equals(v.Id, group.Key) || type!=WorkType.Copy && !recycle.CanUse(v, group.Sum(x => x.Length), out _))
                    foreach (var i in group)
                    {
                        i.Step = ItemStep.Skipped;
                        i.Note = "整批文件超过回收能力，或源卷已变化";
                        i.Files.Clear();
                    }
            }
            token.ThrowIfCancellationRequested();
            if(review!=null && !review.Ready(policy.Cache,out var stop,true))
            {
                foreach(var item in job.Items.Where(i=>i.Included))
                {
                    item.Step=ItemStep.Skipped;
                    item.Note=stop;
                    item.Files.Clear();
                }
                job.Required=0;
            }
            if(move)
            {
                BuildForecast(job,origins,destinationCluster);
                if(job.Required>job.Available)
                    throw new IOException("目标可用空间不足。峰值至少需要 "+Info.Bytes(job.Required)+"，当前可用 "+Info.Bytes(job.Available));
            }
            job.Prepared = true;
            job.Fingerprint = job.FreezeKey();
            return job;
        }
        private void CheckCacheContract(WorkPlan job,PlanItem item,CancellationToken token,CacheBook.FeedReview review=null)
        {
            token.ThrowIfCancellationRequested();
            if(review!=null && (job.Executing || job.RuleId!=CacheBook.Rule))
                throw new IOException("仅限公共源只读预检使用批次状态。");
            var rule=CleanupRule.Get(job.RuleId);
            if (rule==null || job.RuleVersion!=rule.Version || !policy.Cache.InScope(item.Source,job.RuleId) ||
                policy.Cache.VersionStamp(job.RuleId,review)!=job.FormatStamp)
                throw new IOException("清理规则、运行状态或产品版本发生变化，请重新预检");
            string parent=Path.GetDirectoryName(item.Source);
            if (string.IsNullOrEmpty(item.ParentKey) || !Ntfs.SafeParents(parent,out _) ||
                Ntfs.TryTag(parent)!=item.ParentKey)
                throw new IOException("原目录的身份已变化，请重新预检");
            var tags=store.FileTags();
            foreach(var file in item.Files)
            {
                token.ThrowIfCancellationRequested();
                if(tags.TryGetValue(file.Key,out string labels) && IsKept(labels))
                    throw new IOException("清单中有已标记保留的项目");
            }
        }
        internal static bool IsKept(string labels) => (labels??"").Split('，',',',';','；','、')
            .Any(x=>x.Trim() is "保留" or "长期保留");

        internal static long Projection(IEnumerable<ManifestFile> files, long cluster)
        {
            if (cluster < 512 || cluster > 2097152 || (cluster & (cluster - 1)) != 0)
                throw new IOException("暂时无法确认文件系统分配单元");
            // 文件按目标簇向上取整。另留每个目录的初始簇和每项元数据开销。
            long budget = cluster;
            foreach (var f in files)
                budget = checked(budget + 1024L + (f.Folder ? cluster : (f.Size + cluster - 1) / cluster * cluster));
            return budget;
        }
        private static long RequiredSpace(PlanItem item) => checked(item.Projected + 1048576L);

        internal static void ValidateSource(PlanItem item, CancellationToken token, bool verifyContent = false, Action<int> progress = null)
        {
            if (item.Files.Count == 0)
                throw new IOException("缺少源数据清单");
            if (!Ntfs.SafeParents(item.Source, out var why))
                throw new IOException(why);
            if(!string.IsNullOrEmpty(item.ParentKey) && Ntfs.TryTag(Path.GetDirectoryName(item.Source))!=item.ParentKey)
                throw new IOException("上级目录身份已改变");
            if (!Info.CI.Equals(item.SourceVolume, Ntfs.VolumeAt(item.Source).Id))
                throw new IOException("源盘身份变化");
            var entries = new Dictionary<string, ManifestFile>(StringComparer.Ordinal);
            foreach (var x in item.Files)
                entries.Add(x.Relative, x);
            int actual = 1;
            foreach (var x in item.Files)
            {
                token.ThrowIfCancellationRequested();
                string full = x.Original(item.Source);
                using var handle = Ntfs.Open(full, Ntfs.ReadAttributes);
                var f = Ntfs.Fact(handle, full);
                if (!SourceMatches(x, f) || !Ntfs.Same(Ntfs.FinalName(handle), full))
                    throw new IOException("源已变化，请重新预览。" + Info.Clean(x.Relative, 100));
                if (x.Folder)
                {
                    if (Ntfs.OtherStreams(full))throw new IOException("目录出现附加数据流");
                    foreach (var entry in Ntfs.Enumerate(full))
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry.Indirect || !entries.ContainsKey(entry.Path.Substring(item.Source.Length + 1)))
                            throw new IOException("资料夹内有新增或替换的内容，保留原件");
                        actual++;
                    }
                }
                else
                {
                    if (Ntfs.OtherStreams(full))
                        throw new IOException("源出现附加数据流");
                    if (verifyContent && Digest(full, token, progress) != x.Digest)
                        throw new IOException("源内容已改变");
                }
            }
            if (actual != item.Files.Count)
                throw new IOException("资料夹内容已变化，请重新预览");
        }
        private static bool SourceMatches(ManifestFile f, FileFact now) => f.Key == now.TagKey && f.Flags == now.Flags &&
            f.Folder == now.Folder && f.Modified == now.Modified && f.Changed == now.Changed &&
            (f.Folder || (f.Size == now.Size && f.Allocated == now.Allocated && now.Links == 1));
        private void DestinationValid(WorkPlan job)
        {
            policy.Guard(job.Destination, true);
            if (!Info.CI.Equals(job.DestinationVolume, Ntfs.VolumeAt(job.Destination).Id) ||
                job.DestinationKey != Ntfs.Fact(job.Destination).TagKey)
                throw new IOException("目标盘或目标文件夹已变化");
        }
    }
}
