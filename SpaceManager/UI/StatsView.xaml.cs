using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace SpaceManager
{
    public partial class StatsView : UserControl,ISpaceView
    {
        private readonly MainWindow host;
        private int generation;
        private bool ready;
        private HistoryItem[] visible=Array.Empty<HistoryItem>();
        internal StatsView(MainWindow main)
        {
            host=main;
            InitializeComponent();
            Scope.ItemsSource=new[]{"全部","应用","游戏"};
            Sort.ItemsSource=new[]{"按使用时长","按最近记录","按前台次数","按名称","按占用空间"};
            Sort.SelectedIndex=Scope.SelectedIndex=0;
            ready=true;
        }
        public void FocusSearch(){UsageFind.Focus();UsageFind.SelectAll();}
        public void Tick(){}
        public void Reload()=>RefreshSystem(false);
        internal async void RefreshSystem(bool force=true)
        {
            if(!ready)return;
            int current=++generation;
            Current.Text="正在读取当前账户的 Windows 历史…";
            Refresh.IsEnabled=Export.IsEnabled=Leaders.IsEnabled=false;
            try{
                await host.LoadHistory(force);
                if(current!=generation)return;
                Apply();
                // 手工更改图标或主题后，列表顺序可能完全相同，仍要更新当前可见的图片。
                RefreshImages(null);
            }
            finally{if(current==generation){Refresh.IsEnabled=true;Leaders.IsEnabled=true;}}
        }
        private void RefreshClick(object sender,RoutedEventArgs e)=>RefreshSystem();
        private void SearchChanged(object sender,TextChangedEventArgs e)=>Apply(true);
        private void FilterChanged(object sender,SelectionChangedEventArgs e)=>Apply(true);
        internal void UpdateAmounts()=>Apply();
        private bool resetPending;
        private void Apply(bool reset=false)
        {
            if(!ready)return;
            if(reset)resetPending=true;
            if(host.History.Loading)return;
            reset=resetPending;resetPending=false;
            var book=host.History;
            var items=book.Items;
            Current.Text="Windows 系统历史  ·  "+book.Status;
            Current.ToolTip=book.Issue!=""?book.Issue:book.Status;
            Total.Text=items.Count.ToString("N0",Info.Display);
            Timed.Text=items.Count(r=>r.Source==Kind.App).ToString("N0",Info.Display);
            Mapped.Text=items.Count(r=>r.Source==Kind.Game).ToString("N0",Info.Display);
            string find=(UsageFind.Text??"").Trim();
            Hint.Visibility=Ui.Show(find=="");
            var selection=items.Where(r=>(find==""||r.Name.IndexOf(find,StringComparison.CurrentCultureIgnoreCase)>=0) &&
                (Scope.SelectedIndex switch {
                    1=>r.Source==Kind.App,2=>r.Source==Kind.Game,_=>true
                }));
            var next=(Sort.SelectedIndex switch {
                1=>selection.OrderByDescending(x=>x.Last),2=>selection.OrderByDescending(x=>x.Switches),
                3=>selection.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase),
                4=>selection.OrderByDescending(x=>x.Occupied),
                _=>selection.OrderByDescending(x=>x.Millis).ThenByDescending(x=>x.Last)
            }).ThenBy(x=>x.Name,Info.CI).ThenBy(x=>x.Id,Info.CI).ToArray();
            long max=next.Length==0?1:Math.Max(1,next.Max(r=>r.Millis));
            int rank=0;
            foreach(var row in next){row.Rank=++rank;row.Relative=row.Millis/(double)max;}
            PublishRows(next,reset);
            Empty.Visibility=Ui.Show(visible.Length==0);
            Empty.Text=book.Issue!=""?book.Issue:items.Count==0?
                "暂未找到能明确匹配的应用或游戏记录。\n请在应用管理里扫描应用，或在详情中关联主程序。":"没有匹配的记录。试试其他名称或筛选条件。";
            SpanNote.Text=visible.Length+" 项  ·  使用时长为 Windows 记录的累计前台时间，可能包含空闲。容量取在线盘已核实的合计。";
            Export.IsEnabled=visible.Length>0;
        }

        private void PublishRows(HistoryItem[] next,bool reset)
        {
            if(!reset && Leaders.ItemsSource!=null && visible.Length==next.Length &&
                visible.Select(x=>x.Id).SequenceEqual(next.Select(x=>x.Id),Info.CI))
            {
                for(int i=0;i<next.Length;i++)visible[i].RefreshFrom(next[i]);
                return;
            }
            var scroll=Ui.FindChild<ScrollViewer>(Leaders);
            string selected=(Leaders.SelectedItem as HistoryItem)?.Id;
            bool focus=Leaders.IsKeyboardFocusWithin;
            double offset=scroll?.VerticalOffset??0;
            int target=-1;
            double top=0;
            if(!reset && offset>0 && scroll!=null)
            {
                // 保存第一条仍在结果中的可见记录及露出的高度。首行消失时用下一条。
                var panel=Ui.FindChild<VirtualizingStackPanel>(Leaders);
                if(panel!=null)
                foreach(var cell in panel.Children.OfType<ListBoxItem>()
                    .Where(c=>c.IsVisible && c.DataContext is HistoryItem)
                    .OrderBy(c=>c.TranslatePoint(new Point(),scroll).Y))
                {
                    top=cell.TranslatePoint(new Point(),scroll).Y;
                    if(top+cell.ActualHeight<=.5 || top>=scroll.ActualHeight)continue;
                    string id=((HistoryItem)cell.DataContext).Id;
                    target=Array.FindIndex(next,x=>Info.CI.Equals(x.Id,id));
                    if(target<0)continue;
                    int prior=Leaders.ItemContainerGenerator.IndexFromContainer(cell);
                    if(prior>=0)offset+=cell.ActualHeight*(target-prior);
                    break;
                }
            }
            visible=next.Select(x=>x.DisplayCopy()).ToArray();
            Leaders.ItemsSource=visible;
            if(!reset && selected!=null)
                Leaders.SelectedItem=visible.FirstOrDefault(x=>Info.CI.Equals(x.Id,selected));
            if(scroll==null)return;
            if(reset || visible.Length==0){scroll.ScrollToTop();return;}
            // 使用像素滚动。同步完成锚点校正，避免延迟回调覆盖用户之后的滚轮输入。
            Leaders.UpdateLayout();
            scroll.ScrollToVerticalOffset(Math.Max(0,offset));Leaders.UpdateLayout();
            if(target>=0 && Leaders.ItemContainerGenerator.ContainerFromIndex(target) is ListBoxItem anchor)
            {
                double delta=anchor.TranslatePoint(new Point(),scroll).Y-top;
                if(Math.Abs(delta)>.5)scroll.ScrollToVerticalOffset(scroll.VerticalOffset+delta);
            }
            if(focus && Leaders.SelectedItem!=null &&
               Leaders.ItemContainerGenerator.ContainerFromItem(Leaders.SelectedItem) is ListBoxItem current &&
               current.TranslatePoint(new Point(),scroll).Y>=0 &&
               current.TranslatePoint(new Point(),scroll).Y+current.ActualHeight<=scroll.ActualHeight)current.Focus();
        }
        private void WindowResized(object sender,SizeChangedEventArgs e)
        {
            if(Summary==null)return;
            bool small=ActualHeight<560;
            Summary.Padding=small?new Thickness(14,7,14,7):new Thickness(20,14,20,14);
            Summary.Margin=small?new Thickness(0,9,0,9):new Thickness(0,17,0,15);
            Scope.Width=ActualWidth<721?126:149;
            Sort.Width=ActualWidth<721?121:139;
            Refresh.Content=ActualWidth<620?"刷新":"刷新历史";
            Export.Content=ActualWidth<620?"导出…":"导出报告…";
        }
        private readonly HashSet<Border> loadedIcons=new HashSet<Border>();
        private void LogoLoaded(object sender,RoutedEventArgs e)
        {
            var cell=(Border)sender;loadedIcons.Add(cell);UpdateLogo(cell);
        }
        private void LogoUnloaded(object sender,RoutedEventArgs e)=>loadedIcons.Remove((Border)sender);
        private void LogoChanged(object sender,DependencyPropertyChangedEventArgs e)
        {
            var cell=(Border)sender;
            if(cell.IsLoaded)UpdateLogo(cell);
        }
        internal void RefreshImages(HashSet<string> owners)
        {
            foreach(var cell in loadedIcons.ToArray())
                if(cell.IsLoaded && cell.DataContext is HistoryItem row && (owners==null || owners.Contains(row.Id)))
                    UpdateLogo(cell);
        }
        private async void UpdateLogo(Border cell)
        {
            var generation=cell.Tag=new object();
            cell.Child=null;
            if(cell.DataContext is not HistoryItem row)return;
            var monogram=string.IsNullOrEmpty(row.Name)?"?":System.Globalization.StringInfo.GetNextTextElement(row.Name).ToUpperInvariant();
            cell.Child=new TextBlock{Text=monogram,FontWeight=FontWeights.SemiBold,FontSize=14,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Foreground=Ui.Color("Sub")};
            // 仅显示本机已有清单中明确匹配的应用图标。系统历史中的自由路径绝不用于打开文件。
            if(string.IsNullOrEmpty(row.Id))return;
            var ticket=Icons.Ticket(row.Id);
            var logo=await Icons.ForOwner(row.Id,host.Data);
            if(!cell.IsLoaded || cell.DataContext!=row || cell.Tag!=generation || Icons.Ticket(row.Id)!=ticket)return;
            cell.ToolTip=Icons.InfoFor(row.Id)?.Label;
            if(logo==null)return;
            cell.Child=new Image{Source=logo,Width=28,Height=28,Stretch=Stretch.Uniform};
        }
        private void ShowApp(object sender,MouseButtonEventArgs e)
        {
            if(Ui.Parent<ListBoxItem>(e.OriginalSource as DependencyObject)?.DataContext is HistoryItem row)
            {e.Handled=true;Details(row);}
        }
        private void LeaderKey(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Enter && Leaders.SelectedItem is HistoryItem row)
            {e.Handled=true;Details(row);}
        }
        internal async void OpenApp(string id)
        {
            int ticket=generation;
            await host.LoadHistory();
            if(ticket!=generation || host.Current!=PageId.Stats)return;
            var record=host.History.Find(id);
            if(record!=null)Details(record);
            else host.Toast(host.GetPref(id).Excluded?"此应用的记录已在本程序中隐藏。":"Windows 未提供可明确匹配的记录。");
        }
        private void Details(HistoryItem item)
        {
            var panel=new StackPanel();
            Ui.Explanation(item.Name,"SectionTitle","Ink",18).AddTo(panel);
            Ui.Text(item.Match,"Hint").Gap(6,9).AddTo(panel);
            Ui.Section("Windows 保存的记录").AddTo(panel);
            Ui.Text(host.History.Status,"Hint").Gap(5).AddTo(panel);
            foreach(var row in new[]{("已核实占用",item.Occupied.HasValue?Info.Bytes(item.Occupied,2):"待核实"),("累计前台时间",item.Focus),("前台次数",item.Count),("最近记录",item.When)})
                Ui.Pair(Ui.Text(row.Item1,"Body"),Ui.Text(row.Item2,"SectionTitle","Ink",14)).Gap(7).AddTo(panel);
            if(item.Program!=""){Ui.Section("记录中的主程序").AddTo(panel);Ui.PathText(item.Program).AddTo(panel);}
            Ui.Explanation("每款软件只显示一条匹配记录，有时长的记录优先，再按时间选择。累计前台时间可能包含空闲，时间戳也可能因快捷方式操作而更新。","Body","Sub",13).Gap(16).AddTo(panel);
            var app=host.Data.Get(item.Id);
            var actions=Ui.Row(Ui.Btn("返回",host.HideDrawer,"Quiet"));
            if(app!=null)Ui.Btn("查看应用详情",()=>host.InspectApp(app),"Flat").Gap(0,0,9).AddTo(actions);
            host.ShowPanel("系统历史详情",panel,actions,494);
        }
        private void Explain(object sender,RoutedEventArgs e)
        {
            var p=new StackPanel();
            void Section(string title,string body){Ui.Section(title).AddTo(p);Ui.Explanation(body).Gap(6,11).AddTo(p);}
            Section("数据来自 Windows","只读当前账户的 UserAssist 应用条目。程序不会监视前台窗口、添加启动项、修改系统记录或把历史发送给模型。关闭本程序后，是否保留新记录由 Windows 决定。");
            Section("使用时长与前台次数","使用时长按窗口在前台获得焦点的累计时间显示，可能包含空闲。前台次数指窗口获得焦点的次数，不能作为启动次数。Windows 没有提供逐日明细，无法拆分为今天、本周或本月。");
            Section("最近记录","显示系统条目的时间戳，仅供参考。部分启动方式不会留下记录，快捷方式操作也可能更新时间。没有匹配数据的应用不会因为空白被判为少用。");
            Section("范围与隐私","仅显示与本机应用或游戏有明确对应关系的记录。使用已登记的主程序、应用包、核实过的手动关联和唯一游戏目录。忽略未知、冲突、辅助组件和已隐藏的条目。同一款软件不重复累计。");
            host.ShowPanel("统计说明",p,Ui.Btn("知道了",host.HideDrawer,"Primary"),502);
        }
        internal static string ExportHtml(IEnumerable<HistoryItem> rows,string status=null)
        {
            var b=new StringBuilder("<!doctype html><html lang='zh-CN'><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'><meta http-equiv='Content-Security-Policy' content=\"default-src 'none';style-src 'unsafe-inline'\"><title>Windows 使用历史</title><style>body{max-width:920px;margin:3em auto;padding:0 5%;font:15px/1.7 'Microsoft YaHei UI',sans-serif;color:#17273c}table{width:100%;border-collapse:collapse}td,th{border-bottom:1px solid #dae0e8;padding:10px;text-align:right}td:first-child,th:first-child{text-align:left;overflow-wrap:anywhere}</style><h1>Windows 使用历史</h1><p>当前筛选范围 · 导出于 ");
            b.Append(Info.Time(DateTime.Now)).Append(" · ").Append(WebUtility.HtmlEncode(status??"")).Append("。使用时长为 Windows 累计前台时间，可能包含空闲。最近记录不保证是最后使用时间。空白不能证明从未使用。</p><table><tr><th>名称</th><th>类别</th><th>在线已核实占用</th><th>累计前台时间</th><th>毫秒</th><th>前台次数</th><th>最近记录</th></tr>");
            foreach(var row in rows.Where(r=>!string.IsNullOrEmpty(r.Id)&&r.Source is Kind.App or Kind.Game))
            {
                b.Append("<tr>");foreach(var v in new[]{row.Name,row.Source,row.Occupied.HasValue?Info.Bytes(row.Occupied,2):"待核实",row.Focus,row.Millis>0?row.Millis.ToString(System.Globalization.CultureInfo.InvariantCulture):"暂无记录",row.Count,row.When})b.Append("<td>").Append(WebUtility.HtmlEncode(v)).Append("</td>");
                b.Append("</tr>");
            }
            return b.Append("</table></html>").ToString();
        }
        private void SaveReport(object sender,RoutedEventArgs e)
        {
            if(host.History.Loading || visible.Length==0 || !host.Idle())return;
            string text=ExportHtml(visible,host.History.Status);
            if(!Ui.Confirm(host,"导出 Windows 使用历史","导出当前筛选的 "+visible.Length+" 条记录，含名称、类别、已核实占用、使用时长、前台次数和最近记录，不含路径。请妥善保管。","选择保存位置"))return;
            var dlg=new SaveFileDialog{Title="另存离线报告",Filter="HTML 报告|*.html",DefaultExt=".html",FileName="Windows 使用历史-"+Info.Day(DateTime.Today)+".html",OverwritePrompt=false};
            if(dlg.ShowDialog(host)!=true)return;
            host.Try(()=>{
                var file=FilePolicy.CleanInput(dlg.FileName);
                if(!file.EndsWith(".html",StringComparison.OrdinalIgnoreCase))throw new IOException("请使用 .html 文件名。");
                new FilePolicy(host.Data,host.Db.DirectoryPath).Guard(Path.GetDirectoryName(file),true);
                using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))writer.Write(text);
                host.Toast("已另存离线报告。");
            });
        }
    }
}
