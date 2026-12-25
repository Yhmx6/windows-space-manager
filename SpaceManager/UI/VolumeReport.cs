using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private void OpenStatus(object sender,RoutedEventArgs e)
        {
            if(IsCombined && !Comparing)ShowDisks(false);
            else if (Comparing || Drive==null) Host.ScanReport();
            else Host.ShowBalance(Drive);
        }
    }

    public partial class MainWindow
    {
        private CancellationTokenSource checkingCapacity;
        // 只在本次会话保留最近成功的证据。索引代、修订号、磁盘或卷数值改变时，不再套用旧读数。
        private readonly System.Collections.Generic.Dictionary<string,SpaceEvidence> verifiedSpace =
            new System.Collections.Generic.Dictionary<string,SpaceEvidence>(Info.CI);
        internal SpaceEvidence PreviousBalance(Volume d)
        {
            if(d==null || !d.Online || d.IndexError!=null || d.NeedsCheck || !verifiedSpace.TryGetValue(d.Id,out var previous))return null;
            var old=previous.Disk;
            return old.Generation==d.Generation && old.Revision==d.Revision && old.Measured==d.Measured &&
                old.Total==d.Total && old.Free==d.Free && old.Available==d.Available && old.Root==d.Root &&
                old.WholeVolumeKnown==d.WholeVolumeKnown && UsageSplit.ReserveOf(old)==UsageSplit.ReserveOf(d)?previous:null;
        }
        private void RememberBalance(SpaceEvidence report)
        {
            if(report.Numbers.Inconsistent)return;
            var active=Data.Drive(report.Disk.Id);
            if(active==null || active.Generation!=report.Disk.Generation || active.Revision!=report.Disk.Revision)return;
            if(verifiedSpace.Count>=64)verifiedSpace.Clear();
            verifiedSpace[active.Id]=report;
        }

        private static void AmountLine(Panel panel,string name,long? amount,bool strong=false,bool signed=false,string help=null)
        {
            var label=Ui.Text(name,"Body",strong?"Ink":"Sub",strong?14:13);
            label.TextWrapping=TextWrapping.Wrap;
            string text=amount.HasValue?(signed?Info.Signed(amount.Value):Info.Bytes(amount.Value,2)):"系统未提供";
            var value=Ui.Text(text,"Body",strong?"Ink":"Sub",strong?15:13);
            value.FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal;
            if (strong) label.FontWeight=FontWeights.SemiBold;
            var row=Ui.Pair(label,value.Gap(0,0,12)).Gap(6,2).AddTo(panel);
            string precise=amount.HasValue?amount.Value.ToString("N0",Info.Display)+" 字节":"未取得可核实读数";
            row.ToolTip=precise+(string.IsNullOrWhiteSpace(help)?"":"\n"+help);
            System.Windows.Automation.AutomationProperties.SetName(row,name+" "+precise);
        }

        private static string LocalTime(long ticks) =>
            ticks>0?Info.Time(new DateTime(ticks,DateTimeKind.Utc)):"暂无";

        internal void ShowBalance(Volume source,SpaceEvidence report=null)
        {
            if(source==null)return;
            report??=PreviousBalance(source);
            var d=report?.Disk??source;
            var panel=new StackPanel();
            var header=new StackPanel();
            var own=report==null?d.Footprint:report.Own;
            var detail=report?.Numbers??new Balance(d.WholeVolumeKnown && d.Generation>0?d.Used:(long?)null,
                d.Measured,UsageSplit.ReserveOf(d),0,own?.Additional??0);
            string status=!d.Online?"离线 · 上次读数":d.Legacy?"旧版汇总":d.Generation==0?"未建立索引":
                detail.Inconsistent?"计量不一致":!d.WholeVolumeKnown?"卷口径待核对":d.IndexError!=null?"读不到上次结果":
                d.NeedsCheck?"数据可能已过时":d.Skipped>0?"部分位置受限":"核对完成";
            Ui.Pair(Ui.Text(d.Name+"  "+Desk.Label(d),"SectionTitle","Ink",17),Ui.Badge(status)).AddTo(header);
            if(d.Generation>0)
            {
                if(!d.Online)Ui.Explanation("该卷已离线，下方保留上次读数。").Gap(8).AddTo(header);
                if(d.NeedsCheck)Ui.Explanation("磁盘内容有变化，数据可能已过时。刷新本盘可重新核对。").Gap(8).AddTo(header);
            }
            else
            {
                Ui.Explanation(d.Legacy?"旧版汇总 · 等待建立索引\n原汇总保留于 "+Info.Time(d.SummaryTime):
                    "仅有应用登记或卷读数。完成首次索引后可查看分类与差额。","Body","Sub",14).Gap(12).AddTo(header);
                if(d.Legacy)
                {
                    AmountLine(header,"旧版其他已用",d.Other);
                    AmountLine(header,"上次已用",d.HistoricalUsed??d.Used);
                    Ui.Explanation("这是旧口径下的汇总，不能用于推算已找到但尚未分类的文件大小。").Gap(6).AddTo(header);
                }
            }
            if(d.Generation>0)
            {
                header.Gap(0,4).AddTo(panel);
                Home.Surface.SummaryOutsideMap(panel,new DriveData(d,Data,Prefs),report==null?null:new[]{report});
            }
            else Ui.Card(header,18).AddTo(panel);
            if(d.Generation>0)
            {
                Ui.Section("Windows 系统 · 只读").AddTo(panel);
                var body=new StackPanel();
                AmountLine(body,"已计量的系统文件",d.Breakdown.Where(x=>x.Kind==Kind.System).Sum(x=>x.Bytes));
                var reserved=UsageSplit.ReserveOf(d);
                AmountLine(body,"Windows 预留空间",reserved);
                if(reserved.HasValue && d.Capacity.StorageReserve>0)AmountLine(body,"　其中，卷存储保留",d.Capacity.StorageReserve);
                Ui.Explanation("以上已核实的部分只在 Windows 系统中计入一次。预留空间没有对应的文件夹。","Hint","Sub",12).Gap(6).AddTo(body);
                if(report!=null)
                {
                    Ui.Explanation(LocalTime(report.Start)+" 至 "+LocalTime(report.End)+(report.Changed?"，期间磁盘有变化。":"")).Gap(11).AddTo(body);
                    Ui.Explanation("只读核对了 "+report.Locations+" 个包位置，排除 "+report.Aliases+" 条重复引用和 "+
                        report.Overlap+" 个已计费实体。另有 "+report.ExtraFiles+" 个实体未进索引，"+report.Unreadable+
                        " 个位置未核实，跳过 "+report.Skipped+" 个项目。").Gap(6).AddTo(body);
                }
                else Ui.Explanation("“再查一次（只读）”可核对受限文件、登记包和本程序数据库的额外占用。").Gap(8).AddTo(body);
                if(d.Packages!=null)
                {
                    var p=d.Packages;
                    Ui.Explanation($"索引已核对 {p.Covered} 个包位置，其中补入 {p.Supplemental} 个位置、{p.Files:N0} 个计费实体（{Info.Bytes(p.Bytes,2)}），已包含在上方文件占用内。"+
                        (p.Unreadable>0 || p.Incomplete?"部分登记位置未能核实。":"")).Gap(6).AddTo(body);
                }
                Ui.Card(body,16).AddTo(panel);
                if (report!=null)
                {
                    Ui.Explanation("卷影存储线索  ·  "+report.Shadow+"  可能与其他读数重叠，未扣减。").Gap(10).AddTo(panel);
                    Ui.Explanation("本次只读结果按所示时点计算。按 F5 可更新已发布索引。").Gap(6).AddTo(panel);
                }
            }
            Ui.Section("卷读数与覆盖范围").AddTo(panel);
            if(d.ScanWorkers>0)Ui.Explanation("上次完整扫描使用 Windows 目录和文件属性，按文件身份去重。"+
                (d.ScanWorkers==1?"逐项读取。":$"较大目录最多 {d.ScanWorkers} 路并行读取。")).Gap(2,8).AddTo(panel);
            AmountLine(panel,d.WholeVolumeKnown?"整卷总量":"账户总量",d.Total);
            AmountLine(panel,"整卷空闲",d.Free);
            AmountLine(panel,"当前账户可用",d.Available);
            if(d.Capacity!=null && d.Total!=d.Capacity.CallerTotal)AmountLine(panel,"当前账户总量",d.Capacity.CallerTotal);
            if(!string.IsNullOrWhiteSpace(d.Capacity?.Note))Ui.Explanation(d.Capacity.Note).Gap(6).AddTo(panel);
            Ui.Explanation("卷读数  "+LocalTime(d.LastSeen)+"\n卷标识  "+Info.Id(d.Id).Substring(0,10)+
                (d.Generation>0?$"   ·   第 {d.Generation} 代   ·   修订 {d.Revision}":"")).Gap(10).AddTo(panel);
            if(d.Generation>0)
            {
                Ui.Explanation("最近完整扫描  "+LocalTime(d.LastFull)+"\n最近增量核对  "+LocalTime(d.LastIncremental)+
                    (d.LastScopeCount>0?"  ·  "+d.LastScopeCount+" 处":"")).Gap(5).AddTo(panel);
                Ui.Explanation($"{d.Files:N0} 个计费实体  ·  {d.Skipped:N0} 项跳过  ·  {d.DeferredFolders:N0} 处延后"+
                    (report==null?"":"  ·  "+report.Dirty+" 处已存待核对")+
                    (d.ChangeCount>0?"  ·  监听中 "+d.ChangeCount+" 处":"")).Gap(6).AddTo(panel);
                if(report!=null)
                {
                    foreach(var reason in report.Issues)Ui.Explanation(reason).Gap(4).AddTo(panel);
                    Ui.Explanation(report.Health+"  ·  另有 "+report.OldGenerations+" 个旧代或未发布代，已包含在索引文件内。").Gap(6).AddTo(panel);
                }
                else if(d.Skipped>0)Ui.Btn("查看跳过原因",()=>ShowSkipped(d),"Link").Gap(4).AddTo(panel);
                if (d.NeedsCheck)
                    Ui.Explanation(d.CheckNote=="需要补充核对"?"监听或历史记录有缺口。按 F5 补充核对，必要时完整扫描所选卷。":
                        "有变化尚未核实。自动核对不会自行重建整盘索引。").Gap(6).AddTo(panel);
                if(d.IndexError!=null)Ui.Explanation(d.IndexError,"Body","Red").Gap(5).AddTo(panel);
                Changes(panel,d.Changes);
            }
            if(CheckFailures.TryGetValue(d.Id,out var why))Ui.Explanation(why,"Body","Red").Gap(7).AddTo(panel);
            if(own!=null)
            {
                Ui.Section("管理器自身占用").AddTo(panel);
                AmountLine(panel,"主库与操作记录",own.Main);
                AmountLine(panel,"活动文件索引",own.Index);
                AmountLine(panel,"写入日志与共享内存",own.Journals);
                AmountLine(panel,"升级前的恢复备份",own.Archives);
                if(own.Historical>0)AmountLine(panel,"历史索引文件",own.Historical);
                if(own.AlreadyCounted>0)AmountLine(panel,"已在主账中，排除",own.AlreadyCounted);
                Ui.Explanation("采样于 "+LocalTime(own.At)+"。日志会轮转，备份用于恢复旧版数据。"+
                    (own.Skipped>0?"有 "+own.Skipped+" 项未能读取。":"")).Gap(6).AddTo(panel);
            }
            Ui.Explanation("悬停查看精确字节。更正归属只改变分类，不改变可用空间。").Gap(14,2).AddTo(panel);
            var actions=Ui.Row(Ui.Btn("扫描报告",ScanReport,"Quiet"));
            if(d.Supported)
            {
                if(d.Generation>0 && d.IndexError==null)
                    Ui.Btn("再查一次（只读）",()=>VerifyBalance(d.Id),"Flat").Gap(0,0,8).AddTo(actions);
                Ui.Btn(d.Generation>0?"刷新本盘  F5":"建立本盘索引",()=>{HideDrawer();_=RefreshDisk(Data.Drive(d.Id));},"Primary").Gap(0,0,8).AddTo(actions);
            }
            ShowPanel("磁盘用量与核对",panel,actions,528,"balance:"+d.Id);
        }

        private static void Changes(Panel body,VolumeChanges delta)
        {
            if (delta==null) return;
            Ui.Section("与上次核对相比").AddTo(body);
            if (!delta.Comparable)
            {
                Ui.Explanation(delta.FromGeneration==0?"首次建立索引，旧汇总与当前分类不能直接比较。":"计量范围发生变化，无法直接比较。").AddTo(body);
                return;
            }
            Ui.Explanation($"{delta.Mode}  ·  对比第 {delta.FromGeneration} 代修订 {delta.FromRevision}  ·  {LocalTime(delta.ComparedAt)}").AddTo(body);
            AmountLine(body,"新增计量  "+delta.NewFiles.ToString("N0")+" 项",delta.NewBytes);
            AmountLine(body,"移出计量  "+delta.GoneFiles.ToString("N0")+" 项",delta.GoneBytes);
            AmountLine(body,"扩大覆盖  "+delta.CoveredFiles.ToString("N0")+" 项",delta.CoveredBytes);
            AmountLine(body,"原有文件大小变化  "+delta.Resized.ToString("N0")+" 项",delta.ResizedBytes,false,true);
            AmountLine(body,"重分类  "+delta.Reassigned.ToString("N0")+" 项",delta.ReassignedBytes);
            AmountLine(body,"已找到但尚未分类的文件变化",delta.PendingChange,false,true);
            if (delta.Mode!="归属更新")
            {
                AmountLine(body,"保留量变化",delta.ReservedChange,false,true);
                AmountLine(body,"卷已用变化",delta.UsedChange,false,true);
            }
            Ui.Explanation("移动、改名或主计费路径切换 "+delta.Moved.ToString("N0")+" 项。跳过项变化 "+
                delta.ScopeChange.ToString("+0;-0;0")+"。新增和移出仅描述索引看到的实体，重分类与移动量不代表释放。").Gap(6).AddTo(body);
        }

        private async void VerifyBalance(string id)
        {
            if(shuttingDown || !Idle())return;
            checkingCapacity?.Cancel();
            using var cts=checkingCapacity=new CancellationTokenSource();
            var loading=new StackPanel();
            Ui.Text("正在核对 "+Data.Drive(id)?.Name,"SectionTitle").AddTo(loading);
            Ui.Explanation("核对卷读数、登记包、管理器自身占用、系统卷影和受限文件的目录记录。不会打开受限文件或修改原件。").Gap(10).AddTo(loading);
            var previous=verifiedSpace.TryGetValue(id,out var last)?last:null;
            void Return()
            {
                var current=Data.Drive(id);
                if(current==null){HideDrawer();return;}
                if(previous!=null && previous.Disk.Generation==current.Generation && previous.Disk.Revision==current.Revision &&
                    previous.Disk.Root==current.Root && current.Online && current.IndexError==null)
                    ShowBalance(previous.Disk,previous);
                else ShowBalance(current);
            }
            ShowPanel("只读核对",loading,Ui.Btn("取消",()=>{cts.Cancel();Return();}),500,"verify:"+id);
            try
            {
                await WaitForSilent();
                cts.Token.ThrowIfCancellationRequested();
                var disk=Data.Drive(id)?.Copy();
                var report=await Task.Run(()=>Index.VerifySpace(disk,IsTest?new PackageCatalog():null,cts.Token,!IsTest));
                if (shuttingDown || cts.IsCancellationRequested || PaneContent.Content!=loading) return;
                if (Data.Drive(id)?.Revision!=disk.Revision || Data.Drive(id)?.Generation!=disk.Generation ||
                    Data.Drive(id)?.Online!=true || Data.Drive(id)?.Root!=disk.Root)
                    throw new InvalidOperationException("索引已更新，请重新核对。");
                RememberBalance(report);
                ShowBalance(disk,report);
            }
            catch(OperationCanceledException) { }
            catch(Exception ex)
            {
                if(!shuttingDown && PaneContent.Content==loading)
                {
                    Ui.Explanation("未采用本次读数。"+Info.ShortError(ex),"Body","Red").Gap(12).AddTo(loading);
                    Ui.Btn("返回上次结果",Return,"Link").Gap(10).AddTo(loading);
                    PaneFoot.Child=null;PaneFoot.Visibility=Visibility.Collapsed;
                }
            }
            finally { if(checkingCapacity==cts)checkingCapacity=null; }
        }
    }
}
