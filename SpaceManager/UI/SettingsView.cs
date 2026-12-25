using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    internal sealed class SettingsView : UserControl, ISpaceView
    {
        private readonly MainWindow host;
        private readonly StackPanel sections;
        private readonly ScrollViewer scroll;
        public SettingsView(MainWindow owner)
        {
            host = owner;
            var screen = new DockPanel();
            Content = screen;
            var title = Ui.Text("设置", "PageTitle").Gap(0, 17).AddTo(screen);
            DockPanel.SetDock(title, Dock.Top);
            sections = new StackPanel { Margin = new Thickness(0, 0, 10, 10) };
            scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = sections };
            scroll.AddTo(screen);
        }
        public void FocusSearch()
        {
            scroll.Focus();
        }
        public void Tick()
        {
        }
        public void Reload()
        {
            double y = scroll.VerticalOffset;
            sections.Children.Clear();
            var display = new StackPanel();
            Ui.Text("主页与外观", "SectionTitle").AddTo(display);
            var theme = new CheckBox { Content="深色外观",IsChecked=Desk.Dark }.Gap(9,4).AddTo(display);
            theme.Click += (s,e)=>{host.SetAppearance(theme.IsChecked==true);Reload();};
            Check(display,"关闭向左吸附与回弹动效","disableMotion");
            Ui.Text("游戏和应用优先显示本机图标。打开详情可更换，自动匹配不会联网。关闭 Windows 窗口内动画时，方块直接就位。","Body","Dim",13).Gap(5).AddTo(display);
            Ui.Btn("核对应用和游戏图标…",()=>_=host.CheckArtwork(),"Link").Gap(6).AddTo(display);
            Ui.Card(display,19).Gap(0,14).AddTo(sections);
            var changes=new StackPanel();
            Ui.Text("空间分析","SectionTitle").AddTo(changes);
            Check(changes,"暂停保存磁盘空间变化","pauseSpaceHistory");
            Ui.Explanation("完成扫描时，在本机索引保留容量、分类、主要对象与一级文件夹的占用摘要，以及旧安装目录核对所需的应用名称与目录身份。保留最近两次，近 48 小时按小时、更早按天精简，正常保留 45 天。暂停后既有记录仍可查看。","Hint").Gap(4).AddTo(changes);
            Check(changes,"剩余空间不足 10% 时，在概览提醒我","lowSpaceHint");
            Check(changes,"专业模式，显示文件身份与详细计量","expertView");
            Ui.Card(changes,19).Gap(0,14).AddTo(sections);
            var ai=new StackPanel();
            var service=AiSettings.Load(host.Db);
            Ui.Pair(Ui.Text("文件问答与模型复核  ·  "+service.ServiceName,"SectionTitle"),Ui.Badge(service.Enabled?"逐批确认":"已关闭")).AddTo(ai);
            Ui.Text("在文件整理中选中一项后点击“问 AI”。只有主动确认才发送预览中的问题与摘要，回答不会执行文件操作。","Body","Sub",13).Gap().AddTo(ai);
            var analyze=Ui.Btn("选择目录复核",()=>host.SelectForModel(host.Home.Surface.Selected),"Primary");
            analyze.IsEnabled=service.Enabled && host.Data.Volumes.Any(x=>x.Generation>0 && x.Supported);
            Ui.Row(Ui.Btn(service.IsDeepSeek?"配置 DeepSeek":"模型、密钥与预算",host.ConfigureAi),analyze.Gap(0,0,10)).Gap(12).AddTo(ai);
            Ui.Card(ai,19).Gap(0,14).AddTo(sections);
            var first = new StackPanel();
            Ui.Pair(Ui.Text("Windows 使用历史","SectionTitle"),
                Ui.Btn("查看使用统计",()=>host.Navigate(PageId.Stats),"Flat")).AddTo(first);
            Ui.Text("只读当前 Windows 账户的应用历史。不监听窗口，不记录输入，关闭空间管理器不影响 Windows 自身的记录。","Body","Sub",13).Gap(8).AddTo(first);
            Ui.Text("只显示能匹配的应用和游戏。使用时长为 Windows 累计前台时间，可能包含空闲，不能推算每天的使用时间。","Body","Dim",13).Gap(5).AddTo(first);
            Ui.Line().AddTo(first);
            Check(first,"关闭主窗口后保留在托盘（可选）","historyTrayOnClose");
            Ui.Text("托盘仅用于快速返回，可右键退出。查看历史无需常驻。","Body","Dim",13).Gap(2).AddTo(first);
            var excluded = host.Prefs.Values.Where(x => x.Excluded).ToList();
            if (excluded.Count > 0)
            {
                Ui.Section("已排除的应用").AddTo(first);
                foreach (var p in excluded)
                {
                    var button = Ui.Btn("恢复显示", () => { var copy = p.Copy(); copy.Excluded = false; host.WritePref(copy); }, "Link");
                    Ui.Pair(Ui.Text(host.Data.Get(p.Id)?.Name??"未关联的应用"),button).Gap(4).AddTo(first);
                }
            }
            Ui.Card(first, 19).AddTo(sections);

            var scan = new StackPanel();
            Ui.Pair(Ui.Text("扫描与本机数据", "SectionTitle"), Ui.Btn("查看扫描报告", host.ScanReport, "Link")).AddTo(scan);
            Check(scan, "启动时更新应用登记", "scanStartup");
            Check(scan, "完整扫描时逐个读取文件属性", "serialScan");
            Ui.Explanation("默认对较大的目录最多并行读取 3 项。勾选后从下次完整扫描开始限制为 1 项，适合希望减少 CPU 占用时使用。两种方式的计量规则相同。").Gap(2,5).AddTo(scan);
            Check(scan, "打开详情时在本机核对工程与照片关联", "detailReferences");
            Ui.Explanation("读取已索引的工程引用、XMP 和部分图片头。提取的线索保存在本机索引，缓存可复用 30 天。关闭后只在你进入关联画板时核对。").Gap(2,5).AddTo(scan);
            Check(scan, "运行期间在后台静默核对变化目录", "watchIndex");
            Ui.Row(Ui.Btn("重新核对全部磁盘",()=>_ = host.RefreshAll(),"Flat"),
                Ui.Btn("重建文件索引",host.RebuildIndex,"Link").Gap(0,0,10)).Gap(10,6).AddTo(scan);
            Ui.Text("启动时优先重放可读变更日志。没有连续日志时只抽查部分已知目录，仍保留待核对标记。文件操作后会单独复查。F5 核对当前盘，缺少连续变更记录时将完整核对该盘。点击首页用量可查看差额和索引状态。", "Body", "Dim", 13).Gap(4).AddTo(scan);
            Ui.Row(Ui.Btn("用已有索引重新分类",()=>_ = host.ReclassifyIndexed(),"Link"),
                Ui.Btn("已保存的归属更正与撤销",host.ReviewHistory,"Link").Gap(0,0,6)).Gap(8).AddTo(scan);
            Ui.Line().AddTo(scan);
            Ui.Text(Info.Portable ? "数据位置  ·  便携版，保存在程序旁的 Data 文件夹" : "数据位置  ·  当前用户", "Hint").AddTo(scan);
            Ui.PathText(host.Db.DirectoryPath).Gap(4).AddTo(scan);
            if(!string.IsNullOrEmpty(host.Db.UpgradeSource))
            {
                Ui.Explanation("本次启动前的主库副本已通过完整性检查。旧版只能使用升级前的独立副本。","Body","Green",13).Gap(8).AddTo(scan);
                Ui.PathText(host.Db.UpgradeSource).Gap(3).AddTo(scan);
            }
            Ui.Text("本机备份包含应用、标签、合集成员、人工关联和排除记录、手动纠正、操作记录和可能保留的旧版统计，不含文件索引和模型密钥。请妥善保管备份。", "Body", "Dim", 13).Gap(6).AddTo(scan);
            Ui.Row(Ui.Btn("打开数据文件夹", () => host.Try(() => Shell.ShowLocation(host.Db.DirectoryPath)), "Link"),
                Ui.Btn("另存本机备份…", Backup, "Flat").Gap(0, 0, 12)).Gap(10).AddTo(scan);
            Ui.Card(scan, 19).Gap(14).AddTo(sections);

            var help = new StackPanel();
            Ui.Text("文件处理规则", "SectionTitle").AddTo(help);
            Ui.Text("只处理本机固定 NTFS 卷上的普通文件和独立资料夹。链接、硬链接、占位、附加数据流、特殊属性、过长路径和自定义权限会跳过。含此类文件的整个资料夹也会保留。").Gap(8).AddTo(help);
            Ui.Text("同盘移动保留文件身份。跨盘先复制并逐项校验内容及时间，整批目标通过后再把原件放进回收站。副本继承目标目录权限。重名、空间不足或内容变化时不会覆盖原件。", "Body").Gap(6).AddTo(help);
            Ui.Text("Ctrl+1 主页　Ctrl+2 文件整理　Ctrl+3 使用统计　Ctrl+4 应用管理　Ctrl+5 操作记录　Ctrl+6 设置　Ctrl+7 合集\nCtrl+F 搜索　F5 刷新　Esc 返回\n文件整理中 Ctrl+L 输入路径，Alt+左右键切换目录。Ctrl+I 反选，Ctrl+Shift+C 复制路径，Alt+Enter 查看属性。Ctrl+M 移动，Delete 预览回收。", "Body", "Dim", 13).Gap(10).AddTo(help);
            Ui.Card(help, 19).Gap(14).AddTo(sections);
            var about = new StackPanel();
            Ui.Pair(Ui.Text(Info.Title, "SectionTitle"), Ui.Badge("v" + Info.Version + "  ·  x64")).AddTo(about);
            Ui.Text("Windows 10 22H2　/　.NET Framework 4.8　/　SQLite " + host.Db.SQLiteVersion, "Body", "Dim", 13).Gap(5).AddTo(about);
            var guide = Ui.Btn("打开离线使用说明   F1", () => host.Try(Shell.OpenGuide), "Link");
            guide.HorizontalAlignment = HorizontalAlignment.Left;
            guide.Gap(8).AddTo(about);
            Ui.Card(about, 19).Gap(14).AddTo(sections);
            scroll.ScrollToVerticalOffset(y);
        }
        private void Backup()
        {
            if (!host.Idle())
                return;
            if (!Ui.Confirm(host, "备份本机数据", "备份包含私人路径、标签及旧版记录，不包含应用和资料文件本身。请选择只有自己可访问的位置。备份不加密，不包含 Windows 系统历史。", "选择保存位置"))
                return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "保存数据库副本",
                Filter = "空间管理器本机备份 (*.db)|*.db",
                FileName = "空间管理器备份-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".db",
                DefaultExt = ".db",
                AddExtension = true,
                OverwritePrompt = false
            };
            if (dialog.ShowDialog(host) != true)
                return;
            host.Try(() =>
            {
                new FilePolicy(host.Data, host.Db.DirectoryPath).Guard(System.IO.Path.GetDirectoryName(dialog.FileName), true);
                host.Db.BackupTo(dialog.FileName);
                host.Toast("本机备份已保存并通过完整性检查。");
            });
        }
        private void Check(StackPanel parent, string caption, string key)
        {
            var c = new CheckBox { IsChecked = host.Db.Flag(key,key is "watchIndex" or "detailReferences"), Content = caption }.Gap(8, 3).AddTo(parent);
            c.Click += (s, e) => host.Db.Toggle(key, c.IsChecked == true);
        }
    }
}
