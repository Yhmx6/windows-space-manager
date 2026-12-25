using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void IndexUITests()
        {
            var app=IsolatedApp();var db=new Store(Dir("空间图索引库"));
            string root=Dir("工作盘");var source=DemoLibrary(root);
            var index=new FileIndex(db);
            var v=source.Volumes[0];
            string common=MakeFolder(root,"共用安装");
            source.Apps.Add(Fixture("星河启动器",common,v));
            source.Apps.Add(Fixture("星河客户端",common,v));
            Blob(common,"core.bin",131072);
            var doc=MakeFolder(root,"资料");
            Blob(doc,"合同.pdf",262144);Blob(doc,"演示.mp4",8192);Blob(doc,"包.msi",65536);Blob(doc,"备份.zip",32768);
            for(int i=0;i<27;i++)Blob(doc,"样例-"+i+".txt",4096);
            var data=index.Update(source,v.Id,db.Preferences(),default,full:true,testRoot:root);
            // 测试窗口仅显示合成容量，不取真实磁盘读数作为布局分母。
            v=data.Volumes[0];v.Label="工作盘";v.Total=4*1024*1024;v.Available=v.Free=v.Total-v.Measured-153600;
            v.IndexRoot=root;db.SaveSnapshot(data);
            var win=QAWindow(db);var view=win.Home.Surface;var map=view.Map;
            var id=v.Id;
            void Ready()
            {
                SpinUntil(()=>view.VisiblePage!=null || Descendants<TextBlock>(view.ReadingArea).Any(t=>t.Text.Contains("暂时无法")));
                if(view.VisiblePage==null)throw new Exception(string.Join(",",Descendants<TextBlock>(view.ReadingArea).Select(t=>t.Text)));
            }
            void ClickTile(string name){Click(map.Tiles.Single(x=>x.Node.Name==name));Pump(80);}
            void Reset()
            {
                win.HideDrawer();if(win.Current!=PageId.Home)win.Navigate(PageId.Home);
                view.SelectDrive(id);view.Level="";view.Render(false);Pump(120);
            }
            try
            {
                win.Width=1360;win.Height=720;Pump(220);
                Case("UI-02 • 索引概览、项目方块与原地按用途浏览",()=>
                {
                    CheckMap(view,1);Shot(win.Frame,"index-home");
                    ClickTile("项目");CheckMap(view,1);Shot(win.Frame,"index-projects");
                    view.ToggleNight();Pump(180);Shot(win.Frame,"index-projects-dark");
                    view.ToggleNight();Pump(180);
                    ClickTile("海边的一天");OpenObjectFolder(win);Ready();
                    Eq(view.VisiblePage.Total,6);Eq(view.Analysis.Owner,data.Volumes[0].Breakdown.Single(x=>x.Title=="海边的一天").Owner);
                    Eq(view.VisiblePage.Items.Sum(x=>x.Bytes??0),view.Analysis.Bytes.Value);
                    Eq(win.Current,PageId.Home);
                    var item=view.VisiblePage.Items.Single(x=>x.Name=="素材");
                    view.OpenRow(item);Ready();Eq(view.VisiblePage.Total,1);Eq(view.VisiblePage.Items[0].Role,"原始素材");
                    view.Back();Ready();
                    win.ShowOwnership(view.Analysis.Owner,"海边的一天");Pump(350);
                    Require(win.Shade.IsVisible && Descendants<TextBlock>(win.PaneContent).Any(x=>x.Text.Contains("代理媒体")));
                    win.HideDrawer();Eq(db.Jobs().Count,0);
                });
                Case("UI-03 • 目录交集、分类计量、检索跨页再原路返回",()=>
                {
                    Reset();ClickTile("文档");SpinUntil(()=>!view.LoadingObjects && map.Tiles.Count>0);
                    Click(map.Tiles.Single(x=>x.Node.Name=="合同.pdf"));
                    OpenObjectFolder(win,"所在目录");Ready();Eq(view.VisiblePage.Total,28);
                    Require(view.VisiblePage.Items.All(x=>x.Category==Kind.Docs));
                    view.PageOffset(1);Ready();Eq(view.Analysis.Page,1);
                    view.ShowSearch();view.Find.Text="样例-";SpinUntil(()=>view.VisiblePage?.Total==27);
                    view.PageOffset(1);Ready();Eq(view.Analysis.Page,1);
                    view.OpenRow(view.VisiblePage.Items[0]);Require(win.Shade.IsVisible);
                    win.HideDrawer();view.Back();Ready();Eq(view.Analysis.Page,1);Eq(view.Analysis.Category,Kind.Docs);
                    view.ShowSearch();view.Find.Text="海边的一天";SpinUntil(()=>view.VisiblePage?.Total>=3);
                    var folder=view.VisiblePage.Items.First(x=>x.Directory && x.Mode=="folder");view.OpenRow(folder);Ready();
                    Require(!view.Searching);view.Back();Ready();Require(view.Searching && view.Find.Text=="海边的一天");
                    view.Back();Ready();Eq(view.Analysis.Category,Kind.Docs);
                });
                Case("UI-04 • 共享占用展示声明方与去重说明",()=>
                {
                    Reset();Require(!view.Map.Tiles.Any(t=>t.Node.Name==Kind.Shared));
                    Click(view.UsageButton);Pump();Click(Descendants<Button>(win.PaneContent).Single(b=>AutomationProperties.GetName(b)==Kind.Shared));
                    Pump();ClickTile("共用安装目录");
                    Require(win.Shade.IsVisible && win.PaneTitle.Text=="空间详情");
                    Require(!Descendants<Button>(win.PaneFoot).Any(b=>AutomationProperties.GetName(b).Contains("搬家")));
                    OpenObjectFolder(win);Ready();
                    var row=view.VisiblePage.Items.Single();
                    Eq(row.Role,"共用安装目录");
                    win.EditOwnership(row.Volume,row.Key,row.Path);Pump(280);
                    Require(Descendants<ComboBox>(win.PaneContent).Count()>=2);
                    win.HideDrawer();
                    win.ShowOwnership(row.Owner,row.Name);Pump(280);
                    Require(Descendants<Button>(win.PaneContent).Count(b=>AutomationProperties.GetName(b).StartsWith("星河"))==2);
                    win.HideDrawer();
                });
                Case("UI-07 • 模型配置默认关闭，虚构测试预览，未确认零请求",()=>
                {
                    Reset();
                    win.Width=840;win.Height=545;Pump(180);
                    win.Navigate(PageId.Settings);Pump();
                    win.ConfigureAi();Pump(180);Require(win.Shade.IsVisible);
                    var toggles=Descendants<CheckBox>(win.PaneContent).ToArray();
                    Require(toggles.Length>=2 && toggles[0].IsChecked==false);
                    Eq(db.Spending().Requests,0);
                    foreach(var b in Descendants<Button>(win.PaneFoot).Where(x=>x.IsVisible))
                    {
                        var where=b.TranslatePoint(new Point(b.ActualWidth,0),win.Frame);
                        Require(where.X<=win.Frame.ActualWidth+1);
                    }
                    win.HideDrawer();win.Width=1360;win.Height=720;Pump(200);
                    win.ConfigureAi();Pump(120);Shot(win.Frame,"model-settings");
                    win.HideDrawer();var cfg=LocalConfig();cfg.Save(db,"");
                    win.SelectForModel(id);SpinUntil(()=>Descendants<CheckBox>(win.PaneContent).Any());
                    var check=Descendants<CheckBox>(win.PaneContent).First();check.IsChecked=true;
                    check.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Click(Descendants<Button>(win.PaneFoot).Single(b=>AutomationProperties.GetName(b).Contains("预览选中项")));
                    Require(win.PaneTitle.Text=="发送前确认");
                    var payload=Descendants<TextBox>(win.PaneContent).Last().Text;
                    Require(payload.Contains("messages") && !payload.Contains(root) && !payload.Contains("工作盘"));
                    Eq(db.Spending().Requests,0);Eq(db.Jobs().Count,0);
                    win.HideDrawer();cfg.Enabled=false;cfg.Save(db,"");Reset();
                });
                Case("NAV-05 • 切盘取消正在读取的索引页并清空搜索和历史",()=>
                {
                    Reset();
                    var second=ReferenceData().Volumes[1];
                    win.Data.Volumes.Add(second);
                    try
                    {
                        view.Reload();Pump();
                        ClickTile(Kind.Project);ClickTile("海边的一天");OpenObjectFolder(win);Ready();
                        view.ShowSearch();view.Find.Text="海边";
                        var tab=view.DiskTabs.Children.OfType<MapButton>().Single(b=>(b.Tag as Volume)?.Id==second.Id);
                        Click(tab);Pump(380);
                        Eq(view.Selected,second.Id);Eq(view.Level,"");Eq(view.Find.Text,"");
                        Require(map.Overview && view.Analysis==null && view.VisiblePage==null && !view.Searching && !view.Back());
                    }
                    finally {win.Data.Volumes.Remove(second);Reset();}
                });
                Case("UI-06 • 已索引目录重命名后按身份跟随，删除后不指向同名新目录",()=>
                {
                    Reset(); string before=Path.Combine(root,"资料"),after=Path.Combine(root,"工作资料");
                    var identity=Ntfs.TryTag(before);
                    var frame=new NavFrame{Volume=id,Mode="folder",Path=before,Key=identity,Size=8};
                    var isolated=MakeFolder(root,"空目录测试");
                    var first=index.Update(win.Data,id,db.Preferences(),default,changed:new[]{root},testRoot:root);
                    var empty=new NavFrame{Volume=id,Path=isolated,Key=Ntfs.TryTag(isolated),Size=8};
                    Directory.Move(before,after);
                    Directory.Move(isolated,Path.Combine(root,"旧空目录"));
                    Directory.CreateDirectory(isolated);
                    var second=index.Update(first,id,db.Preferences(),default,changed:new[]{root},testRoot:root);
                    index.BrowsePage(frame,second.Drive(id),default);
                    Eq(frame.Path,after);
                    index.BrowsePage(empty,second.Drive(id),default);
                    Require(empty.Path!=isolated);
                    Directory.Delete(empty.Path);
                    var latest=index.Update(second,id,db.Preferences(),default,changed:new[]{root},testRoot:root);
                    try{index.BrowsePage(empty,latest.Drive(id),default);throw new InvalidDataException("不应按同名路径恢复");}
                    catch(DirectoryNotFoundException){}
                    v=latest.Drive(id);win.Data.Volumes[0]=v;
                });
                Case("A09d • 在目录中跨页选择、部分更正、批次撤销与越界拒绝",()=>
                {
                    Reset();
                    string path=Path.Combine(root,"工作资料");
                    var parent=index.Detail(v,Ntfs.TryTag(path),path);
                    win.SelectRange(parent);Pump();
                    SpinUntil(()=>Descendants<CheckBox>(win.PaneContent).Count()>=2);
                    var first=Descendants<CheckBox>(win.PaneContent).First();
                    first.IsChecked=true;first.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Click(Descendants<Button>(win.PaneContent).Single(x=>AutomationProperties.GetName(x)=="下一页"));
                    SpinUntil(()=>Descendants<CheckBox>(win.PaneContent).Any());
                    var next=Descendants<CheckBox>(win.PaneContent).First();
                    next.IsChecked=true;next.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Require(Descendants<TextBlock>(win.PaneContent).Any(x=>x.Text.Contains("已选择 2 项")));
                    win.HideDrawer();
                    var f=new NavFrame{Volume=v.Id,Path=path,Size=5,ByName=true};
                    var shown=index.BrowsePage(f,v,default);
                    var outside=new AnalysisRow{Key="outside",Volume=id,Path=Path.Combine(root,"不在选择范围.bin")};
                    try{win.BuildSelection(parent,v,new[]{outside},Kind.Docs,"","样例");throw new Exception("接受了越界位置");}
                    catch(IOException){}
                    long amount=v.Measured;
                    var changes=win.BuildSelection(parent,v,shown.Items.Take(2),Kind.Docs,"","自定部分");
                    Eq(changes.Length,2);
                    var update=win.ApplyReviews(changes);SpinUntil(()=>update.IsCompleted);Require(update.Result);
                    v=win.Data.Drive(id);
                    Eq(v.Measured,amount);
                    foreach(var row in shown.Items.Take(2))Eq(index.Detail(v,row.Key,row.Path).Title,"自定部分");
                    Require(index.Detail(v,shown.Items[2].Key,shown.Items[2].Path).Title!="自定部分");
                    Eq(db.UndoReviews(changes[0].Rule.Batch).Length,2);
                    var restored=index.Update(win.Data,id,db.Preferences(),default,metadataOnly:true,testRoot:root);
                    v=restored.Drive(id);win.Data.Volumes[0]=v;
                    Eq(v.Measured,amount);Eq(db.Jobs().Count,0);
                    foreach(var row in shown.Items.Take(2))Require(index.Detail(v,row.Key,row.Path).Title!="自定部分");
                });
                Case("UI-05 • 公共素材仅关联，主账不变，保存不生成文件任务",()=>
                {
                    Reset();
                    string path=Path.Combine(root,"公共素材库");
                    var detail=index.Detail(v,Ntfs.TryTag(path),path);
                    var project=v.Breakdown.Single(p=>p.Title=="海边的一天");
                    var rule=new ReviewRule{Volume=id,Key=detail.Key,Association=project.Owner,Subtree=true,Batch="link-test"};
                    var job=win.ApplyReviews(new[]{(detail,rule)});SpinUntil(()=>job.IsCompleted);
                    Require(job.Result);Eq(win.Data.Drive(id).Measured,v.Measured);
                    Eq(win.Data.Drive(id).Breakdown.Single(x=>x.Owner==project.Owner).Bytes,project.Bytes);
                    Require(index.Connections(project.Owner).Any(x=>x.Category==Kind.Media && x.Owner!=project.Owner));
                    Require(File.Exists(Path.Combine(path,"城市航拍.mov")));Eq(db.Jobs().Count,0);
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
