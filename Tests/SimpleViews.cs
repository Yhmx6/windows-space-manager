using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void SimpleViews()
        {
            var runtime=IsolatedApp();
            var db=new Store(Dir("精简布局测试库"));var seed=ReferenceData();AttachPreviewIcons(seed);
            db.Toggle("fileMap",true);
            db.SavePreference(new Preference{Id=seed.Apps[0].Id,Keep=true,Tags="设计，常用"});
            db.SaveSnapshot(seed);var win=QAWindow(db);
            try
            {
                var home=win.Home;var view=home.Surface;
                var disks=win.Data.Volumes;
                var items=win.Data.Apps;
                string[] seven={"应用","游戏","项目","文档","照片视频音乐","下载","备份与归档"};
                var first=disks[0];var second=disks[1];
                var history=new HistoryRead{ReadAt=new DateTime(2026,12,24,15,0,0)};
                int ordinal=0;
                foreach(var app in items.Take(10).Concat(items.Where(a=>AppPurpose.Resolve(a).Name==Kind.Game)))
                {
                    var root=app.Roots.FirstOrDefault();
                    if(root==null)continue;
                    bool game=AppPurpose.Resolve(app).Name==Kind.Game;
                    if(game)root.Role="游戏本体";
                    if(game && ordinal%2==0){app.Kind="游戏";app.SteamId="";}
                    string exe=app.Exe=root.Path+@"\Demo"+ordinal+".exe";
                    history.Rows.Add(new HistoryRecord{Identity="exe:"+exe,Program=exe,Label=app.Name,Millis=3981000L*(ordinal+2),
                        Switches=13*(ordinal+1),Stamp=new DateTime(2026,12,23,17,2,19,DateTimeKind.Utc).AddDays(-ordinal)});
                    ordinal++;
                }
                const long gb=1L<<30;
                foreach(var disk in disks)
                {
                    disk.Generation=1;disk.IndexRoot=disk.Root;disk.IndexError=null;disk.NeedsCheck=false;disk.Breakdown.Clear();
                    disk.SweepTime=DateTime.Today.AddHours(15).ToUniversalTime().Ticks;
                    foreach(var a in items.Where(x=>x.On(disk.Id) && x.SizeOn(disk.Id)>0))
                        disk.Breakdown.Add(new StoragePart{Kind=AppPurpose.Resolve(a).Name,Title=a.Name,Owner=a.Id,Role="本体",
                            Bytes=a.SizeOn(disk.Id).Value,Files=45,Path=a.Roots.First(x=>x.VolId==disk.Id).Path});
                    int k=disks.IndexOf(disk);
                    void Add(string kind,string name,int size,string role="")
                    {disk.Breakdown.Add(new StoragePart{Kind=kind,Title=name,Owner="demo-"+k+kind,Path=disk.Root+name,Bytes=gb*size,Files=90,Role=role});}
                    Add(Kind.Project,new[]{"镜头练习","海边的一天","山谷小屋"}[k],17+k*4,"剪辑工程");
                    Add(Kind.Media,new[]{"桌面录制","相册","独立音乐"}[k],16+k);
                    Add(Kind.Docs,"工作文档",4+k);Add(Kind.Downloads,"下载",7+k);
                    Add(Kind.System,"系统文件",9);Add(Kind.Shared,"共享",2);Add(Kind.Archive,"归档",11);Add(Kind.Pending,"待定",3);
                    if(disk==second)
                        disk.Breakdown.Add(new StoragePart{Kind=Kind.Game,Title="林间车站",Path=disk.Root+"林间车站",Role="游戏本体",
                            Owner="product:forest",Bytes=13*gb,Files=345});
                    disk.Measured=disk.Breakdown.Sum(x=>x.Bytes);disk.Available=disk.Free=disk.Total-disk.Measured-2*gb;
                }
                string gameExe=second.Root+@"林间车站\Forest.exe";
                history.Rows.Add(new HistoryRecord{Identity="exe:"+gameExe,Program=gameExe,Label="Forest.exe",Millis=4500000,Switches=15});
                history.Rows.Add(new HistoryRecord{Identity="id:unknown",Label="未归属系统项",Millis=50000000,Switches=90});
                win.History.SetFixture(history,win.Data,win.Prefs);
                win.Width=1366;win.Height=790;view.SelectDrive(VolumeScreen.EveryDisk);Pump(220);
                Case("S01 • 主导航与旧版偏好，移除快捷筛选、清理页和三段选择器",()=>
                {
                    var all=Descendants<RadioButton>(win.Rail).Select(x=>x.Content as string).ToArray();
                    Require(all.SequenceEqual(new[]{"主页","应用管理","文件整理","合集","使用统计","操作记录","设置"}));
                    Require(win.FindName("Shortcuts")==null && win.FindName("KeepLink")==null && win.FindName("CleanNav")==null);
                    Require(home.FindName("Split")==null && home.FindName("All")==null && home.FindName("Single")==null);
                    Require(typeof(MainWindow).Assembly.GetType("SpaceManager.CleanView")==null &&
                        typeof(MainWindow).Assembly.GetType("SpaceManager.FileBoard")==null);
                    Require(win.GetPref(items[0].Id).Keep);
                    win.Navigate(PageId.Files);Pump();
                    Require(win.Files.FindName("MapMode")==null && win.Files.FindName("Blocks")==null);
                    Require(win.Files.ListMode.IsChecked==true && win.Files.TileMode.IsVisible);
                    Require(!Descendants<TextBlock>(win.Files).Any(t=>t.Text=="容量图"));
                    win.Navigate(PageId.Home);Pump();
                });
                Case("S02 • 全部与各盘展示七类个人内容和只读系统，隐藏分项与卷读数守恒",()=>
                {
                    foreach(var id in disks.Select(v=>v.Id).Concat(new[]{VolumeScreen.EveryDisk}))
                    {
                        view.SelectDrive(id);Pump(110);
                        var data=view.Map.Data;
                        var visible=view.Map.Tiles.Select(t=>Kind.Display(t.Node.Name)).ToArray();
                        Require(visible.Length==8 && seven.All(visible.Contains) && visible.Contains("Windows 系统"));
                        Eq(data.PrimaryBytes+data.AccountingOnly.Sum(x=>x.Bytes??0),data.Disk.Used);
                        Require(!data.AccountingOnly.Any(x=>x.Name==Kind.System)&&data.Primary.Any(x=>x.Name==Kind.Archive) && !data.AccountingOnly.Any(x=>x.Name==Kind.Archive));
                    }
                    Shot(win.Frame,"simple-home");
                });
                Case("S03 • 应用管理七类均有可打开的结果，分类不包含渠道、长驻标记或状态",()=>
                {
                    win.AppsShortcut.IsChecked=true;Pump(220);Eq(win.Current,PageId.Apps);
                    Require(home.FilterBox.Items.Cast<string>().SequenceEqual(seven));
                    foreach(string type in seven)
                    {
                        home.FilterBox.SelectedItem=type;Pump(90);
                        var rows=home.Rows.Items.Cast<AppRow>().ToArray();
                        Require(rows.Length>0,type+" 缺少结果");
                        Require(rows.All(x=>x.TagText==type && !x.Hint.Contains("长期保留")));
                        if(type=="应用"){Require(rows.Any(x=>x.UseMs>0));Shot(win.Frame,"simple-apps");}
                        if(type=="游戏")
                        {
                            Require(rows.Any(x=>x.App?.Kind=="Steam 游戏") && rows.Any(x=>x.App?.Kind=="游戏") &&
                                    rows.Any(x=>x.Location?.Owner=="product:forest"&&x.UseMs==4500000));
                            Shot(win.Frame,"simple-games");
                        }
                        if(type=="项目"){Eq(home.DurationCaption.Text,"文件数");Shot(win.Frame,"simple-projects");}
                        if(type=="照片视频音乐")Shot(win.Frame,"simple-media");
                    }
                    home.ChooseCategory(Kind.App);Pump();
                    Eq(home.DurationCaption.Text,"累计前台时间");
                    Require(home.SortBox.Items.Contains("按使用时长"));
                    home.SortBox.SelectedItem="按使用时长";Pump();
                    Require(home.Rows.Items.Cast<AppRow>().First().UseMs>0);
                    win.InspectApp(items[0]);Pump(130);
                    var words=Descendants<TextBlock>(win.Drawer).Select(x=>x.Text).ToArray();
                    Require(!words.Any(x=>x.Contains("长期保留")||x.Contains("预览网页缓存")||x.Contains("其他缓存规则")));
                    Shot(win.Frame,"simple-info");
                    var choice=Descendants<ComboBox>(win.PaneContent).Single(x=>AutomationProperties.GetName(x)=="分类");
                    Require(choice.Items.Cast<string>().SequenceEqual(new[]{"应用","游戏"}));
                    win.HideDrawer();
                });
                Case("S04 • 三块磁盘宽窄窗口均能直接点击，主页回到所选盘方块",()=>
                {
                    foreach(var (width,height) in new[]{(1366,790),(840,545),(1100,660),(1920,1040)})
                    {
                        win.Width=width;win.Height=height;Pump(245);
                        Require(home.DriveScroll.ScrollableWidth<1,"盘符被截断");
                        foreach(var disk in disks)
                        {
                            var b=home.Disks.Children.OfType<Button>().ElementAt(disks.IndexOf(disk)+1);
                            var pt=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),win);
                            Require(Ui.Parent<Button>(win.InputHitTest(pt) as DependencyObject)==b);
                            Click(b);Pump(60);Eq(win.Scope,disk.Id);
                            Require(home.Rows.Items.Cast<AppRow>().All(row=>row.VolumeId==disk.Id));
                        }
                        if(width==840)Shot(win.Frame,"simple-catalog-narrow");
                        home.ChooseDrive(second.Id);
                        win.HomeNav.IsChecked=true;win.HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();
                        Require(view.Map.Overview && view.IsVisible && view.Selected==second.Id);
                        win.AppsShortcut.IsChecked=true;Pump();
                        Click(home.Disks.Children.OfType<Button>().First());Pump();Eq(win.Scope,"");
                    }
                });
                Case("S05 • 使用记录口径一致，旧保留偏好不显示，非登记的可靠游戏也能匹配",()=>
                {
                    win.Width=1300;win.Height=791;
                    win.Navigate(PageId.Stats);Pump(190);
                    var page=(StatsView)win.ContentArea.Content;
                    var historyItems=page.Leaders.Items.Cast<HistoryItem>().ToArray();
                    Require(historyItems.Length>4&&historyItems.All(row=>row.Source is Kind.Game or Kind.App && row.Id!=""));
                    Require(historyItems.Any(row=>row.Id=="product:forest"&&row.Source==Kind.Game));
                    Eq(historyItems.Select(x=>x.Id).Distinct().Count(),historyItems.Length);
                    Require(!StatsView.ExportHtml(historyItems).Contains("未归属系统项"));
                    Shot(win.Frame,"simple-history");
                    page.Scope.SelectedIndex=2;Pump();Shot(win.Frame,"simple-history-games");
                    Eq(db.Jobs().Count,0);
                });
            }
            finally{win.ForceExit();Pump();runtime.Shutdown();}
        }
    }
}
