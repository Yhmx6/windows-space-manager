using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal readonly FileIndex Index;
        private readonly Dictionary<string,ChangeFeed> feeds=new Dictionary<string,ChangeFeed>(Info.CI);
        private readonly DispatcherTimer changeTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(700)};
        internal async void ShowSkipped(Volume disk)
        {
            try
            {
                var stats=await Task.Run(()=>{using var conn=Index.Read();return FileIndex.Issues(conn,disk.Generation);});
                if(shuttingDown)return;
                var panel=new System.Windows.Controls.StackPanel();
                foreach(var reason in stats)Ui.Text(reason).Gap(10).AddTo(panel);
                Ui.Text("以上是跳过的条目数量。无法读取的目录不按零字节处理，实际占用仍待核实。","Hint").Gap(14).AddTo(panel);
                ShowPanel(disk.Name+" 跳过原因",panel,Ui.Btn("返回报告",ScanReport));
            }
            catch(Exception ex){Alert("无法读取扫描明细",ex);}
        }
        internal async void RebuildIndex()
        {
            if(IsTest || !Idle() || !Ui.Confirm(this,"重新建立本机索引","各在线磁盘会重新扫描。不会移动、删除文件或清空标签、纠正和历史记录。若检测到索引损坏，将保留原文件并另建索引。","开始重建"))return;
            var ok=await Run("检查文件索引",(ct,progress)=>Index.RecoverIfDamaged()?"recovered":"ok");
            if(ok!=null && !shuttingDown)await RefreshAll();
        }
        private Dictionary<string,string> isolatedRoots;
        // 仅供现有离屏测试窗口使用。所有目标都必须是自建子目录，缺失映射时禁止退回卷根。
        internal void IsolateIndex(Dictionary<string,string> roots)
        {
            if(!IsTest || roots.Count==0 || Data.Volumes.Any(v=>v.Supported && !roots.ContainsKey(v.Id)) ||
                roots.Any(p=>p.Value.Length<=3 || !Ntfs.SafeParents(p.Value,out _) || Ntfs.VolumeAt(p.Value).Id!=p.Key))
                throw new InvalidOperationException("隔离范围无效。");
            isolatedRoots=new Dictionary<string,string>(roots,Info.CI);
            SyncFeeds();
        }
        private string ScanRoot(Volume volume)=>IsTest?isolatedRoots[volume.Id]:volume.Root;
        internal void FlushVolumeChanges()=>ChangeTick(this,EventArgs.Empty);
        internal ChangeFeed TestFeed(string id) => IsTest && isolatedRoots != null ? feeds[id] : throw new InvalidOperationException();
        internal async Task CompleteMissing()
        {
            foreach(var v in Data.Volumes.Where(x=>x.Supported && (x.Generation==0 || x.IndexError!=null)).ToArray())
            {
                if(shuttingDown || closeAfter)return;
                await RefreshDisk(v);
                if(Data.Drive(v.Id)?.Generation==0)break;
            }
        }
        internal Task ResumeIndexed()
        {
            if(shuttingDown || closeAfter || !Db.Flag("watchIndex",true) || IsTest && isolatedRoots==null)
                return Task.CompletedTask;
            foreach(var v in Data.Volumes.Where(d=>d.Supported && d.Generation>0 && d.IndexError==null &&
                d.NeedsCheck))
                updates.Add(v.Id,RefreshOrigin.Resume);
            return updates.Count>0?ProcessRefresh():Task.CompletedTask;
        }
        private void SyncFeeds()
        {
            if(IsTest && isolatedRoots==null || shuttingDown)return;
            foreach(var p in feeds.ToArray())
            {
                var disk=Data.Drive(p.Key);
                if(disk?.Supported==true && Ntfs.Same(ScanRoot(disk),p.Value.Root))continue;
                p.Value.Dispose();feeds.Remove(p.Key);
                if(disk!=null)disk.NeedsCheck=true;
            }
            foreach(var v in Data.Volumes.Where(v=>v.Supported && v.Generation>0))EnsureFeed(v);
        }
        private ChangeFeed EnsureFeed(Volume disk)
        {
            if(feeds.TryGetValue(disk.Id,out var feed) && Ntfs.Same(feed.Root,ScanRoot(disk)))return feed;
            feed?.Dispose();
            return feeds[disk.Id]=new ChangeFeed(disk,Db.DirectoryPath,ScanRoot(disk));
        }
        private void ChangeTick(object sender,EventArgs e)
        {
            if(shuttingDown || closeAfter)return;
            // 无需启用应用使用记录；复用原来的 UI 定时器，只看时间，不触发扫描或文件操作。
            if(Busy || Synchronizing || checkingCapacity!=null || IsTest && isolatedRoots==null)return;
            bool automatic = Db.Flag("watchIndex", true);
            foreach(var pair in feeds.ToArray())
            {
                var disk=Data.Drive(pair.Key);
                if(disk?.Supported!=true || disk.Generation==0)continue;
                var feed=pair.Value;
                bool stale = disk.NeedsCheck;
                string note = disk.CheckNote;
                disk.ChangeCount = feed.Count;
                if (!feed.Reliable || feed.HasPending) disk.NeedsCheck = true;
                if (!feed.Reliable && !CheckFailures.ContainsKey(disk.Id))
                    disk.CheckNote = feed.Listening ? "需要补充核对" : "监听中断，需核对";
                if ((stale != disk.NeedsCheck || note != disk.CheckNote) && Current == PageId.Home) Home.Surface.UpdateStatus();
                if (!automatic || disk.IndexError != null || !feed.HasPending) continue;
                var dirs = feed.TakeForPublication();
                if (dirs.Length == 0) continue;
                updates.Add(disk.Id, RefreshOrigin.Watcher, dirs);
                _ = ProcessRefresh();
            }
        }
        private void ShowIndex(Snapshot result)
        {
            if(shuttingDown || closeAfter)return;
            Data=result;
            // 单项来源的身份和资源版本决定图标是否需要刷新。
            SyncFeeds();
            History.Bind(Data,Prefs);
            if(Current==PageId.Home)Home.Reload();
            else if(Current!=PageId.Files && Current!=PageId.Settings) Reload();
            if(panelKey.StartsWith("app:",StringComparison.Ordinal))
            {
                var updated=Data.Get(panelKey.Substring(4));
                if(updated!=null)InspectApp(updated);else HideDrawer();
            }
        }
        // 分类版本升级只重放已发布的卷索引，保留真实扫描时间。由原来的 F5 处理外部变更。
        internal async Task ReclassifyIndexed(bool upgrade=false)
        {
            if(shuttingDown || closeAfter || IsTest && isolatedRoots==null || !Idle())return;
            await WaitForSilent();
            if (shuttingDown || closeAfter || Busy) return;
            var initial=Data.Copy();
            var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            var targets=initial.Volumes.Where(v=>v.Supported && v.Generation>0 && v.IndexError==null &&
                (!upgrade || !(v.RulesVersion??"").StartsWith(LocalClassifier.Edition+"-",StringComparison.Ordinal))).Select(v=>v.Id).ToArray();
            if(targets.Length==0)
            {
                if(!upgrade)Toast("当前没有可用的索引，请先扫描磁盘。");
                return;
            }
            var failed=new List<string>();
            long confirmed=0;
            var outcome=await Run("用已有索引重新分类",(ct,progress)=>
            {
                var working=initial;
                foreach(string id in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var original=working.Drive(id);
                    try
                    {
                        progress.Report(new ProgressInfo{Stage="更新空间归属",Detail=original.Name+"  ·  只使用本机索引"});
                        working=Index.Update(working,id,prefs,ct,progress,testRoot:IsTest?ScanRoot(original):null,metadataOnly:true);
                        confirmed+=original.PendingBytes-working.Drive(id).PendingBytes;
                        var ready=working.Copy();
                        Dispatcher.Invoke(()=>ShowIndex(ready));
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex){failed.Add(original.Name+" "+Info.ShortError(ex));}
                }
                return working;
            });
            if(outcome==null || shuttingDown)return;
            if(failed.Count!=0)
            {
                Data.Warnings.AddRange(failed);
                Toast("部分磁盘暂未重新分类，已保留原结果。"+failed.First()+" 可按 F5 核对。",true);
            }
            else
            {
                var missing=Data.Volumes.Where(x=>x.Supported && (x.Generation==0 || x.IndexError!=null)).Select(x=>x.Name).ToList();
                Toast("已更新 "+targets.Length+" 个磁盘的本机分类。"+(confirmed>0?"待确认减少 "+Info.Bytes(confirmed)+"。":"")+
                    (missing.Count>0?string.Join("、",missing)+" 索引未完成，可从右上菜单补齐。":"磁盘文件保持原样。"));
            }
        }
        internal async Task Scan(bool whole=false,bool quiet=false)
        {
            if(whole){await RefreshAll();return;}
            if(!Idle() || shuttingDown || IsTest && (!Data.Apps.Any() || Data.Apps.Any(x=>!x.OnlyManual) || Data.Volumes.Any(x=>x.Generation!=0)))return;
            await WaitForSilent();
            if (shuttingDown || closeAfter || Busy) return;
            var before=Data.Copy();
            var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            var result=await Run("更新应用登记",(token,p)=>
            {
                var found=Discovery.Discover(before,prefs,token,p,manualOnly:IsTest);
                // 快速发现仅核算尚无完整索引的卷。已细分的旧版卷也保留汇总。
                foreach(var v in found.Volumes.Where(x=>x.Supported && !x.Whole).ToArray())
                    found=Scanner.Measure(found,false,token,p,v.Id,Db.DirectoryPath);
                foreach(var v in found.Volumes.Where(x=>x.Supported && x.Generation>0).ToArray())
                {
                    if(v.IndexError!=null)continue;
                    if(Index.UpToDate(found,v,prefs))
                    {
                        foreach(var app in found.Apps)
                        {
                            var saved=before.Get(app.Id);
                            if(saved!=null)app.Roots.AddRange(saved.Roots.Where(r=>r.FromIndex && r.VolId==v.Id).Select(r=>r.Copy()));
                        }
                        continue;
                    }
                    found=Index.Update(found,v.Id,prefs,token,p,metadataOnly:true);
                }
                found.DiscoveryOnly=false;found.Saved=DateTime.UtcNow.Ticks;
                found.Whole=found.Volumes.Where(v=>v.Supported).All(v=>v.Whole);
                Db.SaveSnapshot(found,token);
                return found;
            });
            if(result==null)return;
            ShowIndex(result);
            if(!quiet)Toast("已更新 "+result.Apps.Count.ToString("N0")+" 项应用登记，保留已有文件索引。");
        }
        private async Task IndexRequest(RefreshRequest request)
        {
            if(IsTest && isolatedRoots==null || shuttingDown || closeAfter)return;
            var before=Data.Copy();
            var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            bool all=request.Volume=="*";
            string viewPath=Home.Surface.Analysis?.Path;
            string viewDisk=Home.Surface.Analysis?.Volume;
            var failures=new List<string>();
            var published=new HashSet<string>();
            var touched=new List<ChangeFeed>();
            var answer=await RunIndex(request,(ct,p)=>
            {
                var snap = !IsTest && request.Manual ? Discovery.Discover(before,prefs,ct,p) : before.Copy();
                if (!all && request.Manual) RefreshCoordinator.PreserveOtherVolumes(before,snap,request.Volume);
                var registered = !IsTest && request.Manual ? PackageCatalog.Current(ct) : null;
                var targets = snap.Volumes.Where(v=>v.Supported && (all || v.Id==request.Volume)).Select(v=>v.Id).ToArray();
                if (targets.Length==0) throw new IOException("没有可核对的本机 NTFS 卷。");
                foreach (string id in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    var v = snap.Drive(id);
                    var feed = Dispatcher.Invoke(()=>EnsureFeed(v));
                    touched.Add(feed);
                    var epoch = feed.Epoch;
                    var folders = new HashSet<string>(Info.CI);
                    try
                    {
                        string scope = ScanRoot(v);
                        bool full = request.Full || v.Generation==0 || v.IndexError!=null || !Ntfs.Same(v.IndexRoot,scope);
                        if (full && !request.Manual)
                            throw new IOException("当前没有可安全增量更新的索引，请按 F5 补齐。");
                        if (request.Manual) folders.UnionWith(feed.Take(true));
                        folders.UnionWith(request.Paths.Where(x=>Ntfs.Inside(x,scope)));
                        foreach(string path in request.Objects.Where(x=>Ntfs.Inside(x,scope)))
                        {
                            string parent = Path.GetDirectoryName(path);
                            if(Ntfs.Inside(parent,scope)) folders.Add(parent);
                        }
                        if (request.Manual && viewDisk==id && Ntfs.Inside(viewPath,scope)) folders.Add(viewPath);
                        bool continuous=feed.Reliable;
                        (long Id,long Next)? replayed=null;
                        if(!full && !continuous && (request.Manual || request.Resume))
                        {
                            var journalFolders=new HashSet<string>(Info.CI);
                            continuous=!IsTest && ChangeJournal.Replay(v,Index,journalFolders,ct,out replayed);
                            if(continuous)folders.UnionWith(journalFolders);
                            else if(request.Manual)full=true;
                            else
                            {
                                folders.UnionWith(Index.SpotChanges(v,ct));
                                if(folders.Count==0 && Index.Pending(id).Length==0)continue;
                            }
                        }
                        if (!full)
                        {
                            if(request.Manual && folders.Count==0)folders.Add(scope);
                            if(folders.Count>0)Index.MarkDirty(id,folders,request.Sequence);
                        }
                        p.Report(new ProgressInfo{Stage=full?"完整核对 "+v.Name:"更新变化位置",Detail="已完成 "+published.Count+" / "+targets.Length+" 个磁盘"});
                        snap=Index.Update(snap,id,prefs,ct,p,full,folders,testRoot:IsTest?scope:null,feed:feed,allowRebuild:request.Manual,registered:registered,replayed:replayed);
                        if (full || continuous) feed.Acknowledge(epoch); else feed.Completed();
                        var active = snap.Drive(id);
                        active.ChangeCount = feed.Count;
                        active.NeedsCheck = active.DeferredFolders>0 || !feed.Reliable || feed.HasPending;
                        active.CheckNote = !feed.Reliable ? "需要补充核对" : active.DeferredFolders>0 ? "部分位置待核对" : "";
                        Icons.ExpireChanged(folders,request.Manual);
                        var ready=snap.Copy();
                        published.Add(id);
                        Dispatcher.Invoke(()=>
                        {
                            CheckFailures.Remove(id);
                            if (request.Manual) ShowIndex(ready);
                            else PublishQuiet(ready,id,folders.ToArray());
                        }, DispatcherPriority.Background);
                    }
                    catch (OperationCanceledException)
                    {
                        feed.Requeue(folders);
                        throw;
                    }
                    catch (Exception ex)
                    {
                        feed.Requeue(folders);
                        string why = Info.ShortError(ex);
                        failures.Add(v.Name+" "+why);
                        Dispatcher.Invoke(()=>SetCheckNote(id,"部分位置待核对",why));
                    }
                }
                return snap;
            });
            if (shuttingDown || closeAfter) return;
            if (answer==null)
            {
                foreach(var feed in touched.Where(x=>!published.Contains(x.Volume)))
                {
                    if(request.Manual)feed.Lost();
                    SetCheckNote(feed.Volume, "需要补充核对", "前一次核对未完成，已保留上次结果。");
                }
                return;
            }
            if (failures.Count!=0 && request.Manual)
            {
                Toast("未更新的磁盘保留上次结果。"+failures.First(),true);
            }
            else if (request.Manual)
            {
                var completed = Data.Volumes.Where(v => published.Contains(v.Id)).ToArray();
                int deferred = completed.Sum(v=>v.DeferredFolders);
                if(deferred>0)Toast("已保留可读区域的索引，"+deferred+" 个变化目录尚未核对。稍后可按 F5。",true);
                else if(completed.Any(v => v.CheckNote != "")) Toast("已发布可读范围，监听有缺口。请在扫描报告查看需要补充核对的卷。",true);
                else Toast("已核对 "+string.Join("、",completed.Select(x=>x.Name))+"。"+(all?"不支持或离线的位置见扫描报告。":""));
            }
            if(Current==PageId.Home)Home.Surface.UpdateStatus();
        }
    }
}
