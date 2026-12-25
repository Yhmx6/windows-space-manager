using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;

namespace SpaceManager
{
    internal sealed partial class Transfers
    {
        internal static bool CanReturn(WorkPlan original,PlanItem item)=>
            original?.Type==WorkType.Move && original.Finished && item!=null && item.Included && item.Submitted &&
            (item.Recycled || item.Relocated) && !item.MappingPending && item.Step==ItemStep.Complete &&
            item.ParentKey!="" && item.Files.Count>0 && item.Files.All(f=>!string.IsNullOrEmpty(f.NewKey) &&
                (f.Folder || !string.IsNullOrEmpty(f.Digest)));

        private static void VacantOriginal(PlanItem item)
        {
            string parent=Path.GetDirectoryName(FilePolicy.CleanInput(item.Source));
            if(!Ntfs.SafeParents(parent,out _) || Ntfs.VolumeAt(parent).Id!=item.SourceVolume ||
                Ntfs.TryTag(parent)!=item.ParentKey)throw new IOException("原上级目录已被替换、改名或离线。");
            if(Ntfs.TryFlags(item.Source,out _) || Marshal.GetLastWin32Error() is not (2 or 3))
                throw new IOException("原位置已有同名内容或暂时无法核实，不会覆盖。");
        }

        // 只从核对过的目标复制回空闲原位，保留后来的目标、合集与当前工作位置。
        internal WorkPlan PrepareReturn(string id,string source,CancellationToken token,IProgress<ProgressInfo> progress=null)
        {
            token.ThrowIfCancellationRequested();
            var original=store.Job(id);
            var item=original?.Items.SingleOrDefault(i=>Ntfs.Same(i.Source,source));
            if(!CanReturn(original,item))throw new IOException("原任务缺少完整校验信息，不能自动恢复。");
            VacantOriginal(item);
            ValidateTarget(original,item);
            if(!Info.CI.Equals(Path.GetExtension(item.Source),Path.GetExtension(item.Target)))
                throw new IOException("源与目标类型无法核实。");
            VerifyCopy(item,item.Target,token,true);
            var parent=Path.GetDirectoryName(item.Source);
            var plan=Prepare(new[]{item.Target},WorkType.Copy,parent,Conflict.Both,token,progress);
            var result=plan.Items.Single();
            if(!result.Included || plan.DestinationKey!=item.ParentKey || plan.DestinationVolume!=item.SourceVolume ||
                result.SourceVolume!=original.DestinationVolume || result.Files.Count!=item.Files.Count)
                throw new IOException(result.Note!=""?result.Note:"原位置或目标已经改变。");
            var expected=item.Files.ToDictionary(x=>x.Relative,StringComparer.Ordinal);
            foreach(var f in result.Files)
            {
                token.ThrowIfCancellationRequested();
                if(!expected.TryGetValue(f.Relative,out var old) || f.Key!=old.NewKey ||
                    f.Folder!=old.Folder || !f.Folder && (f.Size!=old.Size || Digest(f.Original(item.Target),token)!=old.Digest))
                    throw new IOException("目标在恢复前已被修改，保留当前位置。");
                if(f.Original(item.Source).Length>248)throw new IOException("原路径过长，无法安全恢复。");
            }
            VacantOriginal(item);
            result.Target=item.Source;
            result.Note="核实过的副本将复制回原位置，当前目标和合集记录不变。";
            plan.ReturnOf=id;ValidateTarget(plan,result,true);plan.Fingerprint=plan.FreezeKey();
            return plan;
        }

        internal WorkPlan RepairLocalResult(string id,CancellationToken token)
        {
            var original=store.Job(id);
            if(original?.Type!=WorkType.Move)throw new IOException("这不是移动记录。");
            foreach(var item in original.Items.Where(NeedsMappingReview))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(item.Files.Count==0 || item.Files.Any(f=>string.IsNullOrEmpty(f.NewKey) ||
                        !f.Folder && string.IsNullOrEmpty(f.Digest)))continue;
                    if(item.LocalMove && (item.SourceVolume!=original.DestinationVolume || item.Files.Any(f=>f.Key!=f.NewKey)))continue;
                    VacantOriginal(item);ValidateTarget(original,item);
                    VerifyCopy(item,item.Target,token,true);
                    if(item.LocalMove)item.Relocated=true;
                    item.Submitted=true;item.Step=ItemStep.Complete;
                    item.Note="已按原清单核实目标和身份，并补记位置。";
                    PersistLocation(original,item);
                }
                catch(Exception ex) when(Discovery.Recoverable(ex))
                {
                    item.Step=ItemStep.Check;item.Note="暂不能确认位置。"+Info.ShortError(ex);
                }
            }
            original.Finished=true;
            bool ready=original.Items.Where(x=>x.Included).All(i=>i.Step==ItemStep.Complete && !i.MappingPending);
            original.State=ready?(original.Skips>0?"部分跳过":"已完成"):"需核对";
            original.Note=ready?"所有已处理位置均已核实。":"仍有项目待核对，未修改任何文件。";
            store.SaveJob(original);
            return original;
        }
        internal static bool NeedsMappingReview(PlanItem item)=>item.Included &&
            (item.MappingPending && (item.Recycled || item.Relocated) ||
             item.LocalMove && item.Step is ItemStep.Submitting or ItemStep.Committed or ItemStep.Check);
    }
}

