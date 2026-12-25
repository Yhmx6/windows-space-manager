using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed class FileThumb:FrameworkElement
    {
        private ImageSource picture;
        private int ticket;
        public FileThumb()
        {
            IsHitTestVisible=false;
            Loaded+=(s,e)=>Show();
            DataContextChanged+=(s,e)=>Show();
            Unloaded+=(s,e)=>{ticket++;picture=null;};
            RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
        }
        internal bool Ready=>picture!=null;
        private async void Show()
        {
            int id=++ticket;
            picture=null;InvalidateVisual();
            if(!IsLoaded || DataContext is not FileRow row || row.Preview==null)return;
            var img=await ContentPreview.Get(row.Preview,160);
            if(id!=ticket || !ReferenceEquals(DataContext,row) || !IsLoaded)return;
            picture=img;InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            if(picture==null || ActualWidth<=1 || ActualHeight<=1)return;
            var rect=new Rect(0,0,ActualWidth,ActualHeight);
            dc.PushClip(new RectangleGeometry(rect,6,6));
            dc.DrawRectangle(Desk.Subtle,null,rect);
            SpaceTile.DrawFit(dc,picture,rect,true);
            dc.Pop();
        }
    }

    internal sealed partial class SpaceTile
    {
        private CatalogEntry visualEntry;
        private int desiredPixels;
        private void RequestContent(CatalogEntry entry)
        {
            if(visualEntry?.Identity!=entry?.Identity || visualEntry?.Changed!=entry?.Changed ||
                visualEntry?.Path!=entry?.Path || visualEntry?.Offline!=entry?.Offline)
            {
                iconTicket++;logo=null;desiredPixels=0;
                visualEntry=entry;
                InvalidateVisual();
            }
            if(entry==null)return;
            var pixels=ContentPreview.Pixels(Math.Max(ActualWidth,ActualHeight),VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if(pixels==desiredPixels)return;
            desiredPixels=pixels;
            RequestIcon(ContentPreview.Get(entry,pixels));
        }
        internal static void DrawFit(DrawingContext dc,ImageSource picture,Rect rect,bool cover)
        {
            if(picture==null || picture.Width<=0 || picture.Height<=0 || rect.Width<=0 || rect.Height<=0)return;
            double x=rect.Width/picture.Width,y=rect.Height/picture.Height;
            double ratio=cover?Math.Max(x,y):Math.Min(x,y);
            double w=picture.Width*ratio,h=picture.Height*ratio;
            dc.DrawImage(picture,new Rect(rect.X+(rect.Width-w)/2,rect.Y+(rect.Height-h)/2,w,h));
        }
        private void PaintCover(DrawingContext dc,Rect r,double radius,bool active,double ppd)
        {
            bool document=Node.Category==Kind.Docs;
            bool project=Node.Category==Kind.Project;
            double w=r.Width,h=r.Height;
            bool small=w<122 || h<105;
            double margin=small?8:14;
            bool caption=h>=42 && w>=53;
            bool amount=h>=61 && w>=74;
            double label=amount?(small?48:63):caption?32:0;
            var clip=new RectangleGeometry(r,radius,radius);
            dc.PushClip(clip);
            dc.DrawRectangle(Desk.Subtle,null,r);
            if(document)
            {
                var paper=new Rect(r.Left+4,r.Top+6,Math.Max(1,w-8),Math.Max(1,h-label-10));
                DrawFit(dc,logo,paper,false);
                if(caption)dc.DrawRectangle(Desk.Paper,null,new Rect(r.Left,r.Bottom-label,w,label));
            }
            else
            {
                double aspect=w/Math.Max(1,h)*logo.Height/Math.Max(1,logo.Width);
                if(aspect is >2.25 or <.44 && h>145 && w>122)
                {
                    var baseColor=panelTint??Desk.Line;
                    dc.DrawRectangle(Fade(Mix(baseColor,.72),Mix(baseColor,.52,"#132339")),null,r);
                    DrawFit(dc,logo,new Rect(r.X,r.Y+8,w,Math.Max(1,h-label-16)),false);
                }
                else DrawFit(dc,logo,r,true);
                if(caption)
                {
                    var shade=new LinearGradientBrush();
                    shade.StartPoint=new Point(.5,0);shade.EndPoint=new Point(.5,1);
                    shade.GradientStops.Add(new GradientStop(Color.FromArgb(0,9,16,28),0));
                    shade.GradientStops.Add(new GradientStop(Color.FromArgb(143,9,16,28),.43));
                    shade.GradientStops.Add(new GradientStop(Color.FromArgb(227,9,16,28),1));
                    double span=Math.Min(h,label+Math.Max(38,h*.21));
                    dc.DrawRectangle(shade,null,new Rect(r.Left,r.Bottom-span,w,span));
                }
            }
            if(active)dc.DrawRectangle(Brush("#15093774"),null,r);
            if(w>=106 && h>=103)
            {
                string type=project && Node.Leaf.Source is StoragePart part?Subject(part):visualEntry.Type;
                double tw=Math.Min(w-18,Math.Max(35,type.Length*(project?12:7.2)+16));
                var tag=new Rect(r.Left+10,r.Top+10,tw,22);
                dc.DrawRoundedRectangle(Brush("#AB101827"),null,tag,6,6);
                Write(dc,type,tag.X+3,tag.Y+11,tw-6,11.2,Brushes.White,ppd,Strong,TextAlignment.Center);
            }
            if(caption)
            {
                double left=r.Left+margin,wide=w-2*margin;
                Write(dc,Node.Name,left,r.Bottom-(amount?(small?33:41):16),wide,small?12:w>200?16:14,
                    document?Desk.Ink:Brushes.White,ppd,Strong);
                if(amount)
                {
                    string val=CardValue;
                    string percent=Desk.Percent(Node.Bytes,Basis);
                    if(w>=145 && percent!="")val+="   ·   "+percent;
                    Write(dc,val,left,r.Bottom-(small?14:18),wide,small?11.4:12.8,document?Desk.Dim:Brush("#EEF3FF"),ppd);
                }
            }
            dc.Pop();
            dc.DrawRoundedRectangle(null,Outline(active?Desk.Focus:Brush(Desk.Dark?"#66FFFFFF":"#26122240"),active?2:1),r,radius,radius);
            if(active && w>8 && h>8)
            {
                r.Inflate(-2,-2);
                dc.DrawRoundedRectangle(null,Outline(Brushes.White),r,radius-2,radius-2);
            }
        }
    }
}
