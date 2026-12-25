using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SpaceManager
{
    internal sealed class JobsView : UserControl, ISpaceView
    {
        private readonly MainWindow host;
        private readonly StackPanel rows = new StackPanel();
        private readonly TextBox find;
        private readonly ComboBox status;
        private readonly ScrollViewer scroll;
        private List<JobHeader> records = new List<JobHeader>();
        public JobsView(MainWindow owner)
        {
            host = owner;
            var root = new DockPanel();
            Content = root;
            var head = new StackPanel();
            Ui.Text("操作记录", "PageTitle").AddTo(head);
            Ui.Text("每次跨盘移动和回收都保留逐项结果。中断的任务需要重新核对。", "Hint").Gap(4).AddTo(head);
            var open = Ui.Btn("打开回收站", () => host.Try(Shell.OpenBin));
            open.VerticalAlignment = VerticalAlignment.Center;
            var top = Ui.Pair(head, open).AddTo(root);
            DockPanel.SetDock(top, Dock.Top);
            status = new ComboBox { ItemsSource = new[] { "全部任务", "需要核对", "已完成" }, SelectedIndex = 0, Width = 132 };
            find = Ui.Edit("", "搜索文件名或任务状态");
            status.Gap(0, 0, 12);
            var query = new DockPanel();
            DockPanel.SetDock(status, Dock.Right);
            status.AddTo(query);
            var label = Ui.Text("查找记录", "Hint").Gap(0, 0, 0, 11).AddTo(query);
            DockPanel.SetDock(label, Dock.Left);
            find.AddTo(query);
            DockPanel.SetDock(query, Dock.Top);
            query.Gap(18, 14).AddTo(root);
            scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = rows };
            scroll.AddTo(root);
            status.SelectionChanged += (s, e) => Fill();
            find.TextChanged += (s, e) => Fill();
        }
        public void Tick()
        {
        }
        public void FocusSearch()
        {
            find.Focus();
            find.SelectAll();
        }
        public void Reload()
        {
            records = host.Db.Jobs(500);
            Fill();
        }
        private void Fill()
        {
            rows.Children.Clear();
            foreach (var r in records.Where(i => ((status.SelectedIndex == 0) || (status.SelectedIndex == 1 && (i.Status != "已完成" && i.Status != "已恢复" && i.Status != "已核对")) || (status.SelectedIndex == 2 && (i.Status=="已完成" || i.Status=="已恢复"))) &&
                (i.Label + " " + i.Action + " " + i.Status + " " + i.Note).IndexOf(find.Text.Trim(), StringComparison.OrdinalIgnoreCase) >= 0))
            {
                var info = new StackPanel();
                Ui.Text(r.Action + "　" + r.Label, "SectionTitle", "Ink", 15).AddTo(info);
                Ui.Text(r.Time + "   ·   " + r.Summary, "Hint").Gap(5).AddTo(info);
                if (!r.Finished)
                    Ui.Text("中断后未自动恢复，请核对源和目标。", "Body", "#995A28", 13).Gap(4).AddTo(info);
                else if (r.Status != "已完成" && r.Status!="已恢复")
                    Ui.Text(r.Note, "Body", "#995A28", 13).Gap(4).AddTo(info);
                var next = Ui.Row(Ui.Badge(r.Status, (r.Status=="已完成" || r.Status=="已恢复") ? "Green" : "#8D561D", (r.Status=="已完成" || r.Status=="已恢复") ? "Mint" : "#FCEDDB"), Ui.Glyph("\uE76C", 13, "Dim").Gap(0, 0, 15));
                var cell = Ui.Btn("查看操作记录", () => host.Try(() => host.JobDetail(host.Db.Job(r.Id))));
                cell.Content = Ui.Pair(info, next);
                cell.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                cell.Padding = new Thickness(18, 15, 18, 15);
                cell.Gap(0, 10).AddTo(rows);
            }
            if (rows.Children.Count == 0)
            {
                var empty = new StackPanel();
                Ui.Glyph("\uE81C", 34, "Green").Gap(18, 14).AddTo(empty);
                Ui.Text(records.Count == 0 ? "还没有文件操作" : "未找到匹配的任务", "SectionTitle").AddTo(empty).HorizontalAlignment = HorizontalAlignment.Center;
                Ui.Text(records.Count == 0 ? "从文件整理中移动或回收资料后，可在这里查看结果。" : "更换关键词或筛选条件。", "Body").Gap(8, 22).AddTo(empty).HorizontalAlignment = HorizontalAlignment.Center;
                Ui.Card(empty).AddTo(rows);
            }
        }
    }
}
