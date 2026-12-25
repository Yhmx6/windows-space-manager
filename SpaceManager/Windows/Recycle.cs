using System;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SpaceManager
{
    internal sealed class BinResult
    {
        public bool Confirmed, Aborted, Received;
        internal byte[] ReturnedId;
        public int Code, ItemCode;
        public string Explanation;
        public long BeforeFree, AfterFree;
        public static BinResult Fail(string reason) => new BinResult { Explanation = reason };
    }

    internal interface IRecycler
    {
        bool CanUse(Volume vol, long bytes, out string reason);
        BinResult Move(string original, Func<bool> validate);
    }

    /// <summary>只允许系统回收站。没有递归硬删除和失败后永久删除的调用路径。</summary>
    internal sealed partial class SystemBin : IRecycler
    {
        private const uint Recycle = 0x00080000, AddUndo = 0x20000000, EarlyFailure = 0x00100000;
        private const uint Silent = 0x4, NoConfirmation = 0x10, NoErrorUI = 0x400, NoConnected = 0x2000;
        private static readonly Guid Clsid = new Guid("3AD05575-8857-4850-9277-11B85BDB8E09");
        [StructLayout(LayoutKind.Sequential)]
        private struct BinInfo
        {
            public uint Size; public long Bytes, Count;
        }
        [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int SHQueryRecycleBinW(string root, ref BinInfo info);
        [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, ref Guid iid, out IItem item);

        private static int? Number(RegistryKey hive, string key, string name)
        {
            using var k = hive.OpenSubKey(key);
            return k?.GetValue(name) is int v ? v : (int?)null;
        }
        public bool CanUse(Volume vol, long bytes, out string reason)
        {
            reason = "";
            try
            {
                if (vol == null || !vol.CanChange || !Ntfs.LocalDrive(vol.Root))
                {
                    reason = "只支持当前在线的本机 NTFS 固定卷";
                    return false;
                }
                int i = vol.Id.IndexOf('{'), j = vol.Id.IndexOf('}');
                if (i < 0 || j <= i)
                {
                    reason = "无法确认磁盘身份";
                    return false;
                }
                var key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";
                var per = key + @"\Volume\" + vol.Id.Substring(i, j - i + 1);
                string policy = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
                if (Number(Registry.CurrentUser, policy, "NoRecycleFiles") == 1 || Number(Registry.LocalMachine, policy, "NoRecycleFiles") == 1 ||
                    Number(Registry.CurrentUser, key, "NukeOnDelete") == 1 || Number(Registry.CurrentUser, per, "NukeOnDelete") == 1)
                {
                    reason = "系统设置不允许使用回收站";
                    return false;
                }
                var info = new BinInfo { Size = (uint)Marshal.SizeOf<BinInfo>() };
                int hr = SHQueryRecycleBinW(vol.Root, ref info);
                if (hr != 0 || info.Bytes < 0 || info.Count < 0)
                {
                    reason = $"系统未确认该盘的回收站可用（0x{hr:X8}）";
                    return false;
                }
                int? mb = Number(Registry.CurrentUser, per, "MaxCapacity");
                if (mb == 0)
                {
                    reason = "回收站可用容量为零";
                    return false;
                }
                if (mb > 0 && (bytes >= mb.Value * 1048576L || info.Bytes >= mb.Value * 1048576L - bytes))
                {
                    reason = "超过当前回收站已知余量，已保留原件";
                    return false;
                }
                return true;
            }
            catch (Exception e) when (Discovery.Recoverable(e)) { reason = "无法确认回收能力。" + Info.ShortError(e); return false; }
        }
        internal static BinResult Decide(int hr, bool aborted, Sink sink)
        {
            var result = new BinResult { Aborted = aborted, Code = hr, Received = sink.Received, ItemCode = sink.ItemCode };
            if (sink.Refused)
            {
                result.Explanation = sink.Refusal ?? "系统未提供可回收标志，已停止";
                return result;
            }
            if (sink.Posted && sink.Success && sink.Received && sink.Accepted && hr >= 0 && !aborted)
            {
                result.Confirmed = true;
                result.ReturnedId = sink.ReturnedId;
                result.Explanation = "已移入系统回收站";
                return result;
            }
            result.Explanation = aborted ? "回收已中止，需核对原位置" :
                hr < 0 ? $"系统回收未完成（0x{hr:X8}）" :
                sink.Posted && !sink.Success ? $"未成功回收该项（0x{sink.ItemCode:X8}）" : "未获得回收对象，保留可核对副本";
            return result;
        }
        public BinResult Move(string original, Func<bool> validate) => Perform(original, validate, null);
        // 可选观察器只供隔离测试核对返回的回收对象，不把回收站的内部路径当作存储契约。
        internal BinResult Perform(string path, Func<bool> validate, Action<IItem> testObserver)
        {
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
                return BinResult.Fail("系统回收需要 STA 线程");
            if (path.Length > 248 || !Ntfs.IsDrivePath(path) || path.Length <= 3)
                return BinResult.Fail("系统回收暂不支持该路径");
            IOperation op = null;
            IItem item = null;
            var sink = new Sink(path, validate, testObserver);
            try
            {
                if (!validate())
                    return BinResult.Fail("源项目已变化，已保留");
                if (!Ntfs.SafeParents(path, out var reason))
                    return BinResult.Fail(reason);
                var volume = Ntfs.VolumeAt(path);
                if (!CanUse(volume, Ntfs.Fact(path).Size, out var why))
                    return BinResult.Fail(why);
                var iid = typeof(IItem).GUID;
                Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item));
                op = (IOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(Clsid, true));
                Marshal.ThrowExceptionForHR(op.SetOperationFlags(Recycle | EarlyFailure | AddUndo | Silent | NoConfirmation | NoErrorUI | NoConnected));
                Marshal.ThrowExceptionForHR(op.DeleteItem(item, sink));
                int hr = op.PerformOperations();
                int checkedAbort = op.GetAnyOperationsAborted(out bool aborted);
                var result = Decide(hr, aborted || checkedAbort < 0, sink);
                result.BeforeFree = volume.Available;
                try
                {
                    result.AfterFree = Ntfs.VolumeAt(path).Available;
                }
                catch { result.AfterFree = -1; }
                return result;
            }
            catch (Exception e) when (Discovery.Recoverable(e)) { return BinResult.Fail(Info.ShortError(e)); }
            finally
            {
                if (op != null && Marshal.IsComObject(op))
                    Marshal.ReleaseComObject(op);
                if (item != null && Marshal.IsComObject(item))
                    Marshal.ReleaseComObject(item);
                GC.KeepAlive(sink);
            }
        }
        internal static string ShellPath(IItem item)
        {
            if (item == null || item.GetDisplayName(0x80058000, out var ptr) < 0 || ptr == IntPtr.Zero)
                return "";
            try
            {
                return Marshal.PtrToStringUni(ptr) ?? "";
            }
            finally { Marshal.FreeCoTaskMem(ptr); }
        }
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        internal sealed class Sink : ISink
        {
            private const int Abort = unchecked((int)0x80004004);
            private readonly string expected;
            private readonly Func<bool> valid;
            private readonly Action<IItem> testObserver;
            public bool Refused, Accepted, Posted, Success, Received;
            public int ItemCode;
            internal byte[] ReturnedId;
            public string Refusal;
            public Sink(string path, Func<bool> validate, Action<IItem> observer = null)
            {
                expected = path;
                valid = validate;
                testObserver = observer;
            }
            public int StartOperations() => 0;
            public int FinishOperations(int hr) => 0;
            public int PreRenameItem(uint f, IItem item, string name) => Abort;
            public int PostRenameItem(uint f, IItem item, string name, int hr, IItem created) => 0;
            public int PreMoveItem(uint f, IItem item, IItem target, string name) => Abort;
            public int PostMoveItem(uint f, IItem item, IItem target, string name, int hr, IItem created) => 0;
            public int PreCopyItem(uint f, IItem item, IItem target, string name) => Abort;
            public int PostCopyItem(uint f, IItem item, IItem target, string name, int hr, IItem created) => 0;
            public int PreDeleteItem(uint flags, IItem item)
            {
                try
                {
                    if ((flags & 0x80) == 0)
                        Refusal = "系统未给出回收标志，已阻止永久删除";
                    else if (Accepted || !Ntfs.Same(ShellPath(item), expected))
                        Refusal = "系统要处理的路径与预览不同";
                    else if (!valid())
                        Refusal = "回收前复核失败，保留源项目";
                    else
                    {
                        Accepted = true;
                        return 0;
                    }
                }
                catch (Exception) { Refusal = "回收前未能确认文件身份"; }
                Refused = true;
                return Abort;
            }
            public int PostDeleteItem(uint flags, IItem item, int hr, IItem created)
            {
                Posted = true;
                Success = hr >= 0;
                ItemCode = hr;
                Received = created != null;
                if (Received && Success) ReturnedId = CaptureId(created);
                if (Received && testObserver != null)
                    try
                    {
                        testObserver(created);
                    }
                    catch { }
                return Success && Received ? 0 : Abort;
            }
            public int PreNewItem(uint f, IItem folder, string name) => Abort;
            public int PostNewItem(uint f, IItem folder, string name, string template, uint attributes, int hr, IItem item) => 0;
            public int UpdateProgress(uint total, uint done) => 0;
            public int ResetTimer() => 0;
            public int PauseTimer() => 0;
            public int ResumeTimer() => 0;
        }
        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IItem
        {
            [PreserveSig] int BindToHandler(IntPtr ctx, ref Guid handler, ref Guid iid, out IntPtr result);
            [PreserveSig] int GetParent(out IItem result);
            [PreserveSig] int GetDisplayName(uint flags, out IntPtr result);
            [PreserveSig] int GetAttributes(uint mask, out uint value);
            [PreserveSig] int Compare(IItem other, uint hints, out int order);
        }
        [Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), ComVisible(true), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ISink
        {
            [PreserveSig] int StartOperations();
            [PreserveSig] int FinishOperations(int result);
            [PreserveSig] int PreRenameItem(uint flags, IItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostRenameItem(uint flags, IItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IItem created);
            [PreserveSig] int PreMoveItem(uint flags, IItem item, IItem target, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostMoveItem(uint flags, IItem item, IItem target, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IItem created);
            [PreserveSig] int PreCopyItem(uint flags, IItem item, IItem target, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostCopyItem(uint flags, IItem item, IItem target, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IItem created);
            [PreserveSig] int PreDeleteItem(uint flags, IItem item);
            [PreserveSig] int PostDeleteItem(uint flags, IItem item, int result, IItem created);
            [PreserveSig] int PreNewItem(uint flags, IItem target, [MarshalAs(UnmanagedType.LPWStr)] string name);
            [PreserveSig] int PostNewItem(uint flags, IItem target, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, uint attributes, int result, IItem created);
            [PreserveSig] int UpdateProgress(uint total, uint done);
            [PreserveSig] int ResetTimer();
            [PreserveSig] int PauseTimer();
            [PreserveSig] int ResumeTimer();
        }
        [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IOperation
        {
            [PreserveSig] int Advise(ISink sink, out uint cookie);
            [PreserveSig] int Unadvise(uint cookie);
            [PreserveSig] int SetOperationFlags(uint flags);
            [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
            [PreserveSig] int SetProgressDialog(IntPtr dialog);
            [PreserveSig] int SetProperties(IntPtr props);
            [PreserveSig] int SetOwnerWindow(IntPtr hwnd);
            [PreserveSig] int ApplyPropertiesToItem(IItem item);
            [PreserveSig] int ApplyPropertiesToItems(IntPtr items);
            [PreserveSig] int RenameItem(IItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, ISink sink);
            [PreserveSig] int RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
            [PreserveSig] int MoveItem(IItem source, IItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, ISink sink);
            [PreserveSig] int MoveItems(IntPtr items, IItem folder);
            [PreserveSig] int CopyItem(IItem source, IItem folder, [MarshalAs(UnmanagedType.LPWStr)] string name, ISink sink);
            [PreserveSig] int CopyItems(IntPtr items, IItem folder);
            [PreserveSig] int DeleteItem(IItem item, [MarshalAs(UnmanagedType.Interface)] ISink sink);
            [PreserveSig] int DeleteItems(IntPtr items);
            [PreserveSig] int NewItem(IItem folder, uint attrs, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string template, ISink sink);
            [PreserveSig] int PerformOperations();
            [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }
    }
}
