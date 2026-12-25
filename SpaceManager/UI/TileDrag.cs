using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Linq;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private Button armed;
        private SpaceTile dragging;
        internal MapSelection MovingSelection { get; private set; }
        private string dragToken;
        private bool accepted;
        private bool HasDrag=>dragging!=null||MovingSelection!=null;
        private Point down;
        private MapButton hoverTab;
        private const string DragType="SpaceManager.Local.StorageTile";
        private Border ghost;
        private VisualBrush glassSource;
        private void Connect(SpaceTile tile)
        {
            if(tile.Node.Name==Kind.System && tile.Node.IsGroup || tile.Node.Leaf?.Category==Kind.System)return;
            if(tile.Node.Leaf?.App is AppRow row)
            {
                tile.PreviewMouseRightButtonDown+=(s,e)=>{Home.ShowApplicationMenu(tile.Node.Leaf.App); e.Handled=true;};
                tile.PreviewKeyDown+=(s,e)=>
                {
                    if(e.Key==Key.Apps || (e.Key==Key.F10 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)))
                    {Home.ShowApplicationMenu(tile.Node.Leaf.App);e.Handled=true;}
                };
            }
            if(IsCombined){TileInfo(tile);return;}
            if(tile.Node.Leaf?.App==null && !tile.Node.IsGroup && tile.Node.Leaf?.Source is not StoragePart)return;
            MapSelection CurrentPick()=>MapSelection.FromTile(Map.Data?.Disk,tile.Node);
            ConnectSource(tile,CurrentPick,tile);
            if(CurrentPick()!=null){
                var menu=new ContextMenu();
                AddDestinationMenu(menu,CurrentPick);
                if(menu.Items.Count>0)tile.ContextMenu=menu;
            }
            TileInfo(tile);
        }
        private void ConnectSource(Button button,Func<MapSelection> resolve,SpaceTile tile)
        {
            button.PreviewMouseLeftButtonDown+=(s,e)=>{
                armed=e.ClickCount==1?button:null;
                down=e.GetPosition(this);
            };
            button.PreviewMouseLeftButtonUp+=(s,e)=>armed=null;
            button.PreviewMouseMove+=(s,e)=>
            {
                if(armed!=button || !button.IsMouseCaptured || HasDrag || e.LeftButton!=MouseButtonState.Pressed || Host.Busy)return;
                var delta=e.GetPosition(this)-down;
                if(Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance)return;
                var intent=resolve();
                if(intent==null && tile==null)return;
                e.Handled=true;
                try
                {
                    armed=null;
                    Mouse.Capture(null);
                    if(intent!=null)ShowMoveLift(intent,tile,e.GetPosition(this));
                    else ShowLift(tile,e.GetPosition(this));
                    DragDrop.DoDragDrop(this,CreateDragData(),intent==null?DragDropEffects.Link:DragDropEffects.Move);
                }
                catch(System.Runtime.InteropServices.COMException){Host.Toast("拖动未完成，未创建操作。",true);}
                finally {ClearLift();armed=null;}
            };
        }
        internal DataObject CreateDragData()
        {
            if(!HasDrag)throw new InvalidOperationException("当前没有窗口内拖动。");
            dragToken=Guid.NewGuid().ToString("N");accepted=false;
            var data=new DataObject();
            data.SetData(DragType,dragToken,false);
            return data;
        }
        private void ConnectRow(Button button,AnalysisRow row)
        {
            var d=Host.Data.Drive(row.Volume);
            var pick=MapSelection.FromRow(d,row);
            if(pick==null)return;
            button.ToolTip=(button.ToolTip??"")+"\n可拖至顶部其他磁盘，预览后确认。";
            ConnectSource(button,()=>VisiblePage?.Items.Contains(row)==true?pick:null,null);
            var menu=button.ContextMenu??new ContextMenu();button.ContextMenu=menu;
            AddDestinationMenu(menu,()=>pick);
        }
        private void AddDestinationMenu(ContextMenu menu,Func<MapSelection> make)
        {
            var initial=make();
            if(initial==null)return;
            foreach(var other in Host.Data.Volumes.Where(d=>d.CanChange&&d.Id!=initial.Volume))
            {
                string volume=other.Id;
                var entry=new MenuItem{Header="跨盘移动到 "+other.Name+"…"};
                entry.Click+=(s,e)=>{var current=make();if(current!=null)_=BeginMapMove(current,volume);};
                menu.Items.Add(entry);
            }
        }
        internal void ShowMoveLift(MapSelection item,SpaceTile tile,Point p)
        {
            MovingSelection=item;
            ShowLift(tile,p);
        }
        internal void ShowLift(SpaceTile tile,Point p)
        {
            dragging=tile;
            if(tile!=null){tile.Lifted=true;tile.InvalidateVisual();}
            var text=new StackPanel();
            var name=Ui.Text(MovingSelection?.Name??Kind.Display(tile?.Node.Name),"SectionTitle",null,15);
            name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
            name.Foreground=Desk.Ink;
            var details=Ui.Text(tile?.CardValue??Info.Bytes(MovingSelection?.Bytes),"Hint",null,13);
            details.Foreground=Desk.Dim;
            name.AddTo(text);details.Gap(5).AddTo(text);
            var tip=Ui.Text(MovingSelection!=null?"拖至其他盘符，先预览":tile.Node.IsGroup?"松开查看分区":"松开查看处理方式","Hint",null,11.5);
            tip.Foreground=Desk.Focus;
            tip.Gap(9).AddTo(text);
            glassSource=new VisualBrush(tile==null?(Visual)ReadingArea:Space){ViewboxUnits=BrushMappingMode.Absolute,Stretch=Stretch.Fill};
            var pane=new Grid();
            var blur=new Border{Background=glassSource,Margin=new Thickness(-12),Effect=new System.Windows.Media.Effects.BlurEffect{Radius=24,KernelType=System.Windows.Media.Effects.KernelType.Gaussian}};
            pane.Children.Add(blur);
            pane.Children.Add(new Border{Background=Brush(Desk.Dark?"#E51A2335":"#E8FFFFFF"),Padding=new Thickness(13),Child=text});
            pane.Clip=new RectangleGeometry(new Rect(0,0,179,95),12,12);
            ghost=new Border
            {
                Background=Brush("#0AFFFFFF"), BorderBrush=Brush(Desk.Dark?"#B8CDD9FF":"#F2FFFFFF"),
                BorderThickness=new Thickness(1.3), CornerRadius=new CornerRadius(13), Child=pane,Height=98,
                Width=182,RenderTransform=new RotateTransform(-4),RenderTransformOrigin=new Point(.5,.5),
                Effect=new System.Windows.Media.Effects.DropShadowEffect {Color=Brush("#182741").Color,ShadowDepth=7,BlurRadius=18,Opacity=.25}
            };
            DragLayer.Children.Add(ghost);
            MoveGhost(p);
            Map.DropTarget.Visibility=Ui.Show(MovingSelection==null);
            foreach(var tab in DiskTabs.Children.OfType<MapButton>())tab.InvalidateVisual();
            Map.InvalidateArrange();
        }
        internal void MoveGhost(Point p)
        {
            if(ghost==null)return;
            Canvas.SetLeft(ghost,Math.Max(5,Math.Min(ActualWidth-190,p.X-57)));
            Canvas.SetTop(ghost,Math.Max(5,Math.Min(ActualHeight-110,p.Y-23)));
            if(glassSource!=null)
            {
                var source=TranslatePoint(new Point(Canvas.GetLeft(ghost),Canvas.GetTop(ghost)),dragging==null?ReadingArea:Space);
                glassSource.Viewbox=new Rect(source.X-12,source.Y-12,206,122);
            }
        }
        internal void HoverTarget(MapButton target)
        {
            if(hoverTab==target)return;
            hoverTab?.InvalidateVisual();
            hoverTab=target;
            target?.InvalidateVisual();
            Map.HighlightDrop=ReferenceEquals(target,Map.DropTarget);
            Map.DropTarget.InvalidateVisual();
        }
        internal void ClearLift()
        {
            if(dragging!=null){dragging.Lifted=false;dragging.InvalidateVisual();}
            if(glassSource!=null)glassSource.Visual=null;
            glassSource=null;dragging=null;ghost=null;
            MovingSelection=null;dragToken=null;accepted=false;
            foreach(var tab in DiskTabs.Children.OfType<MapButton>())tab.InvalidateVisual();
            DragLayer.Children.Clear();
            Map.DropTarget.Visibility=Visibility.Collapsed;
            HoverTarget(null);
        }
        private void SetupDrop()
        {
            AllowDrop=true;
            PreviewDragOver+=(s,e)=>{if(HasDrag)MoveGhost(e.GetPosition(this));};
            ConnectDrop(Map.DropTarget,null);
        }
        internal static bool CanDrop(MapSelection pick,Volume target)=>pick!=null && target?.CanChange==true &&
            !string.IsNullOrEmpty(target.Id) && !Info.CI.Equals(pick.Volume,target.Id);
        private DragDropEffects DragEffect(DragEventArgs e,Volume target)
        {
            if(!HasDrag||accepted||dragToken==null||Host.Busy||!e.Data.GetDataPresent(DragType,false))return DragDropEffects.None;
            if(MovingSelection!=null)
                return target!=null && CanDrop(MovingSelection,Host.Data.Drive(target.Id))?DragDropEffects.Move:DragDropEffects.None;
            return target==null||target.Online && target.Id!=Selected?DragDropEffects.Link:DragDropEffects.None;
        }
        private void ConnectDrop(MapButton b,Volume target)
        {
            b.DragOver+=(s,e)=>{
                e.Effects=DragEffect(e,target);
                HoverTarget(e.Effects==DragDropEffects.None?null:b);e.Handled=true;
            };
            b.DragLeave+=(s,e)=>HoverTarget(null);
            b.Drop+=(s,e)=>
            {
                e.Handled=true;
                e.Effects=DragEffect(e,target);
                if(e.Effects==DragDropEffects.None)return;
                if(e.Data.GetData(DragType,false) is not string token || token!=dragToken){e.Effects=DragDropEffects.None;return;}
                accepted=true;
                var move=MovingSelection;
                var n=dragging?.Node;
                Dispatcher.BeginInvoke(new Action(()=>{
                    if(!IsLoaded||!IsVisible || Host.Current!=PageId.Home)return;
                    if(move!=null)_=BeginMapMove(move,target.Id);
                    else if(n!=null)ProtectedDrop(n,target);
                }));
            };
        }
        internal void ProtectedDrop(SpaceNode n,Volume target)
        {
            if(n.Leaf?.App!=null)
            {
                Host.InspectApp(n.Leaf.App.App);
                Host.Toast(target==null?"安装目录受保护。请在详情中通过系统或游戏平台管理。":"安装应用不直接搬移。请从位置明细选择独立资料，或使用应用官方迁移功能。");
            }
            else if(n.Leaf?.Source is StoragePart)
            {
                Open(n);
                Host.Toast("此项包含受保护或汇总内容。请打开明细，选择具体的普通资料。");
            }
            else if(n.IsGroup)
            {
                if(n.Key=="tail" || n.Name!=DiskBreakdown.Other)Open(n);
                Host.Toast("分区仅用于浏览。请先选定具体应用或普通文件。");
            }
        }
    }
}

