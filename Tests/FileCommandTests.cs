using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void FileCommandTests()
        {
            string folder=Dir("新建与重命名"),from=Dir("文件复制源"),dest=Dir("文件复制目标");
            var disk=Ntfs.VolumeAt(folder);
            using var db=new Store(Dir("文件操作验证库"));
            var data=new Snapshot{Volumes={disk}};
            var sink=new NoBin{Refuse=true};
            var worker=new Transfers(db,new FilePolicy(data,db.DirectoryPath),sink);
            var id=Ntfs.TryTag(folder);
            WorkPlan Name(string name,string origin=null,string key=null)=>worker.NameChange(folder,disk.Id,id,name,origin,key,default);
            Case("EX06 • 新建空目录、不覆盖、非法名称及被替换的父目录阻断",()=>
            {
                var job=Name("示例资料");
                var target=Path.Combine(folder,"示例资料");
                Require(Directory.Exists(target)&&!Directory.EnumerateFileSystemEntries(target).Any());
                Eq(db.Job(job.Id).Type,WorkType.NewFolder);Eq(job.State,"已完成");
                foreach(var text in new[]{"示例资料","CON","AUX.txt","COM1","..",@".\另一层","末尾.","带冒号:x"," . ","..\\对照","C:\\外部",".WSM-假暂存"})
                    Blocked(()=>Name(text));
                Blocked(()=>worker.NameChange(folder,disk.Id,"不匹配","文件",null,null,default));
                Eq(Directory.GetDirectories(folder).Length,1);
            });
            Case("EX07 • 文件与文件夹改名保留身份和内容，保留标签、冲突与扩展名变更有保护",()=>
            {
                var origin=Blob(folder,"原稿.txt");string key=Ntfs.TryTag(origin);var was=File.ReadAllBytes(origin);
                var exists=Blob(folder,"保留的文件.txt",512);
                Blocked(()=>Name("换后缀.exe",origin,key));Blocked(()=>Name("保留的文件.txt",origin,key));
                Blocked(()=>Name("改名.txt",origin,"错误身份"));
                db.Tag(key,origin,"保留");Blocked(()=>Name("改名.txt",origin,key));db.Tag(key,origin,"");
                Require(File.Exists(exists)&&File.Exists(origin));
                var done=Name("最终稿.txt",origin,key);
                var result=done.Items.Single().Target;
                Require(!File.Exists(origin)&&File.Exists(result)&&Ntfs.TryTag(result)==key&&was.SequenceEqual(File.ReadAllBytes(result)));
                var dir=Dir(@"新建与重命名\带子项目录");Blob(dir,"指引.md");
                var moved=Name("新资料目录",dir,Ntfs.TryTag(dir));
                Require(File.Exists(Path.Combine(moved.Items.Single().Target,"指引.md")));
                Eq(sink.Calls,0);
            });
            Case("EX08 • 同盘复制、复制整个文件夹、重名自动编号，不转移原件和标签",()=>
            {
                var f=Blob(from,"纪念册.pdf",513789);var sub=Dir(@"文件复制源\子文件夹");Blob(sub,"照片.jpg",819200);
                var old=Blob(dest,"纪念册.pdf",100);
                db.Tag(Ntfs.TryTag(f),f,"重要");
                var plan=worker.Prepare(new[]{f,sub},WorkType.Copy,dest,Conflict.Both,default);
                Eq(plan.JobCount,2,string.Join(" / ",plan.Items.Select(x=>x.Note)));
                var done=worker.Execute(plan,default);
                Eq(done.State,"已完成",done.Note);Eq(done.Type,WorkType.Copy);
                Require(done.Items.All(i=>i.Submitted&&!i.Recycled&&i.Step==ItemStep.Complete));
                Require(new FileInfo(old).Length==100&&File.Exists(f)&&Directory.Exists(sub));
                Require(File.ReadAllBytes(f).SequenceEqual(File.ReadAllBytes(Path.Combine(dest,"纪念册 (2).pdf"))));
                Require(File.Exists(Path.Combine(dest,"子文件夹","照片.jpg")));
                Eq(db.FileTags()[Ntfs.TryTag(f)],"重要");Eq(sink.Calls,0);Eq(done.Readings.Count,1);
                Blocked(()=>worker.ReviewRetry(done,default));Blocked(()=>worker.Execute(done,default));
                var again=worker.Prepare(new[]{f},WorkType.Copy,from,Conflict.Both,default);
                Eq(worker.Execute(again,default).State,"已完成");Require(File.Exists(Path.Combine(from,"纪念册 (2).pdf")));
            });
            Case("EX09 • 取消复制、提交时重名、源被改动和递归目标一律不清源",()=>
            {
                var f=Blob(from,"不同版本.txt");var t=Path.Combine(dest,"不同版本.txt");
                var plan=worker.Prepare(new[]{f},WorkType.Copy,dest,Conflict.Skip,default);
                using var cancel=new CancellationTokenSource();cancel.Cancel();
                var stopped=worker.Execute(plan,cancel.Token);Require(stopped.State!="已完成" && File.Exists(f) && !File.Exists(t));
                var changed=worker.Prepare(new[]{f},WorkType.Copy,dest,Conflict.Skip,default);
                File.AppendAllText(f,"新内容");Require(worker.Execute(changed,default).State!="已完成" && File.Exists(f) && !File.Exists(t));
                var other=worker.Prepare(new[]{f},WorkType.Copy,dest,Conflict.Skip,default);
                File.WriteAllText(t,"已占用");worker.Execute(other,default);
                Eq(File.ReadAllText(t),"已占用");Require(File.Exists(f));
                var recursive=worker.Prepare(new[]{from},WorkType.Copy,Path.Combine(from,"子文件夹"),Conflict.Both,default);
                Eq(recursive.JobCount,0);Eq(sink.Calls,0);
            });
        }
    }
}
