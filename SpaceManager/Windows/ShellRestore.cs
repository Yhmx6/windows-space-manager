using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Security.Principal;

namespace SpaceManager
{
    internal sealed partial class SystemBin
    {
        [DllImport("shell32.dll",ExactSpelling=true)]
        private static extern int SHGetIDListFromObject([MarshalAs(UnmanagedType.IUnknown)] object item,out IntPtr id);
        [DllImport("shell32.dll",ExactSpelling=true)]
        private static extern uint ILGetSize(IntPtr id);
        [DllImport("shell32.dll",ExactSpelling=true)]
        private static extern int SHCreateItemFromIDList(IntPtr id,ref Guid iid,out IItem item);

        internal static byte[] CaptureId(IItem item)
        {
            IntPtr address=IntPtr.Zero;
            try
            {
                if(SHGetIDListFromObject(item,out address)<0 || address==IntPtr.Zero)return null;
                uint size=ILGetSize(address);
                if(size<4 || size>65536)return null;
                var data=new byte[(int)size];
                Marshal.Copy(address,data,0,data.Length);
                return data;
            }
            catch(Exception){return null;}
            finally{if(address!=IntPtr.Zero)Marshal.FreeCoTaskMem(address);}
        }

        private static IItem FromId(byte[] data)
        {
            if(data==null || data.Length<4 || data.Length>65536)throw new InvalidDataException("缺少有效回收对象。");
            int p=0;
            while(p<data.Length-2)
            {
                int n=BitConverter.ToUInt16(data,p);
                if(n<2 || n>data.Length-p-2)throw new InvalidDataException("回收对象标识不完整。");
                p+=n;
            }
            if(p!=data.Length-2 || BitConverter.ToUInt16(data,p)!=0)throw new InvalidDataException("回收对象格式异常。");
            var handle=GCHandle.Alloc(data,GCHandleType.Pinned);
            try
            {
                var iid=typeof(IItem).GUID;
                Marshal.ThrowExceptionForHR(SHCreateItemFromIDList(handle.AddrOfPinnedObject(),ref iid,out var result));
                return result;
            }
            finally {handle.Free();}
        }
        internal static void RestoreObject(byte[] id, string expectedVolume, string destination,
            Func<string,bool> verify)
        {
            if(Thread.CurrentThread.GetApartmentState()!=ApartmentState.STA)
                throw new InvalidOperationException("系统恢复需要 STA 线程。");
            IItem source=null,parent=null;
            IOperation op=null;
            try
            {
                source=FromId(id);
                var path=ShellPath(source);
                if(!Ntfs.IsDrivePath(path) || !Ntfs.Same(Ntfs.Normalize(path),path))
                    throw new IOException("系统没有提供可核验的回收位置，请打开系统回收站。");
                var currentUser=WindowsIdentity.GetCurrent().User?.Value;
                if(string.IsNullOrEmpty(currentUser) || !Ntfs.Same(Path.GetDirectoryName(path),
                    Path.Combine(Ntfs.Root(path),"$Recycle.Bin",currentUser)) || !Ntfs.SafeParents(path,out _) ||
                    Ntfs.VolumeAt(path).Id!=expectedVolume || !verify(path))
                    throw new IOException("原回收对象已变化、已移出或不属于当前账户。");
                var iid=typeof(IItem).GUID;
                Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(destination,IntPtr.Zero,ref iid,out parent));
                op=(IOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(Clsid,true));
                // 只可移入新建的空暂存目录。冲突时绝不覆盖，最终提交由同卷不替换的原子改名完成。
                var sink=new ReturnSink(path,destination,()=>verify(path));
                Marshal.ThrowExceptionForHR(op.SetOperationFlags(0x0008|EarlyFailure|Silent|NoErrorUI|NoConnected));
                Marshal.ThrowExceptionForHR(op.MoveItem(source,parent,"payload",sink));
                int hr=op.PerformOperations();
                int check=op.GetAnyOperationsAborted(out bool aborted);
                GC.KeepAlive(sink);
                if(hr<0 || check<0 || aborted || !sink.Accepted || !sink.Completed)
                    throw new IOException("系统未确认恢复完成，请核对系统回收站与临时位置。");
            }
            finally
            {
                if(op!=null && Marshal.IsComObject(op))Marshal.ReleaseComObject(op);
                if(source!=null && Marshal.IsComObject(source))Marshal.ReleaseComObject(source);
                if(parent!=null && Marshal.IsComObject(parent))Marshal.ReleaseComObject(parent);
            }
        }
        [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
        private sealed class ReturnSink : ISink
        {
            private const int Abort=unchecked((int)0x80004004);
            private readonly string original,target;
            private readonly Func<bool> validate;
            internal bool Accepted,Completed;
            internal ReturnSink(string source,string folder,Func<bool> check){original=source;target=folder;validate=check;}
            public int StartOperations()=>0;
            public int FinishOperations(int r)=>0;
            public int PreMoveItem(uint f,IItem obj,IItem dir,string name)
            {
                try
                {
                    if(Accepted || !Ntfs.Same(ShellPath(obj),original) || !Ntfs.Same(ShellPath(dir),target) ||
                        name!="payload" || !validate())return Abort;
                    Accepted=true;
                    return 0;
                }
                catch{return Abort;}
            }
            public int PostMoveItem(uint f,IItem obj,IItem dir,string name,int hr,IItem created)
            {
                try{Completed=Accepted && hr>=0 && created!=null && Ntfs.Same(ShellPath(created),Path.Combine(target,"payload"));}
                catch{Completed=false;}
                return Completed?0:Abort;
            }
            public int PreDeleteItem(uint f,IItem obj)=>Abort;
            public int PostDeleteItem(uint f,IItem obj,int hr,IItem created)=>Abort;
            public int PreCopyItem(uint f,IItem obj,IItem dir,string name)=>Abort;
            public int PostCopyItem(uint f,IItem obj,IItem dir,string name,int hr,IItem created)=>Abort;
            public int PreNewItem(uint f,IItem obj,string name)=>Abort;
            public int PostNewItem(uint f,IItem obj,string name,string template,uint a,int r,IItem created)=>Abort;
            public int PreRenameItem(uint f,IItem obj,string name)=>Abort;
            public int PostRenameItem(uint f,IItem obj,string name,int hr,IItem created)=>Abort;
            public int UpdateProgress(uint total,uint done)=>0;
            public int ResetTimer()=>0;
            public int PauseTimer()=>0;
            public int ResumeTimer()=>0;
        }
    }
}
