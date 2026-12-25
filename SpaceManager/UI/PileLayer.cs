using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    // Kinetic left alignment. Ordered start times and a shared travel distance
    // keep the moving edges disjoint. The impact is a small squash and release,
    // with the left edge pinned in place. No tile ever changes identity.
    internal readonly struct Landing
    {
        public readonly double Start,Impact,End,Travel;
        public Landing(double start,double distance,double duration)
        {
            Start=start;
            Travel=distance;
            Impact=Start+duration;
            End=Impact+.125;
        }
        internal Matrix Pose(double t,double width,double height)
        {
            if(t>=End) return Matrix.Identity;
            double x=0,y=0,angle=0,sx=1,sy=1;
            if(t<Impact)
            {
                double p=Math.Max(0,(t-Start)/(Impact-Start));
                double left=1-p*p*(3-2*p);
                x=Travel*left;
                y=-Math.Min(9,height*.066)*left;
                double ratio=Math.Max(width/height,height/width);
                angle=Math.Min(3.1,4/ratio)*left;
                sx=sy=1/(1+ratio*Math.Abs(Math.Sin(angle*Math.PI/180)));
            }
            else
            {
                double p=(t-Impact)/.125;
                double rebound=Math.Sin(2*Math.PI*p)*Math.Pow(1-p,1.75);
                sx=1-.056*rebound;
                sy=1+Math.Min(.034,2.25/height)*rebound;
            }
            var m=Matrix.Identity;
            m.ScaleAt(sx,sy,t<Impact?width*.5:1.5,height*.5);
            if(angle!=0)m.RotateAt(angle,width*.5,height*.5);
            m.Translate(x,y);
            return m;
        }
        internal double Opacity(double t)=>Math.Max(0,Math.Min(1,(t-Start)/.085));
    }
    internal sealed class DropSequence
    {
        internal readonly Landing[] Flights;
        internal readonly double Duration;
        public DropSequence(TileSpot[] spots,int[] order,double availableWidth)
        {
            int n=order.Length;
            Flights=new Landing[n];
            double delay=Math.Min(.036,.285/Math.Max(1,n-1));
            double distance=Math.Min(135,availableWidth*.15);
            for(int k=0;k<n;k++)
                Flights[order[k]]=new Landing(delay*k,distance,n>25?.235:.292);
            Duration=n>0?Flights[order[n-1]].End:0;
        }
    }

    internal sealed class PileLayer : Panel
    {
        private readonly IList<SpaceTile> tiles;
        private readonly List<SpaceNode> items;
        private readonly int[] order;
        private readonly Stopwatch timer = new Stopwatch();
        private readonly MatrixTransform[] transforms;
        private bool pending, playing;
        internal bool Overview,Dense,Automatic;
        internal double Gap=7;
        internal DropSequence Motion { get; private set; }
        internal TileSpot[] Spots { get; private set; } = Array.Empty<TileSpot>();
        internal bool Playing => playing;
        internal PileLayer(IList<SpaceTile> itemsToShow, bool animate)
        {
            ClipToBounds = true;
            SnapsToDevicePixels = false;
            UseLayoutRounding = false;
            tiles = itemsToShow;
            items = tiles.Select(x => x.Node).ToList();
            order = Enumerable.Range(0,tiles.Count).OrderByDescending(i => items[i].Bytes).ToArray();
            pending = animate && tiles.Count>0;
            transforms = new MatrixTransform[tiles.Count];
            for (int i=0;i<tiles.Count;i++)
            {
                transforms[i] = new MatrixTransform();
                tiles[i].RenderTransform = transforms[i];
                Children.Add(tiles[i]);
            }
            Unloaded += (s,e) => Stop();
            IsVisibleChanged += (s,e) => { if (!IsVisible && playing) Stop(); else if (IsVisible) PlayIfReady(); };
            Loaded += (s,e) => PlayIfReady();
            PreviewMouseDown += (s,e) => { if (playing) { Stop(); e.Handled = true; } };
            PreviewGotKeyboardFocus += (s,e) => Stop();
        }
        protected override Size MeasureOverride(Size constraint)
        {
            foreach (UIElement c in InternalChildren) c.Measure(constraint);
            return new Size();
        }
        protected override Size ArrangeOverride(Size size)
        {
            if (size.Width<1 || size.Height<1 || items.Count==0) return size;
            var result=OrderedLayout.Arrange(items,size.Width,size.Height,Overview,Gap,Dense,Automatic);
            bool changed = Spots.Length != result.Length || result.Where((t,i) => t.Slot != Spots[i].Slot).Any();
            if (changed && playing) Stop();
            Spots = result;
            for (int i = 0; i<tiles.Count; i++)
            {
                tiles[i].Place(result[i]);
                tiles[i].Arrange(result[i].Slot);
            }
            if (changed || Motion == null) Motion = new DropSequence(result, order, size.Width);
            PlayIfReady();
            return size;
        }
        internal void SyncNodes()
        {
            for (int i = 0; i < tiles.Count; i++) items[i] = tiles[i].Node;
        }
        private void PlayIfReady()
        {
            if (!pending || !IsLoaded || !IsVisible || Motion == null || playing) return;
            pending = false;
            playing = true;
            Pose(0);
            timer.Restart();
            CompositionTarget.Rendering += Advance;
        }
        private void Advance(object sender, EventArgs e)
        {
            if (!playing) return;
            double t = timer.Elapsed.TotalSeconds;
            if (t >= Motion.Duration || !IsVisible) Stop();
            else Pose(t);
        }
        internal void Pose(double time)
        {
            if (Motion == null) return;
            double ticks = time;
            for (int i=0;i<transforms.Length;i++)
            {
                var slot = Spots[i].Slot;
                transforms[i].Matrix = Motion.Flights[i].Pose(ticks,slot.Width,slot.Height);
                tiles[i].Opacity = Motion.Flights[i].Opacity(ticks);
            }
        }
        internal void Stop()
        {
            if (playing)
            {
                CompositionTarget.Rendering -= Advance;
                timer.Stop();
                playing = false;
            }
            foreach (var tile in tiles) tile.Opacity = 1;
            foreach (var t in transforms)
                if (!t.Matrix.IsIdentity) t.Matrix = Matrix.Identity;
        }
    }
}

