using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private CancellationTokenSource picker;
        internal void NameShelf(CollectionInfo original,Action<string> created)
        {
            var body=new StackPanel();
            var input=Ui.Edit(original?.Name??"","合集名称");
            input.MaxLength=80;
            Ui.Text("合集名称","SectionTitle","Ink",15).AddTo(body);
            input.Gap(8,7).AddTo(body);
            var error=Ui.Explanation("可使用中文或英文。最多 80 个字符。","Hint").AddTo(body);
            void Save()
            {
                try
                {
                    string id=Db.NameCollection(input.Text,original?.Id);
                    HideDrawer();created(id);
                }
                catch(Exception ex){error.Text=Info.ShortError(ex);error.Foreground=Ui.Color("Red");input.Focus();}
            }
            var ok=Ui.Btn(original==null?"创建空合集":"保存名称",Save,"Primary");
            var buttons=Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,10),ok);
            buttons.HorizontalAlignment=HorizontalAlignment.Right;
            input.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;Save();}};
            ShowPanel(original==null?"新建合集":"重命名合集",body,buttons,468,"sheet:name");
            input.Focus();input.SelectAll();
        }
        internal void ConfirmLibrary(string title,string text,string accept,Action action)
        {
            var buttons=Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,10),
                Ui.Btn(accept,()=>Try(()=>{HideDrawer();action();}),"Primary"));
            buttons.HorizontalAlignment=HorizontalAlignment.Right;
            ShowPanel(title,Ui.Explanation(text,"Body","Ink",14).Gap(5,8),buttons,480,"sheet:confirm");
        }
        partial void AddOrganization(StackPanel panel,WrapPanel footer,ObjectAccount summary,SpaceLeaf leaf,
            string scope,List<RelatedPlace> positions,CancellationToken token)
        {
            _=EnableOrganization(panel,footer,summary,leaf,scope,positions,token);
        }
        private async Task EnableOrganization(StackPanel panel,WrapPanel footer,ObjectAccount summary,SpaceLeaf leaf,
            string scope,List<RelatedPlace> positions,CancellationToken token)
        {
            try
            {
                var data=Data;
                var candidates=await Task.Run(()=>Index.ObjectEntries(data,summary,positions,token),token);
                if(token.IsCancellationRequested || candidates.Count==0)return;
                var save=Ui.Btn("加入合集",()=>ChooseCollection(candidates,candidates.Count==1,true),"Flat");
                footer.Children.Insert(0,save.Gap(0,0,0,8));
                OfferRelations(panel,summary,leaf,scope,candidates,token);
            }
            catch(Exception ex) when(ex is OperationCanceledException or Microsoft.Data.Sqlite.SqliteException || Discovery.Recoverable(ex)){}
        }
        partial void OfferRelations(StackPanel panel,ObjectAccount summary,SpaceLeaf leaf,string scope,
            List<CatalogEntry> candidates,CancellationToken token);

        private FrameworkElement PickLine(CatalogEntry entry,bool selected,Action<bool> toggled,Action openFolder=null)
        {
            var line=new DockPanel();
            var check=new CheckBox{VerticalAlignment=VerticalAlignment.Center,IsChecked=selected,Tag=entry,
                Padding=new Thickness(0),Width=24,MinHeight=26};
            AutomationProperties.SetName(check,"选择 "+entry.Name);
            check.Click+=(s,e)=>toggled(check.IsChecked==true);
            check.Gap(0,0,0,7).AddTo(line);
            LibraryUi.Symbol(entry.Folder?"文件夹":entry.Kind,entry.Key,34,entry).Gap(0,0,0,10).AddTo(line);
            var size=LibraryUi.Trimmed(entry.Offline?"离线":Info.Bytes(entry.Bytes),12.5,"Sub");
            size.ToolTip=entry.Folder?"目录主账合计":entry.Charged?"文件占用":"同一实体的其他路径，主账只算一次";
            DockPanel.SetDock(size,Dock.Right);size.Gap(0,0,9,6).AddTo(line);
            if(openFolder!=null && entry.Folder)
            {
                var next=LibraryUi.Compact("进入",openFolder,"Link");
                next.Tag=entry;DockPanel.SetDock(next,Dock.Right);next.AddTo(line);
            }
            var text=new StackPanel();
            LibraryUi.Trimmed(entry.Name,13.5,"Ink",true).AddTo(text);
            LibraryUi.Trimmed(entry.Path,11.8,"Dim").Gap(1).AddTo(text);
            var select=Ui.Btn(entry.Name,()=>{check.IsChecked=check.IsChecked!=true;toggled(check.IsChecked==true);},"Quiet");
            select.Content=text;select.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            select.ToolTip=entry.Path;select.Padding=new Thickness(3,4,3,4);select.AddTo(line);
            return new Border{Padding=new Thickness(4,2,0,2),BorderBrush=Ui.Color("Edge"),
                BorderThickness=new Thickness(0,0,0,1),Child=line};
        }
        private async Task<int> AddChecked(CollectionInfo target,IEnumerable<CatalogEntry> rows,CancellationToken ct)
        {
            var data=Data;
            var selection=rows.ToArray();
            var checkedRows=await Task.Run(()=>Index.CheckSelection(data,selection,ct),ct);
            ct.ThrowIfCancellationRequested();
            return Db.AddMembers(target.Id,checkedRows);
        }
        internal void ChooseCollection(IReadOnlyList<CatalogEntry> entries,bool preselect,bool fromDetail=false)
        {
            if(entries==null || entries.Count==0){Toast("请先选择文件或目录。");return;}
            var all=Db.Collections();
            if(all.Count==0)
            {
                NameShelf(null,id=>ChooseCollection(entries,preselect,fromDetail));
                return;
            }
            var body=new StackPanel();
            Ui.Text("目标合集","SectionTitle","Ink",14).AddTo(body);
            var target=new ComboBox{ItemsSource=all,SelectedIndex=0,MinHeight=36};
            AutomationProperties.SetName(target,"选择目标合集");
            var create=Ui.Btn("新建合集",()=>NameShelf(null,id=>ChooseCollection(entries,preselect,fromDetail)),"Link");
            Ui.Pair(target,create.Gap(0,0,9)).Gap(8,10).AddTo(body);
            var selected=new Dictionary<string,CatalogEntry>(Info.CI);
            var rows=new StackPanel();
            var message=Ui.Explanation(fromDetail && entries.Any(x=>x.Folder)?
                "选择目录时会加入整个目录。只保存引用，原件仍在原位置。":"只保存引用，原件仍在原位置。","Hint");
            message.Gap(2,8).AddTo(body);
            var scroller=LibraryUi.Scroll(rows);
            scroller.MaxHeight=Math.Max(140,Math.Min(320,ActualHeight-362));scroller.AddTo(body);
            var submit=Ui.Btn("加入合集",null,"Primary");
            void Refresh()
            {
                submit.Content="加入合集  ·  "+selected.Count;
                submit.IsEnabled=selected.Count!=0;
            }
            foreach(var e in entries)
            {
                if(preselect)selected[e.Identity]=e;
                PickLine(e,preselect,value=>{if(value)selected[e.Identity]=e;else selected.Remove(e.Identity);Refresh();}).AddTo(rows);
            }
            Refresh();
            var buttons=Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,8),submit);
            buttons.HorizontalAlignment=HorizontalAlignment.Right;
            ShowPanel("加入合集",body,buttons,592,"sheet:choose");
            var token=sheetToken.Token;
            submit.Click+=async (s,e)=>{
                if(target.SelectedItem is not CollectionInfo choice || selected.Count==0)return;
                submit.IsEnabled=body.IsEnabled=false;
                try
                {
                    int n=await AddChecked(choice,selected.Values,token);
                    if(token.IsCancellationRequested)return;
                    HideDrawer();
                    Toast(n==0?"所选内容都在“"+choice.Name+"”中。":"已向“"+choice.Name+"”加入 "+n+" 项，原件位置不变。");
                    if(Current==PageId.Collections)Reload();
                }
                catch(OperationCanceledException){}
                catch(Exception ex){if(!token.IsCancellationRequested){message.Text=Info.ShortError(ex);message.Foreground=Ui.Color("Red");}}
                finally{submit.IsEnabled=body.IsEnabled=true;}
            };
        }

        internal void PickMembers(CollectionInfo target,Action changed)
        {
            ShowCatalogPicker("添加到“"+target.Name+"”","添加选中项",false,async (entries,ct)=>{
                int count=await AddChecked(target,entries,ct);
                if(ct.IsCancellationRequested)return;
                HideDrawer();changed();
                Toast(count>0?"已添加 "+count+" 项，原文件留在原位置。":"所选内容都已在这个合集中。");
            });
        }
        internal void ShowCatalogPicker(string title,string action,bool single,
            Func<List<CatalogEntry>,CancellationToken,Task> save)
        {
            var data=Data;
            var volumes=data.Volumes.Where(v=>v.Generation>0 && v.IndexError==null).OrderByDescending(v=>v.Online).ThenBy(v=>v.Name).ToArray();
            if(volumes.Length==0 || !Index.Exists)
            {
                ShowPanel("还没有可用的文件地图",LibraryUi.Blank("请先扫描磁盘","扫描后可以按文件名、路径或所在目录选取内容。",
                    Ui.Btn("前往主页",ShowHome,"Primary")),null,500,"sheet:noindex");
                return;
            }
            var body=new StackPanel();
            var query=Ui.Edit("","按名称或路径搜索所有磁盘");
            var scope=new ComboBox{Width=146,MinHeight=35};
            scope.Items.Add("全部磁盘");
            foreach(var disk in volumes)scope.Items.Add(disk.Name+"  "+(disk.Online?Desk.Label(disk):"离线"));
            scope.SelectedIndex=0;
            AutomationProperties.SetName(scope,"选择文件来源");
            Ui.Pair(LibraryUi.Search(query,"跨盘搜索名称或路径"),scope.Gap(0,0,10)).AddTo(body);
            var address=new DockPanel().Gap(9,6).AddTo(body);
            var list=new StackPanel();
            var viewport=LibraryUi.Scroll(list);
            viewport.Height=Math.Max(132,Math.Min(388,ActualHeight-359));viewport.AddTo(body);
            var message=Ui.Explanation("切换磁盘和搜索结果会保留本次选择。","Hint").Gap(8).AddTo(body);
            var saveButton=Ui.Btn(action,null,"Primary");
            var selected=new Dictionary<string,CatalogEntry>(Info.CI);
            bool reviewing=false,busy=false;
            string folder="",folderVolume="";
            int offset=0;
            const int pageSize=30;
            var show=LibraryUi.Compact("已选 0 项",null,"Link");
            var footer=Ui.Pair(show,Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,9),saveButton));
            ShowPanel(title,body,footer,734,"sheet:picker");
            var life=sheetToken.Token;
            var delay=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(235)};
            void Status()
            {
                show.Content=reviewing?"返回文件地图":"已选 "+selected.Count+" 项";
                AutomationProperties.SetName(show,reviewing?"返回文件地图":"查看已选成员");
                show.IsEnabled=reviewing || selected.Count>0;
                saveButton.IsEnabled=!busy && selected.Count!=0;
            }
            void Folder(string path,string volume=null)
            {
                reviewing=false;offset=0;
                if(query.Text.Length!=0)query.Clear();
                folder=path;folderVolume=path==""?"":volume??folderVolume;
                Read();
            }
            void Draw(CatalogPage page)
            {
                list.Children.Clear();viewport.ScrollToTop();
                foreach(var entry in page.Rows)
                {
                    PickLine(entry,selected.ContainsKey(entry.Identity),value=>{
                        if(value)
                        {
                            if(single)selected.Clear();
                            selected[entry.Identity]=entry;
                        }
                        else selected.Remove(entry.Identity);
                        Status();
                        if(single || reviewing)Read();
                    },reviewing?null:()=>Folder(entry.Path,entry.Volume)).AddTo(list);
                }
                if(page.Rows.Count==0)
                    Ui.Explanation(reviewing?"还没有勾选内容。":query.Text.Length>0?"没有匹配结果。可以换个名称、盘符或路径。":
                        "此处没有可读取的文件或目录。").Gap(16).AddTo(list);
                Address(page.HasMore);
            }
            void Address(bool more)
            {
                address.Children.Clear();
                if(offset>0 || more)
                {
                    var prev=Ui.PageButton("上一页",()=>{offset=Math.Max(0,offset-pageSize);Read();},!more);
                    var next=Ui.PageButton("下一页",()=>{offset+=pageSize;Read();});
                    prev.IsEnabled=offset>0;next.IsEnabled=more;
                    var controls=Ui.Row(prev,LibraryUi.Trimmed("第 "+(offset/pageSize+1)+" 页",12,"Dim"),next);
                    DockPanel.SetDock(controls,Dock.Right);controls.AddTo(address);
                }
                if(!reviewing && (folder!="" || query.Text.Length>0))
                {
                    LibraryUi.Compact("文件地图",()=>Folder(""),"Link").AddTo(address);
                    var disk=volumes.FirstOrDefault(v=>v.Id==folderVolume);
                    if(folder!="" && disk!=null && !Ntfs.Same(folder,disk.IndexRoot) && query.Text.Length==0)
                        LibraryUi.Compact("上一级",()=>Folder(Path.GetDirectoryName(folder))).AddTo(address);
                }
                string caption=reviewing?"已选择 "+selected.Count+" 项":query.Text.Length>0?"搜索结果":folder==""?"文件地图  ·  选择磁盘":folder;
                LibraryUi.Trimmed(caption,13,"Sub",true).Gap(0,0,4).AddTo(address);
            }
            async void Read()
            {
                if(life.IsCancellationRequested || busy)return;
                delay.Stop();picker?.Cancel();picker=null;
                list.Children.Clear();viewport.ScrollToTop();
                if(reviewing)
                {
                    if(offset>=selected.Count)offset=Math.Max(0,(selected.Count-1)/pageSize*pageSize);
                    var page=new CatalogPage{HasMore=selected.Count>offset+pageSize};
                    page.Rows.AddRange(selected.Values.Skip(offset).Take(pageSize));Draw(page);return;
                }
                string text=query.Text.Trim();
                var range=folder!="" && folderVolume!=""?volumes.Where(v=>v.Id==folderVolume).ToArray():
                    scope.SelectedIndex>0?new[]{volumes[scope.SelectedIndex-1]}:volumes;
                Address(false);
                if(folder=="" && text=="")
                {
                    foreach(var disk in range)
                    {
                        var button=Ui.Btn(disk.Name+" "+Desk.Label(disk),()=>Folder(disk.IndexRoot,disk.Id),"Flat");
                        button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                        string amount=disk.Online?Info.Bytes(disk.Available)+" 可用":"离线 · 上次结果";
                        var row=Ui.Pair(LibraryUi.Trimmed(disk.Name+"   "+Desk.Label(disk),14,"Ink",true),
                            LibraryUi.Trimmed(amount+"    ›",13,"Dim"));
                        var shell=new StackPanel();
                        row.AddTo(shell);Ui.Meter(Desk.UsedRatio(disk),Ui.DriveColor(disk.Name),4).Gap(8).AddTo(shell);
                        button.Content=shell;button.Tag=disk;button.Padding=new Thickness(13,11,13,11);
                        button.Gap(4,5).AddTo(list);
                    }
                    return;
                }
                using var source=picker=CancellationTokenSource.CreateLinkedTokenSource(life);
                try
                {
                    Ui.Explanation("正在读取索引…").Gap(15).AddTo(list);
                    string parent=text==""?folder:null;
                    int start=offset;
                    var results=await Task.Run(()=>Index.BrowseCatalog(range,text,start,pageSize,source.Token,parent),source.Token);
                    if(source!=picker || source.IsCancellationRequested)return;
                    Draw(results);
                }
                catch(OperationCanceledException){}
                catch(Exception ex)
                {
                    if(source!=picker || life.IsCancellationRequested)return;
                    list.Children.Clear();Ui.Explanation("这次读取未完成。"+Info.ShortError(ex)).AddTo(list);
                }
                finally{if(source==picker)picker=null;}
            }
            delay.Tick+=(s,e)=>{delay.Stop();Read();};
            scope.SelectionChanged+=(s,e)=>{offset=0;reviewing=false;folder="";Status();Read();};
            query.TextChanged+=(s,e)=>{
                if(life.IsCancellationRequested)return;
                reviewing=false;folder="";offset=0;Status();picker?.Cancel();picker=null;
                delay.Stop();delay.Start();
            };
            query.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;Read();}};
            show.Click+=(s,e)=>{reviewing=!reviewing;offset=0;Status();Read();};
            saveButton.Click+=async(s,e)=>{
                if(busy || selected.Count==0)return;
                busy=true;Status();body.IsEnabled=show.IsEnabled=false;
                try{await save(selected.Values.ToList(),life);}
                catch(OperationCanceledException){}
                catch(Exception ex){if(!life.IsCancellationRequested){message.Text=Info.ShortError(ex);message.Foreground=Ui.Color("Red");}}
                finally{busy=false;body.IsEnabled=true;Status();}
            };
            body.Unloaded+=(s,e)=>delay.Stop();
            Status();Read();query.Focus();
        }
    }
}
