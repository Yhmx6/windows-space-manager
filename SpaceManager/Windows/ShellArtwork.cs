using System;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager
{
    // 只在专用 STA 图标线程解析本机系统外壳的 AppsFolder。不打开快捷方式，不执行谓词。
    internal static class ShellArtwork
    {
        [StructLayout(LayoutKind.Sequential)] private struct IconSize { internal int Width,Height; }
        [ComImport,Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IImageFactory
        {
            [PreserveSig] int GetImage(IconSize size,uint flags,out IntPtr bitmap);
        }
        [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IImageFactory factory);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        private static readonly Dictionary<string,List<(string Id,string Label)>> packages=new Dictionary<string,List<(string,string)>>(Info.CI);
        private static DateTime refreshed;
        private static object Read(object item,string name,params object[] args)=>item.GetType().InvokeMember(name,
            BindingFlags.GetProperty|BindingFlags.InvokeMethod|BindingFlags.Public|BindingFlags.Instance,null,item,args);
        private static void Release(object item)
        {
            if(item!=null && Marshal.IsComObject(item))Marshal.ReleaseComObject(item);
        }
        internal static bool IsId(string id)
        {
            if(string.IsNullOrEmpty(id) || id.Length>250)return false;
            int at=id.IndexOf('!');
            return at>0 && at<id.Length-1 && id.LastIndexOf('!')==at &&
                   id.All(c=>char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '!');
        }
        internal static void Refresh() => refreshed=default;
        private static void LoadPackages()
        {
            if(DateTime.UtcNow-refreshed<TimeSpan.FromMinutes(10))return;
            refreshed=DateTime.UtcNow;
            packages.Clear();
            object shell=null,folder=null,items=null;
            try
            {
                var type=Type.GetTypeFromProgID("Shell.Application");
                if(type==null)return;
                shell=Activator.CreateInstance(type);
                folder=Read(shell,"NameSpace","shell:AppsFolder");
                if(folder==null)return;
                items=Read(folder,"Items");
                int count=Math.Min(10000,Convert.ToInt32(Read(items,"Count")));
                for(int i=0;i<count;i++)
                {
                    object record=null;
                    try
                    {
                        record=Read(items,"Item",i);string id=Read(record,"Path") as string;
                        if(!IsId(id))continue;
                        string family=id.Substring(0,id.IndexOf('!'));
                        if(!packages.TryGetValue(family,out var found))packages[family]=found=new List<(string,string)>();
                        found.Add((id,Read(record,"Name") as string??""));
                    }
                    catch(Exception){ }
                    finally{Release(record);}
                }
            }
            finally{Release(items);Release(folder);Release(shell);}
        }
        internal static ImageSource Get(string family,string title)
        {
            if(string.IsNullOrEmpty(family) || !IsId(family+"!App"))return null;
            IImageFactory factory=null;
            IntPtr handle=IntPtr.Zero;
            try
            {
                LoadPackages();
                if(!packages.TryGetValue(family,out var list))return null;
                var matches=list.Count==1?list:list.Where(x=>Kind.Is(x.Label,title)).Take(2).ToList();
                if(matches.Count!=1)return null;
                string id=matches[0].Id;
                if(!IsId(id))return null;
                var guid=typeof(IImageFactory).GUID;
                int hr=SHCreateItemFromParsingName(@"shell:AppsFolder\"+id,IntPtr.Zero,ref guid,out factory);
                if(hr<0 || factory==null)return null;
                // SIIGBF_ICONONLY，绝不生成文档预览。
                hr=factory.GetImage(new IconSize{Width=96,Height=96},4,out handle);
                if(hr<0 || handle==IntPtr.Zero)return null;
                var bmp=Imaging.CreateBitmapSourceFromHBitmap(handle,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();return bmp;
            }
            catch(Exception){return null;}
            finally{if(handle!=IntPtr.Zero)DeleteObject(handle);Release(factory);}
        }
        internal static BitmapSource VideoFrame(string path,int pixels)
        {
            IImageFactory factory=null;
            IntPtr handle=IntPtr.Zero;
            try
            {
                var iid=typeof(IImageFactory).GUID;
                if(SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out factory)<0 || factory==null)return null;
                const uint ThumbnailOnly=0x8;
                if(factory.GetImage(new IconSize{Width=pixels,Height=pixels},ThumbnailOnly,out handle)<0 ||
                    handle==IntPtr.Zero)return null;
                var frame=Imaging.CreateBitmapSourceFromHBitmap(handle,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
                return LocalDecoder.Freeze(frame,pixels);
            }
            finally{if(handle!=IntPtr.Zero)DeleteObject(handle);Release(factory);}
        }
        internal static IEnumerable<string> Variants(string path)
        {
            if(!Ntfs.IsDrivePath(path) || !path.EndsWith(".png",StringComparison.OrdinalIgnoreCase))yield break;
            string directory=Path.GetDirectoryName(path);
            if(!Ntfs.SafeParents(directory,out _))yield break;
            string stem=Path.GetFileNameWithoutExtension(path).Split('.')[0];
            if(stem.Length<3)yield break;
            foreach(string suffix in new[]{".targetsize-96_altform-unplated",".targetsize-96",".scale-200",".scale-150",".scale-125",".scale-100",".scale-400"})
                yield return Ntfs.Combine(directory,stem+suffix+".png");
        }
    }
}
