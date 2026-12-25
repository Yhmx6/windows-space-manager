using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 文件为随机字节，所有标题和标记均为公开产品或合成反例。没有用户索引副本。
        private static void ProductTests()
        {
            using var db=new Store(Dir("归属回归库"));
            var index=new FileIndex(db);
            string root=Dir("产品样本");
            string D(string path)=>MakeFolder(root,path);
            string Add(string path,string name,int bytes=4096)=>Blob(D(path),name,bytes);
            var disk=Ntfs.VolumeAt(root);
            var prefs=db.Preferences();
            var snap=new Snapshot{Volumes={disk}};
            Installed InstalledProduct(string title,string publisher,string exe,string relative,bool registerRoot)
            {
                var item=new Installed{Id=Info.Id(title),Name=title,Publisher=publisher,Exe=Add(relative,exe),Kind="桌面应用",Source="测试登记"};
                if(registerRoot)item.Roots.Add(new RootInfo{Path=D(relative),VolId=disk.Id,Role="应用本体",Source="本机安装登记"});
                snap.Apps.Add(item);return item;
            }
            var brown=InstalledProduct("BrownDust2","Neowiz","BrownDust2Starter.exe","BrownDust2Starter",true);
            var music=InstalledProduct("网易云音乐","网易公司","cloudmusic.exe","CloudMusic",false);
            var hyper=InstalledProduct("鹰角启动器","Hypergryph","Launcher.exe","Hypergryph Launcher",true);
            var nte=InstalledProduct("异环","Perfect World","NTELauncher.exe","Neverness To Everness",true);
            var silver=InstalledProduct("白银之城","HappyElements","Launcher.exe","SilverPalaceLauncherCN",true);
            string game=@"Browndust2\BrownDust2_173";
            Add(game,"BrownDust II.exe");Add(game,"UnityPlayer.dll");
            Add(game+@"\BrownDust II_Data\Managed","Game.dll",32768);
            Add(game+@"\BrownDust II_Data","画面.png",8192);
            foreach(var ch in new[]{'a','b','c'})Add(@"Gamfs_BrownDust II\"+new string(ch,32),"data",16384);
            Add("CloudMusic","cloudmusic.dll",12288);Add(@"CloudMusic\package","ui.png");
            string cache=@"其他位置\cloudmusic\Cache";
            Add(cache,"模拟.uc",65536);Add(cache,"模拟.uc.idx");Add(cache,"模拟.uc.info");
            Add(cache,"我的歌.mp3");Add(cache,"私人.ncm");Add(cache,"保留.dat");
            Add(@"Hypergryph Launcher\games\Arknights Endfield","Endfield.exe");
            Add(@"Hypergryph Launcher\games\Arknights Endfield","UnityPlayer.dll");
            Add(@"Hypergryph Launcher\games\Arknights Endfield\Endfield_Data","base.pak",131072);
            Add(@"Neverness To Everness\hd","content.pak",262144);
            Add(@"SilverPalaceLauncherCN\Silver Palace","SilverPalaceClient.exe");
            Add(@"SilverPalaceLauncherCN\Silver Palace\Engine","core.dll",65536);
            Add(@"文档\异环","备忘录.txt");Add(@"文档\CloudMusic","notes.md");
            Add(@"文档\CloudMusic\Cache","报告.pdf");Add(@"文档\BrownDust2","影片.mov");
            Add(@"开发样本\CloudMusic","cloudmusic.exe");Add(@"开发样本\CloudMusic","cloudmusic.dll");
            D(@"开发样本\.git");
            Add(@"文档\Gamfs_BrownDust II","notes.txt");Add(@"文档\Silver Palace","攻略.txt");
            Add(@"文档\Hypergryph Launcher","Launcher.exe");
            string aliasDir=@"Browndsut2";
            Add(aliasDir,"BrownDust2.exe");Add(aliasDir,"UnityPlayer.dll");D(aliasDir+@"\BrownDust2_Data");
            string falseUnity=@"独立设计工具"; Add(falseUnity,"UnityPlayer.dll");D(falseUnity+@"\Editor_Data");
            Snapshot Recheck(bool full)=>index.Update(snap,disk.Id,prefs,default,full:full,testRoot:root,metadataOnly:!full);
            snap=Recheck(true);
            Volume Current()=>snap.Drive(disk.Id);
            StoragePart Part(Installed item)=>Current().Breakdown.Single(x=>x.Owner==item.Id);
            IndexedDetail Fact(string file)
            {
                var path=Path.Combine(root,file);return index.Detail(Current(),Ntfs.TryTag(path),path);
            }
            Case("PR-01 • 启动器、BrownDust2 数字子目录、Gamfs 与拼写变体归到同一游戏",()=>
            {
                Eq(Part(brown).Kind,Kind.Game);
                Eq(Fact(game+@"\BrownDust II_Data\画面.png").Owner,brown.Id);
                Eq(Fact(aliasDir+@"\BrownDust2.exe").Category,Kind.Game);
                var areas=index.Connections(brown.Id);
                Eq(areas.Single(x=>x.Role=="游戏资源").Bytes,3*16384L);
                Require(areas.Any(x=>x.Role=="游戏启动器") && areas.Any(x=>x.Role=="游戏本体"));
                Eq(Part(brown).Bytes,snap.Get(brown.Id).SizeOn().Value);
            });
            Case("PR-02 • 无根网易云音乐匹配独立程序与缓存，音频和未知资料保留",()=>
            {
                Eq(Part(music).Kind,Kind.App);
                Eq(Part(music).Bytes,4096L+12288+4096+65536+4096*2);
                Eq(Fact(@"CloudMusic\package\ui.png").Owner,music.Id);
                Eq(Fact(cache+@"\模拟.uc").Role,"音乐缓存（只读）");
                Eq(Fact(cache+@"\我的歌.mp3").Category,Kind.Media);Eq(Fact(cache+@"\私人.ncm").Category,Kind.Media);
                Eq(Fact(cache+@"\保留.dat").Category,Kind.Pending);
                Require(new FilePolicy(snap,db.DirectoryPath).ProtectedReason(Path.Combine(root,cache))!="");
            });
            Case("PR-03 • 鹰角启动器及其游戏库、异环、白银之城均在游戏分类",()=>
            {
                foreach(var item in new[]{hyper,nte,silver})
                {
                    Eq(Part(item).Kind,Kind.Game);Eq(AppPurpose.Resolve(item).Name,Kind.Game);
                    Eq(Part(item).Bytes,snap.Get(item.Id).SizeOn().Value);
                    Eq(AppPurpose.Resolve(item,new Preference{Tags="应用"}).Name,Kind.App);
                }
                Eq(Fact(@"Hypergryph Launcher\games\Arknights Endfield\Endfield_Data\base.pak").Title,ProductCatalog.Endfield);
                Eq(Part(hyper).Bytes,4096L);
                Eq(Fact(@"Hypergryph Launcher\Launcher.exe").Role,"游戏启动器");
                Eq(Fact(@"SilverPalaceLauncherCN\Silver Palace\Engine\core.dll").Owner,silver.Id);
                var map=new DriveData(Current(),snap,prefs);
                Eq(map.Group(Kind.Game).Items.Length,5);Eq(map.Groups.Sum(x=>x.Bytes),Current().Used);
            });
            Case("PR-04 • 同名普通目录、游戏攻略、通用启动器与 Unity 工具不误判",()=>
            {
                Eq(Fact(@"文档\异环\备忘录.txt").Category,Kind.Docs);
                Eq(Fact(@"文档\CloudMusic\Cache\报告.pdf").Category,Kind.Docs);
                Eq(Fact(@"文档\BrownDust2\影片.mov").Category,Kind.Media);
                Eq(Fact(@"文档\Gamfs_BrownDust II\notes.txt").Category,Kind.Docs);
                Eq(Fact(@"文档\Silver Palace\攻略.txt").Category,Kind.Docs);
                Eq(Fact(@"文档\Hypergryph Launcher\Launcher.exe").Category,Kind.Pending);
                Eq(Fact(@"开发样本\CloudMusic\cloudmusic.exe").Category,Kind.Project);
                Eq(Fact(falseUnity+@"\UnityPlayer.dll").Category,Kind.Pending);
                Eq(AppPurpose.Resolve(new Installed{Name="白银之城攻略编辑器",Exe="Launcher.exe"}).Name,Kind.App);
            });
            Case("PR-05 • 仅按索引更新，按手动标签改回应用，数据量和扫描时间不变",()=>
            {
                long original=Current().Measured,g=Current().Generation,when=Current().SweepTime;
                prefs[brown.Id]=new Preference{Id=brown.Id,Tags=Kind.App};
                prefs[hyper.Id]=new Preference{Id=hyper.Id,Tags=Kind.App};
                snap=Recheck(false);Eq(Part(brown).Kind,Kind.App);Eq(Part(hyper).Kind,Kind.App);
                prefs.Clear();snap=Recheck(false);Eq(Part(brown).Kind,Kind.Game);Eq(Part(hyper).Kind,Kind.Game);
                Eq(Current().Generation,g);Eq(Current().Measured,original);Eq(Current().SweepTime,when);
                Require(index.UpToDate(snap,Current(),prefs));
            });
            Case("PR-06 • 单项 DeepSeek 摘要只含产品标准名和结构标记",()=>
            {
                string path=Path.Combine(root,game);
                var t=index.ReviewCandidates(snap,disk.Id,"deep",0,1,default,Ntfs.TryTag(path)).Single();
                Require(t.Features.owner_candidates.Contains("BrownDust2") && t.Features.markers.Contains("Unity"));
                var plan=new AnalysisQueue(db,index).Preview(DeepSeek.Default(),new[]{t});
                Require(plan.Packet.Body.Contains("BrownDust2") && !plan.Packet.Body.Contains("BrownDust2_173") && !plan.Packet.Body.Contains("产品样本"));
                Eq(db.Spending().Requests,0);Eq(db.Jobs().Count,0);
            });
        }
    }
}
