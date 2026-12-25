using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        // 只有前台任务拥有 activity、进度区及任务栏。队列一次只派发一个索引写入者。
        private CancellationTokenSource silentIndex;
        private TaskCompletionSource<bool> silentDone;
        internal bool Synchronizing => silentIndex != null;
        private Task WaitForSilent() => silentDone?.Task ?? Task.CompletedTask;

        private sealed class NoProgress : IProgress<ProgressInfo>
        {
            internal static readonly NoProgress Instance = new NoProgress();
            public void Report(ProgressInfo value) { }
        }

        private async Task<Snapshot> RunIndex(RefreshRequest request,
            Func<CancellationToken, IProgress<ProgressInfo>, Snapshot> work)
        {
            if (request.Manual)
                return await Run(request.Full ? "扫描全部磁盘" : "刷新磁盘", work, delayMs: request.Full ? 0 : 500);
            if (shuttingDown || closeAfter) return null;
            if (silentIndex != null) throw new InvalidOperationException("目录核对已在进行。");
            using var cancel = silentIndex = new CancellationTokenSource();
            var done = silentDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                return await Task.Run(() => work(cancel.Token, NoProgress.Instance));
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex) when (Discovery.Recoverable(ex) || ex is Microsoft.Data.Sqlite.SqliteException || ex is InvalidOperationException)
            {
                SetCheckNote(request.Volume, "部分位置待核对", Info.ShortError(ex));
                return null;
            }
            finally
            {
                silentIndex = null;
                silentDone = null;
                done.TrySetResult(true);
                if (closeAfter && !Busy)
                    _ = Dispatcher.BeginInvoke(new Action(Close), DispatcherPriority.Background);
            }
        }

        internal readonly Dictionary<string,string> CheckFailures = new Dictionary<string,string>(Info.CI);
        private void SetCheckNote(string id, string label, string reason)
        {
            var v = Data.Drive(id);
            if (v == null || shuttingDown) return;
            v.CheckNote = label;
            v.NeedsCheck = true;
            CheckFailures[id] = reason;
            if (Current == PageId.Home) Home.Surface.UpdateStatus();
        }

        private static bool SameAppMap(Snapshot before, Snapshot after)
        {
            if (before.Apps.Count != after.Apps.Count) return false;
            for (int i = 0; i < before.Apps.Count; i++)
            {
                var a = before.Apps[i];
                var b = after.Apps[i];
                if (a.Id != b.Id || a.Name != b.Name || a.PackageFamily != b.PackageFamily ||
                    a.Exe != b.Exe || a.IconPath!=b.IconPath || a.IconNumber!=b.IconNumber || a.Version!=b.Version || a.Offline != b.Offline || !LaunchRoots(a).SequenceEqual(LaunchRoots(b), Info.CI))
                    return false;
            }
            return true;
        }
        private static IEnumerable<string> LaunchRoots(Installed a) => a.Roots.Where(r =>
            !r.Historical && r.Role is "应用本体" or "游戏本体" or "便携目录").Select(r => r.Path);

        private void PublishQuiet(Snapshot next, string id, string[] paths)
        {
            if (shuttingDown || closeAfter) return;
            bool remap = !SameAppMap(Data, next);
            Data = next;
            SyncFeeds();
            if (remap || History.Loaded) History.Bind(Data,Prefs);
            if(Current==PageId.Stats && views.TryGetValue(Current,out var stats))
            {
                ((StatsView)stats).UpdateAmounts();
                ((StatsView)stats).RefreshImages(null);
            }
            if (Current is PageId.Home or PageId.Apps) Home.Incremental(id, paths);
            if(Current==PageId.Collections && !Shade.IsVisible)Reload();
        }
    }
}
