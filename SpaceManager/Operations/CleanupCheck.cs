using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SpaceManager
{
    internal enum CleanupState { NotChecked, Checking, Ready, Partial, Blocked, Empty, Cancelled, Invalid }

    internal sealed class SkipNotice
    {
        internal string Product="", Location="", Reason="";
        internal int Count;
        internal string Label => Product+(Location!=""?" · "+Location:"")+(Count>1?"  × "+Count.ToString("N0"):"");
    }

    internal sealed class CleanupGroup : INotifyPropertyChanged
    {
        internal readonly WorkPlan Preview;
        internal readonly CleanupRule Rule;
        internal readonly PlanItem[] Members;
        internal readonly HashSet<PlanItem> Selection=new HashSet<PlanItem>();
        public string Title => Rule.Name;
        public string SelectLabel => "选择 "+Title+" "+Location;
        public string DetailsLabel => "查看清单 "+Title+" "+Location;
        public string Symbol => Rule.Id;
        public string Location { get; }
        public string Scope => Location+"  ·  "+FileCount.ToString("N0")+" 个文件";
        public long FileCount => Members.Sum(i=>(long)i.Count);
        public long Allocated => Members.Sum(i=>i.Allocated);
        public long SelectedBytes => Selection.Sum(i=>i.Allocated);
        public long Required => Selection.Count==0?0:checked(Selection.Max(i=>i.Projected)+1048576L);
        public string SizeText => Info.Bytes(Allocated,2);
        public string Exclusions => Rule.Kept;
        public string Effect => Rule.Effect;
        public string Impact => Rule.Effect+Rule.Kept+"。";
        public string Caption => Selection.Count==0 ? "未选择" : Selection.Count==Members.Length ? "已选整组" :
            "已选 "+Selection.Count+" / "+Members.Length+" 项";
        public bool? Mark
        {
            get => Selection.Count==0 ? false : Selection.Count==Members.Length ? true : (bool?)null;
            set
            {
                Selection.Clear();
                if(value==true) Selection.UnionWith(Members);
                Notify();
            }
        }
        public event PropertyChangedEventHandler PropertyChanged;
        internal event Action SelectionChanged;
        internal CleanupGroup(WorkPlan plan,IEnumerable<PlanItem> members,string location)
        {
            Preview=plan;
            Members=members.ToArray();
            Rule=CleanupRule.Get(plan.RuleId)??throw new InvalidDataException("没有对应的内置规则。");
            Location=location;
        }
        internal void MarkOne(PlanItem item,bool selected)
        {
            if(!Members.Contains(item))throw new IOException("项目不在已核验的范围内。");
            if(selected)Selection.Add(item);else Selection.Remove(item);
            Notify();
        }
        private void Notify()
        {
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Mark)));
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Caption)));
            SelectionChanged?.Invoke();
        }
        // 只复制预检时已经通过、且确实在用户选择内的不可分割项目。新出现的路径没有进入清单的途径。
        internal WorkPlan Freeze()
        {
            var known=new HashSet<PlanItem>(Preview.Items);
            if(!Preview.Prepared || Preview.Fingerprint!=Preview.FreezeKey() || Preview.Type!=WorkType.Cache ||
                Selection.Count==0 || !Selection.IsSubsetOf(Members) ||
                !Selection.All(i=>known.Contains(i) && i.Step==ItemStep.Ready && i.Files.Count!=0))
                throw new IOException("本组预检已失效，请重新检查。");
            var result=new WorkPlan
            {
                Type=WorkType.Cache,RuleId=Rule.Id,RuleVersion=Rule.Version,FormatStamp=Preview.FormatStamp,
                Available=Preview.Available,Required=Required,
                Items=Members.Where(Selection.Contains).Select(i=>Info.Read<PlanItem>(Info.Json(i))).ToList()
            };
            result.Fingerprint=result.FreezeKey();
            // 还须由 Transfers 做一次独立复核才具有执行资格。
            return result;
        }
    }

    internal sealed class CleanupCheck
    {
        internal readonly List<CleanupGroup> Groups=new List<CleanupGroup>();
        internal readonly List<SkipNotice> Notices=new List<SkipNotice>();
        private readonly HashSet<string> charged=new HashSet<string>(Info.CI);
        internal long CompletedAt;
        internal int Evaluated, Duplicates;
        internal bool Invalidated;
        internal long Total => Groups.Sum(g=>g.Allocated);
        internal CleanupState State => Invalidated?CleanupState.Invalid:CompletedAt==0?CleanupState.NotChecked:
            Groups.Count>0?(Notices.Count>0?CleanupState.Partial:CleanupState.Ready):
            Notices.Count>0?CleanupState.Blocked:CleanupState.Empty;

        internal void Skip(CleanupRule rule,string location,string why,int count=1)
        {
            if(string.IsNullOrWhiteSpace(why))why="未取得完整的处理依据";
            var record=Notices.FirstOrDefault(x=>x.Product==rule.Name && x.Location==location && x.Reason==why);
            if(record==null)
            {
                record=new SkipNotice{Product=rule.Name,Location=location,Reason=why};
                Notices.Add(record);
            }
            record.Count+=count;
        }
        internal void Accept(WorkPlan candidate,string label)
        {
            var rule=CleanupRule.Get(candidate.RuleId);
            if(rule==null || candidate.Type!=WorkType.Cache || !candidate.Prepared || candidate.Fingerprint!=candidate.FreezeKey() ||
                rule.Version!=candidate.RuleVersion || string.IsNullOrEmpty(candidate.FormatStamp))
                throw new InvalidDataException("无法确认本次预检和规则版本。");
            var approved=new List<PlanItem>();
            foreach(var item in candidate.Items)
            {
                if(item.Step!=ItemStep.Ready || item.Files.Count==0 || item.Allocated<=0)
                {Skip(rule,label,item.Step==ItemStep.Skipped?item.Note:"无可核实的实际占用");continue;}
                var keys=new HashSet<string>(Info.CI);
                if(item.Files.Any(f=>string.IsNullOrEmpty(f.Key) || !keys.Add(item.SourceVolume+"|"+f.Key)) || keys.Overlaps(charged))
                {
                    Duplicates++;
                    Skip(rule,label,"同一实体已计入其他组，未重复选择");continue;
                }
                charged.UnionWith(keys);
                approved.Add(item);
            }
            if(approved.Count>0)Groups.Add(new CleanupGroup(candidate,approved,label));
        }

        private static bool Missing(string root)
        {
            // 逐级检查普通目录。发现重解析点后立即停止，避免用路径存在性探测触发远程读取。
            if(!Ntfs.IsDrivePath(root) || !Ntfs.LocalDrive(root))return false;
            string current=Ntfs.Root(root);
            foreach(string name in root.Substring(3).Split('\\'))
            {
                current=Ntfs.Combine(current,name);
                if(!Ntfs.TryFlags(current,out uint flags))return Marshal.GetLastWin32Error() is 2 or 3;
                if(Ntfs.Indirect(flags))return false;
            }
            return false;
        }
        internal static CleanupCheck Run(CacheBook book,Transfers engine,CancellationToken cancel,Action<string> report=null)
        {
            var result=new CleanupCheck();
            foreach(var rule in CleanupRule.All)
            {
                cancel.ThrowIfCancellationRequested();
                result.Evaluated++;
                report?.Invoke("正在核对 "+rule.Name);
                try
                {
                    if(rule.Id==CacheBook.Rule) result.NuGet(book,engine,rule,cancel);
                    else result.Browser(book,engine,rule,cancel);
                }
                catch(Exception ex) when(Discovery.Recoverable(ex))
                {result.Skip(rule,"",Info.ShortError(ex));}
            }
            cancel.ThrowIfCancellationRequested();
            result.CompletedAt=DateTime.UtcNow.Ticks;
            return result;
        }
        private void Browser(CacheBook book,Transfers engine,CleanupRule rule,CancellationToken token)
        {
            var browser=book.Browser(rule.Id);
            if(browser==null || Missing(browser.Location))return;
            if(!Ntfs.SafeParents(browser.Location,out var reason)){Skip(rule,"",reason);return;}
            if(!browser.Ready(out reason)){Skip(rule,"",reason);return;}
            foreach(var f in Ntfs.Enumerate(browser.Location))
            {
                token.ThrowIfCancellationRequested();
                string name=Path.GetFileName(f.Path);
                string folder=Path.Combine(f.Path,@"Cache\Cache_Data");
                if(!browser.Matches(folder))continue;
                string label=char.ToUpperInvariant(f.Path[0])+" 盘  ·  "+(name=="Default"?"默认配置":name);
                if(!f.Directory || f.Indirect){Skip(rule,label,"配置位置是链接、占位或非常规目录");continue;}
                if(Missing(folder))continue;
                try { Submit(engine,rule,new[]{folder},label,token); }
                catch(Exception ex) when(Discovery.Recoverable(ex)){Skip(rule,label,Info.ShortError(ex));}
            }
        }
        private void NuGet(CacheBook book,Transfers engine,CleanupRule rule,CancellationToken token)
        {
            if(!book.PublicFeedReady(out var reason)){Skip(rule,"",reason);return;}
            if(Missing(book.Root))return;
            if(!Ntfs.SafeParents(book.Root,out reason)){Skip(rule,"",reason);return;}
            var input=new List<string>();
            foreach(var file in Ntfs.Enumerate(book.Root))
            {
                token.ThrowIfCancellationRequested();
                if(file.Directory || file.Indirect || !book.InScope(file.Path,rule.Id))
                {Skip(rule,"","非支持的直系缓存文件或特殊路径");continue;}
                if(input.Count>=10000){Skip(rule,"","本次已达一万项清单上限，额外文件保留");continue;}
                input.Add(file.Path);
            }
            if(input.Count>0)Submit(engine,rule,input,char.ToUpperInvariant(book.Root[0])+" 盘  ·  官方公共源",token);
        }
        private void Submit(Transfers engine,CleanupRule rule,IEnumerable<string> paths,string label,CancellationToken token)
        {
            var plan=engine.Prepare(paths,WorkType.Cache,"",Conflict.Skip,token);
            if(plan.RuleId!=rule.Id){Skip(rule,label,"产品与预检规则不匹配");return;}
            if(plan.JobCount==0)
            {
                foreach(var i in plan.Items)Skip(rule,label,i.Note);
                return;
            }
            Accept(plan,label);
        }
    }

    internal sealed partial class Transfers
    {
        internal WorkPlan CheckSelected(WorkPlan plan,CancellationToken token)
        {
            if(plan==null || plan.Type!=WorkType.Cache || plan.Prepared || plan.Executing || plan.Finished ||
                plan.JobCount==0 || plan.JobCount!=plan.Items.Count || CleanupRule.Get(plan.RuleId)==null || plan.Fingerprint!=plan.FreezeKey())
                throw new IOException("没有待核对的清理组。");
            var review=plan.RuleId==CacheBook.Rule && plan.Items.Count>1
                ? new CacheBook.FeedReview(policy.Cache) : null;
            var seen=new HashSet<string>(Info.CI);
            foreach(var item in plan.Items)
            {
                token.ThrowIfCancellationRequested();
                if(item.Step!=ItemStep.Ready || item.Submitted || item.Recycled || item.Files.Count==0 ||
                    item.Files.Any(f=>!seen.Add(item.SourceVolume+"|"+f.Key)))throw new IOException("预检清单有变化或重复项。");
                ConfirmBeforeSend(plan,item,token,review);
                VerifyRoom(item.Source,item.SourceVolume,RequiredSpace(item));
            }
            foreach(var volume in plan.Items.GroupBy(x=>x.SourceVolume))
            {
                var d=Ntfs.VolumeAt(volume.First().Source);
                if(!recycle.CanUse(d,volume.Sum(i=>i.Length),out var why))throw new IOException(why);
                plan.Available=AvailableForCopy(d);
            }
            plan.Required=plan.Items.Max(RequiredSpace);
            plan.Fingerprint=plan.FreezeKey();
            token.ThrowIfCancellationRequested();
            if(review!=null && !review.Ready(policy.Cache,out var whyNow,true))throw new IOException(whyNow);
            plan.Prepared=true;
            return plan;
        }
    }
}
