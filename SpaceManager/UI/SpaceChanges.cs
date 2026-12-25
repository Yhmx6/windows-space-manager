using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    internal sealed partial class SpaceTools
    {
        private async void LoadChanges(Volume[] disks)
        {
            int ticket=serial;
            using var cancel=loading=new CancellationTokenSource();
            var ct=cancel.Token;
            var scopeDisks=disks.Where(d=>scope==VolumeScreen.EveryDisk||scope==d.Id).ToArray();
            Ui.Explanation("正在读取本机空间记录…").Gap().AddTo(results);
            try
            {
                var points=await Task.Run(()=>scopeDisks.ToDictionary(v=>v.Id,v=>w.Index.SpacePoints(v,ct),Info.CI),ct);
                if(ticket!=serial || ct.IsCancellationRequested)return;
                results.Children.Clear();
                if(w.Db.Flag("pauseSpaceHistory"))
                    Ui.Explanation("设置中已暂停保存新的空间记录，下方只展示过去保存的记录。","Body","Sub",13).Gap(0,9).AddTo(results);
                if(scopeDisks.Length==1)ChangeDetail(scopeDisks[0],points[scopeDisks[0].Id]);
                else
                {
                    Ui.Section("各盘最近两次记录").AddTo(results);
                    foreach(var disk in scopeDisks)
                    {
                        var times=points[disk.Id];var stack=new StackPanel();
                        string value="暂无对比";
                        if(times.Count>=2 && SpaceHistory.Comparable(times[1],times[0]))
                            value=times[0].Used.HasValue&&times[1].Used.HasValue?"已用变化 "+Info.Signed((times[0].Used-times[1].Used).Value):
                                "已统计变化 "+Info.Signed(times[0].Counted-times[1].Counted);
                        Ui.Pair(Ui.Text(disk.Name+"   "+Desk.Label(disk),"SectionTitle"),Ui.Text(value,"Body","Ink",15)).AddTo(stack);
                        Ui.Explanation(times.Count<2?times.Count==1?"已有第一份记录，下次扫描后可对比。":"请在启用记录后扫描本盘。":
                            times[1]+"  →  "+times[0]+"     ·     "+times.Count+" 份记录").Gap(6).AddTo(stack);
                        var open=Ui.Btn("查看 "+disk.Name+" 变化",()=>{scope=disk.Id;Open();},"Flat").Gap(9).AddTo(results);
                        open.Content=Ui.Pair(stack,Ui.Glyph("\uE76C",13,"Dim").Gap(0,0,16));open.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    }
                    Ui.Explanation("每块盘独立记录，测量时间可能不同。选中一块盘可对比具体时间、分类和目录。").Gap(12).AddTo(results);
                }
            }
            catch(Exception ex)
            {
                if(serial==ticket){results.Children.Clear();Ui.Explanation("读取记录失败。"+Info.ShortError(ex)).AddTo(results);}
            }
            finally{if(loading==cancel)loading=null;}
        }
        private void ChangeDetail(Volume disk,List<SpaceSample> times)
        {
            if(times.Count<2)
            {
                if(times.Count==1)Ui.Text("首次记录 "+times[0],"SectionTitle").Gap(10).AddTo(results);
                Ui.Explanation(times.Count==0?"还没有该磁盘的空间记录。扫描完成后会在本机留下一份基准。":
                    "已记录 "+Info.Bytes(times[0].Counted)+" 文件占用。再完成一次扫描，就能看到哪些位置发生了变化。","Body","Sub",14).Gap(10).AddTo(results);
                if(disk.Supported && !w.Db.Flag("pauseSpaceHistory"))Ui.Btn("扫描 "+disk.Name,()=>{w.HideDrawer();_=w.RefreshDisk(disk);},"Primary").Gap(14).AddTo(results);
                return;
            }
            var when=new[]{"上次扫描","24 小时","7 天","30 天","自选时间"};
            var names=times.Select(x=>x.ToString()).ToArray();
            if(names.Distinct().Count()!=names.Length)
                names=times.Select(x=>x.Local.ToString("MM-dd HH:mm:ss.fff",Info.Display)).ToArray();
            var period=Choice("比较周期",when,0,127);
            var from=Choice("起始扫描记录",names,1,186);
            var to=Choice("结束扫描记录",names,0,186);
            var dates=new WrapPanel().Gap(3,9).AddTo(results);
            period.Gap(0,5,0,9).AddTo(dates);from.Gap(0,5).AddTo(dates);
            Ui.Text(" → ","Hint").Gap(9,0,3,3).AddTo(dates);to.Gap(0,5).AddTo(dates);
            var body=new StackPanel().AddTo(results);
            bool selecting=false;
            void Paint()
            {
                body.Children.Clear();
                if(from.SelectedIndex<0 || to.SelectedIndex<0)
                {
                    Ui.Explanation("没有覆盖这个时段的历史记录。最早一次为 "+times.Last()+"，可以选择其他时段。","Body","Sub",14).Gap(10).AddTo(body);
                    return;
                }
                var a=times[from.SelectedIndex];var b=times[to.SelectedIndex];
                if(!SpaceHistory.Comparable(a,b))
                {
                    Ui.Explanation("请选用同一容量、同一扫描范围的两份记录，开始时间需早于结束时间。","Body","Sub",14).Gap(8).AddTo(body);
                    return;
                }
                var head=new StackPanel();
                var delta=b.Used-a.Used;
                Ui.Text("磁盘已用变化","Hint").AddTo(head);
                Ui.Text(delta.HasValue?Info.Signed(delta.Value):"无法确认整盘读数","PageTitle","Ink",27).Gap(3).AddTo(head);
                Ui.Explanation("已用 "+Info.Bytes(a.Used)+"  →  "+Info.Bytes(b.Used)+"    ·    可用 "+Info.Bytes(a.Available)+"  →  "+Info.Bytes(b.Available),"Body","Sub",13).Gap(5).AddTo(head);
                Ui.Card(head,14,"Mint").Gap(6,9).AddTo(body);
                Ui.Explanation("已统计文件变化 "+Info.Signed(b.Counted-a.Counted)+"。扫描覆盖、系统保留、移动与重新分类都可能影响读数。").Gap(1,5).AddTo(body);
                if(a.Skipped!=b.Skipped||a.Stamp!=b.Stamp)
                    Ui.Explanation("两次记录的分类依据或跳过项数量有变化。下方差异包含归属或覆盖变化。","Hint","Sub").Gap(3,6).AddTo(body);
                if(period.SelectedIndex is >=1 and <=3)Ui.Explanation("使用该时段开始时或之前最近的一次记录，两端以所示实际时间为准。").Gap(3,6).AddTo(body);
                var ts=times.Where(t=>t.Time>=a.Time && t.Time<=b.Time && Ntfs.Same(t.Root,b.Root)&&t.Total==b.Total).Reverse().ToArray();
                if(ts.Length>=3 && ts.All(t=>t.Used.HasValue))
                    DrawTrend(body,ts);
                var choices=Choice("比较对象",new[]{"按分类","按一级文件夹","按应用、项目等"},0,164);
                Ui.Pair(Ui.Text("变化明细","SectionTitle"),choices).Gap(12,5).AddTo(body);
                var changes=new StackPanel().AddTo(body);
                void Show()
                {
                    changes.Children.Clear();
                    string group=new[]{"category","dir","owner"}[choices.SelectedIndex];
                    var rows=SpaceHistory.Compare(a,b,group);
                    if(group=="category")
                    {
                        rows=rows.Where(r=>Kind.OnHome(r.Item.Id)).ToList();
                        Ui.Explanation(a.VerifiedReserve.HasValue && b.VerifiedReserve.HasValue?
                            "Windows 系统包含系统文件与预留空间。预留量变化 "+Info.Signed(b.VerifiedReserve.Value-a.VerifiedReserve.Value)+"，已计入该分类。":
                            "至少一份记录缺少预留量。两次均只比较系统文件，避免将显示分组变化算成新增占用。","Hint","Sub",12).Gap(4).AddTo(changes);
                    }
                    if(group!="category")Ui.Explanation("记录主要位置。目录改名按身份关联，新增或移出的记录不一定对应创建或删除。").Gap(6,4).AddTo(changes);
                    if(group=="dir"&&(a.MoreRoots||b.MoreRoots)||group=="owner"&&(a.MoreParts||b.MoreParts))
                        Ui.Explanation("有较小对象未进入历史摘要。无法确定的变化已省略。").Gap(4).AddTo(changes);
                    if(rows.Count==0)Ui.Explanation("这个范围内暂未发现可比较的变化。").Gap(10).AddTo(changes);
                    foreach(var row in rows)
                    {
                        var name=One((row.New?"新增计量 · ":row.Gone?"移出计量 · ":"")+(group=="category"?Kind.Display(row.Item.Id):row.Item.Name));
                        var val=Ui.Text(Info.Signed(row.Delta),"Body",row.Delta>0?"Ink":"Green",14);
                        Ui.Pair(name,val.Gap(0,0,16)).Gap(10).AddTo(changes);
                        Ui.Meter(Math.Abs(row.Delta)/(double)Math.Max(1,Math.Abs(rows[0].Delta)),row.Delta>0?Desk.Focus:Ui.Color("Green"),4).Gap(5,4).AddTo(changes);
                    }
                }
                choices.SelectionChanged+=(s,e)=>{if(choices.SelectedIndex>=0)Show();};Show();
            }
            void Pick()
            {
                if(selecting)return;
                selecting=true;
                if(period.SelectedIndex!=4)
                {
                    to.SelectedIndex=0;
                    int days=period.SelectedIndex==1?1:period.SelectedIndex==2?7:30;
                    from.SelectedIndex=period.SelectedIndex==0?1:times.FindIndex(x=>x.Time<=times[0].Time-days*TimeSpan.TicksPerDay);
                }
                selecting=false;Paint();
            }
            void Change()
            {
                if(selecting)return;
                selecting=true;period.SelectedIndex=4;selecting=false;Paint();
            }
            period.SelectionChanged+=(s,e)=>Pick();from.SelectionChanged+=(s,e)=>Change();to.SelectionChanged+=(s,e)=>Change();Paint();
        }
        private static void DrawTrend(StackPanel parent,SpaceSample[] rows)
        {
            var graphic=new Canvas{Height=97,ClipToBounds=true};
            long min=rows.Min(x=>x.Used.Value),max=rows.Max(x=>x.Used.Value);
            Ui.Explanation("区间内的磁盘已用量    "+Info.Bytes(min,2)+" – "+Info.Bytes(max,2)+"    ·    "+rows.Length+" 次测量").Gap(6).AddTo(parent);
            graphic.SizeChanged+=(s,e)=>
            {
                graphic.Children.Clear();
                double width=Math.Max(1,graphic.ActualWidth-12);
                var line=new System.Windows.Shapes.Polyline{Stroke=Desk.Focus,StrokeThickness=2.2,StrokeLineJoin=PenLineJoin.Round};
                line.AddTo(graphic);
                foreach(var point in rows)
                {
                    double x=6+width*(point.Time-rows.First().Time)/(rows.Last().Time-rows.First().Time);
                    double y=min==max?49:86-75d*(point.Used.Value-min)/(max-min);
                    line.Points.Add(new Point(x,y));
                    var dot=new System.Windows.Shapes.Ellipse{Width=8,Height=8,Fill=Desk.Focus,ToolTip=point+"   "+Info.Bytes(point.Used,2)};
                    dot.AddTo(graphic);Canvas.SetLeft(dot,x-4);Canvas.SetTop(dot,y-4);
                }
            };
            graphic.AddTo(parent);
        }
    }
}
