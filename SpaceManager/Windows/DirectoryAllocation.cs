using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    // 只用目录属性解释单独打开失败的文件。目录项没有硬链接计数，
    // 不能作为主索引、预览来源、程序识别或文件操作的依据。
    internal sealed class DirectoryAllocation
    {
        internal string Identity,Key,Label;
        internal long Bytes,Changed;
        internal const int Header=88, Capacity=64*1024;
        private const int Restart=20, Continue=19, End=18;
        [DllImport("kernel32.dll",SetLastError=true,ExactSpelling=true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int infoClass,
            IntPtr data,uint bytes);

        internal static string Group(string name,bool atRoot,uint flags)
        {
            if(atRoot && (flags&Ntfs.SystemAttr)!=0)
            {
                if(Kind.Is(name,"pagefile.sys"))return "分页文件";
                if(Kind.Is(name,"swapfile.sys"))return "交换文件";
                if(Kind.Is(name,"hiberfil.sys"))return "休眠文件";
            }
            return "其他受限文件";
        }
        internal static void Decode(IntPtr buffer,int length,ulong volume,bool atRoot,HashSet<string> requested,
            IDictionary<string,DirectoryAllocation> found)
        {
            // FILE_ID_EXTD_DIR_INFO，文件名为定长 UTF-16 字节串，最后一项偏移为零。
            int pos=0;
            for(;;)
            {
                if(length>Capacity || pos<0 || pos>length-Header)throw new InvalidDataException("目录记录不完整");
                int next=Marshal.ReadInt32(buffer,pos),size=Marshal.ReadInt32(buffer,pos+60);
                if(next!=0 && (next<Header || (next&7)!=0 || next>length-pos-Header) ||
                    size<2 || (size&1)!=0 || size>510 || size>(next==0?length-pos:next)-Header)
                    throw new InvalidDataException("目录记录长度异常");
                uint flags=unchecked((uint)Marshal.ReadInt32(buffer,pos+56));
                if(!Ntfs.Indirect(flags) && (flags&(Ntfs.DirectoryFlag|Ntfs.Encrypted|Ntfs.Compressed|Ntfs.Sparse))==0 &&
                    Marshal.ReadInt32(buffer,pos+68)==0)
                {
                    string name=Marshal.PtrToStringUni(IntPtr.Add(buffer,pos+Header),size/2);
                    if(requested.Contains(name))
                    {
                        long created=Marshal.ReadInt64(buffer,pos+8),changed=Marshal.ReadInt64(buffer,pos+32);
                        long amount=Marshal.ReadInt64(buffer,pos+48),logical=Marshal.ReadInt64(buffer,pos+40);
                        ulong lo=unchecked((ulong)Marshal.ReadInt64(buffer,pos+72)),hi=unchecked((ulong)Marshal.ReadInt64(buffer,pos+80));
                        if((lo!=0 || hi!=0) && created>0 && changed>0 && amount>=0 && logical>=0)
                        {
                            var id=new FileKey(volume,lo,hi);
                            if(found.ContainsKey(name))throw new InvalidDataException("目录存在重名记录");
                            found.Add(name,new DirectoryAllocation{Identity=id.ToString(),Key=id+"-"+created.ToString("X16"),
                                Bytes=amount,Changed=changed,Label=Group(name,atRoot,flags)});
                        }
                    }
                }
                if(next==0)return;
                pos+=next;
            }
        }
        internal static List<DirectoryAllocation> Read(string parent,string expected,HashSet<string> requested,
            bool atRoot,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(requested.Count<1 || !Ntfs.IsDrivePath(parent) || !Ntfs.Same(Ntfs.Normalize(parent),parent) ||
               !Ntfs.SafeParents(parent,out _))throw new IOException("目录不可核实。");
            // FILE_LIST_DIRECTORY 仅申请列出已能访问的父目录。不更改权限，不读取目标文件正文。
            using var handle=Ntfs.Open(parent,Ntfs.ReadAttributes|1);
            var folder=Ntfs.Fact(handle,parent);
            if(!folder.Folder || folder.TagKey!=expected || !Ntfs.Same(Ntfs.FinalName(handle),parent))
                throw new IOException("目录身份有变化。");
            IntPtr memory=Marshal.AllocHGlobal(Capacity);
            try
            {
                Dictionary<string,DirectoryAllocation> Once()
                {
                    var items=new Dictionary<string,DirectoryAllocation>(StringComparer.Ordinal);
                    for(int page=0;page<512;page++)
                    {
                        token.ThrowIfCancellationRequested();
                        if(!GetFileInformationByHandleEx(handle,page==0?Restart:Continue,memory,Capacity))
                        {
                            int error=Marshal.GetLastWin32Error();
                            if(error==End || error==2)break;
                            throw new Win32Exception(error);
                        }
                        Decode(memory,Capacity,folder.Key.Volume,atRoot,requested,items);
                        if(items.Count==requested.Count)break;
                    }
                    return items;
                }
                var first=Once();var second=Once();
                if(Ntfs.Fact(handle,parent).TagKey!=expected || !Ntfs.Same(Ntfs.FinalName(handle),parent) ||
                    !Ntfs.SafeParents(parent,out _) || Ntfs.TryTag(parent)!=expected)
                    throw new IOException("核对期间目录被替换。");
                return first.Where(p=>second.TryGetValue(p.Key,out var b) && b.Key==p.Value.Key &&
                    b.Bytes==p.Value.Bytes && b.Changed==p.Value.Changed && b.Label==p.Value.Label)
                    .Select(x=>x.Value).ToList();
            }
            finally{Marshal.FreeHGlobal(memory);}
        }
    }
}
