using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed class DiskCanvas : Panel
    {
        internal DriveData Data;
        internal SpaceNode Group;
        internal SpaceLeaf[] PageObjects;
        internal string PageNote="";
        internal SpaceNode Remainder;
        internal List<SpaceLeaf> Results;
        internal bool Overview=>Group==null && Results==null;
        internal bool Compact;
        internal readonly List<SpaceTile> Tiles=new List<SpaceTile>();
        internal PileLayer Layer;
        internal ExpandedMap Expanded;
        internal int ExpandedLimit()
        {
            var r=Plot(RenderSize);
            int x=Math.Max(1,(int)(r.Width/95)),y=Math.Max(1,(int)(r.Height/77));
            return Math.Min(180,Math.Max(1,x*y));
        }
        internal void Expand(DriveData data,string level,long count,int anchor,
            Func<int,int,System.Threading.CancellationToken,System.Threading.Tasks.Task<SpaceLeaf[]>> load)
        {
            PageObjects=Array.Empty<SpaceLeaf>();PageNote="";
            Bind(data,level,false,null,"",false);
            if(Layer!=null){Children.Remove(Layer);Layer=null;}
            Expanded=new ExpandedMap(count,anchor,load,Tiles,leaf=>{
                var node=SpaceNode.One(leaf);
                var tile=new SpaceTile(node,Desk.Focus,false,false){Basis=Group?.Bytes??0};
                DescribeTile(tile,node);Attach(tile);
                return tile;
            });
            Children.Insert(0,Expanded);
            InvalidateMeasure();
        }
        internal DetailLines Lines;
        internal Rect Region,Free;
        internal Action<SpaceNode> Open;
        internal Action Reconcile;
        internal bool Automatic,ExpandedLayout;
        internal readonly MapButton OtherUsed=new MapButton();
        internal Action<SpaceTile> Connect;
        internal Action ArtChanged;
        internal readonly MapButton DropTarget=new MapButton();
        internal bool HighlightDrop;
        private readonly MapButton freeInfo = new MapButton();
        private int shown;
        private bool motion;
        private string query="";
        public DiskCanvas()
        {
            ClipToBounds=true;
            UseLayoutRounding=false;
            SnapsToDevicePixels=false;
            KeyboardNavigation.SetDirectionalNavigation(this,KeyboardNavigationMode.Contained);
            DropTarget.Describe("查看管理方式","只显示管理或浏览入口，不移动或删除内容。");
            DropTarget.Draw=PaintTrash;
            DropTarget.Visibility=Visibility.Collapsed;
            DropTarget.AllowDrop=true;
            freeInfo.Focusable=false;
            freeInfo.Cursor=Cursors.Arrow;
            freeInfo.Draw=PaintFree;
            OtherUsed.Draw=PaintOther;
            OtherUsed.Click+=(s,e)=>Reconcile?.Invoke();
        }
        internal void Bind(DriveData data,string level,bool tail,IEnumerable<SpaceLeaf> hits,string search,bool animate)
        {
            Data=data;
            Group=Data?.Group(level);
            query=search??"";
            Results=hits?.ToList();
            Remainder=null;
            if(tail && Group!=null)
                Remainder=DriveData.Visible(Group,Limit(RenderSize)).LastOrDefault(x=>x.Key=="tail");
            motion=animate;
            Recompose(RenderSize);
        }
        internal void ShowPage(DriveData data,string level,SpaceLeaf[] rows,string note,bool animate,bool patch)
        {
            PageObjects=rows;
            PageNote=note;
            if(!patch){Bind(data,level,false,null,"",animate);return;}
            Data=data;Group=data.Group(level);
            for(int i=0;i<rows.Length;i++)
            {
                var node=SpaceNode.One(rows[i]);
                Tiles[i].UpdateNode(node,Group?.Bytes??0);DescribeTile(Tiles[i],node);
            }
            Layer.SyncNodes();Layer.InvalidateArrange();RefreshValues();
        }
        private int Limit(Size view)
        {
            var bounds=Plot(view);
            return OrderedLayout.Capacity(bounds.Width,bounds.Height);
        }
        // 使用 WPF 逻辑尺寸，已经扣除侧栏、磁盘标签、工具栏和可用空间区。
        internal int BasePage(double width,double height)
        {
            var chart=Plot(RenderSize);
            double w=chart.Width>160?chart.Width:Math.Max(1,(width-24)*.86);
            double h=chart.Height>100?chart.Height:Math.Max(1,height-165);
            return Math.Max(9,Math.Min(60,(int)Math.Round(5+Math.Min(w,h*3)*Math.Min(h,w*2)/66000d)));
        }
        internal int AutoPage(double availableWidth,double availableHeight,bool files,bool preview,double label,int count,double textScale)
        {
            var plot=Plot(RenderSize);
            double width=plot.Width>160?plot.Width:Math.Max(1,(availableWidth-24)*.86);
            double height=plot.Height>100?plot.Height:Math.Max(1,availableHeight-170);
            return ReadableCount(width,height,files,preview,label,count,textScale);
        }
        internal static int ReadableCount(double width,double height,bool files,bool preview,double label,int count,double textScale)
        {
            // WPF 已按显示器 DPI 换算。每页按文字、预览图与点击区预算，窗口极宽时限制形状。
            double w=Math.Min(width,height*3.6),h=Math.Min(height,width*2.4);
            double unitWidth=(files?171:155)+Math.Min(40,Math.Max(0,label-5)*4);
            double unitHeight=preview?155:files?139:128;
            double target=unitWidth*unitHeight*textScale*textScale;
            int fit=Math.Max(1,(int)(width/(110*textScale)))*Math.Max(1,(int)(height/(85*textScale)));
            int n=Math.Min(180,Math.Min(fit,Math.Max(4,(int)Math.Floor(w*h/target))));
            if(count>n && count<=180 && count<=fit && count<=n+Math.Max(1,n/12) && w*h/count>=target*.86)return count;
            return Math.Max(1,n);
        }
        private double GapFor(double width)=>PageObjects!=null && ExpandedLayout?(width<940?4:5):(width<940?5:8);
        private Rect Plot(Size view)
        {
            double w=view.Width,h=view.Height;
            if(w<90 || h<50)return new Rect(0,0,Math.Max(0,w),Math.Max(0,h));
            bool active=Data?.Disk!=null && Data.Disk.Online && Data.Disk.Total>0;
            // 剩余区与同屏磁盘、空闲比例和层级无关。仅在窄列比较时横置。
            if(Compact)
            {
                double space=active?Math.Min(h*.36,Math.Max(76,Math.Min(112,h*.19))):0;
                return new Rect(0,0,w,Math.Max(0,h-space));
            }
            double side=active?Math.Min(w*.20,Math.Max(121,Math.Min(200,w*.137))):0;
            return new Rect(0,0,Math.Max(0,w-side),h);
        }
        // 身份集合不变时保留现有 Button、焦点、顺序和材质。结构变化不播放入场动效。
        internal void Patch(DriveData next, string level)
        {
            var group = next.Group(level);
            var nodes = group == null ? next.Primary : DriveData.Visible(group, shown);
            if (Lines == null && Layer != null && Tiles.Count == nodes.Count &&
                nodes.Select(x => x.Key).Distinct(Info.CI).Count() == nodes.Count)
            {
                var byKey = nodes.ToDictionary(x => x.Key, Info.CI);
                if (Tiles.All(t => byKey.ContainsKey(t.Node.Key)))
                {
                    Data = next;
                    Group = group;
                    foreach (var tile in Tiles)
                    {
                        var updated = byKey[tile.Node.Key];
                        tile.UpdateNode(updated, Group?.Bytes ?? (next.Split.Used??0));
                        DescribeTile(tile, updated);
                    }
                    Layer.SyncNodes();
                    freeInfo.InvalidateVisual();
                    DescribeOther();
                    if (!IsMouseOver && !IsKeyboardFocusWithin) RefreshValues();
                    return;
                }
            }
            int page = Lines?.Page ?? 0;
            Bind(next, level, Remainder != null, null, "", false);
            if (Lines != null) Lines.Move(page - Lines.Page);
        }
        private void DescribeTile(SpaceTile tile, SpaceNode n)
        {
            string hint = tile.BaseHint;
            if (Overview)
            {
                string action = n.Name == Kind.Residual && !Data.Classified ? "建立文件索引，核对本盘" : "点击查看明细";
                if(n.Name==Kind.System)action="只读查看系统文件与已核实的预留空间"+(Data.Split.MissingReserve>0?"。部分预留量暂未取得。":"");
                string percent=Data.Split.Used.HasValue?Desk.Percent(n.Bytes,Data.Split.Used)+"（占已用空间）":"整卷用量待核实";
                hint = Kind.Display(n.Name) + "   " + tile.CardValue + "   " + percent + "\n" + action;
            }
            else
                hint = n.Name + "   " + tile.CardValue + "   " + Desk.Percent(n.Bytes, Group.Bytes) + "（占当前" + Kind.Display(Group.Name) + "）\n" + hint;
            if(n.Leaf?.OriginLabel?.Length>0)hint+="\n所在磁盘  "+n.Leaf.OriginLabel;
            if(MapSelection.FromTile(Data?.Disk,n)!=null)
                hint+="\n拖到顶部其他磁盘，选择目标目录并预览。混合目录需先选择具体内容。";
            tile.Describe(Kind.Display(n.Name) + " " + tile.CardValue,hint);
        }
        internal void RefreshValues()
        {
            if(Overview && Data!=null)
            {
                long basis=Data.Split.Used??0;
                foreach(var t in Tiles)
                {
                    if(t.Basis==basis)continue;
                    t.UpdateNode(t.Node,basis);DescribeTile(t,t.Node);
                }
            }
            freeInfo.InvalidateVisual();
            DescribeOther();
            InvalidateArrange();
            InvalidateVisual();
        }
        private void Recompose(Size view)
        {
            Expanded?.Stop();Expanded=null;
            Layer?.Stop();
            Children.Clear();
            Tiles.Clear();
            Layer=null;
            Lines=null;
            shown=Limit(view);
            if(Results!=null || Remainder!=null)
            {
                var list=Results?.ToArray()??Remainder.Items;
                Lines=new DetailLines(list,Tiles,Desk.Focus,(t,index)=>Attach(t),0,null,null);
                Children.Add(Lines);
                Lines.Fit(Math.Max(2,view.Height));
            }
            else if (Data!=null)
            {
                var nodes=Group==null?Data.Primary:PageObjects!=null?
                    PageObjects.Select(SpaceNode.One).ToList():DriveData.Visible(Group,shown);
                foreach(var n in nodes)
                {
                    var tile=new SpaceTile(n,Desk.Focus,false,false){Overview=Overview,Basis=Group?.Bytes??(Data.Split.Used??0)};
                    DescribeTile(tile,n);
                    Tiles.Add(tile);
                    Attach(tile);
                }
                if(Overview && !Data.Classified)
                {
                    foreach(var t in Tiles.Where(v=>v.Node.Name==Kind.Residual)) t.Inspectable = Data.Disk.Supported;
                }
                Layer=new PileLayer(Tiles,motion){Overview=Overview,Automatic=PageObjects!=null && Automatic,Dense=PageObjects!=null && (Automatic||ExpandedLayout),Gap=GapFor(view.Width)};
                Children.Add(Layer);
            }
            motion=false;
            if(Data!=null)
            {
                freeInfo.Describe("可用空间","Windows 报告的当前账户可用空间，虚线区单独显示。");
                if(Overview && !Compact && Reconcile!=null)
                {
                    DescribeOther();
                    Children.Add(OtherUsed);
                }
                Children.Add(freeInfo);
            }
            Children.Add(DropTarget);
            InvalidateMeasure();
            InvalidateVisual();
        }
        private void Attach(SpaceTile tile)
        {
            tile.ArtChanged=()=>ArtChanged?.Invoke();
            tile.Click+=(s,e)=>Open?.Invoke(tile.Node);
            Connect?.Invoke(tile);
        }
        protected override Size MeasureOverride(Size available)
        {
            if(!double.IsInfinity(available.Height) && !double.IsInfinity(available.Width))
            {
                if(Lines!=null) Lines.Fit(available.Height);
                else if(Group!=null && PageObjects==null && shown!=Limit(available))Recompose(available);
            }
            foreach(UIElement child in InternalChildren)child.Measure(child==Expanded?Plot(available).Size:available);
            return new Size();
        }
        protected override Size ArrangeOverride(Size s)
        {
            if(s.Width<2||s.Height<2)return s;
            Region=Plot(s);
            Free=Compact?new Rect(0,Region.Bottom,s.Width,Math.Max(0,s.Height-Region.Height)):
                new Rect(Region.Right,0,Math.Max(0,s.Width-Region.Width),s.Height);
            if(Lines!=null)
            {
                Region=new Rect(0,0,s.Width,s.Height);
                Free=new Rect(s.Width,0,0,0);
                Lines.Fit(s.Height);
                Lines.Arrange(Region);
            }
            else if(Expanded!=null)Expanded.Arrange(Region);
            else if(Layer!=null)
            {
                Layer.Gap=GapFor(s.Width);
                Layer.Automatic=PageObjects!=null && Automatic;
                Layer.Dense=PageObjects!=null && (Automatic||ExpandedLayout);
                Layer.Arrange(Region);
            }
            var vacant=Free;
            if(OtherUsed.Parent==this)
            {
                bool show=Free.Width>=89 && Free.Height>=232 && Data?.Classified==true;
                double height=show?Math.Round(Free.Height*.53):0;
                OtherUsed.Focusable=show;
                OtherUsed.Arrange(new Rect(Free.X,Free.Y,Free.Width,height));
                vacant=new Rect(Free.X,Free.Y+height,Free.Width,Math.Max(0,Free.Height-height));
            }
            if(freeInfo.Parent==this)freeInfo.Arrange(vacant);
            double tw=Math.Min(Math.Max(105,Free.Width-18),180);
            DropTarget.Arrange(new Rect(Math.Max(0,s.Width-tw-10),Math.Max(0,s.Height-51),tw,41));
            InvalidateVisual();
            return s;
        }
        protected override void OnRender(DrawingContext dc)
        {
            if(ActualWidth<2 || ActualHeight<2)return;
            double px=VisualTreeHelper.GetDpi(this).PixelsPerDip;
            if(!string.IsNullOrEmpty(PageNote) && Group!=null && Results==null && Tiles.Count==0)
            {
                Write(dc,PageNote,10,ActualHeight*.5,Math.Max(1,Region.Width-20),15,Desk.Dim,px,Body,TextAlignment.Center);
                return;
            }
            if(Data==null || Overview && !Data.Groups.Any(x=>Kind.OnHome(x.Name)) || Results?.Count==0)
            {
                string tip=Results!=null?"没有找到与“"+Info.Clean(query,45)+"”匹配的应用":
                    Data==null?"没有在线磁盘":!Data.Disk.Online?"没有可用的磁盘记录":
                    !Data.Classified?"扫描后可查看分类占用":"此范围暂无已分类内容，点击“其他已用”核对明细";
                Write(dc,tip,10,ActualHeight*.5,Math.Max(1,Region.Width-20),15,Desk.Dim,px,Body,TextAlignment.Center);
            }
        }
        private void DescribeOther()
        {
            if(Data==null || !Overview || Compact || Reconcile==null)return;
            var s=Data.Split;
            OtherUsed.Describe("其他已用 "+Info.Bytes(s.Other,2)+"，查看构成",
                s.Inconsistent?"文件与整卷读数不一致，点击查看核对方式。":
                !s.Other.HasValue?"整卷读数或文件索引不完整，点击查看各盘状态。":
                $"磁盘已用 {Info.Bytes(s.Used,2)} 减去主页分类合计 {Info.Bytes(s.Visible,2)}\n"+
                $"已计量的其他文件 {Info.Bytes(s.OutsideFiles,2)}\n文件统计以外的占用 {Info.Bytes(s.Gap,2)}\n点击查看共享文件、未分类文件和还没查明来源的空间。");
            OtherUsed.InvalidateVisual();
        }
        private void PaintOther(DrawingContext dc,double w,double h,double px)
        {
            if(Data==null || w<12 || h<65)return;
            var s=Data.Split;
            bool active=OtherUsed.IsMouseOver||OtherUsed.IsKeyboardFocused;
            var box=new Rect(4,4,w-8,h-8);
            var paper=Desk.Dark?Brush(active?"#E934435C":"#E6262D3C"):Brush(active?"#F6DFEBFF":"#EDF4F7FD");
            dc.DrawRoundedRectangle(paper,Outline(active?Desk.Focus:Desk.Line,active?2:1),box,12,12);
            bool small=h<165 || w<114;
            double fs=Math.Min(18,Math.Max(12,w*.115)),mid=h/2;
            string value=s.Inconsistent || !s.Other.HasValue?"待核对":UsageSplit.Comparable(s.Other,s.Used);
            double digits=Math.Min(23,Math.Max(12,(w-20)/Math.Max(6,value.Length)/.55));
            if(!small && h>=216)
                Icon(dc,"M4,3 H20 V21 H4 Z M8,8 H16 M8,12 H16 M8,16 H12",w/2,mid-62,25,Desk.Focus,1.7);
            Write(dc,"其他已用",5,mid-(small?24:30),w-10,fs,Desk.Ink,px,Strong,TextAlignment.Center);
            Write(dc,value,5,mid,w-10,digits,Desk.Ink,px,Strong,TextAlignment.Center);
            if(h>=262 && !s.Inconsistent && s.Other.HasValue && s.Used>0)
                Write(dc,"占已用 "+Desk.Percent(s.Other,s.Used),5,mid+27,w-10,12,Desk.Dim,px,Body,TextAlignment.Center);
            double y=mid+(h>=262?65:small?29:39);
            Write(dc,"查看构成  ›",4,y,w-8,w<110?12:13,Desk.Focus,px,Strong,TextAlignment.Center);
        }
        private void PaintFree(DrawingContext dc,double w,double h,double px)
        {
            if(Data==null || w<12 || h<10)return;
            var d=Data.Disk;
            var r=new Rect(4,4,w-8,h-8);
            var dash=new Pen(Brush(Desk.Dark?"#797C86":"#B4B9C1"),1.3){DashStyle=new DashStyle(new[]{4d,3d},0)};
            dc.DrawRoundedRectangle(Brush(Desk.Dark?"#741D202B":"#71DDE5F1"),dash,r,12,12);
            var sheen = new LinearGradientBrush(Color.FromArgb(43,255,255,255), Color.FromArgb(0,255,255,255),57);
            dc.DrawRoundedRectangle(sheen,null,r,12,12);
            double fs=Math.Min(Math.Min(18,(h-12)/4.45),Math.Max(12,w*.121)),cy=h*.5;
            Write(dc,"可用空间",5,cy-fs*1.47,w-10,fs,Desk.Ink,px,Strong,TextAlignment.Center);
            if(!Compact && h>=152 && w>=78 && d.Total>0)
            {
                double length=Math.Max(28,Math.Min(w-32,120));
                var meter=new Rect((w-length)/2,cy+50,length,4);
                dc.DrawRoundedRectangle(Desk.Line,null,meter,2,2);
                meter.Width*=Math.Min(1,Math.Max(0,d.Available/(double)d.Total));
                dc.DrawRoundedRectangle(Desk.Focus,null,meter,2,2);
            }
            string amount=Desk.Amount(d.Available);
            double amountFont=Math.Min(23,Math.Max(11,Math.Min(fs*1.23,(w-19)/(Math.Max(6,amount.Length)*.552))));
            Write(dc,amount,4,cy,w-8,amountFont,Desk.Ink,px,Strong,TextAlignment.Center);
            Write(dc,"剩余 "+Desk.Percent(d.Available,d.Total),4,cy+fs*1.57,w-8,Math.Min(14,fs*.84),Desk.Dim,px,Body,TextAlignment.Center);
        }
        private void PaintTrash(DrawingContext dc,double w,double h,double px)
        {
            dc.DrawRoundedRectangle(HighlightDrop?Desk.Focus:Desk.Subtle,Outline(Desk.Focus),new Rect(1,1,w-2,h-2),10,10);
            Brush ink=HighlightDrop?Brushes.White:Desk.Focus;
            Icon(dc,Desk.Drive,16,h*.5,15,ink);
            Write(dc,"查看管理方式",25,h*.5,w-28,Math.Min(13,(w-30)/6.3),ink,px,Strong,TextAlignment.Center);
        }
    }
}

