using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static Application IsolatedApp()
        {
            Captures=Path.Combine(Environment.CurrentDirectory,"views");
            Directory.CreateDirectory(Captures);
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/SpaceManager;component/Theme.xaml",UriKind.Relative)});
            app.DispatcherUnhandledException+=(s,e)=>{Console.Error.WriteLine("UI failure "+e.Exception);e.Handled=true;Failed++;};
            return app;
        }
        private static void OpenObjectFolder(MainWindow window,string label="查看目录")
        {
            Require(window.Shade.IsVisible && window.PaneTitle.Text=="空间详情" && window.Drawer.HorizontalAlignment==HorizontalAlignment.Center);
            var go=Descendants<System.Windows.Controls.Button>(window.PaneFoot).Single(b=>
                System.Windows.Automation.AutomationProperties.GetName(b)==label);
            Click(go);
        }
        private static void NavigationTests()
        {
            var app=IsolatedApp();
            var db=new Store(Dir("导航库"));
            string root=Dir("旅行短片");
            string child=Path.Combine(root,"素材","镜头","原片");
            Directory.CreateDirectory(child);
            for(int i=0;i<48;i++) Blob(child,"镜头-"+i+".mov",i*1024+1024);
            var d=Ntfs.VolumeAt(root);
            d.Whole=true;d.Breakdown.Add(new StoragePart{Kind="媒体",Path=root,Bytes=1048576,Files=48});
            db.SaveSnapshot(new Snapshot{Volumes={d}});
            var win=QAWindow(db);
            var v=win.Home.Surface;
            try
            {
                Case("NAV-02 • 三级目录与文件详情不切换页面",()=>
                {
                    Require(!v.BackButton.IsVisible);
                    Click(v.Map.Tiles.Single(t=>t.Node.Name=="媒体"));
                    Require(v.BackButton.IsVisible);
                    Click(v.Map.Tiles.Single(t=>t.Node.Leaf!=null));
                    OpenObjectFolder(win);
                    for(int i=0;i<3;i++)
                    {
                        SpinUntil(()=>v.VisiblePage?.Total==1);
                        v.OpenRow(v.VisiblePage.Items.Single());
                        Eq(win.Current,PageId.Home);
                    }
                    SpinUntil(()=>v.VisiblePage?.Total==48);
                    Eq(v.Analysis.Path,child);
                    v.PageOffset(1);SpinUntil(()=>v.VisiblePage!=null);
                    Shot(win.Frame,"navigation-page");
                    v.OpenRow(v.VisiblePage.Items[1]);Require(win.Shade.IsVisible);
                    win.HideDrawer();Eq(v.Analysis.Page,1);Require(db.Jobs().Count==0);
                });
                Case("NAV-03 • 原地整理与返回恢复页码",()=>
                {
                    v.OrganizeHere(v.Analysis);
                    SpinUntil(()=>win.Current==PageId.Files && win.Files.Listing.Items.Count==48);
                    Require(win.Files.ReturnAnalysis.IsVisible && win.Files.ListMode.IsChecked==true);
                    Click(win.Files.ReturnAnalysis);
                    SpinUntil(()=>v.VisiblePage?.Total==48);
                    Eq(v.Analysis.Page,1);Eq(win.Current,PageId.Home);
                    for(int i=0;i<3;i++){Click(v.BackButton);SpinUntil(()=>v.VisiblePage?.Total==1);}
                    Eq(v.Analysis.Path,root);
                    Click(v.BackButton);Eq(v.Level,"媒体");Click(v.BackButton);Eq(v.Level,"");
                });
                Case("REF-01 • 移除当前目录中的测试文件后更新列表和多选",()=>
                {
                    win.OpenFiles(child,true,d.Id);SpinUntil(()=>win.Files.Listing.Items.Count==48);
                    win.Files.Listing.SelectedIndex=0;
                    var name=((FileRow)win.Files.Listing.SelectedItem).Path;
                    Require(Ntfs.Under(name,Root));File.Delete(name);
                    var task=win.Files.RefreshHere(false);SpinUntil(()=>task.IsCompleted);task.GetAwaiter().GetResult();
                    Eq(win.Files.Listing.Items.Count,47);Eq(win.Files.Listing.SelectedItems.Count,0);
                    Require(!win.Files.TrashSelected.IsEnabled && !win.Files.MoveSelected.IsEnabled);
                    Eq(db.Jobs().Count,0);
                });
                Case("NAV-04 • 换卷或离线入口不恢复历史位置",()=>
                {
                    win.Navigate(PageId.Home);v.Drive.Online=false;
                    Click(v.FilesButton);
                    Eq(win.Files.DirectoryPath,"");Eq(win.Files.Listing.Items.Count,0);
                    Require(!win.Files.MoveSelected.IsEnabled && db.Jobs().Count==0);
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
        private static void RefreshTests()
        {
            Case("REF-04 • 合并连按、保留后续事件、全量覆盖局部",()=>
            {
                var q=new RefreshCoordinator();
                for(int i=0;i<10;i++)q.Add("a",false,true,new[]{@"X:\doc"});
                Eq(q.Count,1);var head=q.Take();Eq(head.Paths.Count,1);
                q.Add("a",false,false);q.Add("b",true,true);Eq(q.Count,2);
                q.Add("*",true,true);Eq(q.Count,1);Require(q.Take().Full);
            });
            Case("REF-03 • 仅核算一个卷不丢失其他卷的应用读数",()=>
            {
                var old=ReferenceData();
                var next=old.Copy();
                string active=old.Volumes.Last().Id;
                long value=old.Apps.Sum(a=>a.SizeOn(old.Volumes[0].Id)??0);
                next.Apps.Clear();RefreshCoordinator.PreserveOtherVolumes(old,next,active);
                Eq(next.Apps.Sum(a=>a.SizeOn(old.Volumes[0].Id)??0),value);
                Require(value>0);
            });
        }
    }
}
