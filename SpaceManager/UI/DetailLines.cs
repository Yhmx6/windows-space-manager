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
    // Folder-like detail level. Only the current page owns WPF buttons.
    internal sealed class DetailLines : Panel
    {
        private readonly SpaceLeaf[] entries;
        private readonly List<SpaceTile> visible;
        private readonly Brush accent;
        private readonly Action<SpaceTile,int> connect;
        private readonly Action<int> remember;
        private readonly bool filtered;
        private readonly MapButton prev = new MapButton(), next = new MapButton();
        private readonly Action clear;
        private readonly bool files;
        private int size;
        internal int Page { get; private set; }
        internal int Pages => Math.Max(1,(entries.Length + Math.Max(1,size) - 1)/Math.Max(1,size));
        internal int PageSize => size;
        internal DetailLines(SpaceLeaf[] items, List<SpaceTile> tiles, Brush ink, Action<SpaceTile,int> onMake,
            int page = 0, Action<int> onPage = null, Action onClear = null, bool isFiltered = false)
        {
            entries = items;
            visible = tiles;
            accent = ink;
            connect = onMake;
            remember = onPage;
            clear = onClear;
            filtered = isFiltered;
            files = items.FirstOrDefault()?.File != null;
            Page = page;
            ClipToBounds = true;
            UseLayoutRounding = false;
            prev.Describe("上一页", "上一页  Page Up");
            next.Describe("下一页", "下一页  Page Down");
            prev.Click += (s,e) => Move(-1);
            next.Click += (s,e) => Move(1);
            prev.Draw = (dc,w,h,p) => PaintArrow(dc,w,h,p,true,prev);
            next.Draw = (dc,w,h,p) => PaintArrow(dc,w,h,p,false,next);
        }
        internal void Move(int offset)
        {
            int pos = Math.Min(Pages-1,Math.Max(0,Page+offset));
            if (pos == Page) return;
            Page = pos;
            clear?.Invoke();
            Populate();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsVisible && visible.Count > 0) visible[0].Focus();
            }));
        }
        private void Populate()
        {
            Children.Clear();
            visible.Clear();
            Page = Math.Min(Pages-1, Math.Max(0,Page));
            remember?.Invoke(Page);
            int from = Page*size;
            for (int i=from;i<Math.Min(entries.Length,from + size);i++)
            {
                var tile = new SpaceTile(SpaceNode.One(entries[i]), accent, filtered, !entries[i].Bytes.HasValue) { Line = true };
                connect(tile,visible.Count);
                visible.Add(tile);
                Children.Add(tile);
            }
            if (Pages > 1)
            {
                prev.IsEnabled = Page > 0;
                next.IsEnabled = Page < Pages - 1;
                Children.Add(prev);
                Children.Add(next);
            }
            InvalidateMeasure();
            InvalidateVisual();
        }
        internal void Fit(double height)
        {
            double row = height < 140 ? 29 : height < 280 ? 33 : 40;
            var max = Math.Max(1,(int)Math.Floor((height-27)/row));
            if (max < entries.Length)
                max = Math.Max(1,(int)Math.Floor((height-68)/row));
            if (size == max) return;
            if (size>0)
            {
                Page = Page*size/max;
                clear?.Invoke();
            }
            size = max;
            Populate();
        }
        protected override Size MeasureOverride(Size constraint)
        {
            foreach (UIElement child in InternalChildren) child.Measure(constraint);
            return new Size();
        }
        protected override Size ArrangeOverride(Size s)
        {
            if (s.Height <= 0 || s.Width<=0) return s;
            double frame = Pages > 1 ? 40 : 0;
            double height = Math.Max(1,Math.Min(49,(s.Height-27-frame)/Math.Max(1,size)));
            for (int i=0;i<visible.Count;i++)
                visible[i].Arrange(new Rect(0,27+i*height,s.Width,height));
            if (Pages>1)
            {
                prev.Arrange(new Rect(0, Math.Max(0,s.Height-38),s.Width*.33,38));
                next.Arrange(new Rect(s.Width*.67,Math.Max(0,s.Height-38),s.Width*.33,38));
            }
            InvalidateVisual();
            return s;
        }
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.PageDown || e.Key == Key.PageUp)
            {
                Move(e.Key == Key.PageUp ? -1 : 1);
                e.Handled = true;
            }
            base.OnPreviewKeyDown(e);
        }
        private void PaintArrow(DrawingContext dc,double w,double h,double p,bool left, MapButton b)
        {
            bool lead=b.IsEnabled && (!left || !next.IsEnabled);
            var stroke=b.IsEnabled?Ui.Color("Accent"):Desk.Dim;
            var box=new Rect(2,2,Math.Max(1,w-4),Math.Max(1,h-4));
            var fill=lead?Ui.Color("Accent"):b.IsMouseOver?Ui.Color("Mint"):Ui.Color("Paper");
            if(!b.IsEnabled)dc.PushOpacity(.58);
            dc.DrawRoundedRectangle(fill,new Pen(b.IsKeyboardFocused?Desk.Ink:stroke,b.IsKeyboardFocused?3:1.5),box,7,7);
            Write(dc,left ? "← 上一页" : "下一页 →",0,h/2,w,13,lead?Ui.Color("Base"):stroke,p,Strong,TextAlignment.Center);
            if(!b.IsEnabled)dc.Pop();
        }
        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w < 60 || h < 30) return;
            double px = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var ink = Desk.Dim;
            dc.DrawRoundedRectangle(Desk.Subtle,null,new Rect(0,0,w,26),6,6);
            Write(dc,"名称   " + entries.Length,10,13,w*.55,12,ink,px,Strong);
            if (w>530)
            {
                Write(dc,files?"标签":"所属类型",w*.49,13,w*.16,12,ink,px,Strong);
                Write(dc,files?"修改时间":"安装类型",w*.667,13,w*.16,12,ink,px,Strong);
            }
            Write(dc,files ? "大小" : "本盘占用",w*.6,13,w*.4-9,12,ink,px,Strong,TextAlignment.Right);
            if (Pages>1)
                Write(dc,(Page+1)+" / "+Pages,0,h-19,w,12,ink,px,Strong,TextAlignment.Center);
        }
    }
}

