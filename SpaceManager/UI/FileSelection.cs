using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    public sealed class FileListBox : ListBox
    {
        // 在同一个选择事务内更新，避免大目录中重复触发计数和重绘。
        internal void Replace(IEnumerable<FileRow> rows)=>SetSelectedItems(rows);
    }

    public partial class FilesView
    {
        private sealed class PickSession
        {
            internal HashSet<FileRow> Before;
            internal readonly Dictionary<FileRow,Rect> Geometry=new Dictionary<FileRow,Rect>();
            internal ScrollViewer Scroll;
            internal Point Down,Now;
            internal double Offset;
            internal ModifierKeys Keys;
            internal bool Active;
            internal FileRow Hit;
        }
        private PickSession picking;
        private bool forceBox;
        private readonly DispatcherTimer pickScroll=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(42)};
        private void SetupSelection()
        {
            pickScroll.Tick+=(s,e)=>AdvanceBox();
            Unloaded+=(s,e)=>FinishPick(true);
            SelectionGrid.SizeChanged+=(s,e)=>FinishPick(true);
            SelectionGrid.PreviewMouseWheel+=(s,e)=>{if(picking?.Active==true)e.Handled=true;};
        }
        internal static bool CanBeginBox(DependencyObject target,bool tile,bool forced,out FileRow hit,Point? itemPosition=null)
        {
            hit=null;
            if(Ui.Parent<ScrollBar>(target)!=null || Ui.Parent<CheckBox>(target)!=null)return false;
            var item=Ui.Parent<ListBoxItem>(target);
            if(item==null)return true;
            hit=item.DataContext as FileRow;
            // 已选项保留拖放。名称、图标和卡片主体保留常规单击及双击。
            if(forced)return true;
            if(item.IsSelected || hit==null)return false;
            Point pos=itemPosition??Mouse.GetPosition(item);
            if(tile)return pos.X<=5 || pos.X>=item.ActualWidth-5 || pos.Y<=6 || pos.Y>=item.ActualHeight-6;
            return pos.X<10 || pos.X>89 && Ui.Parent<TextBlock>(target)==null && Ui.Parent<ProgressBar>(target)==null;
        }
        private void PickDown(object sender,MouseButtonEventArgs e)
        {
            if(e.Handled || reading || draggingNow || e.ClickCount!=1 || !initialized)return;
            var obj=e.OriginalSource as DependencyObject;
            if(!CanBeginBox(obj,TileMode.IsChecked==true,
                forceBox || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt),out var row))return;
            BeginPick(e.GetPosition(SelectionGrid),Keyboard.Modifiers,row);
            if(!SelectionGrid.CaptureMouse()){FinishPick(true);return;}
            SelectionGrid.Focusable=true;SelectionGrid.Focus();
            e.Handled=true;
        }
        internal void BeginPick(Point point,ModifierKeys keys,FileRow hit=null)
        {
            FinishPick(true);
            armed=false;
            var scroll=Ui.FindChild<ScrollViewer>(Listing);
            picking=new PickSession{Down=point,Now=point,Offset=scroll?.VerticalOffset??0,Keys=keys,
                Before=new HashSet<FileRow>(Selected()),Scroll=scroll,Hit=hit};
        }
        private void PickMove(object sender,MouseEventArgs e)
        {
            if(picking==null)return;
            if(e.LeftButton!=MouseButtonState.Pressed){FinishPick(true);return;}
            UpdatePick(e.GetPosition(SelectionGrid));
            if(picking?.Active==true && picking.Scroll!=null)pickScroll.Start();
            e.Handled=true;
        }
        private void PickUp(object sender,MouseButtonEventArgs e)
        {
            if(picking==null)return;
            UpdatePick(e.GetPosition(SelectionGrid));
            FinishPick(false);e.Handled=true;
        }
        private void PickLost(object sender,MouseEventArgs e)
        {
            if(picking!=null && !SelectionGrid.IsMouseCaptured)FinishPick(true);
        }
        private void AdvanceBox()
        {
            var p=picking;
            if(p?.Scroll==null||Mouse.LeftButton!=MouseButtonState.Pressed){FinishPick(true);return;}
            var cursor=Mouse.GetPosition(SelectionGrid);
            var area=SelectionGrid.ActualHeight;
            double delta=cursor.Y<20?-Math.Min(75,20-cursor.Y):cursor.Y>area-20?Math.Min(75,cursor.Y-area+20):0;
            if(delta!=0)
            {
                p.Scroll.ScrollToVerticalOffset(p.Scroll.VerticalOffset+delta);
                p.Scroll.UpdateLayout();
            }
            UpdatePick(cursor);
        }
        internal static HashSet<FileRow> BoxSet(IEnumerable<FileRow> before,IEnumerable<FileRow> hits,ModifierKeys keys)
        {
            if((keys&(ModifierKeys.Control|ModifierKeys.Shift))==0)return new HashSet<FileRow>(hits);
            var result=new HashSet<FileRow>(before);
            if(keys.HasFlag(ModifierKeys.Control))result.SymmetricExceptWith(hits);
            else result.UnionWith(hits);
            return result;
        }
        private IEnumerable<(FrameworkElement Visual,FileRow Row)> Realized()
        {
            var presenter=Ui.FindChild<ItemsPresenter>(Listing);
            if(presenter==null || VisualTreeHelper.GetChildrenCount(presenter)==0 ||
                VisualTreeHelper.GetChild(presenter,0) is not Panel hostPanel)yield break;
            foreach(var item in hostPanel.Children.OfType<ListBoxItem>())
                if(item.DataContext is FileRow f && item.IsVisible)yield return (item,f);
        }
        internal void UpdatePick(Point cursor)
        {
            var p=picking;
            if(p==null)return;
            p.Now=cursor;
            if(!p.Active && Math.Abs(cursor.X-p.Down.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(cursor.Y-p.Down.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            p.Active=true;
            double offset=p.Scroll?.VerticalOffset??0;
            double x=Math.Max(0,Math.Min(SelectionGrid.ActualWidth,cursor.X));
            double y=Math.Max(0,Math.Min(SelectionGrid.ActualHeight,cursor.Y));
            var rect=new Rect(new Point(p.Down.X,p.Down.Y+p.Offset),new Point(x,y+offset));
            Canvas.SetLeft(SelectionOutline,rect.Left);Canvas.SetTop(SelectionOutline,rect.Top-offset);
            SelectionOutline.Width=rect.Width;SelectionOutline.Height=rect.Height;SelectionOutline.Visibility=Visibility.Visible;
            // 保存访问过的内容坐标。容器回收后仍可撤回框选，且不会为未显示项创建控件。
            foreach(var item in Realized())
            {
                var bounds=item.Visual.TransformToAncestor(SelectionGrid).TransformBounds(new Rect(item.Visual.RenderSize));
                if(bounds.Width<2||bounds.Height<2)continue;
                if(TileMode.IsChecked==true)bounds.Inflate(-4,-5);
                if(bounds.IsEmpty)continue;
                bounds.Offset(0,offset);p.Geometry[item.Row]=bounds;
            }
            var result=BoxSet(p.Before,p.Geometry.Where(e=>e.Value.IntersectsWith(rect)).Select(e=>e.Key),p.Keys);
            if(result.Count!=Listing.SelectedItems.Count || !Listing.SelectedItems.Cast<FileRow>().All(result.Contains))
                Listing.Replace(result);
        }
        internal void FinishPick(bool cancel)
        {
            var p=picking;
            if(p==null)return;
            picking=null;pickScroll.Stop();
            SelectionOutline.Visibility=Visibility.Collapsed;
            if(SelectionGrid.IsMouseCaptured)SelectionGrid.ReleaseMouseCapture();
            if(cancel)
            {
                if(p.Active)Listing.Replace(p.Before);
                return;
            }
            if(p.Active)return;
            if(p.Hit!=null && Listing.Items.Contains(p.Hit))SelectBlock(p.Hit,p.Keys);
            else if((p.Keys&(ModifierKeys.Control|ModifierKeys.Shift))==0)Listing.UnselectAll();
        }
        private void SelectHeader(object sender,RoutedEventArgs e)
        {
            if(Listing.SelectedItems.Count==Listing.Items.Count)Listing.UnselectAll();
            else SelectScope("all");
        }
        internal void SelectScope(string mode)
        {
            if(reading)return;
            FinishPick(true);
            if(mode=="clear"){Listing.UnselectAll();ChangeSelection();return;}
            var old=new HashSet<FileRow>(Selected());
            IEnumerable<FileRow> rows=Listing.Items.Cast<FileRow>();
            if(mode=="invert")rows=rows.Where(row=>!old.Contains(row));
            if(mode=="files")rows=rows.Where(row=>!row.Folder);
            if(mode=="folders")rows=rows.Where(row=>row.Folder);
            if(mode=="extension")
            {
                var sample=old.FirstOrDefault();
                if(sample==null || sample.Folder)return;
                string ext=System.IO.Path.GetExtension(sample.Name);
                rows=rows.Where(row=>!row.Folder && Info.CI.Equals(ext,System.IO.Path.GetExtension(row.Name)));
            }
            Listing.Replace(rows.ToArray());ChangeSelection();
        }
        private void ShowSelectMenu(object sender,RoutedEventArgs e)
        {
            var menu=new ContextMenu{PlacementTarget=BatchMenu,Placement=PlacementMode.Bottom};
            void Add(string label,Action callback,string key="",bool active=true)
            {
                var item=new MenuItem{Header=label,InputGestureText=key,IsEnabled=active};
                item.Click+=(s,a)=>callback();menu.Items.Add(item);
            }
            var picked=Selected();
            const string scope="当前列表";
            Add("全选"+scope,()=>SelectScope("all"),"Ctrl+A");
            Add("反选"+scope,()=>SelectScope("invert"),"Ctrl+I");
            Add("取消选择",()=>SelectScope("clear"),"Esc");
            menu.Items.Add(new Separator());
            Add("只选文件夹",()=>SelectScope("folders"));
            Add("只选文件",()=>SelectScope("files"));
            Add("选择相同扩展名",()=>SelectScope("extension"),"",picked.Count==1&&!picked[0].Folder);
            menu.Items.Add(new Separator());
            Add(forceBox?"退出框选模式":"从任意位置框选",()=>{
                TogglePick(null,null);
            },"Alt + 拖动");
            Add("新建文件夹",()=>ChangeName(null),"Ctrl+Shift+N",NewFolderButton.IsEnabled);
            Add("重命名…",()=>ChangeName(picked[0]),"F2",picked.Count==1);
            Add("复制所选文件",()=>CopyFiles(picked),"Ctrl+C",picked.Count>0);
            Add("粘贴为副本…",PasteCopies,"Ctrl+V",PasteHere.IsEnabled);
            if(!ShowBin.IsVisible)Add("打开回收站",()=>OpenBin(null,null));
            if(!TaggedFiles.IsVisible)Add("文件标签",()=>ShowTags(null,null));
            Add("复制所选路径",()=>CopyPaths(picked),"Ctrl+Shift+C",picked.Count>0);
            Add("查看属性",()=>ShowFileDetails(picked[0]),"Alt+Enter",picked.Count==1);
            menu.IsOpen=true;
        }
    }
}
