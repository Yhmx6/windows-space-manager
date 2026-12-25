using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static int ReturnChild(string id,string job)
        {
            if(!Guid.TryParseExact(id,"N",out _) || !Guid.TryParseExact(job,"N",out _))return 6;
            string root=Path.Combine(Environment.CurrentDirectory,"qa-samples","空间 测试 "+id);
            if(!Ntfs.SafeParents(root,out _) || !File.Exists(Path.Combine(root,"only-"+id+".txt")))return 5;
            string state=Path.Combine(root,"中断恢复库");
            if(!Ntfs.SafeParents(state,out _))return 4;
            using var db=new Store(state);
            var original=db.Job(job);
            var rules=new CacheBook(Path.Combine(root,"仅恢复样本"),false);
            if(original?.Items.Count!=1 || original.RuleId!=CacheBook.Rule ||
                !Ntfs.Under(original.Items[0].Source,rules.Root) || !Transfers.CanRestore(original))return 3;
            var worker=new Transfers(db,new FilePolicy(new Snapshot(),state,rules),new NoBin());
            worker.Checkpoint=(phase,item)=>{if(phase=="restore-staged") Environment.Exit(73);};
            worker.RestoreCached(job,default);
            return 7;
        }
        private sealed class TrustedSampleBin : IRecycler
        {
            internal readonly HashSet<string> Allowed=new HashSet<string>(Info.CI);
            private readonly SystemBin shell=new SystemBin();
            public bool CanUse(Volume volume,long amount,out string why)=>shell.CanUse(volume,amount,out why);
            public BinResult Move(string path,Func<bool> validate)
            {
                Require(Ntfs.Under(path,Root) && Allowed.Contains(path),"拒绝操作自建样本之外的对象");
                return shell.Move(path,validate);
            }
        }
        private static void CacheFlow()
        {
            Case("A12e • 恢复暂存后中断，重新打开只读检查，用户明确重试后复原",()=>
            {
                var rules=new CacheBook(Dir("仅恢复样本"),false);
                string state=Dir("中断恢复库");
                string original=MakeFeedFile(rules,"resume");
                var content=File.ReadAllBytes(original);
                File.WriteAllText(Path.Combine(Root,"only-"+RunId+".txt"),RunId);
                string id;
                using(var store=new Store(state))
                {
                    var bin=new TrustedSampleBin();bin.Allowed.Add(original);
                    var engine=new Transfers(store,new FilePolicy(new Snapshot(),state,rules),bin);
                    var job=Preview(engine,original,WorkType.Cache);
                    engine.Execute(job,default);id=job.Id;
                    Require(job.Items.Single().Recycled && Transfers.CanRestore(job));
                }
                using(var child=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    "cache-return-abort "+RunId+" "+id)
                {
                    CreateNoWindow=true,UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden,
                    WorkingDirectory=Environment.CurrentDirectory
                }))
                {
                    Require(child.WaitForExit(30000));Eq(child.ExitCode,73);
                }
                using var reopened=new Store(state);
                var plan=reopened.Job(id);
                var item=plan.Items.Single();
                Require(!plan.Finished && item.Returning && !File.Exists(original) && Ntfs.Under(item.Stage,Root));
                Require(File.ReadAllBytes(Path.Combine(item.Stage,"payload")).SequenceEqual(content));
                Require(!plan.Prepared && Transfers.CanRestore(plan));
                string mapped=Path.Combine(Root,"仅恢复样本");
                var idx=new FileIndex(reopened);var vol=Ntfs.VolumeAt(mapped);
                var copyCheck=idx.Update(new Snapshot{Volumes={vol}},vol.Id,reopened.Preferences(),default,full:true,testRoot:mapped);
                Eq(copyCheck.Drive(vol.Id).Measured,0L);
                var evidence=idx.VerifySpace(copyCheck.Drive(vol.Id),new PackageCatalog(),default,false);
                Eq(evidence.ProtectedFiles,1);
                Eq(evidence.ProtectedBytes,Ntfs.Fact(Path.Combine(item.Stage,"payload")).Allocated);
                Require(File.Exists(Path.Combine(item.Stage,"payload")));
                var verify=Transfers.InspectRecord(plan,default);
                Require(!File.Exists(original) && verify.Items.Single().Review.Contains("恢复暂存内容与原清单一致"));
                var next=new Transfers(reopened,new FilePolicy(new Snapshot(),state,rules),new NoBin());
                var restored=next.RestoreCached(id,default);
                Eq(restored.State,"已恢复");Require(content.SequenceEqual(File.ReadAllBytes(original)));
                Require(!Directory.Exists(item.Stage));Eq(reopened.Integrity(),"ok");
                Require(Transfers.InspectRecord(restored,default).Items.Single().Review.Contains("已恢复的原件与清单一致"));
            });

        }
    }
}
