using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class HomeView : UserControl, ISpaceView
    {
        private readonly MainWindow host;
        private bool changing = true;
        internal bool IsMap => host.Current==PageId.Home;
        private readonly DispatcherTimer filterDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        private readonly DispatcherTimer resizeDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        private readonly Dictionary<string, double> scroll = new Dictionary<string, double>(Info.CI);
        private string lastScope = "";
        private Point pressed;
        private Installed heldApp;
        private bool draggingApp;

        private string ActiveVolume=>host.Scope??"";
        private string Limit=>Kind.FromDisplay(FilterBox.SelectedItem as string??Kind.App);
        private bool Software=>Limit is Kind.App or Kind.Game;
        private string Sorting=>SortBox.SelectedItem as string??"占用降序";
        private AppRow heldLocation;
        internal HomeView(MainWindow owner)
        {
            host = owner;
            InitializeComponent();
            FilterBox.ItemsSource=Kind.Main.Select(Kind.Display).ToArray();
            FilterBox.SelectedIndex=0;
            SortBox.ItemsSource=new[]{"占用降序","占用升序","按名称排序","按使用时长","按最近记录"};
            SortBox.SelectedIndex = 0;
            Surface.Attach(host,this);
            SetupLiveView();
            filterDelay.Tick += (s, e) => { filterDelay.Stop(); if (IsVisible) { scroll.Clear(); RenderRows(false); } };
            resizeDelay.Tick += (s, e) => { resizeDelay.Stop(); if (IsVisible) { ApplySizes(); RefreshDriveNumbers(); } };
            changing = false;
        }
        public void Reload()
        {
            if(host.Data.Drive(ActiveVolume)==null)host.Scope="";
            ApplySizes();
            RefreshDriveNumbers();
            RenderRows();
        }
        private async void RefreshHistoryClick(object sender,RoutedEventArgs e)
        {
            await host.LoadHistory(true);
            UpdateHistoryStatus();
        }
        internal void UpdateHistoryStatus()
        {
            UsageStatus.Visibility=ReadUsage.Visibility=Ui.Show(Software);
            UsageStatus.Text=host.History.Status;
            UsageStatus.ToolTip=host.History.Issue!=""?host.History.Issue:"两页共用当前账户的同一批 Windows 记录。";
            ReadUsage.IsEnabled=!host.History.Loading;
        }
        internal void HistoryUpdated()
        {
            if(!Software)return;
            UpdateHistoryStatus();
            bool reorder=false;
            foreach(AppRow row in Rows.Items)reorder|=row.UpdateUsage(host.History,host.Prefs);
            if(reorder && Sorting is "按最近记录" or "按使用时长" && host.Current==PageId.Apps)
                RenderRows();
        }
        public void Tick() { }
        public void FocusSearch()
        {
            if(IsMap) {Surface.ShowSearch();return;}
            FindBox.Focus();FindBox.SelectAll();
        }
        internal void ChooseCategory(string category)
        {
            if(!Kind.Personal(category))return;
            changing=true;
            FilterBox.SelectedItem=Kind.Display(category);
            FindBox.Clear();filterDelay.Stop();
            changing=false;
            if(IsMap)host.Navigate(PageId.Apps);
            else RenderRows(false);
        }
        internal void RefreshList()
        {
            if(Software){_=host.LoadHistory(true);_=host.Scan(false);}
            else if(ActiveVolume=="")_=host.RefreshAll();
            else _=host.RefreshDisk(host.Data.Drive(ActiveVolume));
        }
        private void Resized(object s, SizeChangedEventArgs e)
        {
            if (changing)
                return;
            resizeDelay.Stop();
            resizeDelay.Start();
        }
        private void ApplySizes()
        {
            if(host.Current is not (PageId.Home or PageId.Apps))return;
            bool canvas=IsMap;
            host.UseCanvas(canvas);
            Surface.Visibility = Ui.Show(canvas);
            ListBar.Visibility=Tools.Visibility=FootPanel.Visibility=Ui.Show(!canvas);
            Table.Visibility=Ui.Show(!canvas);
            bool tight = ActualWidth > 0 && ActualWidth < 860;
            bool low = ActualHeight > 0 && ActualHeight < 631;
            SortBox.Width=tight?127:150;
            Tools.Margin=new Thickness(0,0,0,low?8:13);
            Summary.FontSize=tight?12:13;
            FilterBox.Width=tight?145:174;
            DriveScroll.Margin = new Thickness(0, low ? 11 : 19, 0, low ? 11 : 17);
            Heading.FontSize = low ? 23 : 26;
        }
        private double DisplayWidth => ActualWidth > 60 ? ActualWidth : Math.Max(650, host.Width - 256);
        internal void RefreshDriveNumbers()
        {
            if (host == null)
                return;
            var volumes = host.Data.Volumes;
            if (IsMap)
            {
                DriveScroll.Visibility = Visibility.Collapsed;
                Surface.RefreshNumbers();
                return;
            }
            if (volumes.Count == 0)
            {
                DriveScroll.Visibility = Visibility.Collapsed;
                return;
            }
            DriveScroll.Visibility = Visibility.Visible;
            var left = Ui.FindChild<ScrollViewer>(Disks)?.HorizontalOffset ?? DriveScroll.HorizontalOffset;
            Disks.Children.Clear();Disks.ColumnDefinitions.Clear();
            int n = volumes.Count;
            bool low = ActualHeight > 0 && ActualHeight < 631;
            DriveScroll.HorizontalScrollBarVisibility=n<=3?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto;
            double allWidth=DisplayWidth<900?88:110;
            double gap=DisplayWidth<900?6:10;
            Disks.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(allWidth+gap)});
            for(int column=0;column<n;column++)
                Disks.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=n>3?205:0});
            var all=Ui.Btn("全部磁盘",()=>ChooseDrive(""),ActiveVolume==""?"Primary":"Flat");
            all.Width=allWidth;all.Padding=new Thickness(3,0,3,0);
            all.VerticalAlignment=VerticalAlignment.Stretch;
            all.Margin=new Thickness(0,0,gap,0);
            all.ToolTip="显示所有磁盘的当前分类";
            all.AddTo(Disks);
            int index = 0;
            foreach (var v in volumes)
            {
                bool selected=v.Id==ActiveVolume;
                var color = v.Online ? Ui.DriveColor(v.Name) : Ui.Color("#819499");
                var stack = new StackPanel();
                var titleLabel=Ui.Text(v.Name+"  "+Desk.Label(v),"SectionTitle","Ink",low?13:15);
                titleLabel.TextTrimming=TextTrimming.CharacterEllipsis;titleLabel.TextWrapping=TextWrapping.NoWrap;
                var title = Ui.Pair(titleLabel,
                    Ui.Text(v.Online ? v.Total > 0 ? ((double)v.Used / v.Total).ToString("P0", Info.Display) + " 已用" : "未知" : "已离线", "Hint", v.Online && v.Total > 0 && v.Used / (double)v.Total > .9 ? "#AD5D2D" : "Dim", 12));
                title.AddTo(stack);
                Ui.Meter(v.Total == 0 ? 0 : (double)v.Used / v.Total, color, low ? 5 : 6).Gap(low ? 8 : 12, low ? 6 : 9).AddTo(stack);
                var footer = Ui.Pair(Ui.Text(v.Online ? Info.Bytes(v.Available) + " 可用" : "上次记录", "Hint", v.Online ? "Sub" : "Dim", 12.5),
                    Ui.Text("共 " + Info.Bytes(v.Total), "Hint", "Dim", 12.5));
                footer.AddTo(stack);
                var b = new Button
                {
                    Content = stack,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(low?9:14,low?9:12,low?9:14,low?9:12),
                    Margin = new Thickness(0, 0, ++index < n ? gap : 0, 0),
                    Background = Ui.Color(selected ? "#EBF7F2" : "Paper"),
                    BorderBrush = selected ? Ui.Color("#2F9B86") : Ui.Color("Edge"),
                    Style = Ui.Style("Flat")
                };
                System.Windows.Automation.AutomationProperties.SetName(b, "只看 "+v.Name+" 上的内容");
                b.ToolTip = v.Name + "  " + v.Format + "   ·   " + (v.Online ? "已用 " + Info.Bytes(v.Used) + "，点击查看本盘当前分类" : "离线数据仅供参考");
                b.Click += (s, e) => ChooseDrive(v.Id);
                b.AllowDrop = true;
                b.DragOver += AppOver;
                b.Drop += AppDetailsDrop;
                Grid.SetColumn(b,index);
                b.AddTo(Disks);
            }
            if (left > 0)
                DriveScroll.ScrollToHorizontalOffset(left);
        }
        private List<AppRow> For(string volume)
        {
            string category=Limit;
            var rows=new List<AppRow>();
            var known=new HashSet<string>(host.Data.Apps.Select(a=>a.Id),Info.CI);
            if(Software)
                foreach(var app in host.Data.Apps.Where(a=>a.On(volume)))
                {
                    host.Prefs.TryGetValue(app.Id,out var pref);
                    if(AppPurpose.Resolve(app,pref).Name==category)
                        rows.Add(new AppRow(app,host.Data,pref,volume,host.History.Find(app.Id),host.History.Loaded));
                }
            // 扫描识别但没有卸载登记的应用和游戏也要在管理页可见。仅有文件归属的对象不进入使用统计。
            foreach(var disk in host.Data.Volumes.Where(d=>volume==""?d.Online:d.Id==volume))
            {
                if(disk.Generation>0)
                {
                    foreach(var part in disk.Breakdown.Where(p=>p.Kind==category && p.Bytes>0))
                    {
                        if(Software && known.Contains(part.Owner))continue;
                        var summary=new SpaceLeaf{Id=part.Owner,Name=part.Title,Source=part,Bytes=part.Bytes,Category=part.Kind};
                        rows.Add(new AppRow(disk,summary,host.History.Find(part.Owner),host.Data));
                    }
                    continue;
                }
                var group=new DriveData(disk,host.Data,host.Prefs).Group(category);
                if(group==null)continue;
                foreach(var leaf in group.Items)
                {
                    if(leaf.Source is not StoragePart part || Software && known.Contains(part.Owner))continue;
                    rows.Add(new AppRow(disk,leaf,host.History.Find(part.Owner),host.Data));
                }
            }
            if(volume=="")
            {
                // 只归并跨盘的稳定标识，多个入口共用一份累计使用记录。
                foreach(var bucket in rows.Where(r=>ObjectAccount.CanUnify(r.Location))
                    .GroupBy(r=>r.Location.Owner,Info.CI).Where(g=>g.Count()>1).ToArray())
                {
                    var parts=bucket.ToArray();
                    var first=parts[0].Location.Copy();
                    first.Bytes=parts.Sum(r=>r.Location.Bytes);first.Files=parts.Sum(r=>r.Location.Files);first.Path="";
                    foreach(var item in parts)rows.Remove(item);
                    var combined=new Volume{Id=VolumeScreen.EveryDisk,Root=string.Join("、",parts.Select(r=>r.DriveLabel).Distinct()),Online=true};
                    rows.Add(new AppRow(combined,new SpaceLeaf{Id=first.Owner,Category=first.Kind,Bytes=first.Bytes,
                        Name=first.Title,Source=first},host.History.Find(first.Owner),host.Data));
                }
            }
            if(Software)foreach(var row in rows)row.UpdateUsage(host.History,host.Prefs);
            string search=FindBox.Text.Trim();
            var filtered=rows.Where(r=>search=="" || r.FullText.IndexOf(search,StringComparison.CurrentCultureIgnoreCase)>=0);
            return (Sorting switch
            {
                "占用升序"=>filtered.OrderByDescending(x=>x.Bytes.HasValue).ThenBy(x=>x.Bytes).ThenBy(x=>x.Name),
                "按名称排序"=>filtered.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase),
                "按最近记录"=>filtered.OrderByDescending(x=>x.Latest).ThenBy(x=>x.Name,Info.CI).ThenBy(x=>x.OwnerId,Info.CI),
                "按使用时长"=>filtered.OrderByDescending(x=>x.UseMs).ThenByDescending(x=>x.Latest).ThenBy(x=>x.Name,Info.CI).ThenBy(x=>x.OwnerId,Info.CI),
                _=>filtered.OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Name)
            }).ToList();
        }
        private void RenderRows(bool keep=true)
        {
            if(changing||host.History==null||host.Current is not (PageId.Home or PageId.Apps))return;
            if(keep)SaveListSpot();
            ApplySizes();
            if(IsMap)
            {
                lastScope="";Surface.Reload();return;
            }
            if(Software && !host.History.Loaded && !host.History.Loading)_=host.LoadHistory();
            UpdateHistoryStatus();
            if(Software!=(SortBox.Items.Count==5))
            {
                changing=true;
                int choice=SortBox.SelectedIndex;
                SortBox.ItemsSource=Software ? new[]{"占用降序","占用升序","按名称排序","按使用时长","按最近记录"} : new[]{"占用降序","占用升序","按名称排序"};
                SortBox.SelectedIndex=choice>=0 && choice<SortBox.Items.Count?choice:0;
                changing=false;
            }
            string vol=ActiveVolume;
            var drive=host.Data.Drive(vol);
            var items=For(vol);
            string caption=Kind.Display(Limit);
            Heading.Text="应用管理";
            Portable.Visibility=Ui.Show(Software);
            StartLabel.Text=Software?"扫描应用":drive!=null?"扫描本盘":"扫描全部磁盘";
            Start.ToolTip=Software?"更新应用登记、已知位置和使用历史  F5":"扫描选中范围并更新文件分类  F5";
            ExploreDrive.Visibility=Ui.Show(drive?.Supported==true && ActualWidth>780);
            int sourceCount=host.Data.Volumes.Count(d=>d.Online && d.Generation>0);
            Summary.Text=(vol==""?"全部磁盘":drive?.Name??"磁盘")+"   ·   "+caption+"   ·   "+items.Count.ToString("N0")+" 项";
            if(!Software && sourceCount==0)Summary.Text+="   ·   扫描后显示更多资料";
            NameCaption.Text=Software?caption+"名称":"名称";
            DurationCaption.Text=Software?"累计前台时间":"文件数";
            DurationCaption.ToolTip=Software?"Windows 记录的累计前台时间，可能包含空闲时间。没有可靠数据时显示暂无记录。":"此分类在该位置计入的文件数量";
            AmountCaption.Text=vol==""?"已核实占用":"本盘占用";
            bool sameScope=lastScope==vol+"|"+Limit;
            lastScope=vol+"|"+Limit;
            string prior=keep?(Rows.SelectedItem as AppRow)?.Id:null;
            // 排序变化时按首个可见对象校正像素偏移，同一列表仅更新历史则保留原容器。
            double targetY=keep && scroll.TryGetValue(lastScope,out var saved)?saved:0;
            if(sameScope && targetY>0 && Rows.IsVisible && Ui.FindChild<ScrollViewer>(Rows) is ScrollViewer viewer &&
                Ui.FindChild<VirtualizingStackPanel>(Rows) is VirtualizingStackPanel list)
            {
                foreach(var cell in list.Children.OfType<ListBoxItem>().Where(c=>c.IsVisible && c.DataContext is AppRow)
                    .OrderBy(c=>c.TranslatePoint(new Point(),viewer).Y))
                {
                    double top=cell.TranslatePoint(new Point(),viewer).Y;
                    if(top+cell.ActualHeight<=.5 || top>=viewer.ActualHeight)continue;
                    int old=Rows.ItemContainerGenerator.IndexFromContainer(cell);
                    int next=items.FindIndex(x=>Info.CI.Equals(x.Id,((AppRow)cell.DataContext).Id));
                    if(old<0||next<0)continue;
                    targetY=Math.Max(0,targetY+(next-old)*cell.ActualHeight);
                    break;
                }
            }
            Rows.ItemsSource=items;
            if(prior!=null)Rows.SelectedItem=items.FirstOrDefault(x=>x.Id==prior);
            EmptyBox.Visibility=Ui.Show(items.Count==0);
            EmptyTitle.Text=host.Busy?"正在更新…":"暂无匹配的"+caption;
            EmptyNote.Text=FindBox.Text.Trim()!=""?"试试其他关键词":Software?"点击“扫描应用”更新登记，或切换磁盘查看":"扫描磁盘后，已识别的内容会显示在这里";
            RestoreY(Rows,targetY);
            int known=items.Count(x=>x.Bytes.HasValue);
            Foot.Text=(drive?.Online==false?"上次记录":"已统计")+"   "+(known>0?Info.Bytes(items.Sum(x=>x.Bytes??0)):"—")+
                (items.Count>known?"   ·   "+(items.Count-known)+" 项暂无容量":"")+
                (Software?"   ·   时长跨盘共用":"");
            Foot.ToolTip=Software?"使用时长可能包含空闲时间。没有可靠记录时显示暂无记录。":"按当前分类计量，同一个文件只计入一次。";
        }
        internal void ShowApplicationMenu(AppRow row)=>OpenRowMenu(row);
        internal void ShowScanOptions(Button b)=>ScanMenu(b,new RoutedEventArgs());
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(!e.Handled && e.Key==Key.Escape && IsMap && Surface.Back())e.Handled=true;
            base.OnKeyDown(e);
        }
        private void SearchKey(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Enter && Rows.Items.Count==1 && Rows.Items[0] is AppRow row)
            {InspectRow(row);e.Handled=true;}
        }
        private void RestoreY(ListBox list, double y)
        {
            var context = list.ItemsSource;
            list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (list.IsLoaded && list.IsVisible && ReferenceEquals(context, list.ItemsSource))
                    Ui.FindChild<ScrollViewer>(list)?.ScrollToVerticalOffset(y);
            }));
        }
        internal void SaveListSpot()
        {
            if (Table.IsVisible && lastScope != "" && Ui.FindChild<ScrollViewer>(Rows) is ScrollViewer sv)
                scroll[lastScope] = sv.VerticalOffset;
        }
        internal void ChooseDrive(string id)
        {
            if(!string.IsNullOrEmpty(id) && host.Data.Drive(id)==null)return;
            SaveListSpot();
            host.Scope=id??"";
            if(IsMap){Surface.SelectDrive(host.Scope==""?VolumeScreen.EveryDisk:host.Scope);return;}
            RefreshDriveNumbers();RenderRows();
        }
        private void InspectRow(AppRow row)
        {
            if(row?.Location==null){if(row?.App!=null)host.InspectApp(row.App);return;}
            if(row.VolumeId==VolumeScreen.EveryDisk)
            {
                host.Navigate(PageId.Home);Surface.SelectDrive(VolumeScreen.EveryDisk);
                Surface.Level=row.Location.Kind;Surface.Render(false);
                var leaf=Surface.Map.Group?.Items.FirstOrDefault(x=>x.Id==row.Location.Owner);
                if(leaf!=null)host.ShowObject(leaf,VolumeScreen.EveryDisk);
                return;
            }
            var disk=host.Data.Drive(row.VolumeId);
            if(disk==null || !disk.Online){host.Toast("该磁盘当前不可用。");return;}
            host.Navigate(PageId.Home);
            Surface.SelectDrive(disk.Id);
            Surface.Level=row.Location.Kind;Surface.Render(false);
            Surface.Open(SpaceNode.One(new SpaceLeaf{Id=row.Location.Owner,Name=row.Name,Category=row.Location.Kind,
                Bytes=row.Bytes,Source=row.Location}));
        }
        private void Explore(object sender, RoutedEventArgs e)
        {
            var volume = host.Data.Drive(host.Scope);
            if (volume != null && volume.Supported)
                host.OpenFiles(volume.Root);
        }
        private void SearchChanged(object sender, TextChangedEventArgs e)
        {
            if (PlaceHolder == null)
                return;
            PlaceHolder.Visibility = Ui.Show(FindBox.Text.Length == 0);
            ClearSearch.Visibility = Ui.Show(FindBox.Text.Length > 0);
            if (changing)
                return;
            filterDelay.Stop();
            filterDelay.Start();
        }
        private void ClearFind(object s, RoutedEventArgs e)
        {
            FindBox.Clear();
            FocusSearch();
        }
        private void FilterChanged(object s, SelectionChangedEventArgs e)
        {
            if (!changing)
            {
                scroll.Clear();
                RenderRows(false);
            }
        }
        private void OpenRow(object s, MouseButtonEventArgs e)
        {
            if(!draggingApp && Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is AppRow row &&
                (heldApp?.Id==row.Id||heldLocation==row))InspectRow(row);
            heldApp=null;heldLocation=null;
        }
        private void StartAppDrag(object sender, MouseButtonEventArgs e)
        {
            pressed = e.GetPosition(this);
            var selected=Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext as AppRow;
            heldApp=selected?.App;heldLocation=selected?.Location!=null?selected:null;
        }
        private void MoveAppDrag(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || heldApp == null || draggingApp)
                return;
            var delta = e.GetPosition(this) - pressed;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            draggingApp = true;
            AppDrop.Visibility = Visibility.Visible;
            try
            {
                Mouse.Capture(null);
                var data = new DataObject("WSM.PrivateApplication", true);
                DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Link);
            }
            finally { heldApp = null; draggingApp = false; AppDrop.Visibility = Visibility.Collapsed; }
        }
        private void AppOver(object sender, DragEventArgs e)
        {
            e.Effects = draggingApp && heldApp != null && e.Data.GetDataPresent("WSM.PrivateApplication") ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        }
        private void AppDetailsDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (!draggingApp || heldApp == null)
                return;
            var app = heldApp;
            Dispatcher.BeginInvoke(new Action(() => ExplainAggregate(app)));
        }
        internal void ExplainAggregate(Installed app)
        {
            host.InspectApp(app);
            host.Toast("已保护应用本体。请在详情中管理应用，或单独选择普通资料。");
        }
        private void RowKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && ((ListBox)s).SelectedItem is AppRow row)
            {
                InspectRow(row);
                e.Handled = true;
            }
        }
        private void RowMenu(object s, MouseButtonEventArgs e)
        {
            if (Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is not AppRow row)
                return;
            OpenRowMenu(row);
            e.Handled = true;
        }
        private void OpenRowMenu(AppRow row)
        {
            var menu = new ContextMenu();
            void Add(string caption, Action action)
            {
                var item = new MenuItem { Header = caption };
                item.Click += (o, ev) => action();
                menu.Items.Add(item);
            }
            if(!string.IsNullOrEmpty(row.OwnerId) && (row.App!=null || row.Location?.Kind is Kind.App or Kind.Game))
            {
                Add("重试图标",()=>Icons.InvalidateOne(row.OwnerId));
                Add("更换图标…",()=>{if(row.App!=null)host.InspectApp(row.App);else host.ShowOwnership(row.OwnerId,row.Name);});
            }
            if(row.Location!=null)
            {
                Add("查看明细",()=>InspectRow(row));
                menu.Placement=PlacementMode.MousePoint;menu.IsOpen=true;return;
            }
            Add("查看详情", () => host.InspectApp(row.App));
            var root = row.App.Roots.FirstOrDefault(r => !r.Historical && (row.VolumeId == "" || r.VolId == row.VolumeId));
            if (root != null)
                Add("打开位置", () => host.Try(() => Shell.ShowLocation(root.Path)));
            Add("查看使用记录", () => host.StatsFor(row.Id));
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
        }
        private void ScanApp(object s, RoutedEventArgs e) => RefreshList();
        private void ScanMenu(object sender, RoutedEventArgs e)
        {
            var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = PlacementMode.Bottom };
            var add = new MenuItem { Header = "添加或关联应用…" };
            add.Click += AddApp;
            menu.Items.Add(add);
            menu.Items.Add(new Separator());
            var quick = new MenuItem { Header = "更新应用登记" };
            quick.Click += async (s, x) => await host.Scan(false);
            menu.Items.Add(quick);
            var whole = new MenuItem { Header = "重新核对全部磁盘…" };
            whole.Click += async (s, x) =>
            {
                if (host.Idle() && Ui.Confirm(host, "扫描全部本机 NTFS 卷", "将记录已连接本机 NTFS 卷上的文件名称、属性及已知标识。跳过云占位、联接和受限位置。可随时取消，不调用模型。", "开始扫描"))
                    await host.Scan(true);
            };
            menu.Items.Add(whole);
            var report = new MenuItem { Header = "上次扫描报告" };
            report.Click += OpenReport;
            menu.Items.Add(report);
            menu.IsOpen = true;
        }
        private void AddApp(object s, RoutedEventArgs e) => host.AddPortable();
        private void OpenReport(object s, RoutedEventArgs e) => host.ScanReport();
    }
}
