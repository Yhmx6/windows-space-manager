using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // Local, original QA artwork exercises the real thumbnail reader.
        // These images are never embedded in the application or user catalog.
        private static void AttachPreviewIcons(Snapshot data)
        {
            string folder = Dir("示例图标");
            string[] marks={
                "M12,2 L21,7 V17 L12,22 L3,17 V7 Z M3,7 L12,12 L21,7 M12,12 V22 M8,4.5 L16.8,9.5 V14",
                "M6,3 H15 L19,7 V20 Q19,21 18,21 H6 Q5,21 5,20 V4 Q5,3 6,3 Z M14,3 V8 H19 M8,12 H16 M8,16 H14",
                "M6,18 C0,17 2,9 6,10 C6,3 17,1 18,10 C24,10 23,18 18,18 M7,14 L12,20 L17,14",
                "M4,6 L10,12 L4,18 M12,18 H20", MapPaint.IconFor(AppPurpose.Net),
                "M4,18 L8,11 L12,17 L16,9 L20,18 Z M5,6 H19","M6,17 C2,17 1,10 6,10 C6,3 17,2 18,10 C24,11 23,17 18,17 M12,12 V21 M9,18 L12,21 L15,18",
                "M5,12 A7,7 0 1 0 19,12 A7,7 0 1 0 5,12 M5.6,10 C-7,18 8,20 19,13 C26,9 22,7 18,8 M17,2 V5 M15.5,3.5 H18.5",
                "M2,18 L7,6 L10,13 L14,3 L22,18 Z M5,21 H20 M17,12 L15,14 L13,10 L11,13",
                "M2,14 L8,6 L13,12 L17,8 L22,14 M3,17 Q7,14 12,17 T21,17 M5,20 Q9,18 13,20 T20,20",
                "M3,12 L12,3 L21,12 L12,21 Z M4,12 H10 L12,7 L14,13 L20,12",
                MapPaint.IconFor("音频"),MapPaint.IconFor("图像"),MapPaint.IconFor(AppPurpose.Games)
            };
            string[] palette={"#E37348","#307EC4","#188EAD","#2A4266","#076F89","#B94873","#2B78C1","#4640A1","#226893","#18796C","#A05337","#BE356D","#437DB3","#9068B6"};
            string[] light={"#FFBD74","#6FCDF5","#68D6DA","#6482B0","#6CD4DB","#FF8E88","#93C2F5","#9563ED","#6BE3ED","#68D6B5","#FAA751","#FD799D","#80DEF4","#BB8FE8"};
            int index=0;
            foreach (var item in data.Apps.Count>100?data.Apps.Skip(114).Take(14):data.Apps.Take(23))
            {
                int n=index++%14;
                if(data.Apps.Count<100)
                {
                    var motifs=new[]{0,12,10,2,6,7,1,3,5,8,11,3,1,4,9,11,1,6,12,7,1,0,10};
                    n=motifs[index-1];
                }
                string path=Path.Combine(folder,"art"+index+".png");
                var source=new DrawingVisual();
                using(var dc=source.RenderOpen())
                {
                    var rect=new Rect(3,3,90,90);
                    var clip=new RectangleGeometry(rect,21,21);
                    dc.PushClip(clip);
                    string[] deep={"#343CAD","#562587","#374758","#1754AB","#128451","#604680","#C83A28","#278291","#C66A23","#1263A8","#3D4656","#176198","#34333D","#5F6242"};
                    string[] pale={"#677EFF","#A774DB","#A4BDD4","#369DFF","#45D56F","#E3A04F","#FF8154","#50C8CE","#F6AB36","#369EEB","#888C9A","#40B4EB","#C4A664","#8DD174"};
                    var darker=index<=deep.Length && data.Apps.Count<100?deep[index-1]:palette[n];
                    var lighter=index<=pale.Length && data.Apps.Count<100?pale[index-1]:light[n];
                    dc.DrawRectangle(MapPaint.Fade(MapPaint.Brush(lighter),MapPaint.Brush(darker),75),null,rect);
                    dc.DrawEllipse(MapPaint.Brush("#4014214E"),null,new Point(77,95),81,55);
                    dc.DrawEllipse(MapPaint.Brush("#23FFFFFF"),null,new Point(34,-23),69,65);
                    MapPaint.Icon(dc,marks[n],48,48,70,Brushes.White,1.76);
                    dc.Pop();
                    dc.DrawGeometry(null,MapPaint.Outline(MapPaint.Brush("#C0FFFFFF"),2),clip);
                }
                var target=new RenderTargetBitmap(96,96,96,96,PixelFormats.Pbgra32);
                target.Render(source);
                var encoder=new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(target));
                using(var stream=File.Create(path)) encoder.Save(stream);
                item.IconPath=path;
            }
        }
    }
}

