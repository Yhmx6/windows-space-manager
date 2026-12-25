using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Automation;
namespace SpaceManager
{
    public partial class MainWindow
    {
        internal sealed class PictureStatus
        {
            internal string Id,Name,Note,Pixels,AlsoUsedBy,Path;
            internal bool Mark;
            internal Installed App;
            internal long Amount;
            internal ImageSource Image;
        }
        internal static List<PictureStatus> ArtworkTargets(Snapshot snapshot,long min)
        {
            var byId=new Dictionary<string,PictureStatus>(Info.CI);
            foreach(var a in snapshot.Apps.Where(a=>!a.Offline)){
                long size=a.SizeOn().GetValueOrDefault();
                if(!string.IsNullOrWhiteSpace(a.Id) && size>0)
                    byId[a.Id]=new PictureStatus{Id=a.Id,Name=a.Name,Amount=size,App=a};
            }
            foreach(var group in snapshot.Volumes.Where(v=>v.Online).SelectMany(v=>v.Breakdown)
                .Where(p=>p.Kind is Kind.Game or Kind.App && p.Bytes>0 && !string.IsNullOrEmpty(p.Owner) && !p.Owner.StartsWith("more:",StringComparison.Ordinal))
                .GroupBy(p=>p.Owner,Info.CI)){
                if(byId.ContainsKey(group.Key))continue;
                byId[group.Key]=new PictureStatus{Id=group.Key,Name=group.First().Title,Amount=group.Sum(p=>p.Bytes)};
            }
            return byId.Values.Where(t=>t.Amount>=min).OrderByDescending(t=>t.Amount).ThenBy(t=>t.Name,Info.CI).ToList();
        }
        internal static int FindSharedArt(List<PictureStatus> rows)
        {
            int groups=0;
            foreach(var row in rows)row.AlsoUsedBy="";
            foreach(var group in rows.Where(r=>!string.IsNullOrEmpty(r.Pixels)).GroupBy(r=>r.Pixels))
            {
                var items=group.ToList();
                if(items.Count<2)continue;
                groups++;
                foreach(var item in items)
                {
                    var names=items.Where(x=>x.Id!=item.Id).Take(2).Select(x=>x.Name);
                    item.AlsoUsedBy=string.Join("、",names)+(items.Count>3?" 等 "+(items.Count-1)+" 项":"");
                }
            }
            return groups;
        }
        internal async Task CheckArtwork(int threshold=2,int filter=0)
        {
            if(shuttingDown || !Idle())return;
            var sample=Data;
            var panel=new StackPanel();
            var min=new ComboBox{Width=130,ItemsSource=new[]{"至少 100 MiB","至少 1 GiB","全部大小"},SelectedIndex=threshold};
            var mode=new ComboBox{Width=130,ItemsSource=new[]{"只看缺失","共用图标","离线标志","查看全部"},SelectedIndex=filter};
            AutomationProperties.SetName(min,"图标核对大小");AutomationProperties.SetName(mode,"图标核对结果");
            var query=new TextBox{Width=180,MinHeight=32,VerticalContentAlignment=VerticalAlignment.Center,ToolTip="按应用或游戏名称查找"};
            AutomationProperties.SetName(query,"查找图标");
            var hint=Ui.Text("查找名称","Hint","Sub",12);
            hint.Margin=new Thickness(10,0,0,0);hint.VerticalAlignment=VerticalAlignment.Center;hint.IsHitTestVisible=false;
            var field=new Grid();field.Children.Add(query);field.Children.Add(hint);
            Ui.Row(min,mode.Gap(0,0,9),field.Gap(0,0,9)).AddTo(panel);
            Ui.Explanation("只在本机核对。相同的图可能来自同一厂商，不一定匹配有误。点开条目可以查看来源或手动更换。","Body","Sub",13).Gap(10,9).AddTo(panel);
            var status=Ui.Text("正在检查…","Body","Green",13).Gap(5,4).AddTo(panel);
            var body=new StackPanel().AddTo(panel);
            var footer=Ui.Row();
            ShowPanel("核对应用和游戏图标",panel,footer,570,"image-review");
            var items=ArtworkTargets(sample,threshold==0?100L<<20:threshold==1?1L<<30:1);
            min.SelectionChanged+=(s,e)=>{
                if(PaneContent.Content==panel && min.SelectedIndex>=0)_=CheckArtwork(min.SelectedIndex,mode.SelectedIndex);
            };
            int progress=0;
            try
            {
                foreach(var row in items)
                {
                    if(shuttingDown || PaneContent.Content!=panel)return;
                    var ticket=Icons.Ticket(row.Id);
                    row.Image=await Icons.ForOwner(row.Id,sample);
                    if(shuttingDown || PaneContent.Content!=panel)return;
                    if(ticket!=Icons.Ticket(row.Id)){status.Text="图标来源有变化，请重新检查。";return;}
                    var trace=Icons.InfoFor(row.Id);
                    row.Note=trace?.Label??"没有对应的本机资源";
                    row.Path=trace?.Path;
                    row.Mark=trace?.Source?.StartsWith("离线工具标志",StringComparison.Ordinal)==true;
                    if(++progress%10==0)status.Text="已检查 "+progress+" / "+items.Count;
                }
                int groups=await Task.Run(()=>{
                    foreach(var row in items)
                        if(row.Image?.IsFrozen==true)row.Pixels=ToolMarks.Fingerprint(row.Image);
                    return FindSharedArt(items);
                });
                if(shuttingDown || PaneContent.Content!=panel)return;
                var missing=items.Where(t=>t.Image==null).ToList();
                int marks=items.Count(t=>t.Mark);
                status.Text=$"共 {items.Count} 项    本机图标 {items.Count-missing.Count-marks}    离线标志 {marks}    缺失 {missing.Count}    共用 {groups} 组";
                mode.SelectionChanged+=(s,e)=>Present(0);
                query.TextChanged+=(s,e)=>Present(0);
                Present(0);
                void Present(int page)
                {
                    if(PaneContent.Content!=panel)return;
                    hint.Visibility=Ui.Show(query.Text=="");
                    string find=query.Text.Trim();
                    var list=items.Where(r=>find=="" || r.Name.IndexOf(find,StringComparison.CurrentCultureIgnoreCase)>=0)
                        .Where(r=>mode.SelectedIndex switch {
                            0=>r.Image==null,1=>r.AlsoUsedBy!="",2=>r.Mark,_=>true
                        }).ToList();
                    body.Children.Clear();footer.Children.Clear();
                    if(list.Count==0)Ui.Explanation(find!=""?"当前筛选没有符合的名称。":mode.SelectedIndex switch{
                        0=>"当前范围没有缺失图标。",1=>"没有发现像素完全相同的图标。",2=>"当前范围没有使用离线工具标志。",_=>"当前范围内没有可核对的对象。"
                    }).Gap(16).AddTo(body);
                    page=Math.Max(0,Math.Min(page,Math.Max(0,(list.Count-1)/8)));
                    foreach(var row in list.Skip(page*8).Take(8))
                    {
                        var item=new StackPanel();
                        var title=Ui.Text(row.Name,"Body","Ink",14);
                        title.TextWrapping=TextWrapping.NoWrap;title.TextTrimming=TextTrimming.CharacterEllipsis;title.ToolTip=row.Name;
                        Ui.Pair(title,Ui.Text(Info.Bytes(row.Amount,2),"Hint")).AddTo(item);
                        Ui.Explanation(row.Note,"Hint","Sub",12.5).Gap(3).AddTo(item);
                        if(row.AlsoUsedBy!="")Ui.Explanation("与 "+row.AlsoUsedBy+" 共用图标","Hint","Green",12).Gap(2).AddTo(item);
                        var b=Ui.Btn("查看详情与更换图标",()=>{
                            if(Data.Get(row.Id) is Installed app)InspectApp(app);
                            else ShowOwnership(row.Id,row.Name);
                        },"Quiet");
                        FrameworkElement mark=row.Image!=null?new Image{Source=row.Image,Width=31,Height=31}:Ui.Glyph("\uE91B",20,"Dim");
                        var h=new DockPanel();mark.Width=32;mark.Gap(0,0,1,11).AddTo(h);item.AddTo(h);
                        b.Content=h;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                        AutomationProperties.SetName(b,"核对 "+row.Name);
                        b.ToolTip=string.IsNullOrEmpty(row.Path)?"查看详情与更换图标":row.Path+"\n点击查看详情与更换图标";
                        b.AddTo(body);Ui.Line().AddTo(body);
                    }
                    if(list.Count>8)
                    {
                        Ui.PageButton("上一页",()=>Present(page-1),page*8+8>=list.Count).AddTo(footer).IsEnabled=page>0;
                        Ui.Text((page+1)+" / "+((list.Count+7)/8),"Hint").Gap(0,0,6,6).AddTo(footer);
                        Ui.PageButton("下一页",()=>Present(page+1)).AddTo(footer).IsEnabled=page*8+8<list.Count;
                    }
                    if(missing.Count>0)
                        Ui.Btn("重试缺失项",()=>{
                            foreach(var item in missing)Icons.InvalidateOne(item.Id,false);
                            ShortcutArtwork.Refresh();
                            _=CheckArtwork(min.SelectedIndex,mode.SelectedIndex);
                        },"Flat").Gap(0,0,10).AddTo(footer);
                    Ui.Btn("关闭",HideDrawer,"Quiet").Gap(0,0,5).AddTo(footer);
                    if(Ui.Parent<ScrollViewer>(panel) is ScrollViewer scroller)scroller.ScrollToTop();
                }
            }
            catch(Exception ex)when(Discovery.Recoverable(ex)){
                if(PaneContent.Content==panel)status.Text="部分资源暂不可读，请稍后重试。";
            }
        }
    }
}
