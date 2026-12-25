using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    // 横向分带，纵向连续滚动。每一带仍使用原来的占用方块、点击、详情和权限检查。
    // 滚动范围取全部记录数，只为可见区和相邻两带创建控件。滚轮不会逐条遍历整份索引。
    internal sealed class ExpandedMap : ScrollViewer
    {
        private readonly long total;
        private readonly Func<int,int,CancellationToken,Task<SpaceLeaf[]>> load;
        private readonly Func<SpaceLeaf,SpaceTile> create;
        private readonly IList<SpaceTile> active;
        private readonly Canvas surface=new Canvas();
        private readonly Dictionary<int,UIElement> bands=new Dictionary<int,UIElement>();
        private readonly DispatcherTimer settle=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(45)};
        private CancellationTokenSource pending;
        private int perBand;
        private double pitch;
        private int startIndex;
        private bool stopped;
        internal bool Reading=>pending!=null || settle.IsEnabled;
        internal int TopIndex=>perBand==0?startIndex:(int)Math.Min(total-1,Math.Floor(VerticalOffset/pitch)*perBand);
        internal long Total=>total;
        internal IEnumerable<SpaceLeaf> Rendered=>bands.OrderBy(pair=>pair.Key).Select(pair=>pair.Value)
            .OfType<PileLayer>().SelectMany(p=>p.Children.OfType<SpaceTile>().Select(t=>t.Node.Leaf));
        internal ExpandedMap(long count,int anchor,Func<int,int,CancellationToken,Task<SpaceLeaf[]>> loader,
            IList<SpaceTile> current,Func<SpaceLeaf,SpaceTile> factory)
        {
            total=count;startIndex=(int)Math.Max(0,Math.Min(count-1,anchor));
            load=loader;active=current;create=factory;
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility=ScrollBarVisibility.Visible;
            CanContentScroll=false;Focusable=true;Background=System.Windows.Media.Brushes.Transparent;
            AutomationProperties.SetName(this,"全部项目，可上下滚动查看");
            Content=surface;
            settle.Tick+=(s,e)=>{settle.Stop();Refresh();};
            Loaded+=(s,e)=>MeasureBands();
            SizeChanged+=(s,e)=>MeasureBands();
            ScrollChanged+=(s,e)=>{if(e.OriginalSource==this)Queue();};
            Unloaded+=(s,e)=>{settle.Stop();pending?.Cancel();};
        }
        internal void Stop()
        {
            stopped=true;settle.Stop();pending?.Cancel();
            foreach(var layer in bands.Values.OfType<PileLayer>())layer.Stop();
            bands.Clear();surface.Children.Clear();
        }
        private void MeasureBands()
        {
            if(stopped || !IsLoaded || ActualWidth<=40 || ActualHeight<=30)return;
            double width=Math.Floor(ActualWidth-SystemParameters.VerticalScrollBarWidth-4);
            int columns=Math.Max(1,Math.Min(64,(int)(width/125)));
            int next=columns*3;
            if(perBand!=next || Math.Abs(surface.Width-width)>.1 || double.IsNaN(surface.Width))
            {
                int anchor=TopIndex;
                pending?.Cancel();
                foreach(int key in bands.Keys.ToArray())Forget(key);
                perBand=next;
                pitch=312;
                surface.Width=width;
                var rows=(total+perBand-1)/perBand;
                surface.Height=rows*pitch;
                startIndex=anchor;
                ScrollToVerticalOffset((anchor/perBand)*pitch);
            }
            Queue();
        }
        private void Queue()
        {
            if(stopped || !IsLoaded || perBand==0)return;
            if(!settle.IsEnabled)settle.Start();
        }
        private void Forget(int number)
        {
            if(!bands.TryGetValue(number,out var view))return;
            if(view is PileLayer layer)
            {
                layer.Stop();
                foreach(SpaceTile tile in layer.Children)active.Remove(tile);
            }
            surface.Children.Remove(view);bands.Remove(number);
        }
        private void Show(int number,FrameworkElement view)
        {
            Forget(number);
            view.Width=surface.Width;view.Height=pitch;
            Canvas.SetTop(view,number*pitch);surface.Children.Add(view);bands.Add(number,view);
        }
        private async void Refresh()
        {
            if(stopped || !IsLoaded || perBand==0)return;
            int visible=(int)(VerticalOffset/pitch);
            int from=Math.Max(0,visible-1);
            int last=(int)Math.Min((total-1)/perBand,Math.Ceiling((VerticalOffset+ViewportHeight)/pitch));
            foreach(int number in bands.Keys.Where(k=>k<from || k>last).ToArray())Forget(number);
            var missing=Enumerable.Range(from,Math.Max(0,last-from+1)).Where(k=>!bands.ContainsKey(k)).ToArray();
            if(missing.Length==0)return;
            // 小幅滚动时先让仍在屏幕内的查询完成。只有移出范围的查询才取消。
            if(pending!=null && !pending.IsCancellationRequested && bands.Values.Any(v=>v is TextBlock))
            {Queue();return;}
            pending?.Cancel();
            using var query=pending=new CancellationTokenSource();
            try
            {
                foreach(int number in missing.OrderBy(k=>k<visible?int.MaxValue:k))
                {
                    int offset=checked(number*perBand),size=(int)Math.Min(perBand,total-offset);
                    if(size<=0)continue;
                    var loading=Ui.Text("正在读取…","Hint").Gap(10);
                    Show(number,loading);
                    try
                    {
                        var rows=await load(offset,size,query.Token);
                        if(stopped || query!=pending || query.IsCancellationRequested)return;
                        if(rows.Length!=size)throw new InvalidOperationException("索引已变化");
                        var tiles=rows.Select(create).ToList();
                        var layer=new PileLayer(tiles,false){Dense=true,Automatic=true,Gap=5};
                        Show(number,layer);
                        foreach(var tile in tiles)active.Add(tile);
                    }
                    catch(OperationCanceledException)when(query.IsCancellationRequested){return;}
                    catch(Exception ex)when(Discovery.Recoverable(ex)||ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
                    {
                        if(stopped || pending!=query || query.IsCancellationRequested)return;
                        var retry=Ui.Btn("读取未完成，点击重试",()=>{Forget(number);Queue();},"Quiet");
                        retry.ToolTip=Info.ShortError(ex);Show(number,retry);
                    }
                    finally
                    {
                        if((query.IsCancellationRequested || query!=pending) && bands.TryGetValue(number,out var old) && ReferenceEquals(old,loading))
                        {Forget(number);Queue();}
                    }
                }
            }
            finally {if(pending==query)pending=null;}
        }
        internal bool OnNavigation(Key key)
        {
            switch(key)
            {
                case Key.PageDown:PageDown();return true;
                case Key.PageUp:PageUp();return true;
                case Key.Home:ScrollToTop();return true;
                case Key.End:ScrollToBottom();return true;
                default:return false;
            }
        }
    }
}
