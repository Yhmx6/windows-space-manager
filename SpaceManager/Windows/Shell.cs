using System;
using System.Text;
using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.IO;
using System.Linq;
using Forms = System.Windows.Forms;

namespace SpaceManager
{
    internal static class Shell
    {
        public static void ShowLocation(string path)
        {
            string p = Ntfs.Normalize(path);
            if (p.Length < 3 || !Ntfs.LocalDrive(p))
                throw new IOException("位置不在已连接的本机卷上");
            if (!Ntfs.TryFlags(p, out var flags))
                throw new IOException("该位置暂不可用，请刷新磁盘");
            if ((flags & Ntfs.DirectoryFlag) != 0)
                Explorer("\"" + p + "\"");
            else
                Explorer("/select,\"" + p + "\"");
        }
        private static void Explorer(string args)
        {
            var exe = Path.Combine(Discovery.Windows, "explorer.exe");
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
        }
        public static void OpenBin() => Explorer("shell:RecycleBinFolder");
        internal static void OpenStorageSettings()
        {
            using var open=Process.Start(new ProcessStartInfo("ms-settings:storagesense"){UseShellExecute=true});
        }
        public static void OpenGuide()
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "使用说明.html");
            if (!File.Exists(path))
                throw new FileNotFoundException("请保留程序目录内的使用说明文件。");
            using var open = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        internal static string ManageUri(Installed app)
        {
            if (app?.OnlyManual == true)
                throw new InvalidOperationException("便携应用没有系统卸载登记。");
            if (app != null && Steam.Number(app.SteamId))
                return "steam://nav/games/details/" + app.SteamId;
            return "ms-settings:appsfeatures";
        }
        public static void OpenPrograms(Installed app)
        {
            // 只使用固定的系统页面或数字 AppID，不读取、拼接或执行 UninstallString。
            string uri = ManageUri(app);
            using var programs = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }

        public static string SelectFolder(Window owner, string caption, string initial = null)
        {
            var hwnd = new WindowInteropHelper(owner).Handle;
            IOpen dialog = null;
            SystemBin.IItem start = null, result = null;
            try
            {
                dialog = (IOpen)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7"), true));
                // 本机文件夹、必须存在、不自动解引用快捷方式、不写最近记录。
                dialog.SetOptions(0x20 | 0x40 | 0x800 | 0x00100000 | 0x02000000);
                dialog.SetTitle(caption);
                dialog.SetOkButtonLabel("选择这个文件夹");
                var p = Ntfs.Normalize(initial);
                if (p.Length >= 3 && Ntfs.LocalDrive(p) && Directory.Exists(p))
                {
                    var iid = typeof(SystemBin.IItem).GUID;
                    if (SystemBin.SHCreateItemFromParsingName(p, IntPtr.Zero, ref iid, out start) >= 0 && start != null)
                        dialog.SetFolder(start);
                }
                int hr = dialog.Show(hwnd);
                if (hr == unchecked((int)0x800704C7))
                    return null;
                Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out result);
                return SystemBin.ShellPath(result);
            }
            catch (COMException)
            {
                using var fallback = new Forms.FolderBrowserDialog { Description = caption, ShowNewFolderButton = true, SelectedPath = initial ?? "" };
                return fallback.ShowDialog(new WinOwner(hwnd)) == Forms.DialogResult.OK ? fallback.SelectedPath : null;
            }
            finally
            {
                if (start != null && Marshal.IsComObject(start))
                    Marshal.ReleaseComObject(start);
                if (result != null && Marshal.IsComObject(result))
                    Marshal.ReleaseComObject(result);
                if (dialog != null && Marshal.IsComObject(dialog))
                    Marshal.ReleaseComObject(dialog);
            }
        }
        private sealed class WinOwner : Forms.IWin32Window
        {
            public IntPtr Handle
            {
                get;
            }
            public WinOwner(IntPtr handle)
            {
                Handle = handle;
            }
        }
        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IOpen
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr types);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr handler, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint flags);
            void GetOptions(out uint flags);
            void SetDefaultFolder(SystemBin.IItem folder);
            void SetFolder(SystemBin.IItem folder);
            void GetFolder(out SystemBin.IItem folder);
            void GetCurrentSelection(out SystemBin.IItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out SystemBin.IItem result);
            void AddPlace(SystemBin.IItem item, int place);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IntPtr items);
            void GetSelectedItems(out IntPtr items);
        }
    }
}
