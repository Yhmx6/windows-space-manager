using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void CheckMap(VolumeScreen view,int tabs)
        {
            view.UpdateLayout();
            var map=view.Map;
            Require(map.ActualHeight>80 && map.ActualWidth>220 && map.IsVisible,"主视图不可见");
            Eq(view.DiskTabs.Children.Count,tabs);
            Require(!Descendants<ScrollViewer>(map).Any(),"主画布出现滚动区域");
            if(map.Lines!=null)
            {
                Require(map.Tiles.All(t=>t.Line && t.ActualHeight>12));
                Require(map.Tiles.Count<=map.Lines.PageSize);
                return;
            }
            var rectangles=new List<Rect>();
            double area=0;
            foreach(var tile in map.Tiles)
            {
                Rect r=tile.Spot.Square;
                Require(r.Width>0 && r.Height>0 && r.Left>=-.01 && r.Top>=-.01 && r.Right<=map.Region.Width+.01 && r.Bottom<=map.Region.Height+.01,"越界 "+r+" "+map.Region);
                Require(!rectangles.Any(a=>a.IntersectsWith(r)),"分区重叠");
                Require(tile.Spot.Slot.Contains(r));
                rectangles.Add(r);
                area+=tile.Spot.Slot.Width*tile.Spot.Slot.Height;
                Require(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(tile)));
            }
            if(rectangles.Count>0)
            {
                Require(Math.Abs(area-map.Region.Width*map.Region.Height)<.01,"分割未填满画布");
                Require(Math.Abs(map.Region.Width+map.Free.Width-map.ActualWidth)<.01);
            }
            if(map.Group!=null)
            {
                if(map.PageObjects==null)
                {
                    Eq(map.Tiles.Sum(t=>t.Node.Items.Length),map.Group.Items.Length);
                    Eq(map.Tiles.Sum(t=>t.Node.Bytes??0),map.Group.Bytes??0);
                }
                else
                {
                    Eq(map.Tiles.Count,map.PageObjects.Length);
                    Eq(map.Tiles.Sum(t=>t.Node.Bytes??0),map.PageObjects.Sum(x=>x.Bytes??0));
                    Require(map.Tiles.All(t=>t.Node.Leaf!=null && t.Node.Category==map.Group.Name));
                }
            }
        }
        // Rounded, unlabeled capacity distribution. Product names, drive labels,
        // paths, identity and kind are synthetic and are never used for actions.
        private static Snapshot DenseData()
        {
            var sample = SampleData();
            sample.Apps.Clear();
            var sizes = new double[][]
            {
                new double[]{ 4744, 3562, 2830, 1872, 1656, 1582, 1563, 1546, 1504, 1190, 1179, 1104, 1018, 932, 898, 650, 515, 511, 499, 468, 415, 410, 400, 384, 360, 356, 319, 311, 297, 266, 256, 212, 209, 201, 198, 162, 151, 144, 132, 125, 123, 114, 113, 104, 103, 94.787, 79.906, 74.629, 73.555, 68.313, 65.777, 65.638, 56.642, 53.41, 50.824, 43.676, 42.949, 41.852, 38.629, 36.793, 36.648, 32.715, 29.711, 29.699, 28.984, 26.849, 23.398, 22.965, 22.289, 21.484, 19.887, 18.648, 18.316, 18.27, 17.566, 17.488, 14.941, 14.532, 13.781, 11.656, 11.543, 10.59, 9.926, 9.254, 9.156, 8.855, 7.777, 5.856, 5.762, 4.992, 4.938, 4.473, 3.012, 2.793, 2.617, 2.449, 2.371, 2.25, 1.703, 1.621, 1.141, 0.773, 0.738, 0.73, 0.617, 0.418, 0.398, 0.176, 0.074, 0.063, 0.035, 0.027, 0.008, 0.008 },
                new double[]{ 55200, 3845, 1135, 780, 674, 327, 147 },
                new double[]{ 176714, 73178, 69108, 45223, 1808, 1118, 55 }
            };
            string[] c = {
                "微澜文档", "蓝图开发环境", "晨光笔记", "星河浏览器", "青鸟终端", "海风网盘", "方舟游戏中心", "墨色阅读器", "笔墨文档", 
                "弧光云盘", "松果课堂", "北辰浏览器", "潮桥配套", "山风词典", "月弦备份", "松石数据库", "竹书文档", "原竹文件同步", 
                "海云笔记", "木光浏览器", "北鸟剪辑", "东石音乐", "虹岚建模", "沙浪驱动", "雪岸相册", "南色阅读器", "云溪日历", 
                "海岭开发工具", "星屿运行库", "风墨服务组件", "光蓝驱动", "竹桥视频", "晴风画布", "枫弦输入法", "湖石截图", "林书游戏中心", 
                "白竹网盘", "石云解码器", "潮光文件管理", "山鸟工具箱", "月石语言包", "松岚驱动", "竹浪游戏盒", "原岸终端", "海色运行库", 
                "木图录屏", "北声压缩", "东帧系统工具", "虹铃游戏大厅", "沙野备份", "雪境输入法", "南川助手", "云弦服务组件", "海石驱动", 
                "星书游戏助手", "风竹课堂", "光云截图", "竹光游戏中心", "晴鸟文件传输", "枫石文件管理", "湖岚开发环境", "林浪解码器", "白岸语言包", 
                "石色压缩", "潮图词典", "山声驱动", "月帧系统工具", "松铃游戏盒", "竹野数据库", "原境运行库", "海川实验室", "木溪备份", 
                "北岭文档", "东屿服务组件", "虹墨远程桌面", "沙蓝播放器", "雪桥输入法", "南风截图", "云石文件管理", "海岚笔记", "星浪压缩", 
                "风岸系统工具", "光色游戏大厅", "竹图游戏助手", "晴声文件同步", "枫帧浏览器", "湖铃阅读器", "林野网盘", "白境驱动", "石川开发工具", 
                "潮溪解码器", "山岭构图", "月屿备份", "松墨剪辑", "竹蓝输入法", "原桥语言包", "海风截图", "木弦文件传输", "北石驱动", 
                "东书文件管理", "虹竹运行库", "沙云游戏中心", "雪光服务组件", "南鸟驱动", "云帧解码器", "海铃游戏盒", "星野远程桌面", "风境日历", 
                "光川语言包", "竹溪压缩", "晴岭系统工具", "枫屿备份", "湖墨终端", "林蓝驱动"
            };
            string[] d = { "远山建模", "海风文档", "云端笔记", "木棉终端", "沙丘浏览器", "弧光画布", "云盘助手" };
            string[] e = { "深空航线", "北境之光", "山海回响", "边境纪元", "方舟音乐", "岛屿相册", "星图启动器" };
            for (int j = 0; j < 3; j++)
            {
                var disk = sample.Volumes[j];
                disk.Free = disk.Available = (long)(disk.Total * new[] { .1105, .0989, .0625 }[j]);
                disk.Measured = 0;
                for (int i = 0; i < sizes[j].Length; i++)
                {
                    long size = (long)Math.Round(sizes[j][i] * 1048576);
                    string name = (j == 0 ? c[i] : j == 1 ? d[i] : e[i]);
                    var row = new Installed { Id = "dense:" + j + "-" + i, Name = name, Publisher = "示例工作室", Kind = j == 2 && i < 4 ? "Steam 游戏" : "桌面应用", Source = "演示样本" };
                    row.Roots.Add(new RootInfo { Path = disk.Root + @"示例\" + name, VolId = disk.Id, Bytes = size, Logical = size, Source = "模拟目录", Role = "应用本体", Status = "实测" });
                    disk.Measured += size;
                    sample.Apps.Add(row);
                }
            }
            string[] unknown = { "部署驱动", "安装助手", "备用网盘", "备用浏览器", "夜间画布", "云端开发工具", "终端", "远山笔记", "晨光文档", "海风音乐" };
            for (int i = 0; i < 78; i++)
                sample.Apps.Add(new Installed { Id = "pending:" + i, Name = i < unknown.Length ? unknown[i] : (i < 19 ? "游戏助手 " : i < 45 ? "测试运行库 " : "设备驱动 ") + (i + 1) });
            return sample;
        }

        // Explicit opt-in. No snapshot or screenshot of the user's catalog
        // is written by this test. Only aggregate metrics go to stdout.
        private static void LiveMapTests()
        {
            var snap=Scanner.Measure(Discovery.Discover(new Snapshot(),new Dictionary<string,Preference>(),default),false,default);
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SpaceManager;component/Theme.xaml", UriKind.Relative) });
            var win=QAWindow(new Store(Dir("本机布局")));
            try
            {
                win.Data.Apps=snap.Apps;
                win.Data.Volumes=snap.Volumes;
                var view=win.Home.Surface;
                Case("M08 • 当前用户目录实测，只输出计数和布局信息",()=>
                {
                    win.Home.Reload();Pump(130);
                    foreach(var disk in snap.Volumes.Where(x=>x.Online))
                    {
                        view.SelectDrive(disk.Id);Pump(100);
                        CheckMap(view,Math.Min(3,snap.Volumes.Count));
                        var data=view.Map.Data;
                        Eq(data.Assigned,snap.Apps.Sum(a=>a.SizeOn(disk.Id)??0));
                        Eq(data.Groups.Sum(g=>g.Bytes??0),Math.Max(disk.Used,data.Assigned));
                        Console.WriteLine(disk.Name+" known="+data.Applications.Count+" sections="+data.Groups.Count);
                        foreach(var category in data.Groups.Where(g=>g.Name==DiskBreakdown.Apps||g.Name==DiskBreakdown.Games))
                        {
                            view.Level=category.Name;view.Render(false);Pump(120);
                            CheckMap(view,Math.Min(3,snap.Volumes.Count));
                            Console.WriteLine(category.Name+" count="+category.Items.Length+" rectangles="+view.Map.Tiles.Count);
                        }
                        view.Level="";
                    }
                    var logos=snap.Apps.Where(a=>a.SizeOn().HasValue).Select(a=>Icons.Get(a.IconPath)).ToArray();
                    SpinUntil(()=>logos.All(t=>t.IsCompleted),30000);
                    Console.WriteLine("decoded="+logos.Count(t=>t.Result!=null)+"/"+logos.Length+" unknown="+snap.Apps.Count(a=>!a.SizeOn().HasValue));
                    Require(UsesSystemHistory(win) && win.Db.Jobs().Count==0);
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
        private static Snapshot ReferenceData()
        {
            var data=SampleData();
            var apps=data.Apps;
            apps.Clear();
            long gb=1L<<30;
            long Bytes(double size)=>(long)Math.Round(gb*size);
            var c=data.Volumes[0];
            c.Label="本地磁盘";c.Total=512*gb;c.Free=c.Available=155*gb;
            data.Volumes[1].Label="数据盘";data.Volumes[1].Total=1024*gb;data.Volumes[1].Free=data.Volumes[1].Available=304*gb;
            data.Volumes[2].Label="移动硬盘";data.Volumes[2].Total=1024*gb;data.Volumes[2].Free=data.Volumes[2].Available=604*gb;data.Volumes[2].Removable=true;
            string[] names={"远山建模","光帧剪辑 Pro","蓝图引擎","云桥 Desktop","微澜通讯","弧光调色","晨星 Office","青鸟 Studio","像素工坊","画布设计","序曲音乐","木棉终端","云端笔记","海风浏览器","画板工具","听风","原野笔记","消息","云会议","星图","文稿","沙盒","闪念"};
            double[] sizes={48.6,36.2,28.5,18.2,14.6,12.4,11.5,8.4,7.6,5.2,4.5,4.3,2.9,3.8,2.1,1.6,1.1,.85,.72,.68,.45,.38,.21};
            void Add(Volume disk,string name,double size,bool game=false)
            {
                var rec=new Installed{Id="preview"+apps.Count,Name=name,Kind=game?"Steam 游戏":"桌面应用",Publisher="示例工作室",Source="示例目录"};
                rec.Roots.Add(new RootInfo{Path=disk.Root+@"示例\"+name,Bytes=Bytes(size),Logical=Bytes(size),VolId=disk.Id,Role=game?"游戏本体":"应用本体",Status="实测",Scanned=DateTime.UtcNow.Ticks});
                apps.Add(rec);
            }
            for(int i=0;i<names.Length;i++)Add(c,names[i],sizes[i]);
            for(int i=1;i<=24;i++)Add(c,"示例工具 "+i,3.8/24);
            Add(c,"深空航线",38,true);Add(c,"山海回响",22,true);
            Add(data.Volumes[1],"北境之光",210,true);Add(data.Volumes[1],"光影制作",102);
            Add(data.Volumes[2],"群岛",92,true);Add(data.Volumes[2],"云图 Studio",76);
            foreach(var disk in data.Volumes)
            {
                double rest=disk.Used/(double)gb-apps.Sum(a=>a.SizeOn(disk.Id)??0)/(double)gb;
                var parts=new[]{DiskBreakdown.SystemFiles,DiskBreakdown.Media,DiskBreakdown.Documents};
                long remain=Bytes(rest);
                for(int j=0;j<3;j++)
                {
                    long amount=j==2?remain:Bytes(rest*(j==0?.46:.31));
                    disk.Breakdown.Add(new StoragePart{Kind=parts[j],Path=disk.Root+parts[j],Bytes=amount,Files=129+j});
                    remain-=amount;
                }
                disk.Whole=true;disk.Other=Bytes(rest);disk.Measured=disk.Used;
            }
            data.Whole=true;return data;
        }
        private static void MapTests()
        {
            Captures=Path.Combine(Environment.CurrentDirectory,"views");
            Directory.CreateDirectory(Captures);
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/SpaceManager;component/Theme.xaml", UriKind.Relative)});
            app.DispatcherUnhandledException+=(s,e)=>{ Console.Error.WriteLine("UI failure "+e.Exception);e.Handled=true;Failed++; };
            var data=ReferenceData();
            AttachPreviewIcons(data);
            var db=new Store(Dir("分区图"));
            db.SaveSnapshot(data);
            var win=QAWindow(db);
            try
            {
                var view=win.Home.Surface;
                var map=view.Map;
                void SelectApps()
                {
                    view.Level=DiskBreakdown.Apps;
                    view.Render(false);Pump(140);
                }
                win.Width=1360;win.Height=720;Pump(220);
                Case("M01 • 两级界面和实测显示口径",()=>
                {
                    Shot(win.Frame,"light-home");
                    CheckMap(view,3);
                    Eq(map.Tiles.Sum(t=>t.Node.Bytes??0)+map.Data.AccountingOnly.Sum(t=>t.Bytes??0),view.Drive.Used);
                    Click(map.Tiles.Single(t=>t.Node.Name==DiskBreakdown.Apps));
                    Pump(250);
                    Shot(win.Frame,"light-apps");Shot(win.Frame,"light-apps-hd",1.25);
                    Eq(view.Level,DiskBreakdown.Apps);
                    CheckMap(view,3);
                    Eq(map.Group.Items.Length,47);
                    var observed=new HashSet<string>();
                    long sum=0;
                    while(true)
                    {
                        CheckMap(view,3);
                        foreach(var tile in map.Tiles){Require(observed.Add(tile.Node.Key));sum+=tile.Node.Bytes??0;}
                        if(!view.NextObjects.IsEnabled)break;
                        Click(view.NextObjects);
                    }
                    Eq(sum,map.Group.Bytes??0);Eq(observed.Count,47);Require(view.PrevObjects.IsEnabled);
                    Shot(win.Frame,"detail-lines");
                    while(view.PrevObjects.IsEnabled)Click(view.PrevObjects);
                    Click(map.Tiles[0]);
                    Require(win.Shade.IsVisible);
                    win.HideDrawer();
                });
                Case("M02 • 黑白切换、搜索、拖动提示与应用本体保护",()=>
                {
                    SelectApps();
                    view.ToggleNight();Pump(210);
                    Require(Desk.Dark && db.Flag("night"));
                    Shot(win.Frame,"black-apps");
                    var tile=map.Tiles[2];
                    view.ShowLift(tile,new Point(628,192));Pump();
                    Shot(win.Frame,"black-drag");
                    view.ClearLift();
                    view.ProtectedDrop(tile.Node,view.Drive);
                    Require(win.Shade.IsVisible&&db.Jobs().Count==0);
                    win.HideDrawer();win.ToastBox.Visibility=Visibility.Collapsed;
                    view.Back();Pump();
                    Shot(win.Frame,"black-home");
                    view.ShowSearch();view.Find.Text="远山建模";Pump(300);
                    Eq(map.Results.Count,1);
                    view.Back();Pump();
                    SelectApps();
                    Click(map.Tiles.First());
                    Shot(win.Frame,"black-inspector");
                    win.HideDrawer();
                    win.Navigate(PageId.Settings);Pump(120);
                    Shot(win.Frame,"black-settings");
                    win.Navigate(PageId.Home);Pump();
                    view.ToggleNight();Pump();
                    Require(!Desk.Dark&&!db.Flag("night"));
                });
                Case("M10 • 主视图鼠标命中、比较切换和返回",()=>
                {
                    view.SelectDrive("demo:C");Pump(100);
                    foreach(var button in view.DiskTabs.Children.OfType<MapButton>().Concat(view.FileAccessBar.Children.OfType<MapButton>()).Concat(view.Actions.Children.OfType<MapButton>()).Concat(map.Tiles))
                    {
                        var center=button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),win);
                        var hit=win.InputHitTest(center) as DependencyObject;
                        Require(Ui.Parent<MapButton>(hit)==button,"按钮中心命中失败 "+AutomationProperties.GetName(button));
                    }
                    foreach(var systemButton in new[]{win.Mini,win.Maxi,win.Quit})
                    {
                        Require(systemButton.IsVisible && systemButton.ActualWidth>=44);
                        var pt=systemButton.TranslatePoint(new Point(systemButton.ActualWidth/2,systemButton.ActualHeight/2),win);
                        Require(Ui.Parent<Button>(win.InputHitTest(pt) as DependencyObject)==systemButton,"Windows 窗口按钮命中");
                    }
                    Require(view.Actions.TranslatePoint(new Point(0,0),win).Y>=win.Mini.TranslatePoint(new Point(0,win.Mini.ActualHeight),win).Y-1);
                    view.ShowComparison(true);Pump(130);
                    Require(view.Comparing && view.Columns && view.Views.Count==3);
                    Shot(win.Frame,"compare-vertical");
                    view.ShowComparison(false);Pump(180);
                    Require(view.Comparing && !view.Columns && view.Views.Count==3);
                    Shot(win.Frame,"compare-horizontal");
                    foreach(var plot in view.Views)
                    {
                        var covered=plot.Tiles.Sum(t=>t.Spot.Slot.Width*t.Spot.Slot.Height);
                        Require(Math.Abs(covered+plot.Free.Width*plot.Free.Height-plot.ActualWidth*plot.ActualHeight)<.1);
                    }
                    Click(view.Views[1].Tiles.First(t=>t.Node.Name==DiskBreakdown.Apps));
                    Require(!view.Comparing && view.Selected=="demo:D" && view.Level==DiskBreakdown.Apps);
                    view.SelectDrive("demo:C");Pump();
                    var logical=map.Tiles.Select(t=>t.Node.Bytes).ToArray();
                    view.ToggleNight();Pump();view.ToggleNight();Pump();
                    Require(map.Tiles.Select(t=>t.Node.Bytes).SequenceEqual(logical));
                });
                Case("M17 • 在不同磁盘和全部磁盘之间保持当前分类，分页不增加层级，再点当前盘回一级",()=>
                {
                    void Tab(string id)
                    {
                        Click(view.DiskTabs.Children.OfType<MapButton>().Single(t=>(t.Tag as Volume)?.Id==id));Pump(200);
                        Eq(view.Selected,id);
                    }
                    void Root()
                    {
                        Eq(view.Level,"");Require(map.Overview && map.Group==null && map.Remainder==null);
                        Require(!view.BackButton.IsVisible && !view.Searching && view.Find.Text=="" && view.Analysis==null);
                        Require(!view.Back());Eq(map.Tiles.Sum(t=>t.Node.Bytes??0)+map.Data.AccountingOnly.Sum(t=>t.Bytes??0),view.Drive.Used);
                    }
                    view.SelectDrive("demo:C");SelectApps();
                    Tab("demo:D");Eq(view.Level,Kind.App);Require(!map.Overview);
                    Tab("demo:C");Eq(view.Level,Kind.App);
                    Click(view.NextObjects);Require(view.ObjectOffset>0 && map.Lines==null);
                    Tab("demo:D");Eq(view.Level,Kind.App);Require(map.Lines==null && view.ObjectOffset==0);
                    Click(view.AllDisks);Eq(view.Level,Kind.App);
                    Tab("demo:D");Eq(view.Level,Kind.App);
                    view.ShowSearch();view.Find.Text="远山";Tab("demo:C");Require(!view.Searching && view.Find.Text=="");
                    Tab("demo:D");Require(!view.Searching && view.Find.Text=="");Tab("demo:D");Root();
                    view.ShowComparison(false);Tab("demo:D");Require(!view.Comparing);Root();
                });
                Case("M16 • 首页一键打开所选磁盘的文件列表",()=>
                {
                    view.SelectDrive("demo:D");Pump();
                    var selected=view.Drive;
                    var original=selected.Root;
                    var previousId=selected.Id;
                    string dir=Dir("文件整理入口样本");
                    Blob(dir,"入口验证.txt",64);
                    try
                    {
                        selected.Root=dir;
                        selected.Id=view.Selected=Ntfs.VolumeAt(dir).Id;
                        Eq(AutomationProperties.GetName(view.FilesButton),"浏览根目录");
                        Click(view.FilesButton);
                        Eq(win.Current,PageId.Files);
                        SpinUntil(()=>win.Files.DirectoryPath==dir && win.Files.Listing.Items.Count==1);
                        Require(win.Files.ListMode.IsChecked==true && win.Files.Listing.IsVisible);
                        Require(!win.Busy && win.Db.Jobs().Count==0);
                    }
                    finally {selected.Root=original;selected.Id=view.Selected=previousId;win.Navigate(PageId.Home);Pump();}
                    Eq(view.Selected,"demo:D");
                });
                Case("M03 • 7 种尺寸、盘符切换与密集目录排版",()=>
                {
                    var sample=DenseData();AttachPreviewIcons(sample);
                    win.Data.Apps=sample.Apps;win.Data.Volumes=sample.Volumes;win.Home.Reload();
                    foreach (var (w,h) in new[]{(840,545),(880,565),(1024,620),(1080,640),(1366,768),(1536,864),(1920,1020)})
                    {
                        win.Width=w;win.Height=h;Pump(200);
                        var button=view.FilesButton;
                        var center=button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),win);
                        Require(button.IsVisible && Ui.Parent<MapButton>(win.InputHitTest(center) as DependencyObject)==button);
                        Require(view.DiskContainer.TranslatePoint(new Point(view.DiskContainer.ActualWidth,0),win).X<=button.TranslatePoint(new Point(),win).X+1,"磁盘区域与文件整理不能重叠");
                        Require(button.TranslatePoint(new Point(button.ActualWidth,0),win).X<=view.Actions.TranslatePoint(new Point(),win).X+1,"文件整理和操作区重叠");
                        Require(view.Actions.TranslatePoint(new Point(0,0),win).Y>=win.Mini.TranslatePoint(new Point(0,win.Mini.ActualHeight),win).Y-1,"工具栏侵入标题按钮");
                        var controls=new[]{win.Mini,win.Maxi,win.Quit};
                        double right=0;
                        foreach(var b in controls)
                        {
                            double x=b.TranslatePoint(new Point(),win).X;
                            Require(b.IsVisible && b.ActualWidth>=44 && x>=right-0.1);
                            var point=b.TranslatePoint(new Point(b.ActualWidth*.5,b.ActualHeight*.5),win);
                            Require(Ui.Parent<Button>(win.InputHitTest(point) as DependencyObject)==b,"窗口按钮缺少命中区域");
                            right=x+b.ActualWidth;
                        }
                        Require(Math.Abs(win.ActualWidth-right)<=3,"窗口按钮未靠右");
                        foreach(var disk in win.Data.Volumes)
                        {
                            view.SelectDrive(disk.Id);Pump();
                            CheckMap(view,3);
                            view.Level=map.Data.Groups.First(g=>g.Name==DiskBreakdown.Apps || g.Name==DiskBreakdown.Games).Name;
                            view.Render(false);Pump();
                            CheckMap(view,3);
                            if (disk==win.Data.Volumes[0] && (w==840||w==1366)) Shot(win.Frame,"dense-"+w);
                            Require(map.Tiles.Count>0 && map.Tiles.Count<=view.PageSize);
                            Eq(map.Tiles.Count,Math.Min(map.Group.Items.Length,view.PageSize));
                            Require(map.Tiles.All(t=>t.Spot.Square.Width>=72 && t.Spot.Square.Height>=55),
                                $"自动档点击区域过小 {w}×{h}, count={map.Tiles.Count}");
                            Eq(map.Tiles.Select(x=>x.Node.Leaf.Id).Distinct().Count(),map.Tiles.Count);
                        }
                    }
                    Require(UsesSystemHistory(win));
                });
                Case("M09 • 空盘、离线、不同盘符、没有读数",()=>
                {
                    win.Width=1260;win.Height=790;Pump(220);
                    win.Data.Volumes[1].Online=false;
                    foreach(var a in win.Data.Apps)foreach(var r in a.Roots.Where(x=>x.VolId=="demo:D"))r.Historical=true;
                    win.Data.Volumes.Add(new Volume{Id="demo:F",Root=@"F:\",Total=400,Free=400,Available=400,Online=true,Format="NTFS"});
                    view.SelectDrive("demo:D");Pump(120);CheckMap(view,3);
                    Require(view.Usage.Text.Contains("离线"));
                    view.SelectDrive("demo:F");Pump(120);CheckMap(view,1);
                    Eq(map.Tiles.Count,0);
                    win.Data.Volumes.Clear();win.Data.Apps.Clear();win.Reload();Pump(140);CheckMap(view,0);
                    win.Data.Volumes=data.Volumes;win.Data.Apps=data.Apps;win.Reload();Pump(120);
                    CheckMap(view,3);
                });
                Case("M11 • 12,000 项大目录虚拟化、筛选与多选", () =>
                {
                    win.Navigate(PageId.Files);
                    var view = win.Files;
                    view.Go(Dir("大目录演示"));
                    SpinUntil(() => view.DirectoryPath == Dir("大目录演示"));
                    view.ListMode.IsChecked = true;
                    var entries = Enumerable.Range(1,12000).Select(n => new FileRow
                    {
                        Name = "样本 " + n + new[] {".jpg",".png",".md",".mov",".mp3",".zip",".obj",".py",".exe",".txt"}[n%10],
                        Path = "sample." + n,
                        Length = (n % 20 == 0 ? 2L << 30 : 8192L * n),
                        Stamp = DateTime.Today, Tags = ""
                    }).ToList();
                    view.Listing.ItemsSource = entries;
                    view.Address.Text = @"D:\演示样本\大目录";
                    view.FileEmpty.Visibility=Visibility.Collapsed;
                    view.SelectedNote.Text="12,000 项";view.UpdateLayout();Pump(140);
                    Eq(view.Listing.Items.Count,12000);
                    Require(Descendants<ListBoxItem>(view.Listing).Count()<200);
                    view.Listing.SelectedItem=entries[11999];view.Listing.ScrollIntoView(entries[11999]);Pump();
                    Eq(view.Listing.SelectedItem,entries[11999]);Shot(win.Frame,"large-directory-list");
                    view.TileMode.IsChecked=true;Pump(135);Require(view.Listing.IsVisible);
                    Require(Descendants<ListBoxItem>(view.Listing).Count()<250);
                    view.SelectScope("extension");Eq(view.Listing.SelectedItems.Count,1200);
                    Require(win.Db.Jobs().Count==0);Shot(win.Frame,"large-directory-cards");
                    win.Navigate(PageId.Home);
                });
            }
            finally { win.ForceExit(); Pump(); app.Shutdown(); }
        }
    }
}

