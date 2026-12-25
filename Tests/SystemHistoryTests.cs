using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static bool UsesSystemHistory(MainWindow win)=>win.History!=null &&
            typeof(MainWindow).Assembly.GetType("SpaceManager.Collector")==null &&
            typeof(MainWindow).Assembly.GetType("SpaceManager.WindowsSessionReader")==null &&
            typeof(MainWindow).Assembly.GetType("SpaceManager.Foreground")==null;
        private static void HistoryFixture(MainWindow win,int count)
        {
            var catalog=win.Data.Copy();
            var r=new HistoryRead{ReadAt=new DateTime(2026,12,24,10,30,0)};
            long[] amounts={4725000L,1380000L,12182000L,6258760L,40800000L,612000L,35100000L,2662000L};
            for(int i=0;i<count;i++)
            {
                string path=@"Q:\Demo\Program"+i+".exe";
                DateTime? time=i%7==6?null:new DateTime(2026,12,23,20,40,0).AddHours(-(i*129)%11000).ToUniversalTime();
                if(i<catalog.Apps.Count){
                    var a=catalog.Apps[i];a.Exe=path;a.SteamId="";a.Offline=false;
                    if(count>=8 && i%4==0)
                    {
                        a.Kind="游戏";
                        a.Name=new[]{"海港远征","长夜列车","星际回响","山谷物语"}[(i/4)%4];
                    }
                }
                r.Rows.Add(new HistoryRecord{Identity="exe:"+path,Label="演示程序 "+(i+1),Program=path,Product="桌面程序",
                    Stamp=time,Millis=i%11==9?0:amounts[i%amounts.Length]/(1+i/8),Switches=i%11==9?0:(i+2)*5});
            }
            win.History.SetFixture(r,catalog,win.Prefs);
            for(int i=0;i<Math.Min(count,win.Data.Apps.Count);i++){
                var a=win.Data.Apps[i];a.Exe=catalog.Apps[i].Exe;a.SteamId="";a.Offline=false;a.Kind=catalog.Apps[i].Kind;a.Name=catalog.Apps[i].Name;
            }
        }
        private static void SystemHistoryTests()
        {
            var now=new DateTime(2026,12,24,12,0,0,DateTimeKind.Utc);
            byte[] BlobRecord(int count,uint focus,DateTime? stamp)
            {
                var b=new byte[72];BitConverter.GetBytes(55).CopyTo(b,4);
                BitConverter.GetBytes(count).CopyTo(b,8);BitConverter.GetBytes(focus).CopyTo(b,12);
                BitConverter.GetBytes(0xbf800000u).CopyTo(b,16);
                if(stamp.HasValue)BitConverter.GetBytes(stamp.Value.ToFileTimeUtc()).CopyTo(b,60);
                return b;
            }
            const string file=@"C:\Demo\sample.exe";
            var valid=BlobRecord(18,3850000,now.AddDays(-110));
            HistoryRecord Parse(string n,byte[] b)=>WindowsHistory.Parse(n,b,now);
            Case("H01 • 仅接收系统应用格式，区分时间、聚焦次数和累计毫秒",()=>{
                Eq(WindowsHistory.ShellName(@"P:\Qrzb\fnzcyr.rkr"),file);
                var rec=Parse(file,valid);
                Eq(rec.Millis,3850000L);Eq(rec.Switches,18);Eq(rec.Stamp,now.AddDays(-110));
                Require(Parse(file,new byte[16])==null&&Parse(file,new byte[1612])==null);
                Require(Parse(file,BlobRecord(0,0,now.AddDays(5)))==null);
                Require(Parse(file,BlobRecord(3,1,null)).Stamp==null);
                Require(Parse(file,BlobRecord(2,uint.MaxValue,now))==null);
                var package=Parse("Example.App_1234567890abc!Main",valid);
                Eq(package.Family,"Example.App_1234567890abc");
                Require(Parse(@"{905E63B6-C1BF-494E-B29C-65B732D3D21A}\Test\sample.exe",valid)?.Program.EndsWith(@"\Test\sample.exe")==true);
            });
            Case("H02 • 快捷方式、文档、网络路径、命令参数和控制记录不进统计",()=>{
                foreach(string n in new[]{@"C:\doc\a.lnk",@"C:\doc\personal.pdf",@"\\server\soft\foo.exe","https://sample/home.exe",
                    "UEME_CTLSESSION",@"C:\Apps\..\Other\test.exe",file+" --token=abc","file:secret.exe",file+":A","private.docx","x\u202E.txt"})
                    Require(Parse(n,valid)==null,n);
                var code=StatsView.ExportHtml(new[]{new HistoryItem{Id="tag-demo",Source=Kind.App,Name="<标签>&",Program=file,Millis=1130}});
                Require(!code.Contains(file)&&code.Contains("&lt;标签&gt;&amp;")&&!code.Contains("<标签>"));
            });
            Case("H03 • 多来源不累加，同名主程序拒绝误配，隐藏偏好可恢复",()=>{
                Installed a=new Installed{Id="test1",Name="甲",Exe=file},b=new Installed{Id="test2",Name="乙",Exe=file};
                var s=new Snapshot{Apps={a,b}};var prefs=new Dictionary<string,Preference>();
                var read=new HistoryRead{Rows={Parse(file,valid),Parse(file,valid)}};
                var book=new HistoryBook(true);book.SetFixture(read,s,prefs);
                Eq(book.Items.Count,0);Require(book.Find(a.Id)==null&&book.Find(b.Id)==null);
                s.Apps.Remove(b);book.Bind(s,prefs);Eq(book.Find(a.Id).Millis,3850000L);
                prefs[a.Id]=new Preference{Id=a.Id,Excluded=true};book.Bind(s,prefs);Eq(book.Items.Count,0);
                prefs.Clear();book.Bind(s,prefs);Eq(book.Items.Count,1);
                Require(typeof(MainWindow).Assembly.GetType("SpaceManager.Collector")==null);
            });
            Case("H04 • 仅列明确应用和游戏，后台、宿主、冲突、未匹配与重复记录不入榜",()=>{
                var a=new Installed{Id="test",Name="甲",Exe=file};
                var b=new Installed{Id="game",Name="独立游戏",Kind="Steam 游戏",SteamId="17",Exe=@"C:\Steam\steam.exe",
                    Roots={new RootInfo{Path=@"D:\Games\星港",Role="游戏本体"}}};
                var c=new Installed{Id="background",Name="服务组件",Background=true,Exe=@"C:\Foo\b.exe"};
                var d=new Installed{Id="appx",Name="画板",PackageFamily="Example.App_1234567890abc"};
                var e=new Installed{Id="host",Name="系统宿主",Exe=@"C:\Windows\explorer.exe"};
                var s=new Snapshot{Apps={a,b,c,d,e}};var prefs=new Dictionary<string,Preference>();
                var book=new HistoryBook(true);
                var f=new HistoryRead{Rows={Parse(file,valid),Parse(file,valid),Parse(b.Exe,valid),Parse(e.Exe,valid),Parse(c.Exe,valid),
                    Parse(@"D:\Games\星港\bin\Star.exe",valid),Parse(@"D:\Games\星港\tools\Editor.exe",valid),
                    Parse(@"C:\NoMatch\未登记.exe",valid),Parse("Example.App_1234567890abc!Main",valid),
                    Parse("Example.App_1234567890abc!Edit",BlobRecord(10,7000,now))}};
                Require(Parse("Unmatched.ShellID",valid)==null);
                book.SetFixture(f,s,prefs);Eq(book.Items.Count,3);Eq(book.Find("appx").Millis,7000L);
                Eq(book.Find("game").Source,Kind.Game);Eq(book.Find("test").Source,Kind.App);
                Require(book.Items.All(x=>x.Id!="" && x.Source is Kind.Game or Kind.App));
                string report=StatsView.ExportHtml(book.Items.Concat(new[]{new HistoryItem{Name="不应导出"}}));
                Require(!report.Contains("不应导出")&&!report.Contains("未登记")&&report.Contains("使用时长")&&report.Contains("独立游戏"));
                prefs[a.Id]=new Preference{Id=a.Id,Excluded=true};book.Bind(s,prefs);Eq(book.Items.Count,2);
                var other=b.Copy();other.Id="other";s.Apps.Add(other);book.Bind(s,prefs);Require(book.Find("game")==null);
                s.Apps.Remove(other);b.Roots[0].Path=@"D:\Games";book.Bind(s,prefs);
                Require(book.Find("game")==null,"通用游戏库不能作为某个游戏的独占证据");
            });
        }
        private static void HistoryUi()
        {
            var app=IsolatedApp();var db=new Store(Dir("系统统计示例库"));
            db.Set("tracking","1");db.Set("paused","0");db.Set("enabledSince",DateTime.UtcNow.AddDays(-50).Ticks.ToString());
            var data=ReferenceData();AttachPreviewIcons(data);db.SaveSnapshot(data);
            var win=QAWindow(db);
            try{
                Case("H05 • 旧库曾开计时也不恢复监听。新统计读空和无权限状态可解释",()=>{
                    Require(UsesSystemHistory(win));win.Navigate(PageId.Stats);Pump();
                    var ui=(StatsView)win.ContentArea.Content;
                    Eq(ui.Leaders.Items.Count,0);Require(ui.Empty.IsVisible);
                    Shot(win.Frame,"history-empty");
                    win.History.SetFixture(new HistoryRead{Issue="此账户没有可读权限。"},win.Data,win.Prefs);
                    ui.RefreshSystem();Require(ui.Empty.Text.Contains("权限")&&!ui.Export.IsEnabled);
                });
                Case("H06 • 系统历史筛选、搜索、窄窗、黑白切换与明细均无文件操作",()=>{
                    var ui=(StatsView)win.ContentArea.Content;HistoryFixture(win,16);ui.RefreshSystem();
                    win.Width=1250;win.Height=805;Pump(180);Eq(ui.Leaders.Items.Count,16);
                    Shot(win.Frame,"history-light");ui.Scope.SelectedIndex=1;
                    Require(ui.Leaders.Items.Count>0&&ui.Leaders.Items.Count<16);
                    Require(ui.Leaders.Items.Cast<HistoryItem>().All(x=>x.Source==Kind.App));
                    ui.Scope.SelectedIndex=2;Require(ui.Leaders.Items.Count>0 && ui.Leaders.Items.Cast<HistoryItem>().All(x=>x.Source==Kind.Game));
                    ui.UsageFind.Text="nonesuch-nonesuch";Eq(ui.Leaders.Items.Count,0);ui.UsageFind.Clear();ui.Scope.SelectedIndex=0;
                    ui.Sort.SelectedIndex=1;Pump();win.SetAppearance(true);Pump(180);Shot(win.Frame,"history-dark");
                    ui.OpenApp(win.Data.Apps[0].Id);Pump(200);Require(win.Shade.IsVisible);Shot(win.Frame,"history-detail");win.HideDrawer();
                    win.Width=840;win.Height=545;Pump(180);Shot(win.Frame,"history-small",1.5);
                    Require(ui.Refresh.IsVisible && ui.Leaders.ActualHeight>80);
                    win.SetAppearance(false);win.Navigate(PageId.Settings);Pump();Shot(win.Frame,"system-settings");
                    Eq(db.Jobs().Count,0);Require(!db.ReadUsage(DateTime.Today.AddDays(-7),DateTime.Today).Counts.Any());
                });
                Case("H07 • 统计页滚到中段后，连续后台发布和手动刷新不改变可见行、选择与像素偏移",()=>{
                    win.Navigate(PageId.Stats);Pump(100);
                    var ui=(StatsView)win.ContentArea.Content;
                    while(win.Data.Apps.Count<90)
                    {
                        int i=win.Data.Apps.Count;
                        win.Data.Apps.Add(new Installed{Id="timeline-"+i,Name="演示软件 "+i,Kind="桌面应用"});
                    }
                    HistoryFixture(win,90);ui.Sort.SelectedIndex=0;ui.RefreshSystem();Pump(120);
                    var scroller=Ui.FindChild<ScrollViewer>(ui.Leaders);
                    Require(scroller!=null && scroller.ScrollableHeight>1300,"统计样本需要多屏");
                    scroller.ScrollToVerticalOffset(1107);Pump(100);
                    double before=scroller.VerticalOffset;
                    int at=FirstVisible(ui.Leaders);
                    Require(at>5 && before>1000);
                    ui.Leaders.SelectedIndex=at+1;
                    string selected=((HistoryItem)ui.Leaders.SelectedItem).Id;
                    var list=ui.Leaders.ItemsSource;
                    for(int pass=0;pass<24;pass++)
                    {
                        win.History.Bind(win.Data,win.Prefs);
                        foreach(var row in win.History.Items)row.Occupied=(200L+pass)<<20;
                        ui.UpdateAmounts();Pump(16);
                    }
                    Require(Math.Abs(scroller.VerticalOffset-before)<1,"后台刷新后滚动值 "+scroller.VerticalOffset+"，原值 "+before);
                    Eq(FirstVisible(ui.Leaders),at);
                    Require(ReferenceEquals(list,ui.Leaders.ItemsSource),"同序应更新现有行");
                    Eq(((HistoryItem)ui.Leaders.SelectedItem).Id,selected);
                    Eq(((HistoryItem)ui.Leaders.Items[at]).Occupied,223L<<20);
                    ui.RefreshSystem();Pump(100);
                    Require(Math.Abs(scroller.VerticalOffset-before)<1);
                    Eq(((HistoryItem)ui.Leaders.SelectedItem).Id,selected);
                });
                Case("H08 • 按占用排序发生重排时跟住原首行，用户主动查找与排序回到开头",()=>{
                    var ui=(StatsView)win.ContentArea.Content;
                    int n=win.History.Items.Count;
                    for(int i=0;i<n;i++)win.History.Items[i].Occupied=(n-i)*4096;
                    ui.Sort.SelectedIndex=4;Pump(100);
                    var sv=Ui.FindChild<ScrollViewer>(ui.Leaders);
                    sv.ScrollToVerticalOffset(957);Pump(100);
                    int at=FirstVisible(ui.Leaders);
                    var first=(HistoryItem)ui.Leaders.Items[at];
                    double y=RowTop(ui.Leaders,at);
                    ui.Leaders.SelectedIndex=at+1;
                    var id=((HistoryItem)ui.Leaders.SelectedItem).Id;
                    foreach(var row in win.History.Items.Skip(n-8))row.Occupied=100000000;
                    ui.UpdateAmounts();Pump(110);
                    int now=FirstVisible(ui.Leaders);
                    Eq(now,at+8);Eq(((HistoryItem)ui.Leaders.Items[now]).Id,first.Id);
                    Require(Math.Abs(RowTop(ui.Leaders,now)-y)<1.5,"保留原来已露出的行高");
                    Eq(((HistoryItem)ui.Leaders.SelectedItem).Id,id);
                    ui.UsageFind.Text="演示";Pump(80);Require(sv.VerticalOffset<1);
                    ui.UsageFind.Clear();Pump(60);sv.ScrollToVerticalOffset(470);Pump(60);
                    ui.Sort.SelectedIndex=0;Pump(80);Require(sv.VerticalOffset<1);
                });
            }finally{win.ForceExit();Pump();app.Shutdown();}
        }
        private static double RowTop(ListBox list,int i)
        {
            var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(i);
            return row.TranslatePoint(new Point(),Ui.FindChild<ScrollViewer>(list)).Y;
        }
        private static int FirstVisible(ListBox list)
        {
            for(int i=0;i<list.Items.Count;i++)
                if(list.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem row &&
                    RowTop(list,i)+row.ActualHeight>0.5)return i;
            throw new Exception("未找到可见统计行");
        }
    }
}
