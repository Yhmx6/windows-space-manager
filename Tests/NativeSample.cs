using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void NativeSample()
        {
            string root=Dir("一万真实样本");
            var disk=Ntfs.VolumeAt(root);
            using var store=new Store(Dir("一万样本数据库"));
            var idx=new FileIndex(store);
            var snap=new Snapshot{Volumes={disk}};
            var prefs=store.Preferences();
            var seed=Stopwatch.StartNew();
            var fields=new List<string>();
            var buffer=new byte[4096];
            new Random(1042).NextBytes(buffer);
            var names=new[]{"课题.txt","资料.bin","记录.csv","镜头.mov","安装.zip"};
            for(int i=0;i<100;i++)
            {
                string sub=MakeFolder(root,"普通资料-"+i.ToString("D3"));
                fields.Add(sub);
                for(int n=0;n<100;n++)
                    File.WriteAllBytes(Path.Combine(sub,n+"-"+names[n%5]),buffer);
            }
            Console.WriteLine("仅隔离目录，生成 100 个文件夹和 10000 个 NTFS 样本，准备时间 "+seed.ElapsedMilliseconds+" ms");
            Case("NATIVE-01 • 旧计量方法与新索引对同一万份实际文件核对",()=>
            {
                var legacy=new Snapshot{Volumes={disk.Copy()},Apps={Fixture("原始计量样本",root,disk)}};
                var time=Stopwatch.StartNew();
                var check=Scanner.Measure(legacy,false,default);
                long old=time.ElapsedMilliseconds;
                time.Restart();snap=idx.Update(snap,disk.Id,prefs,default,full:true,testRoot:root);
                long build=time.ElapsedMilliseconds;
                var v=snap.Drive(disk.Id);
                Eq(v.Files,10000L);Eq(v.Measured,check.Drive(disk.Id).Measured);Eq(v.Skipped,0L);
                Eq(v.ScanWorkers,new TreeReader(disk,root,store.DirectoryPath,default).Parallelism);
                time.Restart();var reopened=store.ReadSnapshot();idx.Restore(reopened);long restore=time.ElapsedMilliseconds;
                time.Restart();
                var changes=Blob(fields[10],"新加入.bin",8192);
                snap=idx.Update(snap,disk.Id,prefs,default,testRoot:root,changed:new[]{fields[10]});
                long incremental=time.ElapsedMilliseconds;
                Eq(snap.Drive(disk.Id).Measured,v.Measured+Ntfs.Fact(changes).Allocated);
                Eq(snap.Drive(disk.Id).Files,10001L);
                Console.WriteLine($"NATIVE samples=10000 legacyMeterMs={old} indexBuildMs={build} reopenMs={restore} localUpdateMs={incremental} bytes={v.Measured} indexBytes={new FileInfo(idx.FileName).Length}");
            });
            Case("NATIVE-02 • 枚举被拒时保存上次结果，恢复权限后继续",()=>
            {
                string folder=fields[32];var v=snap.Drive(disk.Id);
                var acl=Directory.GetAccessControl(folder,AccessControlSections.Access);
                var sid=WindowsIdentity.GetCurrent().User;
                var deny=new FileSystemAccessRule(sid,FileSystemRights.ListDirectory,InheritanceFlags.None,PropagationFlags.None,AccessControlType.Deny);
                acl.AddAccessRule(deny);
                try
                {
                    Directory.SetAccessControl(folder,acl);
                    bool blocked=false;
                    try{idx.Update(snap,disk.Id,prefs,default,testRoot:root,changed:new[]{folder});}
                    catch(Exception ex) when(ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){blocked=true;}
                    Require(blocked);Eq(store.ReadSnapshot().Drive(disk.Id).Revision,v.Revision);
                    Eq(store.ReadSnapshot().Drive(disk.Id).Measured,v.Measured);
                }
                finally
                {
                    var withRule=Directory.GetAccessControl(folder,AccessControlSections.Access);
                    withRule.RemoveAccessRuleSpecific(deny);Directory.SetAccessControl(folder,withRule);
                }
                snap=idx.Update(snap,disk.Id,prefs,default,testRoot:root,changed:new[]{folder});
                Eq(snap.Drive(disk.Id).Files,10001L);
            });
            Case("NATIVE-03 • 识别程序临时区和自身数据库，重复核算不增长",()=>
            {
                var stage=MakeFolder(root,".WSM-"+Guid.NewGuid().ToString("N")+".part");
                Blob(stage,"保护副本.dat",100000);
                var area=MakeFolder(root,"索引旁路");
                using var nearby=new Store(area);
                var other=new FileIndex(nearby);
                var a=other.Update(new Snapshot{Volumes={disk.Copy()}},disk.Id,prefs,default,full:true,testRoot:root);
                nearby.Toggle("serialScan",true);
                var b=other.Update(a,disk.Id,prefs,default,full:true,testRoot:root);
                Eq(b.Drive(disk.Id).ScanWorkers,1);
                Eq(a.Drive(disk.Id).Skipped,b.Drive(disk.Id).Skipped);
                Eq(a.Drive(disk.Id).Files,b.Drive(disk.Id).Files);
                Eq(a.Drive(disk.Id).Files,10001L);Eq(a.Drive(disk.Id).Skipped,2L);
                Eq(a.Drive(disk.Id).Measured,b.Drive(disk.Id).Measured);
            });
            Case("NATIVE-04 • 同一批实际文件按序和并行读属性，逐路径、身份、大小和硬链接一致",()=>
            {
                var links=MakeFolder(root,"同一批次的其他引用");
                for(int i=0;i<100;i++)
                    Require(CreateHardLinkW(Path.Combine(links,i+".dat"),Path.Combine(fields[i],"0-"+names[0]),IntPtr.Zero));
                // 对照时忽略临时目录与数据库，其他实体都必须逐项一致。
                var baseline=new List<ScanPath>(10500);
                var proc=Process.GetCurrentProcess();
                var serial=new List<double>();var batched=new List<double>();
                int degree=new TreeReader(disk,root,store.DirectoryPath,default).Parallelism;
                int matched=0;
                foreach(int threads in new[]{1,2,3,4,4,3,2,1,3,1,4,2,2,4,1,3})
                {
                    var reader=new TreeReader(disk,root,Path.Combine(root,"索引旁路"),default);
                    var rows=new List<ScanPath>(10500);
                    var cpu=proc.TotalProcessorTime;
                    var watch=Stopwatch.StartNew();reader.Walk(rows.Add,default,threads);watch.Stop();
                    var elapsed=watch.Elapsed.TotalMilliseconds;
                    Console.WriteLine($"ENUM workers={threads} paths={rows.Count} wallMs={elapsed:F2} cpuMs={(proc.TotalProcessorTime-cpu).TotalMilliseconds:F1}");
                    if(threads==1)serial.Add(elapsed);
                    if(threads==degree)batched.Add(elapsed);
                    if(baseline.Count==0){baseline=rows;continue;}
                    Eq(rows.Count,baseline.Count);
                    for(int i=0;i<rows.Count;i++)
                    {
                        var a=baseline[i];var b=rows[i];
                        Require(a.Id==b.Id && a.Parent==b.Parent && a.Depth==b.Depth && a.Key==b.Key &&
                            a.Directory==b.Directory && a.Bytes==b.Bytes && a.Name==b.Name && a.Skip==b.Skip &&
                            a.Links==b.Links && a.Logical==b.Logical && a.Flags==b.Flags && a.Marker==b.Marker && a.Changed==b.Changed);
                    }
                    matched++;
                }
                var files=baseline.Where(r=>!r.Folder && r.Skip==null).ToList();
                Eq(files.Count,10101);Eq(files.Select(x=>x.Key).Distinct().Count(),10001);
                Eq(files.GroupBy(x=>x.Key).Sum(x=>x.First().Bytes),40960000L+8192L);
                double Mid(List<double> samples)=>samples.Count==0?0:samples.OrderBy(x=>x).Skip((samples.Count-1)/2).Take(2).Average();
                Console.WriteLine($"ENUM_OK comparisons={matched} files={files.Count} hardlinks=100 singleMedianMs={Mid(serial):F2} parallelMedianMs={Mid(batched):F2}");
                using var cts=new CancellationTokenSource();
                var cancel=new TreeReader(disk,root,store.DirectoryPath,cts.Token);
                try
                {
                    int at=0;cancel.Walk(item=>{if(++at==316)cts.Cancel();},cts.Token);
                    throw new Exception("取消后不应继续枚举");
                }
                catch(OperationCanceledException){}
            });
        }
    }
}
