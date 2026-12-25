using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class CacheReturnBin : IRecycler
        {
            private readonly SystemBin system=new SystemBin();
            internal SystemBin.IItem Item;
            internal string Allowed;
            public bool CanUse(Volume volume,long bytes,out string reason)=>system.CanUse(volume,bytes,out reason);
            public BinResult Move(string original,Func<bool> verify)
            {
                Require(Ntfs.Under(original,Root) && Ntfs.Same(original,Allowed));
                return system.Perform(original,verify,entry=>Item=entry);
            }
        }
        private static string MakeFeedFile(CacheBook book,string suffix)
        {
            Directory.CreateDirectory(book.Root);
            string file=Path.Combine(book.Root,"list_"+suffix+".dat");
            File.WriteAllText(file,"{\"versions\":[\"1.2.3\",\"1.2.4\"]}");
            File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddDays(-3));
            return file;
        }

        private static void CacheReturnTests()
        {
            foreach(string scenario in new[]{"成功","新文件","最后一刻冲突"})
            Case("A12r • 实际系统回收与重启后恢复 · "+scenario,()=>
            {
                var book=new CacheBook(Dir("恢复清单-"+scenario),false);
                string source=MakeFeedFile(book,"sample");
                var content=File.ReadAllBytes(source);
                var identity=Ntfs.TryTag(source);
                string dir=Dir("恢复库-"+scenario);
                var bin=new CacheReturnBin{Allowed=source};
                string jobId="";
                try
                {
                    using(var db=new Store(dir))
                    {
                        var worker=new Transfers(db,new FilePolicy(new Snapshot(),dir,book),bin);
                        var list=CleanupCheck.Run(book,worker,default);
                        Require(list.Groups.Count==1,string.Join(" / ",list.Notices.Select(x=>x.Reason)));
                        var group=list.Groups.Single();group.Mark=true;
                        var job=worker.CheckSelected(group.Freeze(),default);
                        jobId=job.Id;
                        worker.Execute(job,default);
                        Require(job.Items[0].Recycled && !File.Exists(source),job.Note);
                        Require(Transfers.CanRestore(job),"缺少系统回收对象");
                        Require(job.Readings.Count==1 && job.SentAllocated>0);
                    }
                    using var reopened=new Store(dir);
                    var next=new Transfers(reopened,new FilePolicy(new Snapshot(),dir,book),bin);
                    if(scenario=="新文件")File.WriteAllText(source,"新内容");
                    if(scenario=="最后一刻冲突")
                        next.Checkpoint=(phase,item)=>{if(phase=="restore-before-commit")File.WriteAllText(source,"新内容");};
                    var restored=next.RestoreCached(jobId,default);
                    Console.WriteLine("RETURN "+scenario+" "+restored.Status+" "+restored.Note);
                    if(scenario!="成功")
                    {
                        Require(!restored.Items[0].Restored && File.Exists(source) && File.ReadAllText(source)=="新内容");
                        Require(Ntfs.Under(source,Root));File.Move(source,source+".new");
                        next.Checkpoint=null;
                        restored=next.RestoreCached(jobId,default);
                    }
                    Require(restored.Items[0].Restored,restored.Note);
                    Require(!Transfers.CanRestore(restored) && File.Exists(source) && identity==Ntfs.TryTag(source));
                    Require(content.SequenceEqual(File.ReadAllBytes(source)));
                    Eq(restored.Items[0].Stage,"");Eq(reopened.Job(jobId).State,"已恢复");
                }
                finally
                {
                    if(bin.Item!=null && Ntfs.TryTag(source)!=identity)
                    {
                        try{BringBack(bin.Item,Dir("手动回退"),"WSM-QA-"+Guid.NewGuid().ToString("N")+".dat");}
                        catch{Console.WriteLine("独立恢复样本保留在系统回收站或受控暂存位置。");}
                    }
                }
            });
        }
    }
}
