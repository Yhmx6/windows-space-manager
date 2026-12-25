using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void EvidenceTests()
        {
            DedicatedDataTests();
            using var db=new Store(Dir("核实规则库"));
            var index=new FileIndex(db);
            string root=Dir("登记与附属数据");
            string D(string relative)=>MakeFolder(root,relative);
            string B(string relative,string name)=>Blob(D(relative),name,4096);
            var v=Ntfs.VolumeAt(root);
            var snapshot=new Snapshot{Volumes={v}};
            var paths=new ClassificationAreas(D("Profile"),D("ProgramData"),D("Program Files"));
            foreach(var (title,exe,publisher) in new[]{
                ("微信","Weixin.exe","腾讯"),("QQ","QQ.exe","腾讯"),("Figma","Figma.exe","Figma, Inc."),
                ("Antigravity 2.42.0","Antigravity.exe","Google"),("Filee","Filee.exe","Filee contributors"),
                ("NVIDIA 图形驱动程序 621.47","nvapp.exe","NVIDIA"),("DaVinci Resolve","Resolve.exe","Blackmagic Design"),
                ("鹰角启动器","Launcher.exe","Hypergryph"),("PyCharm 2026.2.3","pycharm64.exe","JetBrains s.r.o."),
                ("微信输入法","wetype_server.exe","腾讯"),("BrownDust2","BrownDust2Starter.exe","Neowiz")})
            {
                var app=new Installed{Id=Info.Id(title),Name=title,Publisher=publisher,Exe=B("登记\\"+title,exe),Kind="桌面应用"};
                snapshot.Apps.Add(app);
            }
            var samples=new List<(string Path,string Category,string Role)>();
            var falseSamples=new List<string>();
            void Mark(string dir,string title,string role,string[] folders,string[] files,string category=Kind.App,string file="受保护.bin")
            {
                foreach(string leaf in folders)D(Path.Combine(dir,leaf));
                foreach(string f in files)B(dir,f);
                samples.Add((B(dir,file),category,role));
                // 在其他位置复刻名称。即使目录词相同也不构成安装证据。
                falseSamples.Add(B("文档\\对照位置\\"+Path.GetFileName(dir)+"\\"+title,"普通.bin"));
            }
            const string roaming=@"Profile\AppData\Roaming\", local=@"Profile\AppData\Local\", low=@"Profile\AppData\LocalLow\";
            Mark(roaming+@"Tencent\xwechat","微信","微信组件与账户资料",new[]{"XPlugin","xplayer","config","ilink"},Array.Empty<string>());
            Mark(roaming+"QQEX","QQEX","QQEX 账户组件",new[]{"users","Features","Network","IndexedDB"},Array.Empty<string>());
            Mark(roaming+"QQ","QQ","QQ 配置与会话",new[]{"qqex","auth","Partitions","security"},Array.Empty<string>());
            const string video=@"Profile\AppData\ACLOS\aclos-highlight\123456";
            Mark(video,"ACLOS","高光编辑资料",new[]{"cover","record","edit","snapshot"},Array.Empty<string>());
            string mp4=B(video+@"\record","示例.mp4");
            Mark(@"ProgramData\Profile\Figma","Figma","版本与安装组件",new[]{"packages","app-126.10.10"},new[]{"Figma.exe","Update.exe"});
            Mark(@"ProgramData\Microsoft\Windows Defender","Defender","系统安全组件",
                new[]{"Platform","Definition Updates","Payloads","Snapshots"},Array.Empty<string>(),Kind.System);
            Mark(local+"antigravity-updater","Antigravity","更新与回滚组件",new[]{"pending"},
                new[]{"installer.exe",@"pending\update-info.json",@"pending\Antigravity-x64.exe"});
            Mark(local+@"Programs\CumoraLocal\0.1.0","Cumora","本地应用组件",new[]{"resources","locales"},
                new[]{"Cumora AI聊天群.exe","electron_wer.dll"});
            Mark(local+@"Programs\Filee.old-2.2.0","Filee","旧版程序线索",new[]{"engines"},new[]{"Filee.exe","Filee.Core.dll","Filee.runtimeconfig.json"});
            Mark(@"Program Files\NVIDIA Corporation\Installer2","NVIDIA","驱动安装维护",
                new[]{"InstallerCore","Display.Driver."+Guid.NewGuid().ToString("B")},Array.Empty<string>());
            Mark(@"Profile\.cache\puppeteer\chrome-headless-shell\155.0.8059.39\chrome-headless-shell-win64","Puppeteer","自动化浏览器运行环境",
                new[]{"locales"},new[]{"chrome-headless-shell.exe","icudtl.dat"});
            Mark("jdk-21.0.13+9","JDK","JDK 运行与编译环境",new[]{"jmods","lib","bin","include"},
                new[]{"release",@"bin\java.exe",@"bin\javac.exe"});
            Mark(local+@"Microsoft\Windows\Explorer","Explorer","图标与缩略图索引",Array.Empty<string>(),
                new[]{"iconcache_32.db","thumbcache_96.db"},Kind.System);
            Mark(@"ProgramData\Blackmagic Design\DaVinci Resolve","Resolve","剪辑软件支持组件",
                new[]{"Support","Fusion","Preferences"},Array.Empty<string>());
            Mark(low+@"Hypergryph\Endfield","终末地","客户端与账户资料",new[]{"ClientData","sdkdata","sdklogs"},Array.Empty<string>(),Kind.Game);
            Mark(local+@"JetBrains\PyCharm2026.2_old_caches_0001","PyCharm","开发工具索引与本地历史",
                new[]{"LocalHistory","index","python_stubs"},Array.Empty<string>());
            Mark(local+@"JetBrains\Daemon","JetBrains","共享开发工具服务",new[]{"bundles","cache","data","logs"},Array.Empty<string>());
            Mark(low+@"Tencent\WeType","WeType","输入法词典与本机资料",new[]{"Dict","ImeDir","MMKV","Business_Server"},Array.Empty<string>());
            Mark(@"ProgramData\Tencent\WeType","WeType 服务","输入法维护组件",new[]{"patch","patch_reports"},
                new[]{"server_config.ini","system_core_deploy.log"});
            Mark(local+@"D3DSCache\01234567890","Direct3D","着色器缓存（只读）",Array.Empty<string>(),new[]{"A.idx","A.val"},Kind.System);
            Mark(local+@"NVIDIA\GLCache\0123456789abcdef0123456789abcdef\0123456789abcdef","GLCache","着色器缓存（只读）",
                Array.Empty<string>(),new[]{"1.bin","1.toc"});
            Mark(local+@"Programs\Python\Python313","Python","开发运行环境",new[]{"DLLs","Lib"},new[]{"python.exe","pythonw.exe"});
            string unity=@"普通独立目录";
            string[] unityFiles={"星球.exe","UnityPlayer.dll",@"星球_Data\boot.config",@"星球_Data\globalgamemanagers"};
            Mark(unity,"Unity","独立 Unity 应用",new[]{"星球_Data","MonoBleedingEdge"},unityFiles);
            Mark("BrownDust2","专用优先","游戏本体",new[]{"BrownDust2_Data","MonoBleedingEdge"},
                new[]{"BrownDust2.exe","UnityPlayer.dll",@"BrownDust2_Data\boot.config",@"BrownDust2_Data\globalgamemanagers"},Kind.Game);
            D(@"开发仓库\.git");D(@"开发仓库\星球_Data");D(@"开发仓库\MonoBleedingEdge");
            foreach(var name in unityFiles)B("开发仓库",name);
            var repo=B("开发仓库","项目数据.bin");
            var otherGame=B(low+@"Hypergryph\OtherGame","资料.bin");
            D(low+@"Hypergryph\OtherGame\ClientData");D(low+@"Hypergryph\OtherGame\sdkdata");D(low+@"Hypergryph\OtherGame\sdklogs");
            string fake=B(@"其他\AppData\Roaming\Tencent\xwechat","同名.bin");
            foreach(var label in new[]{"config","XPlugin","xplayer","ilink"}) D(@"其他\AppData\Roaming\Tencent\xwechat\"+label);
            var version=B(local+@"Programs\Filee.old-2.0.0","Filee.exe");
            var unrelated=B("jdk-21","release");
            var wrong=B(@"Profile\.cache\puppeteer\chrome\文档\chrome-win64","chrome.exe");
            Snapshot Update(bool full=false, string[] changed=null,bool metadata=false)=>index.Update(snapshot,v.Id,db.Preferences(),default,
                full:full,changed:changed,testRoot:root,metadataOnly:metadata,areas:paths);
            snapshot=Update(true);
            Volume Current()=>snapshot.Drive(v.Id);
            IndexedDetail Detail(string file)=>index.Detail(Current(),Ntfs.TryTag(file),file);
            long measured=Current().Measured,files=Current().Files;
            Case("A09a • 十六组核心证据和八个补充样本，前台归属与程序保护独立",()=>
            {
                var guard=new FilePolicy(snapshot,db.DirectoryPath);
                foreach(var item in samples)
                {
                    var actual=Detail(item.Path);
                    Eq(actual.Role,item.Role,item.Role);
                    Eq(actual.Category,item.Category,item.Role);
                    Require(guard.ProtectedReason(item.Path)!="",item.Role);
                }
                var movie=Detail(mp4);
                Eq(movie.Role,"个人录像");Eq(movie.Category,Kind.Media);Require(movie.Related.Contains("ACLOS"));
                Eq(Detail(repo).Category,Kind.Project);
                Require(Detail(otherGame).Owner!=Detail(samples[14].Path).Owner);
                Eq(Detail(samples[14].Path).Title,ProductCatalog.Endfield);
                Eq(db.Jobs().Count,0);
                Console.WriteLine("POSITIVE verified="+samples.Count+" allocation="+measured+" files="+files);
            });
            Case("A09b • 同名假目录、跨产品、缺少结构与不伪装成可清理缓存",()=>
            {
                falseSamples.AddRange(new[]{fake,otherGame,version,unrelated,wrong});
                foreach(var f in falseSamples) Eq(Detail(f).Category,Kind.Pending,f);
                foreach(var f in samples.Take(4).Concat(samples.Skip(14).Take(1)))
                    Eq(index.ReviewCandidates(snapshot,v.Id,"deep",0,1,default,Ntfs.TryTag(Path.GetDirectoryName(f.Path))).Length,0);
                Console.WriteLine("NEGATIVE falsePositive=0 cases="+falseSamples.Count);
            });
            Case("A09c • 证据失效及恢复、批次撤销、手工更正不能解除保护",()=>
            {
                var file=samples[11].Path;
                string exe=Path.Combine(Path.GetDirectoryName(file),@"bin\javac.exe");
                string bin=Path.GetDirectoryName(exe);
                File.Move(exe,exe+".old");snapshot=Update(changed:new[]{bin});
                Eq(Detail(file).Category,Kind.Pending);
                File.Move(exe+".old",exe);snapshot=Update(changed:new[]{bin});
                Eq(Detail(file).Role,"JDK 运行与编译环境");
                var choice=Detail(mp4);
                var correction=new ReviewRule{Kind=Kind.Docs,Volume=v.Id,Key=choice.Key,Owner="manual-1",Title="合成纠正",Batch=RunId};
                db.SaveReviews(new[]{correction});snapshot=Update(metadata:true);
                Eq(Detail(mp4).Category,Kind.Docs);
                Require(new FilePolicy(snapshot,db.DirectoryPath).ProtectedReason(mp4)!="");
                db.UndoReviews(RunId);snapshot=Update(metadata:true);
                Eq(Detail(mp4).Category,Kind.Media);Eq(Current().Files,files);Eq(Current().Measured,measured);
                Eq(db.Jobs().Count,0);
            });
        }
    }
}
