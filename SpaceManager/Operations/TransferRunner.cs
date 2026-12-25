using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;

namespace SpaceManager
{
    internal sealed partial class Transfers
    {
        private IProgress<ProgressInfo> meterTarget;
        private readonly Stopwatch tick = Stopwatch.StartNew();
        private int stepNumber, stepTotal;
        private Action<int> Meter(string phase, PlanItem item)
        {
            if (meterTarget == null)
                return _ => { };
            long sum = 0;
            void Send(bool first)
            {
                if (!first && tick.ElapsedMilliseconds < 125)
                    return;
                if (first && item.Length < 4 * 1024 * 1024 && tick.ElapsedMilliseconds < 125)
                    return;
                tick.Restart();
                double? fraction = item.Length > 0 ? Math.Min(1, (double)sum / item.Length) : (double?)null;
                var counter = stepNumber > 0 && stepTotal > 1 ? $"第 {stepNumber} / {stepTotal} 项   " : "";
                meterTarget.Report(new ProgressInfo
                {
                    Stage = phase,
                    Detail = counter + item.Name,
                    Caption = Info.Bytes(sum) + " / " + Info.Bytes(item.Length) + (fraction.HasValue ? "   " + fraction.Value.ToString("P0", Info.Display) : ""),
                    Count = item.Count,
                    Bytes = sum,
                    Progress = fraction
                });
            }
            Send(true);
            return n => { sum += n; Send(false); };
        }
        private void ConfirmBeforeSend(WorkPlan job, PlanItem item, CancellationToken token, CacheBook.FeedReview review=null)
        {
            token.ThrowIfCancellationRequested();
            if (job.Type == WorkType.Cache) CheckCacheContract(job,item,token,review);
            policy.Guard(item.Source, false, job.Type == WorkType.Cache, job.RuleId,token,review);
            ValidateSource(item, token);
            if(job.Type is WorkType.Move or WorkType.Copy)ReviewBeforeTransfer(item,job,token);
            if (!string.IsNullOrEmpty(job.PreviousMove))
            {
                var old = store.Job(job.PreviousMove);
                var related = old?.Items.FirstOrDefault(x => x.Included && Ntfs.Same(x.Source, item.Source));
                if (old?.Type != WorkType.Move || related == null || !Ntfs.SafeParents(related.Target, out _) ||
                   Ntfs.VolumeAt(related.Target).Id != old.DestinationVolume)
                    throw new IOException("上次提交的目标路径已变化，保留原件");
                VerifyCopy(related, related.Target, token, true);
                ValidateSource(related, token, true);
            }
            if (job.Type!=WorkType.Copy && !item.LocalMove && !recycle.CanUse(Ntfs.VolumeAt(item.Source), item.Length, out var reason))
                throw new IOException(reason);
        }
        private void SendToBin(WorkPlan job, PlanItem item, CancellationToken token)
        {
            bool moving = job.Type == WorkType.Move;
            string backup = moving ? item.Target : StageData(item);
            token.ThrowIfCancellationRequested();
            Checkpoint?.Invoke("before-recycle", item);
            ConfirmBeforeSend(job, item, token);
            if (moving)
                ValidateTarget(job,item);
            else
                RequireStage(item);
            using (var locks = new HoldHandles())
            {
                // 核验目的内容并保持其句柄只读，直至系统返回结果。
                VerifyCopy(item, backup, token, true, locks, Meter(moving ? "清源前核验目标" : "核验保护副本", item));
                ValidateSource(item, token, true, Meter("回收前复核原件", item));
                token.ThrowIfCancellationRequested();
                item.Step = ItemStep.Recycling;
                store.SaveStep(job, item);
                Checkpoint?.Invoke("pre-shell", item);
                bool VerifyFrozen()
                {
                    if (token.IsCancellationRequested)
                        return false;
                    try
                    {
                        ValidateSource(item, token);
                        if (job.Type == WorkType.Cache)
                        {
                            CheckCacheContract(job,item,token);
                            if (!policy.Cache.Approved(item.Source,job.RuleId,out _,token))return false;
                        }
                        if (moving)
                            ValidateTarget(job,item);
                        else
                            RequireStage(item);
                        VerifyCopy(item, backup, token, false);
                        return true;
                    }
                    catch (Exception e) when (Discovery.Recoverable(e) || e is OperationCanceledException) { return false; }
                }
                var result = recycle.Move(item.Source, VerifyFrozen);
                Checkpoint?.Invoke("post-shell", item);
                bool sameSource = result.Confirmed && Ntfs.TryFlags(item.Source, out _) && Ntfs.TryTag(item.Source) == item.Files[0].Key;
                item.Recycled = result.Confirmed && !sameSource;
                if (job.Type == WorkType.Cache && item.Recycled && result.ReturnedId != null)
                    item.RecycleToken = RecoveryToken.Protect(job,item,result.ReturnedId);
                if (sameSource)
                {
                    item.Step = ItemStep.Check;
                    item.Note = "回收返回后同一原件仍在原处，保留副本并等待核对。";
                }
                else if (result.Confirmed)
                {
                    item.Step = ItemStep.Complete;
                    item.Note = moving ? "已移至目标，原件可从回收站恢复" : "已移入系统回收站";
                    if (Ntfs.TryFlags(item.Source, out _))
                        item.Note += "。原位置已另有项目，请核对";
                }
                else if (Ntfs.TryFlags(item.Source, out _) && Ntfs.TryTag(item.Source) == item.Files[0].Key)
                {
                    item.Step = ItemStep.Retained;
                    item.Note = (moving ? "目标已复制，源仍保留。" : "原件仍保留。") + result.Explanation;
                }
                else
                {
                    item.Step = ItemStep.Check;
                    item.Note = "回收结果未确认，保留副本并暂停。" + result.Explanation;
                }
                store.SaveStep(job, item);
                if (moving)
                {
                    if(item.Recycled)PersistLocation(job,item);
                    else store.FinishMapping(item,job.DestinationVolume);
                }
                else if (item.Recycled && !string.IsNullOrEmpty(job.PreviousMove))
                {
                    var previous = store.Job(job.PreviousMove);
                    var related = previous?.Items.FirstOrDefault(i => Ntfs.Same(i.Source, item.Source));
                    if (related != null)
                    {
                        related.Recycled = true;
                        related.Submitted = true;
                        related.Step = ItemStep.Complete;
                        related.Note = "重试后已核实目标，原件已回收。";
                        store.FinishMapping(related, previous.DestinationVolume);
                        if (previous.Items.All(i => !i.Included || i.Recycled))
                        {
                            previous.Finished = true;
                            previous.State = previous.Items.Any(i => i.Stage != "") ? "需核对" : "已完成";
                            previous.Note = "已通过重新预览完成回收。";
                        }
                        store.SaveJob(previous);
                    }
                }
            }
            if (!moving && item.Step == ItemStep.Complete)
            {
                if (!TryRemoveOwnStage(item, true))
                    item.Note += "。有保护副本需核对";
            }
            else if (!moving && item.Step == ItemStep.Retained)
            {
                try
                {
                    ValidateSource(item, CancellationToken.None, true);
                    if (!TryRemoveOwnStage(item, true))
                        item.Note += "。有保护副本需核对";
                }
                catch (Exception e) when (Discovery.Recoverable(e)) { item.Note += "。原件已变化，保留保护副本"; }
            }
            store.SaveStep(job, item);
        }
        public WorkPlan Execute(WorkPlan job, CancellationToken token, IProgress<ProgressInfo> progress = null)
        {
            if (job == null)
                throw new ArgumentNullException(nameof(job));
            lock (job)
            {
                if(job.Type is not (WorkType.Move or WorkType.Copy or WorkType.Cache or WorkType.Recycle))throw new InvalidOperationException("此操作类型不使用传输执行器。");
                if (!job.Prepared || job.Executing || job.Finished || job.JobCount == 0 || job.Fingerprint != job.FreezeKey())
                    throw new InvalidOperationException("预览已失效或没有可执行项目。请重新预览。");
                job.Prepared = false;
                job.Executing = true;
            }
            bool copy=job.Type==WorkType.Copy;
            bool move=job.Type is WorkType.Move or WorkType.Copy;
            VolumeReading destinationReading=null;
            var entries = job.Items.Where(i => i.Included).ToList();
            var transfers=entries.Where(i=>!i.LocalMove).ToList();
            var diskFree = new Dictionary<string, (string Root, long Free)>(Info.CI);
            string error = "";
            bool cancelled = false;
            meterTarget = progress;
            stepTotal = entries.Count;
            var numbers = entries.Select((value, index) => (value, index)).ToDictionary(x => x.value, x => x.index + 1);
            void Show(string phase, PlanItem item)
            {
                stepNumber = numbers[item];
                if (stepNumber > 1 && stepNumber < stepTotal && tick.ElapsedMilliseconds < 125)
                    return;
                tick.Restart();
                progress?.Report(new ProgressInfo
                {
                    Stage = phase,
                    Detail = item.Name,
                    Bytes = item.Length,
                    Count = item.Count,
                    Caption = $"第 {stepNumber} / {stepTotal} 项　{Info.Bytes(item.Length)}",
                    Progress = stepTotal > 1 ? (stepNumber - 1d) / stepTotal : (double?)null
                });
            }
            void MarkInterrupted(PlanItem item, string why)
            {
                if (item.Recycled || item.Relocated || item.Step == ItemStep.Complete || item.Step == ItemStep.Check || item.Step == ItemStep.Retained)
                    return;
                if (item.Submitted)
                {
                    bool exists = Ntfs.TryTag(item.Source) == item.Files.FirstOrDefault()?.Key;
                    item.Step = exists ? ItemStep.Retained : ItemStep.Check;
                    item.Note = (exists ? "目标已复制，源仍保留。" : "目标已提交，原位置待核对。") + why;
                }
                else
                {
                    bool intact = false;
                    try
                    {
                        ValidateSource(item, CancellationToken.None);
                        intact = true;
                    }
                    catch { }
                    if (intact && !string.IsNullOrEmpty(item.Stage))
                    {
                        try
                        {
                            TryRemoveOwnStage(item, true);
                        }
                        catch { }
                    }
                    item.Step = intact ? ItemStep.Stopped : ItemStep.Check;
                    item.Note = why + (intact ? "。原件仍在" : "。未执行清源，请核对原位置");
                }
            }
            try
            {
                job.State = "执行中";
                store.SaveJob(job);
                Checkpoint?.Invoke("planned", entries.First());
                foreach (var item in entries.GroupBy(x=>x.SourceVolume,Info.CI).Select(x=>x.First()))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var d = Ntfs.VolumeAt(item.Source);
                        if (d.Id == item.SourceVolume)
                        {
                            diskFree[d.Id] = (d.Root, d.Available);
                            job.Readings.Add(new VolumeReading{Id=d.Id,Name=d.Name,Before=d.Available,Began=d.LastSeen,
                                Required=move?(d.Id==job.DestinationVolume?job.Required:0):entries.Where(x=>x.SourceVolume==d.Id).Max(RequiredSpace)});
                        }
                    }
                    catch (Exception e) when (Discovery.Recoverable(e)) { if (move) throw; }
                }
                if (move)
                {
                    DestinationValid(job);
                    VerifyRoom(job.Destination, job.DestinationVolume, job.Required);
                    if(!diskFree.ContainsKey(job.DestinationVolume))
                    {
                        var dest=Ntfs.VolumeAt(job.Destination);
                        if(dest.Id!=job.DestinationVolume)throw new IOException("目标卷发生变化。");
                        destinationReading=new VolumeReading{Id=dest.Id,Name=dest.Name,Before=dest.Available,Began=dest.LastSeen,Required=job.Required};
                        job.Readings.Add(destinationReading);
                    }
                    foreach (var item in entries)
                    {
                        ConfirmBeforeSend(job, item, token);
                        ValidateTarget(job,item,true);
                        if(item.LocalMove)SealLocal(item,token,Meter("核对同盘原件",item));
                        if (Ntfs.TryFlags(item.Target, out _))
                            throw new IOException("提交前发现同名目标，未覆盖");
                    }
                    foreach (var item in transfers)
                    {
                        token.ThrowIfCancellationRequested();
                        Show("复制到目标卷", item);
                        Checkpoint?.Invoke("before-copy", item);
                        VerifyRoom(job.Destination, job.DestinationVolume, RequiredSpace(item));
                        WriteStage(job, item, token, Meter("复制到目标卷", item));
                    }
                    foreach (var item in entries)
                    {
                        Show("整批复核", item);
                        ValidateSource(item, token, true, Meter("提交前核对源内容", item));
                    }
                    CreateSourceFolders(job,entries,token);
                    foreach (var item in transfers)
                    {
                        Show("提交目标", item);
                        Commit(job, item, token);
                    }
                    // 在任何回收动作之前，所有目标都必须已经独立提交且校验成功。
                    foreach (var item in transfers)
                    {
                        Show("核验整批目标", item);
                        ValidateTarget(job,item);
                        VerifyCopy(item, item.Target, token, true, null, Meter("核验整批目标", item));
                        ValidateSource(item, token);
                    }
                    if(copy)
                    {
                        // 纯复制不得进入任何原件回收流程，也不把源标签转移到副本。
                        foreach(var item in entries)
                        {
                            item.Step=ItemStep.Complete;item.Note="副本已校验，原件保留";
                            store.SaveStep(job,item);
                        }
                    }
                    else
                    {
                    foreach(var item in entries.Where(x=>x.LocalMove))
                    {
                        Show("同盘移动",item);
                        Relocate(job,item,token);
                    }
                    store.TransferTags(transfers.SelectMany(t => t.Files.Select(f => (f.Key, f.NewKey, f.Original(t.Target), false))));
                    foreach (var item in transfers)
                    {
                        Show("复核并回收原件", item);
                        SendToBin(job, item, token);
                        if (!item.Recycled)
                            throw new IOException("一项回收未完成，后续原件已保留");
                    }
                    }
                }
                else
                {
                    if (!string.IsNullOrEmpty(job.PreviousMove))
                    {
                        var prior = store.Job(job.PreviousMove);
                        if (prior?.Type != WorkType.Move)
                            throw new IOException("上次任务信息不可用，请核对目录");
                        foreach (var i in prior.Items.Where(i => i.Included))
                        {
                            if (!Ntfs.SafeParents(i.Target, out _) || Ntfs.VolumeAt(i.Target).Id != prior.DestinationVolume)
                                throw new IOException("上次整批目标尚未确认，停止清源");
                            VerifyCopy(i, i.Target, token, true);
                        }
                    }
                    foreach (var item in entries)
                    {
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            Show("检查回收条件", item);
                            ConfirmBeforeSend(job, item, token);
                            VerifyRoom(item.Source, item.SourceVolume, RequiredSpace(item));
                            WriteStage(job, item, token, Meter("建立保护副本", item));
                            Show("等待系统回收", item);
                            SendToBin(job, item, token);
                            if (item.Step == ItemStep.Check)
                                throw new InvalidDataException("系统回收结果未知");
                            if(job.Type==WorkType.Cache && !item.Recycled)throw new IOException("回收未完成，同组后续项目已停止");
                        }
                        catch (Exception e) when (Discovery.Recoverable(e))
                        {
                            MarkInterrupted(item, Info.ShortError(e));
                            store.SaveStep(job, item);
                            if (job.Type==WorkType.Cache || item.Step == ItemStep.Check && !Ntfs.TryFlags(item.Source, out _))
                                throw;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                cancelled = e is OperationCanceledException;
                error = cancelled ? "已取消" : Info.ShortError(e);
                foreach (var item in entries)
                    MarkInterrupted(item, error);
            }
            finally { job.Executing = false; meterTarget = null; }
            long delta = 0;
            bool measured = diskFree.Count == entries.Select(x => x.SourceVolume).Distinct(Info.CI).Count();
            foreach (var p in diskFree)
            {
                try
                {
                    var d = Ntfs.VolumeAt(p.Value.Root);
                    if (d.Id != p.Key)
                        measured = false;
                    else
                    {
                        var reading=job.Readings.Single(x=>x.Id==p.Key);
                        reading.After=d.Available;reading.Ended=d.LastSeen;
                        delta += d.Available - p.Value.Free;
                    }
                }
                catch { measured = false; }
            }
            if(destinationReading!=null)
            {
                try
                {
                    var dest=Ntfs.VolumeAt(job.Destination);
                    if(dest.Id==destinationReading.Id){destinationReading.After=dest.Available;destinationReading.Ended=dest.LastSeen;}
                }
                catch(Exception ex) when(Discovery.Recoverable(ex)){}
            }
            job.FreeChange = measured ? delta : (long?)null;
            int complete = entries.Count(i => copy?i.Step==ItemStep.Complete:i.Recycled || i.Relocated);
            bool examine = entries.Any(i => i.Step == ItemStep.Check || i.MappingPending || i.Stage != "");
            job.State = examine ? "需核对" : complete == entries.Count ? (job.Skips == 0 ? "已完成" : "部分跳过") :
                cancelled ? "已取消" : complete > 0 ? "部分完成" : entries.Any(x => x.Submitted) ? "源仍保留" : "已停止";
            string note = complete + " 项完成" + (job.Skips > 0 ? "，" + job.Skips + " 项跳过" : "") +
                (complete < entries.Count ? "，" + (entries.Count - complete) + " 项未完成" : "");
            if (error != "")
                note += "。" + error;
            else if (!copy && entries.Any(i => !i.Recycled && !i.Relocated))
                note += "。" + entries.First(i => !i.Recycled && !i.Relocated).Note;
            job.Note = note;
            job.Finished = true;
            store.SaveJob(job);
            return job;
        }

        /// <summary>重试必须重新枚举并展示新的预览。旧清单没有单独执行权限。</summary>
        public WorkPlan ReviewRetry(WorkPlan old, CancellationToken token, IProgress<ProgressInfo> progress = null)
        {
            if (old == null)
                throw new IOException("没有找到这项任务");
            if(old.Type is WorkType.Copy or WorkType.Rename or WorkType.NewFolder or WorkType.Platform)
                throw new IOException("请在文件整理中重新选择对象并预览。");
            if(!string.IsNullOrEmpty(old.PreviousMove))
            {
                var primary=store.Job(old.PreviousMove);
                if(primary?.Type!=WorkType.Move || !string.IsNullOrEmpty(primary.PreviousMove))
                    throw new IOException("原始移动记录不完整，未恢复任何清源权限。");
                return ReviewRetry(primary,token,progress);
            }
            var retry = new List<string>();
            var retained = new List<string>();
            foreach (var item in old.Items.Where(i => !i.Recycled && !i.Relocated && i.Included && !(i.LocalMove && i.Submitted)))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!Ntfs.SafeParents(item.Source, out _))
                        continue;
                    ValidateSource(item, token);
                    if (old.Type == WorkType.Move && (item.Submitted || Ntfs.TryFlags(item.Target, out _)))
                    {
                        if (!Ntfs.SafeParents(item.Target, out _))
                            continue;
                        if (Ntfs.VolumeAt(item.Target).Id != old.DestinationVolume)
                            continue;
                        VerifyCopy(item, item.Target, token, true);
                        ValidateSource(item, token, true);
                        retained.Add(item.Source);
                    }
                    else
                        retry.Add(item.Source);
                }
                catch (Exception e) when (Discovery.Recoverable(e)) { }
            }
            if (retry.Count > 0)
                return Prepare(retry, old.Type, old.Destination, old.Conflict, token, progress);
            if (retained.Count > 0)
            {
                if (old.Items.Count(i => !i.Recycled && !i.Relocated && i.Included) != retained.Count)
                    throw new IOException("尚有未确认的源或目标，原件全部保留。请逐项核对。");
                foreach (var i in old.Items.Where(i => i.Included && (i.Recycled || i.Relocated)))
                {
                    if (!Ntfs.SafeParents(i.Target, out _) || Ntfs.VolumeAt(i.Target).Id != old.DestinationVolume)
                        throw new IOException("上次目标盘已变化");
                    VerifyCopy(i, i.Target, token, true);
                }
                var follow = Prepare(retained, WorkType.Recycle, "", Conflict.Skip, token, progress);
                follow.PreviousMove = old.Id;
                follow.Fingerprint = follow.FreezeKey();
                return follow;
            }
            throw new IOException("没有可安全重试的原件。请核对源、目标和临时位置后重新选择。");
        }
    }
}
