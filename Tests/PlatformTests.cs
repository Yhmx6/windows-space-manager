using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void PlatformTests()
        {
            using var volumes=new ThreeVolumes();
            var app=IsolatedApp();
            var store=new Store(Dir("外部平台测试库"));
            const string steam="71558209",family="Wsm.Sample_0123456789abc";
            var bytes=new byte[32768];new Random(310).NextBytes(bytes);
            var oldLib=volumes.Folder(volumes.Second,"SteamLibrary");
            var newLib=volumes.Folder(volumes.Third,"SteamLibrary");
            string WriteGame(string root,string flag="4")
            {
                var apps=volumes.Folder(root,"steamapps");
                var common=volumes.Folder(apps,"common");
                var folder=volumes.Folder(common,"OceanSample");
                volumes.FileAt(folder,"resources.dat",bytes);
                string manifest="\"AppState\" { \"appid\" \""+steam+"\" \"name\" \"海岸旅人\" \"installdir\" \"OceanSample\" \"StateFlags\" \""+flag+"\" \"buildid\" \"463\" }";
                volumes.FileAt(apps,"appmanifest_"+steam+".acf",Encoding.UTF8.GetBytes(manifest));
                return folder;
            }
            var oldPath=WriteGame(oldLib);
            var library=new[]{oldLib};
            var source=Fixture("海岸旅人",oldPath,volumes.B);
            source.SteamId=steam;source.Kind="Steam 游戏";source.Roots[0].Role="游戏本体";
            var snap=new Snapshot{Volumes={volumes.A,volumes.B,volumes.C},Apps={source}};
            store.SaveSnapshot(snap);
            var w=QAWindow(store);
            var opened="";
            w.PlatformForTest=(provider,key,ct)=>PlatformTransfer.Observe(provider,key,ct,library);
            w.OpenOfficialForTest=uri=>opened=uri;
            WorkPlan old=null;
            try
            {
                Case("PL01 • 两种平台的固定管理入口拒绝注入、普通安装及未确认来源",()=>{
                    Eq(PlatformTransfer.Provider(new Installed{Name="普通安装"}),"");
                    Eq(PlatformTransfer.Provider(new Installed{SteamId="123&run"}),"");
                    Eq(PlatformTransfer.Provider(new Installed{PackageFamily="bad://x"}),"");
                    Require(!PlatformTransfer.Family("Microsoft.Windows.ShellExperienceHost_0123456789abc"));
                    Eq(PlatformTransfer.Provider(new Installed{SteamId=steam,OnlyManual=true}),"");
                    Eq(PlatformTransfer.Provider(new Installed{PackageFamily=family}),"Windows");
                    try{PlatformTransfer.UriFor(new PlatformTicket{Provider="Steam",Identifier="12/../run"});throw new Exception();}
                    catch(IOException){}
                    var before=PlatformTransfer.Observe("Steam",steam,default,library);
                    Eq(before.Path,oldPath);Eq(before.Allocated,32768L);
                    try{PlatformTransfer.Prepare(source,before,volumes.B);throw new Exception();}
                    catch(IOException){}
                    Eq(store.Jobs().Count,0);
                });
                Case("PL02 • Steam 清单与真实卷预检，点击打开只记待处理，未移动时复测不报成功",()=>{
                    w.Width=1360;w.Height=760;Pump();
                    w.PlatformOptions(source);
                    SpinUntil(()=>Descendants<ComboBox>(w.PaneContent).Count()==1);
                    var options=Descendants<ComboBox>(w.PaneContent).Single();
                    var target=options.Items.Cast<string>().ToList().FindIndex(x=>x.StartsWith(volumes.C.Name));
                    Require(target>=0);options.SelectedIndex=target;Pump();
                    Eq(store.Jobs().Count,0);
                    Click(ButtonNamed(w.PaneFoot,"记录并打开 Steam"));
                    SpinUntil(()=>store.Jobs().Count==1 && w.PaneTitle.Text=="官方迁移记录");
                    Eq(opened,"steam://nav/games/details/"+steam);
                    old=store.Job(store.Jobs().Single().Id);
                    Eq(old.State,PlatformTransfer.Waiting);
                    Require(old.Platform.ConfirmedAt==0 && old.Type==WorkType.Platform && old.Finished);
                    Click(ButtonNamed(w.PaneFoot,"核对平台结果"));SpinUntil(()=>!w.Busy && w.Shade.IsVisible);
                    Eq(store.Job(old.Id).State,PlatformTransfer.Waiting);
                    Require(Directory.Exists(oldPath));
                    try{PlatformTransfer.Accept(old,PlatformTransfer.Observe("Steam",steam,default,library),true,true,true,true);throw new Exception();}
                    catch(IOException){}
                });
                Case("PL03 • 两个库并存、原路径未消失、确认缺项、版本改变均不报平台迁移完成",()=>{
                    var copy=WriteGame(newLib);
                    try{PlatformTransfer.Observe("Steam",steam,default,new[]{oldLib,newLib});throw new Exception();}
                    catch(IOException){}
                    library=new[]{newLib};
                    var after=PlatformTransfer.Observe("Steam",steam,default,library);
                    Eq(after.Path,copy);
                    PlatformTransfer.Check(old,after);Require(!old.Platform.VerifiedLocation);
                    volumes.RelocateFixtureFolder(oldPath,"原有样本的隔离保存区");
                    PlatformTransfer.Check(old,after);Require(old.Platform.VerifiedLocation);
                    Eq(old.State,PlatformTransfer.Located);
                    try{PlatformTransfer.Accept(old,after,true,true,true,false);throw new Exception();}catch(IOException){}
                    after.Version="新版本";
                    try{PlatformTransfer.Accept(old,after,true,true,true,true);throw new Exception();}catch(IOException){}
                    Eq(old.Platform.ConfirmedAt,0L);
                    var saved=store.Job(old.Id);
                    w.JobDetail(saved);Pump();Click(ButtonNamed(w.PaneFoot,"核对平台结果"));
                    SpinUntil(()=>!w.Busy && w.Shade.IsVisible && Descendants<CheckBox>(w.PaneContent).Count()==4);
                    Eq(store.Job(old.Id).State,PlatformTransfer.Located);
                    var accept=ButtonNamed(w.PaneContent,"保存核对结果");
                    Require(!accept.IsEnabled);
                    foreach(var choice in Descendants<CheckBox>(w.PaneContent))
                    {choice.IsChecked=true;choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,choice));}
                    Pump();Click(accept);
                    SpinUntil(()=>!w.Busy && store.Job(old.Id).State=="已完成");
                    var finished=store.Job(old.Id);
                    Require(finished.Platform.ConfirmedAt>0 && finished.Platform.VerifiedLocation);
                    Eq(finished.Platform.Observed,copy);Eq(finished.Platform.Current,after.Allocated);
                    Require(File.Exists(Path.Combine(copy,"resources.dat")));w.HideDrawer();
                });
                Case("PL04 • 隔离应用包登记的主包、资源包、框架、选定目标与缺失来源验证",()=>{
                    var from=volumes.Folder(volumes.Second,"WindowsApps");
                    var to=volumes.Folder(volumes.Third,"WindowsApps");
                    string packageName="Wsm.Sample_1.0.0.0_x64__0123456789abc";
                    string Folder(string root)
                    {
                        var path=volumes.Folder(root,packageName);volumes.FileAt(path,"fixture.dat",bytes);return path;
                    }
                    string original=Folder(from);
                    var pkg=new RegisteredPackage{Location=original,Family=family,FullName=packageName,Title="文档查看器"};
                    var catalog=new PackageCatalog();catalog.Entries.Add(pkg);
                    var target=Fixture(pkg.Title,original,volumes.B);target.PackageFamily=family;target.Kind="商店应用";
                    var current=PlatformTransfer.Observe("Windows",family,default,registered:catalog);
                    var plan=PlatformTransfer.Prepare(target,current,volumes.C);
                    PlatformTransfer.Begin(plan,store,uri=>opened=uri);Eq(opened,"ms-settings:appsfeatures");
                    Eq(plan.State,PlatformTransfer.Waiting);
                    pkg.Role="应用框架";
                    try{PlatformTransfer.Observe("Windows",family,default,registered:catalog);throw new Exception();}catch(IOException){}
                    pkg.Role="应用资源包";
                    try{PlatformTransfer.Observe("Windows",family,default,registered:catalog);throw new Exception();}catch(IOException){}
                    pkg.Role="应用包";
                    var newLocation=Folder(to);pkg.Location=newLocation;
                    var after=PlatformTransfer.Observe("Windows",family,default,registered:catalog);
                    PlatformTransfer.Check(plan,after);Require(!plan.Platform.VerifiedLocation);
                    volumes.RelocateFixtureFolder(original,"已转入隔离区");
                    PlatformTransfer.Check(plan,after);Require(plan.Platform.VerifiedLocation);
                    Eq(plan.State,PlatformTransfer.Located);
                    PlatformTransfer.Accept(plan,after,true,true,true,true);store.SaveJob(plan);
                    Eq(store.Job(plan.Id).State,"已完成");Eq(plan.Platform.Observed,newLocation);
                    Require(store.Jobs().All(x=>x.Action.Contains("迁移核对")));
                });
                Case("PL05 • 官方操作记录演示样本，未确认体验的任务仍可再次核查",()=>{
                    const long gb=1L<<30;
                    var sample=new WorkPlan{Type=WorkType.Platform,Finished=true,State=PlatformTransfer.Located,
                        Note="已核对新位置与占用，仍需确认启动、更新、配置和存档。",
                        Platform=new PlatformTicket{Provider="Steam",Identifier=steam,Title="海岸旅人",
                            PreviousPath=@"D:\SteamLibrary\steamapps\common\OceanSample",
                            TargetRoot=@"E:\",Observed=@"E:\游戏库\steamapps\common\OceanSample",
                            Before=28*gb,Current=28*gb,VerifiedLocation=true,
                            CheckedAt=new DateTime(2026,12,24,11,40,0,DateTimeKind.Utc).Ticks}};
                    sample.Readings.Add(new VolumeReading{Name="D:",Before=64*gb,After=92*gb});
                    sample.Readings.Add(new VolumeReading{Name="E:",Before=230*gb,After=202*gb});
                    var fiction=ReferenceData();w.Data.Volumes=fiction.Volumes;w.Data.Apps=fiction.Apps;
                    w.Width=1390;w.Height=836;w.Navigate(PageId.Home);Pump();w.JobDetail(sample);Pump();
                    Require(!ButtonNamed(w.PaneContent,"保存核对结果").IsEnabled);
                    Shot(w.Frame,"show-platform");w.HideDrawer();
                });
            }
            finally{w.ForceExit();Pump();app.Shutdown();}
        }
    }
}
