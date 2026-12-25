using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Storage.Streams;

namespace SpaceManager
{
    internal static class LocalDecoder
    {
        private const int MiB=1024*1024;
        private static readonly HashSet<string> Photos=Types("PNG JPG JPEG JFIF BMP TIFF TIF GIF WEBP HEIC HEIF AVIF ICO");
        private static readonly HashSet<string> Videos=Types("MP4 MOV MKV AVI M4V MTS M2TS WEBM WMV MPG MPEG");
        private static readonly HashSet<string> Albums=Types("MP3 FLAC");
        private static readonly HashSet<string> Packages=Types("DOCX PPTX XLSX ODT ODP ODS");
        private static HashSet<string> Types(string text)=>new HashSet<string>(text.Split(' '),Info.CI);
        internal static bool Supports(string ext)=>Photos.Contains(ext) || Videos.Contains(ext) ||
            Albums.Contains(ext) || Packages.Contains(ext) || ext=="PDF";
        internal static string Label(string type)=>Photos.Contains(type)?"本机图片":Videos.Contains(type)?"视频缩略图":
            Albums.Contains(type)?"内嵌封面":Packages.Contains(type)?"内嵌文档预览":type=="PDF"?"PDF 首页":"类型图标";

        internal static BitmapSource Decode(CatalogEntry entry,int pixels)
        {
            string path=entry.Path;
            if(entry.Folder || entry.Offline || !Supports(entry.Type) || !Ntfs.SafeParents(path,out _) ||
                Ntfs.VolumeAt(path).Id!=entry.Volume || !Ntfs.Same(path,Ntfs.Normalize(path)))return null;
            using var handle=Ntfs.Open(path,Ntfs.ReadData|Ntfs.ReadAttributes,Ntfs.ShareRead);
            var stamp=Ntfs.Fact(handle,path);
            if(stamp.Folder || stamp.TagKey!=entry.Key || stamp.Changed!=entry.Changed || stamp.Size!=entry.Logical ||
                (stamp.Flags&Ntfs.Encrypted)!=0 || !Ntfs.Same(Ntfs.FinalName(handle),path))return null;
            using var file=new FileStream(handle,FileAccess.Read);
            string type=entry.Type;
            if(Photos.Contains(type) && file.Length<=64L*MiB)return Picture(file,pixels);
            if(Albums.Contains(type))return Album(file,type,pixels);
            if(Packages.Contains(type) && file.Length<=24L*MiB)return Package(file,pixels);
            if(type=="PDF" && file.Length<32L*MiB)
            {
                // WinRT 可能在渲染完成后暂时持有输入流。先复制受限数据，释放文件句柄。
                using var copy=new MemoryStream((int)file.Length);
                file.CopyTo(copy);file.Dispose();copy.Position=0;
                return Pdf(copy,pixels);
            }
            if(Videos.Contains(type))return ShellArtwork.VideoFrame(path,pixels);
            return null;
        }

        internal static BitmapSource Picture(Stream data,int pixels)
        {
            if(!data.CanSeek || data.Length<12 || data.Length>64*MiB)return null;
            var head=new BinaryReader(data,Encoding.ASCII,true).ReadBytes(12);
            if(head.Length!=12)return null;
            string type=Encoding.ASCII.GetString(head);
            bool header=(head[0]==0xFF && head[1]==0xD8 && head[2]==0xFF) ||
                (head[0]==137 && type.Substring(1,3)=="PNG") || type.StartsWith("GIF8",StringComparison.Ordinal) ||
                type.StartsWith("BM",StringComparison.Ordinal) || type.StartsWith("II",StringComparison.Ordinal) ||
                type.StartsWith("MM",StringComparison.Ordinal) || type.Substring(8,4)=="WEBP" ||
                type.Substring(4,4)=="ftyp" || head[0]==0 && head[1]==0 && head[2]==1 && head[3]==0;
            if(!header)return null;
            data.Position=0;
            var frame=BitmapFrame.Create(data,BitmapCreateOptions.DelayCreation|BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.None);
            int w=frame.PixelWidth,h=frame.PixelHeight;
            if(w<1 || h<1 || w>24576 || h>24576 || (long)w*h>96000000L)return null;
            int orientation=1;
            try
            {
                if(frame.Metadata is BitmapMetadata meta)
                {
                    object tag=meta.GetQuery("/app1/ifd/{ushort=274}") ?? meta.GetQuery("/ifd/{ushort=274}");
                    if(tag is ushort n)orientation=n;
                }
            }
            catch(Exception){ /* 缺少旋转标记时按原始方向显示。 */ }
            data.Position=0;
            var image=new BitmapImage();
            image.BeginInit();
            image.CreateOptions=BitmapCreateOptions.IgnoreColorProfile;
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.StreamSource=data;
            if(w>=h)image.DecodePixelWidth=Math.Min(w,pixels);else image.DecodePixelHeight=Math.Min(h,pixels);
            image.Rotation=orientation switch{3 or 4=>Rotation.Rotate180,5 or 6=>Rotation.Rotate90,
                7 or 8=>Rotation.Rotate270,_=>Rotation.Rotate0};
            image.EndInit();
            BitmapSource view=image;
            if(orientation is 2 or 4 or 5 or 7)view=new TransformedBitmap(view,new ScaleTransform(-1,1));
            return Freeze(view,pixels);
        }
        internal static BitmapSource Freeze(BitmapSource image,int pixels)
        {
            if(image==null || image.PixelWidth<=0 || image.PixelHeight<=0 ||
                image.PixelWidth>4096 || image.PixelHeight>4096)return null;
            double ratio=pixels/(double)Math.Max(image.PixelWidth,image.PixelHeight);
            if(ratio<1)image=new TransformedBitmap(image,new ScaleTransform(ratio,ratio));
            var src=new FormatConvertedBitmap(image,PixelFormats.Pbgra32,null,0);
            int w=src.PixelWidth,h=src.PixelHeight;
            var block=new byte[checked(w*h*4)];
            src.CopyPixels(block,w*4,0);
            var result=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,block,w*4);
            result.Freeze();
            return result;
        }
        private static BitmapSource Package(Stream data,int size)
        {
            using var archive=new ZipArchive(data,ZipArchiveMode.Read,true);
            if(archive.Entries.Count>4096)return null;
            var allowed=new[]{"docProps/thumbnail.jpeg","docProps/thumbnail.jpg","docProps/thumbnail.png","Thumbnails/thumbnail.png"};
            var item=archive.Entries.FirstOrDefault(x=>allowed.Contains(x.FullName,Info.CI));
            if(item==null || item.Length<12 || item.Length>6*MiB || item.CompressedLength==0)return null;
            using var input=item.Open();
            using var output=new MemoryStream((int)item.Length);
            var buf=new byte[8192];int count;
            while((count=input.Read(buf,0,buf.Length))>0)
            {
                if(output.Length+count>item.Length)return null;
                output.Write(buf,0,count);
            }
            if(output.Length!=item.Length)return null;
            output.Position=0;
            return Picture(output,size);
        }
        private static BitmapSource Pdf(Stream file,int pixels)
        {
            byte[] sig=new byte[5];
            if(file.Read(sig,0,5)!=5 || Encoding.ASCII.GetString(sig)!="%PDF-")return null;
            file.Position=0;
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var source=file.AsRandomAccessStream();
            var doc=PdfDocument.LoadFromStreamAsync(source).AsTask(deadline.Token).GetAwaiter().GetResult();
            if(doc.PageCount==0 || doc.IsPasswordProtected)return null;
            using var first=doc.GetPage(0);
            if(first.Size.Width<=0 || first.Size.Height<=0)return null;
            var options=new PdfPageRenderOptions();
            if(first.Size.Width>=first.Size.Height)options.DestinationWidth=(uint)pixels;
            else options.DestinationHeight=(uint)pixels;
            using var output=new InMemoryRandomAccessStream();
            first.RenderToStreamAsync(output,options).AsTask(deadline.Token).GetAwaiter().GetResult();
            if(output.Size>8*MiB)return null;
            output.Seek(0);
            using var stream=output.AsStreamForRead();
            return Picture(stream,pixels);
        }

        private static int Number(byte[] a,int at,int width,bool sync=false)
        {
            int n=0;
            for(int i=0;i<width;i++)
            {
                if(sync && a[at+i]>=128)throw new InvalidDataException();
                n=checked(n*(sync?128:256)+a[at+i]);
            }
            return n;
        }
        // 仅读取 ID3v2.3/2.4 APIC 或 FLAC PICTURE 的封面数据，不访问 URL，不解码音轨。
        private static BitmapSource Album(Stream file,string type,int pixels)
        {
            using var reader=new BinaryReader(file,Encoding.ASCII,true);
            if(type=="MP3")
            {
                byte[] h=reader.ReadBytes(10);
                if(h.Length!=10 || Encoding.ASCII.GetString(h,0,3)!="ID3" || h[3] is not (3 or 4) || (h[5]&0xC0)!=0)return null;
                int length=Number(h,6,4,true);
                if(length>8*MiB || file.Length<length+10)return null;
                while(file.Position+10<=length+10)
                {
                    var frame=reader.ReadBytes(10);
                    int len=Number(frame,4,4,h[3]==4);
                    if(len<1 || len>length+10-file.Position)return null;
                    if(Encoding.ASCII.GetString(frame,0,4)!="APIC" || frame[9]!=0){file.Position+=len;continue;}
                    var data=reader.ReadBytes(len);
                    if(len<10 || data[0]>3)continue;
                    int end=Array.IndexOf(data,(byte)0,1);
                    if(end<1 || end+3>=len || data[end+1] is not (0 or 3))continue;
                    string mime=Encoding.ASCII.GetString(data,1,end-1);
                    if(mime!="image/jpeg" && mime!="image/png" && mime!="image/jpg")continue;
                    int step=data[0] is 1 or 2?2:1,p=end+2;
                    while(p+step<=len && (data[p]!=0 || step==2 && data[p+1]!=0))p+=step;
                    p+=step;
                    if(p>=len)continue;
                    using var cover=new MemoryStream(data,p,len-p,false);
                    return Picture(cover,pixels);
                }
            }
            else if(Encoding.ASCII.GetString(reader.ReadBytes(4))=="fLaC")
            {
                for(int n=0;n<128 && file.Position+4<file.Length && file.Position<12*MiB;n++)
                {
                    var h=reader.ReadBytes(4);
                    int length=Number(h,1,3);
                    if(file.Position+length>file.Length)return null;
                    if((h[0]&127)==6 && length>=32 && length<=8*MiB)
                    {
                        var block=reader.ReadBytes(length);
                        if(Number(block,0,4) is 0 or 3)
                        {
                            int p=checked(8+Number(block,4,4));
                            if(p>length-24)return null;
                            p=checked(p+20+Number(block,p,4));
                            if(p>length-4)return null;
                            int count=Number(block,p,4);
                            if(count>length-p-4)return null;
                            using var cover=new MemoryStream(block,p+4,count,false);
                            return Picture(cover,pixels);
                        }
                    }
                    else file.Position+=length;
                    if((h[0]&128)!=0)break;
                }
            }
            return null;
        }
    }
}
