using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Collections.Generic;
using System.Windows.Media;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void RelationUiTests()
        {
            var app=IsolatedApp();
            using var volumes=new ThreeVolumes();
            var store=new Store(Dir("画板窗口库"));
            var sample=new RelationSample(volumes,store);
            var shelf=store.NameCollection("海岛 · 成片与配乐");
            var main=QAWindow(store);
            var map=main.Home.Surface;
            RelationBoard Board()=>main.Board;
            Button Control(string name)=>ButtonNamed(Board(),name);
            Button Footer(string name)=>ButtonNamed(main.PaneFoot,name);
            string Words(DependencyObject parent)=>string.Join(" ",Descendants<TextBlock>(parent).Select(t=>t.Text));
            void UntilCenter(string path)
            {
                SpinUntil(()=>Board()?.Ready==true && Ntfs.Same(Board().Result.Center.Path,path));Pump(110);
            }
            void Pick(string path)
            {
                var button=Descendants<CheckBox>(Board().Scene).Single(x=>x.Tag is CatalogEntry entry && entry.Path==path);
                Require(button.IsEnabled);
                button.IsChecked=button.IsChecked!=true;button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,button));Pump();
            }
            void AwaitChoice(params string[] paths)
            {
                var clock=System.Diagnostics.Stopwatch.StartNew();
                SpinUntil(()=>main.Shade.IsVisible && main.PaneTitle.Text=="加入合集" &&
                    Descendants<CheckBox>(main.PaneContent).Any(x=>x.Tag is CatalogEntry));
                var choices=Descendants<CheckBox>(main.PaneContent).Where(x=>x.Tag is CatalogEntry).ToArray();
                if(clock.ElapsedMilliseconds>30)Console.WriteLine("COLLECT visualReadyMs="+clock.ElapsedMilliseconds);
                Eq(choices.Length,paths.Length);
                Require(choices.All(x=>x.IsChecked==true && paths.Contains(((CatalogEntry)x.Tag).Path,Info.CI)));
                Eq(choices.Select(x=>((CatalogEntry)x.Tag).Identity).Distinct().Count(),paths.Length);
            }
            void CheckButtons()
            {
                var board=Board();
                foreach(var control in Descendants<Button>(board.Scene).Where(x=>x.IsVisible && x.Tag is CatalogEntry))
                {
                    var p=control.TranslatePoint(new Point(control.ActualWidth*.47,control.ActualHeight*.56),main);
                    var hit=main.InputHitTest(p) as DependencyObject;
                    Require(Ui.Parent<Button>(hit)==control,"卡片命中失败 "+AutomationProperties.GetName(control)+" "+p);
                }
                foreach(var check in Descendants<CheckBox>(board.Scene))
                {
                    var p=check.TranslatePoint(new Point(check.ActualWidth*.35,check.ActualHeight*.5),main);
                    Require(Ui.Parent<CheckBox>(main.InputHitTest(p) as DependencyObject)==check,
                        "选择命中失败 "+AutomationProperties.GetName(check));
                }
            }
            try
            {
                main.Width=1440;main.Height=824;Pump();
                Case("B01 • 从项目空间详情看跨盘提示，点开才显示一层连线和依据",()=>{
                    map.SelectDrive(volumes.B.Id);map.Level=Kind.Project;map.Render(false);
                    SpinUntil(()=>!map.LoadingObjects && map.Map.Tiles.Count>0);
                    var project=map.Map.Tiles.Single(t=>t.Node.Name==Path.GetFileName(sample.Project));
                    Click(project);SpinUntil(()=>Words(main.PaneContent).Contains("跨盘线索"));
                    Require(Board()==null && main.Shade.IsVisible);
                    Shot(main.Frame,"links-hint");
                    Click(ButtonNamed(main.PaneContent,"查看关联"));
                    UntilCenter(sample.Project);
                    Eq(Board().Result.Items.Count,4);Eq(Board().Result.CrossDisk,3);Eq(Board().SelectedCount,0);
                    Require(!Control("集中整理").IsEnabled);
                    CheckButtons();
                    Click(Control("查看依据 沿岸配乐.wav"));Require(Words(Board()).Contains("FCPXML · asset.src"));
                    Shot(main.Frame,"links-board");Eq(store.Jobs().Count,0);
                });
                Case("B02 • 缩放、平移、恢复画面，从配乐反查两个工程，来回切换不展开循环",()=>{
                    var b=Board();double prior=b.Scale;
                    Click(Control("放大画板"));Require(b.Scale>prior);
                    b.Pan(32,54);var transform=(MatrixTransform)b.Scene.RenderTransform;
                    Eq(transform.Matrix.OffsetX,32d);Click(Control("适应窗口"));Eq(b.Scale,prior);
                    Click(Control("设为中心"));UntilCenter(sample.Audio);Eq(b.Result.Items.Count,2);
                    Require(b.Result.Items.Any(x=>x.Other.Path==sample.Library));
                    Shot(main.Frame,"links-reverse");
                    for(int i=0;i<5;i++){b.CenterOn(sample.Item(sample.Project));UntilCenter(sample.Project);Require(b.Result.Items.Count==4);
                        b.CenterOn(sample.Item(sample.Audio));UntilCenter(sample.Audio);Eq(b.Result.Items.Count,2);}
                    Click(Control("上个中心"));UntilCenter(sample.Project);CheckButtons();
                });
                Case("B03 • 集中整理仅加入明确勾选的两项，原件、首页和未勾选项保持不变",()=>{
                    long bytes=main.Data.Volumes.Sum(x=>x.Measured);
                    Pick(sample.Audio);Pick(sample.Export);
                    Eq(Board().SelectedCount,2);Require(Control("集中整理").IsEnabled);
                    Shot(main.Frame,"links-picked");
                    Click(Control("集中整理"));
                    AwaitChoice(sample.Audio,sample.Export);
                    Click(Footer("加入合集"));SpinUntil(()=>store.Members(shelf).Count==2 && !main.Shade.IsVisible);
                    Require(store.Members(shelf).All(x=>x.LastPath==sample.Audio || x.LastPath==sample.Export));
                    Require(File.Exists(sample.Intro)&&File.Exists(sample.Proxy)&&File.Exists(sample.Audio)&&File.Exists(sample.Export));
                    Eq(main.Data.Volumes.Sum(x=>x.Measured),bytes);Eq(store.Jobs().Count,0);
                    Pick(sample.Audio);Pick(sample.Export);
                });
                Case("B04 • 排除、恢复、人工添加和撤销，修正仅改变关系",()=>{
                    Click(Control("查看依据 沿岸配乐.wav"));Click(Control("排除这条关联"));Click(Footer("排除关联"));
                    UntilCenter(sample.Project);Eq(Board().Result.Items.Count,3);Eq(Board().Result.Hidden.Count,1);
                    Click(Control("已排除"));Click(ButtonNamed(main.PaneContent,"恢复"));
                    UntilCenter(sample.Project);Eq(Board().Result.Items.Count,4);
                    Click(Control("添加关联"));Descendants<TextBox>(main.PaneContent).Single().Text="航拍笔记";
                    SpinUntil(()=>Descendants<CheckBox>(main.PaneContent).Any(x=>x.Tag is CatalogEntry file && file.Path==sample.Manual));
                    var check=Descendants<CheckBox>(main.PaneContent).Single(x=>x.Tag is CatalogEntry file && file.Path==sample.Manual);
                    check.IsChecked=true;check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,check));Pump();Click(Footer("下一步"));
                    SpinUntil(()=>main.PaneTitle.Text=="人工添加关联");
                    Descendants<TextBox>(main.PaneContent).Single().Text="当天的航拍安排";
                    Click(Footer("保存关联"));UntilCenter(sample.Project);Eq(Board().Result.Items.Count,5);
                    Click(Control("查看依据 航拍笔记.txt"));Require(Words(Board()).Contains("当天的航拍安排"));
                    Click(Control("撤销人工记录"));Click(Footer("撤销记录"));UntilCenter(sample.Project);
                    Eq(Board().Result.Items.Count,4);Eq(store.Members(shelf).Count,2);
                });
                Case("B05 • 小窗口、深浅外观、回到空间详情和原分类，合集也可单独查看",()=>{
                    main.Width=840;main.Height=545;Pump(150);
                    Require(!Descendants<Button>(Board()).Any(b=>b.IsVisible && AutomationProperties.GetName(b)=="收起关联依据"));
                    Click(Control("查看依据 海岛片头.mov"));Pump();Require(Words(Board()).Contains("FCPXML"));
                    Click(Control("收起关联依据"));Pump();CheckButtons();Shot(main.Frame,"links-narrow");
                    Click(Control("退出关联画板"));SpinUntil(()=>main.Shade.IsVisible);
                    Eq(main.PaneTitle.Text,"空间详情");Eq(map.Level,Kind.Project);Eq(map.Selected,volumes.B.Id);
                    main.HideDrawer();main.Width=1400;main.Height=820;main.SetAppearance(true);
                    main.Navigate(PageId.Collections);var library=(CollectionsView)main.ContentArea.Content;
                    SpinUntil(()=>!library.Loading && library.VisibleMembers.Count==2);Pump();
                    Click(Descendants<Button>(library).Single(x=>AutomationProperties.GetName(x)=="关联" &&
                        x.Tag is CollectionMember m && m.Location==sample.Export));
                    UntilCenter(sample.Export);Require(Board().Result.Items.Any(x=>x.Other.Path==sample.Project));
                    Click(Control("查看依据 海岛旅行"));Shot(main.Frame,"links-night");main.CloseBoard();
                    Eq(main.Current,PageId.Collections);main.SetAppearance(false);
                });
                Case("B06 • 22 条关联按位置分组、展开、跨页选择与收起，批次不会自动勾上整组",()=>{
                    var folder=volumes.Folder(volumes.First,"转场素材");
                    var refs=new List<string>();
                    for(int i=0;i<18;i++)
                    {
                        string path=volumes.FileAt(folder,"转场-"+i.ToString("D2")+".mov",new byte[8192]);
                        refs.Add("<asset src='"+new Uri(path).AbsoluteUri+"'/>");
                    }
                    var xml=File.ReadAllText(sample.Cut).Replace("</resources>",string.Join("",refs)+"</resources>");
                    volumes.Overwrite(sample.Cut,System.Text.Encoding.UTF8.GetBytes(xml));
                    var refreshed=volumes.Scan(store,sample.Data);
                    main.Data.Volumes=refreshed.Volumes;main.Data.Saved=refreshed.Saved;
                    main.Navigate(PageId.Home);
                    main.OpenBoard(main.Index.AtPath(refreshed.Drive(volumes.B.Id),sample.Project));
                    UntilCenter(sample.Project);Eq(Board().Result.Items.Count,22);
                    var group=Descendants<Button>(Board().Scene).Single(x=>AutomationProperties.GetName(x).StartsWith("展开 "));
                    Shot(main.Frame,"links-group");Click(group);Pump();
                    Eq(Board().GroupPath,folder);Eq(Board().SelectedCount,0);
                    CheckButtons();Pick(Path.Combine(folder,"转场-00.mov"));
                    Click(Control("下一页关联"));Eq(Board().Page,1);var another=Descendants<CheckBox>(Board().Scene).Select(x=>x.Tag as CatalogEntry).First(x=>x!=null && Ntfs.Under(x.Path,folder));
                    Pick(another.Path);
                    Eq(Board().SelectedCount,2);Shot(main.Frame,"links-multiple");
                    Click(Control("全部位置"));Eq(Board().GroupPath,"");Eq(Board().SelectedCount,2);
                    Click(Control("集中整理"));AwaitChoice(Path.Combine(folder,"转场-00.mov"),another.Path);
                    main.HideDrawer();Eq(store.Members(shelf).Count,2);main.CloseBoard();
                });
            }
            finally{main.ForceExit();Pump();app.Shutdown();}
        }
    }
}
