using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private MapButton Tool(Panel bar,string label,string path,Action action,double size=36)
        {
            var b=new MapButton{Width=size,Height=size,Margin=new Thickness(2,0,2,0)};
            b.Describe(label,label);
            b.Draw=(dc,w,h,px)=>
            {
                if(b.IsKeyboardFocused||b.IsMouseOver)
                    dc.DrawRoundedRectangle(Desk.Subtle,b.IsKeyboardFocused?Outline(Desk.Focus):null,
                        new Rect(1,1,w-2,h-2),10,10);
                if(path=="more")
                {
                    foreach(double offset in new[]{-6.0,0,6})dc.DrawEllipse(b.IsMouseOver?Desk.Focus:Desk.Dim,null,new Point(w*.5+offset,h*.5),1.5,1.5);
                }
                else Icon(dc,path,w*.5,h*.5,Math.Min(21,w*.59),b.IsMouseOver?Desk.Focus:Desk.Dim,1.8);
            };
            b.Click+=(s,e)=>action();
            bar.Children.Add(b);
            return b;
        }
        internal void OpenFileList()
        {
            if(IsCombined){ShowDisks(true);return;}
            var disk=Drive;
            if(disk?.Supported==true)
            {
                Host.OpenFiles(disk.Root,true,disk.Id);
                return;
            }
            Host.OpenFiles("",true);
            Host.Toast("当前盘不可浏览，已打开文件整理。请选择在线 NTFS 磁盘。");
        }
        private void BuildControls()
        {
            FilesButton=new MapButton { Width=116,Height=36,Margin=new Thickness(0) };
            FilesButton.Describe("浏览根目录","打开所选盘的完整根目录   Ctrl+2");
            FilesButton.Draw=(dc,w,h,p)=>
            {
                bool hot=FilesButton.IsMouseOver || FilesButton.IsKeyboardFocused;
                var fill=hot?Desk.Subtle:Brush(Desk.Dark?"#192024":"#F9FFFFFF");
                var edge=hot?Desk.Focus:Brush(Desk.Dark?"#39424B":"#CED6DF");
                dc.DrawRoundedRectangle(fill,Outline(edge,FilesButton.IsKeyboardFocused?1.6:1),new Rect(1,1,w-2,h-2),9,9);
                Icon(dc,IconFor("文件夹"),21,h*.5,18,Desk.Ink,1.7);
                Write(dc,IsCombined?"浏览磁盘":"浏览根目录",37,h*.5,w-43,13,Desk.Ink,p,Strong);
            };
            FilesButton.Click+=(s,e)=>OpenFileList();
            FileAccessBar.Children.Add(FilesButton);
            RefreshButton=Tool(Actions,"刷新当前磁盘   F5","M20,10 A8,8 0 1 0 19,16 M20,4 V10 H14",RefreshScope);
            SearchButton=Tool(Actions,"搜索所有磁盘   Ctrl+F","M17,10 A7,7 0 1 0 3,10 A7,7 0 1 0 17,10 M15,15 L22,22",()=>{if(Searching)DismissSearch();else ShowSearch();});
            OptionButton=Tool(Actions,"更多功能与设置","more",Options);
            Tool(CloseSearch,"关闭搜索","M5,5 L19,19 M5,19 L19,5",()=>DismissSearch(),24);
            Tool(PriorGroup,"上一组磁盘","M15,4 L7,12 L15,20",()=>{first=Math.Max(0,first-3);BuildTabs();if(Comparing)RefreshComparison();},26);
            Tool(NextGroup,"下一组磁盘","M8,4 L16,12 L8,20",()=>{first+=3;BuildTabs();if(Comparing)RefreshComparison();},26);
            SetupDrop();
        }
        internal void ResizeTabs()
        {
            int n=DiskTabs.Children.Count;
            bool pages=Host.Data.Volumes.Count>3;
            Actions.Measure(new Size(double.PositiveInfinity,40));
            FileAccessBar.Measure(new Size(double.PositiveInfinity,40));
            double max=Math.Max(180,ActualWidth-Actions.DesiredSize.Width-FileAccessBar.DesiredSize.Width-
                TitleStrip.Margin.Left-TitleStrip.Margin.Right-18-AllDisks.Width-7-(pages?64:0));
            Segment.Width=Math.Floor(Math.Min(max,Math.Max(1,n)*322));
            Segment.Visibility=Ui.Show(n>0);
        }
        private void BuildTabs()
        {
            AllDisks.Style=Ui.Style(IsCombined && !Comparing?"Primary":"Flat");
            var online=DriveData.Online(Host.Data);
            AllSize.Text=Desk.Amount(online.Sum(v=>v.Total));
            AllDisks.ToolTip="合计 "+AllSize.Text+"   ·   可用 "+Desk.Amount(online.Sum(v=>v.Available))+"\n按在线磁盘合并查看";
            FilesButton.InvalidateVisual();
            FilesButton.Describe(IsCombined?"浏览磁盘":"浏览根目录",IsCombined?"选择要浏览的磁盘   Ctrl+2":"打开 "+Drive?.Name+" 根目录   Ctrl+2");
            RefreshButton.Describe(IsCombined?"扫描全部磁盘":"刷新当前磁盘",IsCombined?"扫描全部磁盘   F5":"刷新当前磁盘   F5");
            DiskTabs.Children.Clear();
            PriorGroup.Visibility=Ui.Show(first>0);
            NextGroup.Visibility=Ui.Show(first+3<Host.Data.Volumes.Count);
            foreach(var saved in Host.Data.Volumes.Skip(first).Take(3))
            {
                var d = saved;
                var b=new MapButton{AllowDrop=true,Tag=d};
                bool selected=d.Id==Selected;
                string caption=d.Name+" "+Desk.Label(d);
                b.Describe(caption,caption+"\n"+(d.Online?"已用 "+Desk.Amount(d.Used)+" / "+Desk.Amount(d.Total)+"   可用 "+Desk.Amount(d.Available):"已离线，保留上次扫描结果"));
                b.Click+=(s,e)=>SwitchTab(d.Id);
                b.Draw=(dc,w,h,p)=>
                {
                    if(w<58||h<28)return;
                    d=Host.Data.Drive(saved.Id)??saved;
                    bool over=b.IsMouseOver||b.IsKeyboardFocused,hover=ReferenceEquals(hoverTab,b);
                    bool candidate=MovingSelection!=null&&CanDrop(MovingSelection,d);
                    double x=w<174?9:13;
                    var box=new Rect(3.5,1.5,w-7,h-3);
                    Brush plate=hover?Brush(Desk.Dark?"#304F91":"#3657AB"):selected?
                        Brush(Desk.Dark?"#23334C":"#EBF2FF"):over?Desk.Subtle:Brush(Desk.Dark?"#1B1E23":"#F6F7F9");
                    Brush edge=selected||b.IsKeyboardFocused||candidate?Brush(Desk.Dark?"#7496C6":"#6292D2"):
                        Brush(Desk.Dark?"#383E46":"#DCE2EA");
                    dc.DrawRoundedRectangle(plate,Outline(edge,hover?1.6:1),box,9,9);
                    Brush ink=hover?Brushes.White:selected?Desk.Focus:Desk.Ink;
                    Brush muted=hover?Brushes.White:Desk.Dim;
                    double line1=h*.32,line2=h*.705;
                    double icon=w<140?0:16;
                    if(icon>0)Icon(dc,d.Removable?"M8,2 H16 V7 H18 V21 H6 V7 H8 Z M8,7 H16 M10,4 V5 M14,4 V5":Desk.Drive,x+icon*.5,line1,icon,ink,1.6);
                    double left=x+(icon>0?icon+7:0);
                    string name=d.Name+"  "+Desk.Label(d);
                    string ratio=d.Online&&d.Total>0?Desk.Percent(d.Used,d.Total):d.Online?"待核对":"离线";
                    double reserve=w>=152?63:0;
                    Write(dc,name,left,line1,w-left-x-reserve,w>=192?13.5:12.4,ink,p,Strong);
                    if(reserve>0)Write(dc,ratio,w-x-reserve,line1,reserve,12,ink,p,Body,TextAlignment.Right);
                    if(hover||candidate||MovingSelection!=null){
                        var pick=MovingSelection;
                        string help=pick==null?"松开查看处理方式":!d.Online?"离线":d.Id==pick.Volume?"源磁盘":
                            !d.CanChange?"仅支持本机固定 NTFS 盘":pick.Bytes==null?"可用 "+Desk.Amount(d.Available):
                            pick.Bytes>d.Available?"可能不足 · 余 "+Desk.Amount(d.Available):
                            "预计余 "+Desk.Amount(d.Available-pick.Bytes);
                        if(hover && pick!=null && w>=210)help+=" · 松开预览";
                        Write(dc,help,x,line2,w-2*x,11.8,hover?Brushes.White:candidate?Desk.Focus:Desk.Dim,p,Strong);
                        return;
                    }
                    string amount=!d.Online?"已离线":d.Total<=0?"暂无读数":"余 "+Desk.Amount(d.Available)+" / "+Desk.Amount(d.Total);
                    double meter=d.Online&&d.Total>0&&w>234?Math.Min(100,w*.30):0;
                    var available=w-2*x;
                    if(meter!=0 && Desk.Fit(amount,available-meter-10,11.7,Body,p)==null)meter=0;
                    if(Desk.Fit(amount,available,11.7,Body,p)==null)amount=d.Online?"余 "+Desk.Amount(d.Available):"离线";
                    Write(dc,amount,x,line2,available-(meter>0?meter+8:0),11.7,muted,p,Body);
                    if(meter>0){
                        var track=new Rect(w-x-meter,line2-2,meter,4);
                        dc.DrawRoundedRectangle(Brush(Desk.Dark?"#454E5A":"#D9E0EA"),null,track,2,2);
                        track.Width*=Math.Max(0,Math.Min(1,(double)d.Used/d.Total));
                        dc.DrawRoundedRectangle(selected?Desk.Focus:Brush(Desk.Dark?"#8998AD":"#8698B3"),null,track,2,2);
                    }
                };
                ConnectDrop(b,d);
                DiskTabs.Children.Add(b);
            }
            ResizeTabs();
        }
        internal void ToggleNight()
        {
            Host.SetAppearance(!Desk.Dark);
        }
        private void Options()
        {
            var menu=new ContextMenu{Placement=PlacementMode.Bottom,PlacementTarget=OptionButton};
            void Add(string label,Action action,string keys="",bool enabled=true)
            {
                var m=new MenuItem{Header=label,InputGestureText=keys,IsEnabled=enabled};
                m.Click+=(s,e)=>action();
                menu.Items.Add(m);
            }
            Add(Desk.Dark?"切换到浅色":"切换到深色",ToggleNight);
            Add(Comparing?"返回当前磁盘":"比较全部磁盘",()=>{if(Comparing)EndComparison();else ShowComparison(Host.Db.Flag("compareVertical",true));});
            Add(IsCombined?"扫描全部磁盘":"刷新当前磁盘",RefreshScope,"F5",IsCombined||Drive?.Supported==true);
            if(Host.Data.Volumes.Any(x=>x.Supported && (x.Generation==0 || x.IndexError!=null)))
                Add("补齐未完成的磁盘索引",()=>_ = Host.CompleteMissing(),"",!Host.Busy);
            Add("重新核对全部磁盘",()=>_ = Host.RefreshAll(),"Ctrl+Shift+R",!Host.Busy);
            Add("用已有索引重新分类",()=>_ = Host.ReclassifyIndexed(),"",!Host.Busy && Host.Data.Volumes.Any(v=>v.Generation>0 && v.Supported));
            Add("核对应用和游戏图标…",()=>_=Host.CheckArtwork(),"",!Host.Busy);
            Add("更新应用登记",()=>{_ = Host.Scan(false);},"",!Host.Busy);
            if(Drive?.Generation>0)Add("模型辅助复核…",()=>Host.SelectForModel(Selected),"",!Host.Busy);
            Add("扫描选项与报告",()=>Home.ShowScanOptions(OptionButton));
            menu.Items.Add(new Separator());
            Add("更多空间分析…",()=>Host.ShowSpaceTool("more",Selected));
            Add("添加应用…",Host.AddPortable);
            menu.IsOpen=true;
        }
    }
}

