using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal void ScanReport()
        {
            var content = new StackPanel();
            Ui.Text(Data.Whole ? "全盘只读扫描" : Data.Volumes.Any(x=>x.Generation>0)?"部分磁盘已建立索引":"应用目录扫描", "PageTitle", "Ink", 21).AddTo(content);
            Ui.Text(Data.Stamp.HasValue ? Info.Time(Data.Stamp) + "  ·  " + TimeSpan.FromMilliseconds(Data.DurationMs).TotalSeconds.ToString("N1", Info.Display) + " 秒" : "尚无完整扫描结果", "Hint").Gap(5, 10).AddTo(content);
            Ui.Text("磁盘已用是 Windows 提供的卷读数。应用实测只汇总可归属的已分配字节。硬链接去重，跨应用引用单列。").AddTo(content);
            foreach (var v in Data.Volumes)
            {
                var p = new StackPanel();
                Ui.Pair(Ui.Text(v.Name + "  " + (v.Label != "" ? v.Label : "本地磁盘"), "SectionTitle"), Ui.Badge(v.Online ? v.Format : "已离线")).AddTo(p);
                var size = Data.Apps.Sum(a => a.SizeOn(v.Id, !v.Online) ?? 0);
                void Measure(string label, string value)
                {
                    Ui.Pair(Ui.Text(label, "Hint"), Ui.Text(value, "Body", "Ink", 13)).Gap(4).AddTo(p);
                }
                Ui.Meter(v.Total > 0 ? (double)v.Used / v.Total : 0, Ui.DriveColor(v.Name)).Gap(12, 8).AddTo(p);
                Measure(v.Online ? "磁盘已用" : "上次磁盘已用", v.WholeVolumeKnown ? Info.Bytes(v.Used) : "账户口径，整卷未知");
                Measure("当前用户可用", v.Online ? Info.Bytes(v.Available) : "离线");
                if (v.Cluster > 0)
                    Measure("分配单元", Info.Bytes(v.Cluster));
                if (v.Removable)
                    Ui.Text("移动设备只读，不执行移动或回收。", "Body", "#925322", 12.5).Gap(5).AddTo(p);
                if(v.Generation==0 && v.Supported)
                {
                    Ui.Explanation(v.IndexError??"本盘还没有已发布的文件索引，下方可能是历史汇总。","Body","Sub",13).Gap(8).AddTo(p);
                    Ui.Btn("补齐本盘索引",()=>{HideDrawer();_=RefreshDisk(v);},"Link").Gap(5).AddTo(p);
                }
                if(v.DeferredFolders>0)Measure("补扫时暂时受限的目录",v.DeferredFolders+" 个");
                if (v.SweepTime > 0)
                {
                    Measure("应用和游戏", Info.Bytes(v.Generation>0?v.Breakdown.Where(x=>x.Kind==Kind.App||x.Kind==Kind.Game).Sum(x=>x.Bytes):size));
                    Measure("跨对象共享", Info.Bytes(v.Shared));
                    if(v.Generation>0)
                    {
                        Measure("其中登记冲突",Info.Bytes(v.ConflictBytes));
                        Measure("尚未分到具体游戏",Info.Bytes(v.UnresolvedGames));
                        Measure("已计量合计",Info.Bytes(v.Measured));
                        Measure("已找到，尚未分类",Info.Bytes(v.PendingBytes)+(v.Measured>0?"  ·  "+((double)v.PendingBytes/v.Measured).ToString("P2"):"  ·  无样本"));
                        Measure("计量覆盖率",v.Used<=0?"无样本":v.Measured>v.Used?"读数变化，需复核":((double)v.Measured/v.Used).ToString("P2"));
                        if(v.IndexError!=null || v.NeedsCheck)Ui.Text(v.IndexError??"存在待核对的变化，请按 F5。","Hint").Gap().AddTo(p);
                        if(v.Skipped>0)Ui.Btn("查看跳过原因",()=>ShowSkipped(v),"Link").Gap().AddTo(p);
                    }
                    else if (v.Whole) Measure("其他可读取文件", Info.Bytes(v.Other));
                    Measure("已扫描文件数", v.Files.ToString("N0", Info.Display));
                    Measure("跳过或受限项", v.Skipped.ToString("N0", Info.Display));
                    if(v.Generation>0)Measure("占用差额",v.Difference.HasValue?Info.Signed(v.Difference.Value):"整卷未知");
                    Ui.Explanation(Info.Time(v.LastScan)+"  ·  "+(v.Generation>0?"已发布文件索引":v.Whole?"历史汇总 · 未建立有效文件索引":"应用目录范围"),"Hint").Gap(8).AddTo(p);
                }
                else
                    Ui.Text(v.Supported ? "尚无本盘快照" : "当前卷不可扫描", "Hint").Gap(9).AddTo(p);
                Ui.Btn(v.Legacy?"旧版汇总与日期":"查看构成与变化",()=>ShowBalance(v),"Link").Gap(7).AddTo(p);
                Ui.Card(p).Gap(12).AddTo(content);
            }
            var indexed=Data.Volumes.Where(x=>x.Supported && x.Generation>0 && x.IndexError==null).ToArray();
            if(indexed.Length>0)
            {
                Ui.Section("已建立索引的在线磁盘").AddTo(content);
                long measured=indexed.Sum(x=>x.Measured),pending=indexed.Sum(x=>x.PendingBytes);
                Ui.Explanation("已计量 "+Info.Bytes(measured)+"   ·   已找到，尚未分类 "+Info.Bytes(pending)+(measured>0?"（"+((double)pending/measured).ToString("P2")+"）":"")).AddTo(content);
                Ui.Explanation("只包含有有效索引的磁盘。未核实的卷读数差额单独报告，不能当作可释放空间。","Hint").Gap(4).AddTo(content);
            }
            if (Data.Warnings.Count > 0)
            {
                Ui.Section("需要留意").AddTo(content);
                foreach (var warning in Data.Warnings)
                    Ui.Text(warning, "Body", "#935B26").Gap(4).AddTo(content);
            }
            Ui.Section("如何理解差额").AddTo(content);
            Ui.Text("应用目录之外的个人文件、系统元数据、快照、访问限制以及扫描期间的写入都会造成差额。全盘扫描也无法覆盖全部存储层。扫描器只读文件属性，不沿联接重复计算。").AddTo(content);
            Ui.Text("“≥”表示还有不可读取或离线的部分。登记估计仅供参考。GiB 以 1024³ 字节计算。", "Body").Gap(10).AddTo(content);
            var bottom = Ui.Row(Ui.Btn("返回", HideDrawer), Ui.Btn("重新扫描应用", async () => { if (!Idle()) return; HideDrawer(); await Scan(); }, "Primary").Gap(0, 0, 10));
            bottom.HorizontalAlignment = HorizontalAlignment.Right;
            ShowPanel("扫描报告", content, bottom, 470);
        }
        internal void AddPortable()
        {
            if (!Idle())
                return;
            var file = new OpenFileDialog
            {
                Title = "选择应用的主程序",
                Filter = "Windows 应用程序 (*.exe)|*.exe",
                Multiselect = false,
                CheckFileExists = true,
                DereferenceLinks = false,
                AddExtension = false
            };
            if (file.ShowDialog(this) != true)
                return;
            Try(() =>
            {
                string path = FilePolicy.CleanInput(file.FileName);
                if (!Ntfs.SafeParents(path, out var reason) || !Ntfs.VolumeAt(path).Supported)
                    throw new IOException(reason == "" ? "只支持本机 NTFS" : reason);
                if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("只能选择主程序文件");
                var known = Data.Apps.FirstOrDefault(a => Ntfs.Same(path, a.Exe));
                if (known != null)
                {
                    InspectApp(known);
                    Toast("该主程序已在列表中。");
                    return;
                }
                string dir = Path.GetDirectoryName(path);
                var body = new StackPanel();
                Ui.Text("添加应用", "SectionTitle").AddTo(body);
                Ui.Text("不运行所选程序。请确认所在文件夹是否只包含这一款应用。").Gap(8, 10).AddTo(body);
                Ui.PathText(path).AddTo(body);
                Ui.Text("显示名称", "Hint").Gap(14, 5).AddTo(body);
                var input = Ui.Edit(Path.GetFileNameWithoutExtension(path), "应用名称").AddTo(body);
                bool allowed = Discovery.ReasonableRoot(dir) && !Data.Apps.SelectMany(a => a.Roots).Any(r => Ntfs.Inside(dir, r.Path) || Ntfs.Under(r.Path, dir));
                var directory = new CheckBox { Content = "按整个独立文件夹核算", IsChecked = false, IsEnabled = allowed }.Gap(15, 4).AddTo(body);
                Ui.Text(allowed ? "默认只按已选主程序计量。勾选后会统计其所在文件夹内的所有可访问文件。" : "所在文件夹可能包含其他应用或个人资料，本次只统计主程序。", "Body", "Dim", 13).AddTo(body);
                var window = Ui.Dialog(this, "添加应用", body, 530);
                var button = Ui.Btn("添加并扫描", () => { if (!string.IsNullOrWhiteSpace(input.Text)) window.DialogResult = true; }, "Primary");
                var cancel = Ui.Btn("取消", () => window.DialogResult = false);
                cancel.IsCancel = true;
                var buttons = Ui.Row(cancel, button.Gap(0, 0, 9));
                buttons.HorizontalAlignment = HorizontalAlignment.Right;
                buttons.Gap(16).AddTo(body);
                if (window.ShowDialog() == true)
                {
                    var p = new Preference
                    {
                        Id = "portable:" + Info.Id(path),
                        ManualName = Info.Clean(input.Text, 100),
                        ManualExe = path,
                        Portable = true,
                        Folders = { directory.IsChecked == true ? dir : path }
                    };
                    WritePref(p);
                    _ = Scan();
                }
            });
        }

        internal void InspectApp(Installed app) => InspectApp(app, 0);
        private void InspectApp(Installed app, int initialPage)
        {
            var a = Data.Get(app.Id) ?? app;
            var pref = GetPref(a.Id);
            var sheet = new StackPanel();
            var heading = new Grid();
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            var label = Ui.Text(a.Badge, "SectionTitle", null, 23);
            label.Foreground = Icons.Paint(a.Name, true);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var medium = new Border { Width = 47, Height = 47, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Left, Background = Icons.Paint(a.Name), Child = label };
            heading.Children.Add(medium);
            int revision=0;
            async void LoadIcon()
            {
                int mine=++revision;
                var eventId = Icons.Ticket(a.Id);
                var icon = await Icons.ForOwner(a.Id,Data);
                if (shuttingDown || mine!=revision || eventId != Icons.Ticket(a.Id))return;
                if(icon==null){medium.Background=Icons.Paint(a.Name);medium.Child=label;return;}
                medium.Background = Brushes.Transparent;
                medium.Child = new Image { Source = icon, Height = 42, Width = 42 };
            }
            LoadIcon();
            TrackArtwork(medium,a.Id,LoadIcon);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = Ui.Text(a.Name, "SectionTitle", "Ink", 19);
            title.TextWrapping = TextWrapping.Wrap;
            title.AddTo(names);
            Ui.Text(string.Join("  ·  ", new[] { AppPurpose.Resolve(a,pref).Name, a.Version }.Where(s => !string.IsNullOrWhiteSpace(s))), "Hint").Gap(4).AddTo(names);
            Grid.SetColumn(names, 1);
            heading.Children.Add(names);
            heading.AddTo(sheet);
            ArtworkControls(a.Id,()=>InspectApp(a,initialPage)).Gap(4).AddTo(sheet);
            if ((a.PackageFamily??"").StartsWith("WorkBuddyShareTarget_",StringComparison.OrdinalIgnoreCase))
                Ui.Explanation("已核实 WorkBuddy 的分享组件。主程序的安装状态需要另行确认，工作资料和模型独立计量并保留。").Gap(7).AddTo(sheet);
            var segments = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
            new Border { Style = Ui.Style("SegmentBox"), Child = segments, HorizontalAlignment = HorizontalAlignment.Stretch }.Gap(14, 3).AddTo(sheet);
            var pages = new StackPanel[4];
            var tabs = new RadioButton[4];
            var titles = new[] { "空间占用", "位置明细", "分类", "使用与管理" };
            for (int i = 0; i < titles.Length; i++)
            {
                int index = i;
                pages[index] = new StackPanel { Visibility = Visibility.Collapsed }.AddTo(sheet);
                tabs[index] = new RadioButton
                {
                    Style = Ui.Style("Segment"), Content = titles[index],
                    Padding = new Thickness(3, 6, 3, 6)
                }.AddTo(segments);
                tabs[index].Checked += (s, e) =>
                {
                    for (int k = 0; k < pages.Length; k++) pages[k].Visibility = Ui.Show(k == index);
                    PaneScroll.ScrollToTop();
                };
            }
            tabs[initialPage].IsChecked = true;
            var content = pages[0];
            var hero = new StackPanel();
            var badge = Ui.Badge(AppPurpose.Resolve(a,pref).Name);
            Ui.Pair(Ui.Text("已核实的在线占用", "Hint"), badge).AddTo(hero);
            Ui.Text((a.HasGap() && a.SizeOn() != null ? "≥ " : "") + Info.Bytes(a.SizeOn()), "PageTitle", "Ink", 26).Gap(4).AddTo(hero);
            string RoleLabel(string role)
            {
                if (string.IsNullOrEmpty(role)) return "其他位置";
                if (role.Contains("缓存")) return "缓存";
                if (role.Contains("本体") || role == "便携目录") return "程序本体";
                if (role == "已知主程序") return "主程序文件";
                return role;
            }
            var parts = new WrapPanel();
            foreach (var bucket in a.Selected().GroupBy(r => RoleLabel(r.Role)).OrderByDescending(g => g.Sum(r => r.Bytes ?? 0)))
            {
                var amount = bucket.Any(r => r.Bytes.HasValue) ? (long?)bucket.Sum(r => r.Bytes ?? 0) : null;
                string partial = amount.HasValue && bucket.Any(r => r.Skip > 0 || !r.Bytes.HasValue) ? "≥ " : "";
                var tip = string.Join("\n", bucket.Select(r => r.Drive + "  " + r.Role + "  " + r.Size));
                var b = Ui.Btn(bucket.Key + "  " + partial + Info.Bytes(amount), () => tabs[1].IsChecked = true, "Quiet");
                b.FontSize = 12.5;
                b.MinHeight = 25;
                b.Padding = new Thickness(8, 4, 8, 4);
                b.Background = Ui.Color("#DCEEE7");
                b.Foreground = Ui.Color("#165E51");
                b.ToolTip = tip + "\n查看位置明细";
                b.Gap(6, 0, 0, 6).AddTo(parts);
            }
            if (parts.Children.Count > 0) parts.Gap(1, 2).AddTo(hero);
            foreach (var g in a.Roots.GroupBy(r => new {r.VolId, r.Historical}))
            {
                var disk = Data.Drive(g.Key.VolId);
                var bytes = g.Any(r => r.Bytes.HasValue) ? g.Sum(x => x.Bytes ?? 0) : (long?)null;
                string description = disk == null ? g.First().Drive : disk.Name;
                if (g.All(x => x.Historical))
                    description += "  ·  上次读数";
                if (!g.Key.Historical && g.Any(r => r.Skip > 0 || !r.Bytes.HasValue || r.Role == "已知主程序") && bytes.HasValue)
                    description += "  ·  部分可读";
                var pair = Ui.Pair(Ui.Text(description, "Hint", "Sub"), Ui.Text(Info.Bytes(bytes), "Hint", "Ink"));
                pair.Gap(9, 4).AddTo(hero);
                var total = a.Roots.Where(r => r.Historical == g.Key.Historical).Sum(x => x.Bytes ?? 0);
                if (bytes.HasValue && total > 0)
                    Ui.Meter((double)bytes.Value / total, Ui.DriveColor(g.First().Drive), 5).AddTo(hero);
            }
            if (!string.IsNullOrWhiteSpace(a.Note))
                Ui.Text(a.Note, "Body", "Sub", 13).Gap(7).AddTo(hero);
            if (a.Estimate.HasValue)
                Ui.Text("登记估计 " + Info.Bytes(a.Estimate) + "，未加入实测量", "Hint").Gap(9).AddTo(hero);
            Ui.Card(hero, 15, "#F1F8F5").Gap(17).AddTo(content);
            var library=Data.Volumes.SelectMany(v=>v.Breakdown.Where(x=>x.Kind==Kind.Game && x.Owner!=a.Id &&
                x.Association.Split('|').Contains(a.Id,Info.CI)).Select(x=>(Disk:v,Part:x))).ToList();
            if(library.Count>0)
            {
                Ui.Section("关联游戏 · 占用单独计算").AddTo(content);
                foreach(var game in library.OrderByDescending(x=>x.Part.Bytes))
                {
                    var b=Ui.Btn(game.Part.Title,()=>ShowOwnership(game.Part.Owner,game.Part.Title),"Link");
                    var text=Ui.Text(game.Disk.Name+"  "+Info.Bytes(game.Part.Bytes),"Hint");
                    Ui.Pair(b,text).Gap(3).AddTo(content);
                }
            }
            if(Data.Volumes.Any(x=>x.Generation>0))
                Ui.Btn("按用途查看 · 关联项目与共享占用",()=>ShowOwnership(a.Id,a.Name),"Link").Gap(8).AddTo(content);
            if (!string.IsNullOrEmpty(a.Publisher))
                Ui.Text(a.Publisher, "Body", "Dim", 13).Gap(10).AddTo(content);
            Ui.Text("来源  " + (string.IsNullOrEmpty(a.SteamId)?a.Source:"游戏平台登记"), "Body", "Dim", 13).Gap(4).AddTo(content);
            content = pages[2];
            Ui.Section("分类").AddTo(content);
            var choices=new ComboBox{ItemsSource=new[]{Kind.App,Kind.Game},SelectedItem=AppPurpose.Resolve(a,pref).Name,MinHeight=35};
            System.Windows.Automation.AutomationProperties.SetName(choices,"分类");
            void ApplyKind(bool automatic)
            {
                var p=GetPref(a.Id);
                var existing=p.TagList.Where(t=>!Kind.Is(t,Kind.App)&&!Kind.Is(t,Kind.Game)).ToList();
                if(!automatic && existing.Count>=20){Toast("已有标签数量达到上限，保留原有分类。",true);return;}
                if(!automatic)existing.Insert(0,choices.SelectedItem as string??Kind.App);
                p.Tags=string.Join("，",existing);
                WritePref(p);HideDrawer();Toast(automatic?"已恢复自动分类。":"分类已更新。");
            }
            Ui.Pair(choices,Ui.Btn("保存",()=>ApplyKind(false),"Primary").Gap(0,0,8)).AddTo(content);
            Ui.Btn("恢复自动识别",()=>ApplyKind(true),"Link").Gap(7).AddTo(content);
            Ui.Explanation("只更改应用或游戏的分类。不会移动文件或改动 Windows 的记录。").Gap(7).AddTo(content);
            content = pages[1];
            Ui.Pair(Ui.Section("安装位置与关联资料"), Ui.Btn("＋ 关联目录", () => Associate(a), "Link").Gap(12)).AddTo(content);
            foreach (var r in a.Roots)
            {
                var folder = new StackPanel();
                Ui.Pair(Ui.Text(r.Role, "SectionTitle", "Ink", 14), Ui.Text(r.Size, "Hint", "Sub")).AddTo(folder);
                Ui.PathText(r.Path).Gap(5).AddTo(folder);
                Ui.Text(r.Status + (r.Scanned > 0 ? "  ·  " + r.Count.ToString("N0", Info.Display) + " 个文件" : ""), "Body", r.Skip > 0 || r.Historical ? "#945C31" : "Dim", 12.5).Gap(3).AddTo(folder);
                Ui.Text(r.Source + (r.Bytes.HasValue ? "  ·  逻辑大小 " + Info.Bytes(r.Logical) : ""), "Body", "Dim", 12).AddTo(folder);
                if (r.Historical && r.Scanned > 0)
                    Ui.Text("上次核实 " + Info.Time(new DateTime(r.Scanned, DateTimeKind.Utc)), "Hint").AddTo(folder);
                var open = Ui.Btn("打开位置", () => Try(() => { RequireVolume(r); Shell.ShowLocation(r.Path); }), "Link");
                open.IsEnabled = !r.Historical;
                var buttons = Ui.Row(open);
                if (r.Role == "关联资料")
                    Ui.Btn("浏览文件", () => Try(() => { RequireVolume(r); OpenFiles(r.Path); }), "Link").Gap(0, 0, 10).AddTo(buttons);
                if (r.Manual && r.Role == "关联资料")
                    Ui.Btn("取消关联", async () =>
                    {
                        if (!Idle() || !Ui.Confirm(this, "取消关联", "只取消这条应用归属，不移动或回收目录。", "取消关联"))
                            return;
                        var p = GetPref(a.Id);
                        p.Folders.RemoveAll(f => Ntfs.Same(f, r.Path) || Ntfs.Same(f, r.SourcePath));
                        WritePref(p);
                        HideDrawer();
                        await Scan();
                    }, "Link").Gap(0, 0, 10).AddTo(buttons);
                buttons.Gap(4).AddTo(folder);
                Ui.Card(folder, 13).Gap(7).AddTo(content);
            }
            if (a.Roots.Count == 0)
                Ui.Text("没有可安全归属的位置。可以手动关联独立目录。").AddTo(content);
            content = pages[3];
            Ui.Section("Windows 使用历史").AddTo(content);
            var history=Ui.Explanation("正在核对系统记录…","Body","Sub",13).Gap(5).AddTo(content);
            async void DisplayHistory()
            {
                await LoadHistory();
                if(shuttingDown)return;
                history.Text=History.Description(a.Id,GetPref(a.Id).Excluded);
            }
            DisplayHistory();
            var ignore=new CheckBox{Content="隐藏此应用匹配到的系统记录",IsChecked=pref.Excluded}.Gap(10).AddTo(content);
            ignore.Click+=(s,e)=>{var p=GetPref(a.Id);p.Excluded=ignore.IsChecked==true;WritePref(p);DisplayHistory();};
            Ui.Text("仅影响空间管理器的显示，不修改 Windows 历史。","Body","Dim",12.5).Gap(5).AddTo(content);
            Ui.Btn("查看系统历史",()=>StatsFor(a.Id),"Link").Gap(5).AddTo(content);
            Ui.Text("主程序识别", "SectionTitle", "Ink", 14).Gap(13, 4).AddTo(content);
            if (pref.ProcessLink != null)
            {
                var actual = pref.ProcessLink.Mapped(Data.Volumes);
                bool valid = actual != null && Ntfs.SafeParents(actual, out _) && Ntfs.TryTag(actual) == pref.ProcessLink.Entity;
                Ui.Text(valid ? "已按主程序匹配 Windows 历史。" : "关联位置已变化或不可读，请重新确认。", "Body", valid ? "Sub" : "#945820", 13).AddTo(content);
                Ui.PathText(actual ?? pref.ProcessLink.Path).Gap(4, 6).AddTo(content);
                Ui.Row(Ui.Btn("更换主程序…", () => LinkProgram(a), "Link"), Ui.Btn("改回自动识别", () =>
                {
                    var current = GetPref(a.Id);
                    current.ProcessLink = null;
                    WritePref(current);
                    InspectApp(a, 3);
                    PaneScroll.ScrollToEnd();
                    Toast("已恢复自动识别，原有统计不变。");
                }, "Link").Gap(0, 0, 9)).AddTo(content);
            }
            else
            {
                Ui.Text("使用时长没有正确归属时，可以选择这款应用的主程序。选择不会启动程序，也不改变目录占用。", "Body", "Dim", 13).AddTo(content);
                Ui.Btn("手动关联主程序…", () => LinkProgram(a), "Link").Gap(4).AddTo(content).HorizontalAlignment = HorizontalAlignment.Left;
            }
            Ui.Section("处理方式").AddTo(content);
            if(PlatformTransfer.Provider(a)!="")
                Ui.Btn("通过官方工具搬家",()=>PlatformOptions(a),"Primary").Gap(4,8).AddTo(content);
            else Ui.Explanation("此项暂不支持直接搬家。普通资料可以单独从文件整理页操作。").Gap(5,8).AddTo(content);
            Ui.Text(a.OnlyManual ? "移除手动条目只取消本机关联，原文件保留。" : "安装目录受保护。需要卸载时，请在系统或游戏平台中确认操作。", "Body", "Dim", 13).AddTo(content);
            var footer = Ui.Row();
            if (a.OnlyManual)
            {
                Ui.Btn("移除手动条目", async () =>
                {
                    if (!Idle() || !Ui.Confirm(this, "移除手动条目", "仅取消应用登记、关联与标签。程序及资料不会删除。", "移除"))
                        return;
                    Db.RemovePreference(a.Id);
                    Prefs.Remove(a.Id);
                    HideDrawer();
                    await Scan();
                }, "WarnButton").AddTo(footer);
            }
            else
                Ui.Btn(a.SteamId != "" ? "前往游戏平台管理" : "系统卸载入口", () => Uninstall(a)).AddTo(footer);
            ShowPanel("应用详情", sheet, footer, 474, "app:" + a.Id);
        }
        private static void RequireVolume(RootInfo r)
        {
            if (r.Historical || r.VolId == "" || !Info.CI.Equals(Ntfs.VolumeAt(r.Path).Id, r.VolId))
                throw new IOException("所在卷已离线或盘符已变化，请先重扫。");
        }
        private async void Associate(Installed a)
        {
            if (!Idle())
                return;
            try
            {
                string dir = Shell.SelectFolder(this, "关联独立资料目录");
                if (string.IsNullOrEmpty(dir))
                    return;
                dir = FilePolicy.CleanInput(dir);
                if (!Discovery.ReasonableRoot(dir) || !Ntfs.SafeParents(dir, out _) || !Ntfs.VolumeAt(dir).Supported)
                    throw new IOException("请选本机 NTFS 上可读取的独立目录，避开系统、共享根和链接。");
                if (a.Roots.Any(r => Ntfs.Same(r.Path, dir) && !r.RequiresReview))
                    throw new IOException("已关联这个目录");
                var overlaps = Data.Apps.Any(t => t.Id != a.Id && t.Roots.Any(r => Ntfs.Inside(dir, r.Path) || Ntfs.Under(r.Path, dir)));
                if (!Ui.Confirm(this, "关联到 " + a.Name, dir + "\n\n将按这个目录核算容量，可在详情取消。不会改动原文件。" +
                    (overlaps ? "\n该位置与现有记录有重叠。手动确认优先，更具体的子目录仍保留独立归属。" : ""), "关联并重扫"))
                    return;
                var p = GetPref(a.Id);
                p.Anchors.RemoveAll(x => Ntfs.Same(x.Path, dir));
                if (!p.Folders.Contains(dir, Info.CI))
                    p.Folders.Add(dir);
                WritePref(p);
                HideDrawer();
                await Scan();
            }
            catch (Exception e) { Alert("关联未完成", e); }
        }
        private void Uninstall(Installed a)
        {
            if (!Idle())
                return;
            bool steam = Steam.Number(a.SteamId);
            if (!Ui.Confirm(this, steam ? "打开 Steam 库" : "打开 Windows「应用和功能」", a.Name +
                (steam ? "\n\n请在 Steam 游戏详情的管理菜单中选择卸载。" : "\n\n在系统列表中搜索上面的应用名称，再由你决定是否卸载。") +
                "\n返回后点击“扫描应用”核实结果。", steam ? "打开 Steam" : "打开系统设置"))
                return;
            Try(() => Shell.OpenPrograms(a));
        }
        private void LinkProgram(Installed app)
        {
            if (!Idle())
                return;
            var picker = new OpenFileDialog
            {
                Title = "选择 " + app.Name + " 的交互主程序",
                Filter = "Windows 主程序|*.exe",
                Multiselect = false,
                DereferenceLinks = false,
                CheckFileExists = true,
                AddExtension = false
            };
            if (picker.ShowDialog(this) != true)
                return;
            Try(() =>
            {
                var file = FilePolicy.CleanInput(picker.FileName);
                if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !LocalProgram.IsMainExecutable(file) || Ntfs.Inside(file, Discovery.Windows) ||
                    Ntfs.Same(file, typeof(MainWindow).Assembly.Location))
                    throw new IOException("请选择独立应用的交互主程序，系统宿主与更新器不适用。");
                var captured = FolderAnchor.Capture(file);
                if (Prefs.Values.Any(p => p.Id != app.Id && p.ProcessLink?.Entity == captured.Entity))
                    throw new IOException("此主程序已关联其他应用，请先取消原有关联。");
                if (Data.Apps.Any(a => a.Id != app.Id && Ntfs.Same(file, a.Exe)))
                    throw new IOException("另一个已登记应用使用此主程序，不能覆盖。");
                if (!Ui.Confirm(this, "关联使用记录", file + "\n\n按此主程序显示 Windows 历史，关联到 " + app.Name + "。系统记录保持不变，文件不会被运行或移动。", "确认关联"))
                    return;
                if (Ntfs.TryTag(file) != captured.Entity)
                    throw new IOException("程序文件已变化，请重新选择。");
                var pref = GetPref(app.Id);
                pref.ProcessLink = captured;
                WritePref(pref);
                InspectApp(app, 3);
                PaneScroll.ScrollToEnd();
                Toast("已保存主程序与应用的关联。");
            });
        }
    }
}
