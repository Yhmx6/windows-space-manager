using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        [DllImport("user32.dll",EntryPoint="SendMessageW")]
        private static extern IntPtr WindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd,out TestRect r);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out TestRect rect, int size);

        // 只操作测试进程的窗口，保持后台，不发送桌面键鼠输入。
        private static void WorkspaceBounds()
        {
            var app=IsolatedApp();
            var db=new Store(Dir("工作区边界"));
            var seed=ReferenceData();AttachPreviewIcons(seed);db.SaveSnapshot(seed);
            var w=QAWindow(db);
            try
            {
                Case("WA00 • 负坐标与四边任务栏、自动隐藏及已预留边界",()=>
                {
                    var r=new WorkArea.Box{Left=-1920,Top=-80,Right=0,Bottom=1000};
                    var margin=new WorkArea.Box{Left=-1875,Top=-40,Right=-41,Bottom=940};
                    Eq(WorkArea.Fit(r,margin,_=>true),margin);
                    foreach(uint side in new uint[]{0,1,2,3})
                    {
                        var a=WorkArea.Fit(r,r,i=>i==side);
                        Eq(a.Width,r.Width-(side%2==0?2:0));Eq(a.Height,r.Height-(side%2==1?2:0));
                        Eq(a.Left,r.Left+(side==0?2:0));Eq(a.Top,r.Top+(side==1?2:0));
                    }
                });
                var hwnd=new WindowInteropHelper(w).Handle;
                foreach(var display in Forms.Screen.AllScreens)
                {
                    var work=display.WorkingArea;
                    Require(SetWindowPos(hwnd,new IntPtr(1),work.Left+18,work.Top+10,
                        Math.Min(work.Width-40,1280),Math.Min(work.Height-22,800),0x10));
                    Pump(120);
                    var normal=w.RestoreBounds;
                    foreach(var way in new[]{"标题栏按钮","系统最大化命令","标题栏双击消息"})
                    {
                        if(way=="标题栏按钮")Click(w.Maxi);
                        else if(way=="系统最大化命令")WindowMessage(hwnd,0x112,new IntPtr(0xf030),IntPtr.Zero);
                        else WindowMessage(hwnd,0x00A3,new IntPtr(2),new IntPtr(((work.Top+25)<<16)|((work.Left+120)&65535)));
                        Pump(230);
                        Require(SetWindowPos(hwnd,new IntPtr(1),0,0,0,0,0x13));
                        Case("WA01 • 最大化 "+way+" 实际工作区与内容边界",()=>
                        {
                            Eq(w.WindowState,WindowState.Maximized);
                            GetWindowRect(hwnd,out var rect);GetClientRect(hwnd,out var client);
                            DwmGetWindowAttribute(hwnd,9,out var dwm,Marshal.SizeOf<TestRect>());
                            Point top=w.Frame.PointToScreen(new Point()),bottom=w.Frame.PointToScreen(new Point(w.Frame.ActualWidth,w.Frame.ActualHeight));
                            Console.WriteLine($"DPI={GetDpiForWindow(hwnd)} work={work} window=({rect.Left},{rect.Top})..({rect.Right},{rect.Bottom}) client={client.Right}x{client.Bottom} dwm=({dwm.Left},{dwm.Top})..({dwm.Right},{dwm.Bottom}) frame={top}..{bottom}");
                            Require(top.X>=work.Left-0.5&&top.Y>=work.Top-0.5&&bottom.X<=work.Right+0.5&&bottom.Y<=work.Bottom+0.5,"内容超出工作区");
                            Require(work.Bottom-bottom.Y<4&&work.Right-bottom.X<4,"重复预留工作区");
                        });
                        Case("WA02 • 最大化 "+way+" 底部点击与弹层",()=>
                        {
                            void Visible(FrameworkElement control)
                            {
                                var screen=control.PointToScreen(new Point(control.ActualWidth,control.ActualHeight));
                                Console.WriteLine($"  {w.Current} {control.Name} bottom-right={screen}");
                                Require(control.IsVisible&&control.ActualHeight>0&&screen.Y<=work.Bottom+0.5&&screen.X<=work.Right+0.5,"底部超出工作区");
                            }
                            void Hit(FrameworkElement control)
                            {
                                Visible(control);
                                var p=control.TranslatePoint(new Point(control.ActualWidth/2,control.ActualHeight/2),w);
                                Require(Ui.Parent<System.Windows.Controls.Primitives.ButtonBase>(w.InputHitTest(p) as DependencyObject)==control,"底部未命中");
                                Require(control.Focusable&&control.IsEnabled);
                            }
                            foreach(var page in new[]{PageId.Home,PageId.Apps,PageId.Stats,PageId.Files})
                            {
                                w.Navigate(page);Pump(90);
                                Visible(w.ContentArea);Hit(w.SetNav);
                            }
                            ((ISelectionItemProvider)new RadioButtonAutomationPeer(w.SetNav).GetPattern(PatternInterface.SelectionItem)).Select();
                            Pump();Eq(w.Current,PageId.Settings);
                            foreach(var key in new[]{"details","sheet:confirm"})
                            {
                                bool invoked=false;
                                var button=new Button{Name="ConfirmTest",Content="确认",MinHeight=36};
                                button.Click+=(s,e)=>invoked=true;
                                w.ShowPanel("仅测试界面",new Border{Height=2400},button,520,key);Pump();
                                Hit(button);Click(button);Require(invoked);
                                w.HideDrawer();
                            }
                            w.Navigate(PageId.Home);
                        });
                        if(way=="系统最大化命令")Case("WA04 • 工作区变更消息后复核内容边界",()=>{
                            WindowMessage(hwnd,0x001A,new IntPtr(0x002F),IntPtr.Zero);Pump(100);
                            var pos=w.Frame.PointToScreen(new Point(w.Frame.ActualWidth,w.Frame.ActualHeight));
                            Require(pos.X<=work.Right+.5 && pos.Y<=work.Bottom+.5);
                        });
                        if(w.WindowState==WindowState.Maximized)Click(w.Maxi);Pump(100);
                        Case("WA03 • 还原 "+way,()=>
                        {
                            Eq(w.WindowState,WindowState.Normal);
                            Require(Math.Abs(normal.Width-w.ActualWidth)<2&&Math.Abs(normal.Height-w.ActualHeight)<2,"还原尺寸改变");
                        });
                    }
                }
            }
            finally {w.Close();app.Shutdown();}
        }
    }
}
