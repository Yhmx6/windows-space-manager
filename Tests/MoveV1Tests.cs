using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static CatalogEntry TestItem(string path)
        {
            var v=Ntfs.VolumeAt(path);var f=Ntfs.Fact(path);
            return new CatalogEntry{Volume=v.Id,Key=f.TagKey,Path=path,Kind=f.Folder?Kind.Project:Kind.Docs,Folder=f.Folder,
                Bytes=f.Allocated,Logical=f.Size,Changed=f.Changed,Flags=f.Flags};
        }
        private static void OrdinaryMoves()
        {
            using var store=new Store(Dir("跨盘确认库"));
            var origin=Dir("来源");
            var one=MakeFolder(origin,"第一组");var two=MakeFolder(origin,"第二组");
            var dest=Dir("同盘目标");
            var bin=new IsolatedRecycle();
            var engine=new Transfers(store,new FilePolicy(new Snapshot(),store.DirectoryPath),bin);
            string set=store.NameCollection("跨盘核对");
            WorkPlan Build(WorkType type,string to,Conflict mode,params string[] paths)=>engine.Prepare(paths,type,to,mode,default);
            Case("MIG01 • 同盘移动保留实体身份，标签、合集和人工关系跟随，空间不按复制扣除",()=>{
                var text=Blob(one,"清单.txt",5120);
                var dir=MakeFolder(two,"素材");var image=Blob(dir,"海报.jpg",20480);
                var a=TestItem(text);var b=TestItem(image);var folder=TestItem(dir);
                store.Tag(b.Key,b.Path,"样本");store.AddMembers(set,new[]{a,b,folder});
                store.SetLink(a,b,"manual","一同交付");
                var job=Build(WorkType.Move,dest,Conflict.Skip,text,dir);
                Eq(job.JobCount,2);Require(job.Items.All(i=>i.LocalMove));Eq(job.Required,0L);
                var projection=job.Forecast.Single();Eq(projection.Before,projection.After);Require(projection.Source && projection.Target);
                engine.Execute(job,default);
                Eq(job.State,"已完成",job.Note);Eq(bin.Calls,0);
                foreach(var m in job.Items)
                {
                    Require(m.Relocated && m.Submitted && !m.Recycled && m.Step==ItemStep.Complete);
                    Eq(Ntfs.TryTag(m.Target),m.Files[0].Key);
                    Require(!Ntfs.TryFlags(m.Source,out _));
                }
                var final=Path.Combine(dest,"素材","海报.jpg");
                Eq(Ntfs.TryTag(final),b.Key);Eq(store.TaggedFiles().Single(v=>v.Entity==b.Key).Path,final);
                Eq(store.Members(set).Single(m=>m.Key==b.Key).LastPath,final);
                Eq(store.LinkRules(a.Identity).Single().Other(a.Identity).Path,final);
                var check=Transfers.InspectRecord(store.Job(job.Id),default);
                Require(check.Items.All(i=>i.Review.Contains("目标内容与清单一致")));
            });
            Case("MIG02 • 同盘复制、同名跳过、自动改名、保留来源子目录，取消预览无任何写入",()=>{
                var a=Blob(one,"同名.txt",8192);var b=Blob(two,"同名.txt",16384);
                var old=Blob(dest,"同名.txt",1024);
                Eq(Build(WorkType.Copy,dest,Conflict.Skip,a,b).JobCount,0);
                var renamed=Build(WorkType.Copy,dest,Conflict.Both,a,b);
                Eq(renamed.Items.Select(x=>x.Target).Distinct().Count(),2);
                Require(renamed.Forecast.Single().After<renamed.Forecast.Single().Before);
                var copy=Build(WorkType.Copy,dest,Conflict.Folders,a,b);
                foreach(var item in copy.Items)Require(!Directory.Exists(item.Subfolder));
                Eq(copy.JobCount,2);Require(copy.Required>copy.Total);
                engine.Execute(copy,default);Eq(copy.State,"已完成",copy.Note);
                foreach(var i in copy.Items)
                {
                    Require(File.Exists(i.Source)&&File.Exists(i.Target));Eq(Path.GetFileName(i.Source),Path.GetFileName(i.Target));
                    Require(Ntfs.Under(i.Subfolder,dest)&&Ntfs.Under(i.Target,i.Subfolder));
                    Require(File.ReadAllBytes(i.Source).SequenceEqual(File.ReadAllBytes(i.Target)));
                    Require(Ntfs.TryTag(i.Source)!=Ntfs.TryTag(i.Target));
                }
                Eq(new FileInfo(old).Length,1024L);Eq(bin.Calls,0);
            });
            Case("MIG03 • 拒绝同目录、父子重叠、循环目标、临时改写、同名抢占和取消",()=>{
                var file=Blob(one,"例子.txt",16384);var nested=MakeFolder(one,"内部");
                Eq(Build(WorkType.Move,one,Conflict.Both,file).JobCount,0);
                Eq(Build(WorkType.Move,nested,Conflict.Skip,one).JobCount,0);
                var combo=Build(WorkType.Move,dest,Conflict.Skip,one,file);Eq(combo.JobCount,1);Eq(combo.Skips,1);
                var prompt=Build(WorkType.Move,dest,Conflict.Skip,file);
                File.AppendAllText(file,"变化");engine.Execute(prompt,default);
                Require(File.Exists(file)&&!File.Exists(prompt.Items[0].Target));
                var again=Build(WorkType.Move,dest,Conflict.Skip,file);
                engine.Checkpoint=(step,item)=>{if(step=="before-local")File.WriteAllText(item.Target,"已有人占用");};
                try{engine.Execute(again,default);}finally{engine.Checkpoint=null;}
                Require(File.Exists(file)&&File.ReadAllText(again.Items.Single().Target)=="已有人占用");
                var canceled=Build(WorkType.Move,dest,Conflict.Both,file);
                engine.Execute(canceled,new CancellationToken(true));
                Require(File.Exists(file)&&!File.Exists(canceled.Items.Single().Target));
                var moved=Build(WorkType.Move,dest,Conflict.Folders,file);
                Directory.CreateDirectory(moved.Items.Single().Subfolder);engine.Execute(moved,default);
                Require(File.Exists(file)&&!File.Exists(moved.Items.Single().Target));Eq(bin.Calls,0);
            });
            Case("MIG10 • 复制回原位置仅在原位空闲和目标未变时开放，不覆盖后来的文件",()=>{
                var source=Blob(two,"回填.txt",6144);
                var data=File.ReadAllBytes(source);
                var moved=Build(WorkType.Move,dest,Conflict.Skip,source);
                engine.Execute(moved,default);Eq(moved.State,"已完成",moved.Note);
                var now=moved.Items[0].Target;
                var restore=engine.PrepareReturn(moved.Id,source,default);
                File.WriteAllText(source,"新文件");
                engine.Execute(restore,default);Require(File.ReadAllText(source)=="新文件");
                try{engine.PrepareReturn(moved.Id,source,default);throw new Exception("不应覆盖");}catch(IOException){}
                File.Move(source,source+".later");
                var next=engine.PrepareReturn(moved.Id,source,default);
                engine.Execute(next,default);
                Eq(next.State,"已完成",next.Note);
                Require(File.ReadAllBytes(source).SequenceEqual(data) && File.ReadAllBytes(now).SequenceEqual(data));
                File.Move(source,source+".backup");File.AppendAllText(now,"后来修改");
                try{engine.PrepareReturn(moved.Id,source,default);throw new Exception("不应将修改后的文件当作原副本");}catch(IOException){}
                Require(!File.Exists(source)&&File.Exists(source+".backup")&&File.Exists(now));
            });
            Case("MIG11 • 改址成功后中断，重新打开记录并校验，补记时不重复搬家",()=>{
                var path=Blob(two,"中断后留在目标.txt",5120);
                var first=TestItem(path);
                store.AddMembers(set,new[]{first});
                var job=Build(WorkType.Move,dest,Conflict.Skip,path);
                engine.Checkpoint=(step,item)=>{if(step=="local-renamed")throw new IOException("模拟中断");};
                try{engine.Execute(job,default);}finally{engine.Checkpoint=null;}
                Require(!File.Exists(path)&&File.Exists(job.Items[0].Target));
                var record=store.Job(job.Id);
                Require(record.State=="需核对" && Transfers.NeedsMappingReview(record.Items[0]));
                var updated=engine.RepairLocalResult(record.Id,default);
                Eq(updated.State,"已完成",updated.Note);
                Eq(store.Members(set).Single(m=>m.Key==first.Key).LastPath,job.Items[0].Target);
                Eq(Ntfs.TryTag(job.Items[0].Target),first.Key);Eq(bin.Calls,0);
            });
            Case("MIG04 • 同卷与跨卷共用一个目标，源保留、配置重绑和复制副本区分",()=>{
                var root=Path.Combine(SecondaryRoot,"WSM-Transfer-"+Guid.NewGuid().ToString("N"));
                Require(!Directory.Exists(root)&&!File.Exists(root));Directory.CreateDirectory(root);
                string stamp=Ntfs.TryTag(root);
                var local=Blob(root,"原盘说明.md",14336);
                var remote=Blob(two,"配套资料.txt",11264);
                var third=Blob(two,"保留引用.txt",11264);
                Require(Ntfs.SafeParents(root,out _) && Ntfs.TryTag(root)==stamp && Ntfs.Under(root,SecondaryRoot));
                var ending=Directory.CreateDirectory(Path.Combine(root,"交付")).FullName;
                var localBefore=TestItem(local);var remoteBefore=TestItem(remote);var peer=TestItem(third);
                string endingKey=Ntfs.TryTag(ending);
                var items=new Dictionary<string,string>(Info.CI){{local,localBefore.Key}};
                try
                {
                    var other=store.NameCollection("同一资料的第二个合集");
                    store.AddMembers(set,new[]{localBefore,remoteBefore});store.AddMembers(other,new[]{remoteBefore});
                    store.SetLink(remoteBefore,peer,"manual","同批交付");
                    store.SaveReviews(new[]{new ReviewRule{Key=remoteBefore.Key,Volume=remoteBefore.Volume,
                        Owner="manual:custom",Title="配套资料",Kind=Kind.Docs,Batch="confirm",Role="项目说明"}});
                    var plan=Build(WorkType.Move,ending,Conflict.Skip,remote,local);
                    Eq(plan.JobCount,2);Eq(plan.Forecast.Count,2);Eq(plan.Items.Count(x=>x.LocalMove),1);
                    Eq(plan.Forecast.Single(x=>!x.Target).Recycle,remoteBefore.Bytes);
                    Require(plan.Forecast.Single(x=>x.Target).CopyBytes<remoteBefore.Bytes+localBefore.Bytes);
                    int calls=bin.Calls;
                    engine.Execute(plan,default);
                    foreach(var i in plan.Items.Where(x=>x.Submitted && x.Files[0].NewKey!=""))
                        items[i.Target]=i.Files[0].NewKey;
                    Eq(plan.State,"已完成",plan.Note);Eq(bin.Calls,calls+1);Eq(plan.Readings.Count,2);
                    var destRemote=TestItem(plan.Items[0].Target);Require(destRemote.Key!=remoteBefore.Key);
                    Eq(store.Members(other).Single().Key,destRemote.Key);
                    Eq(store.Members(set).Single(x=>x.Key==destRemote.Key).LastPath,destRemote.Path);
                    Eq(store.LinkRules(peer.Identity).Single().Other(peer.Identity).Identity,destRemote.Identity);
                    Eq(store.Reviews(destRemote.Volume).Last().Key,destRemote.Key);
                    Require(!File.Exists(local)&&!File.Exists(remote)&&File.Exists(third));
                    var check=Transfers.InspectRecord(store.Job(plan.Id),default);
                    Require(check.Items.All(i=>i.Review.Contains("目标内容与清单一致")));
                }
                finally
                {
                    foreach(var file in items)
                        if(Ntfs.Under(file.Key,root)&&Ntfs.SafeParents(file.Key,out _)&&Ntfs.TryTag(file.Key)==file.Value)File.Delete(file.Key);
                    if(Ntfs.TryTag(ending)==endingKey)Directory.Delete(ending,false);
                    if(Ntfs.TryTag(root)==stamp)Directory.Delete(root,false);
                }
            });
        }
    }
}
