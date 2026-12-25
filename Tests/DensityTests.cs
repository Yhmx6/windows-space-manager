using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void DensityTests()
        {
            var runtime=IsolatedApp();
            var data=DenseData();
            AttachPreviewIcons(new Snapshot{Apps=data.Apps.Take(23).ToList()});
            const long gb=1L<<30;
            foreach(var disk in data.Volumes)
            {
                disk.IndexRoot=disk.Root;disk.Generation=3;disk.Breakdown.Clear();
                disk.IndexError=null;disk.NeedsCheck=false;disk.Whole=true;
                disk.SweepTime=DateTime.Today.AddHours(12).ToUniversalTime().Ticks;
                foreach(var app in data.Apps.Where(a=>a.On(disk.Id) && a.SizeOn(disk.Id)>0))
                    disk.Breakdown.Add(new StoragePart{Kind=app.Kind=="Steam 游戏"?Kind.Game:Kind.App,Owner=app.Id,
                        Role="应用本体",Title=app.Name,Bytes=app.SizeOn(disk.Id).Value,Files=60,Path=app.Roots.First().Path});
                void Extra(string kind,string name,int amount)
                {
                    disk.Breakdown.Add(new StoragePart{Title=name,Kind=kind,Bytes=amount*gb,Files=42,
                        Path=disk.Root+name,Owner=kind+"|"+disk.Id,Role="示例文件",Reason="演示用量"});
                }
                Extra(Kind.Archive,"归档",5);Extra(Kind.System,"系统组件",10);Extra(Kind.Pending,"待核对目录",3);
                Extra(Kind.Shared,"运行库",2);Extra(Kind.Docs,"项目说明",3);Extra(Kind.Media,"影像库",7);
                Extra(Kind.Project,"样片工程",12);Extra(Kind.Downloads,"下载",4);
                disk.Measured=disk.Breakdown.Sum(x=>x.Bytes);
                disk.Total=Math.Max(256*gb,disk.Measured+65*gb);
                disk.Free=disk.Available=disk.Total-disk.Measured-6*gb;
                disk.Capacity=new DiskCapacity{Reserved=gb,StorageReserve=gb/2};
            }
            var store=new Store(Dir("可用区域与密度"));
            store.Set("tileDensity","99");store.SaveSnapshot(data);
            var win=QAWindow(store);var ui=win.Home.Surface;var map=ui.Map;
            try
            {
                // 仅给离线排版夹具补齐扫描状态。实际 SQLite 读取另在文件分页用例验证。
                foreach(var d in win.Data.Volumes){d.IndexError=null;d.NeedsCheck=false;d.CheckNote="";}
                var drive=win.Data.Volumes.First();
                void Size(int w,int h){win.Width=w;win.Height=h;Pump(250);}
                void Layout()
                {
                    Pump(125);CheckMap(ui,3);
                    foreach(var b in new[]{ui.DensityAuto,ui.DensityOne,ui.ExpandAll,ui.PrevObjects,ui.NextObjects})
                    {
                        if(!b.IsVisible || !b.IsEnabled)continue;
                        var pt=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),win);
                        Require(Ui.Parent<Button>(win.InputHitTest(pt) as DependencyObject)==b,b.Name+" 点击被挡住");
                    }
                    Require(ui.MapCaption.ActualWidth>92,"标题区过窄");
                    Require(map.Tiles.All(t=>t.Spot.Square.Width>=48 && t.Spot.Square.Height>=42));
                    Console.WriteLine($"TILES window={win.ActualWidth}x{win.ActualHeight} level={ui.CurrentDensity} pageSize={ui.PageSize} count={map.Tiles.Count} offset={ui.ObjectOffset} minWidth={map.Tiles.Min(t=>t.Spot.Square.Width):F1} minHeight={map.Tiles.Min(t=>t.Spot.Square.Height):F1}");
                }
                Case("T01 • 自动与标准切换，顺序唯一，容量与占比分母固定",()=>{
                    Size(1360,800);ui.SelectDrive(drive.Id);Pump(120);
                    Click(map.Tiles.Single(t=>t.Node.Name==Kind.App));Layout();
                    Eq(ui.CurrentDensity,0);Click(ui.DensityOne);Layout();
                    int count=ui.PageSize;Eq(ui.CurrentDensity,1);
                    var expected=map.Group.Items;
                    Require(expected.Length>count*3);
                    Eq(map.Tiles.Count,count);Shot(win.Frame,"density-1");
                    Click(ui.DensityAuto);Layout();Require(ui.PageSize>count);Eq(map.Tiles.Count,ui.PageSize);
                    var rows=new List<SpaceLeaf>();
                    while(true)
                    {
                        rows.AddRange(map.PageObjects);
                        if(!ui.NextObjects.IsEnabled)break;
                        Click(ui.NextObjects);Layout();
                    }
                    Require(rows.Select(x=>x.Id).SequenceEqual(expected.Select(x=>x.Id)));
                    Eq(rows.Sum(x=>x.Bytes),map.Group.Bytes);Eq(VolumeScreen.ReadDensity(store),0);
                });
                Case("T02 • 换密度、调高窗口、缩小至最小尺寸、模拟高 DPI 与主题切换保留原方块",()=>{
                    Click(ui.PrevObjects);Layout();
                    var current=map.Tiles[map.Tiles.Count-3];
                    string key=current.Node.Leaf.Id;
                    Click(current);Pump(90);Require(win.Shade.IsVisible);win.HideDrawer();Pump(80);
                    Click(ui.DensityOne);Layout();Require(map.PageObjects.Any(x=>x.Id==key));
                    Size(1360,600);Layout();int a=ui.PageSize;
                    Size(1360,1010);Layout();Require(ui.PageSize>a);Require(map.PageObjects.Any(x=>x.Id==key));
                    Size(840,545);Click(ui.DensityAuto);Layout();Require(map.PageObjects.Any(x=>x.Id==key));
                    win.SetAppearance(true);Layout();Require(map.PageObjects.Any(x=>x.Id==key));
                    Shot(win.Frame,"density-small",1.5);
                    Size(1920,1080);Layout();Require(ui.PageSize>50 && map.PageObjects.Any(x=>x.Id==key));
                    var initial=map.Tiles.ToArray();
                    ui.Publish(new Dictionary<string,HashSet<string>>{{drive.Id,new HashSet<string>()}});Pump(120);
                    Require(initial.SequenceEqual(map.Tiles),"同页更新不重建方块");
                    win.SetAppearance(false);Size(1360,800);
                });
                Case("T05 • 自动档宽高分别生效，翻页可见可点击、方向键和对象锚点",()=>{
                    ui.SelectDrive(drive.Id);Pump(150);
                    Click(map.Tiles.Single(t=>t.Node.Name==Kind.App));Click(ui.DensityAuto);Layout();
                    Eq(VolumeScreen.ReadDensity(store),0);
                    Size(1360,800);Layout();int initial=ui.PageSize;
                    Shot(win.Frame,"density-auto");
                    Size(1360,1000);Layout();int tall=ui.PageSize;Require(tall>initial);
                    Size(1920,1000);Layout();Require(ui.PageSize>tall);
                    Size(840,545);Layout();Require(ui.PageSize<initial);
                    Eq(Grid.GetRow(ui.PageStrip),1);Require(ui.PageSteps.IsVisible);
                    void Pager()
                    {
                        foreach(var b in new[]{ui.PrevObjects,ui.NextObjects})
                        {
                            Require(b.IsVisible && b.ActualWidth>=88 && b.ActualHeight>=36 && b.BorderThickness.Left>=1 && b.Focusable);
                            Require(b.TranslatePoint(new Point(b.ActualWidth,0),ui).X<=ui.ActualWidth);
                            Require(b.TranslatePoint(new Point(0,0),ui).X>=0);
                            Eq(b.Content.ToString(),b==ui.PrevObjects?"← 上一页":"下一页 →");
                        }
                        Require(ui.PageCaption.Text.StartsWith("第 ") && ui.PageCaption.Text.EndsWith(" 页"));
                    }
                    void Press(Key key)
                    {
                        var k=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(win),Environment.TickCount,key)
                            {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                        ui.RaiseEvent(k);Require(k.Handled);Layout();
                    }
                    Require(!ui.PrevObjects.IsEnabled && ui.NextObjects.IsEnabled);Pager();
                    Press(Key.PageDown);Eq(ui.ObjectOffset,ui.PageSize);Pager();
                    string second=map.PageObjects[0].Id;
                    Press(Key.PageUp);Eq(ui.ObjectOffset,0);
                    Click(ui.NextObjects);Layout();Eq(map.PageObjects[0].Id,second);
                    Shot(win.Frame,"density-auto-small");
                    var target=map.Tiles.Last();string owner=target.Node.Leaf.Id;
                    Click(target);win.HideDrawer();Size(1360,800);Layout();
                    Require(map.PageObjects.Any(x=>x.Id==owner));
                    Size(840,545);Layout();Require(map.PageObjects.Any(x=>x.Id==owner));
                    while(ui.PrevObjects.IsEnabled)Click(ui.PrevObjects);
                    var all=new List<SpaceLeaf>();
                    do
                    {
                        Pager();Eq(ui.ObjectOffset,all.Count);all.AddRange(map.PageObjects);
                        if(!ui.NextObjects.IsEnabled)break;
                        Click(ui.NextObjects);
                    }while(all.Count<500);
                    Require(map.Group.Items.Select(x=>x.Id).SequenceEqual(all.Select(x=>x.Id)));
                    Eq(map.Group.Bytes,all.Sum(x=>x.Bytes));
                    Eq(ui.PrevObjects.Tag,"lead");Require(!ui.NextObjects.IsEnabled);
                    Shot(win.Frame,"density-last");
                    for(int i=0;i<9;i++){win.Width=840+i*39;win.Height=545+i*24;Pump(18);}
                    Size(1360,800);Layout();int settled=ui.PageSize;Pump(450);Eq(ui.PageSize,settled);
                });
                Case("T06 • 默认自动、旧偏好保留、字号、长文件名、少一项和边界余量",()=>{
                    using var fresh=new Store(Dir("密度偏好"));
                    Eq(VolumeScreen.ReadDensity(fresh),0);
                    for(int i=1;i<=3;i++){fresh.Set("tileDensity",i.ToString());Eq(VolumeScreen.ReadDensity(fresh),i==1?1:0);Eq(fresh.Number("tileDensity",-1),(long)i);}
                    int Read(double scale,double label,int items=0)=>DiskCanvas.ReadableCount(1000,690,true,false,label,items,scale);
                    int n=Read(1,4);Require(n>Read(1.25,4) && n>Read(1,24));
                    Eq(Read(1,4,n+1),n+1);Eq(Read(1,4,n+12),n);
                    Require(DiskCanvas.ReadableCount(3800,1990,false,false,6,300,1)<=180);
                });
                Case("T07 • 全展开跨屏连续滚动、回到原页、大屏一屏看全、收起与切盘",()=>{
                    ui.SelectDrive(drive.Id);Pump();Size(1360,800);
                    Click(map.Tiles.Single(t=>t.Node.Name==Kind.App));Layout();
                    Click(ui.NextObjects);Layout();
                    var key=map.PageObjects[0].Id;int offset=ui.ObjectOffset;
                    Click(ui.ExpandAll);Pump(230);
                    Require(ui.IsExpanded && !ui.PageSteps.IsVisible && (string)ui.ExpandAll.Content=="收起");
                    Require(map.Expanded!=null && map.Expanded.ScrollableHeight>0);
                    var all=map.Expanded;SpinUntil(()=>!all.Reading && all.Rendered.Any());
                    Eq(all.Total,map.Group.Items.LongLength);
                    Require(all.Rendered.Any(x=>x.Id==key));
                    Shot(win.Frame,"density-expanded");
                    all.ScrollToTop();Pump(170);
                    var unique=new Dictionary<string,long?>();
                    while(true)
                    {
                        SpinUntil(()=>!all.Reading);foreach(var row in all.Rendered)unique[row.Id]=row.Bytes;
                        if(all.VerticalOffset>=all.ScrollableHeight-1)break;
                        all.PageDown();Pump(170);
                    }
                    Eq(unique.Count,map.Group.Items.Length);Eq(unique.Values.Sum(),map.Group.Bytes);
                    Require(all.Rendered.Last().Id==map.Group.Items.Last().Id);
                    Click(ui.ExpandAll);Layout();Eq(ui.ObjectOffset,offset);Eq(map.PageObjects[0].Id,key);
                    Require(!ui.IsExpanded && map.Expanded==null && ui.PageSteps.IsVisible);
                    Click(ui.ExpandAll);Size(1920,1080);
                    Require(map.Expanded==null && ui.IsExpanded && !ui.PageSteps.IsVisible);
                    Eq(map.Tiles.Count,map.Group.Items.Length);CheckMap(ui,3);
                    Shot(win.Frame,"density-expanded-wide");
                    ui.SwitchTab(win.Data.Volumes[1].Id);Pump(250);Require(!ui.IsExpanded);
                    Eq(VolumeScreen.ReadDensity(store),0);Size(1360,800);
                });
                Case("T03 • 系统独立且只读，汇总可进入共享和未分类，切盘保留分类并且仍能回到首页",()=>{
                    ui.SelectDrive(VolumeScreen.EveryDisk);Pump(120);
                    Require(map.OtherUsed.ActualHeight>110 && map.OtherUsed.Focusable);
                    var split=map.Data.Split;Eq(split.Other,10*3*gb);Eq(split.Visible+split.Other,split.Used);
                    var system=map.Tiles.Single(t=>t.Node.Name==Kind.System);
                    Eq(system.Node.Bytes,33*gb);Eq(split.Reserved,3*gb);Eq(split.SystemFiles,30*gb);
                    Click(system);Pump(160);Eq(ui.Level,Kind.System);Eq(map.Tiles.Count,6);
                    Shot(win.Frame,"system-all");
                    foreach(var tile in map.Tiles)
                    {
                        Require(MapSelection.FromTile(drive,tile.Node)==null && tile.ContextMenu==null);
                        Click(tile);Pump();Require(win.PaneTitle.Text.Contains("只读"));
                        Require(Descendants<Button>(win.PaneFoot).Single().Content.ToString()=="返回地图");
                        if(tile.Node.Leaf.Source is VolumeReserve)
                        {
                            Shot(win.Frame,"system-reserve");
                            Require(Descendants<TextBlock>(win.PaneContent).Any(t=>t.Text.Contains("没有对应的文件夹")));
                        }
                        win.HideDrawer();
                    }
                    ui.SwitchTab(drive.Id);Pump(150);Eq(map.Tiles.Count,2);
                    Eq(map.Group.Bytes,11*gb);Require(ui.Back());Pump();
                    ui.SelectDrive(VolumeScreen.EveryDisk);Pump();
                    foreach(var key in new[]{Kind.Shared,Kind.Pending})
                    {
                        Click(map.OtherUsed);Pump(120);Require(win.Shade.IsVisible);
                        if(key==Kind.Shared)
                        {
                            Shot(win.Frame,"all-balance");
                            var exact=Descendants<Button>(win.PaneContent).Single(b=>AutomationProperties.GetName(b)=="查看精确字节");
                            Click(exact);Pump(65);
                            Require(Descendants<TextBlock>(win.PaneContent).Any(t=>t.IsVisible && t.Text==split.Other.Value.ToString("N0",Info.Display)+" 字节"));
                            Shot(win.Frame,"all-balance-exact");Click(exact);Pump(65);
                        }
                        var choice=Descendants<Button>(win.PaneContent).Single(b=>AutomationProperties.GetName(b)==Kind.Display(key));
                        Click(choice);Pump(150);Eq(ui.Level,key);Require(ui.IsCombined);Eq(map.Tiles.Count,3);
                        ui.SwitchTab(drive.Id);Pump(120);Eq(ui.Level,key);Eq(map.Tiles.Count,1);
                        Require(ui.Back());Pump(80);Require(map.Overview && !ui.DensityTools.IsVisible);
                        ui.SelectDrive(VolumeScreen.EveryDisk);Pump();
                    }
                    Eq(store.Jobs().Count,0);
                });
                Case("T04 • 小窗口到 4K 的分割压力，极端权重与同大小方块均无覆盖或空洞",()=>{
                    int scenarios=0;
                    foreach(var box in new[]{(480,230),(620,380),(950,640),(1460,930),(2080,1250),(3180,1970),(2450,400)})
                    foreach(int multiple in new[]{2,3})
                    foreach(int mode in new[]{0,1,2})
                    {
                        double w=box.Item1,h=box.Item2;
                        int n=multiple*Math.Max(9,Math.Min(60,(int)Math.Round(5+Math.Min(w,h*3)*Math.Min(h,w*2)/66000d)));
                        var input=Enumerable.Range(1,n).Select(i=>SpaceNode.One(new SpaceLeaf{
                            Id=i.ToString(),Category=Kind.App,Name="样本 "+i,Bytes=mode==0?1:mode==1?(i==1?1099511627776:1):4294967296L/i
                        })).ToArray();
                        double gap=multiple==3?3:5;
                        var tiles=OrderedLayout.Arrange(input,w,h,false,gap,true);
                        Eq(tiles.Length,n);
                        for(int i=0;i<n;i++)
                        {
                            var r=tiles[i].Square;
                            Require(r.Width>=41 && r.Height>=35 && r.Left>=0 && r.Top>=0 && r.Right<=w && r.Bottom<=h,
                                $"{w}×{h} #{i} 方块越界或过小 {r}");
                            for(int j=0;j<i;j++)Require(!r.IntersectsWith(tiles[j].Square));
                        }
                        Require(Math.Abs(tiles.Sum(t=>t.Slot.Width*t.Slot.Height)-w*h)<.01);
                        if(mode==2 && n>=40)
                            Require(tiles[0].Slot.Width*tiles[0].Slot.Height>=2*tiles[n-1].Slot.Width*tiles[n-1].Slot.Height);
                        scenarios++;
                    }
                    Eq(scenarios,42);
                });
            }
            finally{win.ForceExit();Pump();runtime.Shutdown();}
        }
    }
}
