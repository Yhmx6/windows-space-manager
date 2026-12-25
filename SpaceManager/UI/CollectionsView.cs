using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SpaceManager
{
    internal static class LibraryUi
    {
        internal static TextBlock Trimmed(string text,double size=14,string role="Ink",bool strong=false)
        {
            var t=Ui.Text(text,"Body",role,size);
            t.TextWrapping=TextWrapping.NoWrap;t.TextTrimming=TextTrimming.CharacterEllipsis;
            t.VerticalAlignment=VerticalAlignment.Center;t.ToolTip=text;
            if(strong)t.FontWeight=FontWeights.SemiBold;
            return t;
        }
        internal static Grid Search(TextBox box,string label)
        {
            var view=new Grid();
            box.Padding=new Thickness(33,6,32,6);
            box.AddTo(view);
            var icon=Ui.Glyph("\uE721",14,"Dim");
            icon.IsHitTestVisible=false;icon.VerticalAlignment=VerticalAlignment.Center;icon.HorizontalAlignment=HorizontalAlignment.Left;
            icon.Gap(0,0,11).AddTo(view);
            var placeholder=Trimmed(label,13,"Dim");
            placeholder.IsHitTestVisible=false;placeholder.Gap(0,0,34,6).AddTo(view);
            var clear=Ui.Icon("\uE711","清空搜索",()=>{box.Clear();box.Focus();});
            clear.Width=29;clear.MinHeight=25;clear.Height=28;clear.Padding=new Thickness(0);
            clear.HorizontalAlignment=HorizontalAlignment.Right;
            clear.Gap(0,0,0,3).AddTo(view);
            void Update()
            {
                placeholder.Visibility=Ui.Show(box.Text.Length==0);
                clear.Visibility=Ui.Show(box.Text.Length!=0);
            }
            box.TextChanged+=(s,e)=>Update();Update();
            return view;
        }
        internal static ScrollViewer Scroll(UIElement child)=>new ScrollViewer{Content=child,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
            CanContentScroll=false,PanningMode=PanningMode.VerticalOnly};
        internal static Border Symbol(string type,string key,double side=40,CatalogEntry item=null)
        {
            bool folder=item?.Folder==true || type=="文件夹";
            string identity=item?.Type switch{
                "WAV" or "MP3" or "M4A" or "OGG" or "AIF" or "FLAC" or "AAC"=>"音频",
                "JPEG" or "PNG" or "JPG" or "TIFF" or "DNG" or "BMP" or "HEIC" or "WEBP"=>"图像",
                "AVI" or "M4V" or "MOV" or "MP4" or "MTS" or "MKV" or "WMV"=>"视频",
                "TXT" or "MD" or "PDF" or "DOCX" or "DOC"=>"文档",_=>null};
            string spec=type=="合集"?
                "M3,6 Q3,4 5,4 H10 L13,7 H19 Q21,7 21,9 V17 Q21,20 18,20 H6 Q3,20 3,17 Z M8,12 H16 M8,16 H13":
                folder?MapPaint.IconFor("文件夹"):identity!=null?MapPaint.IconFor(identity):SpaceTile.CategoryIcon(type);
            var tone=folder?Ui.Color("#A7680E"):type=="合集"?Icons.Paint(key,true):identity!=null?MapPaint.Tone(identity):SpaceTile.CategoryPaint(type);
            var icon=new System.Windows.Shapes.Path{Data=Geometry.Parse(spec),Width=side*.52,Height=side*.52,
                Stretch=Stretch.Uniform,Stroke=tone,StrokeThickness=1.7,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
            var tile=new Border{CornerRadius=new CornerRadius(side*.24),Width=side,Height=side,Child=icon,
                Background=folder?Ui.Color("#FFF1D7"):type=="合集"?Icons.Paint(key):Ui.Color("Pale"),
                VerticalAlignment=VerticalAlignment.Center};
            if(item!=null && (!folder || item.Poster!=null))
            {
                tile.Loaded+=async (s,e)=>{
                    var preview=await ContentPreview.Get(item.Poster??item,160);
                    if(preview==null || !tile.IsLoaded)return;
                    tile.Child=null;tile.Background=new ImageBrush(preview){Stretch=Stretch.UniformToFill};
                };
            }
            return tile;
        }
        internal static FrameworkElement Blank(string title,string body,Button action=null)
        {
            var block=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center,
                MaxWidth=400,Margin=new Thickness(12)};
            Symbol("合集","我的资料",54).AddTo(block);
            Ui.Text(title,"SectionTitle","Ink",18).Gap(14,7).AddTo(block).TextAlignment=TextAlignment.Center;
            Ui.Explanation(body,"Hint","Dim",13).AddTo(block).TextAlignment=TextAlignment.Center;
            if(action!=null){action.HorizontalAlignment=HorizontalAlignment.Center;action.Gap(18).AddTo(block);}
            return block;
        }
        internal static Button Compact(string label,Action method,string style="Quiet")
        {
            var b=Ui.Btn(label,method,style);
            b.Padding=new Thickness(10,5,10,5);b.MinHeight=30;b.VerticalAlignment=VerticalAlignment.Center;
            return b;
        }
        internal static bool Match(string value,string term)=>string.IsNullOrEmpty(term) ||
            value?.IndexOf(term,StringComparison.CurrentCultureIgnoreCase)>=0;
        internal static Border Bordered(UIElement inner,int inset=16)=>new Border{Background=Ui.Color("Paper"),
            BorderBrush=Ui.Color("Edge"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(13),
            Padding=new Thickness(inset),Child=inner};
    }

    internal sealed partial class CollectionsView:UserControl,ISpaceView
    {
        private readonly MainWindow host;
        private readonly TextBox filter=Ui.Edit("","搜索合集");
        private readonly TextBox find=Ui.Edit("","搜索合集成员的名称或路径");
        private readonly StackPanel shelves=new StackPanel();
        private readonly Dictionary<string,CatalogEntry> chosenItems=new Dictionary<string,CatalogEntry>(Info.CI);
        private FrameworkElement selectionBar;
        private TextBlock choosing;
        private readonly DockPanel detail=new DockPanel();
        private readonly Grid content=new Grid();
        private readonly TextBlock summary=LibraryUi.Trimmed("",13,"Dim");
        private TextBlock count;
        private readonly Grid memberSearch;
        private readonly Button create;
        private readonly ColumnDefinition left=new ColumnDefinition();
        private readonly ScrollViewer shelfScroll;
        private List<CollectionInfo> list=new List<CollectionInfo>();
        private List<CollectionMember> members=new List<CollectionMember>();
        private CancellationTokenSource loading;
        private string active;
        private int offset;
        private const int CountPerPage=36;
        internal CollectionInfo Selected=>list.FirstOrDefault(x=>x.Id==active);
        internal List<CollectionMember> VisibleMembers=>members;
        internal bool Loading=>loading!=null;
        internal CollectionsView(MainWindow main)
        {
            host=main;
            memberSearch=LibraryUi.Search(find,"查找成员名称或路径");
            var root=new DockPanel();Content=root;
            var title=new StackPanel();
            Ui.Text("合集","PageTitle").AddTo(title);
            summary.Gap(4).AddTo(title);
            create=Ui.Btn("新建合集",()=>host.NameShelf(null,Activate),"Primary","\uE710");
            create.VerticalAlignment=VerticalAlignment.Center;
            var header=Ui.Pair(title,create).Gap(0,17).AddTo(root);
            DockPanel.SetDock(header,Dock.Top);
            var body=new Grid().AddTo(root);
            body.ColumnDefinitions.Add(left);
            body.ColumnDefinitions.Add(new ColumnDefinition());
            var side=new DockPanel();
            var search=LibraryUi.Search(filter,"搜索合集").Gap(0,10).AddTo(side);
            DockPanel.SetDock(search,Dock.Top);
            shelfScroll=LibraryUi.Scroll(shelves).AddTo(side);
            LibraryUi.Bordered(side,12).Gap(0,0,0,14).AddTo(body);
            Grid.SetColumn(LibraryUi.Bordered(detail,17).AddTo(body),1);
            SizeChanged+=(s,e)=>left.Width=new GridLength(ActualWidth<805?198:ActualWidth<1050?230:270);
            filter.TextChanged+=(s,e)=>ShowShelfList();
            find.TextChanged+=(s,e)=>{offset=0;Fill();};
            Unloaded+=(s,e)=>{if(host.Current!=PageId.Collections || !IsLoaded)Stop();};
            Loaded+=(s,e)=>{if(Selected?.Count>0 && members.Count==0 && !Loading)ShowSelection();};
        }
        public void FocusSearch(){var box=Selected==null?filter:find;box.Focus();box.SelectAll();}
        public void Tick(){}
        private void Stop(){loading?.Cancel();loading=null;}
        internal void Activate(string id)
        {
            active=id;host.Db.Set("selectedCollection",id??"");offset=0;filter.Clear();find.Clear();Reload();
        }
        public void Reload()
        {
            if(host.Current!=PageId.Collections)return;
            Stop();
            list=host.Db.Collections();
            active??=host.Db.Get("selectedCollection");
            if(Selected==null)active=list.FirstOrDefault()?.Id;
            summary.Text=list.Count+" 个合集   ·   跨盘访问原件，不复制文件";
            ShowShelfList();ShowSelection();
        }
        private void ShowShelfList()
        {
            shelves.Children.Clear();
            string term=filter.Text.Trim();
            foreach(var c in list.Where(x=>LibraryUi.Match(x.Name,term)))
            {
                var row=new DockPanel();
                LibraryUi.Symbol("合集",c.Id,34).Gap(0,0,0,10).AddTo(row);
                var description=new StackPanel();
                LibraryUi.Trimmed(c.Name,14,"Ink",true).AddTo(description);
                LibraryUi.Trimmed(c.Count==0?"空合集":c.Count+" 项   ·   "+c.Volumes+" 块磁盘",12,"Dim")
                    .Gap(2).AddTo(description);
                description.AddTo(row);
                var b=Ui.Btn(c.Name,()=>{
                    if(active==c.Id)return;
                    active=c.Id;host.Db.Set("selectedCollection",active);offset=0;
                    find.Clear();ShowShelfList();ShowSelection();
                },"Quiet");
                b.Tag=c;b.ToolTip=c.Name;b.Content=row;b.Padding=new Thickness(9,10,8,10);
                b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                if(c.Id==active){b.Background=Ui.Color("Mint");b.BorderBrush=Ui.Color("#A7CEC9");}
                b.Gap(0,4).AddTo(shelves);
            }
            if(shelves.Children.Count==0)Ui.Explanation(term==""?"还没有合集":"没有匹配的合集").Gap(10,0,5).AddTo(shelves);
        }
        private async void ShowSelection()
        {
            Stop();detail.Children.Clear();content.Children.Clear();members.Clear();
            chosenItems.Clear();selectionBar=null;
            var chosen=Selected;
            if(chosen==null)
            {
                LibraryUi.Blank("把不同盘的资料放在一起","先建一个空合集，再从文件地图或搜索添加文件和目录。原件保留在各自的位置。",
                    Ui.Btn("创建第一个合集",()=>host.NameShelf(null,Activate),"Primary")).AddTo(detail);return;
            }
            var heading=new StackPanel();
            LibraryUi.Trimmed(chosen.Name,20,"Ink",true).AddTo(heading);
            count=LibraryUi.Trimmed("",12.5,"Dim");
            count.Text=chosen.Count==0?"空合集":chosen.Count+" 项   ·   正在核对位置";
            count.Gap(3).AddTo(heading);
            var actions=Ui.Row(LibraryUi.Compact("改名",()=>host.NameShelf(chosen,Activate)),
                LibraryUi.Compact("解散",()=>Dissolve(chosen)).Gap(0,0,2,9),
                Ui.Btn("添加",()=>Add(chosen),"Primary","\uE710"));
            var header=Ui.Pair(heading,actions).Gap(0,13).AddTo(detail);DockPanel.SetDock(header,Dock.Top);
            var fields=memberSearch.Gap(0,10).AddTo(detail);DockPanel.SetDock(fields,Dock.Top);
            choosing=LibraryUi.Trimmed("已选 0 项",13,"Ink",true);
            var commands=Ui.Row(LibraryUi.Compact("取消选择",()=>{chosenItems.Clear();Fill();UpdateSelectionBar();}),
                LibraryUi.Compact("复制到…",()=>host.MoveSelection(chosenItems.Values.ToArray(),WorkType.Copy),"Flat").Gap(0,0,6),
                LibraryUi.Compact("移动到…",()=>host.MoveSelection(chosenItems.Values.ToArray(),WorkType.Move),"Primary").Gap(0,0,6));
            selectionBar=Ui.Card(Ui.Pair(choosing,commands),8,"Mint").Gap(7).AddTo(detail);
            DockPanel.SetDock(selectionBar,Dock.Bottom);UpdateSelectionBar();
            content.AddTo(detail);
            if(chosen.Count==0){Fill();return;}
            using var source=loading=new CancellationTokenSource();
            var data=host.Data;
            try
            {
                LibraryUi.Trimmed("正在核对本机位置…",13,"Dim").AddTo(content);
                var next=await Task.Run(()=>{
                    var result=host.Db.Members(chosen.Id);
                    host.Index.ResolveMembers(data,result,source.Token);
                    source.Token.ThrowIfCancellationRequested();
                    host.Db.RememberLocations(result);
                    return result;
                },source.Token);
                if(loading!=source || host.Current!=PageId.Collections || active!=chosen.Id)return;
                loading=null;BindMembers(next);
            }
            catch(OperationCanceledException){}
            catch(Exception e)
            {
                if(source!=loading)return;
                count.Text="位置待核对";content.Children.Clear();
                LibraryUi.Blank("无法核对成员",Info.ShortError(e),Ui.Btn("重试",Reload)).AddTo(content);
            }
            finally{if(loading==source)loading=null;}
        }
        internal void BindMembers(List<CollectionMember> rows)
        {
            members=rows;
            Fill();
        }
        private void Add(CollectionInfo target)=>host.PickMembers(target,Reload);
        private void Dissolve(CollectionInfo target)
        {
            host.ConfirmLibrary("解散合集","解散“"+target.Name+"”并移出其中的 "+target.Count+
                " 项。原文件、其他合集和磁盘统计均保持不变。","解散合集",()=>{
                host.Db.Dissolve(target.Id);Activate(null);
            });
        }
        private void Fill()
        {
            if(loading!=null || Selected==null)return;
            content.Children.Clear();
            if(members.Count==0)
            {
                count.Text="空合集";
                LibraryUi.Blank("这个合集还是空的","从文件地图挑选内容，或按名称和路径跨盘搜索。",
                    Ui.Btn("添加成员",()=>Add(Selected),"Flat")).AddTo(content);
                return;
            }
            var term=find.Text.Trim();
            var visible=members.Where(m=>LibraryUi.Match(m.Location,term)||LibraryUi.Match(m.LastPath,term)).ToList();
            int drives=members.Select(x=>x.Volume).Distinct(Info.CI).Count(),issues=members.Count(x=>!x.Ready);
            count.Text=members.Count+" 项   ·   "+drives+" 块磁盘"+(issues>0?"   ·   "+issues+" 项待核对":"");
            if(visible.Count==0){LibraryUi.Blank("没有匹配的成员","换一个文件名或路径试试。").AddTo(content);return;}
            offset=Math.Max(0,Math.Min(offset,(visible.Count-1)/CountPerPage*CountPerPage));
            var listView=new DockPanel().AddTo(content);
            if(visible.Count>CountPerPage)
            {
                var prev=Ui.PageButton("上一页",()=>{offset-=CountPerPage;Fill();},offset+CountPerPage>=visible.Count);
                var next=Ui.PageButton("下一页",()=>{offset+=CountPerPage;Fill();});
                prev.IsEnabled=offset>0;next.IsEnabled=offset+CountPerPage<visible.Count;
                var bar=Ui.Pair(LibraryUi.Trimmed((offset+1)+"–"+Math.Min(visible.Count,offset+CountPerPage)+" / "+visible.Count,12,"Dim"),
                    Ui.Row(prev,next.Gap(0,0,8))).Gap(7).AddTo(listView);
                DockPanel.SetDock(bar,Dock.Bottom);
            }
            var rows=new StackPanel();
            foreach(var m in visible.Skip(offset).Take(CountPerPage))MemberRow(m).AddTo(rows);
            LibraryUi.Scroll(rows).AddTo(listView);
        }
        private void UpdateSelectionBar()
        {
            if(selectionBar==null)return;
            selectionBar.Visibility=Ui.Show(chosenItems.Count>0);
            choosing.Text="已选 "+chosenItems.Count+" 项";choosing.ToolTip="仅处理本次勾选的成员。";
        }
        private FrameworkElement MemberRow(CollectionMember member)
        {
            var line=new DockPanel();
            var file=member.Entry;
            var check=new CheckBox{IsChecked=chosenItems.ContainsKey(member.Identity),VerticalAlignment=VerticalAlignment.Center,
                IsEnabled=member.Ready,Width=20,ToolTip=member.Ready?"选择此成员进行复制或移动":"位置尚未核实",Tag=member};
            AutomationProperties.SetName(check,"选择成员 "+member.Name);
            check.Click+=(s,e)=>{
                if(!member.Ready)return;
                if(check.IsChecked==true)chosenItems[member.Identity]=file;else chosenItems.Remove(member.Identity);
                UpdateSelectionBar();
            };
            check.Gap(0,0,0,6).AddTo(line);
            var mark=LibraryUi.Symbol(member.Folder?"文件夹":member.Kind,member.Key,39,file);
            mark.Gap(0,0,0,11).AddTo(line);
            var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            if(member.Ready)
            {
                var space=LibraryUi.Trimmed(Info.Bytes(file.Bytes),12.5,"Sub");
                space.ToolTip=member.Folder?"目录主账合计":"文件实际占用";
                space.Gap(0,0,7,10).AddTo(actions);
            }
            var locate=LibraryUi.Compact("定位",()=>host.LocateInFolder(file.Path,file.Volume,file.Key),"Link");
            AutomationProperties.SetName(locate,"打开实际位置");locate.ToolTip="在文件整理中定位";
            locate.IsEnabled=member.Ready;
            locate.Tag=member;
            locate.Padding=new Thickness(9,5,9,5);locate.AddTo(actions);
            ExtraMemberActions(member,actions);
            var remove=LibraryUi.Compact("移出",()=>{
                host.ConfirmLibrary("移出成员","从“"+Selected.Name+"”中移出“"+member.Name+"”。文件仍在原位置，其他合集不受影响。","移出",()=>{
                    host.Db.RemoveMembers(member.CollectionId,new[]{member});Reload();
                });
            });
            AutomationProperties.SetName(remove,"从合集移出");remove.ToolTip="只从当前合集移出";
            remove.Padding=new Thickness(9,5,9,5);remove.AddTo(actions);
            DockPanel.SetDock(actions,Dock.Right);actions.AddTo(line);
            var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            LibraryUi.Trimmed(member.Name,14,"Ink",true).AddTo(text);
            var sub=new DockPanel();
            if(member.State!=MemberState.Present)
                LibraryUi.Trimmed(member.Explanation,12,member.Ready?"Green":"Red").Gap(0,0,6,8).AddTo(sub);
            var path=LibraryUi.Trimmed(member.Location,12,"Dim");
            path.ToolTip=member.State==MemberState.Moved?"上次位置  "+member.LastPath+"\n现在  "+member.Location:member.Location;
            path.AddTo(sub);sub.Gap(4).AddTo(text);
            text.AddTo(line);
            return new Border{Padding=new Thickness(2,10,4,10),Child=line,BorderThickness=new Thickness(0,0,0,1),
                BorderBrush=Ui.Color("Edge"),Tag=member};
        }
        partial void ExtraMemberActions(CollectionMember member,Panel actions);
    }
}
