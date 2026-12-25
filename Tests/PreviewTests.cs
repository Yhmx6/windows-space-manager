using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text;
using System.Threading.Tasks;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 自制的单页 PDF，ReportLab 绘制的蓝底、白字和圆形，不包含个人路径。
        private static byte[] PdfFixture()=>Convert.FromBase64String("JVBERi0xLjMKJZOMi54gUmVwb3J0TGFiIEdlbmVyYXRlZCBQREYgZG9jdW1lbnQgKG9wZW5zb3VyY2UpCjEgMCBvYmoKPDwKL0YxIDIgMCBSIC9GMiAzIDAgUgo+PgplbmRvYmoKMiAwIG9iago8PAovQmFzZUZvbnQgL0hlbHZldGljYSAvRW5jb2RpbmcgL1dpbkFuc2lFbmNvZGluZyAvTmFtZSAvRjEgL1N1YnR5cGUgL1R5cGUxIC9UeXBlIC9Gb250Cj4+CmVuZG9iagozIDAgb2JqCjw8Ci9CYXNlRm9udCAvSGVsdmV0aWNhLUJvbGQgL0VuY29kaW5nIC9XaW5BbnNpRW5jb2RpbmcgL05hbWUgL0YyIC9TdWJ0eXBlIC9UeXBlMSAvVHlwZSAvRm9udAo+PgplbmRvYmoKNCAwIG9iago8PAovQ29udGVudHMgOCAwIFIgL01lZGlhQm94IFsgMCAwIDMwMCA0MjAgXSAvUGFyZW50IDcgMCBSIC9SZXNvdXJjZXMgPDwKL0ZvbnQgMSAwIFIgL1Byb2NTZXQgWyAvUERGIC9UZXh0IC9JbWFnZUIgL0ltYWdlQyAvSW1hZ2VJIF0KPj4gL1JvdGF0ZSAwIC9UcmFucyA8PAoKPj4gCiAgL1R5cGUgL1BhZ2UKPj4KZW5kb2JqCjUgMCBvYmoKPDwKL1BhZ2VNb2RlIC9Vc2VOb25lIC9QYWdlcyA3IDAgUiAvVHlwZSAvQ2F0YWxvZwo+PgplbmRvYmoKNiAwIG9iago8PAovQXV0aG9yIChhbm9ueW1vdXMpIC9DcmVhdGlvbkRhdGUgKEQ6MjAwMDAxMDEwMDAwMDArMDAnMDAnKSAvQ3JlYXRvciAoYW5vbnltb3VzKSAvS2V5d29yZHMgKCkgL01vZERhdGUgKEQ6MjAwMDAxMDEwMDAwMDArMDAnMDAnKSAvUHJvZHVjZXIgKFJlcG9ydExhYiBQREYgTGlicmFyeSAtIFwob3BlbnNvdXJjZVwpKSAKICAvU3ViamVjdCAodW5zcGVjaWZpZWQpIC9UaXRsZSAodW50aXRsZWQpIC9UcmFwcGVkIC9GYWxzZQo+PgplbmRvYmoKNyAwIG9iago8PAovQ291bnQgMSAvS2lkcyBbIDQgMCBSIF0gL1R5cGUgL1BhZ2VzCj4+CmVuZG9iago4IDAgb2JqCjw8Ci9GaWx0ZXIgWyAvQVNDSUk4NURlY29kZSAvRmxhdGVEZWNvZGUgXSAvTGVuZ3RoIDI3NQo+PgpzdHJlYW0KR2FyVzRaIzdIRSNfcikjTUxURnU+UUFpSkRldG89WjR0OEZhOmhaTVYrVCRwcEUsOUxQQk5uTyo/PiEpVE9YJyZhJCEyNVJwaiE/WWVcT2xibU4zOENGTjEyYUotY0RZQCROLCo9V1RbI2hNa0I9Mzk0UF1HTTMyWm5uTjovLjlEZl1aYkZwVUJOUjdsIkh0aDU2LEpMb0dSPzM+Om8sQjc6VlRAR1ExS0NhKG5ORl91JE0tX1o6aldJXkIhKlxLbi8tPXRySV1LbFVibEkiUmJpXnBXXl1MKiUpMEInUDkvZE5sUjpvPjw6OG5cQ1csUHRVUUEmczIsRyNKIjY2cGxJK1RONjIpLGttK1lvOVFDfj5lbmRzdHJlYW0KZW5kb2JqCnhyZWYKMCA5CjAwMDAwMDAwMDAgNjU1MzUgZiAKMDAwMDAwMDA2MSAwMDAwMCBuIAowMDAwMDAwMTAyIDAwMDAwIG4gCjAwMDAwMDAyMDkgMDAwMDAgbiAKMDAwMDAwMDMyMSAwMDAwMCBuIAowMDAwMDAwNTE0IDAwMDAwIG4gCjAwMDAwMDA1ODIgMDAwMDAgbiAKMDAwMDAwMDg0MyAwMDAwMCBuIAowMDAwMDAwOTAyIDAwMDAwIG4gCnRyYWlsZXIKPDwKL0lEIApbPDFjMTc4MTk4ZmJkZmE1MWIyNTk5NWQ4OWQ0MTAyMDQzPjwxYzE3ODE5OGZiZGZhNTFiMjU5OTVkODlkNDEwMjA0Mz5dCiUgUmVwb3J0TGFiIGdlbmVyYXRlZCBQREYgZG9jdW1lbnQgLS0gZGlnZXN0IChvcGVuc291cmNlKQoKL0luZm8gNiAwIFIKL1Jvb3QgNSAwIFIKL1NpemUgOQo+PgpzdGFydHhyZWYKMTI2NwolJUVPRgo=");
        private static byte[] TestImage(BitmapEncoder encoder,int width=960,int height=540,int theme=0)
        {
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())
            {
                string[] colors={"#4464A6","#076F69","#94556D","#A96538","#504DA0","#245470"};
                string[] light={"#FFCE94","#F5DCB1","#FCC3A9","#FFDE8A","#D3C6FC","#7ACBC4"};
                var dark=MapPaint.Brush(colors[theme%6]);
                var pale=MapPaint.Brush(light[theme%6]);
                dc.PushTransform(new ScaleTransform(width/960d,height/540d));
                dc.DrawRectangle(MapPaint.Fade(dark,pale,90),null,new Rect(0,0,960,540));
                dc.DrawEllipse(MapPaint.Brush("#FFF2CD"),null,new Point(235+theme%3*200,175),64,64);
                dc.DrawGeometry(MapPaint.Mix(dark,.42),null,Geometry.Parse("M0,450 L0,275 130,217 320,303 532,176 700,285 960,190 960,540 0,540 Z"));
                dc.DrawGeometry(MapPaint.Mix(dark,.74),null,Geometry.Parse("M0,390 L0,188 140,315 270,245 450,345 790,234 960,340 960,540 0,540 Z"));
                dc.DrawRectangle(MapPaint.Fade(dark,MapPaint.Brush("#182F47"),90),null,new Rect(0,380,960,160));
                dc.DrawGeometry(MapPaint.Brush("#FFF5E6"),null,Geometry.Parse("M562,349 L562,418 524,418 Z M568,367 L593,418 H568 Z M518,424 H599 L582,433 H536 Z"));
                dc.Pop();
            }
            var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bmp.Render(visual);
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var memory=new MemoryStream();encoder.Save(memory);return memory.ToArray();
        }
        private static byte[] CoverOnly(byte[] cover)
        {
            var frame=new List<byte>{0};frame.AddRange(Encoding.ASCII.GetBytes("image/png"));frame.AddRange(new byte[]{0,3,0});frame.AddRange(cover);
            byte[] Big(int n)=>BitConverter.GetBytes(n).Reverse().ToArray();
            int length=10+frame.Count;
            var tag=new List<byte>{73,68,51,3,0,0,(byte)(length>>21),(byte)(length>>14&127),(byte)(length>>7&127),(byte)(length&127)};
            tag.AddRange(Encoding.ASCII.GetBytes("APIC"));tag.AddRange(Big(frame.Count));tag.AddRange(new byte[2]);tag.AddRange(frame);
            return tag.ToArray(); // 仅封面标记，没有音轨。
        }
        private static byte[] FlacPicture(byte[] image)
        {
            byte[] Big(int n)=>BitConverter.GetBytes(n).Reverse().ToArray();
            var picture=new List<byte>(Big(3));picture.AddRange(Big(9));
            picture.AddRange(Encoding.ASCII.GetBytes("image/png"));
            picture.AddRange(Big(0));picture.AddRange(Big(960));picture.AddRange(Big(540));
            picture.AddRange(Big(24));picture.AddRange(Big(0));picture.AddRange(Big(image.Length));
            picture.AddRange(image);
            var header=new List<byte>(Encoding.ASCII.GetBytes("fLaC")){0x86};
            header.AddRange(Big(picture.Count).Skip(1));header.AddRange(picture);
            return header.ToArray();
        }
        private static void PreviewTests()
        {
            var app=IsolatedApp();
            try
            {
                string root=Dir("本机预览");
                var project=MakeFolder(root,"海边旅行");
                Blob(project,"片段.fcpxml",4096);MakeFolder(project,"素材");
                var png=TestImage(new PngBitmapEncoder());
                File.WriteAllBytes(Path.Combine(project,"cover.png"),png);
                var cabinet=MakeFolder(root,"相册");
                string Save(string name,byte[] bytes){string p=Path.Combine(cabinet,name);File.WriteAllBytes(p,bytes);return p;}
                string photo=Save("向晚.png",png);
                Save("晚霞.jpg",TestImage(new JpegBitmapEncoder(),1100,600,2));
                Save("山谷.bmp",TestImage(new BmpBitmapEncoder(),640,480,3));
                Save("青山.tif",TestImage(new TiffBitmapEncoder(),512,600,1));
                Save("帆船.gif",TestImage(new GifBitmapEncoder(),400,300));
                Save("文档.pdf",PdfFixture());
                Save("内嵌封面.mp3",CoverOnly(png));
                Save("内嵌封面.flac",FlacPicture(png));
                using(var zip=new ZipArchive(File.Create(Path.Combine(cabinet,"简报.pptx")),ZipArchiveMode.Create))
                using(var part=zip.CreateEntry("docProps/thumbnail.png").Open())part.Write(png,0,png.Length);
                Save("损坏.jpg",new byte[52]);
                Save("伪装.png",Encoding.UTF8.GetBytes("<a href='https://invalid.test'/>"));
                Blob(cabinet,"无预览.docx",3200);
                var video=Environment.GetEnvironmentVariable("WSM_VIDEO_SAMPLE");
                bool include=!string.IsNullOrEmpty(video) && File.Exists(video) && Path.GetFileName(video)=="PreviewTest.mp4";
                if(include)File.Copy(video,Path.Combine(cabinet,"片段.mp4"));
                var v=Ntfs.VolumeAt(root);
                using var db=new Store(Dir("图片库"));
                var idx=new FileIndex(db);var prefs=db.Preferences();
                var snapshot=idx.Update(new Snapshot{Volumes={v}},v.Id,prefs,default,full:true,testRoot:root);
                Volume Current()=>snapshot.Drive(v.Id);
                CatalogEntry Item(string name)=>idx.AtPath(Current(),Path.Combine(cabinet,name));
                BitmapSource Fetch(CatalogEntry e,int n=352)
                {
                    var op=ContentPreview.Get(e,n);Require(op.Wait(12000),"缩略图超时 "+e.Name);
                    return op.Result as BitmapSource;
                }
                Case("P01 • 图片、Office 内嵌封面、PDF 首页和 ID3 封面实读；尺寸受限且可跨线程呈现",()=>{
                    var tests=new List<string>{"向晚.png","晚霞.jpg","山谷.bmp","青山.tif","帆船.gif","内嵌封面.mp3","内嵌封面.flac","简报.pptx","文档.pdf"};
                    if(include)tests.Add("片段.mp4");
                    int ok=0;
                    foreach(string name in tests)
                    {
                        var entry=Item(name);var bmp=Fetch(entry);
                        bool success=bmp!=null && bmp.IsFrozen && bmp.PixelWidth<=352 && bmp.PixelHeight<=352;
                        Console.WriteLine("PREVIEW "+name+" "+(success?bmp.PixelWidth+" x "+bmp.PixelHeight:"未解码"));
                        if(success)ok++;
                        else
                        {
                            try{LocalDecoder.Decode(entry,352);}catch(Exception ex){Console.WriteLine(ex);}
                        }
                    }
                    Console.WriteLine("PREVIEW_OK "+ok+"/"+tests.Count);
                    Eq(ok,tests.Count);
                });
                Case("P02 • 损坏文件、伪装、占位、离线和旧路径替换均不冒用图片",()=>{
                    foreach(var f in new[]{"损坏.jpg","伪装.png","无预览.docx"})Require(Fetch(Item(f))==null);
                    var entry=Item("向晚.png");
                    entry.Flags|=Ntfs.Offline;Require(Fetch(entry)==null);
                    entry=Item("向晚.png");entry.Offline=true;Require(Fetch(entry)==null);
                    entry=Item("向晚.png");entry.Path=@"\\server\禁止读取\向晚.png";Require(Fetch(entry)==null);
                    entry=Item("向晚.png");var old=Fetch(entry);
                    File.Move(photo,photo+".old");Save("向晚.png",TestImage(new PngBitmapEncoder(),320,560,3));
                    Require(!entry.MatchesCurrent());ContentPreview.Expire(new[]{cabinet},false);Require(Fetch(entry)==null);
                    snapshot=idx.Update(snapshot,v.Id,prefs,default,changed:new[]{cabinet},testRoot:root);
                    var updated=Item("向晚.png");var fresh=Fetch(updated);
                    Require(updated.Identity!=entry.Identity && fresh.PixelHeight>fresh.PixelWidth && !ReferenceEquals(old,fresh));
                });
                Case("P03 • 剪辑工程仅选择同一项目封面，不把素材或软件标识当成作品",()=>{
                    var leaves=new DriveData(Current(),snapshot,prefs).Group(Kind.Project).Items;
                    idx.LoadPosters(leaves,snapshot,v.Id,default);
                    var part=(StoragePart)leaves.Single().Source;
                    Eq(part.Poster.Name,"cover.png");Require(Fetch(part.Poster)!=null);
                    var tile=new SpaceTile(SpaceNode.One(leaves[0]),Desk.Focus,false,false);
                    SpinUntil(()=>tile.HasArtwork,3000);Require(tile.HasArtwork);
                    Require(Current().Breakdown.All(x=>x.Poster==null && x.Entry==null));
                });
                Case("P05 • 改写同一实体后刷新图片版本，只使对应文件夹的图像失效",()=>{
                    var original=Item("晚霞.jpg");var before=Fetch(original);
                    var outside=Fetch(Item("青山.tif"));ContentPreview.Expire(new[]{project},false);
                    Require(ReferenceEquals(outside,Fetch(Item("青山.tif"))));
                    System.Threading.Thread.Sleep(20);
                    Save("晚霞.jpg",TestImage(new JpegBitmapEncoder(),1050,560,4));
                    ContentPreview.Expire(new[]{cabinet},false);Require(Fetch(original)==null);
                    snapshot=idx.Update(snapshot,v.Id,prefs,default,changed:new[]{cabinet},testRoot:root);
                    var now=Item("晚霞.jpg");Eq(now.Key,original.Key);Require(original.Changed!=now.Changed);
                    var after=Fetch(now);Require(after!=null && !ReferenceEquals(before,after) && after.PixelHeight!=before.PixelHeight);
                });
                Case("P04 • 尺寸分档、缓存复用、快速滚动改绑与高缩放队列上限",()=>{
                    var entry=Item("晚霞.jpg");
                    var small=Fetch(entry,160);var large=Fetch(entry,640);
                    Eq(small.PixelWidth,160);Eq(large.PixelWidth,640);Require(ReferenceEquals(small,Fetch(entry,160)));
                    Eq(ContentPreview.Pixels(185,2),640);
                    var requests=new List<Task<ImageSource>>();
                    for(int i=0;i<240;i++)
                    {
                        var e=Item("晚霞.jpg");e.Key+="-invalid"+i;
                        requests.Add(ContentPreview.Get(e,352));Require(ContentPreview.Pending<=96);
                    }
                    Require(Task.WaitAll(requests.ToArray(),12000));
                    Require(requests.All(x=>x.Result==null) && ContentPreview.Used<=ContentPreview.Limit);
                    var visual=new FileThumb{Width=36,Height=36};
                    var win=new Window{Content=visual,ShowInTaskbar=false,ShowActivated=false,Left=-12000,Top=-12000,Width=140,Height=100};
                    win.Show();
                    try
                    {
                        visual.DataContext=new FileRow{Preview=entry};
                        SpinUntil(()=>visual.Ready,2000);Require(visual.Ready);
                        visual.DataContext=new FileRow{Preview=Item("山谷.bmp")};visual.DataContext=new FileRow{};
                        Pump(200);Require(!visual.Ready);
                        visual.DataContext=new FileRow{Preview=entry};
                        SpinUntil(()=>visual.Ready,2000);Require(visual.Ready);
                    }
                    finally{win.Close();}
                });
            }
            finally{ContentPreview.Reset();app.Shutdown();}
        }
    }
}
