using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private static string BytesTip(long? b)=>b.HasValue?b.Value.ToString("N0",Info.Display)+" 字节":"没有可核实的整卷读数";
        private static FrameworkElement SumCell(string title,long? value,long? total,bool strong)
        {
            var block=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};
            var caption=Ui.Text(title,"Hint",strong?"Green":"Sub",12.5).AddTo(block);
            caption.HorizontalAlignment=HorizontalAlignment.Center;
            var figure=Ui.Text(UsageSplit.Comparable(value,total),"SectionTitle",strong?"Green":"Ink",17).Gap(3).AddTo(block);
            figure.HorizontalAlignment=HorizontalAlignment.Center;
            var view=new Viewbox{StretchDirection=StretchDirection.DownOnly,Child=block,MaxHeight=59,Margin=new Thickness(2)};
            view.ToolTip=BytesTip(value);AutomationProperties.SetName(view,title+" "+BytesTip(value));
            return view;
        }
        internal void SummaryOutsideMap(Panel panel,DriveData data,IReadOnlyList<SpaceEvidence> reports=null)
        {
            var split=data.Split;
            var total=new StackPanel();
            if(split.Inconsistent)
            {
                Ui.Text("计量不一致，暂停合计","SectionTitle","Red").AddTo(total);
                Ui.Explanation("至少一块磁盘的分项与已用量不符。请逐盘查看，刷新有出入的磁盘后再核对。").Gap(6).AddTo(total);
                foreach(var d in data.SourceDisks.Where(d=>new UsageSplit(new[]{d}).Inconsistent))
                {
                    var one=new UsageSplit(new[]{d});
                    Ui.Explanation(d.Name+"   "+(one.Gap<0?"文件和预留超出已用量 "+Info.Bytes(-one.Gap,2):"文件分项合计与索引不符"),"Hint","Red").Gap(4).AddTo(total);
                }
            }
            else if(!split.Complete || !split.Used.HasValue)
            {
                Ui.Text("还不能核对全部已用空间","SectionTitle").AddTo(total);
                Ui.Explanation(!split.Complete?"部分磁盘尚未扫描或暂时读不到上次结果。分项只包含已取得的读数。":
                    "整卷读数暂不可用。请检查磁盘是否在线，账户可用量不能用于推算整卷差额。").Gap(7).AddTo(total);
            }
            else
            {
                var equation=new Grid();
                for(int i=0;i<7;i++)
                    equation.ColumnDefinitions.Add(new ColumnDefinition{Width=i%2==0?new GridLength(1,GridUnitType.Star):GridLength.Auto});
                void Cell(FrameworkElement child,int at)
                {
                    Grid.SetColumn(child,at);child.VerticalAlignment=VerticalAlignment.Center;equation.Children.Add(child);
                }
                Cell(SumCell("磁盘已用",split.Used,split.Used,false),0);
                Cell(Ui.Text("=","SectionTitle","Sub",18),1);
                Cell(SumCell("个人内容",split.Personal,split.Used,false),2);
                Cell(Ui.Text("+","SectionTitle","Sub",17),3);
                Cell(SumCell("Windows 系统",split.SystemTotal,split.Used,false),4);
                Cell(Ui.Text("+","SectionTitle","Sub",17),5);
                Cell(SumCell("其他已用",split.Other,split.Used,true),6);
                equation.AddTo(total);
                if(split.Used>0)
                {
                    var bar=new Grid{Height=7,ClipToBounds=true};
                    foreach(var item in data.Primary.Select(n=>(n.Name,n.Bytes)).Concat(new[]{(Kind.Residual,split.Other)}))
                    {
                        if(!(item.Item2>0))continue;
                        int i=bar.ColumnDefinitions.Count;
                        bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(item.Item2.Value/(double)split.Used.Value,GridUnitType.Star)});
                        var part=new Border{Background=SpaceTile.CategoryPaint(item.Item1),ToolTip=(item.Item1==Kind.Residual?"其他已用":Kind.Display(item.Item1))+
                            "   "+Info.Bytes(item.Item2,2)+"\n"+BytesTip(item.Item2)};
                        Grid.SetColumn(part,i);bar.Children.Add(part);
                    }
                    bar.Gap(13,2).AddTo(total);
                }
                var raw=new StackPanel{Visibility=Visibility.Collapsed};
                var toggle=Ui.Btn("查看精确字节",null,"Link");
                toggle.FontSize=12.5;
                toggle.Click+=(s,e)=>{
                    bool expand=raw.Visibility!=Visibility.Visible;
                    raw.Visibility=Ui.Show(expand);
                    toggle.Content=expand?"收起精确字节":"查看精确字节";
                    AutomationProperties.SetName(toggle,(string)toggle.Content);
                };
                Ui.Pair(Ui.Explanation("已统计文件 "+UsageSplit.Comparable(split.Measured,split.Used)+"，分项独立取整。","Hint","Dim",12),
                    toggle).Gap(6).AddTo(total);
                Ui.Line().Gap(5,6).AddTo(raw);
                void Exact(string label,long? size,bool strong=false)
                {
                    var amount=Ui.Text(BytesTip(size),"Body","Ink",13);
                    if(strong)amount.FontWeight=FontWeights.SemiBold;
                    Ui.Pair(Ui.Text(label,"Body",strong?"Green":"Sub",13),amount).Gap(3,3).AddTo(raw);
                }
                Exact("磁盘已用",split.Used,true);Exact("个人内容合计",split.Personal,true);
                foreach(var g in data.Primary.Where(g=>g.Name!=Kind.System))Exact("　"+Kind.Display(g.Name),g.Bytes);
                Exact("Windows 系统",split.SystemTotal,true);
                Exact("　系统文件",split.SystemFiles);
                Exact("　已核实预留",split.MissingReserve==data.SourceDisks.Length?null:(long?)split.Reserved);
                Exact("其他已用",split.Other,true);
                Exact("　已统计的其他文件",split.OutsideFiles);
                Exact("　文件统计以外的占用",split.Gap);
                var review=new GapReview(data.SourceDisks,reports);
                if(review.Unknown.HasValue)
                {
                    Exact("　　管理器自身额外占用",review.Manager);
                    if(review.Supplement>0)Exact("　　补充核对已查明",review.Supplement);
                    Exact("　　还没查明来源",review.Unknown);
                }
                raw.AddTo(total);
            }
            if(split.MissingReserve>0)
                Ui.Explanation($"{split.MissingReserve} 块磁盘的预留量未知，系统方块只计入已核实的部分。","Hint","Sub",12).Gap(4).AddTo(total);
            if(split.Pending)
                Ui.Explanation("磁盘内容有变化或磁盘已离线，数据可能已过时。","Hint","Sub",12).Gap(4).AddTo(total);
            Ui.Card(total,14,"Mint").Gap(8,4).AddTo(panel);
            Host.ExplainGaps(panel,data,reports);
            Ui.Section("其他已用的构成").AddTo(panel);
            var content=new StackPanel();
            var other=data.AccountingOnly.Where(x=>x.Name!=Kind.Residual).OrderByDescending(x=>x.Bytes).ToArray();
            foreach(var group in other)
            {
                string label=Kind.Display(group.Name);
                string detail=group.Name switch{
                    Kind.Shared=>"共用框架或同一文件的多个归属，只计一次",
                    Kind.Pending=>"已知道文件名和位置，大小已计入。点击查看这些文件",
                    _=>"按已取得的记录汇总"
                };
                var names=new StackPanel();
                var title=Ui.Text(label,"Body","Ink",14);title.FontWeight=FontWeights.SemiBold;
                Ui.Row(new Border{Background=SpaceTile.CategoryPaint(group.Name),CornerRadius=new CornerRadius(3),
                    Width=9,Height=9,VerticalAlignment=VerticalAlignment.Center}.Gap(0,0,0,8),title).AddTo(names);
                Ui.Explanation(detail,"Hint","Sub",12).Gap(2,0,17).AddTo(names);
                bool open=Kind.Paged(group.Name) && data.Disk.Online;
                var number=Ui.Text(Info.Bytes(group.Bytes,2)+(open?"   ›":""),"SectionTitle",open?"Green":"Ink",14);
                number.VerticalAlignment=VerticalAlignment.Center;
                var row=Ui.Pair(names,number.Gap(0,0,10));
                string help=BytesTip(group.Bytes)+(open?"\n查看"+label+"明细":"");
                if(!open){row.ToolTip=help;row.Gap(6).AddTo(content);continue;}
                var b=Ui.Btn(label,()=>{
                    Host.HideDrawer();Host.Navigate(PageId.Home);SelectDrive(data.Disk.Id);
                    Level=group.Name;tail=false;Render(false);
                },"Quiet");
                b.ContextMenu=null;b.Content=row;b.ToolTip=help;
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                b.Padding=new Thickness(5,6,5,6);b.AddTo(content);
            }
            if(other.Length>0)Ui.Line().Gap(5,6).AddTo(content);
            var last=Ui.Pair(Ui.Text("文件统计以外的占用","Body","Ink",14),Ui.Text(split.Inconsistent?"需复核":Info.Bytes(split.Gap,2),
                "SectionTitle",split.Inconsistent?"Red":"Ink",14));
            last.ToolTip=BytesTip(split.Gap);last.Gap(3,4,5,5).AddTo(content);
            Ui.Explanation("这是磁盘已用量扣除已统计文件和已核实预留后的差额。包含上方还没查明来源的部分。","Hint","Sub",12).Gap(1,4,5,5).AddTo(content);
            Ui.Card(content,12).AddTo(panel);
        }
    }

    public partial class MainWindow
    {
        private static void RestrictedRows(Panel body,IReadOnlyList<SpaceEvidence> evidence)
        {
            var groups=evidence.Select(r=>r.Restricted).ToList();
            int files=groups.Sum(r=>r.Count),remaining=groups.Sum(r=>r.Unverified);
            if(files>0)
            {
                AmountLine(body,"受限文件的目录记录",groups.Sum(r=>r.Bytes),true);
                foreach(var group in groups.SelectMany(r=>r.Amounts).GroupBy(x=>x.Key).OrderByDescending(x=>x.Sum(y=>y.Value)))
                    AmountLine(body,"　"+group.Key,group.Sum(x=>x.Value));
                Ui.Explanation($"{files:N0} 个文件的两次目录读数相符，已排除重复路径。目录记录可能滞后，只用于解释差额。","Hint","Dim",12).Gap(5).AddTo(body);
            }
            if(remaining>0 || groups.Any(x=>x.Limited))Ui.Explanation("有受限文件未能核实，未从差额中扣除。","Hint","Dim").Gap(4).AddTo(body);
        }
        internal void ExplainGaps(Panel panel,DriveData data,IReadOnlyList<SpaceEvidence> reports)
        {
            var split=data.Split;
            if(reports!=null)Ui.Section("只读核对结果").AddTo(panel);
            if(!split.Gap.HasValue || split.Inconsistent)
            {
                if(reports!=null)Ui.Explanation("请在各盘用量详情查看核对结果。当前不能合并计算差额。").Gap(6).AddTo(panel);
                return;
            }
            var body=new StackPanel();
            var check=new GapReview(data.SourceDisks,reports);
            if(check.Conflict)
            {
                Ui.Explanation("分项读数有出入，请逐盘复核。无法确定还没查明来源的空间。","Body","Red").AddTo(body);
                Ui.Card(body,14).Gap(8).AddTo(panel);return;
            }
            AmountLine(body,"还没查明来源的空间",check.Unknown,true);
            Ui.Explanation(check.Unknown>0?
                "Windows 显示这些空间正在使用。部分文件可能暂时读不到，磁盘也要用空间记录文件信息，目前还不能确定各占多少。":
                "本次已取得的分项与磁盘用量相符。").Gap(7).AddTo(body);
            Ui.Explanation("已找到但尚未分类的文件不算在这里。这个数字不代表可以腾出的空间。","Body","Green",13).Gap(6).AddTo(body);
            if(check.Manager>0 || reports!=null)Ui.Line().Gap(9,4).AddTo(body);
            if(check.Manager>0)AmountLine(body,"已查明 · 管理器自身额外占用",check.Manager);
            if(reports!=null)
            {
                AmountLine(body,"本次补充核对查明",check.Supplement,true);
                if(check.Extra>0)AmountLine(body,"　已登记应用包",check.Extra);
                if(check.Protected>0)AmountLine(body,"　待恢复的保护副本",check.Protected);
                RestrictedRows(body,reports);
                if(reports.Count>0)
                {
                    Ui.Explanation($"本次核对 {reports.Count} 块磁盘   ·   "+LocalTime(reports.Max(x=>x.End)),"Hint").Gap(6).AddTo(body);
                    foreach(var report in reports.Where(r=>r.BeforeFree!=r.AfterFree))
                        Ui.Explanation(report.Disk.Name+" 核对期间空闲变化 "+Info.Signed(report.AfterFree-report.BeforeFree)+"，单独列出，不计入查明量。","Hint","Sub",12).Gap(4).AddTo(body);
                    if(reports.Any(x=>x.PendingCopies>0))Ui.Explanation("有临时副本身份待核实，未从差额中扣除。").Gap(4).AddTo(body);
                }
            }
            else
            {
                long at=data.SourceDisks.Max(x=>Math.Max(x.LastIncremental,Math.Max(x.LastFull,x.SweepTime)));
                var prior=data.SourceDisks.Where(d=>verifiedSpace.ContainsKey(d.Id)).Select(d=>verifiedSpace[d.Id].End).ToArray();
                Ui.Explanation("最近索引时间  "+LocalTime(at)+(prior.Length==0?"   ·   可再做一次只读核对":
                    "\n上次补充核对  "+LocalTime(prior.Max())+"，读数已变化，请重新核对。"),"Hint").Gap(7).AddTo(body);
            }
            Ui.Card(body,14).Gap(8).AddTo(panel);
        }

        internal async void VerifyAllBalances()
        {
            if(shuttingDown || !Idle())return;
            checkingCapacity?.Cancel();
            using var cts=checkingCapacity=new CancellationTokenSource();
            var loading=new StackPanel();
            var status=Ui.Text("正在核对在线磁盘…","SectionTitle").AddTo(loading);
            Ui.Explanation("核对登记包、受限文件的目录记录与卷读数。不会更改权限、打开受限文件或移动原件。").Gap(10).AddTo(loading);
            ShowPanel("只读核对",loading,Ui.Btn("取消",()=>{cts.Cancel();Home.Surface.ShowDisks(false);}),500,"verify:all");
            try
            {
                await WaitForSilent();
                cts.Token.ThrowIfCancellationRequested();
                var disks=DriveData.Online(Data).Where(d=>d.Supported && d.Generation>0 && d.IndexError==null).Select(d=>d.Copy()).ToArray();
                if(disks.Length==0)throw new InvalidOperationException("没有能核对的在线索引。");
                var catalog=await Task.Run(()=>IsTest?new PackageCatalog():PackageCatalog.Current(cts.Token),cts.Token);
                var reports=new List<SpaceEvidence>();
                foreach(var disk in disks)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    if(shuttingDown || PaneContent.Content!=loading)return;
                    status.Text=$"正在核对 {disk.Name}    {reports.Count+1} / {disks.Length}";
                    var report=await Task.Run(()=>Index.VerifySpace(disk,catalog,cts.Token,!IsTest,reports.Count==0),cts.Token);
                    reports.Add(report);
                }
                if(shuttingDown || cts.IsCancellationRequested || PaneContent.Content!=loading)return;
                if(disks.Any(d=>Data.Drive(d.Id)?.Revision!=d.Revision || Data.Drive(d.Id)?.Generation!=d.Generation ||
                    Data.Drive(d.Id)?.Online!=true || Data.Drive(d.Id)?.Root!=d.Root))throw new InvalidOperationException("磁盘或索引已变化，请重新核对。");
                foreach(var report in reports)RememberBalance(report);
                Home.Surface.ShowDisks(false,reports);
            }
            catch(OperationCanceledException){ }
            catch(Exception ex)
            {
                if(shuttingDown || PaneContent.Content!=loading)return;
                Ui.Explanation("本次结果未采用。"+Info.ShortError(ex),"Body","Red").Gap(12).AddTo(loading);
                Ui.Btn("返回上次结果",()=>Home.Surface.ShowDisks(false),"Link").Gap(10).AddTo(loading);
                PaneFoot.Child=null;PaneFoot.Visibility=Visibility.Collapsed;
            }
            finally{if(checkingCapacity==cts)checkingCapacity=null;}
        }
    }
}
