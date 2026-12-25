using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ObjectTests()
        {
            var app=IsolatedApp();
            var root=Dir("图形工作室");
            var db=new Store(Dir("方块资料库"));
            var files=MakeFolder(root,"旅途相册");
            string[] labels={"落日港湾","去海边的路","岛屿与云","山谷日出","初冬","停泊","秋日来信","风景笔记","远岸"};
            for(int i=0;i<labels.Length;i++)
                File.WriteAllBytes(Path.Combine(files,labels[i]+".jpg"),TestImage(new JpegBitmapEncoder{QualityLevel=92},1440-i*95,840-i*46,i));
            var edit=MakeFolder(root,"海风来信");
            File.WriteAllBytes(Path.Combine(edit,"preview.png"),TestImage(new PngBitmapEncoder(),1400,800,0));
            Blob(edit,"工作副本.fcpxml",32768);
            Blob(MakeFolder(edit,"原始素材"),"海岛.mov",262144);
            Blob(MakeFolder(edit,"导出"),"预览短片.mp4",196608);
            Blob(MakeFolder(edit,"代理媒体"),"代理.mp4",65536);
            var notes=MakeFolder(root,"项目笔记");
            for(int i=0;i<25;i++)Blob(notes,$"第{i+1:D2}次拍摄计划和足够长的全名用于检查窄方块显示.md",4096*(i+1));
            File.WriteAllBytes(Path.Combine(notes,"旅行手册.pdf"),PdfFixture().Concat(new byte[131072]).ToArray());
            string archive=MakeFolder(root,"历史归档");
            for(int i=0;i<87;i++)Blob(archive,$"原始资料-{i+1:D3}.zip",4096*(1+i%9));
            File.WriteAllBytes(Path.Combine(archive,"无分配.zip"),Array.Empty<byte>());
            for(int i=0;i<40;i++)Blob(files,$"未知类型-{i+1:D2}.abcxyz",8192+i*4096);
            var vol=Ntfs.VolumeAt(root);
            var index=new FileIndex(db);
            var snap=index.Update(new Snapshot{Volumes={vol}},vol.Id,db.Preferences(),default,full:true,testRoot:root);
            var disk=snap.Drive(vol.Id);
            disk.Label="作品盘";disk.Free=disk.Available=1048576;disk.Total=disk.Measured+disk.Free+65536;
            db.SaveSnapshot(snap);
            var win=QAWindow(db);
            try
            {
                var s=win.Home.Surface;
                var cols=s.Map;
                win.Width=1360;win.Height=760;
                void Select(string category)
                {
                    win.HideDrawer();s.SelectDrive(disk.Id);Pump(80);
                    Click(cols.Tiles.Single(x=>x.Node.Name==category));
                    SpinUntil(()=>!s.LoadingObjects && cols.Tiles.Count>0);
                    Pump();
                }
                string Text() => string.Join(" ",Descendants<TextBlock>(win.PaneContent).Select(x=>x.Text));
                void Bounds()
                {
                    win.UpdateLayout();
                    var rect=new Rect(win.Drawer.TranslatePoint(new Point(),win.Frame),win.Drawer.RenderSize);
                    Require(rect.Width>=520 && rect.Left>=0 && rect.Right<=win.Frame.ActualWidth+1);
                    Require(rect.Top>=39 && rect.Bottom<=win.Frame.ActualHeight && win.PaneScroll.ViewportHeight>100);
                    foreach(var b in Descendants<Button>(win.PaneFoot).Where(x=>x.IsVisible))
                    {
                        var pt=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),win);
                        Require(Ui.Parent<Button>(win.InputHitTest(pt) as DependencyObject)==b,"未命中 "+AutomationProperties.GetName(b));
                    }
                }
                Case("O01 • 本地实图覆盖九个媒体方块，项目图与内容分开，弹窗定位与返回",()=>{
                    Select(Kind.Media);
                    SpinUntil(()=>cols.Tiles.Count==9 && cols.Tiles.All(x=>x.HasArtwork));
                    CheckMap(s,1);Eq(cols.Tiles.Sum(x=>x.Node.Bytes??0),cols.Group.Bytes??0);
                    Shot(win.Frame,"objects-media");
                    var tile=cols.Tiles.First();tile.Focus();Click(tile);Pump();
                    Bounds();Require(Text().Contains("占照片视频音乐") && Text().Contains("占已用空间"));
                    Require(win.Drawer.HorizontalAlignment==HorizontalAlignment.Center && s.Analysis==null);
                    Shot(win.Frame,"objects-photo");
                    Require(win.TryBack());Pump();
                    Eq(s.Level,Kind.Media);Eq(s.Selected,disk.Id);Require(cols.Tiles.Contains(tile));
                    Click(s.LocationsMode);Pump();Require(cols.Tiles.Single().Node.Name=="旅途相册");
                    Click(s.LocationsMode);SpinUntil(()=>cols.Tiles.Count==9);
                    Select(Kind.Project);SpinUntil(()=>cols.Tiles.Single().HasArtwork);
                    Click(cols.Tiles.Single());SpinUntil(()=>Text().Contains("代理媒体") && Text().Contains("导出成品"));
                    Require(Text().Contains("原始素材") && Text().Contains("工程文件"));
                    Shot(win.Frame,"objects-project");
                    OpenObjectFolder(win);SpinUntil(()=>s.VisiblePage!=null);
                    Eq(s.Analysis.Path,edit);s.Back();Eq(s.Level,Kind.Project);
                });
                Case("O02 • 26 个文档逐页核账、无尾组，长文件名、窄窗、模拟 150% 与深色",()=>{
                    Select(Kind.Docs);
                    Click(s.DensityOne);SpinUntil(()=>!s.LoadingObjects);
                    var found=new HashSet<string>();
                    long total=0,previous=long.MaxValue;
                    while(true)
                    {
                        SpinUntil(()=>!s.LoadingObjects);
                        Require(cols.Tiles.Count>0 && cols.Tiles.All(t=>!t.Node.IsGroup));
                        foreach(var t in cols.Tiles)
                        {
                            Require(found.Add(t.Node.Key));Require(t.Node.Bytes<=previous);
                            total+=t.Node.Bytes.Value;previous=t.Node.Bytes.Value;
                            Require(t.BaseHint.Contains(t.Node.Name));
                        }
                        if(!s.NextObjects.IsEnabled)break;
                        Click(s.NextObjects);
                    }
                    Eq(found.Count,26);Eq(total,cols.Group.Bytes.Value);Require(s.PrevObjects.IsVisible);
                    int offset=s.ObjectOffset;
                    var target=cols.Tiles.First();Click(target);Pump(120);Bounds();
                    Require(Text().Contains(target.Node.Name));Click(win.Dismiss);Eq(s.ObjectOffset,offset);
                    win.Width=840;win.Height=545;Pump(240);s.ToggleNight();Pump(180);
                    SpinUntil(()=>!s.LoadingObjects && cols.Tiles.Count>0);
                    Click(cols.Tiles.First());Pump(140);Bounds();
                    Shot(win.Frame,"objects-compact",1.5);win.HideDrawer();
                    s.ToggleNight();win.Width=1360;win.Height=760;Pump(160);
                });
                Case("O05 • 归档与待核对文件分页，忽略零实占，快速选档、查询取消与后台刷新",()=>{
                    Select(Kind.Archive);
                    int count=s.PageSize;
                    Require(s.NextObjects.IsEnabled && s.LocationsMode.IsVisible);
                    Click(s.NextObjects);SpinUntil(()=>!s.LoadingObjects && cols.Tiles.Count>0);
                    var key=cols.PageObjects.First().Id;
                    Click(s.ExpandAll);Click(s.DensityOne);Click(s.DensityAuto);
                    SpinUntil(()=>!s.LoadingObjects && cols.PageObjects.Length>0);
                    Require(cols.PageObjects.Any(x=>x.Id==key));Require(s.PageSize>count);
                    CheckMap(s,1);Eq(s.ObjectOffset,0);
                    var first=cols.Tiles[0];
                    s.Publish(new Dictionary<string,HashSet<string>>{{disk.Id,new HashSet<string>()}});
                    Require(cols.Tiles.Count>0 && first==cols.Tiles.First(),"同页刷新不白屏");
                    SpinUntil(()=>!s.LoadingObjects);Require(first==cols.Tiles.First());
                    var ids=new HashSet<string>(Info.CI);long bytes=0;
                    for(int i=0;i<10;i++)
                    {
                        foreach(var row in cols.PageObjects){Require(ids.Add(row.Id));bytes+=row.Bytes.Value;}
                        if(!s.NextObjects.IsEnabled)break;
                        Click(s.NextObjects);SpinUntil(()=>!s.LoadingObjects);
                    }
                    Eq(ids.Count,87);Eq(bytes,cols.Group.Bytes.Value);Require(s.MapCaption.Text.Contains("87 项"));
                    int priorOffset=s.ObjectOffset;
                    Click(s.ExpandAll);SpinUntil(()=>!s.LoadingObjects && cols.Expanded!=null && cols.Expanded.Rendered.Any());
                    Require(!s.PageSteps.IsVisible && s.IsExpanded);
                    var expanded=cols.Expanded;
                    expanded.ScrollToTop();Pump(180);
                    var expandedIds=new HashSet<string>(Info.CI);
                    for(int slide=0;slide<15;slide++)
                    {
                        SpinUntil(()=>!expanded.Reading);
                        foreach(var x in expanded.Rendered)expandedIds.Add(x.Id);
                        if(expanded.VerticalOffset>=expanded.ScrollableHeight-1)break;
                        expanded.PageDown();Pump(180);
                    }
                    Require(ids.SetEquals(expandedIds),"分页与全展开的文件集合不同");
                    Click(s.ExpandAll);SpinUntil(()=>!s.LoadingObjects);Eq(s.ObjectOffset,priorOffset);
                    Click(s.LocationsMode);Pump(80);Require(!s.LoadingObjects && !s.PageSteps.IsVisible);
                    Click(s.LocationsMode);SpinUntil(()=>!s.LoadingObjects);
                    s.SelectDrive(disk.Id);Pump(70);Click(cols.OtherUsed);Pump();
                    var button=Descendants<Button>(win.PaneContent).Single(x=>AutomationProperties.GetName(x)==Kind.Display(Kind.Pending));
                    Click(button);SpinUntil(()=>!s.LoadingObjects && cols.Tiles.Count>0);Eq(s.Level,Kind.Pending);
                    var item=cols.Tiles.First();Require(MapSelection.FromTile(cols.Data.Disk,item.Node)==null);
                    Click(item);Pump(120);Bounds();
                    Require(Descendants<Button>(win.PaneFoot).Any(x=>AutomationProperties.GetName(x)=="核对归属"));
                    win.HideDrawer();Click(s.DensityOne);SpinUntil(()=>!s.LoadingObjects);
                    Eq(db.Jobs().Count,0);
                });
                Case("O06 • 全机只读核对、取消、返回单盘并查看已测证据，索引和原件不变",()=>{
                    long gen=disk.Generation,rev=disk.Revision,amount=disk.Measured;
                    Button Command(string name)=>Descendants<Button>(win.PaneFoot).Single(b=>AutomationProperties.GetName(b)==name);
                    s.SelectDrive(VolumeScreen.EveryDisk);Pump(100);
                    Click(cols.OtherUsed);Pump(100);Click(Command("再查一次（只读）"));
                    if(win.PaneTitle.Text=="只读核对")Click(Command("取消"));
                    SpinUntil(()=>win.PaneTitle.Text=="全部磁盘的用量与核对");Pump(180);
                    Click(Command("再查一次（只读）"));
                    SpinUntil(()=>Text().Contains("只读核对结果") || Text().Contains("结果未采用"),12000);
                    Require(Text().Contains("只读核对结果"),Text());
                    var link=Descendants<Button>(win.PaneContent).Single(b=>AutomationProperties.GetName(b)=="用量详情");
                    Click(link);Pump(120);
                    Require(Text().Contains("只读核对结果") && Text().Contains("只读核对了"));
                    win.HideDrawer();Pump();
                    using var sql=index.Read();
                    Eq(sql.Long("SELECT rev FROM scan WHERE g=$0",gen),rev);
                    Eq(win.Data.Drive(disk.Id).Measured,amount);
                    Eq(db.Jobs().Count,0);Eq(Directory.GetFiles(archive).Length,88);
                });
                Case("O03 • 切盘保留分类，空分类提示，快速点选与过期读取不复写当前页面",()=>{
                    Select(Kind.Media);
                    var empty=new Volume{Id="blank",Label="隔离样本",Root=@"Q:\",Online=true,Format="NTFS",
                        Total=1000,Free=500,Available=500,Generation=99};
                    win.Data.Volumes.Add(empty);s.Reload();Pump();
                    s.SwitchTab(empty.Id);Pump(140);
                    Eq(s.Level,Kind.Media);Eq(cols.Tiles.Count,0);Require(cols.PageNote.Contains("没有"));
                    for(int k=0;k<12;k++){s.SwitchTab(disk.Id);s.SwitchTab(empty.Id);}
                    Pump(240);Eq(s.Level,Kind.Media);Eq(s.Selected,empty.Id);Eq(cols.Tiles.Count,0);
                    s.SwitchTab(VolumeScreen.EveryDisk);SpinUntil(()=>!s.LoadingObjects && cols.Tiles.Count==9);
                    s.SwitchTab(disk.Id);SpinUntil(()=>!s.LoadingObjects && cols.Tiles.Count==9);
                    Require(win.Db.Jobs().Count==0);
                    win.Data.Volumes.Remove(empty);s.SelectDrive(disk.Id);
                });
                Case("O04 • 同一应用全机 40 GiB，分盘 12 GiB，两种占比与一条累计使用记录",()=>{
                    const long gib=1L<<30;
                    var data=ReferenceData();AttachPreviewIcons(data);
                    var soft=data.Apps[0];soft.Roots.Clear();soft.Name="远山工作室";soft.Kind="桌面应用";soft.Exe=@"D:\工作室\Studio.exe";
                    win.Data.Apps.Clear();win.Data.Apps.Add(soft);win.Data.Volumes.Clear();
                    int i=0;
                    foreach(var d in data.Volumes)
                    {
                        long size=new[]{8L,12L,20L}[i]*gib;
                        d.Label=new[]{"系统盘","工作盘","作品盘"}[i];d.Total=gib*256;d.Available=d.Free=gib*192;
                        d.Online=true;d.IndexError=null;d.IndexRoot=d.Root;d.Generation=98+i;d.Breakdown.Clear();
                        var location=d.Root+new[]{@"用户资料\远山工作室","工作室",@"工具资源\远山工作室"}[i];
                        var role=new[]{"用户资料","应用本体","附加资源"}[i];
                        d.Breakdown.Add(new StoragePart{Kind=Kind.App,Title=soft.Name,Owner=soft.Id,Path=location,Role=role,Files=1200,Bytes=size});
                        d.Breakdown.Add(new StoragePart{Kind=Kind.App,Title="青鸟笔记",Owner="notes"+i,Path=d.Root+"笔记",Role="应用数据",Files=22,Bytes=4*gib});
                        d.Measured=size+4*gib;
                        soft.Roots.Add(new RootInfo{VolId=d.Id,Path=location,Role=role,Bytes=size});
                        win.Data.Volumes.Add(d);i++;
                    }
                    var log=new HistoryRead{ReadAt=DateTime.Now};
                    log.Rows.Add(new HistoryRecord{Identity="exe:"+soft.Exe,Program=soft.Exe,Label=soft.Name,
                        Stamp=new DateTime(2026,12,24,3,18,0,DateTimeKind.Utc),Millis=18180000,Switches=57});
                    win.History.SetFixture(log,win.Data,win.Prefs);
                    s.SelectDrive(VolumeScreen.EveryDisk);Click(cols.Tiles.Single(t=>t.Node.Name==Kind.App));
                    Click(cols.Tiles.Single(t=>t.Node.Name==soft.Name));SpinUntil(()=>Text().Contains("附加资源"));
                    Bounds();Require(Text().Contains("40 GiB") && Text().Contains("76.9%") && Text().Contains("20.8%"),Text());
                    Require(Text().Contains("5 时 3 分"));Shot(win.Frame,"objects-all");
                    win.HideDrawer();s.SwitchTab(data.Volumes[1].Id);Pump(180);Eq(s.Level,Kind.App);
                    Click(cols.Tiles.Single(t=>t.Node.Name==soft.Name));SpinUntil(()=>Text().Contains("其他磁盘"));
                    Require(Text().Contains("12 GiB") && Text().Contains("75%") && Text().Contains("18.8%"),Text());
                    Require(Text().Contains("5 时 3 分"));Bounds();Shot(win.Frame,"objects-single");
                    win.HideDrawer();Eq(s.Level,Kind.App);Eq(s.Selected,data.Volumes[1].Id);
                    win.Navigate(PageId.Stats);Pump();
                    var stats=(StatsView)win.ContentArea.Content;
                    stats.Sort.SelectedItem="按占用空间";Pump();
                    var history=stats.Leaders.Items.Cast<HistoryItem>().Single();
                    Eq(history.Occupied,40*gib);Eq(history.Millis,18180000L);
                    Require(win.Db.Jobs().Count==0);
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
