using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void InsightTests()
        {
            var disk=Ntfs.VolumeAt(Root);
            var root=Dir("模拟资料盘");var video=Dir(@"模拟资料盘\旅行影像");var archive=Dir(@"模拟资料盘\离线安装包");
            var small=Dir(@"模拟资料盘\旅行影像\原片");var program=Dir(@"模拟资料盘\应用本体");
            var project=Dir(@"模拟资料盘\建模工程");var secret=Dir(@"模拟资料盘\.ssh");
            var shader=Dir(@"模拟资料盘\D3DSCache");
            const int m=1024*1024;
            var pic=Blob(video,"日落.mov",3*m);
            var copy=Blob(small,"另一机位.mov",3*m);
            var altered=Blob(small,"末尾不同.mov",3*m);
            using(var f=new FileStream(altered,FileMode.Open,FileAccess.Write)){f.Seek(-1,SeekOrigin.End);f.WriteByte(254);}
            var keep=Blob(small,"保留.mov",3*m);Blob(program,"程序素材.mov",3*m);
            Blob(shader,"图形缓存.mov",3*m);Blob(secret,"私人数据.mov",3*m);
            var links=Blob(video,"两处引用.mov",3*m);Require(CreateHardLinkW(Path.Combine(small,"同一实体.mov"),links,IntPtr.Zero));
            Blob(archive,"备份 2026.zip",4*m);Blob(archive,"项目说明.txt",2048);
            Blob(project,"模型.blend",2*m);Blob(project,"参考贴图.png",m);
            string big=Path.Combine(video,"海边的一天.mp4");
            using(var output=new FileStream(big,FileMode.CreateNew,FileAccess.Write))
            {
                byte[] block=new byte[m];new Random(84).NextBytes(block);
                for(int i=0;i<103;i++)output.Write(block,0,block.Length);
            }
            var snap=new Snapshot{Volumes={disk},Apps={Fixture("影像工具",program,disk)}};
            var db=new Store(Dir("空间趋势验证"));db.Tag(Ntfs.TryTag(keep),keep,"保留");
            var index=new FileIndex(db);
            void Update()=>snap=index.Update(snap,disk.Id,db.Preferences(),default,full:true,testRoot:root);
            Update();
            var first=snap.Drive(disk.Id);
            InsightResult Items(string tab,long min=m)=>index.Insights(snap,VolumeScreen.EveryDisk,tab,min,default);
            Case("SA01 • 大文件与嵌套目录、安装介质、带阈值的索引读取",()=>
            {
                var data=Items("large",100*m);Eq(data.Items.Count,1,string.Join("；",data.Notes));Eq(data.Items.First().Path,big);
                var folders=Items("folders");Require(folders.Items.Any(x=>Ntfs.Same(x.Path,video)&&x.Size>=100*m),string.Join(" ",folders.Notes));
                var archives=Items("archives");Require(archives.Items.Any(x=>x.Path.EndsWith(".zip")));
                var kept=Items("large").Items.Single(x=>x.Path==keep);Require(kept.Kept);
                var move=Items("move");
                Require(move.Items.Any(x=>x.Path==big),"普通文件未出现在迁移核对 "+string.Join(" ",move.Notes)+" 跳过 "+move.Skipped);
                Require(!move.Items.Any(x=>x.Path==links || x.Path==keep || x.Path.Contains("图形缓存")||x.Path.Contains("应用本体")||x.Path.Contains(".ssh")));
                var absent=index.Insights(snap,"off", "large",m,default);Eq(absent.SelectedVolumes,0);
            });
            Case("SA02 • 同长度异内容不合并，硬链接、受保护位置与保留项排除",()=>
            {
                var candidates=Items("duplicates");
                var verified=index.ResolveDuplicates(snap,candidates,default);
                Eq(verified.Sets,1);Eq(verified.Items.Count,2);
                Require(verified.Items.Any(x=>x.Path==pic) && verified.Items.Any(x=>x.Path==copy));
                Require(verified.Items.All(x=>x.Group!=null && x.Name!=Path.GetFileName(altered)));
                Require(verified.CheckedBytes>=9*m);Eq(db.Jobs().Count,0);
                using var stop=new CancellationTokenSource();stop.Cancel();
                Blocked(()=>index.ResolveDuplicates(snap,candidates,stop.Token));
                File.AppendAllText(copy,"change");
                Eq(index.ResolveDuplicates(snap,candidates,default).Sets,0);
            });
            Case("SA03 • 真实扫描生成可比较记录，归属刷新不伪造历史，暂停设置生效",()=>
            {
                var points=index.SpacePoints(first,default);Eq(points.Count,1);
                Blob(video,"第二天镜头.mp4",5*m);
                Update();points=index.SpacePoints(snap.Drive(disk.Id),default);
                Require(points.Count>1);var changes=SpaceHistory.Compare(points[1],points[0],"dir");
                Require(changes.Any(c=>c.Item.Name=="旅行影像"&&c.Delta>=5*m),"缺少一级目录真实增量");
                var earlier=points[1];var latest=points[0];Require(SpaceHistory.Comparable(earlier,latest));
                Require(!SpaceHistory.Comparable(latest,earlier));
                db.Toggle("pauseSpaceHistory",true);Update();Eq(index.SpacePoints(first,default).Count,points.Count);
                db.Toggle("pauseSpaceHistory",false);
                var previous=SpaceHistory.Sample(first);previous.Root=program;Require(!SpaceHistory.Comparable(previous,latest));
                var oldest=points.Last();
                using var sql=index.Write();sql.Begin();
                for(int i=0;i<60;i++)
                {
                    var t=new SpaceSample{Root=oldest.Root,Time=oldest.Time-TimeSpan.TicksPerDay*(60-i),Total=oldest.Total,Used=oldest.Used};
                    SpaceHistory.Save(sql,"retention",t);
                }
                SpaceHistory.Save(sql,"retention",oldest);
                Require(sql.Long("SELECT count(*) FROM space_points WHERE vol='retention'")<=46);
                sql.Commit();
            });
            Case("SA07 • 曾有登记且物理身份匹配的目录才进入旧安装位置核对",()=>
            {
                var known=index.SpacePoints(first,default).First().Installs;
                Require(known.Any(x=>x.Key==Ntfs.TryTag(program)),"缺少历史安装目录");
                Eq(Items("former").Items.Count,0);
                snap.Apps.Clear();Update();
                var prior=Items("former");Eq(prior.Items.Count,1);
                Require(prior.Items.Single().Protected && prior.Items.Single().Path==program);
                Directory.Move(program,Path.Combine(root,"旧位置"));
                Directory.CreateDirectory(program);Blob(program,"同名新目录.png",2*m);
                Update();Require(Items("former").Items.All(x=>!Ntfs.Same(x.Path,program)));
            });
            var app=IsolatedApp();var w=QAWindow(db);
            try
            {
                var d=w.Data.Drive(disk.Id);
                // 仅用于预览趋势图的模拟数据，写入本批独立测试库。
                using(var sql=index.Write())
                {
                    sql.Begin();sql.Exec("DELETE FROM space_points WHERE vol=$0",d.Id);
                    long gb=1L<<30;
                    for(int j=0;j<6;j++)
                    {
                        var sample=new SpaceSample{Root=d.IndexRoot,Time=DateTime.Today.AddDays(j-5).AddHours(11).ToUniversalTime().Ticks,
                            Total=512*gb,Used=(290+j*4+(j%3)*3)*gb,Available=(512-290-j*4-(j%3)*3)*gb,Counted=(284+j*4+(j%3)*3)*gb};
                        void Add(string name,long k)=>sample.Items.Add(new SpaceCounter{Group="category",Id=name,Name=name,Size=k*gb});
                        Add("项目",42+j*5);Add("应用",76-j);Add("游戏",120);Add("媒体",46+(j%3)*3);
                        SpaceHistory.Save(sql,d.Id,sample);
                    }
                    sql.Commit();
                }
                d.Label="示例工作盘";d.Total=512L<<30;d.Free=d.Available=196L<<30;d.LastMeasuredUsed=316L<<30;
                d.Measured=310L<<30;d.NeedsCheck=false;d.CheckNote="示例数据";d.Breakdown.Clear();
                d.Breakdown.AddRange(new[]{new StoragePart{Owner="game-demo",Kind=Kind.Game,Title="深空航线",Bytes=120L<<30},
                    new StoragePart{Owner="app-demo",Kind=Kind.App,Title="青鸟 Studio",Bytes=71L<<30},
                    new StoragePart{Owner="project-demo",Kind=Kind.Project,Title="湖畔小屋",Bytes=67L<<30},
                    new StoragePart{Owner="media-demo",Kind=Kind.Media,Title="旅行原片",Bytes=52L<<30}});
                w.Home.Surface.SelectDrive(d.Id);
                w.Width=1360;w.Height=820;Pump();
                ComboBox Select(string name)=>Descendants<ComboBox>(w.PaneContent).First(x=>AutomationProperties.GetName(x)==name);
                bool Has(string text)=>Descendants<TextBlock>(w.PaneContent).Any(x=>x.Text.Contains(text));
                Button Find(string text)=>Descendants<Button>(w.PaneContent).First(x=>AutomationProperties.GetName(x)==text);
                Case("SA04 • 区间、缺少历史、手选起止时间与摘要图表",()=>
                {
                    Click(w.Home.Surface.GrowthLink);SpinUntil(()=>Has("已用变化"));
                    Select("起始扫描记录").SelectedIndex=5;Pump();Require(Has("变化明细"));Shot(w.Frame,"space-growth");
                    Select("比较周期").SelectedIndex=3;Pump();Require(Has("没有覆盖这个时段"));
                    Select("比较周期").SelectedIndex=1;Pump();Require(Has("变化明细"));
                    w.HideDrawer();
                });
                Case("SA05 • 从大文件到定位再返回，显示小窗与更多工具",()=>
                {
                    w.ShowSpaceTool("large",d.Id);SpinUntil(()=>Has("海边的一天.mp4"));Pump();
                    Click(Find("海边的一天.mp4"));Pump();Click(Find("在文件整理中定位"));
                    SpinUntil(()=>w.Current==PageId.Files && w.Files.Listing.Items.Cast<FileRow>().Any(x=>x.Highlight));Eq(w.Files.Listing.SelectedItems.Count,0);
                    Click(w.Files.ReturnAnalysis);SpinUntil(()=>w.Current==PageId.Home && Has("海边的一天.mp4"));
                    w.HideDrawer();w.Width=840;w.Height=545;Click(w.Home.Surface.MoreTools);Pump();Shot(w.Frame,"more-narrow");
                    w.Width=1360;w.Height=820;Pump(180);Shot(w.Frame,"space-tools");w.HideDrawer();
                });
                Case("SA06 • 查重先预览、手动确认才读文件，无文件操作记录",()=>
                {
                    w.ShowSpaceTool("duplicates",d.Id);SpinUntil(()=>Has("同长度候选"));
                    Select("最小占用").SelectedIndex=0;
                    SpinUntil(()=>Descendants<Button>(w.PaneContent).Any(x=>(x.Content as string)?.StartsWith("确认在本机")??false));
                    Click(Descendants<Button>(w.PaneContent).First(x=>(x.Content as string)?.StartsWith("确认在本机")??false));
                    SpinUntil(()=>Has("已校验"));Require(db.Jobs().Count==0);w.HideDrawer();
                });
            }
            finally{w.ForceExit();Pump();app.Shutdown();}
        }
    }
}
