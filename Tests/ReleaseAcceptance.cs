using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ReleaseAcceptance()
        {
            var app=IsolatedApp();
            try
            {
                Case("V01 • 未标识外部数据库和未来版本拒绝写入，原内容不变",()=>{
                    using(var initial=new Store(Dir("初始化")))Eq(initial.Integrity(),"ok");
                    foreach(int version in new[]{0,5})
                    {
                        var path=Dir("非目标数据"+version);
                        string file=Path.Combine(path,"space.db");
                        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString()))
                        {
                            db.Open();using var stmt=db.CreateCommand();
                            stmt.CommandText="CREATE TABLE unrelated(key TEXT);INSERT INTO unrelated VALUES('hold');PRAGMA user_version="+version;
                            stmt.ExecuteNonQuery();
                        }
                        var original=File.ReadAllBytes(file);
                        bool stopped=false;
                        try{using var opened=new Store(path);}
                        catch(Exception e) when(e is InvalidDataException or InvalidOperationException){stopped=true;}
                        Require(stopped && original.SequenceEqual(File.ReadAllBytes(file)));
                    }
                });
                var home=Dir("发布回归");
                var store=new Store(Dir("验证资料库"));
                var volume=Ntfs.VolumeAt(home);
                var data=new Snapshot{Volumes={volume}};store.SaveSnapshot(data);
                var clock=Stopwatch.StartNew();var win=QAWindow(store);
                var cold=clock.ElapsedMilliseconds;win.Width=1440;win.Height=848;Pump(120);
                try
                {
                    var project=MakeFolder(home,"全部镜头");
                    MakeFolder(project,"素材");
                    var first=MakeFolder(home,"素材集合");
                    var files=new List<string>();
                    var listings=new List<string>();
                    foreach(var group in Enumerable.Range(0,6))
                    {
                        var part=MakeFolder(first,"外景"+group);
                        var entries=new List<string>();
                        for(int i=0;i<100;i++)
                        {
                            var location=Blob(part,$"拍摄单-{i:D3}.txt",4096);
                            files.Add(location);
                            entries.Add("<asset src='"+new Uri(location).AbsoluteUri+"'/>");
                        }
                        var doc=Path.Combine(project,"片段-"+group+".fcpxml");
                        File.WriteAllText(doc,"<fcpxml><resources>"+string.Join("",entries)+"</resources></fcpxml>");
                        listings.Add(doc);
                    }
                    var gallery=MakeFolder(home,"图片样本");
                    var images=new List<string>();
                    var bytes=TestImage(new JpegBitmapEncoder(),1366,800,3);
                    for(int i=0;i<48;i++)
                    {
                        var path=Path.Combine(gallery,i+"-预览.jpg");
                        File.WriteAllBytes(path,bytes);images.Add(path);
                    }
                    win.IsolateIndex(new Dictionary<string,string>{{volume.Id,home}});
                    var scanning=win.RefreshAll();
                    SpinUntil(()=>scanning.IsCompleted,30000);scanning.GetAwaiter().GetResult();
                    var current=win.Data.Drive(volume.Id);
                    var source=win.Index.AtPath(current,project);
                    Case("V02 • 48 张可见内容请求、分档缓存、内存上限与重载",()=>{
                        var cards=images.Select(i=>win.Index.AtPath(current,i)).ToArray();
                        ContentPreview.Reset();
                        clock.Restart();
                        var tasks=cards.Select(e=>ContentPreview.Get(e,352)).ToArray();
                        SpinUntil(()=>tasks.All(t=>t.IsCompleted),20000);
                        long firstMs=clock.ElapsedMilliseconds;
                        Require(tasks.All(t=>t.Result is BitmapSource b && b.IsFrozen));
                        clock.Restart();
                        Require(cards.Select(e=>ContentPreview.Get(e,352)).All(t=>t.IsCompleted && t.Result!=null));
                        long reuseMs=clock.ElapsedMilliseconds;
                        var more=cards.Select(e=>ContentPreview.Get(e,640)).ToArray();
                        SpinUntil(()=>more.All(t=>t.IsCompleted),20000);
                        Require(ContentPreview.Used<=ContentPreview.Limit && ContentPreview.Pending==0);
                        Console.WriteLine($"PREVIEWS count=48 decodeMs={firstMs} hitMs={reuseMs} cacheBytes={ContentPreview.Used}");
                    });
                    Case("V03 • 六组 600 条实际路径关系，分组访问、连续往返、大合集分页和搜索",()=>{
                        clock.Restart();win.OpenBoard(source);
                        SpinUntil(()=>win.Board.Ready,30000);
                        long took=clock.ElapsedMilliseconds;
                        var board=win.Board;
                        Eq(board.Result.Items.Count,600);
                        Eq(Descendants<Button>(board.Scene).Count(x=>AutomationProperties.GetName(x).StartsWith("展开 ")),6);
                        Require(Descendants<CheckBox>(board.Scene).Count()==1 && board.SelectedCount==0);
                        var group=Descendants<Button>(board.Scene).First(x=>AutomationProperties.GetName(x).StartsWith("展开 "));
                        Click(group);Pump();Require(board.GroupPath!="" && Descendants<CheckBox>(board.Scene).Count()<=9);
                        double scale=board.Scale;
                        board.ZoomAt(1.45,new Point(422,218));
                        var args=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(win),1,Key.D0){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                        board.Shortcut(args);Require(args.Handled&&Math.Abs(board.Scale-scale)<.001);
                        for(int i=0;i<6;i++)
                        {
                            board.CenterOn(board.Result.Items[0].Other);SpinUntil(()=>board.Ready);
                            Require(board.Result.Items.Any(x=>x.Other.Path==project));
                            board.Back();SpinUntil(()=>board.Ready);
                            Eq(board.Result.Items.Count,600);
                        }
                        var entries=board.Result.Items.Select(x=>x.Other).ToArray();
                        var selected=store.NameCollection("素材表");
                        Eq(store.AddMembers(selected,entries),600);win.CloseBoard(false);
                        clock.Restart();win.Navigate(PageId.Collections);
                        var sets=(CollectionsView)win.ContentArea.Content;
                        SpinUntil(()=>!sets.Loading,30000);long opened=clock.ElapsedMilliseconds;
                        Eq(sets.VisibleMembers.Count,600);Require(sets.VisibleMembers.All(m=>m.Ready));
                        Eq(Descendants<CheckBox>(sets).Count(c=>c.Tag is CollectionMember),36);
                        var field=Descendants<TextBox>(sets).Single(t=>AutomationProperties.GetName(t).Contains("成员"));
                        field.Text="拍摄单-087";Pump();
                        Eq(Descendants<CheckBox>(sets).Count(c=>c.Tag is CollectionMember),6);
                        field.Clear();Pump();
                        var proc=Process.GetCurrentProcess();proc.Refresh();
                        Console.WriteLine($"BOARD edges={entries.Length} displayMs={took} grouped=6 memberOpenMs={opened} peakMiB={proc.PeakWorkingSet64/1048576d:F1} windowMs={cold}");
                        Require(proc.PeakWorkingSet64<640L*1048576);
                    });
                    Case("V04 • 关闭详情自动读取、空分类、后退与手动查看关联",()=>{
                        store.Toggle("detailReferences",false);
                        win.Navigate(PageId.Home);var surface=win.Home.Surface;
                        surface.SelectDrive(volume.Id);surface.Level=Kind.Project;surface.Render(false);Pump(120);
                        var tile=surface.Map.Tiles.Single(x=>x.Node.Name=="全部镜头");
                        Click(tile);
                        SpinUntil(()=>Descendants<TextBlock>(win.PaneContent).Any(t=>t.Text.Contains("进入画板后")));
                        Require(win.Board==null);
                        Click(ButtonNamed(win.PaneContent,"查看关联"));SpinUntil(()=>win.Board?.Ready==true);
                        win.CloseBoard();SpinUntil(()=>win.Shade.IsVisible);win.HideDrawer();
                        Eq(surface.Level,Kind.Project);
                        Require(!win.Busy && store.Jobs().Count==0);
                    });
                    Case("V05 • 退出并重新打开后合集、关系、用户设置不依赖新扫描",()=>{
                        win.ForceExit();Pump();
                        clock.Restart();
                        var second=new Store(store.DirectoryPath);win=QAWindow(second);
                        long window=clock.ElapsedMilliseconds;
                        Eq(second.Integrity(),"ok");Eq(second.Collections().Single().Count,600L);
                        Require(!second.Flag("detailReferences",true));
                        Eq(win.Data.Drive(volume.Id).Revision,current.Revision);
                        var link=win.Index.AtPath(win.Data.Drive(volume.Id),project);
                        clock.Restart();
                        var result=win.Index.Relations(win.Data,link,default,true);
                        Eq(result.Items.Count,600);
                        var elapsed=clock.ElapsedMilliseconds;
                        var proc=Process.GetCurrentProcess();
                        var start=proc.TotalProcessorTime;
                        clock.Restart();Pump(1800);proc.Refresh();
                        double cpu=(proc.TotalProcessorTime-start).TotalMilliseconds/clock.Elapsed.TotalMilliseconds/Environment.ProcessorCount*100;
                        Console.WriteLine($"REOPEN windowMs={window} graphMs={elapsed} idleCpuPct={cpu:F2} mainBytes={new FileInfo(Path.Combine(second.DirectoryPath,"space.db")).Length} indexBytes={new FileInfo(win.Index.FileName).Length}");
                    });
                }
                finally{win.ForceExit();Pump();}
            }
            finally{ContentPreview.Reset();app.Shutdown();}
        }
    }
}
