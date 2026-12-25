using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private CancellationTokenSource sheetToken;
        private void StopSheet()
        {
            if(sheetToken!=null){sheetToken.Cancel();sheetToken.Dispose();sheetToken=null;}
        }
        private static FrameworkElement RatioCard(string label,double? ratio,long denominator,Brush color)
        {
            var body=new StackPanel();
            var val=Ui.Text(ratio.HasValue?Desk.Percent((long)Math.Round(ratio.Value*denominator),denominator):"待核实","SectionTitle","Ink",17);
            Ui.Pair(Ui.Text(label,"Body","Sub",13),val).AddTo(body);
            Ui.Meter(ratio??0,color,5).Gap(8,7).AddTo(body);
            Ui.Text("总计  "+(ratio.HasValue?Info.Bytes(denominator,2):"暂无完整读数"),"Hint","Dim",12).AddTo(body);
            return Ui.Card(body,13,"#F5F7FB");
        }
        private FrameworkElement TitleArt(SpaceLeaf leaf)
        {
            var panel=new Border{Width=66,Height=66,CornerRadius=new CornerRadius(13),Background=Ui.Color("Pale"),
                VerticalAlignment=VerticalAlignment.Center};
            var path=new System.Windows.Shapes.Path{Data=Geometry.Parse(SpaceTile.CategoryIcon(leaf.Category)),
                Width=31,Height=31,Stretch=Stretch.Uniform,Stroke=Desk.Focus,StrokeThickness=1.8,
                HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,StrokeLineJoin=PenLineJoin.Round};
            panel.Child=path;
            var owner=leaf.App?.OwnerId??(leaf.Source as StoragePart)?.Owner;
            bool software=leaf.Category is Kind.App or Kind.Game && !string.IsNullOrEmpty(owner);
            int revision=0;
            async void Fetch()
            {
                int mine=++revision;
                ImageSource art=null;
                if(software)art=await Icons.ForOwner(owner,Data);
                else if(leaf.Source is StoragePart part)art=await ContentPreview.Get(part.Poster??part.Entry,160);
                if(shuttingDown || mine!=revision)return;
                if(art==null){panel.Background=Ui.Color("Pale");panel.Child=path;return;}
                panel.Child=null;
                panel.Background=new ImageBrush(art){Stretch=leaf.Category is Kind.App or Kind.Game or Kind.Docs?
                    Stretch.Uniform:Stretch.UniformToFill};
            }
            Fetch();
            if(software)TrackArtwork(panel,owner,Fetch);
            return panel;
        }
        private void ObjectHeader(StackPanel panel,SpaceLeaf leaf,ObjectAccount account,string scope)
        {
            string region=scope==VolumeScreen.EveryDisk?"全部在线磁盘":Data.Drive(scope)?.Name??"所选磁盘";
            var name=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
            var title=Ui.Text(account.File?.Name??leaf.Name,"SectionTitle","Ink",21);
            title.TextTrimming=TextTrimming.None;title.TextWrapping=TextWrapping.Wrap;
            if(title.Text.Length>18)title.FontSize=17;
            title.ToolTip=title.Text;title.AddTo(name);
            string type=account.File?.Type??"";
            string note=Kind.Display(account.Category)+(type!=""?"   ·   "+type:"")+"   ·   "+region+
                (account.Files>0 && account.File==null?"   ·   "+account.Files.ToString("N0")+" 个文件":"");
            Ui.Text(note,"Hint","Sub",12.5).Gap(5).AddTo(name);
            var hero=new DockPanel();
            var art=TitleArt(leaf).Gap(0,0,0,15);
            DockPanel.SetDock(art,Dock.Left);hero.Children.Add(art);
            var numbers=new StackPanel{VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right};
            var amount=Ui.Text(Info.Bytes(account.Bytes,2),"SectionTitle","Ink",23).AddTo(numbers);
            amount.ToolTip=account.Bytes.ToString("N0")+" 字节";
            var label=Ui.Text(account.Partial?"上次计量":"实际占用","Hint","Dim",12).Gap(3).AddTo(numbers);
            label.HorizontalAlignment=HorizontalAlignment.Right;
            DockPanel.SetDock(numbers,Dock.Right);numbers.Gap(0,0,14).AddTo(hero);
            name.AddTo(hero);
            hero.Gap(2,16).AddTo(panel);
            var gauges=new Grid();
            gauges.ColumnDefinitions.Add(new ColumnDefinition());
            gauges.ColumnDefinitions.Add(new ColumnDefinition());
            RatioCard("占"+Kind.Display(account.Category),account.CategoryRatio,account.CategoryBytes,Ui.Color("Accent"))
                .Gap(0,0,0,6).AddTo(gauges);
            var used=RatioCard("占已用空间",account.UsedRatio,account.UsedBytes,Ui.Color("#6878D8")).Gap(0,0,6).AddTo(gauges);
            Grid.SetColumn(used,1);
            gauges.AddTo(panel);
            if(account.Partial)Ui.Explanation("部分位置尚待核对。数字按已读取的结果计算。","Hint","Dim",12).Gap(7).AddTo(panel);
        }
        private async void ShowUse(StackPanel panel,string owner,CancellationToken ct)
        {
            var label=Ui.Explanation("正在读取 Windows 前台记录…","Body","Sub",13).AddTo(panel);
            try
            {
                await LoadHistory();
                if(ct.IsCancellationRequested || shuttingDown)return;
                label.Text=History.Description(owner,GetPref(owner).Excluded);
                if(History.Find(owner)!=null)label.FontWeight=FontWeights.SemiBold;
                Ui.Explanation("Windows 累计前台时间可能包含空闲。跨盘使用同一条记录。","Hint","Dim",12).Gap(4).AddTo(panel);
            }
            catch(Exception){if(!ct.IsCancellationRequested)label.Text="暂无记录。当前无法读取 Windows 历史。";}
        }
        private static void BreakdownBar(StackPanel destination,IEnumerable<RelatedPlace> sources,long total)
        {
            var roles=sources.GroupBy(x=>string.IsNullOrWhiteSpace(x.Role)?"其他内容":x.Role)
                .Select(g=>(Name:g.Key,Bytes:g.Sum(x=>x.Bytes))).OrderByDescending(x=>x.Bytes).Where(x=>x.Bytes>0).ToList();
            if(roles.Count==0 || total<=0)return;
            var bar=new Grid{Height=9,ClipToBounds=true};
            bar.SizeChanged+=(s,e)=>bar.Clip=new RectangleGeometry(new Rect(bar.RenderSize),4,4);
            var labels=new WrapPanel();
            var palette=new[]{"#386BCE","#119788","#D89239","#9866C8","#BB5674","#537882","#73859D"};
            if(roles.Count>7)
            {
                long rest=roles.Skip(6).Sum(x=>x.Bytes);
                roles=roles.Take(6).ToList();roles.Add(("其他内容",rest));
            }
            foreach(var r in roles)
            {
                int i=bar.ColumnDefinitions.Count;
                var color=Ui.Color(palette[i]);
                bar.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(r.Bytes/(double)total,GridUnitType.Star)});
                var block=new Border{Background=color,Margin=new Thickness(i==0?0:1,0,0,0),
                    ToolTip=r.Name+"  "+Info.Bytes(r.Bytes,2)+"  ·  "+Desk.Percent(r.Bytes,total)};
                Grid.SetColumn(block,i);block.AddTo(bar);
                var dot=new Border{Width=8,Height=8,Background=color,CornerRadius=new CornerRadius(4)};
                var description=Ui.Text(r.Name+"  "+Info.Bytes(r.Bytes,2),"Body","Sub",12.5);
                Ui.Row(dot.Gap(0,0,0,6),description).Gap(7,0,0,18).AddTo(labels);
            }
            bar.Gap(3,1).AddTo(destination);labels.AddTo(destination);
        }
        private static RelatedPlace PlaceFrom(ObjectAccount.Piece piece)=>new RelatedPlace{
            Volume=piece.Disk.Id,Owner=piece.Part.Owner,Title=piece.Part.Title,Category=piece.Part.Kind,Role=piece.Part.Role,
            Path=piece.Part.Path,Evidence=piece.Part.Reason,Bytes=piece.Part.Bytes,Files=piece.Part.Files};
        private void PlaceLines(StackPanel panel,IEnumerable<RelatedPlace> positions,bool external,ObjectAccount account)
        {
            var rows=positions.GroupBy(x=>(x.Volume,x.Path)).OrderByDescending(g=>g.Sum(x=>x.Bytes)).ToList();
            if(rows.Count==0)return;
            Ui.Section(external?"其他磁盘 · 未计入当前范围":"所在位置").AddTo(panel);
            int visible=0;
            var more=Ui.Btn("展开更多位置",null,"Link");
            void Add()
            {
                panel.Children.Remove(more);
                foreach(var g in rows.Skip(visible).Take(6))
                {
                    var first=g.First();var disk=Data.Drive(first.Volume);
                    var total=g.Sum(x=>x.Bytes);
                    string label=string.IsNullOrWhiteSpace(first.Path)?"多个位置，见归属详情":first.Path;
                    var description=Ui.Text(label,"Body","Ink",13.5);
                    description.TextTrimming=TextTrimming.CharacterEllipsis;
                    description.TextWrapping=TextWrapping.NoWrap;
                    description.ToolTip=label+"\n"+first.Evidence;
                    var right=Ui.Text(Info.Bytes(total,2),"Body","Ink",13);
                    right.VerticalAlignment=VerticalAlignment.Center;
                    var badge=Ui.Badge(disk==null?"历史":disk.Name+(disk.Online?"":" 离线"),"Accent","Pale").Gap(0,0,0,10);
                    var line=new DockPanel();
                    DockPanel.SetDock(badge,Dock.Left);badge.AddTo(line);
                    var access=new Button{Style=Ui.Style("Quiet"),Padding=new Thickness(0,2,0,2),
                        HorizontalContentAlignment=HorizontalAlignment.Stretch,Content=description,
                        ToolTip=label+"\n"+(account.File!=null?"在文件整理中定位":"在文件地图中查看")};
                    access.IsEnabled=disk?.Online==true && disk.IndexError==null && Ntfs.IsDrivePath(first.Path);
                    AutomationProperties.SetName(access,"查看位置 "+label);
                    access.Click+=(s,e)=>{
                        if(account.File!=null)LocateInFolder(account.File.Path,account.File.Volume,account.File.Key);
                        else BrowsePlace(first);
                    };
                    access.AddTo(line);
                    Ui.Pair(line,right.Gap(0,0,12)).Gap(3).AddTo(panel);
                    visible++;
                }
                if(visible<rows.Count)
                {
                    more.Content="再看 "+Math.Min(6,rows.Count-visible)+" 处位置";
                    more.AddTo(panel);
                }
            }
            more.Click+=(s,e)=>Add();
            Add();
        }

        internal async void ShowObject(SpaceLeaf leaf,string scope)
        {
            if(leaf==null || !Kind.Paged(leaf.Category))return;
            var snapshot=Data;
            var summary=ObjectAccount.Read(snapshot,scope,leaf);
            if(summary.CategoryBytes==0 && Home.Surface.Map.Group?.Name==leaf.Category)
                summary.CategoryBytes=Home.Surface.Map.Group.Bytes??0;
            var body=new StackPanel();
            ObjectHeader(body,leaf,summary,scope);
            if(leaf.Category==Kind.System)
            {
                Ui.Section(leaf.Source is VolumeReserve?"Windows 预留空间":"Windows 系统文件").AddTo(body);
                if(leaf.Source is VolumeReserve reserve)
                {
                    Ui.Explanation("Windows 为系统维护和更新预留的容量。它已包含在系统方块中，没有对应的文件夹。").Gap(6).AddTo(body);
                    if(reserve.Storage>0)
                    {
                        AmountLine(body,"其中，卷存储保留",reserve.Storage);
                        Ui.Explanation("这一项已包含在上面的预留空间中。","Hint").Gap(4).AddTo(body);
                    }
                }
                else if(leaf.Source is StoragePart item)
                {
                    Ui.Explanation(string.Join(" · ",new[]{item.Role,item.Reason}.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct())).Gap(5).AddTo(body);
                    if(Ntfs.IsDrivePath(item.Path))Ui.PathText(item.Path).Gap(9).AddTo(body);
                }
                Ui.Explanation("这里只展示已核实的占用。只读核对补充的受限文件线索保留在“其他已用”中。").Gap(12).AddTo(body);
                var origin=leaf.Source is VolumeReserve rr?rr.VolumeId:string.IsNullOrEmpty(leaf.Origin)?scope:leaf.Origin;
                var disk=Data.Drive(origin);
                if(disk!=null)Ui.Text("所在磁盘  "+disk.Name+"  "+Desk.Label(disk),"Hint").Gap(8).AddTo(body);
                ShowPanel("Windows 系统 · 只读",body,Ui.Btn("返回地图",HideDrawer,"Primary"),575,"sheet:system");
                return;
            }
            var components=new StackPanel().AddTo(body);
            var places=new StackPanel().AddTo(body);
            var organization=new StackPanel().AddTo(body);
            var footer=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right};
            var part=leaf.Source as StoragePart;
            var file=summary.File;
            var primary=summary.Pieces.FirstOrDefault(p=>p.InScope);
            if(file!=null)
            {
                var parent=Ui.Btn("所在目录",()=>{
                    HideDrawer();
                    Home.Surface.Browse(new NavFrame{Volume=file.Volume,Path=Path.GetDirectoryName(file.Path),
                        Category=file.Kind,Label=Path.GetFileName(Path.GetDirectoryName(file.Path))});
                },"Quiet").Gap(0,0,0,8).AddTo(footer);
                parent.IsEnabled=!file.Offline;
                var edits=Ui.Btn("核对归属",()=>EditOwnership(file.Volume,file.Key,file.Path),"Quiet").Gap(0,0,0,10).AddTo(footer);
                edits.IsEnabled=!file.Offline;
                Ui.Btn("在文件整理中定位",()=>LocateInFolder(file.Path,file.Volume,file.Key),"Primary")
                    .AddTo(footer).IsEnabled=!file.Offline;
            }
            else
            {
                if(PlatformTransfer.Provider(leaf.App?.App)!="")
                    Ui.Btn("官方搬家",()=>PlatformOptions(leaf.App.App),"Flat").Gap(0,0,0,8).AddTo(footer);
                if(leaf.App!=null)Ui.Btn("应用管理",()=>InspectApp(leaf.App.App),"Quiet").Gap(0,0,0,8).AddTo(footer);
                if(!string.IsNullOrEmpty(summary.Owner) && Index.Exists)
                    Ui.Btn("归属详情",()=>ShowOwnership(summary.Owner,summary.Name),"Quiet").Gap(0,0,0,8).AddTo(footer);
                if(primary!=null || part!=null && Ntfs.IsDrivePath(part.Path))
                {
                    var open=Ui.Btn("查看目录",()=>{
                        if(primary!=null)BrowsePlace(PlaceFrom(primary));
                        else
                        {
                            HideDrawer();
                            Home.Surface.Browse(new NavFrame{Volume=string.IsNullOrEmpty(leaf.Origin)?scope:leaf.Origin,Path=part.Path,
                                Label=part.Title,Category=part.Kind,Owner=part.Owner,Bytes=part.Bytes});
                        }
                    },"Primary").AddTo(footer);
                    open.IsEnabled=primary==null || primary.Disk.Online && primary.Disk.IndexError==null;
                }
            }
            if(footer.Children.Count==0)Ui.Btn("返回地图",HideDrawer,"Primary").AddTo(footer);
            ShowPanel("空间详情",body,footer,655,"sheet:object");
            var token=sheetToken.Token;
            if(summary.Category is Kind.App or Kind.Game)
            {
                Ui.Section("使用记录").AddTo(body);
                ShowUse(body,summary.Owner,token);
            }
            if(file!=null)
            {
                Ui.Section("文件信息").AddTo(components);
                Ui.Explanation((file.Type==""?"未提供扩展名":file.Type+" 文件")+"    ·    逻辑大小  "+
                    Info.Bytes(file.Logical,2)+"    ·    "+file.Reason,"Body","Sub",13).AddTo(components);
            }
            else Ui.Section("占用构成").AddTo(components);
            List<RelatedPlace> list=summary.Pieces.Select(PlaceFrom).ToList();
            if(file==null && !string.IsNullOrEmpty(summary.Owner) && Index.Exists)
            {
                try
                {
                    var positions=await Task.Run(()=>Index.Connections(summary.Owner),token);
                    if(token.IsCancellationRequested)return;
                    list=summary.Pieces.SelectMany(piece=>{
                        var actual=positions.Where(r=>r.Volume==piece.Disk.Id && r.Category==piece.Part.Kind && r.Owner==summary.Owner).ToArray();
                        return actual.Length>0 && actual.Sum(x=>x.Bytes)==piece.Part.Bytes?actual:new[]{PlaceFrom(piece)};
                    }).ToList();
                }
                catch(Exception){if(token.IsCancellationRequested)return;}
            }
            var included=new HashSet<string>(summary.Pieces.Where(x=>x.InScope).Select(x=>x.Disk.Id),Info.CI);
            var current=list.Where(x=>included.Contains(x.Volume)).ToArray();
            if(file==null)
            {
                if(current.Length>0)BreakdownBar(components,current,summary.Bytes);
                else Ui.Explanation("只有历史汇总。重新核对本盘后可查看构成。").AddTo(components);
            }
            PlaceLines(places,current,false,summary);
            PlaceLines(places,list.Where(x=>!included.Contains(x.Volume)),true,summary);
            if(summary.Category is Kind.System or Kind.Shared)
                Ui.Explanation("这部分只供核对占用和位置。系统组件或共享文件不支持从这里直接搬家。").Gap(8).AddTo(organization);
            else AddOrganization(organization,footer,summary,leaf,scope,list,token);
        }

        partial void AddOrganization(StackPanel panel,WrapPanel footer,ObjectAccount summary,SpaceLeaf leaf,
            string scope,List<RelatedPlace> positions,CancellationToken token);
    }
}
