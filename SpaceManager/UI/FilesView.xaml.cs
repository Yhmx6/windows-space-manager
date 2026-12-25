using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Controls.Primitives;

namespace SpaceManager
{
    internal sealed class FileRow
    {
        public string Path
        {
            get; set;
        }
        public string Name
        {
            get; set;
        }
        public string Tags
        {
            get; set;
        }
        internal CatalogEntry Preview;
        public string Marker { get; set; } = "";
        public long Length
        {
            get; set;
        }
        public DateTime Stamp
        {
            get; set;
        }
        public bool Folder
        {
            get; set;
        }
        public bool Link
        {
            get; set;
        }
        public bool Highlight {get;set;}
        public bool Protected
        {
            get; set;
        }
        public string Identity
        {
            get; set;
        }
        public long? Allocation
        {
            get; set;
        }
        public bool Measured
        {
            get; set;
        }
        public bool Partial
        {
            get; set;
        }
        public long Members
        {
            get; set;
        }
        public double Ratio
        {
            get; set;
        }
        public Visibility HasSize => Ui.Show(Measured && Allocation.HasValue);
        public string MeasureHint => Measured && Allocation.HasValue ?
            "占此目录已扫描量的 " + Ratio.ToString("P1", System.Globalization.CultureInfo.CurrentCulture) +
            (Folder ? "，" + Members.ToString("N0", System.Globalization.CultureInfo.CurrentCulture) + " 个文件" : "") +
            (Partial ? "（有未读取项）" : "") : "";
        public string Chip => Marker != "" ? Marker : Tags;
        public string Day => Stamp.Year > 1900 ? Stamp.ToString("yyyy-MM-dd", Info.Display) : "";
        public string Size => Measured ? (Allocation == null ? "未核实" : (Partial ? "≥ " : "") + Info.Bytes(Allocation)) : Folder ? "文件夹" : Info.Bytes(Length);
        public string When => Stamp.Year > 1900 ? Stamp.ToString("yyyy-MM-dd HH:mm", Info.Display) : "—";
        public string Tip => Path + (Marker == "" ? "" : "\n" + Marker) + (Tags == "" ? "" : "\n" + Tags) + (MeasureHint == "" ? "" : "\n" + MeasureHint);
        public string Glyph => Link ? "\uE71B" : Folder ? "\uE8B7" : Image ? "\uEB9F" : Movie ? "\uE714" : "\uE8A5";
        public Brush Fill => Ui.Color(Link ? "#E9ECEF" : Folder ? "#F8EED6" : Image ? "#E2F3EC" : Movie ? "#E9E6F5" : "#E5EDF8");
        public Brush Color => Ui.Color(Link ? "#65777E" : Folder ? "#A96B12" : Image ? "#247862" : Movie ? "#6A59A0" : "#4A70A2");
        private bool Image => new[] { ".jpg", ".jpeg", ".png", ".heic", ".webp", ".gif", ".tif", ".bmp", ".raw" }.Contains(System.IO.Path.GetExtension(Name), Info.CI);
        private bool Movie => new[] { ".mp4", ".mov", ".avi", ".mkv", ".m4v", ".wmv" }.Contains(System.IO.Path.GetExtension(Name), Info.CI);
    }
    public partial class FilesView : UserControl, ISpaceView, IDisposable
    {
        public static readonly DependencyProperty RowHeightProperty=DependencyProperty.Register(nameof(RowHeight),typeof(double),typeof(FilesView),new PropertyMetadata(38d));
        public double RowHeight {get=>(double)GetValue(RowHeightProperty);set=>SetValue(RowHeightProperty,value);}
        private int folderDepth;
        private readonly MainWindow host;
        private readonly ItemsPanelTemplate lines;
        private readonly DataTemplate lineTemplate;
        internal Func<Window, string, string, string> PickFolder { get; set; } = (owner, title, path) => Shell.SelectFolder(owner, title, path);
        private string current = "", currentId = "", currentKey = "";
        private bool unavailable;
        private Action restoreTool;
        internal Action ReturnToTool {get=>restoreTool; set{restoreTool=value;ReturnAnalysis.Content=value==null?"← 返回分析":"← 返回分析结果";}}
        private void BackToAnalysis(object sender, RoutedEventArgs e)
        {
            var open=restoreTool;ReturnToTool=null;
            host.Navigate(PageId.Home);open?.Invoke();
        }
        private readonly Stack<FileSpot> history = new Stack<FileSpot>();
        private readonly Stack<FileSpot> future = new Stack<FileSpot>();
        private readonly DispatcherTimer searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        private CancellationTokenSource loading;
        private List<FileRow> source = new List<FileRow>();
        private List<FileRow> dragging;
        private Point down;
        private bool armed, draggingNow, initialized, reading;
        private List<FileRow> Selected() => Listing.SelectedItems.Cast<FileRow>().ToList();
        internal string DirectoryPath => current;
        internal FilesView(MainWindow owner)
        {
            host = owner;
            InitializeComponent();
            SetupSelection();
            Listing.SizeChanged+=(s,e)=>QueueCardFit();
            lines = Listing.ItemsPanel;
            lineTemplate = Listing.ItemTemplate;
            Order.ItemsSource = new[] { "文件夹优先", "大小降序", "最近修改", "名称升序", "名称降序", "大小升序", "最早修改", "按扩展名" };
            Order.SelectedIndex = 0;
            searchDelay.Tick += (s, e) => { searchDelay.Stop(); FilterFiles(); };
            initialized = true;
            // 旧版 fileMap 不再作为可选布局，已有卡片偏好仍会保留。
            if (host.Db.Flag("tiles",false))
                TileMode.IsChecked = true;
            else ListMode.IsChecked = true;
        }
        private void ViewMode(object sender, RoutedEventArgs e)
        {
            if (!initialized)
                return;
            FinishPick(true);
            bool tile = TileMode.IsChecked == true;
            FileColumns.Visibility = Ui.Show(!tile);
            Listing.Visibility = reading ? Visibility.Hidden : Visibility.Visible;
            Listing.ItemTemplate = tile ? (DataTemplate)FindResource("TileTemplate") : lineTemplate;
            Listing.ItemsPanel = tile ? (ItemsPanelTemplate)FindResource("TilePanel") : lines;
            Listing.Padding = tile ? new Thickness(7, 7, 6, 4) : new Thickness(0);
            host.Db.Toggle("tiles", tile);
            if(tile)QueueCardFit();
            if (Listing.SelectedItem != null)
                Listing.ScrollIntoView(Listing.SelectedItem);
        }
        private bool fittingCards;
        private void QueueCardFit()
        {
            if(fittingCards || TileMode.IsChecked!=true)return;
            fittingCards=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                fittingCards=false;
                if(TileMode.IsChecked!=true || !Listing.IsVisible ||
                    Ui.FindChild<WpfToolkit.Controls.VirtualizingWrapPanel>(Listing) is not WpfToolkit.Controls.VirtualizingWrapPanel wrap)return;
                // 留出勾选和文件名宽度，纵向空间可多容纳一行时收紧卡片间距。
                double width=Math.Max(1,Listing.ActualWidth-34),height=Math.Max(1,Listing.ActualHeight-12);
                double scale=Math.Max(1,FontSize/14);
                int columns=Math.Max(1,(int)Math.Floor(width/(166*scale)));
                int rows=Math.Max(1,(int)Math.Floor(height/(139*scale)));
                var size=new Size(Math.Max(145,Math.Min(195*scale,Math.Floor(width/columns))),
                    Math.Max(139*scale,Math.Min(148*scale,Math.Floor(height/rows))));
                if(wrap.ItemSize==size)return;
                wrap.ItemSize=size;
                if(Listing.SelectedItem!=null && Listing.IsKeyboardFocusWithin)Listing.ScrollIntoView(Listing.SelectedItem);
            }));
        }
        private async void MeasureFolder(object sender, RoutedEventArgs e) => await MeasureAsync(false);
        private async Task MeasureAsync(bool restoring)
        {
            if (reading || string.IsNullOrEmpty(current) || !host.Idle())
                return;
            try
            {
                ValidateCurrent();
                string origin = current;
                var view = source.Where(f => !f.Link).ToArray();
                if (view.Length == 0)
                {
                    host.Toast("没有可以核算的本地项目。");
                    return;
                }
                if (view.Length > 20000)
                {
                    host.Toast("当前目录太大。请先进入一个子目录再核算。", true);
                    return;
                }
                var drive = Ntfs.VolumeAt(origin);
                var data = new Snapshot { Volumes = { drive } };
                for (int i = 0; i < view.Length; i++)
                    data.Apps.Add(new Installed { Id = i.ToString(Info.Display), Name = view[i].Name, Roots = { new RootInfo { Path = view[i].Path, VolId = drive.Id } } });
                var measured = await host.Run("核算当前目录", (ct, p) => Scanner.Measure(data, false, ct, p, null, host.Db.DirectoryPath));
                if (measured == null || !Ntfs.Same(current, origin) || currentId != drive.Id || !measured.Volumes[0].Online)
                    return;
                for (int i = 0; i < view.Length; i++)
                {
                    var r = measured.Apps[i].Roots[0];
                    view[i].Allocation = r.Bytes;
                    view[i].Measured = true;
                    view[i].Partial = r.Skip != 0;
                    view[i].Members = r.Count;
                    view[i].Ratio = measured.Volumes[0].Measured == 0 ? 0 : (double)(r.Bytes ?? 0) / measured.Volumes[0].Measured;
                }
                SizeColumn.Text = "实际占用";
                if (!restoring && Order.SelectedIndex != 1)
                    Order.SelectedIndex = 1;
                else
                    FilterFiles();
                host.Toast("已核算 " + Info.Bytes(measured.Volumes[0].Measured) + "，其中共享 " + Info.Bytes(measured.Volumes[0].Shared) + "。");
            }
            catch (Exception ex) { host.Alert("核算失败", ex); }
        }
        public void Reload()
        {
            QuickLinks();
            DropBar();
            if (host.PendingFolder is { } target)
            {
                host.PendingFolder = null;
                ReturnToTool=null;ReturnAnalysis.Visibility = Ui.Show(target.FromHome);
                history.Clear();future.Clear();Forward.IsEnabled=false;
                contextScope=target.Scope;contextFolder=target.Path;targetPath=target.Target;targetKey=target.Key;
                UpdateIntro();
                loading?.Cancel();
                current = currentId = currentKey = Address.Text = "";
                Up.IsEnabled=false;Prev.IsEnabled=target.FromHome;
                source.Clear();
                Listing.ItemsSource = null;
                if(target.List) ListMode.IsChecked = true;
                Search.Clear();
                if (string.IsNullOrEmpty(target.Path))
                {
                    reading = false;
                    unavailable = true;
                    ChangeSelection();
                    ShowNote("请选择在线的本机 NTFS 磁盘。");
                    return;
                }
                _ = GoAsync(target.Path, false, 0, target.Volume,target.ParentKey);
                return;
            }
            if(!string.IsNullOrEmpty(current))
            {
                _ = RefreshHere(false);
                return;
            }
            string first = host.Data.Volumes.FirstOrDefault(v => v.Supported)?.Root;
            var next = current;
            if (next == "")
                next = host.IsTest ? host.Db.DirectoryPath : host.Db.Get("lastFolder");
            if (!host.IsTest && !string.IsNullOrEmpty(next))
            {
                try { if (Ntfs.VolumeAt(next).Id != host.Db.Get("lastFolderVolume")) next = ""; }
                catch { next = ""; }
            }
            if (string.IsNullOrWhiteSpace(next) || !Ntfs.SafeParents(next, out _) || !Directory.Exists(next))
                next = first;
            if (!string.IsNullOrEmpty(next))
                Go(next, false);
            else
                ShowNote("没有找到在线的本机 NTFS 卷。");
        }
        public void Tick()
        {
        }
        public void FocusSearch()
        {
            Search.Focus();
            Search.SelectAll();
        }
        private void QuickLinks()
        {
            Locations.Children.Clear();
            foreach (var v in host.Data.Volumes.Where(v => v.Supported))
            {
                var b = Ui.Btn(v.Name.TrimEnd(':') + " 盘", () => Go(v.Root), "Link");
                b.Foreground = Ui.DriveColor(v.Name);
                b.Gap(0, 0, 0, 5).AddTo(Locations);
            }
            foreach (var link in new[]{("桌面",Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),("下载",Discovery.Downloads),
                ("文档",Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments))})
            {
                if (link.Item2 != "")
                    Ui.Btn(link.Item1, () => Go(link.Item2), "Quiet").AddTo(Locations);
            }
            FitPlaces();
        }
        private void FitPlaces()
        {
            Locations.Measure(new Size(double.PositiveInfinity, 45));
            bool collapse = ActualWidth > 0 && ActualWidth < Locations.DesiredSize.Width + 415;
            PlacesButton.Visibility = Ui.Show(collapse);
            PlacesBar.Visibility = Ui.Show(!collapse);
        }
        private void PlacesMenu(object sender, RoutedEventArgs args)
        {
            var menu = new ContextMenu { PlacementTarget = PlacesButton, Placement = PlacementMode.Bottom };
            foreach (var b in Locations.Children.OfType<Button>())
            {
                var choice = new MenuItem { Header = b.Content };
                choice.Click += (s, e) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                menu.Items.Add(choice);
            }
            menu.IsOpen = true;
        }
        private void SizeAdapt(object s, SizeChangedEventArgs e)
        {
            if (!initialized)
                return;
            bool tight = ActualWidth < 855;
            SearchArea.Width = tight ? 145 : 202;
            TaggedFiles.Content = tight ? "标签库" : "文件标签";
            ShowBin.Visibility=Ui.Show(ActualWidth>=770);
            TaggedFiles.Visibility=Ui.Show(ActualWidth>=650);
            foreach(var btn in new[]{BatchMenu,TaggedFiles,Locate,AskFile,MoveSelected,TagItem,TrashSelected})
                btn.Padding=new Thickness(tight?7:12,6,tight?7:12,6);
            FitPlaces();
            bool small=ActualHeight<560;
            RowHeight=small?32:38;
            PathStrip.Margin=new Thickness(0,small?5:13,0,small?3:7);
            ViewStrip.Margin=new Thickness(0,0,0,small?3:9);
            FileColumns.Height=small?30:38;
            DropPanel.Height=small?54:ActualHeight < 610 ? 61 : 74;
            if(targetPath!=null && !reading)
            {
                var hi=source.FirstOrDefault(r=>r.Highlight);
                if(hi!=null && Listing.IsVisible && Listing.Items.Contains(hi))
                    _=Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(Listing.Items.Contains(hi))Listing.ScrollIntoView(hi);}));
            }
            DropBar();
        }
        private void DropBar()
        {
            Targets.Children.Clear();
            var drives = host.Data.Volumes.Where(v => v.CanChange && !Info.CI.Equals(currentId, v.Id) && !Info.CI.Equals(Ntfs.Root(current), v.Root)).ToList();
            var area = Math.Max(300, ActualWidth - 156);
            int width = (int)Math.Floor(area / Math.Max(1, drives.Count));
            foreach (var v in drives)
            {
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                Ui.Text(v.Name + "   " + (v.Label == "" ? "本地磁盘" : v.Label), "SectionTitle", "Ink", 14).AddTo(info);
                Ui.Text(Info.Bytes(v.Available) + " 可用", "Hint", "Dim", 12).Gap(4).AddTo(info);
                var icon = new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M2 14 L6 4 L22 4 L26 14 L26 21 L2 21 Z M2 14 L26 14 M6 17.6 L12 17.6 M21 17.6 L22 17.6"),
                    Width = 28,
                    Height = 25,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Stroke = Ui.DriveColor(v.Name),
                    StrokeThickness = 1.7
                };
                var label = Ui.Row(icon.Gap(0, 0, 0, 13), info);
                info.MaxWidth = Math.Max(88, Math.Min(230, width - 80));
                var b = new Button
                {
                    Tag = v,
                    Width = Math.Max(175, width - 10),
                    Margin = new Thickness(0, 0, 10, 0),
                    Style = Ui.Style("Flat"),
                    Background = Ui.Color("#F4FBF8"),
                    BorderBrush = Ui.Color("#BBDAD0"),
                    AllowDrop = true,
                    Content = label,
                    ToolTip = "拖放或点击，选择 " + v.Name + " 上的目标文件夹",
                    Padding = new Thickness(11, 7, 11, 7)
                };
                System.Windows.Automation.AutomationProperties.SetName(b, "移动到 " + v.Name);
                b.DragOver += DragOverTarget;
                b.DragLeave += DragOff;
                b.Drop += DropOnDrive;
                b.Click += (s, e) => MoveTo(v, Selected());
                Targets.Children.Add(b);
            }
            if (drives.Count == 0)
                Ui.Text("可用“移动到”选择同盘位置。跨盘移动需要另一块在线 NTFS 固定卷。", "Body").AddTo(Targets);
        }
        internal void Go(string path, bool remember = true, int depth = 0) => _ = GoAsync(path,remember,depth);
        internal async Task GoAsync(string path, bool remember = true, int depth = 0, string expectedVolume = null, string expectedKey = null,int direction=0)
        {
            if (!initialized)
                return;
            string normalized = Ntfs.Normalize(path);
            if (string.IsNullOrEmpty(normalized))
            {
                host.Toast("请输入本机盘符开头的文件夹路径。", true);
                return;
            }
            loading?.Cancel();
            FinishPick(true);
            var prior=CurrentSpot();
            var restore=direction<0 && history.Count>0?history.Peek():direction>0 && future.Count>0?future.Peek():null;
            var cts = new CancellationTokenSource();
            loading = cts;
            var token = cts.Token;
            string oldDirectory=current,oldId=currentId;
            bool same=Ntfs.Same(oldDirectory,normalized);
            var selected=same ? new HashSet<string>(Selected().Where(x=>!string.IsNullOrEmpty(x.Identity)).Select(x=>x.Identity+"|"+x.Name),Info.CI) : new HashSet<string>();
            unavailable=false;
            var policy = new FilePolicy(host.Data, host.Db.DirectoryPath);
            var tags = host.Db.TaggedFiles().ToDictionary(x => x.Entity, Info.CI);
            reading = true;
            Listing.IsEnabled = false;
            Listing.UnselectAll();
            ChangeSelection();
            ShowNote("正在读取目录…");
            Listing.Visibility = Visibility.Hidden;
            try
            {
                var result = await Task.Run(() =>
                {
                    if (!Ntfs.SafeParents(normalized, out string why))
                        throw new IOException(why);
                    if (!Directory.Exists(normalized))
                        throw new IOException("找不到此文件夹");
                    var v = Ntfs.VolumeAt(normalized);
                    if (!v.Supported)
                        throw new IOException("仅支持浏览本机 NTFS 卷。");
                    if ((expectedVolume!=null && v.Id!=expectedVolume) || (same && oldId != "" && v.Id != oldId))
                        throw new IOException("原盘已离线，当前盘符指向另一卷。请重新选择磁盘。");
                    var folderKey=Ntfs.Fact(normalized).TagKey;
                    if (!string.IsNullOrEmpty(expectedKey) && expectedKey!=folderKey) throw new IOException("目录已被替换，请重新选择位置。");
                    var input = new List<FileRow>();
                    var relocated = new List<FileLabel>();
                    var protectedThis = policy.ProtectedReason(normalized, true) != "";
                    foreach (var item in Ntfs.Enumerate(normalized))
                    {
                        token.ThrowIfCancellationRequested();
                        if ((item.Flags & Ntfs.SystemAttr) != 0)
                            continue;
                        var row = new FileRow { Name = Path.GetFileName(item.Path), Path = item.Path, Length = item.Length, Folder = item.Directory, Link = item.Indirect, Tags = "" };
                        try
                        {
                            row.Stamp = DateTime.FromFileTimeUtc(item.Modified).ToLocalTime();
                        }
                        catch (ArgumentOutOfRangeException) { }
                        if (row.Link)
                            row.Marker = "链接或占位";
                        else if (protectedThis || (row.Folder && policy.ProtectedReason(item.Path) != ""))
                        {
                            row.Marker = "受保护";
                            row.Protected = true;
                        }
                        else if ((item.Flags & Ntfs.Hidden) != 0)
                            row.Marker = "隐藏";
                        if (!item.Indirect)
                        {
                            if(!row.Folder && !row.Protected && LocalDecoder.Supports(Path.GetExtension(row.Name).TrimStart('.').ToUpperInvariant()))
                            {
                                try
                                {
                                    var identity=Ntfs.Fact(row.Path);
                                    row.Identity=identity.TagKey;
                                    row.Preview=new CatalogEntry{Volume=v.Id,Key=row.Identity,Path=row.Path,Changed=identity.Changed,
                                        Flags=identity.Flags,Bytes=identity.Allocated,Logical=identity.Size};
                                }
                                catch(Exception ex) when(Discovery.Recoverable(ex)){row.Identity="";}
                            }
                            else row.Identity=Ntfs.TryTag(row.Path);
                            if (tags.TryGetValue(row.Identity, out var label))
                            {
                                row.Tags = label.Tag;
                                if (!Ntfs.Same(row.Path, label.Path) && Ntfs.SafeParents(row.Path, out _) &&
                                    (!Ntfs.SafeParents(label.Path, out _) || Ntfs.TryTag(label.Path) != row.Identity))
                                    relocated.Add(new FileLabel { Entity = row.Identity, Path = row.Path, Tag = label.Tag });
                            }
                        }
                        input.Add(row);
                    }
                    if(Ntfs.VolumeAt(normalized).Id!=v.Id || Ntfs.Fact(normalized).TagKey!=folderKey) throw new IOException("读取期间目录已变化。");
                    return (v, input, relocated,folderKey);
                }, token);
                if (token.IsCancellationRequested || loading != cts)
                    return;
                if(restore!=null)
                {
                    if(direction<0){history.Pop();future.Push(prior);}
                    else{future.Pop();history.Push(prior);}
                }
                else if(remember && current!="" && !same){history.Push(prior);future.Clear();}
                Forward.IsEnabled=future.Count>0;
                if (!Ntfs.Same(current, normalized))
                    folderDepth = Math.Max(0,depth);
                if (!same)Search.Text=restore?.Query??"";
                searchDelay.Stop();
                if(restore!=null)Order.SelectedIndex=restore.Order;
                current = normalized;
                currentId = result.v.Id;
                currentKey = result.folderKey;
                Address.Text = normalized;
                Address.ToolTip = normalized;
                Address.CaretIndex = normalized.Length;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { if (!Address.IsKeyboardFocusWithin) Address.ScrollToHorizontalOffset(Address.ExtentWidth); }));
                SizeColumn.Text = "文件大小";
                Prev.IsEnabled = history.Count > 0 || ReturnAnalysis.Visibility==Visibility.Visible;
                Up.IsEnabled = normalized.Length > 3;
                source = result.input;
                var focus=source.FirstOrDefault(x=>!string.IsNullOrEmpty(targetKey) && x.Identity==targetKey && Ntfs.Same(x.Path,targetPath));
                if(focus!=null)focus.Highlight=true;
                else if(!string.IsNullOrEmpty(targetPath) && Ntfs.Same(normalized,contextFolder))
                    host.Toast("未找到原文件，位置或身份可能已变化。没有自动选择同名文件。",true);
                host.Db.ObserveTagLocations(result.relocated);
                if (!host.IsTest)
                {
                    host.Db.Set("lastFolderVolume", currentId);
                    host.Db.Set("lastFolder", normalized);
                }
                reading = false;
                Listing.IsEnabled = true;
                FilterFiles();
                if(selected.Count>0)Listing.Replace(Listing.Items.Cast<FileRow>().Where(x=>selected.Contains(x.Identity+"|"+x.Name)).ToArray());
                if(focus!=null && Listing.Items.Contains(focus))Listing.ScrollIntoView(focus);
                else if(restore!=null || same)RestoreScroll(restore??prior);
                else Ui.FindChild<ScrollViewer>(Listing)?.ScrollToTop();
                UpdateIntro();DropBar();
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (loading == cts)
                {
                    reading = false;
                    Listing.IsEnabled = true;
                    Address.Text = current;
                    if (current != "")
                    {
                        FilterFiles();
                        unavailable = same;
                        Listing.IsEnabled = !unavailable;
                        ChangeSelection();
                        host.Toast("未更新，保留上次结果。"+Info.ShortError(e),true);
                    }
                    else
                    {
                        source.Clear();
                        Listing.ItemsSource = null;
                        ShowNote(Info.ShortError(e) + "\n可以从上面的快捷位置重新选择。");
                    }
                }
            }
            finally { if (loading == cts) loading = null; cts.Dispose(); }
        }
        private void ShowNote(string text)
        {
            FileMessage.Text = text;
            FileEmpty.Visibility = Visibility.Visible;
        }
        private void FilterFiles()
        {
            if (!initialized || reading)
                return;
            FinishPick(true);
            var previous=new HashSet<FileRow>(Selected());
            string query = Search.Text.Trim();
            var filtered = source.Where(f => query.Length == 0 || f.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 || f.Tags.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
            var list = (Order.SelectedIndex switch
            {
                1 => filtered.OrderByDescending(f => f.Measured ? f.Allocation : f.Folder ? (long?)null : f.Length).ThenBy(f => f.Name),
                2 => filtered.OrderByDescending(f => f.Stamp).ThenBy(f => f.Name),
                3 => filtered.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
                4 => filtered.OrderByDescending(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
                5 => filtered.OrderBy(f => f.Measured ? f.Allocation??long.MaxValue : f.Folder ? long.MaxValue : f.Length).ThenBy(f=>f.Name),
                6 => filtered.OrderBy(f => f.Stamp).ThenBy(f=>f.Name),
                7 => filtered.OrderByDescending(f=>f.Folder).ThenBy(f=>Path.GetExtension(f.Name),Info.CI).ThenBy(f=>f.Name),
                _ => filtered.OrderByDescending(f => f.Folder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase)
            }).ToList();
            Listing.Visibility=Visibility.Visible;
            Listing.ItemsSource=list;
            if(previous.Count>0) Listing.Replace(list.Where(previous.Contains).ToArray());
            ListHeader.Text = "名称   " + list.Count.ToString("N0", Info.Display);
            FileEmpty.Visibility = Ui.Show(list.Count == 0);
            if (list.Count == 0)
                FileMessage.Text = source.Count == 0 ? "目录中没有可显示的资料" : "没有匹配的文件";
            ChangeSelection();
        }
        private void SearchChange(object s, TextChangedEventArgs e)
        {
            if (!initialized)
                return;
            SearchHint.Visibility = Ui.Show(Search.Text.Length == 0);
            searchDelay.Stop();
            searchDelay.Start();
        }
        private void OrderChanged(object s, SelectionChangedEventArgs e) => FilterFiles();
        private void Selection(object sender, SelectionChangedEventArgs e) => ChangeSelection();
        private void SelectBlock(FileRow row, ModifierKeys keys)
        {
            if (reading || !Listing.Items.Contains(row))
                return;
            if ((keys & ModifierKeys.Shift) != 0)
            {
                if (!Listing.SelectedItems.Contains(row))
                    Listing.SelectedItems.Add(row);
            }
            else if ((keys & ModifierKeys.Control) != 0)
            {
                if (Listing.SelectedItems.Contains(row))
                    Listing.SelectedItems.Remove(row);
                else
                    Listing.SelectedItems.Add(row);
            }
            else
            {
                Listing.UnselectAll();
                Listing.SelectedItem = row;
            }
        }
        private void ChangeSelection()
        {
            if (!initialized)
                return;
            var list = Selected();
            NewFolderButton.IsEnabled=PasteHere.IsEnabled=!reading&&!unavailable&&!string.IsNullOrEmpty(current)&&host.Data.Drive(currentId)?.CanChange==true;
            Locate.IsEnabled = TagItem.IsEnabled = AskFile.IsEnabled = list.Count == 1 && !reading && !unavailable;
            HeaderSelection.IsEnabled = Listing.Items.Count>0 && !reading;
            HeaderSelection.IsChecked = list.Count==0 ? false : list.Count==Listing.Items.Count ? true : (bool?)null;
            MoveSelected.IsEnabled = TrashSelected.IsEnabled = list.Count > 0 && !reading && !unavailable;
            SelectedNote.Text = list.Count == 0 ? Listing.Items.Count.ToString("N0", Info.Display) + " 项   ·   Ctrl 或 Shift 多选   ·   双击进入目录" : $"已选 {list.Count:N0} 项   ·   " +
                (list.Any(x => x.Folder) ? "预览时核算目录大小" : Info.Bytes(list.Sum(x => x.Length)));
        }
        private void Previous(object s, RoutedEventArgs e)=>BackOne();
        internal bool BackOne()
        {
            if(history.Count>0)
            {
                if(reading)return true;
                var entry=history.Peek();
                _=GoAsync(entry.Path,false,entry.Depth,entry.Volume,entry.Key,-1);
                return true;
            }
            if(ReturnAnalysis.Visibility!=Visibility.Visible)return false;
            BackToAnalysis(null,null);return true;
        }
        private void UpOne(object s, RoutedEventArgs e)
        {
            if (current.Length > 3)
                Go(Path.GetDirectoryName(current),true,folderDepth-1);
        }
        private void AddressKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                Go(Address.Text);
                e.Handled = true;
            }
        }
        private void NavigateTyped(object s, RoutedEventArgs e) => Go(Address.Text);
        private void Refresh(object s, RoutedEventArgs e)
        {
            _ = RefreshHere(true);
        }
        internal async Task RefreshHere(bool notify)
        {
            var path=current;
            var id=currentId;
            if (path=="") return;
            bool measured=source.Any(x=>x.Measured);
            // 仅对明确消失的目录回到父级。权限错误、离线与路径替换保留旧画面。
            try
            {
                if (Ntfs.VolumeAt(path).Id==id)
                {
                    while (path.Length>3 && !Ntfs.TryFlags(path,out _) &&
                           System.Runtime.InteropServices.Marshal.GetLastWin32Error() is 2 or 3)
                        path=Path.GetDirectoryName(path);
                }
            }
            catch { }
            var original=Ntfs.Same(path,current);
            if (!original) host.Toast("原目录已移除，返回最近的父目录。");
            await GoAsync(path,false,folderDepth,id,original?currentKey:null);
            if (unavailable || reading || currentId!=id || !Ntfs.Same(current,path)) return;
            if (measured && original && !host.Busy) await MeasureAsync(true);
            if (notify) host.DirectoryRefreshed(id,path);
        }
        private void Choose(object s, RoutedEventArgs e) => host.Try(() => { var p = PickFolder(host, "选择要浏览的资料夹", current); if (!string.IsNullOrEmpty(p)) Go(p); });
        private void OpenBin(object s, RoutedEventArgs e) => host.Try(Shell.OpenBin);
        private void Reveal(object s, RoutedEventArgs e)
        {
            if (Listing.SelectedItem is FileRow row)
                host.Try(() => { ValidateCurrent(); Shell.ShowLocation(row.Path); });
        }
        private void DoubleFile(object s, MouseButtonEventArgs e)
        {
            if (Ui.Parent<CheckBox>(e.OriginalSource as DependencyObject)==null && !forceBox && Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is FileRow row)
                Open(row);
        }
        private void Open(FileRow row)
        {
            if (row.Link)
            {
                host.Toast("为避免进入联接或下载云文件，此处只展示链接。", true);
                return;
            }
            host.Try(() => { ValidateCurrent(); if (row.Folder) Go(row.Path,true,folderDepth+1); else Shell.ShowLocation(row.Path); });
        }
        private void ValidateCurrent()
        {
            if (reading || unavailable || current == "" || Ntfs.VolumeAt(current).Id != currentId || !Ntfs.SafeParents(current, out _) || Ntfs.Fact(current).TagKey!=currentKey)
                throw new IOException("当前目录已变化，请刷新后重试");
        }
        private void FilesKey(object s, KeyEventArgs e)
        {
            if(HandleFileKeys(e)){e.Handled=true;return;}
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
            {
                Address.Focus();
                Address.SelectAll();
                e.Handled = true;
            }
            if (e.Key == Key.F5)
            {
                Refresh(s, e);
                e.Handled = true;
            }
            if (e.Key == Key.System && e.SystemKey == Key.Up)
            {
                UpOne(s, e);
                e.Handled = true;
            }
            if (e.Key == Key.System && e.SystemKey == Key.Left)
            {
                Previous(s, e);
                e.Handled = true;
            }
        }
        private void ListKeys(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && Listing.SelectedItem is FileRow row)
            {
                Open(row);
                e.Handled = true;
            }
            else if (e.Key == Key.Back)
            {
                UpOne(s, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            {
                Recycle(Selected());
                e.Handled = true;
            }
            else if (e.Key == Key.M && Keyboard.Modifiers == ModifierKeys.Control)
            {
                MoveClick(s, e);
                e.Handled = true;
            }
        }
        private void Context(object s, MouseButtonEventArgs e)
        {
            if (Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject) is not ListBoxItem item || item.DataContext is not FileRow row)
                return;
            if (!item.IsSelected)
                Listing.SelectedItem = row;
            FileMenu(s, e, row);
            e.Handled = true;
        }
        private void FileMenu(object s, RoutedEventArgs e, FileRow row)
        {
            var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
            void Add(string name, Action action, string keys = "")
            {
                var m = new MenuItem { Header = name, InputGestureText = keys };
                m.Click += (o, r) => action();
                menu.Items.Add(m);
            }
            if (Selected().Count == 1)
            {
                Add(row.Folder ? "进入文件夹" : "在资源管理器中显示", () => Open(row), "Enter");
                if(!row.Link && !string.IsNullOrEmpty(row.Identity))
                    Add("查看关联…",()=>host.OpenRowRelations(new AnalysisRow{Volume=currentId,Key=row.Identity,Path=row.Path}));
                Add("问 AI 这个"+(row.Folder?"文件夹":"文件")+"有什么用…",()=>AskRow(row));
                Add("属性与用途",()=>ShowFileDetails(row),"Alt+Enter");
                Add("重命名…",()=>ChangeName(row),"F2");
                Add("编辑标签…", () => TagClick(s, e));
                menu.Items.Add(new Separator());
            }
            Add("加入合集…",()=>host.CollectFileRows(currentId,Selected()));
            Add("复制路径",()=>CopyPaths(Selected()),"Ctrl+Shift+C");
            Add("复制到剪贴板",()=>CopyFiles(Selected()),"Ctrl+C");
            Add("复制到…",()=>host.MoveSelection(Selected().Select(x=>new CatalogEntry{
                Volume=currentId,Path=x.Path,Key=x.Identity,Folder=x.Folder}).ToList(),WorkType.Copy,false));
            Add("移动到…", () => MoveClick(s, e), "Ctrl+M");
            Add("移入回收站…", () => Recycle(Selected()), "Delete");
            menu.IsOpen = true;
            e.Handled = true;
        }
        private void TagClick(object s, RoutedEventArgs e)
        {
            if (!host.Idle() || Listing.SelectedItem is not FileRow row)
                return;
            host.Try(() =>
            {
                ValidateCurrent();
                if (row.Link || !Ntfs.SafeParents(row.Path, out _))
                    throw new IOException("无法确认文件身份");
                var fact = Ntfs.Fact(row.Path);
                if (!fact.Folder && fact.Links != 1)
                    throw new IOException("该文件有多个硬链接，先保留原标签。");
                string id = fact.TagKey;
                var text = Ui.AskText(host, "文件标签", "标签仅保存在本机数据库，不更改文件名。留空即可取消标签。", row.Tags);
                if (text == null)
                    return;
                if (id != Ntfs.Fact(row.Path).TagKey)
                    throw new IOException("文件已发生变化，请刷新");
                var p = new Preference { Tags = text };
                host.Db.Tag(id, row.Path, string.Join("，", p.TagList));
                host.Toast("文件标签已更新。");
                Go(current, false);
            });
        }
        private void ShowTags(object sender, RoutedEventArgs e)
        {
            var all = host.Db.TaggedFiles();
            var panel = new StackPanel();
            Ui.Text("按名称、原位置或标签查找本机文件。只展示你主动标记过的项目。", "Body").AddTo(panel);
            var search = Ui.Edit("", "查找文件或标签").Gap(10, 12).AddTo(panel);
            search.ToolTip = "输入名称、路径或标签";
            var count = Ui.Text("", "Hint").Gap(0, 7).AddTo(panel);
            var list = new ListBox { Height = Math.Max(150, Math.Min(560, host.ActualHeight - 370)) }.AddTo(panel);
            void Filter()
            {
                string text = search.Text.Trim();
                var rows = all.Where(x => (x.Path + " " + x.Tag).IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
                list.Items.Clear();
                foreach (var item in rows)
                {
                    var cell = new StackPanel { Margin = new Thickness(9, 8, 9, 8) };
                    Ui.Text(item.Name, "SectionTitle", "Ink", 14).AddTo(cell);
                    Ui.Text(item.Tag, "Body", "Green", 13).Gap(3).AddTo(cell);
                    Ui.Text(item.Path, "Body", "Dim", 12).Gap(2).AddTo(cell);
                    list.Items.Add(new ListBoxItem { Content = cell, Tag = item });
                }
                count.Text = all.Count == 0 ? "还没有文件标签。先选择一个文件并点击“标签”。" : rows.Count.ToString("N0", Info.Display) + " 个匹配项";
                if (list.Items.Count > 0)
                    list.SelectedIndex = 0;
            }
            FileLabel SelectedEntry() => (list.SelectedItem as ListBoxItem)?.Tag as FileLabel;
            void LocateEntry()
            {
                var item = SelectedEntry();
                if (item == null)
                    return;
                host.Try(() =>
                {
                    if (!Ntfs.SafeParents(item.Path, out _) || Ntfs.TryTag(item.Path) != item.Entity)
                        throw new IOException("原位置已变化或磁盘离线。请接回磁盘，或在文件整理中打开改名后的所在目录。");
                    Shell.ShowLocation(item.Path);
                });
            }
            void Forget()
            {
                var item = SelectedEntry();
                if (item == null || !host.Idle() || !Ui.Confirm(host, "取消文件标签", "仅移除该项目的标签和位置记录，文件内容保持不变。", "取消标签"))
                    return;
                host.Db.Tag(item.Entity, item.Path, "");
                all.Remove(item);
                Filter();
                if (current != "")
                    Go(current, false);
            }
            search.TextChanged += (o, x) => Filter();
            list.MouseDoubleClick += (o, x) => { if (Ui.Parent<ListBoxItem>(x.OriginalSource as DependencyObject) != null) LocateEntry(); };
            list.KeyDown += (o, x) => { if (x.Key == Key.Enter) LocateEntry(); };
            Filter();
            Ui.Text("跨盘移动由本程序核验后迁移标签。在资源管理器中同盘改名后，浏览新位置可更新记录。", "Body", "Dim", 12.5).Gap(10).AddTo(panel);
            var buttons = Ui.Row(Ui.Btn("取消标签", Forget), Ui.Btn("打开位置", LocateEntry, "Primary").Gap(0, 0, 10));
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            host.ShowPanel("文件标签", panel, buttons, 485);
            search.Focus();
        }
        private void MoveClick(object s, RoutedEventArgs e) => MoveTo(null, Selected());
        private void RecycleClick(object s, RoutedEventArgs e) => Recycle(Selected());
        private void MoveTo(Volume v, List<FileRow> list)
        {
            if (!host.Idle())
                return;
            if (list.Count == 0)
            {
                host.Toast("先在目录中选择文件或资料夹。");
                return;
            }
            host.Try(() =>
            {
                ValidateCurrent();
                string start = v == null ? host.Data.Volumes.FirstOrDefault(x => x.CanChange && x.Id != currentId)?.Root ?? current : host.Db.Get("to." + v.Id, v.Root);
                if (v != null && (Ntfs.Root(start) != v.Root || !Ntfs.SafeParents(start, out _)))
                    start = v.Root;
                if (start == null)
                    throw new IOException("请先选择本机 NTFS 固定盘。");
                var dest = PickFolder(host, v == null ? "选择一个目标文件夹，下一步核对移动清单" : "选择 " + v.Name + " 上的目标文件夹", start);
                if (string.IsNullOrEmpty(dest))
                    return;
                var d = Ntfs.VolumeAt(dest);
                if (v != null && d.Id != v.Id)
                    throw new IOException("投放目标与选择的磁盘不同，请重新选择");
                if (!d.CanChange)
                    throw new IOException("请选择本机 NTFS 固定盘。");
                ValidateCurrent();
                host.Db.Set("to." + d.Id, dest);
                var expected=list.Select(x=>new CatalogEntry{Volume=currentId,Path=x.Path,Key=x.Identity,Folder=x.Folder}).ToArray();
                host.PlanFiles(list.Select(x => x.Path).ToArray(), WorkType.Move, dest,Conflict.Skip,expected);
            });
        }
        private void Recycle(List<FileRow> list)
        {
            if (list.Count == 0)
            {
                host.Toast("先选择要移入回收站的项目。");
                return;
            }
            host.Try(() => { ValidateCurrent(); host.PlanFiles(list.Select(x => x.Path).ToArray(), WorkType.Recycle); });
        }
        private void DragStart(object s, MouseButtonEventArgs e)
        {
            armed = Ui.Parent<CheckBox>(e.OriginalSource as DependencyObject)==null && Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject) != null && e.ClickCount == 1;
            down = e.GetPosition(this);
        }
        private void Dragging(object s, MouseEventArgs e)
        {
            if (draggingNow || !armed || e.LeftButton != MouseButtonState.Pressed || reading || host.Busy)
                return;
            var now = e.GetPosition(this);
            var delta = now - down;
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            dragging = Selected();
            if (dragging.Count == 0)
                return;
            armed = false;
            draggingNow = true;
            Border floating=null;
            var tile=s as SpaceTile;
            if(tile!=null)
            {
                tile.Lifted=true;tile.InvalidateVisual();
                var note=Ui.Text(dragging.Count==1?dragging[0].Name:"已选择 "+dragging.Count+" 项","SectionTitle","Ink",14);
                var hint=Ui.Text("松开后核对操作预览","Hint","Sub",12).Gap(6);
                var content=new StackPanel();
                note.AddTo(content);hint.AddTo(content);
                floating=Ui.Card(content,13,"Paper");
                floating.Width=185;
                floating.RenderTransform=new RotateTransform(-3);
                FloatingSelection.Children.Add(floating);
            }
            void Float(object sender,DragEventArgs eventArgs)
            {
                if(floating==null)return;
                Point p=eventArgs.GetPosition(this);
                Canvas.SetLeft(floating,Math.Max(0,Math.Min(ActualWidth-191,p.X-45)));
                Canvas.SetTop(floating,Math.Max(1,Math.Min(ActualHeight-84,p.Y-22)));
            }
            PreviewDragOver+=Float;
            try
            {
                Mouse.Capture(null);
                foreach (Button b in Targets.Children.OfType<Button>())
                    b.BorderBrush = Ui.Color("Accent");
                BinDrop.BorderBrush = Ui.Color("Red");
                var data = new DataObject();
                data.SetData("WSM.PrivateSelection", true);
                DragDrop.DoDragDrop(s as DependencyObject ?? Listing, data, DragDropEffects.Move);
            }
            finally
            {
                PreviewDragOver-=Float;
                if(tile!=null){tile.Lifted=false;tile.InvalidateVisual();}
                FloatingSelection.Children.Clear();
                dragging = null;
                draggingNow = false;
                BinDrop.BorderBrush = Ui.Color("#EACBC3");
                DropBar();
            }
        }
        private void DragOverTarget(object sender, DragEventArgs e)
        {
            bool ok = draggingNow && dragging != null && e.Data.GetDataPresent("WSM.PrivateSelection");
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
            if (ok && sender is Button b)
                b.Background = Ui.Color(b == BinDrop ? "#F9DDD7" : "#CFECDF");
        }
        private void DragOff(object sender, DragEventArgs e)
        {
            if (sender is Button b)
                b.Background = Ui.Color(b == BinDrop ? "#FFF7F4" : "#F4FBF8");
        }
        private void DropInBin(object s, DragEventArgs e)
        {
            DragOff(s, e);
            e.Handled = true;
            if (!draggingNow || dragging == null)
                return;
            var list = dragging.ToList();
            Dispatcher.BeginInvoke(new Action(() => HandleInternalDrop(null, list)));
        }
        private void DropOnDrive(object sender, DragEventArgs e)
        {
            DragOff(sender, e);
            e.Handled = true;
            if (!draggingNow || dragging == null || ((Button)sender).Tag is not Volume v)
                return;
            var list = dragging.ToList();
            Dispatcher.BeginInvoke(new Action(() => HandleInternalDrop(v, list)));
        }
        internal void HandleInternalDrop(Volume target, List<FileRow> list)
        {
            if (list == null || list.Count == 0)
                return;
            if (list.Count < 12)
            {
                if (list.Any(item => !source.Contains(item)))
                    return;
            }
            else
            {
                var currentRows = new HashSet<FileRow>(source);
                if (!list.All(currentRows.Contains))
                    return;
            }
            if (target == null)
                Recycle(list);
            else
                MoveTo(target, list);
        }
        public void Dispose()
        {
            FinishPick(true);pickScroll.Stop();
            searchDelay.Stop();
            loading?.Cancel();
            GC.SuppressFinalize(this);
        }
    }
}
