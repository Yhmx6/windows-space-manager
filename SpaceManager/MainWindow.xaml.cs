using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;
using System.Diagnostics;

namespace SpaceManager
{
    internal enum PageId
    {
        Home, Files, Stats, Apps, Jobs, Settings, Collections
    }
    public partial class MainWindow : Window
    {
        internal Store Db
        {
            get;
        }
        internal Snapshot Data
        {
            get; private set;
        }
        internal Dictionary<string, Preference> Prefs
        {
            get; private set;
        }
        internal HistoryBook History
        {
            get; private set;
        }
        internal PageId Current
        {
            get; private set;
        }
        internal bool Busy => activity != null;
        internal bool Compact => ActualWidth < 1140;
        internal bool IsTest
        {
            get;
        }
        internal string Scope { get; set; } = "";
        private readonly RadioButton[] nav;
        private readonly Dictionary<PageId, ISpaceView> views = new Dictionary<PageId, ISpaceView>();
        private readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        private readonly DispatcherTimer volumeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(16) };
        private CancellationTokenSource activity;
        private readonly DispatcherTimer delayedCheck = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        private bool initialized, closeAfter, shuttingDown, skipTray, refreshing;
        private IInputElement beforeDrawer;
        private string panelKey = "";
        private Forms.NotifyIcon tray;
        private System.Drawing.Icon trayIcon;
        private HwndSource source;
        private bool exiting;

        internal MainWindow(Store db, bool testMode = false)
        {
            Db = db;
            Index = new FileIndex(db);
            Icons.UseProfile(db);
            Appearance.Apply(db.Flag("night"));
            IsTest = testMode;
            Data = db.ReadSnapshot();
            Prefs = db.Preferences();
            if (!testMode)
                Data.RefreshOnline(Ntfs.Drives());
            Index.Restore(Data);
            InitializeComponent();
            PreviewMouseDown+=(s,e)=>{
                if(e.ChangedButton==MouseButton.XButton1 && !e.Handled)e.Handled=TryBack();
                if(e.ChangedButton==MouseButton.XButton2 && !e.Handled && Current==PageId.Files && !Shade.IsVisible)e.Handled=Files.ForwardOne();
            };
            Frame.Background = Desk.Paper;
            Background=Desk.Paper;
            nav = new[] { HomeNav, FilesNav, StatsNav, AppsShortcut, JobsNav, SetNav, CollectionsNav };
            var max = SystemParameters.WorkArea;
            MinWidth = Math.Min(840, Math.Max(620, max.Width - 14));
            MinHeight = Math.Min(545, Math.Max(410, max.Height - 14));
            Width = Math.Max(MinWidth, Math.Min(1320, max.Width * .92));
            Height = Math.Max(MinHeight, Math.Min(854, max.Height * .92));
            toastTimer.Tick += (s, e) => HideToast();
            volumeTimer.Tick += async (s, e) => await RefreshVolumes();
            delayedCheck.Tick += async (s, e) => { delayedCheck.Stop(); await RefreshVolumes(); };
        }
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            source = (HwndSource)PresentationSource.FromVisual(this);
            Icons.SetScale(VisualTreeHelper.GetDpi(this).PixelsPerDip);
            // 子 Image 初次布局也会冒泡 DpiChanged，不能在该事件中再次创建图标。
            DpiChanged += (s, e) =>
            {
                if(!ReferenceEquals(e.OriginalSource,this) || e.NewDpi.PixelsPerDip==e.OldDpi.PixelsPerDip)return;
                Icons.SetScale(e.NewDpi.PixelsPerDip);
                if(initialized)RefreshArtwork(null);
            };
            source?.AddHook(Notifications);
            Icons.Invalidated+=OnArtworkInvalidated;
        }
        private IntPtr Notifications(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
        {
            if (message == 0x0024 && l != IntPtr.Zero) // WM_GETMINMAXINFO
                WorkArea.SetMaximum(hwnd,l);
            if (message is 0x001A or 0x007E or 0x02E0 or 0x0047) // 工作区、显示器、DPI 或窗口位置
                CheckWorkArea();
            if (message == 0x219 && initialized && !IsTest)
            {
                delayedCheck.Stop();
                delayedCheck.Start();
            }
            return IntPtr.Zero;
        }
        private async void WindowLoaded(object sender, RoutedEventArgs e)
        {
            if (initialized)
                return;
            History = new HistoryBook(IsTest);
            initialized = true;
            Adapt();
            Navigate(PageId.Home);
            if (!IsTest)
            {
                volumeTimer.Start();
                SyncFeeds();
                changeTimer.Tick+=ChangeTick;
                changeTimer.Start();
                MonitorUpdated();
                if(Db.UpgradeSource!="")Toast("升级前的主库已备份，可在设置查看位置。");
                if (Data.Warnings.Any(w => w.Contains("已恢复上一份")))
                    Toast("已回退到上一次完整扫描，请查看报告并重扫。", true);
                if (Db.Jobs().Any(j => !j.Finished || j.Status == "需核对"))
                    Toast("检测到待核对的操作。可在“操作记录”查看，不会自动处理源文件。", true);
                if(!OfferWelcome())await ContinueStartup();
            }
            else
                MonitorUpdated();
        }
        internal async Task RefreshVolumes(bool notify = false)
        {
            if (Busy || silentIndex != null || refreshing || shuttingDown || IsTest)
                return;
            refreshing = true;
            try
            {
                var now = await Task.Run(() => Ntfs.Drives());
                if (shuttingDown || Busy || silentIndex != null)
                    return;
                bool changed = Data.Volumes.Count(x => x.Online) != now.Count || now.Any(v => Data.Drive(v.Id)?.Online != true || !Info.CI.Equals(Data.Drive(v.Id)?.Root, v.Root));
                Data.RefreshOnline(now);
                if(changed){SyncFeeds();_ = ResumeIndexed();}
                if (changed)
                {
                    if(RelationHost.Content is RelationBoard graph)graph.Refresh();
                    History?.Bind(Data, Prefs);
                    Reload();
                    if (Shade.IsVisible)
                        HideDrawer();
                    Toast("磁盘连接已变化。已保留历史读数，重新扫描可核实位置。");
                }
                else if (notify)
                    Reload();
                else if (Current==PageId.Home && views.TryGetValue(Current, out var x))
                    ((HomeView)x).RefreshDriveNumbers();
            }
            catch (Exception ex) { if (notify) Alert("无法更新磁盘", ex); }
            finally { refreshing = false; }
        }
        internal Preference GetPref(string id) => Prefs.TryGetValue(id, out var p) ? p.Copy() : new Preference { Id = id };
        internal void WritePref(Preference p, bool refresh = true)
        {
            var old = GetPref(p.Id);
            Db.SavePreference(p);
            Prefs[p.Id] = p.Copy();
            History.Bind(Data,Prefs);
            PublishHistory();
            if (refresh)
                Reload();
            if(!IsTest && old.Tags!=p.Tags && Data.Apps.Any(a=>a.Id==p.Id && a.Roots.Any(r=>Data.Drive(r.VolId)?.Generation>0)))
                _ = Scan(false,true);
        }
        private void MonitorUpdated()
        {
            if (!initialized || shuttingDown)
                return;
            if (tray != null) tray.Text=Info.Title;
            if (views.TryGetValue(Current, out var view))
                view.Tick();
        }
        internal async Task LoadHistory(bool force=false)
        {
            if(shuttingDown || History==null)return;
            var read=History.Acquire(force);
            if(History.Loading && initialized && Current==PageId.Apps)Home.UpdateHistoryStatus();
            if(!await read || shuttingDown)return;
            History.Bind(Data,Prefs);
            PublishHistory();
        }
        private void PublishHistory()
        {
            if(views.TryGetValue(PageId.Home,out var home))((HomeView)home).HistoryUpdated();
            if(views.TryGetValue(PageId.Stats,out var stats))((StatsView)stats).UpdateAmounts();
        }
        private ISpaceView BuildView(PageId id) => id switch
        {
            PageId.Files => new FilesView(this),
            PageId.Stats => new StatsView(this),
            PageId.Apps => Home,
            PageId.Collections => new CollectionsView(this),
            PageId.Jobs => new JobsView(this),
            PageId.Settings => new SettingsView(this),
            _ => new HomeView(this)
        };
        internal HomeView Home => (HomeView)views[PageId.Home];
        internal FilesView Files => (FilesView)views[PageId.Files];
        internal void Navigate(PageId page)
        {
            if (!initialized)
                return;
            if(RelationHost.Content!=null)CloseBoard(false);
            HideDrawer();
            if (nav[(int)page].IsChecked != true)
            {
                nav[(int)page].IsChecked = true;
                return;
            }
            bool fromCatalog=Current==PageId.Apps && page==PageId.Home;
            if (Current == PageId.Apps && views.TryGetValue(PageId.Home, out var prior))
                ((HomeView)prior).SaveListSpot();
            Current = page;
            if (page != PageId.Home) UseCanvas(false);
            if (!views.TryGetValue(page, out var view))
                views[page] = view = BuildView(page);
            ContentArea.Content = view;
            Crumb.Text = nav[(int)page].Content.ToString();
            if(fromCatalog)Home.Surface.Selected=string.IsNullOrEmpty(Scope)?VolumeScreen.EveryDisk:Scope;
            view.Reload();
        }
        private void NavChecked(object sender, RoutedEventArgs e)
        {
            if (!initialized)
                return;
            int index = Array.IndexOf(nav, (RadioButton)sender);
            if (index >= 0)
                Navigate((PageId)index);
        }
        internal void Reload()
        {
            if (views.TryGetValue(Current, out var view))
                view.Reload();
        }
        internal (string Path,bool List,string Volume,bool FromHome,string Target,string Key,string Scope,string ParentKey)? PendingFolder;
        internal void OpenFiles(string folder,bool asList=false,string volumeId=null,string target=null,string key=null,string scope=null,string parentKey=null)
        {
            PendingFolder=(folder,asList,volumeId,Current==PageId.Home,target,key,scope,parentKey);
            Navigate(PageId.Files);
        }
        internal void StatsFor(string id)
        {
            Navigate(PageId.Stats);
            ((StatsView)views[PageId.Stats]).OpenApp(id);
        }
        internal void ShowPanel(string title, FrameworkElement content, UIElement footer = null, double width = 453, string key = "")
        {
            CancelQuestion();StopSpaceTool();StopSheet();
            if (!Shade.IsVisible)
                beforeDrawer = Keyboard.FocusedElement;
            bool sheet=key.StartsWith("sheet:",StringComparison.Ordinal);
            Drawer.HorizontalAlignment=sheet?HorizontalAlignment.Center:HorizontalAlignment.Right;
            Drawer.VerticalAlignment=sheet?VerticalAlignment.Center:VerticalAlignment.Stretch;
            Drawer.CornerRadius=new CornerRadius(sheet?16:0);
            Drawer.Margin=sheet?new Thickness(16,10,16,18):new Thickness(0);
            Drawer.BorderThickness=sheet?new Thickness(1):new Thickness(1,0,0,0);
            SheetShadow.Visibility=Ui.Show(sheet);
            PaneScroll.Padding=sheet?new Thickness(22,12,22,14):new Thickness(22,16,22,24);
            Drawer.Width = Math.Min(width, Math.Max(360, ActualWidth - 65));
            Drawer.MaxWidth=Math.Max(360,ActualWidth-38);
            System.Windows.Automation.AutomationProperties.SetName(Dismiss,sheet?"关闭弹窗":"关闭侧栏");
            if(sheet)sheetToken=new CancellationTokenSource();
            panelKey = key;
            PaneTitle.Text = title;
            PaneContent.Content = content;
            PaneFoot.Child = footer;
            PaneFoot.Visibility = Ui.Show(footer != null);
            Shade.Visibility = Visibility.Visible;
            PaneScroll.ScrollToTop();
            if(IsActive)Dismiss.Focus();
        }
        internal void HideDrawer()
        {
            if (Shade.Visibility != Visibility.Visible)
                return;
            CancelQuestion();StopSpaceTool();StopSheet();
            if (panelKey.StartsWith("verify:",StringComparison.Ordinal)) checkingCapacity?.Cancel();
            Shade.Visibility = Visibility.Collapsed;
            if(Current==PageId.Home)Home.Surface.QueueRefit();
            panelKey = "";
            PaneContent.Content = null;
            PaneFoot.Child = null;
            if (beforeDrawer is UIElement el && el.IsVisible)
                el.Focus();
            beforeDrawer = null;
        }
        private void CloseShade(object s, MouseButtonEventArgs e) => HideDrawer();
        private void ClosePanel(object s, RoutedEventArgs e) => HideDrawer();

        internal void Toast(string text, bool warning = false)
        {
            if (shuttingDown)
                return;
            ToastLabel.Text = text;
            ToastBox.Background = Appearance.Raw(warning ? "#87472F" : "#163E40");
            ToastBox.Visibility = Visibility.Visible;
            toastTimer.Stop();
            toastTimer.Interval = TimeSpan.FromSeconds(warning ? 8 : 4.3);
            toastTimer.Start();
        }
        private void DismissToast(object s, MouseButtonEventArgs e) => HideToast();
        private void HideToast()
        {
            toastTimer.Stop();
            ToastBox.Visibility = Visibility.Collapsed;
        }
        internal void Alert(string title, Exception ex)
        {
            if (shuttingDown)
                return;
            if (IsTest)
                throw new InvalidOperationException(title, ex);
            Toast(title + "。" + Info.ShortError(ex), true);
        }
        internal void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex) { Alert("未能完成操作", ex); }
        }
        internal bool Idle()
        {
            if (Busy)
            {
                Toast("有任务正在运行，请等待完成或先取消。");
                return false;
            }
            return true;
        }
        private void CancelClicked(object s, RoutedEventArgs e)
        {
            activity?.Cancel();
            CancelWork.IsEnabled = false;
            ProgressStage.Text = "正在安全停止";
        }
        private void ReportProgress(ProgressInfo info)
        {
            ProgressStage.Text = info.Stage;
            ProgressDetail.Text = info.Detail;
            ProgressCount.Text = info.Caption ?? (info.Count == 0 && info.Bytes == 0 ? "" : info.Count.ToString("N0", Info.Display) + " 项   " + Info.Bytes(info.Bytes));
            Bar.IsIndeterminate = !info.Progress.HasValue;
            Bar.Value = Math.Max(0, Math.Min(1, info.Progress ?? 0));
            if (!IsTest && TaskbarItemInfo != null)
            {
                TaskbarItemInfo.ProgressValue = Bar.Value;
                TaskbarItemInfo.ProgressState = Bar.IsIndeterminate ? System.Windows.Shell.TaskbarItemProgressState.Indeterminate : System.Windows.Shell.TaskbarItemProgressState.Normal;
            }
        }
        internal async Task<T> Run<T>(string title, Func<CancellationToken, IProgress<ProgressInfo>, T> execute, bool sta = false, int delayMs = 0) where T : class
        {
            if (!Idle() || shuttingDown)
                return null;
            var ct = new CancellationTokenSource();
            activity = ct;
            bool shown = false;
            var last = new ProgressInfo { Stage = title, Detail = "正在准备…" };
            void Show()
            {
                if (activity != ct || ct.IsCancellationRequested || shuttingDown || closeAfter) return;
                if (!IsTest && TaskbarItemInfo == null)
                    TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo();
                shown = true;
                CancelWork.IsEnabled = true;
                HideToast();
                ReportProgress(last);
                ProgressArea.Visibility = Visibility.Visible;
            }
            async Task ShowIfStillRunning()
            {
                await Task.Delay(delayMs);
                Show();
            }
            if (delayMs > 0) _ = ShowIfStillRunning();
            else Show();
            var progress = new Progress<ProgressInfo>(info =>
            {
                if (activity != ct || ct.IsCancellationRequested) return;
                last = info;
                if (shown) ReportProgress(info);
            });
            try
            {
                await WaitForSilent();
                ct.Token.ThrowIfCancellationRequested();
                if (sta)
                    return await StaThread.Run(() => execute(ct.Token, progress));
                return await Task.Run(() => execute(ct.Token, progress));
            }
            catch (OperationCanceledException) { Toast("已取消，未提交未完成的结果。"); return null; }
            catch (Exception ex) { Alert(title + "未完成", ex); return null; }
            finally
            {
                if (shown)
                {
                    ProgressArea.Visibility = Visibility.Collapsed;
                    Bar.IsIndeterminate = false;
                    if (TaskbarItemInfo != null)
                        TaskbarItemInfo.ProgressState = System.Windows.Shell.TaskbarItemProgressState.None;
                }
                activity = null;
                ct.Dispose();
                if (closeAfter)
                    _ = Dispatcher.BeginInvoke(new Action(Close), DispatcherPriority.Background);
            }
        }
        internal void SetAppearance(bool dark)
        {
            Appearance.Apply(dark);
            Db.Toggle("night",dark);
            Background=Frame.Background=Desk.Paper;
            Home?.Surface?.ThemeChanged();
            if(initialized)RefreshArtwork(null);
        }
        private void WindowSized(object sender, SizeChangedEventArgs e)
        {
            if (initialized)
            {
                Drawer.MaxWidth=Math.Max(360,ActualWidth-38);
                Adapt();
            }
        }
        private bool immersive;
        internal void UseCanvas(bool active)
        {
            if (immersive == active) return;
            immersive = active;
            WindowButtons.Visibility=Visibility.Visible;
            Mini.Height=Maxi.Height=Quit.Height=40;
            OldBreadcrumb.Visibility = Ui.Show(!active);
            Rail.Visibility = Visibility.Visible;
            Grid.SetRow(ContentArea,active ? 0 : 1);
            Grid.SetRowSpan(ContentArea,active ? 2 : 1);
            Adapt();
        }
        private void Adapt()
        {
            bool narrow = ActualWidth < 1080 || Db.Flag("foldRail");
            NavWidth.Width = new GridLength(narrow ? 75 : 198);
            Rail.Tag = narrow ? "narrow" : "wide";
            RailToggle.ToolTip = ActualWidth<1080 ? "窄窗口自动收起，点击查看导航" : narrow ? "展开导航" : "收起导航";
            ProductName.Visibility = Ui.Show(!narrow);
            if(immersive){ContentArea.Margin = new Thickness(0);return;}
            ContentArea.Margin = new Thickness(Compact ? 18 : 29, ActualHeight < 670 ? 2 : 10, Compact ? 18 : 29, ActualHeight < 670 ? 10 : 20);
        }
        private void ToggleRail(object sender,RoutedEventArgs args)
        {
            if(ActualWidth<1080)
            {
                var menu=new ContextMenu{PlacementTarget=RailToggle,Placement=System.Windows.Controls.Primitives.PlacementMode.Right};
                void Entry(string label,Action go){var m=new MenuItem{Header=label};m.Click+=(s,e)=>go();menu.Items.Add(m);}
                Entry("主页",ShowHome);
                foreach(var page in new[]{PageId.Apps,PageId.Files,PageId.Collections,PageId.Stats,PageId.Jobs,PageId.Settings})
                    Entry(nav[(int)page].Content.ToString(),()=>Navigate(page));
                menu.IsOpen=true;
                return;
            }
            Db.Toggle("foldRail",!Db.Flag("foldRail")); Adapt();
        }
        private void ShowHome()
        {
            if(Current!=PageId.Home)Navigate(PageId.Home);
            Home.Surface.SelectDrive(Home.Surface.Selected);
        }
        private void GoHomeClick(object sender,RoutedEventArgs e)=>ShowHome();
        internal bool TryBack()
        {
            if(!initialized || WelcomeLayer.IsVisible)return false;
            if(Shade.IsVisible){HideDrawer();return true;}
            if(RelationHost.Content is RelationBoard board){board.Back();return true;}
            if(Current==PageId.Home)return Home.Surface.Back();
            return Current==PageId.Files && Files.BackOne();
        }
        private void KeyPressed(object sender, KeyEventArgs e)
        {
            if (!initialized)
                return;
            if((e.Key==Key.System && e.SystemKey==Key.Left) || (e.Key==Key.Back && Keyboard.Modifiers==ModifierKeys.None &&
               !(Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox)))
            {
                e.Handled=TryBack();
                return;
            }
            if(WelcomeLayer.IsVisible)
            {
                if(e.Key==Key.Escape){SkipWelcome(null,null);e.Handled=true;}
                return;
            }
            if (e.Key == Key.F1)
            {
                Try(Shell.OpenGuide);
                e.Handled = true;
                return;
            }
            if(!Shade.IsVisible && RelationHost.Content is RelationBoard board)
            {
                if(e.Key==Key.Escape){CloseBoard();e.Handled=true;}
                else if(e.Key==Key.F5){board.Refresh();e.Handled=true;}
                else if((Keyboard.Modifiers&ModifierKeys.Control)!=0)board.Shortcut(e);
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (Shade.IsVisible)
                {
                    HideDrawer();
                    e.Handled = true;
                    return;
                }
                if (ToastBox.IsVisible)
                {
                    HideToast();
                    e.Handled = true;
                    return;
                }
            }
            if (Shade.IsVisible)
                return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if (e.Key >= Key.D1 && e.Key <= Key.D7)
                {
                    if(e.Key==Key.D1)ShowHome();
                    else if(e.Key==Key.D2 && Current==PageId.Home) Home.Surface.OpenFileList();
                    else Navigate((PageId)((int)e.Key - (int)Key.D1));
                    e.Handled = true;
                }
                else if (e.Key == Key.F)
                {
                    views[Current].FocusSearch();
                    e.Handled = true;
                }
            }
            if(e.Key==Key.R && Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift))
            {
                e.Handled = true;
                _ = RefreshAll();
            }
            if(e.Key==Key.F5 && Current==PageId.Stats && views.TryGetValue(PageId.Stats,out var stats))
            { e.Handled=true; ((StatsView)stats).RefreshSystem();return; }
            if(e.Key==Key.F5 && Current==PageId.Collections){Reload();e.Handled=true;return;}
            if (e.Key == Key.F5 && Current == PageId.Apps)
            {
                e.Handled = true;Home.RefreshList();return;
            }
            if (e.Key == Key.F5 && Current == PageId.Home)
            {
                e.Handled = true;
                Home.Surface.RefreshScope();
            }
        }
        private void MinimizeClick(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void MaximizeClick(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        private void CloseClick(object s, RoutedEventArgs e) => Close();
        private void ShellState(object s, EventArgs e)
        {
            if (Frame == null)
                return;
            bool max = WindowState == WindowState.Maximized;
            if (max) CheckWorkArea();
            Maxi.Content = max ? "\uE923" : "\uE922";
            Maxi.ToolTip = max ? "还原" : "最大化";
            System.Windows.Automation.AutomationProperties.SetName(Maxi,Maxi.ToolTip.ToString());
        }
        internal void Reveal()
        {
            if (shuttingDown)
                return;
            Show();
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
            Focus();
            if (tray != null)
                tray.Visible = false;
        }
        private void HideToTray()
        {
            if (tray == null)
            {
                trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(typeof(MainWindow).Assembly.Location);
                tray = new Forms.NotifyIcon { Icon = trayIcon, Text = Info.Title };
                tray.DoubleClick += (s, e) => Dispatcher.Invoke(Reveal);
                var menu = new Forms.ContextMenuStrip();
                menu.Items.Add("打开空间管理器", null, (s, e) => Dispatcher.Invoke(Reveal));
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("退出程序", null, (s, e) => Dispatcher.Invoke(ForceExit));
                tray.ContextMenuStrip = menu;
            }
            tray.Visible = true;
            MonitorUpdated();
            Hide();
        }
        internal void ForceExit()
        {
            skipTray = true;
            Close();
        }
        private void WindowClosing(object sender, CancelEventArgs e)
        {
            if (shuttingDown)
                return;
            if (!skipTray && !IsTest && !closeAfter && Db.Flag("historyTrayOnClose"))
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            if (Busy)
            {
                e.Cancel = true;
                if (!closeAfter && Ui.Confirm(this, "仍有任务在运行", "将安全停止当前任务，保留已提交的结果和待核对的副本。", "停止后退出"))
                {
                    closeAfter = true;
                    activity.Cancel();
                    if (!IsVisible)
                        Reveal();
                }
                return;
            }
            if (silentIndex != null)
            {
                e.Cancel = true;
                closeAfter = true;
                silentIndex.Cancel();
                return;
            }
            CancelQuestion();StopSpaceTool();StopSheet();CloseBoard(false);
            shuttingDown = true;
            Icons.Invalidated-=OnArtworkInvalidated;
            checkingCapacity?.Cancel();

            delayedCheck.Stop();
            volumeTimer.Stop();
            changeTimer.Stop();
            foreach(var feed in feeds.Values)feed.Dispose();
            feeds.Clear();
            toastTimer.Stop();
            if (source != null && !source.IsDisposed)
                source.RemoveHook(Notifications);
            if (tray != null)
            {
                tray.Visible = false;
                tray.ContextMenuStrip?.Dispose();
                tray.Dispose();
                trayIcon?.Dispose();
            }
            foreach (var view in views.Values)
                if (view is IDisposable d)
                    d.Dispose();
        }
        private void WindowClosed(object s, EventArgs e)
        {
            StopSheet();
            if (exiting)
                return;
            exiting = true;
            Db.Dispose();
            if (!IsTest)
                Application.Current.Shutdown();
        }
    }
}
