using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal Func<string,string,CancellationToken,PlatformObservation> PlatformForTest {get;set;}
        internal Action<string> OpenOfficialForTest {get;set;}
        private PlatformObservation ObservePlatform(string provider,string identity,CancellationToken token)
        {
            if(!IsTest)return PlatformTransfer.Observe(provider,identity,token);
            if(PlatformForTest==null)throw new IOException("没有指定隔离的平台样本。");
            return PlatformForTest(provider,identity,token);
        }
        private void OfficialTool(string uri)
        {
            if(IsTest)
            {
                if(OpenOfficialForTest==null)throw new IOException("隔离窗口不允许启动实际平台。");
                OpenOfficialForTest(uri);return;
            }
            using var process=Process.Start(new ProcessStartInfo(uri){UseShellExecute=true});
        }
        internal static string OfficialSteps(string provider)=>provider==PlatformTransfer.SteamClient?
            "在 Steam 的“设置 → 存储空间”选择来源盘，勾选游戏后点“移动”，指定目标游戏库。若没有目标库，先在 Steam 添加。":
            "在 Windows 的“应用和功能”中找到这个应用。仅当系统提供可用的“移动”按钮时，选择下方目标卷并按系统提示操作。没有该按钮则暂不支持。";
        internal async void PlatformOptions(Installed app)
        {
            if(!Idle())return;
            var provider=PlatformTransfer.Provider(app);
            if(provider==""){Toast("此程序尚无已核实的官方迁移入口，保留当前安装位置。",true);return;}
            var body=new StackPanel();
            var title=Ui.Explanation(app.Name,"SectionTitle","Ink",19).AddTo(body);
            var pending=Ui.Explanation("正在核对本机登记、位置和实际占用…").Gap(12).AddTo(body);
            ShowPanel("官方工具搬家",body,null,628,"sheet:official");
            var token=sheetToken.Token;
            var identifier=PlatformTransfer.Identifier(app);
            try
            {
                var before=await Task.Run(()=>ObservePlatform(provider,identifier,token),token);
                if(token.IsCancellationRequested || shuttingDown)return;
                body.Children.Remove(pending);
                Ui.Pair(Ui.Text("当前安装位置","Body","Sub",13),Ui.Text(Info.Bytes(before.Allocated,2),"SectionTitle","Ink",15)).Gap(11).AddTo(body);
                Ui.PathText(before.Path).Gap(4,12).AddTo(body);
                var candidates=Data.Volumes.Where(v=>v.CanChange && v.Id!=before.Volume).GroupBy(v=>v.Id,Info.CI).Select(x=>x.First()).ToArray();
                if(candidates.Length==0){Ui.Explanation("需要另一块在线的本机固定 NTFS 磁盘。").AddTo(body);return;}
                Ui.Text("目标磁盘","Body","Sub",13).AddTo(body);
                var disks=new ComboBox{MinHeight=38};
                AutomationProperties.SetName(disks,"平台迁移目标卷");
                foreach(var v in candidates)disks.Items.Add(v.Name+"　"+Desk.Label(v)+"　·　"+Info.Bytes(v.Available)+" 可用");
                disks.Gap(6).AddTo(body);
                var estimate=Ui.Explanation("选择目标盘核对余量。","Hint").Gap(7,11).AddTo(body);
                Ui.Card(Ui.Explanation(OfficialSteps(provider),"Body","Ink",13),13,"Mint").AddTo(body);
                Ui.Explanation("本程序只打开官方工具并保存待核对记录。请先退出游戏或应用，确认配置和存档已有备份。平台可能另需空间，完成后返回操作记录核实。","Body","Sub",13).Gap(12).AddTo(body);
                var launch=Ui.Btn("记录并打开 "+provider,null,"Primary");
                launch.IsEnabled=false;
                PaneFoot.Child=Ui.Pair(Ui.Btn("取消",HideDrawer,"Quiet"),launch);
                PaneFoot.Visibility=Visibility.Visible;
                disks.SelectionChanged+=(s,e)=>{
                    if(disks.SelectedIndex<0)return;
                    var selected=candidates[disks.SelectedIndex];
                    launch.IsEnabled=selected.Available>=before.Allocated;
                    estimate.Text=launch.IsEnabled?"按当前安装目录估计，目标盘约余 "+Info.Bytes(selected.Available-before.Allocated)+
                        "。源盘释放量以官方处理后的实际读数为准。":"目标空间不足，换个磁盘重试。";
                    estimate.Foreground=Ui.Color(launch.IsEnabled?"Sub":"Red");
                };
                launch.Click+=async (s,e)=>{
                    if(disks.SelectedIndex<0 || !launch.IsEnabled)return;
                    var target=candidates[disks.SelectedIndex];
                    launch.IsEnabled=disks.IsEnabled=false;
                    try
                    {
                        var plan=await Task.Run(()=>{
                            var latest=ObservePlatform(provider,identifier,token);
                            if(latest.Key!=before.Key || latest.Version!=before.Version || latest.Allocated!=before.Allocated)
                                throw new IOException("安装信息发生变化，请重新核实。");
                            return PlatformTransfer.Prepare(app,latest,target);
                        },token);
                        if(token.IsCancellationRequested || shuttingDown)return;
                        PlatformTransfer.Begin(plan,Db,OfficialTool);
                        PlatformDetail(plan);
                    }
                    catch(OperationCanceledException){}
                    catch(Exception error)
                    {
                        if(token.IsCancellationRequested)return;
                        estimate.Text=Info.ShortError(error);estimate.Foreground=Ui.Color("Red");launch.IsEnabled=disks.IsEnabled=true;
                    }
                };
            }
            catch(OperationCanceledException){}
            catch(Exception e)
            {
                if(token.IsCancellationRequested)return;
                pending.Text="暂不能核实此应用。"+Info.ShortError(e)+"\n未执行任何文件操作。";pending.Foreground=Ui.Color("Red");
            }
        }

        internal void PlatformDetail(WorkPlan plan)
        {
            var ticket=plan.Platform;
            if(ticket==null){Toast("未找到完整的平台核对记录。",true);return;}
            var body=new StackPanel();
            Ui.Pair(LibraryUi.Trimmed(ticket.Title,18,"Ink",true),Ui.Badge(plan.State)).AddTo(body);
            Ui.Explanation(plan.Note,"Body","Sub",13).Gap(7).AddTo(body);
            Ui.Section("迁移前").AddTo(body);
            Ui.PathText(ticket.PreviousPath).AddTo(body);
            Ui.Explanation(Info.Bytes(ticket.Before,2)+"   ·   "+ticket.Provider+"   ·   "+ticket.Identifier).Gap(3).AddTo(body);
            Ui.Section("所选目标    "+ticket.TargetRoot).AddTo(body);
            if(ticket.Observed!="")
            {
                Ui.PathText(ticket.Observed).AddTo(body);
                Ui.Explanation("最近登记位置   ·   "+Info.Bytes(ticket.Current,2)+"   ·   "+LocalTime(ticket.CheckedAt)).Gap(3).AddTo(body);
            }
            if(ticket.VerifiedLocation)
            {
                foreach(var d in plan.Readings)
                    Ui.Explanation(d.Name+" 可用空间   "+Info.Bytes(d.Before)+"  →  "+Info.Bytes(d.After)).Gap(5).AddTo(body);
                if(ticket.VersionBefore!="" || ticket.VersionAfter!="")
                    Ui.Explanation("版本记录   "+ticket.VersionBefore+"  →  "+ticket.VersionAfter).Gap(6).AddTo(body);
            }
            else Ui.Card(Ui.Explanation(OfficialSteps(ticket.Provider),"Body","Ink",13),12,"Mint").Gap(12).AddTo(body);
            var foot=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            if(ticket.VerifiedLocation && ticket.ConfirmedAt==0 && !ticket.Abandoned)
            {
                Ui.Section("使用体验需要你核对").AddTo(body);
                var save=Ui.Btn("保存核对结果",null,"Primary");
                save.IsEnabled=false;
                var boxes=new List<CheckBox>();
                foreach(string message in new[]{"从平台正常启动","更新或验证完整性正常","原配置可用或没有自定义配置","存档与个人资料正常，或该应用不涉及存档"})
                {
                    var check=new CheckBox{Content=message,IsChecked=false};
                    check.Gap(7).AddTo(body);boxes.Add(check);
                    check.Click+=(s,e)=>save.IsEnabled=boxes.All(x=>x.IsChecked==true);
                }
                save.Click+=(s,e)=>{if(boxes.All(x=>x.IsChecked==true))RecheckPlatform(plan,true);};
                save.Gap(8).AddTo(body);
            }
            if(ticket.ConfirmedAt==0 && !ticket.Abandoned)
            {
                Ui.Btn("停止跟踪",()=>ConfirmLibrary("停止跟踪","这只会停止本程序跟踪结果。已经在官方工具中发起的操作，需要在平台里处理。",
                    "停止跟踪",()=>{ticket.Abandoned=true;plan.State="已停止跟踪";plan.Note="由用户停止跟踪，平台结果未确认。";
                    Db.SaveJob(plan);if(Current==PageId.Jobs)Reload();}),"Quiet").Gap(0,0,0,7).AddTo(foot);
                Ui.Btn("打开官方工具",()=>Try(()=>OfficialTool(PlatformTransfer.UriFor(ticket))),"Flat").Gap(0,0,0,7).AddTo(foot);
                Ui.Btn("核对平台结果",()=>RecheckPlatform(plan,false),"Primary").AddTo(foot);
            }
            else
            {
                if(ticket.ConfirmedAt!=0)Ui.Explanation("用户确认启动、更新、配置和存档  ·  "+LocalTime(ticket.ConfirmedAt)).Gap(15).AddTo(body);
                Ui.Btn("完成",HideDrawer,"Primary").AddTo(foot);
            }
            ShowPanel("官方迁移记录",body,foot,615,"sheet:platform-record");
        }
        private async void RecheckPlatform(WorkPlan prior,bool accept)
        {
            if(!Idle())return;
            var plan=Db.Job(prior.Id);
            if(plan?.Platform==null || plan.Platform.Abandoned || plan.Platform.ConfirmedAt!=0)return;
            var t=plan.Platform;
            HideDrawer();
            var answer=await Run("读取官方登记与本机位置",(ct,p)=>{
                try
                {
                    var observation=ObservePlatform(t.Provider,t.Identifier,ct);
                    ct.ThrowIfCancellationRequested();
                    if(accept)PlatformTransfer.Accept(plan,observation,true,true,true,true);
                    else PlatformTransfer.Check(plan,observation);
                }
                catch(Exception error) when(error is not OperationCanceledException)
                {
                    plan.State=PlatformTransfer.Waiting;
                    t.VerifiedLocation=false;t.ConfirmedAt=0;
                    plan.Note="核对未完成。"+Info.ShortError(error);
                }
                ct.ThrowIfCancellationRequested();
                Db.SaveJob(plan);
                return plan;
            },delayMs:250);
            if(answer==null || shuttingDown || closeAfter)return;
            if(answer.Platform.ConfirmedAt!=0)
            {
                Try(()=>Db.RebindOfficialRoot(answer.Platform));
                if(!IsTest)
                {
                    await Scan(false,true);
                    foreach(string path in new[]{t.PreviousPath,t.Observed})
                    {
                        var v=Data.Volumes.FirstOrDefault(x=>x.Online && Ntfs.Same(x.Root,Ntfs.Root(path)));
                        if(v?.Generation>0)await RefreshDisk(v,new[]{path},RefreshOrigin.Operation);
                    }
                }
            }
            if(Current==PageId.Jobs)Reload();
            if(!shuttingDown)PlatformDetail(answer);
        }
    }
}

