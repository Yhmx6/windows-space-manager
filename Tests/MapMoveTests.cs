using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void MapMoveTests()
        {
            var app=IsolatedApp();
            var area=Dir("方块跨盘样本");
            var one=MakeFolder(area,"WSM-QA-旅行原片");
            var mixed=MakeFolder(area,"混合资料");
            var loose=MakeFolder(area,"照片");
            var hero=Blob(one,"海边.mov",256*1024);
            Blob(one,"火车.mov",20250);
            var note=Blob(mixed,"WSM-QA-读书笔记.pdf",9216);
            var media=Blob(mixed,"不应选中的原片.mov",108800);
            var picture=Blob(loose,"相片.png",16896);
            var data=File.ReadAllBytes(note);
            string dest=Path.Combine(SecondaryRoot,"WSM-Map-QA-"+RunId);
            Require(!File.Exists(dest)&&!Directory.Exists(dest));
            Directory.CreateDirectory(dest);string destKey=Ntfs.Fact(dest).TagKey;
            var db=new Store(Dir("新移动测试索引"));
            var a=Ntfs.VolumeAt(area);var b=Ntfs.VolumeAt(dest);
            Require(a.Id!=b.Id && a.CanChange && b.CanChange);
            db.SaveSnapshot(new Snapshot{Volumes={a,b}});
            var win=QAWindow(db);var view=win.Home.Surface;
            var sink=new DispatcherBin();var targetFile=Path.Combine(dest,Path.GetFileName(note));
            string destinationIdentity=null;
            string folderCopy=Path.Combine(dest,Path.GetFileName(one)),folderKey=null;
            var copyKeys=new Dictionary<string,string>();
            void Finish(Task task){
                SpinUntil(()=>task.IsCompleted,45000);task.GetAwaiter().GetResult();Pump(85);Require(!win.Busy);
            }
            void Show(string cat){
                view.SelectDrive(a.Id);view.Level=cat;view.Render(false);Pump(160);
                if(cat is Kind.Docs or Kind.Media)
                {
                    SpinUntil(()=>!view.LoadingObjects);
                    if(cat==Kind.Media)
                    {
                        var pick=MapSelection.FromTile(Current(),Tile(hero).Node);
                        Require(pick!=null && pick.Path==hero && pick.Key==Ntfs.TryTag(hero) && pick.IsDirectory==false);
                    }
                    Click(view.LocationsMode);
                }
            }
            Volume Current()=>win.Data.Drive(a.Id);
            SpaceTile Tile(string path)=>view.Map.Tiles.Single(t=>t.Node.Leaf?.Source is StoragePart p && Ntfs.Same(p.Path,path));
            MapSelection Select(SpaceTile tile)=>MapSelection.FromTile(Current(),tile.Node);
            MapButton Target(string id)=>view.DiskTabs.Children.OfType<MapButton>().Single(t=>((Volume)t.Tag).Id==id);
            DragDropEffects Send(MapButton button,IDataObject payload,RoutedEvent evt)
            {
                var ct=typeof(DragEventArgs).GetConstructors(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).Single();
                var args=(DragEventArgs)ct.Invoke(new object[]{payload,DragDropKeyStates.LeftMouseButton,DragDropEffects.Move,button,new Point(70,15)});
                args.RoutedEvent=evt;button.RaiseEvent(args);Require(args.Handled);return args.Effects;
            }
            void Reject(Action action){
                bool blocked=false;try{action();}catch(IOException){blocked=true;}Require(blocked,"应拦截越界、失效或替换");
            }
            try
            {
                win.IsolateIndex(new Dictionary<string,string>{{a.Id,area},{b.Id,dest}});
                db.Toggle("watchIndex",false);
                Finish(win.RefreshAll());win.Navigate(PageId.Home);
                view.MovePickerForTest=t=>t.Id==b.Id?dest:null;view.MoveSinkForTest=sink;
                Show(Kind.Media);
                var policy=new FilePolicy(win.Data,db.DirectoryPath);
                var fileEngine=new Transfers(db,policy,sink);
                Case("D01 • 首页方块私有投放数据、盘符高亮、同盘及外来拖入拒绝",()=>{
                    var tile=Tile(one);var selection=Select(tile);Require(selection!=null);
                    Require(tile.ContextMenu?.Items.Count>0);
                    Require(!VolumeScreen.CanDrop(selection,a)&&VolumeScreen.CanDrop(selection,b));
                    var offline=b.Copy();offline.Online=false;Require(!VolumeScreen.CanDrop(selection,offline));
                    var removable=b.Copy();removable.Removable=true;Require(!VolumeScreen.CanDrop(selection,removable));
                    view.ShowMoveLift(selection,tile,new Point(520,213));
                    try
                    {
                        var packet=view.CreateDragData();
                        Require(!packet.GetDataPresent(DataFormats.FileDrop)&&!packet.GetDataPresent(DataFormats.Text));
                        Eq(Send(Target(a.Id),packet,DragDrop.DragOverEvent),DragDropEffects.None);
                        Eq(Send(Target(b.Id),new DataObject(DataFormats.Text,"external"),DragDrop.DropEvent),DragDropEffects.None);
                        Eq(Send(Target(b.Id),packet,DragDrop.DragOverEvent),DragDropEffects.Move);
                        view.MoveGhost(new Point(510,218));Pump(80);
                        Shot(win.Frame,"cross-drag");
                        var wrong=new DataObject(packet.GetFormats(false).Single(),"invalid");
                        Eq(Send(Target(b.Id),wrong,DragDrop.DropEvent),DragDropEffects.None);
                    }
                    finally{view.ClearLift();}
                    Eq(db.Jobs().Count,0);Require(File.Exists(hero)&&!tile.Lifted);
                });
                Case("D02 • 完整目录核对后预览；取消、选错目标盘都不写入",()=>{
                    var tile=Tile(one);var selection=Select(tile);
                    var confirmed=win.Index.InspectMove(Current(),selection,policy,default);
                    Require(confirmed.Folder&&!confirmed.Choose&&confirmed.Files==2);
                    var job=Preview(fileEngine,one,WorkType.Move,dest);
                    win.Index.VerifyMove(Current(),confirmed,job,b.Id,default);
                    Reject(()=>win.Index.VerifyMove(Current(),confirmed,job,a.Id,default));
                    DeclineInTestWindow(win,"跨盘移动预览",()=>{
                        view.ShowMoveLift(selection,tile,new Point(380,165));
                        try{
                            var dataObject=view.CreateDragData();
                            Eq(Send(Target(b.Id),dataObject,DragDrop.DropEvent),DragDropEffects.Move);
                            Eq(Send(Target(b.Id),dataObject,DragDrop.DropEvent),DragDropEffects.None);
                        }finally{view.ClearLift();}
                    });
                    view.MovePickerForTest=_=>area;Finish(view.BeginMapMove(selection,b.Id));
                    view.MovePickerForTest=_=>null;Finish(view.BeginMapMove(selection,b.Id));
                    view.MovePickerForTest=_=>dest;
                    Require(File.Exists(hero)&&!Directory.EnumerateFileSystemEntries(dest).Any() && db.Jobs().Count==0);
                });
                Case("D03 • 不移动应用、游戏、共享、着色器、系统和未核实占用；一级分类保留精确范围",()=>{
                    foreach(string type in new[]{Kind.Game,Kind.App,Kind.System,Kind.Shared,Kind.Residual,Kind.Pending}){
                        var part=new StoragePart{Title="测试",Path=one,Bytes=500,Files=1,Owner="prod",Kind=type};
                        var leaf=new SpaceLeaf{Id=part.Owner,Name=part.Title,Category=type,Source=part,Bytes=500};
                        Require(MapSelection.FromTile(Current(),SpaceNode.One(leaf))==null);
                        Require(MapSelection.FromTile(Current(),SpaceNode.Group("section:"+type,type,new[]{leaf}))==null);
                    }
                    Require(MapSelection.FromRow(Current(),new AnalysisRow{Volume=a.Id,Path=Path.Combine(one,@"DXCache\item.bin"),Key="test",Owner="o",Category=Kind.Project})==null);
                    Eq(Kind.Display(Kind.Residual),"文件统计以外的占用");
                    Show("");var doc=view.Map.Tiles.Single(t=>t.Node.Name==Kind.Docs);
                    var request=Select(doc);
                    Require(request.Collection);
                    Finish(view.BeginMapMove(request,b.Id));Require(win.Shade.IsVisible&&win.PaneTitle.Text=="选择具体内容");
                    Eq(db.Jobs().Count,0);win.HideDrawer();
                });
                Case("D04 • 目录新增与同名替换在实际移动预览之前被阻止",()=>{
                    Show(Kind.Media);
                    var sel=Select(Tile(loose));
                    var before=win.Index.InspectMove(Current(),sel,policy,default);
                    var replaced=File.ReadAllBytes(picture);
                    File.Move(picture,Path.Combine(area,"原有测试对象.png"));File.WriteAllBytes(picture,replaced);
                    var swapped=Preview(fileEngine,loose,WorkType.Move,dest);
                    Reject(()=>win.Index.VerifyMove(Current(),before,swapped,b.Id,default));
                    Directory.CreateDirectory(Path.Combine(loose,"后来添加的空目录"));
                    var added=Preview(fileEngine,loose,WorkType.Move,dest);
                    Reject(()=>win.Index.VerifyMove(Current(),before,added,b.Id,default));
                    Require(!Directory.EnumerateFileSystemEntries(dest).Any()&&db.Jobs().Count==0);
                });
                Case("D06 • 首页明细行与菜单以同一身份投放，取消不写入",()=>{
                    Show(Kind.Docs);
                    view.Open(Tile(mixed).Node);OpenObjectFolder(win);
                    SpinUntil(()=>view.VisiblePage?.Items.Any(x=>x.Path==note)==true);
                    var row=view.VisiblePage.Items.Single(z=>z.Path==note);
                    var sel=MapSelection.FromRow(Current(),row);
                    Require(sel!=null && sel.Key==Ntfs.TryTag(note) && sel.IsDirectory==false);
                    var control=Descendants<Button>(view.ReadingArea).Single(z=>ReferenceEquals(z.Tag,row));
                    Require(control.ContextMenu.Items.OfType<MenuItem>().Any(m=>m.Header.ToString().Contains("跨盘移动到")));
                    DeclineInTestWindow(win,"跨盘移动预览",()=>{
                        view.ShowMoveLift(sel,null,new Point(414,185));
                        try{Eq(Send(Target(b.Id),view.CreateDragData(),DragDrop.DropEvent),DragDropEffects.Move);}
                        finally{view.ClearLift();}
                    });
                    Require(File.Exists(note)&&File.Exists(media)&&db.Jobs().Count==0);
                    view.Back();Pump();
                });
                Case("D05 • 混合资料只选文档，跨卷确认、校验、系统回收和隔离还原",()=>{
                    Show(Kind.Docs);var item=Select(Tile(mixed));Require(item!=null);
                    var inspected=win.Index.InspectMove(Current(),item,policy,default);
                    Require(inspected.Choose);
                    Finish(view.BeginMapMove(item,b.Id));
                    Require(win.Shade.IsVisible&&win.PaneTitle.Text=="选择具体内容");
                    var options=Descendants<Button>(win.PaneContent).Where(z=>AutomationProperties.GetName(z).StartsWith("核对 ")).ToArray();
                    Eq(options.Length,1);
                    Require(AutomationProperties.GetName(options[0]).Contains(Path.GetFileName(note)));
                    Shot(win.Frame,"cross-scope");
                    int accepted=0;Exception failed=null;
                    var watch=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(80)};
                    watch.Tick+=(s,e)=>{
                        var popup=win.OwnedWindows.OfType<Window>().FirstOrDefault(z=>z.IsVisible);if(popup==null)return;
                        watch.Stop();
                        try{
                            var rows=Ui.FindChild<PlanList>(popup);
                            var entry=rows.Items.Cast<PlanItem>().Single();
                            Require(entry.Source==note && entry.Target==targetFile && Ntfs.Under(note,Root) && Ntfs.Under(targetFile,dest));
                            Require(entry.Files.Count==1 && File.Exists(note)&&File.Exists(media)&&!File.Exists(targetFile));
                            accepted++;
                            var button=Descendants<Button>(popup).Single(z=>AutomationProperties.GetName(z)=="确认移动");
                            Require(button.IsEnabled);
                            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
                        }
                        catch(Exception ex){failed=ex;popup.DialogResult=false;}
                    };
                    try{
                        watch.Start();Click(options[0]);
                        SpinUntil(()=>failed!=null||accepted==1 && !win.Busy && db.Jobs().Any(j=>j.Finished),30000);
                        if(failed!=null)throw failed;
                        SpinUntil(()=>!win.Busy && db.Job(db.Jobs().Single().Id).IndexNote.Contains("已复核操作位置"),30000);
                        Eq(accepted,1);
                        Require(File.Exists(media)&&!File.Exists(note)&&File.Exists(targetFile)&&File.ReadAllBytes(targetFile).SequenceEqual(data));
                        destinationIdentity=Ntfs.Fact(targetFile).TagKey;
                        sink.Bin.Restore();win.HideDrawer();
                        Require(File.ReadAllBytes(note).SequenceEqual(data) && File.Exists(media));
                        Eq(db.Jobs().Count,1);Eq(win.Data.Drive(b.Id).Measured,Ntfs.Fact(targetFile).Allocated);
                    }finally{watch.Stop();}
                });
                Case("D07 • 完整文件夹由顶部盘签接收，确认后校验每个成员，并还原原卷文件夹",()=>
                {
                    Show(Kind.Media);var tile=Tile(one);
                    var pick=Select(tile);Require(pick!=null);
                    var expected=Directory.GetFiles(one).ToDictionary(f=>Path.GetFileName(f),f=>File.ReadAllBytes(f));
                    Require(expected.Count==2 && !Directory.Exists(folderCopy) && Ntfs.TryTag(dest)==destKey);
                    int previews=0;Exception failed=null;
                    var watch=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(90)};
                    watch.Tick+=(s,e)=>{
                        var popup=win.OwnedWindows.OfType<Window>().FirstOrDefault(x=>x.IsVisible);
                        if(popup==null)return;
                        watch.Stop();
                        try{
                            var plan=Ui.FindChild<PlanList>(popup);
                            Require(plan!=null && plan.Items.Count==1);
                            var entry=plan.Items.Cast<PlanItem>().Single();
                            Require(entry.Source==one && entry.Target==folderCopy && entry.Folder && entry.Count==2 &&
                                Ntfs.Under(entry.Source,Root) && Ntfs.Under(entry.Target,dest) && !Directory.Exists(folderCopy));
                            var btn=Descendants<Button>(popup).Single(x=>AutomationProperties.GetName(x)=="确认移动");
                            Require(btn.IsEnabled);
                            previews++;
                            ((IInvokeProvider)new ButtonAutomationPeer(btn).GetPattern(PatternInterface.Invoke)).Invoke();
                        }
                        catch(Exception ex){failed=ex;popup.DialogResult=false;}
                    };
                    try{
                        watch.Start();
                        view.ShowMoveLift(pick,tile,new Point(420,174));
                        try{
                            var packet=view.CreateDragData();
                            Eq(Send(Target(b.Id),packet,DragDrop.DragOverEvent),DragDropEffects.Move);
                            Eq(Send(Target(b.Id),packet,DragDrop.DropEvent),DragDropEffects.Move);
                        }
                        finally{view.ClearLift();}
                        SpinUntil(()=>failed!=null||previews==1 && !win.Busy && db.Jobs().Count==2 &&
                            db.Jobs().All(j=>db.Job(j.Id).IndexNote.Contains("已复核操作位置")),32000);
                        if(failed!=null)throw failed;
                        Require(!Directory.Exists(one) && Directory.Exists(folderCopy) && File.Exists(media));
                        folderKey=Ntfs.Fact(folderCopy).TagKey;
                        foreach(var part in expected){
                            var f=Path.Combine(folderCopy,part.Key);
                            Require(File.ReadAllBytes(f).SequenceEqual(part.Value));
                            copyKeys.Add(f,Ntfs.Fact(f).TagKey);
                        }
                        var done=db.Jobs().Select(j=>db.Job(j.Id)).Single(j=>j.Items[0].Source==one);
                        Require(done.Items.Single().Recycled && done.Items.Single().Submitted && done.State=="已完成");
                        Require(done.Readings.Any(x=>x.Id==a.Id && x.After.HasValue) && done.Readings.Any(x=>x.Id==b.Id && x.After.HasValue),
                            "移动后应分别记录两块盘的实际可用空间");
                        sink.Bin.Restore();win.HideDrawer();Eq(previews,1);
                        foreach(var part in expected)Require(File.ReadAllBytes(Path.Combine(one,part.Key)).SequenceEqual(part.Value));
                        Console.WriteLine("TILE_MOVE targetVolumes=2 folderFiles=2 fileGroups=1 previews=2 jobs=2 bytesVerified=True restored=True unrelatedRemaining=True");
                    }finally{watch.Stop();}
                });
            }
            finally
            {
                if(win.IsLoaded)win.ForceExit();Pump();sink.Bin.Restore();
                if(Ntfs.SafeParents(dest,out _) && Ntfs.TryTag(dest)==destKey)
                {
                    if(destinationIdentity!=null && File.Exists(targetFile) && Ntfs.Under(targetFile,dest)&& Ntfs.TryTag(targetFile)==destinationIdentity)
                        File.Delete(targetFile);
                    if(folderKey!=null && Directory.Exists(folderCopy)&&Ntfs.Under(folderCopy,dest)&&Ntfs.SafeParents(folderCopy,out _)&&Ntfs.TryTag(folderCopy)==folderKey){
                        foreach(var pair in copyKeys)
                            if(Ntfs.Under(pair.Key,folderCopy)&&Ntfs.TryTag(pair.Key)==pair.Value)File.Delete(pair.Key);
                        if(!Directory.EnumerateFileSystemEntries(folderCopy).Any())Directory.Delete(folderCopy);
                    }
                    if(!Directory.EnumerateFileSystemEntries(dest).Any())Directory.Delete(dest);
                }
                app.Shutdown();
            }
        }
    }
}
