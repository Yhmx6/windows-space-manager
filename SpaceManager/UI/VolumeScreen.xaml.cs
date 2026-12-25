using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    public partial class VolumeScreen : UserControl
    {
        internal readonly DiskCanvas Map=new DiskCanvas();
        internal MainWindow Host;
        internal HomeView Home;
        internal string Selected="";
        internal string Level="";
        private bool tail,rendered;
        private int first;
        private string priorFingerprint="";
        private readonly DispatcherTimer delay=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(145) };
        internal Volume Drive=>Host?.Data.Drive(Selected);
        internal bool Searching=>SearchPanel.Visibility==Visibility.Visible;
        internal MapButton FilesButton,RefreshButton,SearchButton,OptionButton;
        public VolumeScreen()
        {
            InitializeComponent();
            Space.Children.Add(Map);
            SetupDensity();
            Map.LayoutUpdated+=OnFrostLayout;
            Map.ArtChanged+=()=>{frostTimer.Stop();frostTimer.Start();};
            Unloaded+=(s,e)=>{frostTimer.Stop();refit.Stop();StopObjectPage();};
            frostTimer.Tick+=(s,e)=>{frostTimer.Stop();UpdateGlass();};
            delay.Tick+=(s,e)=>{delay.Stop();if(Searching && IsVisible)Render(false);};
        }
        private readonly DispatcherTimer frostTimer=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(85)};
        private string currentFrame="";
        private void OnFrostLayout(object sender,EventArgs e)
        {
            if(!IsVisible)return;
            string id=Map.Layer?.GetHashCode()+"|"+ActualWidth+"|"+ActualHeight+"|"+Comparing+"|"+Desk.Dark;
            if(id==currentFrame)return;
            currentFrame=id;
            UpdateGlass();
            frostTimer.Stop();frostTimer.Start();
        }
        private void UpdateGlass()
        {
            Diffused.Visibility=Ui.Show(!Comparing && !SystemParameters.HighContrast);
            Diffused.Opacity=Analysis==null?1:(Desk.Dark?.15:.095);
            if(Analysis==null && IsVisible && Map.IsVisible && Diffused.IsVisible)Diffused.Sample(Map);
        }
        internal void Attach(MainWindow host,HomeView home)
        {
            Host=host;Home=home;
            Selected=host.Db.Get("activeVolume");
            density=ReadDensity(host.Db);
            BuildControls();
            Map.Connect=Connect;
            Map.Open=Open;
            Map.Reconcile=()=>OpenStatus(this,new RoutedEventArgs());
            Host.Shade.IsVisibleChanged+=(s,e)=>{if(!Host.Shade.IsVisible)QueueRefit();};
            ThemeChanged();
        }
        internal void ThemeChanged()
        {
            Board.Background=Desk.Paper;
            Separator.Background=Brush(Desk.Dark?"#50A4AAB3":"#496F7A8E");
            Board.Resources["HeaderSurface"]=Brush(Desk.Dark?"#E0131519":"#DCFAFBFC");
            FileAccessBar.Children.OfType<MapButton>().ToList().ForEach(b=>b.InvalidateVisual());
            SearchPanel.Background=Desk.Paper;
            SearchHint.Foreground=Loupe.Foreground=Usage.Foreground=Desk.Dim;
            Find.Background=Desk.Paper;
            Find.Foreground=Find.CaretBrush=Desk.Ink;
            foreach(var button in Actions.Children.OfType<MapButton>())button.InvalidateVisual();
            foreach(var button in CloseSearch.Children.OfType<MapButton>())button.InvalidateVisual();
            if(rendered)Reload();
        }
        internal void Reload()
        {
            if (Host==null) return;
            if(Searching)delay.Stop();
            var data=Host.Data;
            if (!IsCombined && (Drive==null || !rendered && !Drive.Online))
                Selected=data.Volumes.FirstOrDefault(d=>d.Online && d.Name=="C:")?.Id ?? data.Volumes.FirstOrDefault(d=>d.Online)?.Id??data.Volumes.FirstOrDefault()?.Id??"";
            int pos=data.Volumes.FindIndex(d=>d.Id==Selected);
            if(pos>=0&&(pos<first||pos>=first+3))first=pos/3*3;
            first=Math.Min(first,Math.Max(0,(data.Volumes.Count-1)/3*3));
            BuildTabs();
            if(comparison.Visibility==Visibility.Visible){RefreshComparison();return;}
            string fingerprint=data.Saved+"|"+data.Apps.Count+"|"+Selected;
            Render(priorFingerprint!=fingerprint);
            priorFingerprint=fingerprint;
            rendered=true;
        }
        internal void SelectDrive(string id)
        {
            if(id!=EveryDisk && Host.Data.Drive(id)==null)return;
            if(comparison.Visibility==Visibility.Visible)EndComparison(false);
            // 程序显式定位、再按当前盘签时回到根。跨盘点击的恢复由 SwitchTab 负责。
            CloseAnalysis();
            Find.Clear();delay.Stop();
            savedDisk=mapFocus=null;mapPage=0;
            Selected=id;Level="";tail=false;
            Host.Db.Set("activeVolume",Selected);
            Reload();
        }
        internal void RefreshNumbers()
        {
            if(Host==null)return;
            foreach(var tab in DiskTabs.Children.OfType<MapButton>())tab.InvalidateVisual();
            if (Comparing)
            {
                ComparisonUsage();
                foreach(var canvas in compareMaps)
                {
                    var disk=Host.Data.Drive(canvas.Data.Disk.Id);
                    if(disk!=null)canvas.Patch(new DriveData(disk,Host.Data,Host.Prefs),"");
                }
                return;
            }
            if(IsCombined && !Searching && Analysis==null && Map.Data!=null)
            {
                // 周期容量刷新只更新总数。增量发布或用户扫描后再合并一次分类。
                var volumes=DriveData.Online(Host.Data);
                var virtualDisk=Map.Data.Disk;
                if(virtualDisk.Id==EveryDisk)
                {
                    virtualDisk.Total=volumes.Sum(x=>x.Total);
                    virtualDisk.Free=volumes.Sum(x=>x.WholeVolumeKnown?x.Free:x.Available);
                    virtualDisk.Available=volumes.Sum(x=>x.Available);
                }
            }
            // 预留量来自卷读数，未发生文件事件时也可能变化。分类图与右侧用量必须同时更新。
            if(!Comparing && !Searching && Analysis==null && Map.Data!=null)
            {
                if((Level=="" || Level==Kind.System) && Map.Data.ReserveChanged())
                {Render(false);return;}
            }
            Map.RefreshValues();UpdateUsage();
        }
        internal void Render(bool animate)
        {
            if(Host==null)return;
            var data=ScopeData();
            if(Searching && Host.Data.Volumes.Any(x=>x.Generation>0))
            {
                if(Analysis?.Mode!="search")Browse(new NavFrame{Mode="search",Label="搜索结果",Query=Find.Text,Volume=Selected});
                else
                {
                    if(Analysis.Query!=Find.Text){Analysis.Page=0;Analysis.Focus="";Analysis.Query=Find.Text;}
                    RefreshAnalysis();
                }
                return;
            }
            if(Analysis!=null && !Searching) { RefreshAnalysis();return; }
            if(!Searching && data!=null && Kind.Paged(Level))
            {
                ShowObjects(data,animate);return;
            }
            StopObjectPage();
            Map.PageObjects=null;Map.PageNote="";PageStrip.MinHeight=0;PageStrip.Margin=new Thickness();
            OverviewLinks.Visibility=Visibility.Visible;PageSteps.Visibility=LocationsMode.Visibility=DensityTools.Visibility=Visibility.Collapsed;
            if(data?.Group(Level)==null){Level="";tail=false;}
            string key=Find.Text.Trim();
            List<SpaceLeaf> matches=null;
            if(Searching && key.Length>0)
            {
                matches=Host.Data.Apps.Select(a=>new AppRow(a,Host.Data,Host.Prefs.TryGetValue(a.Id,out var p)?p:null,null,null,false))
                    .Where(r=>r.FullText.IndexOf(key,StringComparison.OrdinalIgnoreCase)>=0)
                    .OrderByDescending(r=>r.Bytes).ThenBy(r=>r.Name).Select(r=>SpaceLeaf.FromApp(r,true)).ToList();
            }
            Map.Bind(data,Level,tail,matches,key,animate&&!Host.IsTest&&!Host.Db.Flag("disableMotion")&&SystemParameters.ClientAreaAnimation);
            tail=Map.Remainder!=null;
            if(Diffused.Opacity!=1)UpdateGlass();
            UpdateTrail();
            if (!Searching) Focusable=true;
        }
        internal void Open(SpaceNode n)
        {
            if(n.Leaf!=null && Map.Group!=null && !Searching && Kind.Paged(n.Leaf.Category))
            {
                var tile=Map.Tiles.FirstOrDefault(t=>t.Node==n);
                if(tile!=null)RememberTile(tile);
                Host.ShowObject(n.Leaf,Selected);
                return;
            }
            if(n.Leaf?.App is AppRow r){Host.InspectApp(r.App);return;}
            if(n.Leaf?.Source is StoragePart location)
            {
                string source=IsCombined?n.Leaf.Origin:Selected;
                var actual=Host.Data.Drive(source);
                if(actual?.Online!=true && IsCombined){Host.Toast("原磁盘已离线，请重新查看汇总。");return;}
                if(actual?.Generation>0)
                {
                    Browse(new NavFrame{Volume=source,Path=location.Path,Category=location.Kind,Owner=location.Owner,
                        Mode=location.Path==""?"places":"folder",Bytes=location.Bytes,Label=location.Title});
                    return;
                }
                if(actual==null || string.IsNullOrEmpty(location.Path)) {Host.ScanReport();return;}
                Browse(new NavFrame { Volume=source, Path=location.Path, Category=location.Kind, Bytes=location.Bytes });
                return;
            }
            if(n.Key=="tail"){tail=true;Render(false);return;}
            if(IsCombined && (n.Name==Kind.Residual || n.Leaf!=null)){ShowDisks(false);return;}
            if(Drive?.Legacy==true && (n.Name==DiskBreakdown.Other || n.Leaf?.Id=="legacy:other")){Host.ShowBalance(Drive);return;}
            if(n.Name==Kind.Residual && Map.Overview)
            {
                if(Drive?.Generation>0 || Drive?.Legacy==true || Drive?.Supported!=true)Host.ShowBalance(Drive);else ShowPendingScan();
                return;
            }
            if(n.IsGroup && Map.Overview)
            {
                Level=n.Name;tail=false;Render(true);
                return;
            }
            Host.ScanReport();
        }
        internal void OfferScan()
        {
            if(Host.Current==PageId.Home && Host.Data.Volumes.Any(x=>x.Supported))ShowPendingScan();
        }
        internal bool Back()
        {
            if(Comparing){EndComparison();return true;}
            if(Searching){DismissSearch();return true;}
            if(Analysis!=null){PopAnalysis();return true;}
            if(tail){tail=false;Render(true);return true;}
            if(Level!=""){Level="";Render(true);return true;}
            return false;
        }
        private void UpdateTrail()
        {
            BackButton.Visibility=Ui.Show(Analysis!=null || Level!="" || tail);
            Trail.Children.Clear();
            string disk=IsCombined?"全部磁盘":Drive?.Name??"磁盘";
            void Add(string label,Action jump)
            {
                double width=Math.Min(260,new FormattedText(label,Info.Display,FlowDirection.LeftToRight,Strong,13,Desk.Ink,VisualTreeHelper.GetDpi(this).PixelsPerDip).Width+7);
                var b=new MapButton{Width=width,Height=25,Cursor=jump==null?Cursors.Arrow:Cursors.Hand,IsTabStop=jump!=null};
                b.Describe(label,jump==null?label:"返回 "+label);
                b.Draw=(dc,w,h,p)=>Write(dc,label,1,h/2,w-1,13,jump==null?Desk.Ink:b.IsMouseOver?Desk.Focus:Desk.Dim,p,jump==null?Strong:Body);
                if(jump!=null)b.Click+=(s,e)=>jump();
                Trail.Children.Add(b);
            }
            void Chevron()
            {
                var t=Ui.Glyph("\uE76C",10).Gap(0,0,4,10);t.Foreground=Desk.Dim;
                Trail.Children.Add(t);
            }
            Add(disk,Level!=""?(Action)(()=>{Level="";tail=false;Render(true);}):null);
            Chevron();
            Add(Level==""?"空间概览":Kind.Display(Level),tail?(Action)(()=>Back()):null);
            if(tail){Chevron();Add(Map.Remainder?.Name??"其他",null);}
            UpdateUsage();
        }
        private void UpdateUsage()
        {
            var d=Drive;
            SpaceTools.Visibility=Ui.Show(Analysis==null && !Comparing && !Searching);
            if(IsCombined)
            {
                var totals=Map.Data?.Disk.Id==EveryDisk?Map.Data:new DriveData(Host.Data,Host.Prefs);
                Usage.Text=totals.Included+" 块在线"+(totals.Missing>0?"  ·  未计入 "+totals.Missing+" 块":"")+
                    (totals.Unindexed+totals.Old>0?"  ·  "+(totals.Unindexed+totals.Old)+" 块待扫描":totals.Limited>0?"  ·  部分待核对":"  ·  合计用量");
                Usage.ToolTip=UsageButton.ToolTip="按卷去重，离线和容量未知的磁盘不计入。点击查看各盘状态。";
                UpdateCaption(totals.Disk);return;
            }
            UpdateCaption(d);
            Usage.Text=d==null?"暂无磁盘":!d.Online?"离线  ·  上次扫描 "+Info.Time(d.LastScan):
                d.Total<=0?"容量未知":"已用 "+Desk.Amount(d.Used)+" / "+Desk.Amount(d.Total);
            if(d?.Legacy==true) Usage.Text=(d.Online?"":"离线  ·  ")+"旧版汇总  ·  "+(d.SummaryTime?.ToLocalTime().ToString("MM-dd HH:mm")??"日期未知")+"  ·  等待建立索引";
            else if(d?.Online==true && d.Generation==0 && d.IndexError!=null)
                Usage.Text=d.Name+" 索引未完成  ·  按 F5 补齐";
            if(d?.Online==true && d.Generation>0)
            {
                if (!d.WholeVolumeKnown) Usage.Text="当前账户可用 "+Desk.Amount(d.Available);
                string status=d.Difference<(UsageSplit.ReserveOf(d)??0)?"计量不一致":d.IndexError!=null?"读不到上次结果":!string.IsNullOrEmpty(d.CheckNote)?d.CheckNote:d.NeedsCheck?"数据可能已过时":d.LastScan?.ToLocalTime().ToString("HH:mm")+" 核对";
                Usage.Text=(!d.WholeVolumeKnown?Usage.Text+"  ·  ":"用量详情  ·  ")+status;
            }
            Usage.ToolTip=(Map.Group?.Bytes!=null?Kind.Display(Level)+"合计 "+Desk.Amount(Map.Group.Bytes)+"\n":"")+
                (Map.Data?.Stale==true?"读数已变化，请重新扫描。\n":"")+
                (d?.IndexError??(d?.Whole==true?"已细分本盘":"选择扫描本盘以建立索引"))+
                (d?.LastSeen>0?"\n卷空间更新 "+new DateTime(d.LastSeen,DateTimeKind.Utc).ToLocalTime().ToString("HH:mm:ss"):"")+
                "\n"+(d?.LastScan==null?"尚未核算":"上次扫描 "+Info.Time(d.LastScan));
            UsageButton.ToolTip = Usage.ToolTip+"\n查看构成与原始字节";
        }
        internal void ShowSearch()
        {
            if(Comparing)EndComparison();
            if(Analysis?.Mode=="search"){Find.Focus();Find.SelectAll();return;}
            if(Analysis!=null) { ReadingArea.Visibility=Visibility.Collapsed;Space.Visibility=Visibility.Visible; }
            if(Host.Data.Volumes.Any(x=>x.Generation>0))Find.Clear();
            SearchPanel.Visibility=Visibility.Visible;
            if(Host.Data.Volumes.Any(x=>x.Generation>0))Render(false);
            Find.Focus();Find.SelectAll();
        }
        private void DismissSearch(bool render=true)
        {
            SearchPanel.Visibility=Visibility.Collapsed;
            delay.Stop();Find.Clear();
            if(Analysis?.Mode=="search")
            {
                if(render)PopAnalysis();else CloseAnalysis();
            }
            else if(render) Render(false);
            SearchButton.Focus();
        }
        private void SearchEdited(object sender,TextChangedEventArgs e)
        {
            if(SearchHint==null)return;
            SearchHint.Visibility=Ui.Show(Find.Text.Length==0);
            delay.Stop();
            if(Searching)delay.Start();
        }
        private void SearchKey(object s,KeyEventArgs e)
        {
            if(e.Key!=Key.Enter)return;
            delay.Stop();
            if(Analysis?.Mode=="search")
            {
                if(Analysis.Query!=Find.Text)Render(false);
                else if(VisiblePage?.Total==1)OpenRow(VisiblePage.Items[0]);
                else Ui.FindChild<Button>(ReadingArea)?.Focus();
                e.Handled=true;return;
            }
            Render(false);
            if(Map.Results?.Count==1) Host.InspectApp(Map.Results[0].App.App);
            else Map.Tiles.FirstOrDefault()?.Focus();
            e.Handled=true;
        }
        private void OnKeys(object s,KeyEventArgs e)
        {
            if(Host?.Shade.IsVisible==true || e.Handled) return;
            if(DensityKey(e))return;
            if(expanded && Map.Expanded!=null && Analysis==null && !Searching && !Comparing && Map.Expanded.OnNavigation(e.Key))
            { e.Handled=true;return; }
            if(Analysis==null && PageSteps.IsVisible && (e.Key==Key.PageDown||e.Key==Key.PageUp))
            {StepObjects(e.Key==Key.PageDown?1:-1);e.Handled=true;return;}
            if(Analysis!=null && (e.Key==Key.PageDown||e.Key==Key.PageUp))
            {PageOffset(e.Key==Key.PageDown?1:-1);e.Handled=true;return;}
            if(e.Key==Key.Escape)e.Handled=Back();
        }
        private void BackClicked(object sender,RoutedEventArgs e)=>Host.TryBack();
        private void LayoutChanged(object sender,SizeChangedEventArgs e)
        {
            AllDisks.Width=ActualWidth<880?79:102;
            MoreTools.Content=ActualWidth<870?"更多":"更多分析";
            MoveLink.Content=ActualWidth<870?"可迁移":"可迁移资料";
            HeaderRow.Height=new GridLength(ActualHeight<600?54:62);
            double gap=ActualWidth<900?8:14;
            Space.Margin=new Thickness(gap,5,gap,gap);
            TitleStrip.Margin=new Thickness(gap-2,1,gap,ActualHeight<600?5:7);
            AddressLine.Margin=new Thickness(gap+3,0,153,0);
            Brand.Visibility=Visibility.Collapsed;
            Usage.MaxWidth=ActualWidth<960?186:ActualWidth<1140?240:310;
            if(Host!=null)
            {
                ResizeTabs();ResizeAnalysis();
                QueueRefit();
            }
        }
    }
}

