using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SpaceManager
{
    internal sealed partial class Transfers
    {
        private static void BuildForecast(WorkPlan plan,Dictionary<string,Volume> sources,long cluster)
        {
            var entries=plan.Items.Where(i=>i.Included).ToList();
            long groups=entries.Where(x=>x.Subfolder!="").Select(x=>x.Subfolder).Distinct(Info.CI).LongCount();
            long bytes=checked(entries.Sum(x=>x.Projected)+groups*cluster);
            plan.Required=bytes==0?0:checked(bytes+1048576L);
            var dest=new SpaceForecast{Id=plan.DestinationVolume,Name=Ntfs.Root(plan.Destination).TrimEnd('\\'),
                Target=true,Before=plan.Available,CopyBytes=bytes,Peak=plan.Required};
            plan.Forecast.Add(dest);
            foreach(var group in entries.GroupBy(x=>x.SourceVolume,Info.CI))
            {
                var v=sources[group.Key];
                var source=dest;
                if(dest.Id!=v.Id)
                {
                    source=new SpaceForecast{Id=v.Id,Name=v.Name,Before=v.Available};
                    plan.Forecast.Add(source);
                }
                source.Source=true;
                // 系统回收站仍可占用源盘，不能提前把回收量当成已释放。
                if(plan.Type==WorkType.Move)source.Recycle=group.Where(x=>!x.LocalMove).Sum(x=>x.Allocated);
            }
        }

        private static string TargetParent(WorkPlan job,PlanItem item)=>string.IsNullOrEmpty(item.Subfolder)?
            job.Destination:item.Subfolder;
        private static string ParentIdentity(WorkPlan job,PlanItem item)=>string.IsNullOrEmpty(item.Subfolder)?
            job.DestinationKey:item.SubfolderKey;
        private void ValidateTarget(WorkPlan job,PlanItem item,bool planned=false)
        {
            DestinationValid(job);
            string parent=TargetParent(job,item);
            if(!Ntfs.Same(Path.GetDirectoryName(FilePolicy.CleanInput(item.Target)),parent) ||
                !Ntfs.Under(item.Target,job.Destination) || !string.IsNullOrEmpty(policy.ProtectedReason(item.Target,true)))
                throw new IOException("目标目录越界或属于受保护位置。");
            if(string.IsNullOrEmpty(item.Subfolder))return;
            if(!Ntfs.Same(Path.GetDirectoryName(parent),job.Destination))throw new IOException("来源子目录不在选定的目标中。");
            if(planned)
            {
                if(Ntfs.TryFlags(parent,out _) || Marshal.GetLastWin32Error() is not (2 or 3))
                    throw new IOException("拟创建的来源子目录已被占用或不可访问，未合并。");
                return;
            }
            policy.Guard(parent,true);
            if(item.SubfolderKey=="" || Ntfs.Fact(parent).TagKey!=item.SubfolderKey)
                throw new IOException("来源子目录身份发生了变化。");
        }
        private void CreateSourceFolders(WorkPlan plan,IEnumerable<PlanItem> entries,CancellationToken token)
        {
            foreach(var group in entries.Where(i=>i.Subfolder!="").GroupBy(i=>i.Subfolder,Info.CI))
            {
                token.ThrowIfCancellationRequested();
                var first=group.First();
                ValidateTarget(plan,first,true);
                using var locked=Ntfs.Open(plan.Destination,Ntfs.ReadAttributes|4,Ntfs.ShareRead|Ntfs.ShareWrite);
                if(Ntfs.Fact(locked,plan.Destination).TagKey!=plan.DestinationKey || !Ntfs.Same(Ntfs.FinalName(locked),plan.Destination))
                    throw new IOException("创建前目标目录已改变。");
                NewFolder(group.Key);
                var identity=Ntfs.Fact(group.Key);
                if(!identity.Folder || !Ntfs.SafeParents(group.Key,out _))throw new IOException("无法核实新建的来源子目录。");
                foreach(var member in group)
                {
                    member.SubfolderKey=identity.TagKey;
                    ValidateTarget(plan,member);
                    store.SaveStep(plan,member);
                }
            }
        }

        private static void SealLocal(PlanItem item,CancellationToken ct,Action<int> progress)
        {
            foreach(var file in item.Files)
            {
                ct.ThrowIfCancellationRequested();
                file.NewKey=file.Key;
                if(!file.Folder)file.Digest=Digest(file.Original(item.Source),ct,progress);
            }
            ValidateSource(item,ct);
        }
        // 同盘只改目录项，不先复制或回收。按句柄重命名，禁止替换既有目标。
        private void Relocate(WorkPlan job,PlanItem item,CancellationToken ct)
        {
            if(job.Type!=WorkType.Move || !item.LocalMove || item.SourceVolume!=job.DestinationVolume)
                throw new IOException("同盘移动的卷身份不一致。");
            Checkpoint?.Invoke("before-local",item);
            ct.ThrowIfCancellationRequested();
            ValidateTarget(job,item);
            ConfirmBeforeSend(job,item,ct);
            ValidateSource(item,ct,true);
            var parent=TargetParent(job,item);
            using var target=Ntfs.Open(parent,Ntfs.ReadAttributes|2|4,Ntfs.ShareRead|Ntfs.ShareWrite);
            if(Ntfs.Fact(target,parent).TagKey!=ParentIdentity(job,item) || !Ntfs.Same(Ntfs.FinalName(target),parent) ||
                Ntfs.TryFlags(item.Target,out _) || Marshal.GetLastWin32Error() is not (2 or 3))
                throw new IOException("目标目录变化或遇到重名，未覆盖。");
            item.Step=ItemStep.Submitting;store.SaveStep(job,item);
            byte[] path=Encoding.Unicode.GetBytes(item.Target);
            int offset=IntPtr.Size*2;
            var info=new byte[offset+4+path.Length+2+IntPtr.Size];
            Buffer.BlockCopy(BitConverter.GetBytes(path.Length),0,info,offset,4);
            Buffer.BlockCopy(path,0,info,offset+4,path.Length);
            using(var h=Ntfs.Open(item.Source,Ntfs.ReadAttributes|0x10000,Ntfs.ShareRead))
            {
                var fact=Ntfs.Fact(h,item.Source);
                if(!SourceMatches(item.Files[0],fact) || !Ntfs.Same(Ntfs.FinalName(h),item.Source) ||
                    !Ntfs.SafeParents(item.Source,out _) || Ntfs.TryTag(Path.GetDirectoryName(item.Source))!=item.ParentKey)
                    throw new IOException("原件或上级目录已变化。");
                ct.ThrowIfCancellationRequested();
                if(!RenameHandle(h,3,info,(uint)info.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
                item.Submitted=true;item.Step=ItemStep.Committed;
                if(!Ntfs.Same(Ntfs.FinalName(h),item.Target) || Ntfs.Fact(h,item.Target).TagKey!=fact.TagKey)
                    throw new IOException("同盘移动后的文件身份需要核对。");
            }
            Checkpoint?.Invoke("local-renamed",item);
            ValidateTarget(job,item);
            // 一旦更名成功，先查验新位置。取消只阻止后续目标，不能让已提交项目丢失记录。
            VerifyCopy(item,item.Target,CancellationToken.None,true);
            item.Relocated=true;item.Step=ItemStep.Complete;
            item.Note="已在同一磁盘内移动，文件身份不变。";
            PersistLocation(job,item);
        }
        private void PersistLocation(WorkPlan job,PlanItem item)
        {
            item.MappingPending=true;
            store.SaveStep(job,item);
            try
            {
                store.FinishMapping(item,job.DestinationVolume);
                item.MappingPending=false;
            }
            catch(Exception e) when(e is Microsoft.Data.Sqlite.SqliteException || Discovery.Recoverable(e))
            {
                item.Step=ItemStep.Check;
                item.Note+=" 文件已到达目标，本机记录待核对。"+Info.ShortError(e);
            }
            store.SaveStep(job,item);
        }
    }
}
