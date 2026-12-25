using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    // This is in-app glass. The texture behind the pane is a diffused copy
    // of the app's own artwork. It never samples a desktop or another window.
    internal sealed class Frost
    {
        private readonly struct Swatch
        {
            internal readonly double Hue,Sat,Light;
            internal Swatch(double r,double g,double b)
            {
                double hi=Math.Max(r,Math.Max(g,b)),lo=Math.Min(r,Math.Min(g,b)),span=hi-lo;
                Light=(hi+lo)*.5;
                Sat=span==0 ? 0 : span/(1-Math.Abs(2*Light-1));
                double h=span==0 ? 0 : hi==r?(g-b)/span:hi==g?2+(b-r)/span:4+(r-g)/span;
                Hue=(h*60+360)%360;
            }
        }
        internal readonly double Hue,Sat;
        private readonly double[] blur=new double[24*24*3];
        private const int N=24;
        private readonly double brightness;
        private static double Clip(double x)=>x<=0?0:x>=1?1:x;
        private static byte Channel(double n)=>(byte)(.5+255*Clip(n));
        private static double Tone(double t)
        {
            t-=Math.Floor(t);
            return Clip(Math.Min(6*t,4-6*t));
        }
        internal static Color Paint(double h,double s,double l,byte alpha=255)
        {
            double a=s*Math.Min(l,1-l);
            return Color.FromArgb(alpha,Channel(l+a*(2*Tone(h/360+1d/3)-1)),
                Channel(l+a*(2*Tone(h/360)-1)), Channel(l+a*(2*Tone(h/360-1d/3)-1)));
        }
        internal Frost(ImageSource image,Color fallback)
        {
            var baseTone=new Swatch(fallback.R/255d,fallback.G/255d,fallback.B/255d);
            double[] energy=new double[24],saturation=new double[24],value=new double[24];
            int samples=0;
            if(image is BitmapSource bitmap)
            {
                try
                {
                    var scaled=new TransformedBitmap(bitmap,new ScaleTransform(24d/bitmap.PixelWidth,24d/bitmap.PixelHeight));
                    var small=new FormatConvertedBitmap(scaled,PixelFormats.Bgra32,null,0);
                    int width=small.PixelWidth,height=small.PixelHeight;
                    var pixels=new byte[width*height*4];
                    small.CopyPixels(pixels,width*4,0);
                    for(int y=0;y<N;y++)for(int x=0;x<N;x++)
                    {
                        int i=(Math.Min(y,height-1)*width+Math.Min(x,width-1))*4,j=(y*N+x)*3;
                        double a=pixels[i+3]/255d;
                        double r=pixels[i+2]/255d,g=pixels[i+1]/255d,b=pixels[i]/255d;
                        var sample=new Swatch(r,g,b);
                        int bin=(int)((sample.Hue+7.5)/15)%24;
                        double weight=a*sample.Sat*sample.Sat*Math.Max(0,1-Math.Abs(2*sample.Light-1));
                        if(a>.18)samples++;
                        energy[bin]+=weight;
                        saturation[bin]+=weight*sample.Sat;
                        value[bin]+=weight*sample.Light;
                        blur[j]=(r-.44)*a;
                        blur[j+1]=(g-.44)*a;
                        blur[j+2]=(b-.44)*a;
                    }
                    // Separable Gaussian convolution before the glass tint.
                    Gaussian(blur,3.35);
                }
                catch(Exception ex) when(ex is ArgumentException||ex is InvalidOperationException||ex is NotSupportedException)
                { samples=0; }
            }
            int best=0;
            double peak=0;
            for(int i=0;i<24;i++)
            {
                double n=energy[i]+.36*(energy[(i+23)%24]+energy[(i+1)%24]);
                if(n>peak){peak=n;best=i;}
            }
            if(peak>Math.Max(.08,samples*.007) && energy[best]>.0001)
            {
                double sideL=energy[(best+23)%24],sideR=energy[(best+1)%24];
                Hue=(360+best*15+9*(sideR-sideL)/(sideR+sideL+energy[best]))%360;
                double ceiling=(Hue>253 && Hue<310)?.66:Hue<45?.73:.81;
                Sat=Math.Min(ceiling,Math.Max(.34,.13+saturation[best]/energy[best]*.76));
                brightness=value[best]/energy[best];
            }
            else
            {
                Hue=baseTone.Sat>.08?baseTone.Hue:219;
                Sat=samples>0?.17:Math.Max(.43,baseTone.Sat);
                brightness=.42;
            }
        }
        private static void Gaussian(double[] field,double sigma)
        {
            var other=new double[field.Length];
            var kernel=new double[21];
            double total=0;
            for(int j=-10;j<=10;j++){kernel[j+10]=Math.Exp(-(j*j)/(2*sigma*sigma));total+=kernel[j+10];}
            for(int pass=0;pass<2;pass++)
            {
                var source=pass==0?field:other;var destination=pass==0?other:field;
                for(int y=0;y<N;y++)for(int x=0;x<N;x++)for(int ch=0;ch<3;ch++)
                {
                    double sum=0;
                    for(int j=-10;j<=10;j++)
                    {
                        int sx=pass==0?Math.Max(0,Math.Min(23,x+j)):x;
                        int sy=pass==1?Math.Max(0,Math.Min(23,y+j)):y;
                        sum+=source[(sy*N+sx)*3+ch]*kernel[j+10];
                    }
                    destination[(y*N+x)*3+ch]=sum/total;
                }
            }
        }
        private BitmapSource cache;
        private bool night;
        private int oldW,oldH;
        internal BitmapSource Surface(double width,double height,bool dark)
        {
            double scale=Math.Min(1,310/Math.Max(width,height));
            int w=Math.Max(28,(int)Math.Round(width*scale)),h=Math.Max(28,(int)Math.Round(height*scale));
            if(cache!=null && oldW==w && oldH==h && night==dark)return cache;
            oldW=w;oldH=h;night=dark;
            var bits=new byte[w*h*4];
            double hue=Hue;
            double hueLight=hue>=205&&hue<307?.453:hue>=27 && hue<68?.43:hue>102&&hue<195?.38:.423;
            // 黄绿色和青色图标的明度较高，为白字保留稳定的局部对比度。
            if(hue>=43 && hue<=102)hueLight=.33;
            double l=Clip(hueLight+Math.Min(.034,Math.Max(-.028,(brightness-.44)*.16))-(dark?.055:0));
            var pale=Paint(hue-2,Sat*.94,Clip(l+.123));
            var center=Paint(hue,Sat,Clip(l+.007));
            var low=Paint(hue+4,Math.Min(.9,Sat+.035),Clip(l-.092));
            uint rng=0x369DEA27;
            for(int y=0;y<h;y++)
            {
                double v=(y+.5)/h;
                for(int x=0;x<w;x++)
                {
                    double u=(x+.5)/w;
                    double edge=Math.Min(Math.Min(x+.5,w-x-.5),Math.Min(y+.5,h-y-.5));
                    double fall=Clip(1-edge/(Math.Min(w,h)*.14+1));
                    double bend=fall*fall;
                    // Refract the defocused colour field only, never the type.
                    double xx=Clip(u+(u-.5)*bend*.35),yy=Clip(v+(v-.5)*bend*.35);
                    double fx=xx*23,fy=yy*23;int ix=Math.Min(22,(int)fx),iy=Math.Min(22,(int)fy);
                    double ax=fx-ix,ay=fy-iy;
                    int at=(iy*N+ix)*3;
                    double dr=Blurred(at,ax,ay),dg=Blurred(at+1,ax,ay),db=Blurred(at+2,ax,ay);
                    double mean=.24*dr+.59*dg+.17*db;
                    double t=Clip(.13*xx+.87*yy-.07);
                    double a=Clip(1-t*1.82),b=Clip((t-.55)/.45),c=1-a-b;
                    double sheen=1.0/(1.0+9*(u*u+v*v));
                    double diagonal=Math.Max(0,1-Math.Abs((v+.5*u)-.31)*3.8);
                    rng=1664525*rng+1013904223;
                    double noise=((rng>>24)/255d-.5)*.017;
                    double light=mean*.066+sheen*.058+.019*diagonal*diagonal+noise+.020*bend;
                    double r=(pale.R*a+center.R*c+low.R*b)/255+light+(dr-mean)*.176;
                    double g=(pale.G*a+center.G*c+low.G*b)/255+light+(dg-mean)*.176;
                    double bl=(pale.B*a+center.B*c+low.B*b)/255+light+(db-mean)*.176;
                    int i=(y*w+x)*4;
                    bits[i]=Channel(bl);bits[i+1]=Channel(g);bits[i+2]=Channel(r);
                    bits[i+3]=(byte)((dark?197:189)+21*Clip(t)+9*bend);
                }
            }
            var image=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,bits,w*4);
            image.Freeze();
            cache=image;
            return cache;
        }
        private double Blurred(int pos,double x,double y)
        {
            int below=pos+N*3;
            return (1-y)*(blur[pos]*(1-x)+blur[pos+3]*x)+y*(blur[below]*(1-x)+blur[below+3]*x);
        }
        internal void Draw(DrawingContext dc,Rect r,double radius,bool hover,Point pointer,bool pressed)
        {
            bool dark=Desk.Dark;
            var clip=new RectangleGeometry(r,radius,radius);
            dc.PushClip(clip);
            // The actual artwork beneath the translucent, optically displaced
            // pane is blurred first. A second tinted layer preserves contrast.
            var glow=new RadialGradientBrush(Paint(Hue-7,Sat,.59,82),Paint(Hue+6,Sat,.18,122)){
                Center=new Point(.28,.08),GradientOrigin=new Point(.28,.08),RadiusX=.85,RadiusY=1.1};
            dc.DrawRectangle(glow,null,r);
            dc.DrawImage(Surface(r.Width,r.Height,dark),r);
            // A soft reading zone behind the white caption.
            byte tone=(byte)((dark?36:58)+(Hue>=30 && Hue<=193?38:0));
            var shade=new RadialGradientBrush(Color.FromArgb(tone,8,16,38),Color.FromArgb(0,5,11,33)){
                Center=new Point(.5,.64),GradientOrigin=new Point(.5,.64),RadiusX=.93,RadiusY=Math.Min(.8,162/r.Height)};
            dc.DrawRectangle(shade,null,r);
            if(hover)
            {
                var glint=new RadialGradientBrush(Color.FromArgb(54,255,255,255),Color.FromArgb(0,255,255,255)){
                    Center=pointer,GradientOrigin=pointer,RadiusX=Math.Min(1.1,132/r.Width),RadiusY=Math.Min(.9,132/r.Height)};
                dc.DrawRectangle(glint,null,r);
            }
            if(pressed)dc.DrawRectangle(Brush("#2304142E"),null,r);
            dc.Pop();
            Rim(dc,r,radius,hover,DarkTint());
        }
        private Color DarkTint()=>Paint(Hue,Sat,.21,149);
        internal static void Rim(DrawingContext dc,Rect r,double radius,bool hover,Color outline)
        {
            double thick=Math.Min(3.35,Math.Max(1.7,Math.Min(r.Width,r.Height)*.021));
            dc.DrawRoundedRectangle(null,Outline(new SolidColorBrush(outline),.97),r,radius,radius);
            var inner=r;
            inner.Inflate(-thick/2-.33,-thick/2-.33);
            var rim=new LinearGradientBrush{StartPoint=new Point(.05,0),EndPoint=new Point(.85,1)};
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(hover?(byte)218:(byte)158,255,255,255),0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(63,235,249,255),.29));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(20,255,255,255),.47));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(12,10,33,77),.78));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(88,224,239,255),1));
            dc.DrawRoundedRectangle(null,Outline(rim,thick),inner,Math.Max(2,radius-thick*.45),Math.Max(2,radius-thick*.45));
            if (r.Width>62 && r.Height>61)
            {
                double left=inner.Left+radius,right=inner.Right-radius;
                var top=new LinearGradientBrush{StartPoint=new Point(0,0),EndPoint=new Point(1,0)};
                top.GradientStops.Add(new GradientStop(Color.FromArgb(25,255,255,255),0));
                top.GradientStops.Add(new GradientStop(Color.FromArgb(180,255,255,255),.24));
                top.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,255,255),.86));
                dc.DrawRectangle(top,null,new Rect(left,inner.Top-.5,Math.Max(1,right-left),.85));
            }
        }
    }
}

