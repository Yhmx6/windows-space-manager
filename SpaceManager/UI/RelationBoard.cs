using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FilePath=System.IO.Path;

namespace SpaceManager
{
    internal sealed partial class RelationBoard:UserControl
    {
        private readonly MainWindow host;
        private readonly Canvas scene=new Canvas();
        private readonly Grid viewport=new Grid{ClipToBounds=true};
        private readonly Grid body=new Grid();
        private readonly StackPanel inspector=new StackPanel();
        private readonly TextBlock subtitle=LibraryUi.Trimmed("",12.5,"Dim");
        private readonly TextBlock progress=LibraryUi.Trimmed("",12.5,"Dim");
        private readonly TextBlock pageNumber=LibraryUi.Trimmed("",12,"Dim");
        private readonly TextBlock breadcrumb=LibraryUi.Trimmed("",13,"Sub",true);
        private readonly TextBlock badge=LibraryUi.Trimmed("",12.5,"Dim");
        private readonly StackPanel trail=new StackPanel{Orientation=Orientation.Horizontal};
        private readonly Stack<CatalogEntry> history=new Stack<CatalogEntry>();
        private readonly Dictionary<string,CatalogEntry> selected=new Dictionary<string,CatalogEntry>(Info.CI);
        private readonly Dictionary<string,Border> frames=new Dictionary<string,Border>(Info.CI);
        private readonly Dictionary<string,CheckBox> checks=new Dictionary<string,CheckBox>(Info.CI);
        private readonly Border side;
        private readonly Button organize,add,excluded,zoom,fit,back,previous,next,resetGroup,refresh;
        private readonly StackPanel steps,moveCommands;
        private readonly MatrixTransform matrix=new MatrixTransform();
        private CancellationTokenSource load;
        private CatalogEntry current;
        private RelationRead state;
        private RelationHit active;
        private string expanded="";
        private int page;
        private bool stopped;
        private Point? pinned;
        private Vector origin;
        internal bool Ready=>load==null && state!=null;
        internal int SelectedCount=>selected.Count;
        internal double Scale=>matrix.Matrix.M11;
        internal RelationRead Result=>state;
        internal Canvas Scene=>scene;
        internal int Page=>page;
        internal string GroupPath=>expanded;
        internal RelationBoard(MainWindow owner)
        {
            host=owner;
            Focusable=true;Background=Ui.Color("Paper");
            var surface=new Grid{Background=Ui.Color("Paper")};Content=surface;
            surface.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            surface.RowDefinitions.Add(new RowDefinition());
            surface.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var close=Ui.Icon("\uE72B","退出关联画板",()=>host.CloseBoard());
            close.Width=36;close.Height=36;
            var title=new StackPanel();
            Ui.Text("关联画板","SectionTitle","Ink",20).AddTo(title);
            subtitle.Gap(3).AddTo(title);
            var left=new DockPanel();close.Gap(0,0,0,12).AddTo(left);title.AddTo(left);
            refresh=Ui.Icon("\uE72C","重新核对关联",Refresh);
            back=LibraryUi.Compact("上个中心",Back);
            add=Ui.Btn("添加关联",Manual,"Flat","\uE710");
            organize=Ui.Btn("集中整理",Collect,"Primary");
            var commands=Ui.Row(back,refresh.Gap(0,0,3,10),add,organize.Gap(0,0,10));
            var head=Ui.Pair(left,commands);
            new Border{BorderBrush=Ui.Color("Edge"),BorderThickness=new Thickness(0,1,0,1),
                Padding=new Thickness(16,12,21,12),Child=head}.AddTo(surface);
            body.ColumnDefinitions.Add(new ColumnDefinition());body.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            Grid.SetRow(body,1);body.AddTo(surface);
            viewport.Background=Pattern();viewport.AddTo(body);
            scene.RenderTransform=matrix;
            scene.HorizontalAlignment=HorizontalAlignment.Left;
            scene.VerticalAlignment=VerticalAlignment.Top;
            scene.AddTo(viewport);
            resetGroup=LibraryUi.Compact("全部位置",()=>{expanded="";page=0;Draw();},"Flat");
            resetGroup.AddTo(trail);breadcrumb.Gap(0,0,10).AddTo(trail);
            trail.HorizontalAlignment=HorizontalAlignment.Left;trail.VerticalAlignment=VerticalAlignment.Top;
            trail.Gap(12,0,14).AddTo(viewport);
            previous=Ui.PageButton("上一页关联",()=>{if(page>0){page--;Draw();}});
            next=Ui.PageButton("下一页关联",()=>{page++;Draw();});
            steps=Ui.Row(previous,pageNumber.Gap(0,0,6,6),next);
            var paging=LibraryUi.Bordered(steps,3);
            paging.HorizontalAlignment=HorizontalAlignment.Center;paging.VerticalAlignment=VerticalAlignment.Bottom;
            paging.Gap(0,11).AddTo(viewport);paging.Visibility=Visibility.Collapsed;
            var right=new DockPanel();
            var hide=Ui.Icon("\uE711","收起关联依据",()=>{side.Visibility=Visibility.Collapsed;});
            var heading=Ui.Pair(Ui.Text("关联依据","SectionTitle","Ink",16),hide);
            DockPanel.SetDock(heading,Dock.Top);heading.Gap(0,9).AddTo(right);
            LibraryUi.Scroll(inspector).AddTo(right);
            side=new Border{Width=302,Padding=new Thickness(18,14,16,12),BorderBrush=Ui.Color("Edge"),
                BorderThickness=new Thickness(1,0,0,0),Child=right,Background=Ui.Color("Paper")};
            Grid.SetColumn(side,1);side.AddTo(body);
            var status=new DockPanel();
            var smaller=Ui.Icon("\uE738","缩小画板",()=>ZoomAt(.83,Center));
            var larger=Ui.Icon("\uE710","放大画板",()=>ZoomAt(1.2,Center));
            zoom=LibraryUi.Compact("100%",()=>SetZoom(1,Center));
            fit=LibraryUi.Compact("适应窗口",Fit);
            var controls=Ui.Row(smaller,zoom,larger,fit.Gap(0,0,5));
            DockPanel.SetDock(controls,Dock.Right);controls.AddTo(status);
            excluded=LibraryUi.Compact("已排除",()=>host.RestoreLinks(state,Reopen),"Link");
            DockPanel.SetDock(excluded,Dock.Right);excluded.Gap(0,0,0,10).AddTo(status);
            badge.Foreground=Ui.Color("Accent");badge.Gap(0,0,0,12).AddTo(status);
            moveCommands=Ui.Row(LibraryUi.Compact("复制到…",()=>host.MoveSelection(selected.Values.ToArray(),WorkType.Copy),"Link"),
                LibraryUi.Compact("移动到…",()=>host.MoveSelection(selected.Values.ToArray(),WorkType.Move),"Link"));
            moveCommands.Gap(0,0,0,8).AddTo(status);
            progress.AddTo(status);
            var foot=new Border{BorderBrush=Ui.Color("Edge"),BorderThickness=new Thickness(0,1,0,0),
                Padding=new Thickness(21,8,14,8),Child=status};
            Grid.SetRow(foot,2);foot.AddTo(surface);
            viewport.SizeChanged+=(s,e)=>Fit();
            SizeChanged+=(s,e)=>{
                if(ActualWidth<945 && active==null)side.Visibility=Visibility.Collapsed;
                side.Width=ActualWidth<1000?262:302;
                if(ActualWidth<830)back.Content="返回";else back.Content="上个中心";
                if(Ready && BatchSize()!=lastBatch){page=page*lastBatch/BatchSize();Draw();}
            };
            viewport.PreviewMouseWheel+=(s,e)=>{
                if(e.Delta==0)return;
                ZoomAt(e.Delta>0?1.16:1/1.16,e.GetPosition(viewport));e.Handled=true;
            };
            viewport.MouseLeftButtonDown+=(s,e)=>{
                if(Ui.Parent<ButtonBase>(e.OriginalSource as DependencyObject)!=null)return;
                pinned=e.GetPosition(viewport);origin=new Vector(matrix.Matrix.OffsetX,matrix.Matrix.OffsetY);
                viewport.CaptureMouse();viewport.Cursor=Cursors.SizeAll;e.Handled=true;
            };
            viewport.MouseMove+=(s,e)=>{
                if(!pinned.HasValue || !viewport.IsMouseCaptured)return;
                Vector delta=e.GetPosition(viewport)-pinned.Value;
                Pan(origin.X+delta.X,origin.Y+delta.Y);
            };
            viewport.MouseLeftButtonUp+=(s,e)=>{if(viewport.IsMouseCaptured)viewport.ReleaseMouseCapture();};
            viewport.LostMouseCapture+=(s,e)=>{viewport.Cursor=null;pinned=null;};
            Loaded+=(s,e)=>{Focus();Fit();};
        }
        private static DrawingBrush Pattern()
        {
            var surface=new DrawingGroup();
            using(var g=surface.Open())
            {
                g.DrawRectangle(MapPaint.Brush(Desk.Dark?"#11161E":"#F5F8FC"),null,new Rect(0,0,22,22));
                g.DrawEllipse(MapPaint.Brush(Desk.Dark?"#334053":"#CBD7E7"),null,new Point(11,11),.92,.92);
            }
            var brush=new DrawingBrush(surface){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,22,22)};
            brush.Freeze();return brush;
        }
        private Point Center=>new Point(viewport.ActualWidth/2,viewport.ActualHeight/2);
        internal void Fit()
        {
            if(viewport.ActualWidth<5 || viewport.ActualHeight<5 || double.IsNaN(scene.Width) || scene.Width<1)return;
            double scale=Math.Min(1.2,Math.Min((viewport.ActualWidth-18)/scene.Width,(viewport.ActualHeight-18)/scene.Height));
            scale=Math.Max(.46,scale);
            SetMatrix(scale,(viewport.ActualWidth-scene.Width*scale)/2,(viewport.ActualHeight-scene.Height*scale)/2);
        }
        private void SetMatrix(double scale,double x,double y)
        {
            matrix.Matrix=new Matrix(scale,0,0,scale,x,y);
            zoom.Content=scale.ToString("P0",Info.Display);
            zoom.ToolTip="恢复 100%";
        }
        internal void Pan(double x,double y)
        {
            if(double.IsNaN(scene.Width))return;
            double pad=Math.Min(90,Math.Min(viewport.ActualWidth,viewport.ActualHeight)/3);
            SetMatrix(Scale,Math.Max(pad-scene.Width*Scale,Math.Min(viewport.ActualWidth-pad,x)),
                Math.Max(pad-scene.Height*Scale,Math.Min(viewport.ActualHeight-pad,y)));
        }
        internal void ZoomAt(double multiplier,Point point)=>SetZoom(Scale*multiplier,point);
        private void SetZoom(double newScale,Point anchor)
        {
            double scale=Math.Max(.35,Math.Min(2.5,newScale)),factor=scale/Scale;
            double left=anchor.X-(anchor.X-matrix.Matrix.OffsetX)*factor;
            double top=anchor.Y-(anchor.Y-matrix.Matrix.OffsetY)*factor;
            SetMatrix(scale,left,top);Pan(left,top);
        }
        internal void Shortcut(KeyEventArgs e)
        {
            switch(e.Key)
            {
                case Key.D0:case Key.NumPad0:Fit();break;
                case Key.OemPlus:case Key.Add:ZoomAt(1.2,Center);break;
                case Key.OemMinus:case Key.Subtract:ZoomAt(.83,Center);break;
                default:return;
            }
            e.Handled=true;
        }
        internal void Start(CatalogEntry entry)
        {
            history.Clear();current=entry;
            Open();
        }
        internal void Stop(){stopped=true;load?.Cancel();load=null;}
        internal void Refresh(){if(!stopped)Open(true);}
        private void Reopen()=>Open();
        internal void Back()
        {
            if(expanded!=""){expanded="";page=0;Draw();return;}
            if(history.Count==0){host.CloseBoard();return;}
            current=history.Pop();Open();
        }
        internal void CenterOn(CatalogEntry entry)
        {
            if(stopped || current.Identity==entry.Identity)return;
            history.Push(current);current=entry;Open();
        }
        private async void Open(bool force=false)
        {
            load?.Cancel();
            using var work=load=new CancellationTokenSource();
            state=null;active=null;expanded="";page=0;
            scene.Children.Clear();inspector.Children.Clear();frames.Clear();checks.Clear();
            trail.Visibility=Visibility.Collapsed;
            ((Border)steps.Parent).Visibility=Visibility.Collapsed;
            back.IsEnabled=history.Count>0;
            add.IsEnabled=false;excluded.Visibility=Visibility.Collapsed;
            subtitle.Text="正在核对  "+current.Name;
            progress.Text="在本机提取结构化引用和来源…";
            UpdateSelection();
            var source=host.Data;
            try
            {
                var result=await Task.Run(()=>host.Index.Relations(source,current,work.Token,true,force),work.Token);
                if(work!=load || stopped)return;
                Present(result);
            }
            catch(OperationCanceledException){}
            catch(Exception e)
            {
                if(work!=load || stopped)return;
                subtitle.Text=current.Name;progress.Text="核对未完成";
                var note=LibraryUi.Blank("暂时无法核对此位置",Info.ShortError(e),Ui.Btn("重试",Refresh));
                note.Width=380;
                scene.Width=420;scene.Height=250;scene.Children.Clear();scene.Children.Add(note);Fit();
            }
            finally{if(load==work){load=null;UpdateSelection();}}
        }
        internal void Present(RelationRead result)
        {
            state=result;current=result.Center;
            subtitle.Text=current.Name+"   ·   "+state.Items.Count+" 项关联   ·   "+state.CrossDisk+" 项跨盘";
            subtitle.ToolTip=current.Path;
            add.IsEnabled=!current.Offline;
            excluded.Content="已排除 "+result.Hidden.Count;
            excluded.Visibility=Ui.Show(result.Hidden.Count>0);
            if(ActualWidth<945 || ActualWidth==0 && host.ActualWidth<945)side.Visibility=Visibility.Collapsed;
            Draw();Inspect(null,false);
            progress.Text=state.Missing>0?state.Missing+" 条引用未定位，点中心查看":state.Limited?"仅显示本次核对到的关联":"滚轮缩放，拖动空白处平移。点卡片查看依据。";
            progress.ToolTip="本次匹配 "+state.Sources+" 份本机记录，跳过 "+state.Skipped+" 项。没有记录的内容可手动补充。";
            UpdateSelection();
        }
        private void Manual()
        {
            if(!Ready)return;
            var center=current;
            host.ShowCatalogPicker("添加与“"+center.Name+"”的关联","下一步",true,async (choices,ct)=>{
                if(choices.Single().Identity==center.Identity)throw new InvalidOperationException("请选另一个文件或目录。");
                var data=host.Data;
                var verified=await Task.Run(()=>host.Index.CheckSelection(data,new[]{center,choices.Single()},ct),ct);
                if(ct.IsCancellationRequested || stopped)return;
                host.EditLink(verified[0],verified[1],"manual","我确认这两项有关联",Reopen);
            });
        }
        private void Collect()
        {
            if(!Ready || selected.Count==0)return;
            host.ChooseCollection(selected.Values.ToList(),true);
        }
        private void UpdateSelection()
        {
            organize.Content="集中整理"+(selected.Count==0?"":"  ·  "+selected.Count);
            organize.IsEnabled=selected.Count>0 && Ready;
            organize.ToolTip="只将你勾选的内容加入合集，原件不移动。";
            badge.Text="已选 "+selected.Count+" 项";
            moveCommands.Visibility=Ui.Show(selected.Count>0);moveCommands.IsEnabled=Ready;
            foreach(var pair in checks)
            {
                pair.Value.IsChecked=selected.ContainsKey(pair.Key);
                if(frames.TryGetValue(pair.Key,out var frame))
                {
                    bool emphasized=pair.Key==current.Identity || active?.Other.Identity==pair.Key;
                    frame.BorderBrush=selected.ContainsKey(pair.Key)?Ui.Color("Green"):
                        emphasized?Ui.Color("Accent"):Ui.Color(Desk.Dark?"#4E5A70":"#CED9EB");
                }
            }
        }
        private void Inspect(RelationHit hit,bool show=true)
        {
            active=hit;
            if(show)side.Visibility=Visibility.Visible;
            var item=hit?.Other??current;
            inspector.Children.Clear();
            var top=new DockPanel();
            LibraryUi.Symbol(item.Folder?"文件夹":item.Kind,item.Identity,43,item).Gap(0,0,0,10).AddTo(top);
            var title=new StackPanel().AddTo(top);
            Ui.Explanation(item.Name,"SectionTitle","Ink",15).AddTo(title);
            string disk=FilePath.GetPathRoot(item.Path)?.TrimEnd('\\')??"";
            LibraryUi.Trimmed((item.Folder?"文件夹":item.Type)+"    ·    "+disk+
                (hit?.Missing==true?"":"    ·    "+Info.Bytes(item.Bytes)),12,"Sub").Gap(4).AddTo(title);
            top.Gap(4,10).AddTo(inspector);
            if(hit!=null)
            {
                var flags=Ui.Row(Ui.Badge(hit.Label,"Accent","Pale"),
                    Ui.Badge(hit.State,hit.Uncertain || hit.Missing?"Red":"Green","Mint").Gap(0,0,6));
                flags.Gap(4,9).AddTo(inspector);
                Ui.Explanation(hit.Reason,"Body","Sub",13).AddTo(inspector);
                if(hit.Source!="")
                {
                    Ui.Text("依据来源","Hint","Dim",12).Gap(14,3).AddTo(inspector);
                    Ui.PathText(hit.Source).AddTo(inspector);
                }
                if(hit.Checked>0 && hit.Checked<=DateTime.MaxValue.Ticks)
                    Ui.Explanation("记录于 "+Info.Time(new DateTime(hit.Checked,DateTimeKind.Utc)),"Hint","Dim",12).Gap(8).AddTo(inspector);
            }
            else
            {
                Ui.Badge("当前中心","Accent","Pale").AddTo(inspector);
                Ui.Explanation(state.Items.Count==0?"没有足够依据建立连线。你可以手动添加关联。":
                    "点任意卡片查看关联原因，或将它设为中心继续查找。","Body","Sub",13).Gap(10).AddTo(inspector);
                if(state.Note!="")Ui.Explanation(state.Note,"Hint").Gap(9).AddTo(inspector);
                if(state.Missing>0)Ui.Explanation(state.Missing+" 条引用未找到可靠目标，可能已改名、未扫描或不在本机。","Hint","Red").Gap(9).AddTo(inspector);
                foreach(var missing in state.Unmatched)
                    Ui.Explanation(missing,"Hint","Sub",12).Gap(5).AddTo(inspector);
                if(state.Missing>state.Unmatched.Count)
                    Ui.Explanation("另有 "+(state.Missing-state.Unmatched.Count)+" 条未定位。","Hint").Gap(4).AddTo(inspector);
                if(state.Limited || state.Skipped>0)Ui.Explanation("已核对 "+state.Sources+" 份结构化记录。"+
                    (state.Limited?"本轮已到读取上限。":"")+(state.Skipped>0?state.Skipped+" 份无法读取或缺少依据。":""),"Hint").Gap(9).AddTo(inspector);
            }
            Ui.Text("实际位置","Hint","Dim",12).Gap(16,3).AddTo(inspector);
            Ui.PathText(item.Path).AddTo(inspector);
            if(item.Offline || hit?.Missing==true)
                Ui.Explanation("仅保留上次位置，暂时不能定位。","Hint","Red").Gap(10).AddTo(inspector);
            if(hit!=null)
            {
                var center=Ui.Btn("设为中心",()=>CenterOn(item),"Primary");
                center.IsEnabled=!hit.Missing;
                center.Gap(15,0).AddTo(inspector);
            }
            var locate=Ui.Btn("在文件整理中定位",()=>host.LocateInFolder(item.Path,item.Volume,item.Key));
            locate.IsEnabled=!item.Offline && hit?.Missing!=true;
            locate.Gap(8).AddTo(inspector);
            if(hit!=null)
            {
                if(hit.Manual)
                {
                    Ui.Btn("撤销人工记录",()=>host.ConfirmLibrary("撤销人工记录","移除你添加的说明，保留原来仍有依据的自动关联。",
                        "撤销记录",()=>{host.Db.SetLink(current,item,"reset");Reopen();}),"Quiet").Gap(10).AddTo(inspector);
                }
                else
                {
                    var confirm=Ui.Btn("确认或补充依据",()=>host.EditLink(current,item,"confirm","已核实关联",Reopen),"Quiet");
                    confirm.IsEnabled=!item.Offline && !hit.Missing && !current.Offline;confirm.Gap(10).AddTo(inspector);
                    Ui.Btn("排除这条关联",()=>host.ConfirmLibrary("排除关联","今后不在这两个对象之间显示此连线。可以从画板下方恢复，文件与合集保持不变。",
                        "排除关联",()=>{
                            host.Db.SetLink(current,item,"hide");
                            selected.Remove(item.Identity);Reopen();
                        }),"Quiet").Gap(4).AddTo(inspector);
                }
            }
            else
            {
                Ui.Line().Gap(16,10).AddTo(inspector);
                Ui.Explanation("在卡片上勾选需要的文件或目录，再点“集中整理”加入合集。也可以在下方选择复制或移动，确认前会核对本次清单。","Hint").AddTo(inspector);
            }
            UpdateSelection();
        }

        private sealed class Tile
        {
            internal RelationHit Link;
            internal string Folder="";
            internal int Count;
            internal bool Group=>Count>0;
            internal string Label=>Group?"按位置分组":Link.Label;
        }
        private static string ParentOf(CatalogEntry item)=>FilePath.GetDirectoryName(item.Path)??"";
        private int lastBatch=8;
        private int BatchSize()=>host.ActualHeight<630?4:host.ActualHeight<750?6:8;
        private void Draw()
        {
            if(state==null)return;
            scene.Children.Clear();frames.Clear();checks.Clear();
            var rows=new List<Tile>();
            int batch=lastBatch=BatchSize();
            if(expanded!="")
            {
                rows.AddRange(state.Items.Where(r=>Info.CI.Equals(ParentOf(r.Other),expanded)).Select(r=>new Tile{Link=r}));
            }
            else if(state.Items.Count>batch)
            {
                foreach(var group in state.Items.GroupBy(x=>ParentOf(x.Other),Info.CI))
                {
                    if(group.Count()>=3 && group.Key!="")
                        rows.Add(new Tile{Folder=group.Key,Count=group.Count(),Link=group.First()});
                    else rows.AddRange(group.Select(x=>new Tile{Link=x}));
                }
            }
            else rows.AddRange(state.Items.Select(x=>new Tile{Link=x}));
            trail.Visibility=Ui.Show(expanded!="");
            breadcrumb.Text=expanded==""?"":FilePath.GetFileName(expanded)+"   ·   "+rows.Count+" 项";
            breadcrumb.MaxWidth=285;breadcrumb.ToolTip=expanded;
            int pages=Math.Max(1,(rows.Count+batch-1)/batch);
            page=Math.Max(0,Math.Min(page,pages-1));
            previous.IsEnabled=page>0;next.IsEnabled=page<pages-1;previous.Tag=page==pages-1?"lead":"";
            pageNumber.Text=(page+1)+" / "+pages;
            ((Border)steps.Parent).Visibility=Ui.Show(pages>1);
            var visible=rows.Skip(batch*page).Take(batch).OrderByDescending(x=>x.Link.Incoming).ToArray();
            int split=(visible.Length+1)/2;
            var west=visible.Take(split).ToArray();
            var east=visible.Skip(split).ToArray();
            var columns=Math.Max(west.Length,east.Length);
            scene.Width=visible.Length==1?590:918;
            scene.Height=Math.Max(342,columns*142+(pages>1?86:28));
            double x=visible.Length==1?459:scene.Width/2,y=scene.Height/2;
            var central=new Rect(x-122,y-65,244,130);
            var cards=new List<(Tile Tile,Rect Box)>();
            void Place(Tile[] sideItems,bool left)
            {
                double spacing=sideItems.Length<=2?180:143;
                for(int i=0;i<sideItems.Length;i++)
                {
                    var item=sideItems[i];
                    double cy=y+(i-(sideItems.Length-1)*.5)*spacing;
                    var box=new Rect(left?8:scene.Width-218,cy-52,210,104);
                    double ratio=sideItems.Length==1?.5:(i+1d)/(sideItems.Length+1);
                    var start=new Point(left?central.Left:central.Right,central.Y+central.Height*ratio);
                    var end=new Point(left?box.Right:box.Left,cy);
                    Connector(start,end,item,left);
                    cards.Add((item,box));
                }
            }
            Place(west,true);Place(east,false);
            foreach(var pair in cards)
            {
                if(pair.Tile.Group)GroupCard(pair.Tile,pair.Box);
                else Card(pair.Tile.Link.Other,pair.Tile.Link,pair.Box);
            }
            Card(current,null,central);
            if(visible.Length==0)
            {
                var note=LibraryUi.Trimmed("未发现可靠关联，可以手动添加",14,"Sub");
                note.Width=362;note.TextAlignment=TextAlignment.Center;
                Put(note,x-181,y+83);
            }
            Fit();UpdateSelection();
        }
        private void Put(UIElement child,double x,double y)
        {
            Canvas.SetLeft(child,x);Canvas.SetTop(child,y);scene.Children.Add(child);
        }
        private static Brush AccentFor(RelationHit hit)=>hit.Manual?Ui.Color("#148473"):
            hit.Uncertain || hit.Missing?Ui.Color("#B46D16"):
            hit.Type is "版本来源" or "创建工具"?Ui.Color("#8860B3"):
            hit.Type is "代理媒体" or "程序归属" or "项目依赖"?Ui.Color("#078176"):Ui.Color("#406AC1");
        private void Connector(Point start,Point end,Tile item,bool left)
        {
            Brush color=item.Group?Ui.Color("#697792"):AccentFor(item.Link);
            double span=end.X-start.X;
            var path=new PathGeometry();
            var figure=new PathFigure{StartPoint=start,IsClosed=false,IsFilled=false};
            figure.Segments.Add(new BezierSegment(new Point(start.X+span*.37,start.Y),
                new Point(end.X-span*.37,end.Y),end,true));
            path.Figures.Add(figure);path.Freeze();
            var line=new System.Windows.Shapes.Path{Stroke=color,StrokeThickness=1.9,
                Data=path,IsHitTestVisible=false,Opacity=.88};
            if(item.Group || item.Link.Uncertain || item.Link.Missing)line.StrokeDashArray=new DoubleCollection{4,3};
            Put(line,0,0);
            var tag=new Border{Background=Ui.Color("Paper"),BorderBrush=Ui.Color("Edge"),BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(12),Padding=new Thickness(6,4,6,4),Height=27,Width=98,IsHitTestVisible=false};
            bool arrowLeft=left!=item.Link.Incoming;
            string label=item.Group?"按位置分组":(arrowLeft?"← ":"")+item.Label+(arrowLeft?"":" →");
            var text=LibraryUi.Trimmed(label,11.6,"Sub",true);
            text.Foreground=color;text.TextAlignment=TextAlignment.Center;tag.Child=text;
            Put(tag,(start.X+end.X)/2-49,(start.Y+end.Y)/2-13);
        }
        private void GroupCard(Tile item,Rect box)
        {
            var block=new StackPanel();
            var title=LibraryUi.Trimmed(FilePath.GetFileName(item.Folder).Length>0?FilePath.GetFileName(item.Folder):item.Folder,15,"Ink",true);
            Ui.Pair(title,Ui.Badge(FilePath.GetPathRoot(item.Folder).TrimEnd('\\'),"Accent","Pale")).AddTo(block);
            Ui.Text(item.Count+" 项   ·   点击展开","Hint","Sub",13).Gap(10).AddTo(block);
            var button=Ui.Btn("展开 "+item.Folder,()=>{expanded=item.Folder;page=0;Draw();});
            button.Width=box.Width;button.Height=box.Height;
            button.Content=block;button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            button.ToolTip=item.Folder;
            Put(button,box.Left,box.Top);
        }
        private void Card(CatalogEntry item,RelationHit link,Rect box)
        {
            bool main=link==null;
            var border=new Border{Width=box.Width,Height=box.Height,CornerRadius=new CornerRadius(14),
                BorderThickness=new Thickness(main?2:1.35),Background=Ui.Color("Paper"),BorderBrush=Ui.Color("Edge"),
                Padding=new Thickness(3),Tag=item};
            var card=new Grid();
            var body=new StackPanel();
            var line=new DockPanel();
            var kind=LibraryUi.Symbol(item.Folder?"文件夹":item.Kind,item.Key,main?45:37,item);
            kind.Gap(0,0,0,9).AddTo(line);
            var intro=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            string disk=Ntfs.Root(item.Path).TrimEnd('\\');
            string type=main?"当前中心":link.Missing?"待核实":item.Offline?"离线":link.Uncertain?"待核实":
                item.Folder?(item.Kind==Kind.Project?"项目":"文件夹"):item.Type;
            LibraryUi.Trimmed(disk+"    "+type,12,main?"Accent":"Sub",true).AddTo(intro);
            LibraryUi.Trimmed(link?.Missing==true?"最后位置":Info.Bytes(item.Bytes,2),12,"Dim").Gap(2).AddTo(intro);
            intro.Gap(0,0,0,15).AddTo(line);
            line.AddTo(body);
            LibraryUi.Trimmed(item.Name,main?17:14,"Ink",true).Gap(main?12:9).AddTo(body);
            var select=Ui.Btn("查看依据 "+item.Name,()=>Inspect(link),"Quiet");
            select.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            select.VerticalContentAlignment=VerticalAlignment.Center;
            select.Padding=new Thickness(10,6,10,6);select.Content=body;select.ToolTip=item.Path+"\n点按查看位置与依据";
            select.Tag=item;select.AddTo(card);
            var check=new CheckBox{IsChecked=selected.ContainsKey(item.Identity),HorizontalAlignment=HorizontalAlignment.Right,
                VerticalAlignment=VerticalAlignment.Top,Tag=item,ToolTip="选中后可加入合集",Width=21,Height=22,Padding=new Thickness(0)};
            check.IsEnabled=link?.Missing!=true;
            AutomationProperties.SetName(check,"选择 "+item.Name);
            check.Click+=(s,e)=>{
                if(check.IsChecked==true)selected[item.Identity]=item;
                else selected.Remove(item.Identity);
                UpdateSelection();
            };
            check.Gap(8,0,0,6).AddTo(card);
            border.Child=card;
            frames[item.Identity]=border;checks[item.Identity]=check;
            Put(border,box.Left,box.Top);
        }
    }
}
