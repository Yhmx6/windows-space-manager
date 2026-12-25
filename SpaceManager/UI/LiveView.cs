using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class HomeView
    {
        private readonly Dictionary<string, HashSet<string>> affected = new Dictionary<string, HashSet<string>>(Info.CI);
        private readonly DispatcherTimer settle = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(240)
        };

        private void SetupLiveView()
        {
            settle.Tick += (s, e) => FlushVisible();
            Unloaded += (s, e) => { settle.Stop(); affected.Clear(); };
        }
        internal void Incremental(string id, string[] paths)
        {
            if (!affected.TryGetValue(id, out var folders))
                affected.Add(id, folders = new HashSet<string>(Info.CI));
            if (folders.Count < 4096) folders.UnionWith(paths);
            else { folders.Clear(); folders.Add(host.Data.Drive(id)?.Root ?? ""); }
            if (IsMap) Surface.UpdateStatus();
            FlushVisible();
        }

        private void FlushVisible()
        {
            settle.Stop();
            if (host.Current is not (PageId.Home or PageId.Apps) || !IsVisible) { affected.Clear(); return; }
            if (host.Shade.IsVisible || draggingApp || Surface.IsInteracting ||
                Mouse.LeftButton == MouseButtonState.Pressed || Mouse.Captured != null ||
                FilterBox.IsDropDownOpen || SortBox.IsDropDownOpen || Rows.IsKeyboardFocusWithin)
            {
                settle.Start();
                return;
            }
            if (IsMap)
            {
                Surface.Publish(affected);
            }
            else if (Software || ActiveVolume == "" || affected.ContainsKey(ActiveVolume))
            {
                var old = (Rows.SelectedItem as AppRow)?.Id;
                var next = For(ActiveVolume);
                var prior = Rows.Items.Cast<AppRow>().ToList();
                bool changed = prior.Count != next.Count || prior.Where((x, i) =>
                    x.Id != next[i].Id || x.Size != next[i].Size || x.DriveSummary != next[i].DriveSummary ||
                    x.FullText != next[i].FullText || x.SizeHint!=next[i].SizeHint || x.TagText!=next[i].TagText).Any();
                if(!changed)
                {
                    for(int i=0;i<prior.Count;i++)prior[i].Adopt(next[i]);
                    HistoryUpdated();
                }
                if (changed)
                {
                    RenderRows();
                    if (old != null) Rows.SelectedItem = Rows.Items.Cast<AppRow>().FirstOrDefault(a => a.Id == old);
                }
                RefreshDriveNumbers();
            }
            affected.Clear();
        }
    }

    public partial class VolumeScreen
    {
        internal bool IsInteracting => HasDrag || Map.Layer?.Playing == true ||
            ReadingArea.IsKeyboardFocusWithin || (Searching && Find.IsKeyboardFocusWithin && delay.IsEnabled);
        internal void UpdateStatus()
        {
            if (Host == null) return;
            foreach (var tab in DiskTabs.Children.OfType<MapButton>())
            {
                var d = Host.Data.Drive((tab.Tag as Volume)?.Id);
                if (d == null) continue;
                tab.Tag = d;
                tab.ToolTip = d.Name + " " + Desk.Label(d) + "\n" + (d.Online ?
                    "已用 " + Desk.Amount(d.Used) + " / " + Desk.Amount(d.Total) + "   可用 " + Desk.Amount(d.Available) :
                    "已离线，保留上次扫描结果");
                tab.InvalidateVisual();
            }
            if (Comparing) ComparisonUsage(); else UpdateUsage();
        }
        private void ComparisonUsage()
        {
            var all=DriveData.Online(Host.Data);
            var split=new UsageSplit(all);
            Usage.Text=split.Used.HasValue?"已用 "+Desk.Amount(split.Used)+" / "+Desk.Amount(all.Sum(v=>v.Total)):
                "整卷已用待核实 · 账户可用 "+Desk.Amount(all.Sum(v=>v.Available));
            Usage.ToolTip = "各盘按本盘占比排布。数值为所有在线磁盘合计。";
        }
        internal void Publish(Dictionary<string, HashSet<string>> affected)
        {
            if (Comparing)
            {
                foreach (var canvas in compareMaps)
                {
                    var d = Host.Data.Drive(canvas.Data.Disk.Id);
                    if (d == null || !affected.ContainsKey(d.Id)) continue;
                    canvas.Patch(new DriveData(d, Host.Data, Host.Prefs), "");
                    if (canvas.Parent is Grid group) group.Children[0].InvalidateVisual();
                }
                ComparisonUsage();
                return;
            }
            if (Analysis != null)
            {
                var frame = Analysis;
                if (frame.Mode == "search" || (affected.TryGetValue(frame.Volume, out var dirs) &&
                    (frame.Mode == "places" || frame.Path == "" || dirs.Count == 0 ||
                        dirs.Any(p => Ntfs.Inside(p, frame.Path) || Ntfs.Inside(frame.Path, p)))))
                    RefreshAnalysis(true);
                return;
            }
            if(Level!="" && (IsCombined || affected.ContainsKey(Selected))){Render(false);return;}
            if (IsCombined)
            {
                var combined=ScopeData();
                if(Level!="" && combined.Group(Level)==null){Level="";tail=false;Render(false);return;}
                Map.Patch(combined,Level);UpdateUsage();return;
            }
            if (Drive == null) return;
            if (!affected.ContainsKey(Selected))
            {
                // 其他盘的同一产品更新时，只复核当前可见方块的图标，不重排当前盘。
                foreach(var tile in Map.Tiles)tile.RefreshProductImage(Host.Data,affected.Keys);
                return;
            }
            var current = new DriveData(Drive, Host.Data, Host.Prefs);
            if (Level != "" && current.Group(Level) == null)
            {
                Level = ""; tail = false;
                Render(false);
                return;
            }
            Map.Patch(current, Level);
            tail = Map.Remainder != null;
            UpdateUsage();
        }
    }
}
