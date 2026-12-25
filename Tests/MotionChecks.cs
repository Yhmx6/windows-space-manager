using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void MotionChecks(bool frames)
        {
            Captures=Path.Combine(Environment.CurrentDirectory,"frames");
            if(frames)Directory.CreateDirectory(Captures);
            var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/SpaceManager;component/Theme.xaml",UriKind.Relative)});
            var snapshot=ReferenceData();
            AttachPreviewIcons(snapshot);
            var db=new Store(Dir("动效验收"));
            db.SaveSnapshot(snapshot);
            var win=QAWindow(db);
            try
            {
                win.Width=1360;win.Height=720;Pump(300);
                var view=win.Home.Surface;
                var chart=view.Map;
                Case("M13 • 实时吸附、关闭动画、层级转场及尺寸稳定性",()=>
                {
                    chart.Bind(chart.Data,DiskBreakdown.Apps,false,null,"",true);
                    win.UpdateLayout();Pump(35);
                    var layer=chart.Layer;
                    var before=layer.Spots.Select(s=>s.Slot).ToArray();
                    Require(layer.Motion!=null && layer.Motion.Duration<.80);
                    Require(layer.Playing);
                    Require(layer.Children.OfType<SpaceTile>().Any(t=>t.Opacity<1 || !t.RenderTransform.Value.IsIdentity));
                    SpinUntil(()=>!layer.Playing,4000);
                    Require(layer.Children.OfType<SpaceTile>().All(t=>t.Opacity==1 && t.RenderTransform.Value.IsIdentity));
                    Require(before.SequenceEqual(layer.Spots.Select(s=>s.Slot)));
                    chart.Bind(chart.Data,DiskBreakdown.Apps,false,null,"",false);
                    Pump(80);
                    Require(!chart.Layer.Playing && chart.Layer.Children.OfType<SpaceTile>().All(t=>t.Opacity==1));
                    CheckMap(view,3);
                });
                Case("M15 • 透光、颜色保留、渐变和缓存",()=>
                {
                    foreach(string tint in new[]{"#485AD7","#8842B8","#17945B","#2285DE","#CA4330"})
                    {
                        var f=new Frost(null,MapPaint.Brush(tint).Color);
                        var surface=f.Surface(162,296,false);
                        Require(surface.IsFrozen && ReferenceEquals(surface,f.Surface(162,296,false)));
                        var raw=new byte[surface.PixelWidth*surface.PixelHeight*4];
                        surface.CopyPixels(raw,surface.PixelWidth*4,0);
                        int peak=0,amin=255,amax=0;
                        for(int i=0;i<raw.Length;i+=4)
                        {
                            int min=Math.Min(raw[i],Math.Min(raw[i+1],raw[i+2]));
                            int max=Math.Max(raw[i],Math.Max(raw[i+1],raw[i+2]));
                            peak=Math.Max(peak,max-min);
                            amin=Math.Min(amin,raw[i+3]);amax=Math.Max(amax,raw[i+3]);
                        }
                        Require(peak>=80 && amin>=150 && amax<255 && amax>amin);
                        Require(!ReferenceEquals(surface,f.Surface(162,296,true)));
                    }
                });
                if(!frames)return;
                // Render the production WPF controls, using their actual motion curve
                // with a deterministic clock so the video is independent of machine load.
                Case("M14 • 真实渲染的浅色、深色、拖动和返回过程",()=>
                {
                    const int fps=30;
                    int frame=0;
                    void Record(int n, Action<double> action=null)
                    {
                        byte[] still=null;
                        for(int i=0;i<n;i++)
                        {
                            action?.Invoke(i/(double)fps);
                            if(i==0 || action!=null)
                            {
                                win.UpdateLayout();
                                Pump(2);
                                var surface=new RenderTargetBitmap(1360,720,96,96,PixelFormats.Pbgra32);
                                surface.Render(win.Frame);
                                var png=new PngBitmapEncoder();
                                png.Frames.Add(BitmapFrame.Create(surface));
                                using var bytes=new MemoryStream();
                                png.Save(bytes);
                                still=bytes.ToArray();
                            }
                            File.WriteAllBytes(Path.Combine(Captures,"s"+frame.ToString("D4")+".png"),still);
                            frame++;
                        }
                    }
                    void Scene(string name)
                    {
                        view.Level=name;view.Render(false);Pump(125);
                        var layer=chart.Layer;
                        Record(23,t=>layer.Pose(t));
                        layer.Stop();
                        Record(24);
                    }
                    Scene("");
                    Scene(DiskBreakdown.Apps);
                    var tile=chart.Tiles[2];
                    var p=tile.TranslatePoint(new Point(tile.ActualWidth/2,tile.ActualHeight/2),view);
                    view.ShowLift(tile,p);
                    Record(18,t=>
                    {
                        var k=Math.Min(1,t/.56);
                        k=k*k*(3-2*k);
                        view.MoveGhost(p+(new Point(684,54)-p)*k);
                        view.HoverTarget(k>.88?view.DiskTabs.Children.OfType<MapButton>().Skip(1).FirstOrDefault():null);
                    });
                    Record(18);
                    view.ClearLift();
                    Record(10);
                    view.ToggleNight();Pump(80);
                    Scene(DiskBreakdown.Apps);
                    Scene("");
                    Record(18);
                    Console.WriteLine("frames="+frame+" size=1360x720 fps=30");
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
    }
}

