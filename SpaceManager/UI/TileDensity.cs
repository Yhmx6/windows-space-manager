using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private int density,pivot;
        private bool expanded;
        private int expandedAnchor;
        internal bool IsExpanded=>expanded;
        private void ToggleExpanded(object sender,RoutedEventArgs e)
        {
            if(!CanResizeMap)return;
            expanded=!expanded;
            if(expanded)expandedAnchor=pivot;
            refit.Stop();
            Render(false);
        }
        private string anchorKey="";
        private readonly DispatcherTimer refit=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(95)};
        internal int CurrentDensity=>density;
        internal int PageSize=>objectLimit;
        internal static int ReadDensity(Store db)
        {
            long value=db.Number("tileDensity",0);
            return value==1?1:0;
        }
        private bool CanResizeMap=>Host!=null && IsVisible && Analysis==null && !Comparing &&
            !Searching && Kind.Paged(Level) && Host.Shade.IsVisible==false;
        private int PageLimit(SpaceNode group=null)
        {
            if(expanded)return Map.ExpandedLimit();
            if(density==1)return Map.BasePage(ActualWidth,ActualHeight);
            group??=Map.Group;
            bool files=Kind.ByFile(Level)&&!byLocation;
            // 以整个分类的固定样本计算，不能让不同页的长短名称改变分页边界。
            var sample=group?.Items.Take(32).ToArray()??Array.Empty<SpaceLeaf>();
            double label=sample.Length==0?0:sample.Average(x=>(x.Name??"").Take(30).Sum(c=>c>255?1d:.56));
            return Map.AutoPage(ActualWidth,ActualHeight,files,Level==Kind.Media||Level==Kind.Project,
                label,files?0:group?.Items.Length??0,Math.Max(1,FontSize/14));
        }
        private static int WheelTarget(bool denser)=>denser?0:1;
        private static string RowKey(SpaceLeaf leaf)
        {
            if(leaf==null)return "";
            if(leaf.Source is StoragePart part && part.Entry!=null)return "file|"+part.Entry.Identity;
            if(leaf.App!=null)return "app|"+leaf.App.Id;
            return leaf.Origin+"|"+((leaf.Source as StoragePart)?.Owner??leaf.Id);
        }
        private void SetupDensity()
        {
            Map.SizeChanged+=(s,e)=>QueueRefit();
            Loaded+=(s,e)=>QueueRefit();
            SpaceTools.SizeChanged+=(s,e)=>{if(e.WidthChanged && Host!=null)FitPageStrip();};
            IsVisibleChanged+=(s,e)=>{if(IsVisible)QueueRefit();};
            Map.GotKeyboardFocus+=(s,e)=>{
                if(e.NewFocus is SpaceTile tile)RememberTile(tile);
            };
            Map.PreviewMouseWheel+=(s,e)=>{
                if(Keyboard.Modifiers!=ModifierKeys.Control || !CanResizeMap || e.Delta==0)return;
                var tile=Ui.Parent<SpaceTile>(e.OriginalSource as DependencyObject);
                if(tile!=null)RememberTile(tile);
                SetDensity(WheelTarget(e.Delta<0));e.Handled=true;
            };
            refit.Tick+=(s,e)=>{
                refit.Stop();
                if(!CanResizeMap || objectLimit==0)return;
                FitPageStrip();
                if(HasDrag || Map.Layer?.Playing==true){refit.Start();return;}
                if(objectLimit!=PageLimit())Render(false);
                else{UpdateDensityUi();UpdatePagerCaption();}
            };
        }
        internal void QueueRefit()
        {
            if(!CanResizeMap || objectLimit<=0)return;
            refit.Stop();refit.Start();
        }
        private void RememberTile(SpaceTile tile)
        {
            if(expanded || Map.PageObjects==null || Map.Group?.Name!=Level || !Kind.Paged(Level))return;
            int i=Map.Tiles.IndexOf(tile);
            if(i<0 || i>=Map.PageObjects.Length)return;
            pivot=objectOffset+i;anchorKey=RowKey(Map.PageObjects[i]);
        }
        private bool DensityKey(KeyEventArgs e)
        {
            if(!CanResizeMap || Keyboard.Modifiers!=ModifierKeys.Control)return false;
            int change=e.Key switch{
                Key.OemMinus or Key.Subtract=>WheelTarget(true),
                Key.OemPlus or Key.Add=>WheelTarget(false),
                Key.D0 or Key.NumPad0=>0,_=>-1
            };
            if(change==-1)return false;
            SetDensity(change);e.Handled=true;return true;
        }
        private void ChooseDensity(object sender,RoutedEventArgs e)
        {
            if(sender is Button button && int.TryParse(button.Tag as string,out int target))SetDensity(target);
        }
        private void SetDensity(int target)
        {
            if(!CanResizeMap)return;
            target=Math.Min(1,Math.Max(0,target));
            if(!expanded && density==target)return;
            expanded=false;
            refit.Stop();density=target;
            Host.Db.Set("tileDensity",density.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Render(false);
        }
        private void FitPageStrip()
        {
            if(DensityTools.Visibility!=Visibility.Visible)return;
            double available=SpaceTools.ActualWidth>0?SpaceTools.ActualWidth:Math.Max(0,ActualWidth-32);
            // 按可用宽度分行。切换单页/多页时行高保持稳定，避免高度在阈值附近反复改变。
            bool wrap=available<840;
            Grid.SetRow(PageStrip,wrap?1:0);
            Grid.SetColumn(PageStrip,wrap?0:1);
            Grid.SetColumnSpan(PageStrip,wrap?2:1);
            PageStrip.HorizontalAlignment=wrap?HorizontalAlignment.Center:HorizontalAlignment.Right;
            PageStrip.Margin=new Thickness(0,wrap?3:0,0,0);
            PageStrip.MinHeight=42;
            DensityLabel.Visibility=Ui.Show(expanded || available>=(wrap?680:965));
        }
        private void UpdateDensityUi()
        {
            FitPageStrip();
            DensityLabel.Text=expanded || objectCount<=objectLimit?"共 "+objectCount.ToString("N0")+" 项":(density==0?"每屏约 ":"每屏 ")+objectLimit+" 项";
            DensityLabel.ToolTip=expanded?"已展开本分类，在画布上滚动查看全部项目。":"自动按画布大小、内容和字宽调整。标准档使用较大的方块。";
            ExpandAll.Visibility=Ui.Show(expanded || objectCount>objectLimit || waitingForPage && ExpandAll.IsVisible);
            ExpandAll.Content=expanded?"收起":"全展开";
            ExpandAll.Tag=expanded?"lead":"";
            ExpandAll.ToolTip=expanded?"回到展开前的页和密度":"展开当前分类的全部项目，放不下时上下滚动查看";
            AutomationProperties.SetName(ExpandAll,(string)ExpandAll.Content);
            int index=-1;
            foreach(var b in new[]{DensityAuto,DensityOne})
            {
                bool chosen=++index==density && !expanded;
                string text=index==0?"自动 · 根据可见区域和内容调整":"标准 · 每屏最多 "+Map.BasePage(ActualWidth,ActualHeight)+" 项";
                b.Background=chosen?Ui.Color("Accent"):Brushes.Transparent;
                b.Foreground=chosen?Ui.Color("Base"):Ui.Color("Sub");
                b.FontWeight=chosen?FontWeights.Bold:FontWeights.Normal;
                b.ToolTip=text+"\nCtrl + 滚轮切换自动与标准，Ctrl + 0 恢复自动。";
                AutomationProperties.SetName(b,text+(chosen?"，已选中":""));
            }
            PrevObjects.Tag=PrevObjects.IsEnabled && !NextObjects.IsEnabled?"lead":"";
        }
        private void UpdatePagerCaption()
        {
            int limit=Math.Max(1,objectLimit);
            var total=Math.Max(1,(objectCount+limit-1)/limit);
            PageCaption.MinWidth=Math.Max(76,58+16*total.ToString("N0",Info.Display).Length);
            PageCaption.Text=waitingForPage?"读取中…":$"第 {objectOffset/limit+1:N0} / {total:N0} 页";
            AutomationProperties.SetName(PageCaption,PageCaption.Text);
            PageCaption.ToolTip=waitingForPage?"正在读取本页…":$"第 {objectOffset+1:N0} 至 {Math.Min(objectOffset+limit,objectCount):N0} 项，共 {objectCount:N0} 项。可按 Page Up 或 Page Down 翻页。";
        }
    }
}
