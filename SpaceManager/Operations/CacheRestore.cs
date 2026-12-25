using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace SpaceManager
{
    // 仅保护 Windows 本次返回的回收对象标识。绑定用户、操作、来源、规则与成员摘要，
    // 防止把已修改的历史正文或其他批次的标识解释为新的恢复目标。
    internal static class RecoveryToken
    {
        private static byte[] Context(WorkPlan job,PlanItem item)
        {
            string binding=Info.Json(new {version="cache-return-v1",job.Id,job.Type,job.RuleId,job.RuleVersion,job.FormatStamp,
                item.SourceVolume,item.Source,item.ParentKey,item.Count,item.Allocated,item.Length,
                files=item.Files.Select(f=>new{f.Key,f.Folder,f.Relative,f.Size,f.Created,f.Digest}).ToArray()});
            using var sha=SHA256.Create();
            return sha.ComputeHash(Encoding.UTF8.GetBytes(binding));
        }
        internal static string Protect(WorkPlan job,PlanItem item,byte[] key)
        {
            try
            {
                return Convert.ToBase64String(ProtectedData.Protect(key,Context(job,item),DataProtectionScope.CurrentUser));
            }
            catch(CryptographicException){return "";}
        }
        internal static byte[] Open(WorkPlan job,PlanItem item)
        {
            try
            {
                if(string.IsNullOrEmpty(item.RecycleToken) || item.RecycleToken.Length>131072)
                    throw new IOException("没有本账户可用的恢复标识，请打开系统回收站。");
                return ProtectedData.Unprotect(Convert.FromBase64String(item.RecycleToken),Context(job,item),DataProtectionScope.CurrentUser);
            }
            catch(Exception ex) when(ex is CryptographicException or FormatException)
            { throw new IOException("无法核实此账户的原始清单和回收对象，请手动核对系统回收站。"); }
        }
    }

    internal sealed partial class Transfers
    {
        internal static bool CanRestore(WorkPlan job) => job?.Type==WorkType.Cache && job.Items!=null &&
            job.Items.Any(i=>i.Recycled && !i.Restored && !string.IsNullOrEmpty(i.RecycleToken) &&
                (string.IsNullOrEmpty(i.Stage) || i.Returning));

        private void CheckVacant(WorkPlan job,PlanItem item)
        {
            var rule=CleanupRule.Get(job.RuleId);
            if(job.Type!=WorkType.Cache || rule==null || rule.Version!=job.RuleVersion ||
                !policy.Cache.InScope(item.Source,job.RuleId) || FilePolicy.ShaderData(item.Source) ||
                policy.Cache.VersionStamp(job.RuleId)!=job.FormatStamp)
                throw new IOException("原规则或产品状态已变化，请手动核对系统回收站。");
            string target=FilePolicy.CleanInput(item.Source);
            var parent=Path.GetDirectoryName(target);
            if(string.IsNullOrEmpty(item.ParentKey) || !Ntfs.SafeParents(parent,out _) ||
                Ntfs.VolumeAt(parent).Id!=item.SourceVolume || Ntfs.TryTag(parent)!=item.ParentKey)
                throw new IOException("原卷或上级目录已变化，不在其他位置恢复。");
            var browser=policy.Cache.Browser(job.RuleId);
            if(browser!=null && !browser.ProfileReady(item.Source,out _))
                throw new IOException("原浏览器配置不再有效。");
            if(Ntfs.TryFlags(target,out _) || Marshal.GetLastWin32Error()!=2)
                throw new IOException("原位置已有项目或无法安全核实，不覆盖新内容。");
        }

        private static void CheckReturnPayload(PlanItem item,string path,CancellationToken token,bool content)
        {
            if(!Ntfs.SafeParents(path,out _) || Ntfs.VolumeAt(path).Id!=item.SourceVolume)
                throw new IOException("恢复来源已改变或非本卷。");
            var expected=item.Files.ToDictionary(f=>f.Relative,StringComparer.Ordinal);
            int count=1;
            foreach(var row in item.Files)
            {
                token.ThrowIfCancellationRequested();
                string full=row.Original(path);
                if(!Ntfs.SafeParents(full,out _))throw new IOException("恢复范围包含间接位置。");
                using var h=Ntfs.Open(full,Ntfs.ReadAttributes,Ntfs.ShareRead);
                var fact=Ntfs.Fact(h,full);
                if(fact.TagKey!=row.Key || row.Folder!=fact.Folder || !Ntfs.Same(Ntfs.FinalName(h),full) ||
                    Ntfs.OtherStreams(full) || (!fact.Folder && (fact.Links!=1 || fact.Size!=row.Size)))
                    throw new IOException("回收对象的身份、属性或成员长度不一致。");
                if(fact.Folder)
                {
                    foreach(var child in Ntfs.Enumerate(full))
                    {
                        token.ThrowIfCancellationRequested();
                        if(child.Indirect || !expected.ContainsKey(child.Path.Substring(path.Length+1)))
                            throw new IOException("回收内容出现额外成员。");
                        count++;
                    }
                }
                else if(content && (string.IsNullOrEmpty(row.Digest) || Digest(full,token)!=row.Digest))
                    throw new IOException("回收对象与原件内容不一致。");
            }
            if(count!=item.Files.Count)throw new IOException("回收对象缺少清单成员。");
        }

        private void ReturnItem(WorkPlan job,PlanItem item,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            byte[] receipt=RecoveryToken.Open(job,item);
            CheckVacant(job,item);
            string parent=Path.GetDirectoryName(item.Source);
            using var parentHandle=Ntfs.Open(parent,Ntfs.ReadAttributes,Ntfs.ShareRead|Ntfs.ShareWrite);
            if (Ntfs.Fact(parentHandle,parent).TagKey!=item.ParentKey || !Ntfs.Same(Ntfs.FinalName(parentHandle),parent))
                throw new IOException("恢复目标父目录已被替换。");
            if(item.Stage=="")
            {
                item.Stage=Path.Combine(parent,".WSM-"+Guid.NewGuid().ToString("N")+".part");
                item.Returning=true;
                store.SaveStep(job,item);
                NewFolder(item.Stage);
                item.StageKey=Ntfs.Fact(item.Stage).TagKey;
                store.SaveStep(job,item);
            }
            if(!item.Returning || !Ntfs.Same(parent,Path.GetDirectoryName(item.Stage)))throw new IOException("临时位置需人工核查。");
            RequireStage(item);
            string payload=StageData(item);
            using(var hold=Ntfs.Open(item.Stage,Ntfs.ReadAttributes,Ntfs.ShareRead|Ntfs.ShareWrite))
            {
                if(Ntfs.Fact(hold,item.Stage).TagKey!=item.StageKey)throw new IOException("恢复暂存目录已被替换。");
                if(!Ntfs.TryFlags(payload,out _))
                {
                    bool first=true;
                    SystemBin.RestoreObject(receipt,item.SourceVolume,item.Stage,path=>
                    {
                        token.ThrowIfCancellationRequested();
                        RequireStage(item);
                        CheckVacant(job,item);
                        if(Ntfs.Enumerate(item.Stage).Any())return false;
                        CheckReturnPayload(item,path,token,first);
                        first=false;
                        return true;
                    });
                    store.SaveStep(job,item);
                    Checkpoint?.Invoke("restore-staged",item);
                }
                CheckReturnPayload(item,payload,token,true);
                token.ThrowIfCancellationRequested();
                Checkpoint?.Invoke("restore-before-commit",item);
                RequireStage(item);
                CheckVacant(job,item);
                // 最终改名固定为同卷 WRITE_THROUGH。没有 REPLACE_EXISTING，不会覆盖后来出现的文件。
                if(!MoveFileExW(Ntfs.Extended(payload),Ntfs.Extended(item.Source),8))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CheckReturnPayload(item,item.Source,CancellationToken.None,true);
            }
            item.Restored=true;item.Returning=false;
            item.RecycleToken="";
            item.RestoreNote="已恢复到原位置并校验内容。";
            if(!TryRemoveOwnStage(item,false))item.RestoreNote+="空暂存位置需核对。";
            store.SaveStep(job,item);
        }
        internal WorkPlan RestoreCached(string id,CancellationToken token,IProgress<ProgressInfo> progress=null)
        {
            var job=store.Job(id);
            if(!CanRestore(job))throw new IOException("没有可以复核的缓存回收对象。");
            var pending=job.Items.Where(i=>i.Recycled && !i.Restored && !string.IsNullOrEmpty(i.RecycleToken) &&
                (i.Stage=="" || i.Returning)).ToArray();
            int done=0;
            string error="";
            job.State="正在恢复";job.Finished=false;
            store.SaveJob(job);
            foreach(var item in pending)
            {
                try
                {
                    progress?.Report(new ProgressInfo{Stage="核对回收对象与原位置",Detail=item.Name,Caption=(done+1)+" / "+pending.Length});
                    ReturnItem(job,item,token);
                    done++;
                }
                catch(Exception ex) when(Discovery.Recoverable(ex) || ex is OperationCanceledException)
                {
                    error=ex is OperationCanceledException?"已取消恢复":Info.ShortError(ex);
                    item.RestoreNote=error;
                    if(item.Returning && item.Stage!="" && item.StageKey!="" && TryRemoveOwnStage(item,false))item.Returning=false;
                    store.SaveStep(job,item);
                    break;
                }
            }
            job.Finished=true;
            bool all=job.Items.Where(i=>i.Recycled).All(i=>i.Restored);
            job.State=job.Items.Any(i=>i.Stage!="")?"需核对":all?"已恢复":done>0?"部分恢复":"恢复已停止";
            job.Note="本次恢复 "+done+" 项。"+error+(all?"":" 未确认的项目请在原位置、暂存位置或系统回收站核对。");
            store.SaveJob(job);
            return job;
        }
    }
}
