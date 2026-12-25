using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void IndexFlow()
        {
            var app=IsolatedApp();
            string state=Dir("端到端索引库"),scope=Dir("端到端卷");
            string project=MakeFolder(scope,"制作工程");
            MakeFolder(project,".git");string folder=MakeFolder(project,"src");
            var sample=Blob(folder,"唯一文件.cs",8192);
            var disk=Ntfs.VolumeAt(scope);
            var roots=new Dictionary<string,string>{{disk.Id,scope}};
            var db=new Store(state);db.SaveSnapshot(new Snapshot{Volumes={disk}});
            var win=QAWindow(db);
            Volume Latest()=>win.Data.Drive(disk.Id);
            void Finish(Task job)
            {
                SpinUntil(()=>job.IsCompleted,15000);job.GetAwaiter().GetResult();Pump(110);
                Require(!win.Busy);
            }
            try
            {
                win.IsolateIndex(roots);
                Case("FLOW-01 • 实际首页单击全部扫描，发布结果，浏览到工程源文件",()=>
                {
                    win.Home.Surface.OfferScan();Pump();
                    var start=Descendants<Button>(win.PaneContent).First(x=>AutomationProperties.GetName(x)=="扫描全部磁盘");
                    Click(start);SpinUntil(()=>!win.Busy && Latest().Generation!=0);
                    Eq(Latest().Measured,8192L);
                    var surface=win.Home.Surface;
                    Click(surface.Map.Tiles.Single(x=>x.Node.Name==Kind.Project));
                    Click(surface.Map.Tiles.Single(x=>x.Node.Name=="制作工程"));
                    OpenObjectFolder(win);
                    SpinUntil(()=>surface.VisiblePage?.Total==1);
                    surface.OpenRow(surface.VisiblePage.Items.Single());SpinUntil(()=>surface.VisiblePage?.Total==1);
                    Eq(surface.VisiblePage.Items.Single().Path,sample);
                    Require(!win.Busy && win.Db.Jobs().Count==0);
                });
                Case("FLOW-02 • 十次 F5 合并、刷新留在原位置、外部删除与监听更新",()=>
                {
                    long revision=Latest().Revision;long g=Latest().Generation;
                    var sample2=Blob(folder,"第二个文件.cs",16384);
                    var jobs=Enumerable.Range(0,10).Select(_=>win.RefreshDisk(Latest())).ToArray();
                    Finish(Task.WhenAll(jobs));
                    Eq(Latest().Revision,revision+1);Eq(Latest().Generation,g);Eq(Latest().Measured,24576L);
                    var surface=win.Home.Surface;
                    SpinUntil(()=>surface.VisiblePage?.Total==2);
                    Require(Ntfs.Under(sample2,Root));File.Delete(sample2);
                    Pump(ChangeFeed.QuietMs+250);win.FlushVolumeChanges();
                    SpinUntil(()=>Latest().Measured==8192L && !win.Busy && surface.VisiblePage?.Total==1);
                    Eq(surface.Analysis.Path,folder);
                    Eq(surface.VisiblePage.Items.Single().Name,Path.GetFileName(sample));
                });
                Case("FLOW-06 • 暂时缺失的索引目录仍能核验原件，留在本页等待重扫",()=>{
                    var surface=win.Home.Surface;
                    Eq(surface.Analysis.Path,folder);
                    using(var sql=win.Index.Write())
                    {
                        Eq(sql.Exec("UPDATE entry SET k=$2 WHERE g=$0 AND dir=$1",Latest().Generation,folder,"临时不可读"),1);
                    }
                    try
                    {
                        surface.Reload();SpinUntil(()=>Latest().CheckNote=="原目录仍在，索引待核对");
                        Eq(surface.Analysis.Path,folder);Require(Directory.Exists(folder));
                    }
                    finally
                    {
                        using var sql=win.Index.Write();
                        Eq(sql.Exec("UPDATE entry SET k=$2 WHERE g=$0 AND dir=$1",Latest().Generation,folder,Ntfs.TryTag(folder)),1);
                    }
                    surface.Reload();SpinUntil(()=>surface.VisiblePage?.Total==1);
                    Eq(surface.VisiblePage.Items[0].Path,sample);
                });
                Case("FLOW-03 • 重启后恢复上次代，关闭期间的修改通过单盘刷新修正",()=>
                {
                    long gen=Latest().Generation;
                    win.ForceExit();Pump();
                    Blob(folder,"关闭期间新增.cs",65536);
                    win=QAWindow(new Store(state));win.IsolateIndex(roots);
                    Eq(Latest().Measured,8192L);Require(Latest().NeedsCheck);
                    Click(win.Home.Surface.RefreshButton);
                    SpinUntil(()=>Latest().Generation>gen && !win.Busy,15000);
                    Eq(Latest().Measured,73728L);Eq(win.Db.Jobs().Count,0);
                });
                Case("FLOW-05 • 升级跳过密钥后复用旧索引，不重读目录，规则只升级一次",()=>
                {
                    var v=Latest();
                    var previous=v.Generation;
                    var priorSize=v.Measured;var sweep=v.SweepTime;var revision=v.Revision;
                    v.RulesVersion="local-3.0-0-legacy";
                    using(var sql=win.Index.Write())
                    {
                        sql.Exec("UPDATE scan SET stamp=$0 WHERE g=$1",v.RulesVersion,previous);
                        sql.Exec("DROP INDEX by_artwork");
                    }
                    win.Db.SaveSnapshot(win.Data);
                    win.ForceExit();Pump();
                    win=QAWindow(new Store(state));win.IsolateIndex(roots);
                    Require(!win.OfferWelcome());Finish(win.ContinueStartup());
                    SpinUntil(()=>!win.Busy && Latest().Revision>revision);
                    Require(Latest().RulesVersion.StartsWith(LocalClassifier.Edition+"-"));
                    Eq(Latest().SweepTime,sweep);Eq(Latest().Generation,previous);Eq(Latest().Measured,priorSize);
                    Eq(win.Db.Spending().Requests,0);Require(!win.OfferWelcome());
                    long current=Latest().Revision;
                    Finish(win.ReclassifyIndexed(true));Eq(Latest().Revision,current);
                    using var read=win.Index.Read();
                    Eq(read.Long("SELECT count(*) FROM sqlite_master WHERE type='index' AND name='by_artwork'"),1L);
                });
                Case("FLOW-07 • 普通权限日志缺失，重启仅核实已有目录中的离线变动，保留待核对状态",()=>
                {
                    var before=Latest();long amount=before.Measured;
                    win.ForceExit();Pump();
                    var f=Blob(folder,"离线增加.txt",8192);
                    win=QAWindow(new Store(state));win.IsolateIndex(roots);
                    Require(Latest().NeedsCheck);
                    win.Db.Toggle("watchIndex",false);
                    Finish(win.ResumeIndexed());Eq(Latest().Measured,amount);
                    win.Db.Toggle("watchIndex",true);
                    Finish(win.ResumeIndexed());Eq(Latest().Measured,amount+Ntfs.Fact(f).Allocated);
                    Eq(Latest().Generation,before.Generation);Require(Latest().NeedsCheck);
                    Require(Ntfs.Under(f,Root));File.Delete(f);
                    Finish(win.RefreshDisk(Latest(),new[]{folder},RefreshOrigin.Directory));
                    Eq(Latest().Measured,amount);
                });
                Case("FLOW-04 • 文件整理 F5 联动索引，重新核算排序不丢失",()=>
                {
                    win.OpenFiles(folder,true,disk.Id);
                    SpinUntil(()=>win.Files.Listing.Items.Count==2);
                    Click(win.Files.MeasureHere);SpinUntil(()=>!win.Busy && win.Files.Listing.Items.Cast<FileRow>().All(x=>x.Measured));
                    win.Files.Order.SelectedIndex=3;Pump();
                    string file=Blob(folder,"第三个.cs",8192);
                    Finish(win.Files.RefreshHere(true));
                    SpinUntil(()=>Latest().Measured==81920L && !win.Busy);
                    Eq(win.Files.Listing.Items.Count,3);
                    Require(win.Files.Listing.Items.Cast<FileRow>().All(x=>x.Measured));Eq(win.Files.Order.SelectedIndex,3);
                    Eq(win.Current,PageId.Files);
                });
            }
            finally{if(win.IsLoaded)win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
