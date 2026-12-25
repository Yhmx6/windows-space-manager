using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void DesktopTests()
        {
            var app=IsolatedApp();
            try
            {
                var db=new Store(Dir("桌面练习"));var seed=ReferenceData();AttachPreviewIcons(seed);db.SaveSnapshot(seed);
                var w=QAWindow(db);
                try
                {
                    var s=w.Home.Surface;
                    var data=w.Data;
                    var volumes=data.Volumes;
                    var first=volumes[0];var second=volumes[1];
                    const long gb=1L<<30;
                    foreach(var d in volumes)
                    {
                        d.Generation=7;d.IndexError=null;d.NeedsCheck=false;d.Breakdown.Clear();
                        d.SweepTime=DateTime.UtcNow.Ticks;
                        void Add(string kind,string id,string label,long size,string role="")
                        {
                            d.Breakdown.Add(new StoragePart{Kind=kind,Owner=id,Title=label,Bytes=size*gb,Role=role,Files=55,Path=d.Root+label});
                        }
                        int j=volumes.IndexOf(d);
                        Add(Kind.App,data.Apps[0].Id,data.Apps[0].Name,26+j,"应用资料");
                        Add(Kind.Game,"game"+j,new[]{"远洋航线","群岛","北境之光"}[j],117+18*j,"游戏本体");
                        Add(Kind.Project,"project"+j,"海边的一天",46+10*j,"剪辑工程");
                        Add(Kind.Media,"media"+j,"公共素材",22,"音视频");
                        Add(Kind.Docs,"docs"+j,"文档",8,"文档");
                        Add(Kind.Downloads,"down"+j,"安装包",17,"下载");
                        Add(Kind.Shared,"share"+j,"共享素材",7);
                        Add(Kind.System,"sys"+j,"系统文件",25);
                        Add(Kind.Archive,"backup"+j,"备份",18);
                        Add(Kind.Pending,"review"+j,"待核对",4);
                        d.Measured=d.Breakdown.Sum(x=>x.Bytes);
                        d.Available=d.Free=d.Total-d.Measured-(8+j)*gb;
                    }
                    Case("PC01 • 汇总只计在线卷一次，重复身份、离线和旧索引有状态",()=>
                    {
                        var copy=data.Copy();
                        copy.Volumes.Add(first.Copy());
                        var all=new DriveData(copy,w.Prefs);
                        Eq(all.Included,3);Require(!all.Disk.CanChange&&!all.Disk.Supported);
                        Eq(all.Disk.Total,volumes.Sum(v=>v.Total));Eq(all.Disk.Available,volumes.Sum(v=>v.Available));
                        Eq(all.Groups.Sum(g=>g.Bytes??0),volumes.Sum(v=>v.Used));
                        Eq(all.Group(Kind.Game).Bytes,405*gb);Eq(all.Group(Kind.Project).Bytes,168*gb);
                        Eq(all.Group(Kind.App).Items.Length,1);Eq(all.Group(Kind.App).Bytes,81*gb);
                        Eq(all.Group(Kind.Project).Items.Select(x=>x.Name).Distinct().Count(),3);
                        copy.Volumes[1].Online=false;copy.Volumes[2].Generation=0;
                        var partial=new DriveData(copy,w.Prefs);Eq(partial.Included,2);Eq(partial.Missing,1);Eq(partial.Old,1);
                        Eq(partial.Disk.Total,volumes[0].Total+volumes[2].Total);
                    });
                    Case("PC02 • 全部磁盘和单盘同宽、分层不变、按钮可命中、只读比例明细",()=>
                    {
                        foreach(var size in new[]{(1390,806),(840,545),(1120,685)})
                        {
                            w.Width=size.Item1;w.Height=size.Item2;Pump(180);
                            double side=0;
                            foreach(var id in volumes.Select(v=>v.Id).Concat(new[]{VolumeScreen.EveryDisk}))
                            {
                                s.SelectDrive(id);Pump(140);CheckMap(s,3);
                                if(side==0)side=s.Map.Free.Width;Require(Math.Abs(s.Map.Free.Width-side)<1,"余量区宽度变化");
                                Click(s.Map.Tiles.Single(x=>x.Node.Name==Kind.Project));Pump();
                                Eq(s.Level,Kind.Project);Require(Math.Abs(s.Map.Free.Width-side)<1);
                                if(s.IsCombined)
                                {
                                    Eq(s.Map.Tiles.Count,3);Require(s.Map.Tiles.All(x=>MapSelection.FromTile(s.Map.Data.Disk,x.Node)==null));
                                    if(size.Item1==1390)Shot(w.Frame,"combined-projects");
                                }
                                s.Back();Pump();
                            }
                            Require(s.IsCombined&&w.Rail.IsVisible);
                            foreach(var b in new FrameworkElement[]{s.AllDisks,s.MoreTools,s.GrowthLink,s.RatioLink,s.MoveLink,w.AppsShortcut,w.RailToggle})
                            {
                                var pt=b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),w);
                                Require(Ui.Parent<System.Windows.Controls.Primitives.ButtonBase>(w.InputHitTest(pt) as DependencyObject)==b,"按钮未命中 "+b.Name);
                            }
                            if(size.Item1==1390)Shot(w.Frame,"combined-home");
                            if(size.Item1==840){s.ToggleNight();Pump();Shot(w.Frame,"combined-narrow");s.ToggleNight();}
                            Click(s.RatioLink);Pump();Require(w.Shade.IsVisible && w.PaneTitle.Text.Contains("比例"));w.HideDrawer();
                            Click(s.UsageButton);Pump();Require(w.Shade.IsVisible && w.PaneTitle.Text.Contains("全部磁盘"));w.HideDrawer();
                        }
                        Eq(db.Jobs().Count,0);
                    });
                    Case("PC03 • 总览页增量发布不切盘，选盘后可回到原类别",()=>
                    {
                        s.SelectDrive(VolumeScreen.EveryDisk);
                        Click(s.Map.Tiles.Single(t=>t.Node.Name==Kind.Project));Pump();
                        long bytes=s.Map.Group.Bytes.Value;
                        second.Breakdown.First(p=>p.Kind==Kind.Project).Bytes+=gb;second.Measured+=gb;
                        s.Publish(new Dictionary<string,HashSet<string>>{{second.Id,new HashSet<string>()}});Pump();
                        Eq(s.Map.Group.Bytes,bytes+gb);s.SwitchTab(first.Id);Pump();
                        Click(s.AllDisks);Pump();Eq(s.Level,Kind.Project);Require(s.IsCombined);
                        Click(s.AllDisks);Pump();Eq(s.Level,"");Require(s.Map.Overview);
                        w.AppsShortcut.IsChecked=true;Pump();Require(w.Current==PageId.Apps && w.Rail.IsVisible);
                        w.HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));Pump();Require(s.IsVisible && w.Rail.IsVisible);
                    });
                }
                finally{w.ForceExit();Pump();}
            }
            finally{app.Shutdown();}
        }
    }
}
