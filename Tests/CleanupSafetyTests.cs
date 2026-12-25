using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 此项单独运行。使用产品的进程检查与卷容量查询，自建样本和本机测试库，禁止调用回收操作。
        private sealed class PreviewOnly : IRecycler
        {
            private readonly SystemBin bin=new SystemBin();
            public bool CanUse(Volume v,long size,out string reason)=>bin.CanUse(v,size,out reason);
            public BinResult Move(string path,Func<bool> check)=>throw new InvalidOperationException("仅可只读验证。");
        }
        private static void FeedScale()
        {
            Case("A11j • 320 份公共源合成缓存、实际构建进程检查、只读预检与复核",()=>
            {
                const int count=320;
                if(CacheBook.BuildActive())throw new IOException("有构建进程，当前无法测量合格路径，请在构建自然结束后复测。");
                int probes=0;
                var book=new CacheBook(Dir("合成公共源"),false,()=>{probes++;return CacheBook.BuildActive();},()=>false);
                using var db=new Store(Dir("批量预检库"));
                for(int i=0;i<count;i++)
                {
                    string path=MakeFeedFile(book,"test"+i);
                    File.AppendAllText(path,new string(' ',4096));
                    File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-5));
                }
                var driver=new Transfers(db,new FilePolicy(new Snapshot(),db.DirectoryPath,book),new PreviewOnly());
                var timer=System.Diagnostics.Stopwatch.StartNew();
                var check=CleanupCheck.Run(book,driver,default);
                long scan=timer.ElapsedMilliseconds;
                int calls=probes;
                var g=check.Groups.Single();
                Eq(g.Selection.Count,0);Eq(g.Members.Length,count);Require(calls>=22 && calls<count);
                g.Mark=true;probes=0;timer.Restart();
                var plan=driver.CheckSelected(g.Freeze(),default);
                long preview=timer.ElapsedMilliseconds;
                Eq(plan.JobCount,count);Require(plan.Prepared && !plan.Executing);
                Require(probes>=11 && probes<count);
                Eq(plan.SentAllocated,0L);Eq(db.Jobs().Count,0);
                Console.WriteLine("FEED_SCALE files="+count+" readMs="+scan+" readChecks="+calls+
                    " previewMs="+preview+" previewChecks="+probes+" selectedInitially=0 operations=0");
            });
        }

        private static void CleanupSafety()
        {
            // NuGet 公共源目录和同级保护副本的名称由协议固定。长检出路径下只缩短本套件的临时父目录。
            // 短目录仍在当前 qa-samples 下，其他套件和中断恢复子进程继续使用完整运行编号。
            string original=Root;
            try
            {
                if(original.Length>104)
                {
                    string parent=Path.GetDirectoryName(original);
                    string folder=Path.Combine(parent,Path.GetRandomFileName());
                    if(Directory.Exists(folder) || File.Exists(folder) || !Ntfs.SafeParents(parent,out _) ||
                        !Ntfs.Under(folder,parent))throw new IOException("需要独立且无重定向的测试目录。");
                    Directory.CreateDirectory(folder);
                    if(!Ntfs.SafeParents(folder,out _))throw new IOException("测试目录已发生重定向。");
                    Root=folder;
                }
                RunCleanupCases();
            }
            finally {Root=original;}
        }
        private static void RunCleanupCases()
        {
            using var db=new Store(Dir("清理边界库"));
            var data=new Snapshot();
            Transfers Engine(CacheSamples fx,IsolatedRecycle sink)=>new Transfers(db,new FilePolicy(data,db.DirectoryPath,fx.Rules),sink);
            CleanupCheck Scan(CacheSamples fx,IsolatedRecycle sink)=>CleanupCheck.Run(fx.Rules,Engine(fx,sink),default);
            void Refusal(Action action)
            {
                bool failed=false;
                try{action();}catch(Exception e) when(Discovery.Recoverable(e)){failed=true;}
                Require(failed,"预期拒绝该组");
            }
            PlanStabilityChecks();
            Case("A11c • 预检合并与按组去重，零选择、取消、私有源与账户状态隔离",()=>
            {
                Eq(CleanupRule.All.Count(),3);
                Eq(CleanupRule.All.Select(r=>r.Id).Distinct().Count(),3);
                foreach(var x in CleanupRule.Guidance)
                {
                    Require(x.Level!=CleanupLevel.Verified && CleanupRule.Get(x.Id)==null);
                    Require(x.Reference.StartsWith("https://") && !string.IsNullOrEmpty(x.Verified));
                }
                var fx=new CacheSamples("合并目录");
                var sink=new IsolatedRecycle();
                string chrome=fx.Populate(false);
                var profile=fx.Populate(false,"Profile 3");
                var bad=fx.Populate(false,"Profile 5");
                fx.Populate(true);
                Blob(bad,"工程.blend");
                var one=fx.NuGet("one");
                var other=fx.NuGet("two");
                var secret=Blob(MakeFolder(fx.Area,@"private\v3-cache\private"),"list_one.dat");
                var check=Scan(fx,sink);
                Eq(check.State,CleanupState.Partial);Eq(check.Evaluated,3);Eq(check.Groups.Count,4);
                Require(check.Groups.All(g=>g.Mark==false && g.SelectedBytes==0));
                var file=check.Groups.Single(x=>x.Rule.Id==CacheBook.Rule);
                Eq(file.Members.Length,2);
                file.MarkOne(file.Members.Single(x=>x.Source==one),true);
                Require(file.Mark==null && file.SelectedBytes==Ntfs.Fact(one).Allocated);
                var plan=file.Freeze();
                // 模拟 .NET Framework 回收反射缓存后，按另一顺序获取成员描述符。
                GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
                var handles=new[]{typeof(PlanItem).GetProperty("Files"),typeof(ManifestFile).GetProperty("Digest"),
                    typeof(WorkPlan).GetProperty("Destination")};
                Eq(file.Preview.Fingerprint,file.Preview.FreezeKey(),"反射缓存变化不会使有效清单失效");
                GC.KeepAlive(handles);
                Eq(plan.Items.Single().Source,one);
                var total=check.Total;check.Accept(file.Preview,"受控重叠规则");
                Eq(check.Duplicates,2);Eq(check.Total,total);
                var all=check.Groups.SelectMany(g=>g.Members).ToArray();
                Eq(total,all.Sum(i=>i.Allocated));Require(!all.Any(x=>x.Source==secret || x.Source==bad));
                Require(all.Any(x=>x.Source==profile) && all.Any(x=>x.Source==chrome));
                var overlap=all.SelectMany(x=>x.Files.Select(f=>x.SourceVolume+f.Key)).ToList();
                Eq(overlap.Count,overlap.Distinct().Count());
                Require(File.Exists(other) && File.Exists(Path.Combine(fx.ChromeRoot,"Default","History")));
                try{CleanupCheck.Run(fx.Rules,Engine(fx,sink),new CancellationToken(true));throw new Exception("未响应取消");}
                catch(OperationCanceledException){}
                Eq(sink.Moved,0);
                Console.WriteLine("CLEAN_RULES "+string.Join(" ",check.Groups.Select(x=>x.Rule.Id+"/v"+x.Rule.Version+"="+x.Allocated))+
                    " total="+total+" duplicates="+check.Duplicates);
            });
            Case("A11d • 浏览器进程、配置分组、未知文件、块链、截断、孤立外部资源、索引损坏",()=>
            {
                var fx=new CacheSamples("浏览器反例");
                var sink=new IsolatedRecycle();
                fx.Populate(false);fx.Populate(true);
                fx.ChromeBusy=true;Eq(Scan(fx,sink).Groups.Single().Rule.Id,BrowserCache.Edge);
                fx.EdgeVersion=160;Eq(Scan(fx,sink).State,CleanupState.Blocked);
                fx.ChromeVersion=0;fx.ChromeBusy=false;Eq(Scan(fx,sink).Groups.Count,0);
                fx.ChromeVersion=159;fx.EdgeVersion=159;
                Action<string>[] invalidate={
                    x=>CacheSamples.Patch(Path.Combine(x,"index"),4,123),
                    x=>CacheSamples.Patch(Path.Combine(x,"index"),24,unchecked((int)0xa1010000)),
                    x=>CacheSamples.Patch(Path.Combine(x,"index"),24,unchecked((int)0xa0010000)),
                    x=>CacheSamples.Patch(Path.Combine(x,"index"),32,1),
                    x=>CacheSamples.Patch(Path.Combine(x,"index"),56,1),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),8,3),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),8,4<<16|1),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),12,1024),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_0"),56,1),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),80,0),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),16,0),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),16,2),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_0"),80,3),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),8192+32,160),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),8192+8,unchecked((int)0x91000000)),
                    x=>{
                        string block=Path.Combine(x,"data_1");
                        CacheSamples.Patch(block,16,2);CacheSamples.Patch(block,80,3);
                        CacheSamples.Patch(block,8192+40,12);
                        CacheSamples.Patch(block,8192+56,unchecked((int)0xa0010000));
                    },
                    x=>{
                        string block=Path.Combine(x,"data_1");
                        CacheSamples.Patch(block,16,3);CacheSamples.Patch(block,80,15);
                        CacheSamples.Patch(block,8192+40,260);CacheSamples.Patch(block,8192+56,unchecked((int)0xa1010001));
                        CacheSamples.Patch(block,8192+48,260);CacheSamples.Patch(block,8192+64,unchecked((int)0xa1010002));
                    },
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),8192+4,unchecked((int)0xa0010000)),
                    x=>CacheSamples.Patch(Path.Combine(x,"data_1"),8192+44,5),
                    x=>{CacheSamples.Patch(Path.Combine(x,"index"),16,2);Blob(x,"f_000002");},
                    x=>{using var f=File.OpenWrite(Path.Combine(x,"index"));f.SetLength(64);},
                    x=>Directory.CreateDirectory(Path.Combine(x,"other")),
                    x=>{using var stream=NtfsForTests.OpenWrite(Path.Combine(x,"f_000001")+":HiddenMeta");},
                    x=>File.SetAttributes(Path.Combine(x,"f_000001"),FileAttributes.Offline),
                    x=>Require(CreateHardLinkW(Path.Combine(fx.Area,"alias.bin"),Path.Combine(x,"f_000001"),IntPtr.Zero)),
                    x=>Blob(x,"个人资料.txt"),
                    x=>File.Move(Path.Combine(x,"data_0"),Path.Combine(fx.Area,"旧块"))
                };
                for(int i=0;i<invalidate.Length;i++)
                {
                    string dir=fx.Populate(false,"Profile "+(i+1));invalidate[i](dir);
                    Require(!fx.Rules.Browser(BrowserCache.Chrome).Inspect(dir,out _,out _,out _),"反例 "+i);
                }
                var checkedAll=Scan(fx,sink);
                Eq(checkedAll.Groups.Count,2);Eq(checkedAll.Notices.Count,invalidate.Length);
                Eq(sink.Calls,0);
                Require(!fx.Rules.Browser(BrowserCache.Chrome).Matches(Path.Combine(fx.ChromeRoot,@"Other\Cache\Cache_Data")));
                Require(!fx.Rules.Browser(BrowserCache.Chrome).Matches(Path.Combine(fx.ChromeRoot,@"Default\Service Worker\CacheStorage")));
                Console.WriteLine("WEB_NEGATIVE blocked="+invalidate.Length+" independentValid="+checkedAll.Groups.Count);
            });
            Case("A11i • 索引独立统计块按两槽核实，禁止越界、重叠和无来源的分配",()=>
            {
                var fx=new CacheSamples("统计块");var sink=new IsolatedRecycle();
                var cache=fx.Populate(false);
                string block=Path.Combine(cache,"data_1"),index=Path.Combine(cache,"index");
                CacheSamples.Patch(index,24,unchecked((int)0xa1010002));
                CacheSamples.Patch(block,16,2);
                CacheSamples.Patch(block,80,13);
                Eq(Scan(fx,sink).Groups.Single().Members.Single().Source,cache);
                CacheSamples.Patch(index,24,unchecked((int)0xa1010000));
                CacheSamples.Patch(block,80,3);
                Eq(Scan(fx,sink).Groups.Count,0);
                CacheSamples.Patch(index,24,unchecked((int)0xa1010003));
                CacheSamples.Patch(block,80,25);
                Eq(Scan(fx,sink).Groups.Count,0);
                CacheSamples.Patch(index,24,unchecked((int)0xa10103ff));
                Eq(Scan(fx,sink).Groups.Count,0);
                Eq(sink.Calls,0);
            });
            Case("A11e • NuGet.org 缓存头、锁定、多链接、附加流、自定义根、私有源与最近写入",()=>
            {
                var fx=new CacheSamples("公共源反例");var sink=new IsolatedRecycle();
                var allowed=fx.NuGet("allowed");
                var recent=fx.NuGet("recent");File.SetLastWriteTimeUtc(recent,DateTime.UtcNow.AddHours(-23));
                var future=fx.NuGet("future");File.SetLastWriteTimeUtc(future,DateTime.UtcNow.AddDays(1));
                var json=fx.NuGet("wrong");File.WriteAllText(json,"{\"private\":true}");File.SetLastWriteTimeUtc(json,DateTime.UtcNow.AddDays(-3));
                var other=fx.NuGet("linked");Require(CreateHardLinkW(Path.Combine(fx.Area,"other.dat"),other,IntPtr.Zero));
                var ads=fx.NuGet("ads");using(var h=NtfsForTests.OpenWrite(ads+":Metadata")){}
                var active=fx.NuGet("active");Blob(fx.Rules.Root,Path.GetFileName(active)+"-new",4096);
                var z=Path.Combine(fx.Rules.Root,"nupkg_wrong.1.2.3.dat");
                File.WriteAllBytes(z,new byte[]{80,75,3,4,5,6});File.SetLastWriteTimeUtc(z,DateTime.UtcNow.AddDays(-2));
                var held=fx.NuGet("held");
                using(var h=File.Open(held,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
                {
                    var current=Scan(fx,sink);
                    Eq(current.Groups.Single().Members.Single().Source,allowed);
                    Eq(current.Total,Ntfs.Fact(allowed).Allocated);
                }
                fx.Redirected=true;Eq(Scan(fx,sink).Groups.Count,0);
                fx.Redirected=false;fx.Building=true;Eq(Scan(fx,sink).Groups.Count,0);
                fx.Building=false;
                var privateFeed=MakeFolder(fx.Area,@"official\other-source");
                Require(!fx.Rules.Candidate(Blob(privateFeed,"list_sample.dat",64),out _));
                Eq(sink.Calls,0);
            });
            Case("A11g • 公共源批量预检限制重复查询，预览前及执行阶段独立重查",()=>
            {
                var sink=new IsolatedRecycle();
                bool building=false;int probes=0;
                var book=new CacheBook(Dir("分组检查"),false,()=>{probes++;return building;},()=>false);
                var runner=new Transfers(db,new FilePolicy(data,db.DirectoryPath,book),sink);
                var paths=Enumerable.Range(1,72).Select(i=>MakeFeedFile(book,"case"+i)).ToArray();
                var before=db.Jobs().Count;
                var check=CleanupCheck.Run(book,runner,default);
                var group=check.Groups.Single();
                Eq(group.Members.Length,paths.Length);Eq(group.Selection.Count,0);Eq(sink.Calls,0);
                Require(probes>=7 && probes<paths.Length,"只读批次未按期刷新");
                int read=probes;
                probes=0;group.Mark=true;
                var plan=runner.CheckSelected(group.Freeze(),default);
                Require(probes>=4 && probes<paths.Length && plan.JobCount==paths.Length);
                int verify=probes;
                // 预览完成后立即出现构建。即使尚不足 100 ms，执行也必须独立检测。
                building=true;probes=0;
                runner.Execute(plan,default);
                Require(probes>0 && plan.SentAllocated==0 && paths.All(File.Exists));
                Eq(sink.Calls,0);Eq(db.Jobs().Count,before+1);
                Console.WriteLine("BATCH_FEED files="+paths.Length+" readChecks="+read+" previewChecks="+verify+" submitted=0");
            });
            Case("A12g • 批次尾部进程启动、重定向、检测异常及暂时繁忙都使本组失效",()=>
            {
                foreach(string mode in new[]{"busy","redirect","error","transient","review"})
                {
                    int probes=0;bool changed=false;
                    var bin=new IsolatedRecycle();
                    var book=new CacheBook(Dir("临界检查-"+mode),false,()=>
                    {
                        probes++;
                        if(!changed)return false;
                        if(mode=="error")throw new IOException("模拟进程信息不可用");
                        if(mode=="transient")changed=false;
                        return true;
                    },()=>mode=="redirect" && changed);
                    var driver=new Transfers(db,new FilePolicy(data,db.DirectoryPath,book),bin);
                    var paths=Enumerable.Range(1,mode=="transient"?40:2).Select(i=>MakeFeedFile(book,"record"+i)).ToArray();
                    int checks=0;
                    void Late(){if(++checks==(mode=="transient"?1:paths.Length+1))changed=true;}
                    var stop=db.Jobs().Count;
                    if(mode!="review")bin.OnCapacity=Late;
                    var found=CleanupCheck.Run(book,driver,default);
                    if(mode=="review")
                    {
                        var g=found.Groups.Single();g.Mark=true;
                        bin.OnCapacity=Late;
                        Refusal(()=>driver.CheckSelected(g.Freeze(),default));
                    }
                    else
                    {
                        Eq(found.Groups.Count,0);Eq(found.Total,0L);
                        Require(found.Notices.Count>0 && probes>=2,mode);
                    }
                    Eq(bin.Calls,0);Require(paths.All(File.Exists));Eq(db.Jobs().Count,stop);
                }
            });
            Case("A12a • 预检与执行前的回收能力、空间不足、规则版本及篡改清单",()=>
            {
                var fx=new CacheSamples("拒绝动作");string p=fx.NuGet("public");
                var sink=new IsolatedRecycle{Available=false};
                var runner=Engine(fx,sink);
                Eq(CleanupCheck.Run(fx.Rules,runner,default).Groups.Count,0);
                sink.Available=true;runner.SpaceCeiling=1;
                Eq(CleanupCheck.Run(fx.Rules,runner,default).Groups.Count,0);
                runner.SpaceCeiling=long.MaxValue;
                var group=CleanupCheck.Run(fx.Rules,runner,default).Groups.Single();
                group.Mark=true;
                var altered=group.Freeze();altered.Items[0].Source=Blob(fx.Area,"未选择.dat");
                Refusal(()=>runner.CheckSelected(altered,default));
                var other=group.Freeze();other.RuleVersion="expired";
                Refusal(()=>runner.CheckSelected(other,default));
                var plan=runner.CheckSelected(group.Freeze(),default);
                runner.SpaceCeiling=1;
                runner.Execute(plan,default);
                Eq(sink.Calls,0);Require(File.Exists(p));Eq(plan.SentAllocated,0L);
                Require(plan.Items[0].Note.Contains("空间不足"));
            });
            Case("A12b • 固定预检成员，缓存替换、重启、内容变化、附加流和补丁版更新后停止",()=>
            {
                foreach(string scenario in new[]{"增加文件","替换","运行","新版本","改内容","新增附加流","重启于回收前"})
                {
                    var fx=new CacheSamples("预览变化-"+scenario);
                    var folder=fx.Populate(false);var external=Path.Combine(folder,"f_000001");
                    var sink=new IsolatedRecycle();var runner=Engine(fx,sink);
                    var precheck=Scan(fx,sink);
                    Require(precheck.Groups.Count==1,scenario+"：预检分组数 "+precheck.Groups.Count+"，测试目录长度 "+folder.Length+"。"+
                        string.Join(" / ", precheck.Notices.Select(n=>n.Reason)));
                    var group=precheck.Groups.Single();group.Mark=true;
                    var plan=runner.CheckSelected(group.Freeze(),default);
                    switch(scenario)
                    {
                        case "增加文件":Blob(folder,"另外的文件.mp4");break;
                        case "替换":
                            Directory.Move(folder,folder+".old");
                            fx.Populate(false);break;
                        case "运行":fx.ChromeBusy=true;break;
                        case "新版本":fx.Build="159.0.2";break;
                        case "改内容":File.WriteAllBytes(external,Enumerable.Repeat((byte)42,24576).ToArray());break;
                        case "新增附加流":using(var h=NtfsForTests.OpenWrite(external+":A")){}break;
                        case "重启于回收前": runner.Checkpoint=(step,item)=>{if(step=="pre-shell")fx.ChromeBusy=true;};break;
                    }
                    runner.Execute(plan,default);
                    Require(!plan.Items[0].Recycled && Directory.Exists(folder) && File.Exists(external) && sink.Moved==0,scenario);
                    Require(db.Job(plan.Id).Items[0].Step!=ItemStep.Complete);
                }
            });
            Case("A12c • 末次文件名没变但父目录被替换，标签保留或构建开始后不再放行",()=>
            {
                foreach(string run in new[]{"parent","label","process","before-shell"})
                {
                    var fx=new CacheSamples("再次复查-"+run);var file=fx.NuGet("test");
                    var sink=new IsolatedRecycle();var runner=Engine(fx,sink);
                    var group=Scan(fx,sink).Groups.Single();group.Mark=true;var plan=runner.CheckSelected(group.Freeze(),default);
                    if(run=="parent")
                    {
                        Directory.Move(fx.Rules.Root,fx.Rules.Root+".previous");
                        Directory.CreateDirectory(fx.Rules.Root);
                        File.Move(Path.Combine(fx.Rules.Root+".previous",Path.GetFileName(file)),file);
                    }
                    else if(run=="label")db.Tag(Ntfs.TryTag(file),file,"工作，保留");
                    else if(run=="process")fx.Building=true;
                    else runner.Checkpoint=(step,item)=>{if(step=="pre-shell")fx.Building=true;};
                    runner.Execute(plan,default);
                    Require(File.Exists(file) && sink.Moved==0 && !plan.Items[0].Recycled,run);
                }
            });
            Case("A12d • 三个独立缓存文件中第二个回收被拒，停止本组并保留第三份",()=>
            {
                var fx=new CacheSamples("部分接收");
                fx.NuGet("first");fx.NuGet("second");fx.NuGet("third");
                var sink=new IsolatedRecycle{FailureAt=2};
                var runner=Engine(fx,sink);
                var group=Scan(fx,sink).Groups.Single();group.Mark=true;
                var plan=runner.CheckSelected(group.Freeze(),default);
                runner.Execute(plan,default);
                Eq(sink.Moved,1);Eq(sink.Calls,2);Eq(plan.State,"部分完成");
                Eq(plan.SentAllocated,plan.Items[0].Allocated);
                Require(File.Exists(plan.Items[1].Source) && File.Exists(plan.Items[2].Source) && plan.Items[2].Step==ItemStep.Stopped);
                Eq(db.Job(plan.Id).SentAllocated,plan.SentAllocated);
                Require(plan.Readings.Single().After.HasValue);
                var zero=new VolumeReading{Before=4096,After=4096};Eq(zero.Delta,(long?)0);
                Console.WriteLine("PARTIAL allocated="+plan.SentAllocated+" requests=2 accepted=1 retained=2 freeDelta="+plan.FreeChange);
            });
            Case("A13b • 模型分类与自选标签不产生清理资格，着色器及嵌套保护路径零误选",()=>
            {
                var fx=new CacheSamples("受保护位置");var sink=new IsolatedRecycle();var runner=Engine(fx,sink);
                var temp=MakeFolder(fx.Area,"Temp");
                var names=new[]{@"项目\未保存.blend",@"Documents\正文.txt",@"用户\会话.db",@"备份\资料.bak",@"ACLOS\个人录像.mp4",
                    @"游戏\存档.sav",@"模型\本机.gguf",@"驱动\安装.exe",@"DXCache\sample.nvph",@"Game\shadercache\a.bin",
                    @"任意程序\GPUCache\data_0",@"D3DSCache\record.val",@"下载\原件.zip",@"本机\Cache\Cache_Data\index"};
                var files=names.Select(n=>Blob(MakeFolder(temp,Path.GetDirectoryName(n)),Path.GetFileName(n),4096)).ToArray();
                db.Tag(Ntfs.TryTag(files[0]),files[0],"缓存");
                db.SaveReviews(new[]{new ReviewRule{Volume=Ntfs.VolumeAt(temp).Id,Key=Ntfs.TryTag(files[0]),Kind=Kind.App,
                    Owner="demo",Role="缓存候选",Origin="模型辅助",Title="高置信度",Batch=Guid.NewGuid().ToString("N")}});
                var prior=db.Jobs().Count;
                foreach(var f in files)
                    Eq(runner.Prepare(new[]{f},WorkType.Cache,"",Conflict.Skip,default).JobCount,0);
                foreach(var f in files.Where(FilePolicy.ShaderData))
                    Eq(runner.Prepare(new[]{f},WorkType.Recycle,"",Conflict.Skip,default).JobCount,0);
                var parent=Path.Combine(temp,"Game");
                Eq(runner.Prepare(new[]{parent},WorkType.Recycle,"",Conflict.Skip,default).JobCount,0);
                Eq(Scan(fx,sink).Groups.Count,0);Eq(sink.Moved,0);Eq(db.Jobs().Count,prior);Eq(db.Spending().Requests,0);
                Require(files.All(File.Exists));
                Console.WriteLine("PROTECTED files="+files.Length+" included=0 operations=0 modelRequests=0");
            });
        }
    }
}
