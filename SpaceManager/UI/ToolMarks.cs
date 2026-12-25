using System;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;

namespace SpaceManager
{
    internal static class ToolMarks
    {
        // 标识来自已核实的专属目录规则。不按任意软件名称或用户文件名猜测品牌。
        internal static string Key(string owner,string title) => (owner,title) switch
        {
            ("local-app:pnpm","pnpm")=>"pnpm",
            ("local-app:Puppeteer","Puppeteer")=>"puppeteer",
            ("local-app:Hugging Face","Hugging Face")=>"huggingface",
            (LocalClassifier.ManagerId,"Windows 空间管理器")=>"manager",
            _=>""
        };
        internal static BitmapSource Render(string owner,string title,int size)
        {
            string key=Key(owner,title);
            if(key=="")return null;
            if(key=="manager")
            {
                var resource=Application.GetResourceStream(new Uri("pack://application:,,,/SpaceManager;component/Assets/Mark.png"));
                if(resource==null)return null;
                using var source=resource.Stream;
                var bitmap=BitmapFrame.Create(source,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
                bitmap.Freeze();return bitmap;
            }
            // 只处理随程序编译的三份固定资源中的纯色路径。没有外部 SVG 输入、脚本或外部引用。
            using var input=typeof(ToolMarks).Assembly.GetManifestResourceStream("SpaceManager.Marks."+key+".svg");
            if(input==null)return null;
            using var xml=XmlReader.Create(input,new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=32768});
            size=Math.Max(64,Math.Min(192,size));
            var visual=new DrawingVisual();
            using(var dc=visual.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(size/128d,size/128d));
                int paths=0;
                while(xml.Read())
                {
                    if(xml.NodeType!=XmlNodeType.Element)continue;
                    if(xml.Depth==0 && xml.LocalName=="svg" && xml.GetAttribute("viewBox")=="0 0 128 128")continue;
                    if(xml.LocalName!="path" || xml.Depth!=1 || ++paths>128)return null;
                    var fill=xml.GetAttribute("fill")??"#000";
                    if(!fill.StartsWith("#",StringComparison.Ordinal))return null;
                    var color=(Color)ColorConverter.ConvertFromString(fill);
                    var shape=Geometry.Parse((xml.GetAttribute("fill-rule")=="evenodd"?"F0 ":"F1 ")+xml.GetAttribute("d"));
                    dc.DrawGeometry(new SolidColorBrush(color),null,shape);
                }
                if(paths==0)return null;
                dc.Pop();
            }
            var image=new RenderTargetBitmap(size,size,96,96,PixelFormats.Pbgra32);
            image.Render(visual);image.Freeze();return image;
        }

        // 只比较本次图标核对中已解码的像素。相同图像不能证明程序相同。
        internal static string Fingerprint(ImageSource image)
        {
            if(image is not BitmapSource bitmap || bitmap.PixelWidth<=0 || bitmap.PixelHeight<=0 ||
                bitmap.PixelWidth>512 || bitmap.PixelHeight>512)return "";
            try
            {
                var converted=new FormatConvertedBitmap(bitmap,PixelFormats.Pbgra32,null,0);
                int stride=converted.PixelWidth*4;
                var pixels=new byte[stride*converted.PixelHeight];
                converted.CopyPixels(pixels,stride,0);
                using var sha=SHA256.Create();
                return stride+"-"+Convert.ToBase64String(sha.ComputeHash(pixels));
            }
            catch(Exception ex)when(ex is InvalidOperationException or NotSupportedException or ArgumentException){return "";}
        }
    }
}
