using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace SpaceManager
{
    // 所有 Win32 坐标均为当前显示器上的物理像素，保留负坐标副屏。
    internal static class WorkArea
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Box
        {
            internal int Left,Top,Right,Bottom;
            internal int Width=>Right-Left;
            internal int Height=>Bottom-Top;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { internal int Size; internal Box Screen,Work; internal uint Flags; }
        [StructLayout(LayoutKind.Sequential)]
        private struct BarInfo { internal int Size; internal IntPtr Handle; internal uint Message,Edge; internal Box Screen; internal IntPtr Data; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { internal int X,Y; }
        [StructLayout(LayoutKind.Sequential)]
        private struct MinMax { internal NativePoint Reserved,Size,Position,MinTrack,MaxTrack; }
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
        [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr h,ref MonitorInfo info);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out Box box);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
        [DllImport("shell32.dll")] private static extern UIntPtr SHAppBarMessage(uint message,ref BarInfo bar);

        internal static Box Fit(Box screen,Box work,Func<uint,bool> hidden)
        {
            // 仅在工作区贴边且该边已有自动隐藏栏时保留唤出带。
            if(work.Left==screen.Left && hidden(0))work.Left+=2;
            if(work.Top==screen.Top && hidden(1))work.Top+=2;
            if(work.Right==screen.Right && hidden(2))work.Right-=2;
            if(work.Bottom==screen.Bottom && hidden(3))work.Bottom-=2;
            return work;
        }
        private static bool Read(IntPtr hwnd,out MonitorInfo m)
        {
            m=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>()};
            return GetMonitorInfo(MonitorFromWindow(hwnd,2),ref m) && m.Work.Width>0 && m.Work.Height>0;
        }
        internal static void SetMaximum(IntPtr hwnd,IntPtr data)
        {
            if(!Read(hwnd,out var m))return;
            var limits=Marshal.PtrToStructure<MinMax>(data);
            limits.Position=new NativePoint{X=m.Work.Left-m.Screen.Left,Y=m.Work.Top-m.Screen.Top};
            limits.Size=new NativePoint{X=m.Work.Width,Y=m.Work.Height};
            Marshal.StructureToPtr(limits,data,false);
            // 不截断后续 WPF 消息，保留普通窗口的最小尺寸与拖动贴靠。
        }
        internal static void Align(IntPtr hwnd)
        {
            if(!Read(hwnd,out var m)||!GetWindowRect(hwnd,out var actual))return;
            var bar=new BarInfo{Size=Marshal.SizeOf<BarInfo>(),Screen=m.Screen};
            var area=Fit(m.Screen,m.Work,edge=>{
                bar.Edge=edge;
                return SHAppBarMessage(0x0B,ref bar)!=UIntPtr.Zero; // ABM_GETAUTOHIDEBAREX
            });
            if(actual.Equals(area))return;
            SetWindowPos(hwnd,IntPtr.Zero,area.Left,area.Top,area.Width,area.Height,0x0014); // 保留激活和 Z 顺序
        }
    }

    public partial class MainWindow
    {
        private bool checkingWorkArea;
        private void CheckWorkArea()
        {
            if(checkingWorkArea || shuttingDown || WindowState!=WindowState.Maximized)return;
            checkingWorkArea=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                try
                {
                    if(!shuttingDown && source!=null && !source.IsDisposed && WindowState==WindowState.Maximized)
                        WorkArea.Align(source.Handle);
                }
                finally { checkingWorkArea=false; }
            }));
        }
    }
}
