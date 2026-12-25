using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 仅用于发布图和布局断言，图中所有项目、安装路径、对象 ID 和读数都是虚构的。
        private static void Gallery()
        {
            var app=IsolatedApp();
            var data=ReferenceData();AttachPreviewIcons(data);
            var selected=data.Volumes[2];
            var db=new Store(Dir("界面样例"));
            db.SaveSnapshot(data);
            var win=QAWindow(db);var ui=win.Home.Surface;
            long Size(double gb)=>(long)Math.Round(gb*(1L<<30));
            try
            {
                selected=win.Data.Volumes[2];selected.Removable=false;selected.Label="工作盘";
                selected.Generation=1;selected.IndexRoot=selected.Root;selected.SweepTime=DateTime.Today.AddHours(12).AddMinutes(28).ToUniversalTime().Ticks;
                selected.Breakdown.Clear();selected.Available=selected.Free=Size(214.5);
                selected.IndexError=null;selected.NeedsCheck=false;
                void Add(string kind,string label,string role,double size)
                {
                    selected.Breakdown.Add(new StoragePart{Kind=kind,Title=label,Role=role,Reason=role+" · 界面样例",Owner="demo-"+label,
                        Bytes=Size(size),Files=43,Path=selected.Root+@"工作室\"+label});
                }
                Add(Kind.Game,"深空航线","游戏本体",108.8);
                Add(Kind.Game,"雪原行动","游戏本体",79.8);
                Add(Kind.Game,"星河远征","游戏本体",56.4);
                Add(Kind.Game,"穿越海峡","游戏本体",42.5);
                Add(Kind.App,"青鸟 Studio","应用本体",76.2);
                Add(Kind.App,"光帧剪辑 Pro","应用数据",44.8);
                Add(Kind.Project,"海边的一天","剪辑工程",72.5);
                Add(Kind.Project,"湖畔小屋","建模工程",56.4);
                Add(Kind.Project,"相册工具","开发工程",27.6);
                Add(Kind.Project,"春日海报","设计工程",16.2);
                Add(Kind.Project,"材质实验室","AI 工作流",13.6);
                Add(Kind.Project,"个人作品集","网页工程",8.7);
                Add(Kind.Project,"四季影像","剪辑归档",6.5);
                Add(Kind.Project,"光影工作室","工程数据库",3.7);
                Add(Kind.Media,"公共素材库","公共素材库",92.4);
                Add(Kind.Docs,"设计文档","文档",8.2);
                Add(Kind.Downloads,"下载","下载与安装包",13.6);
                Add(Kind.Archive,"归档","备份与归档",39.2);
                Add(Kind.System,"系统文件","系统",8.9);
                Add(Kind.Shared,"共用安装目录","共用安装目录",10.5);
                Add(Kind.Pending,"待核对位置","归属不明",11.0);
                selected.Measured=selected.Breakdown.Sum(x=>x.Bytes);
                selected.PendingBytes=Size(11);selected.Shared=Size(10.5);
                Require(selected.Measured<selected.Used);
                ui.SelectDrive(selected.Id);win.Width=1360;win.Height=720;Pump(280);
                Case("UI-08 • 七类个人内容和 Windows 系统、窄窗、黑白、缩放与工具栏命中",()=>
                {
                    foreach(bool night in new[]{false,true})
                    {
                        if(Desk.Dark!=night)ui.ToggleNight();
                        foreach(var (w,h) in new[]{(840,545),(1360,720),(1920,1020)})
                        {
                            win.Width=w;win.Height=h;Pump(145);
                            foreach(string category in new[]{"",Kind.Project})
                            {
                                ui.Level=category;ui.Render(false);Pump(135);CheckMap(ui,3);
                                Eq(ui.Map.Tiles.Sum(x=>x.Node.Bytes??0),category==""?ui.Map.Data.PrimaryBytes:ui.Map.Group.Bytes.Value);
                                if(category=="")
                                {
                                    Eq(ui.Map.Tiles.Count,8);
                                    var system=ui.Map.Tiles.Single(t=>t.Node.Name==Kind.System);
                                    Eq(system.Node.Bytes,Size(8.9));
                                    Require(MapSelection.FromTile(selected,system.Node)==null);
                                    Require(ui.Map.Tiles.All(t=>Kind.OnHome(t.Node.Name)));
                                    Eq(ui.Map.Data.PrimaryBytes+ui.Map.Data.AccountingOnly.Sum(n=>n.Bytes??0),selected.Used);
                                }
                                Require(ui.Map.Tiles.All(t=>t.ActualWidth>=38 && t.ActualHeight>=31));
                                foreach(var b in new[]{ui.FilesButton,ui.RefreshButton,ui.SearchButton,ui.OptionButton})
                                {
                                    var pt=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),win);
                                    Require(Ui.Parent<MapButton>(win.InputHitTest(pt) as DependencyObject)==b);
                                }
                                if(w==1360)Shot(win.Frame,"release-"+(night?"dark":"light")+(category==""?"-home":"-projects"));
                                if(w==840 && night && category=="")Shot(win.Frame,"release-compact");
                                if(w==1360 && category==Kind.Project)
                                {
                                    var t=ui.Map.Tiles.First(x=>x.Node.Name=="春日海报");
                                    var intent=MapSelection.FromTile(selected,t.Node);
                                    Require(intent!=null);
                                    var dest=ui.DiskTabs.Children.OfType<MapButton>().First(x=>((Volume)x.Tag).Id!=selected.Id && ((Volume)x.Tag).CanChange);
                                    try
                                    {
                                        ui.ShowMoveLift(intent,t,new Point(320,188));
                                        ui.HoverTarget(dest);
                                        Shot(win.Frame,night?"release-move-dark":"release-move-light");
                                    }
                                    finally{ui.ClearLift();}
                                }
                            }
                        }
                    }
                });
                Case("A14a • 主页直接查看其他已用与卷差额、原始字节、缩放与无操作权限",()=>
                {
                    selected.LastSeen=selected.SweepTime;
                    selected.LastIncremental=selected.SweepTime;
                    selected.LastFull=selected.SweepTime-TimeSpan.FromMinutes(21).Ticks;
                    selected.Revision=16;selected.LastScopeCount=3;
                    selected.Skipped=8;selected.Files=536421;
                    selected.Capacity=new DiskCapacity{Native=true,Reserved=Size(4.5),StorageReserve=Size(4.1),CallerTotal=selected.Total};
                    selected.Footprint=new ManagerFootprint{At=selected.SweepTime,Index=Size(.69),Main=Size(.012),Journals=Size(.004),Archives=Size(.002)};
                    selected.Packages=new PackageCoverage{CheckedAt=selected.SweepTime,Registered=40,Covered=40,Supplemental=32,Files=13074,Bytes=Size(2.46)};
                    selected.Changes=new VolumeChanges{FromGeneration=1,FromRevision=15,ComparedAt=selected.SweepTime,Mode="增量核对",Comparable=true,
                        NewFiles=6,NewBytes=Size(1.2),Moved=3,GoneFiles=1,GoneBytes=Size(.24),Reassigned=2,ReassignedBytes=Size(.1),PendingChange=-Size(.1),ReservedChange=0,UsedChange=Size(.96)};
                    foreach(bool dark in new[]{false,true})
                    {
                        if(Desk.Dark!=dark)ui.ToggleNight();
                        foreach(double scale in new[]{1d,1.25,1.5})
                        {
                            win.Width=scale==1?1360:840;win.Height=scale==1?810:545;ui.Level="";ui.Render(false);Pump(150);
                            Require(!ui.Map.Tiles.Any(t=>t.Node.Name==Kind.Residual));Click(ui.Map.OtherUsed);
                            Pump(110);
                            Require(win.Shade.IsVisible && win.PaneTitle.Text.Contains("核对"));
                            var labels=Descendants<TextBlock>(win.PaneContent).Select(t=>t.Text).ToArray();
                            Require(labels.Any(x=>x.Contains("差额")) && labels.Any(x=>x.Contains("字节")) && labels.Any(x=>x.Contains("已找到，尚未分类")));
                            Require(labels.Any(x=>x.Contains("还没查明来源的空间")) && labels.Any(x=>x.Contains("不代表可以腾出的空间")));
                            Eq(ui.Map.Data.Group(Kind.System).Bytes,Size(8.9)+Size(4.5));
                            Require(!Descendants<Button>(win.Drawer).Any(x=>AutomationProperties.GetName(x).Contains("清理")));
                            Require(win.Drawer.ActualWidth<=win.ActualWidth && win.PaneScroll.ScrollableHeight>0);
                            if(scale==1)Shot(win.Frame,"release-balance-"+(dark?"dark":"light"));
                            if(scale==1.5 && dark)Shot(win.Frame,"release-balance-compact",scale);
                            win.HideDrawer();
                        }
                    }
                    // 独立的说明示例，复现反馈截图中的数值，不根据该数字猜测具体文件。
                    if(Desk.Dark)ui.ToggleNight();
                    win.Width=1360;win.Height=835;Pump(160);
                    var example=selected.Copy();
                    example.Available=example.Free=example.Total-example.Measured-example.Capacity.Reserved.Value-example.Footprint.Additional-Size(46.99);
                    Eq(new GapReview(new[]{example}).Unknown,Size(46.99));
                    var before=selected.Free;
                    selected.Available=selected.Free=example.Free;ui.Reload();Pump(200);
                    win.ShowBalance(selected);Pump(160);
                    Require(Descendants<TextBlock>(win.PaneContent).Any(t=>t.Text=="46.99 GiB"));
                    Shot(win.Frame,"gap-example");win.HideDrawer();
                    selected.Free=selected.Available=before;ui.Reload();Pump(100);
                    var negative=selected.Copy();negative.Measured=negative.Used+4096;
                    win.ShowBalance(negative);Pump(120);
                    Require(Descendants<TextBlock>(win.PaneContent).Any(x=>x.Text.Contains("计量不一致")));
                    win.HideDrawer();
                    Eq(db.Jobs().Count,0);
                });
                Case("UI-09 • 项目角色和真实位置分别显示，分页行可操作",()=>
                {
                    if(Desk.Dark)ui.ToggleNight();
                    win.Width=1360;win.Height=720;ui.Level=Kind.Project;ui.Render(false);Pump(190);
                    var frame=new NavFrame{Volume=selected.Id,Generation=1,Category=Kind.Project,Owner="demo-海边的一天",Key="example",Label="海边的一天",
                        Path=@"E:\工作室\海边的一天",Bytes=Size(72.5),Size=11};
                    var page=new AnalysisPage{Note=@"仅本分类计入 72.5 GiB  ·  E:\工作室\海边的一天"};
                    foreach(var (name,role,amount) in new[]{("原始素材","原始素材",41.2),("ProxyMedia","代理媒体",13.4),("CacheClip","渲染缓存",8.7),
                        ("成片","导出成品",5.4),("工程备份","工程备份",2.3),("音乐与音效","原始素材",1.36),("海边的一天.drp","工程文件",.14)})
                        page.Items.Add(new AnalysisRow{Volume=selected.Id,Name=name,Directory=!name.EndsWith(".drp"),Category=Kind.Project,Role=role,Bytes=Size(amount)});
                    page.Total=page.Items.Count;
                    ui.Browse(frame);Pump(110);
                    ui.PaintPage(frame,page);
                    Pump(120);
                    Require(Descendants<Button>(ui.ReadingArea).Count(x=>x.Tag is AnalysisRow)==7);
                    foreach(var row in Descendants<Button>(ui.ReadingArea).Where(r=>r.Tag is AnalysisRow))
                        Require(row.ActualHeight>28 && row.TranslatePoint(new Point(0,row.ActualHeight),win.Frame).Y<=win.Frame.ActualHeight);
                    Shot(win.Frame,"release-project-detail");
                    var cache=page.Items.Single(r=>r.Name=="CacheClip");
                    cache.Path=@"E:\工作室\海边的一天\CacheClip";cache.Owner=frame.Owner;
                    win.InspectLocation(cache);Pump();Shot(win.Frame,"release-usage");win.HideDrawer();
                    Require(UsesSystemHistory(win) && db.Jobs().Count==0);
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
