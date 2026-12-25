using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    // A real, low-resolution backing texture, diffused in WPF and then
    // upsampled once under the transparent panes. The backdrop is made from
    // this view only. No desktop, screen capture or external APIs are needed.
    public sealed class FrostLayer : FrameworkElement
    {
        private ImageSource backing;
        private string key="";
        public FrostLayer()
        {
            IsHitTestVisible=false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }
        internal void Sample(DiskCanvas map)
        {
            if(!IsVisible || map.Layer==null || map.Tiles.Count==0 || ActualWidth<30 || ActualHeight<30)
            {
                if(backing!=null){backing=null;key="";InvalidateVisual();}
                return;
            }
            double w=ActualWidth,h=ActualHeight;
            var origin=map.TranslatePoint(new Point(),this);
            string token=w+"|"+h+"|"+Desk.Dark+"|"+map.Region+"|"+map.Tiles[0].Node.Name+"|"+map.Tiles.Count;
            foreach(var tile in map.Tiles)token+="|"+tile.GlowColor.ToString()+"|"+tile.Spot.Square;
            if(token==key)return;
            key=token;
            const double factor=.22;
            var scene=new DrawingVisual();
            using(var dc=scene.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(factor,factor));
                foreach(var tile in map.Tiles)
                {
                    var r=tile.Spot.Square;
                    if(r.Width<=1 || r.Height<=1)continue;
                    r.Offset(origin.X,origin.Y);
                    var c=tile.GlowColor;
                    if(r.Top<origin.Y+10)
                    {
                        var reflection=new SolidColorBrush(Color.FromArgb(Desk.Dark?(byte)25:(byte)21,c.R,c.G,c.B));
                        dc.DrawEllipse(reflection,null,new Point(r.Left+r.Width*.47,origin.Y-37),r.Width*.82,45);
                    }
                    if(r.Right>origin.X+map.Region.Width-15)
                    {
                        var sideLight=new SolidColorBrush(Color.FromArgb(Desk.Dark?(byte)32:(byte)26,c.R,c.G,c.B));
                        dc.DrawEllipse(sideLight,null,new Point(r.Right+12,r.Y+r.Height*.5),Math.Min(145,map.Free.Width*.89),r.Height*.67);
                    }
                    var color=new SolidColorBrush(Color.FromArgb(Desk.Dark?(byte)148:(byte)132,c.R,c.G,c.B));
                    dc.DrawRoundedRectangle(color,null,r,12,12);
                }
                dc.Pop();
            }
            var dim=new ContainerVisual{Effect=new BlurEffect {Radius=14,RenderingBias=RenderingBias.Quality, KernelType=KernelType.Gaussian}};
            dim.Children.Add(scene);
            var bmp=new RenderTargetBitmap((int)Math.Ceiling(w*factor),(int)Math.Ceiling(h*factor),96,96,PixelFormats.Pbgra32);
            bmp.Render(dim);bmp.Freeze();
            backing=bmp;InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            if(backing!=null)dc.DrawImage(backing,new Rect(RenderSize));
        }
    }
}

