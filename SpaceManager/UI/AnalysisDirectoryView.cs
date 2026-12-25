using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpaceManager
{
    // 每帧持有稳定的卷与对象身份。列表页码与焦点只属于该帧。
    internal sealed class NavFrame
    {
        internal string Volume="", Path="", Key="", Category="", Owner="", Label="", Query="", Focus="", Mode="folder";
        internal long? Bytes;
        internal int Page, Size;
        internal bool ByName;
        internal long Generation;
        internal NavFrame Copy()=>(NavFrame)MemberwiseClone();
        internal string Caption => Label!=""?Label:Path.Length<=3?Path:System.IO.Path.GetFileName(Path);
    }
    internal sealed class AnalysisRow
    {
        internal string Volume="", Name="", Path="", Key="", Category="", Owner="", Role="", Reason="", Related="", Mode="folder";
        internal long? Bytes, Logical;
        internal bool Directory, Blocked;
        internal string Token => Key+"|"+Path+"|"+Owner;
    }
    internal sealed class AnalysisPage
    {
        internal List<AnalysisRow> Items = new List<AnalysisRow>();
        internal int Total;
        internal string Note;
    }

    public partial class VolumeScreen
    {
        internal NavFrame Analysis {get; private set;}
        internal AnalysisPage VisiblePage {get;private set;}
        private readonly Stack<NavFrame> ancestors=new Stack<NavFrame>();
        private CancellationTokenSource readingDirectory;
        private int mapPage;
        private string mapFocus,savedDisk;
        private static FrameworkElement RowSymbol(bool directory)
        {
            var mark=new System.Windows.Shapes.Path{Data=Geometry.Parse(MapPaint.IconFor(directory?"文件夹":"文档")),
                Stretch=Stretch.Uniform,Stroke=Desk.Focus,StrokeThickness=1.5,Width=17,Height=17,
                StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center};
            return mark.Gap(0,0,0,11);
        }
        private int RowsPerPage=>Math.Max(3,(int)((Math.Max(350,ActualHeight)-224)/45));
        private void ResizeAnalysis()
        {
            if (Analysis==null || Searching && Analysis.Mode!="search" || Comparing || Analysis.Size==RowsPerPage) return;
            Analysis.Page=Analysis.Page*Math.Max(1,Analysis.Size)/RowsPerPage;
            RefreshAnalysis();
        }
        private void ShowPendingScan()
        {
            var panel=new StackPanel();
            Ui.Text("选择需要核对的磁盘。完成后可以逐层查看游戏、应用、项目和文件，下次打开时直接读取上次结果。").AddTo(panel);
            Ui.Explanation("扫描只在本机建立索引，不调用外部模型。可取消，先完成的磁盘会单独保留。浏览时按需读取预览和关联字段。","Hint").Gap(12).AddTo(panel);
            Ui.Btn("扫描全部磁盘",()=>{Host.HideDrawer();_ = Host.RefreshAll();},"Primary").Gap(16).AddTo(panel);
            if(!IsCombined)Ui.Btn("仅扫描当前磁盘",()=>{Host.HideDrawer();_ = Host.RefreshDisk(Drive);}).Gap().AddTo(panel);
            Host.ShowPanel("尚未建立文件索引",panel);
        }
        internal void Browse(NavFrame next)
        {
            if(Analysis!=null) ancestors.Push(Analysis);
            else
            {
                savedDisk=Selected;
                mapPage=Map.Lines?.Page??0;
                mapFocus=(Keyboard.FocusedElement as SpaceTile)?.Node.Key;
            }
            Analysis=next;
            ActivateFrame();
        }
        private void ActivateFrame()
        {
            StopObjectPage();
            bool search=Analysis.Mode=="search";
            SearchPanel.Visibility=Ui.Show(search);
            if(search && Find.Text!=Analysis.Query)Find.Text=Analysis.Query;
            delay.Stop();
            if(!IsCombined && Analysis.Volume!=Selected && Host.Data.Drive(Analysis.Volume)!=null)
            {
                Selected=Analysis.Volume;
                first=Math.Max(0,Host.Data.Volumes.FindIndex(x=>x.Id==Selected))/3*3;
                BuildTabs();
            }
            RefreshAnalysis();
        }
        private void CloseAnalysis()
        {
            readingDirectory?.Cancel();
            if(Analysis!=null && !string.IsNullOrEmpty(savedDisk) && savedDisk!=Selected && Host.Data.Drive(savedDisk)!=null)
            {
                Selected=savedDisk;
                first=Math.Max(0,Host.Data.Volumes.FindIndex(x=>x.Id==Selected))/3*3;
                BuildTabs();
            }
            Analysis=null;VisiblePage=null;ancestors.Clear();
            delay.Stop();SearchPanel.Visibility=Visibility.Collapsed;
            ReadingArea.Children.Clear();ReadingArea.Visibility=Visibility.Collapsed;
            Space.Visibility=Visibility.Visible;
        }
        private void PopAnalysis()
        {
            if(ancestors.Count>0) {Analysis=ancestors.Pop();ActivateFrame();return;}
            CloseAnalysis();Render(false);
            Map.Lines?.Move(mapPage-Map.Lines.Page);
            Map.Tiles.FirstOrDefault(t=>t.Node.Key==mapFocus)?.Focus();
        }
        private void TrailForAnalysis()
        {
            BackButton.Visibility=Visibility.Visible;Trail.Children.Clear();
            void Part(string text,Action click)
            {
                var b=Ui.Btn(text,click,click==null?"Quiet":"Link");
                b.Content=new TextBlock {Text=text,TextTrimming=TextTrimming.CharacterEllipsis};
                b.Padding=new Thickness(4,0,4,0);b.MinHeight=0;b.Height=24;b.MaxWidth=ActualWidth<960?130:214;
                b.ToolTip=text;b.Focusable=click!=null;b.IsHitTestVisible=click!=null;
                b.AddTo(Trail);
                if(click!=null)Ui.Text(" › ","Hint","Dim",15).AddTo(Trail);
            }
            Part(IsCombined?"全部磁盘 "+Host.Data.Drive(Analysis.Volume)?.Name:Drive?.Name??"磁盘",()=>{CloseAnalysis();Level="";tail=false;Render(false);});
            if(Level!="") Part(Kind.Display(Level),()=>{CloseAnalysis();tail=false;Render(false);});
            if(ancestors.Count>0 && Analysis.Mode!="search")
            {
                var chain=ancestors.Reverse().ToArray();
                if(chain.Length>1)
                    Part("…",()=>{
                        var menu=new ContextMenu();
                        foreach(var frame in chain.Take(chain.Length-1))
                        {
                            var mi=new MenuItem {Header=frame.Caption, ToolTip=frame.Path};
                            mi.Click+=(s,e)=>{while(ancestors.Count>0 && ancestors.Peek()!=frame)ancestors.Pop();PopAnalysis();};
                            menu.Items.Add(mi);
                        }
                        menu.IsOpen=true;
                    });
                Part(chain.Last().Caption,PopAnalysis);
            }
            Part(Analysis.Caption,null);
            UpdateUsage();
        }
        private async void RefreshAnalysis(bool quiet=false)
        {
            var frame=Analysis;
            if(frame==null || Searching && frame.Mode!="search" || Comparing)return;
            readingDirectory?.Cancel();
            var cts=readingDirectory=new CancellationTokenSource();
            Space.Visibility=Visibility.Collapsed;ReadingArea.Visibility=Visibility.Visible;
            UpdateGlass();
            if (!quiet)
            {
                VisiblePage=null;
                ReadingArea.Children.Clear();
                Ui.Text("正在读取…","Hint").AddTo(ReadingArea);
                TrailForAnalysis();
            }
            frame.Size=RowsPerPage;
            var disk=Host.Data.Drive(frame.Volume);
            var read=frame.Copy();
            var data=Host.Data;
            var prefs=frame.Mode=="search"?Host.Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI):null;
            try
            {
                var page=await Task.Run(()=>read.Mode=="search"?Host.Index.Search(read,data,prefs,cts.Token):
                    disk?.Generation>0?Host.Index.BrowsePage(read,disk,cts.Token):LoadPage(read,disk,cts.Token),cts.Token);
                if(cts.IsCancellationRequested || Analysis!=frame || Searching && frame.Mode!="search" || Comparing)return;
                frame.Key=read.Key;frame.Path=read.Path;frame.Mode=read.Mode;
                frame.Label=read.Label;frame.Owner=read.Owner;
                frame.Bytes=read.Bytes;frame.Generation=read.Generation;
                if(page.Total<=frame.Page*frame.Size && frame.Page>0)
                {
                    frame.Page=Math.Max(0,(page.Total-1)/frame.Size);
                    RefreshAnalysis(quiet);return;
                }
                if (quiet && VisiblePage != null && page.Total == VisiblePage.Total && page.Note == VisiblePage.Note &&
                    page.Items.Count == VisiblePage.Items.Count && page.Items.Zip(VisiblePage.Items, (x,y) =>
                        x.Token==y.Token && x.Bytes==y.Bytes && x.Role==y.Role && x.Name==y.Name && x.Reason==y.Reason).All(x=>x)) return;
                VisiblePage=page;
                TrailForAnalysis();
                PaintPage(frame,page,!quiet);
            }
            catch(OperationCanceledException){}
            catch(Exception ex)
            {
                if(cts.IsCancellationRequested || Analysis!=frame)return;
                if(ex is DirectoryNotFoundException && disk?.Supported==true)
                {
                    // 发布代切换或局部复核暂时缺少路径时，仍可核实的原目录不应被当作已移除。
                    bool present=false;
                    if(!string.IsNullOrEmpty(frame.Key) && Ntfs.IsDrivePath(frame.Path))
                    {
                        try
                        {
                            present=await Task.Run(()=>Ntfs.SafeParents(read.Path,out _) &&
                                Ntfs.VolumeAt(read.Path).Id==disk.Id && Ntfs.TryTag(read.Path)==read.Key,cts.Token);
                        }
                        catch(Exception failure) when(Discovery.Recoverable(failure) || failure is OperationCanceledException){}
                        if(cts.IsCancellationRequested || Analysis!=frame || readingDirectory!=cts)return;
                    }
                    if(present)
                    {
                        disk.NeedsCheck=true;disk.CheckNote="原目录仍在，索引待核对";
                        if(VisiblePage==null)
                        {
                            ReadingArea.Children.Clear();
                            Ui.Explanation("目录仍在原位置，索引尚未同步。按 F5 更新本盘后重试。").Gap(20).AddTo(ReadingArea);
                        }
                        UpdateStatus();return;
                    }
                    if (quiet)
                    {
                        disk.CheckNote = "目录已移除，已返回上级";
                        if (ancestors.Count > 0) { Analysis=ancestors.Pop(); RefreshAnalysis(true); }
                        else { CloseAnalysis(); Render(false); }
                    }
                    else { Host.Toast("该位置已移除，已返回上一级。"); PopAnalysis(); }
                    return;
                }
                if(quiet && VisiblePage!=null && disk!=null) { disk.CheckNote="部分位置待核对"; UpdateStatus(); return; }
                ReadingArea.Children.Clear();
                Ui.Text("暂时无法核对该位置。"+Info.ShortError(ex),"Body","Sub").Gap(20).AddTo(ReadingArea);
            }
            finally { if(readingDirectory==cts)readingDirectory=null; cts.Dispose(); }
        }
        private AnalysisPage LoadPage(NavFrame f,Volume disk,CancellationToken ct)
        {
            if(disk?.Supported!=true || !Info.CI.Equals(Ntfs.Root(f.Path),disk.Root) || Ntfs.VolumeAt(f.Path).Id!=f.Volume)
                throw new IOException("所在磁盘已离线或被替换。");
            if(!Ntfs.SafeParents(f.Path,out var why)) throw new IOException(why);
            var fact=Ntfs.Fact(f.Path);
            if(!string.IsNullOrEmpty(f.Key) && fact.TagKey!=f.Key)throw new IOException("此位置已被替换。");
            f.Key=fact.TagKey;
            var all=new List<AnalysisRow>();
            foreach(var item in Ntfs.Enumerate(f.Path))
            {
                ct.ThrowIfCancellationRequested();
                var row=new AnalysisRow {Volume=f.Volume,Path=item.Path,Name=Path.GetFileName(item.Path),Directory=item.Directory,
                    Logical=item.Directory?null:(long?)item.Length,Blocked=item.Indirect,Role=item.Indirect?"链接或占位":item.Directory?"目录":"文件"};
                if(!item.Indirect)
                {
                    try
                    {
                        var stat=Ntfs.Fact(item.Path);
                        row.Key=stat.TagKey;
                        if(!stat.Folder)row.Bytes=stat.Allocated;
                    }
                    catch(Exception) {row.Blocked=true;row.Role="无法核实";}
                }
                all.Add(row);
            }
            var sorted=f.ByName ? all.OrderBy(x=>x.Name,Info.CI) : all.OrderByDescending(x=>x.Directory).ThenByDescending(x=>x.Bytes).ThenBy(x=>x.Name,Info.CI);
            return new AnalysisPage{Total=all.Count, Note="目录全部内容 · 旧快照仅保存分类汇总"+(f.Bytes.HasValue?" · 该分类计入 "+Info.Bytes(f.Bytes):""),
                Items=sorted.Skip(f.Page*f.Size).Take(f.Size).ToList()};
        }
        internal void PaintPage(NavFrame f,AnalysisPage page,bool restoreFocus=true)
        {
            ReadingArea.Children.Clear();
            var layout=new DockPanel { Margin=new Thickness(4,4,4,0) };
            layout.AddTo(ReadingArea);
            var actions=Ui.Row(Ui.Btn(f.ByName?"名称排序":"占用排序",()=>{f.ByName=!f.ByName;f.Page=0;RefreshAnalysis();},"Quiet"));
            if(f.Owner!="" && !f.Owner.StartsWith("more:",StringComparison.Ordinal) && f.Generation>0)
                Ui.Btn("归属详情",()=>Host.ShowOwnership(f.Owner,f.Caption),"Quiet").Gap(0,0,5).AddTo(actions);
            if(f.Key!="" && f.Generation>0 && Host.Data.Drive(f.Volume)?.Supported==true)
                Ui.Btn("更正归属",()=>Host.EditOwnership(f.Volume,f.Key,f.Path),"Quiet").Gap(0,0,5).AddTo(actions);
            if(f.Mode!="registered" && f.Path!="" && Host.Data.Drive(f.Volume)?.Supported==true)
                {
                var organize=Ui.Btn("浏览完整目录",()=>OrganizeHere(f),"Flat").Gap(0,0,8).AddTo(actions);
                organize.Content=Ui.Row(RowSymbol(true),Ui.Text("浏览完整目录","Body","Ink",13));
            }
            var headline=Ui.Text(f.Caption+"  ·  "+page.Total.ToString("N0")+" 项","SectionTitle","Ink",18);
            headline.TextTrimming=TextTrimming.CharacterEllipsis;headline.TextWrapping=TextWrapping.NoWrap;
            var sub=Ui.Text(page.Note,"Hint","Sub",12);sub.TextTrimming=TextTrimming.CharacterEllipsis;sub.TextWrapping=TextWrapping.NoWrap;sub.ToolTip=page.Note;
            var heading=new StackPanel();headline.AddTo(heading);sub.Gap(2).AddTo(heading);
            var top=Ui.Pair(heading,actions).Gap(0,9);
            DockPanel.SetDock(top,Dock.Top);top.AddTo(layout);
            int pages=Math.Max(1,(page.Total+f.Size-1)/f.Size);
            var prev=Ui.PageButton("上一页",()=>PageOffset(-1),f.Page+1==pages);
            var next=Ui.PageButton("下一页",()=>PageOffset(1));
            prev.IsEnabled=f.Page>0;next.IsEnabled=f.Page+1<pages;
            var bottom=Ui.Row(prev,Ui.Text((f.Page+1)+" / "+pages,"Hint","Dim").Gap(0,0,10,10),next);
            bottom.HorizontalAlignment=HorizontalAlignment.Center;
            bottom.Visibility=Ui.Show(pages>1);
            DockPanel.SetDock(bottom,Dock.Bottom); bottom.AddTo(layout);
            var panel=new StackPanel();
            var card=Ui.Card(panel,4);card.VerticalAlignment=VerticalAlignment.Top;
            card.ClipToBounds=true;
            card.Background=Appearance.Raw(Desk.Dark?"#A91B1B20":"#BFFFFFFF");
            card.AddTo(layout);
            if(page.Total==0)Ui.Text(f.Mode=="search" && f.Query==""?"输入应用、项目、目录或文件名。":"此处暂无符合条件的项目。","Hint").Gap(24).AddTo(panel);
            Button focus=null;
            foreach(var row in page.Items)
            {
                var b=Ui.Btn(row.Name,()=>OpenRow(row),"Quiet");
                b.Height=43;b.HorizontalContentAlignment=HorizontalAlignment.Stretch;b.Padding=new Thickness(13,0,13,0);
                var name=Ui.Text(row.Name,"Body","Ink",14);
                name.TextWrapping=TextWrapping.NoWrap;name.TextTrimming=TextTrimming.CharacterEllipsis;
                var hint=Ui.Text(row.Role,"Hint","Sub",12);
                hint.TextTrimming=TextTrimming.CharacterEllipsis;hint.TextWrapping=TextWrapping.NoWrap;hint.Width=ActualWidth<1020?140:220;
                var size=Ui.Text(Desk.Amount(row.Bytes),"Body","Ink",13);
                size.Width=112;size.TextAlignment=TextAlignment.Right;
                var info=Ui.Row(hint);
                if(row.Bytes.HasValue && f.Bytes>0 && f.Mode!="search" && ActualWidth>960)
                {
                    double ratio=Math.Min(1,(double)row.Bytes.Value/f.Bytes.Value);
                    var bar=Ui.Meter(ratio,SpaceTile.CategoryPaint(row.Category),5);
                    bar.Width=Math.Min(152,ActualWidth*.098);bar.VerticalAlignment=VerticalAlignment.Center;
                    bar.Gap(0,0,0,15).AddTo(info);
                    var share=Ui.Text(Desk.Percent(row.Bytes,f.Bytes),"Hint","Dim",12);
                    share.Width=56;share.TextAlignment=TextAlignment.Right;share.AddTo(info);
                }
                size.AddTo(info);Ui.Text("  ›","Body","Dim",18).AddTo(info);
                var line=Ui.Pair(name,info);
                var marker=RowSymbol(row.Directory);
                var wrap=new DockPanel();marker.AddTo(wrap);line.AddTo(wrap);
                if(row.Mode=="app" || row.Mode=="places" && row.Category is Kind.Game or Kind.App)
                    Host.AttachArtwork(wrap,row.Owner,marker,22);
                b.Content=wrap;b.ToolTip=row.Path+"\n"+row.Reason;
                b.Tag=row;
                b.GotKeyboardFocus+=(s,e)=>f.Focus=row.Token;
                if((f.Generation>0 || f.Mode=="search") && row.Key!="" && !row.Blocked)
                {
                    var menu=new ContextMenu();
                    var ownership=new MenuItem{Header="查看归属与更正…"};
                    ownership.Click+=(s,e)=>Host.EditOwnership(row.Volume,row.Key,row.Path);
                    menu.Items.Add(ownership);
                    var related=new MenuItem{Header="查看关联…"};
                    related.Click+=(s,e)=>Host.OpenRowRelations(row);
                    menu.Items.Add(related);b.ContextMenu=menu;
                }
                if(!row.Blocked && row.Path!="" && row.Mode!="app" && row.Mode!="places")
                {
                    var menu=b.ContextMenu??new ContextMenu();b.ContextMenu=menu;
                    var ask=new MenuItem{Header="问 AI 这个"+(row.Directory?"文件夹":"文件")+"有什么用…"};
                    ask.Click+=(s,e)=>Host.AskAbout(row.Path,row.Directory,row.Logical??row.Bytes,row.Category,row.Role,row.Key);
                    menu.Items.Add(ask);
                    var locate=new MenuItem{Header="在文件整理中定位"};
                    locate.Click+=(s,e)=>Host.LocateInFolder(row.Path,row.Volume,row.Key);
                    menu.Items.Add(locate);
                }
                if(f.Mode!="registered" && (f.Generation>0 || f.Mode=="search"))ConnectRow(b,row);
                if(row.Mode is not ("app" or "places") && !row.Blocked)
                {
                    var details=Ui.Icon("\uE946","查看用途与影响",()=>Host.InspectLocation(row));
                    details.Width=36;details.Padding=new Thickness(1);details.Height=33;
                    Ui.Pair(b,details).AddTo(panel);
                }
                else b.AddTo(panel);
                if(row.Token==f.Focus)focus=b;
                if(row!=page.Items.Last())
                {
                    var lineRule=Ui.Line();lineRule.Height=1;lineRule.Margin=new Thickness(12,0,12,0);
                    lineRule.Background=Appearance.Raw(Desk.Dark?"#25FFFFFF":"#1424385D");lineRule.AddTo(panel);
                }
            }
            if(restoreFocus && focus!=null && Host.Current==PageId.Home && !Host.Shade.IsVisible)
                Dispatcher.BeginInvoke(new Action(()=>{if(focus.IsVisible)focus.Focus();}),DispatcherPriority.Loaded);
        }
        internal void PageOffset(int offset)
        {
            if(Analysis==null || VisiblePage==null)return;
            int target=Analysis.Page+offset;
            if(target<0 || target*Analysis.Size>=VisiblePage.Total)return;
            Analysis.Page=target;Analysis.Focus="";RefreshAnalysis();
        }
        internal void OrganizeHere(NavFrame f)
        {
            Host.Try(()=>
            {
                if(f==null || f.Key=="" || Ntfs.VolumeAt(f.Path).Id!=f.Volume || !Ntfs.SafeParents(f.Path,out _) || Ntfs.TryTag(f.Path)!=f.Key)
                    throw new IOException("目录身份已变化，请先刷新。");
                Host.OpenFiles(f.Path,true,f.Volume,scope:Kind.Display(f.Category),parentKey:f.Key);
            });
        }
        internal void OpenRow(AnalysisRow row)
        {
            if(Analysis==null)return;
            Analysis.Focus=row.Token;
            if(row.Blocked){Host.Toast("链接、云占位或受限位置仅展示边界，不继续读取。");return;}
            if(row.Mode=="app")
            {
                if(Host.Data.Get(row.Owner) is Installed app)Host.InspectApp(app);
                return;
            }
            if(row.Mode=="position")
            {
                Browse(new NavFrame{Volume=row.Volume,Label=row.Name,Owner=row.Owner,Category=row.Category,Path=row.Path,Bytes=row.Bytes});
                return;
            }
            if(row.Mode=="places")
            {
                Browse(new NavFrame{Volume=row.Volume,Label=row.Name,Owner=row.Owner,Category=row.Category,Mode="places",Bytes=row.Bytes});
                return;
            }
            if(row.Directory)
            {
                Browse(new NavFrame {Volume=row.Volume,Path=row.Path,Key=row.Key,Category=Analysis.Category,Owner=Analysis.Owner,Mode=row.Mode,Bytes=row.Bytes});
                return;
            }
            var panel=new StackPanel();
            Ui.Text(row.Name,"SectionTitle").AddTo(panel);
            Ui.PathText(row.Path).Gap().AddTo(panel);
            Ui.Text("实际占用   "+Info.Bytes(row.Bytes)+"     文件大小   "+Info.Bytes(row.Logical)).Gap(18).AddTo(panel);
            Ui.Text(Kind.Display(row.Category)+"  ·  "+row.Role,"Body","Sub").Gap().AddTo(panel);
            Ui.Text(row.Reason,"Hint").Gap().AddTo(panel);
            if(Host.Data.Drive(row.Volume)?.Generation>0)
            {
                Ui.Btn("归属、路径与更正",()=>Host.EditOwnership(row.Volume,row.Key,row.Path),"Primary").Gap(18).AddTo(panel);
                Ui.Btn("查看关联",()=>Host.OpenRowRelations(row),"Link").Gap(7).AddTo(panel);
                if(row.Owner!="")Ui.Btn("查看归属对象",()=>Host.ShowOwnership(row.Owner,row.Name),"Link").Gap(10).AddTo(panel);
            }
            if(!row.Blocked && !string.IsNullOrEmpty(row.Path))
            {
                Ui.Btn("在文件整理中定位",()=>Host.LocateInFolder(row.Path,row.Volume,row.Key),"Flat").Gap(12).AddTo(panel);
                Ui.Btn("问 AI 这个文件有什么用",()=>Host.AskAbout(row.Path,false,row.Logical??row.Bytes,row.Category,row.Role,row.Key),"Link").Gap(6).AddTo(panel);
            }
            Host.ShowPanel("文件详情",panel);
        }
    }
}
