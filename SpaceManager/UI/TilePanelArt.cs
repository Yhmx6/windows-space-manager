using System;
using System.Windows;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    internal sealed partial class SpaceTile
    {
        internal long Basis;
        internal bool Lifted { get; set; }
        private SolidColorBrush PanelColor()
        {
            if(unknown) return Brush("#9BACC1");
            if(Node.Key.StartsWith("size:",StringComparison.Ordinal))
                return Brush(Node.Name switch {
                    "≥10 GiB"=>"#5569C3","1–10 GiB"=>"#3F9EB4","100 MiB–1 GiB"=>"#5A9C95",
                    "10–100 MiB"=>"#B59355",_=>"#9C98C6"
                });
            if(Node.IsGroup)
                return Brush(Node.Category switch{
                    AppPurpose.Office=>"#6889CA",AppPurpose.Games=>"#6776B7",AppPurpose.Design=>"#9276BA",
                    AppPurpose.Net=>"#49ABAF",AppPurpose.Media=>"#D99B4C",AppPurpose.Tools=>"#5BA2BD",
                    AppPurpose.Dev=>"#7787BD",AppPurpose.Support=>"#889AB5",AppPurpose.Other=>"#A7A9C3",
                    _=>MapPaint.Tone(Node.Category).Color.ToString()
                });
            if(Node.Leaf?.File is FileRow f)
                return f.Folder?Brush("#D4A465"):Tone(Node.Category);
            if(Node.Leaf?.Source is StoragePart item && item.Kind==Kind.Project)
                return Brush(Subject(item) switch{
                    "剪辑工程"=>"#7058D9","建模工程"=>"#247D9B","设计工程"=>"#C64B62","开发工程"=>"#287559",
                    "网页工程"=>"#3067B1","AI 工作流"=>"#A158BB","剪辑归档"=>"#AD6831",_=>"#56698A"});
            if(logo is System.Windows.Media.Imaging.BitmapSource bitmap)
            {
                // Read a small sample of the existing local icon, never the screen.
                try
                {
                    var small = new System.Windows.Media.Imaging.TransformedBitmap(bitmap,
                        new ScaleTransform(8d/bitmap.PixelWidth,8d/bitmap.PixelHeight));
                    var pixels=new System.Windows.Media.Imaging.FormatConvertedBitmap(small,PixelFormats.Bgra32,null,0);
                    var data=new byte[pixels.PixelWidth*pixels.PixelHeight*4];
                    pixels.CopyPixels(data,pixels.PixelWidth*4,0);
                    double r=0,g=0,b=0,total=0;
                    for(int i=0;i<data.Length;i+=4)
                    {
                        int high=Math.Max(data[i],Math.Max(data[i+1],data[i+2]));
                        int low=Math.Min(data[i],Math.Min(data[i+1],data[i+2]));
                        if(data[i+3]<96 || high-low<35)continue;
                        double weight=(high-low)*data[i+3];
                        b+=weight*data[i]; g+=weight*data[i+1]; r+=weight*data[i+2]; total+=weight;
                    }
                    if(total>0)
                    {
                        var c=new SolidColorBrush(Color.FromRgb((byte)(r/total),(byte)(g/total),(byte)(b/total)));
                        c.Freeze();
                        return Mix(c,.94,"#63729B");
                    }
                }
                catch(InvalidOperationException){}
                catch(ArgumentException){}
                catch(NotSupportedException){}
            }
            // Stable neutral fallback for apps without an accessible local icon.
            int hue=0;
            foreach(char letter in Node.Name??"") hue=(hue*31+letter)%8;
            return Brush(new[]{"#5F72AF","#557799","#53747F","#726397","#476D9B","#72688D","#426E75","#626A7B"}[hue]);
        }
        private SolidColorBrush panelTint;
        private ImageSource sampled;
    }
}

