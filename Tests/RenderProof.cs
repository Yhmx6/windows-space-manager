using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    // 只比较实际控件的已绘制内容，不截取桌面。调用方提供要核实的对象。
    internal static class RenderProof
    {
        private static IEnumerable<BitmapSource> Images(Drawing drawing)
        {
            if (drawing is ImageDrawing d && d.ImageSource is BitmapSource b && !d.Rect.IsEmpty && d.Rect.Width>0 && d.Rect.Height>0)
                yield return b;
            else if (drawing is DrawingGroup g)
                foreach(var child in g.Children)
                    foreach(var b0 in Images(child))yield return b0;
        }
        private static IEnumerable<T> Below<T>(DependencyObject p) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(p);i++)
            {
                var child=VisualTreeHelper.GetChild(p,i);
                if(child is T found)yield return found;
                foreach(var item in Below<T>(child))yield return item;
            }
        }
        private static byte[] Pixels(BitmapSource b)
        {
            var converted=new FormatConvertedBitmap(b,PixelFormats.Pbgra32,null,0);
            int stride=converted.PixelWidth*4;
            var buffer=new byte[stride*converted.PixelHeight];
            converted.CopyPixels(buffer,stride,0);
            return buffer;
        }
        private static bool Contains(FrameworkElement visual, BitmapSource source)
        {
            if(!visual.IsVisible || visual.ActualWidth<1 || visual.ActualHeight<1 || visual.Opacity<=0)return false;
            return Images(VisualTreeHelper.GetDrawing(visual)).Any(img=>img.PixelWidth==source.PixelWidth &&
                img.PixelHeight==source.PixelHeight && Pixels(img).SequenceEqual(Pixels(source)));
        }
        private static void Must(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
        internal static string Verify(MainWindow win, Installed[] apps, Action<int> pump, int rounds)
        {
            var home=win.Home;var surface=home.Surface;
            int tiles=0,lists=0,details=0;
            var seen=new List<byte[]>();
            var types=new HashSet<string>();
            for(int round=0;round<rounds;round++)
            {
                win.Navigate(PageId.Home);
                foreach(var target in apps)
                {
                    var image=Icons.ForApp(target,win.Data).GetAwaiter().GetResult() as BitmapSource;
                    Must(image!=null && image.IsFrozen,"没有图片");
                    var pixels=Pixels(image);
                    Must(pixels.Where((b,n)=>n%4==3 && b>32).Take(8).Count()==8,"空图");
                    if(round==0)
                    {
                        Must(!seen.Any(x=>pixels.SequenceEqual(x)),"多个身份误配同一图片");
                        seen.Add(pixels);
                    }
                    types.Add(Icons.InfoFor(target.Id)?.Source??"未知");
                    foreach(var d in win.Data.Volumes.Where(x=>x.Breakdown.Any(p=>p.Owner==target.Id)))
                    {
                        var part=d.Breakdown.First(p=>p.Owner==target.Id);
                        surface.SelectDrive(d.Id);surface.Level=part.Kind;surface.Render(false);
                        pump(95);win.Frame.UpdateLayout();
                        var tile=surface.Map.Tiles.SingleOrDefault(t=>t.Node.Leaf?.Id==target.Id);
                        Must(tile!=null && Contains(tile,image),"方块未绘制正确图片");
                        tiles++;
                    }
                }
                win.Navigate(PageId.Apps);
                pump(140);
                foreach(var target in apps)
                {
                    home.ChooseCategory(AppPurpose.Resolve(target).Name);pump(60);
                    var row=home.Rows.Items.Cast<AppRow>().Single(x=>x.Id==target.Id);
                    home.Rows.ScrollIntoView(row);home.Rows.UpdateLayout();pump(110);
                    var holder=home.Rows.ItemContainerGenerator.ContainerFromItem(row);
                    var image=Icons.ForApp(target,win.Data).Result as BitmapSource;
                    Must(holder!=null && Below<Image>(holder).Any(x=>Contains(x,image)),"列表图标绘制不匹配");
                    lists++;
                    win.InspectApp(target);pump(100);win.Frame.UpdateLayout();
                    Must(Below<Image>(win.PaneContent).Any(x=>Contains(x,image)),"详情图标绘制不匹配");
                    Must(Below<TextBlock>(win.PaneContent).Any(t=>t.Text.Contains("图标来自")),"来源未展示");
                    details++;win.HideDrawer();
                }
                if(round+1<rounds){win.Navigate(PageId.Home);surface.ToggleNight();pump(100);home.Reload();}
            }
            return $"RENDER owners={apps.Length} decoded={seen.Count} distinct={seen.Count} rounds={rounds} tiles={tiles} rows={lists} details={details} mismatch=0 sources="+string.Join("、",types.OrderBy(x=>x));
        }
    }
}
