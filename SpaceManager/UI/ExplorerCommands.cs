using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal void LocateInFolder(string path,string volume,string key)
        {
            Try(()=>
            {
                if(string.IsNullOrWhiteSpace(path)||string.IsNullOrEmpty(key)||!Ntfs.SafeParents(path,out _)||
                    Ntfs.VolumeAt(path).Id!=volume || Ntfs.TryTag(path)!=key)
                    throw new IOException("该位置已变化，请先刷新。");
                string folder=Path.GetDirectoryName(path);
                if(string.IsNullOrEmpty(folder))throw new IOException("请选择文件或子目录。");
                OpenFiles(folder,true,volume,path,key,"定位文件",Ntfs.Fact(folder).TagKey);
            });
        }
    }
    public partial class FilesView
    {
        private sealed class FileSpot
        {
            public string Path{get;set;}
            public string Volume{get;set;}
            public string Key{get;set;}
            internal string Query;
            internal int Depth,Order;
            internal double Scroll;
        }
        private string contextScope,contextFolder,targetPath,targetKey;
        private FileSpot CurrentSpot()=>new FileSpot{Path=current,Volume=currentId,Key=currentKey,Query=Search.Text,Order=Order.SelectedIndex,
            Scroll=Ui.FindChild<ScrollViewer>(Listing)?.VerticalOffset??0,Depth=folderDepth};
        private void RestoreScroll(FileSpot spot)
        {
            if(spot==null)return;
            _=Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>
            {
                if(!reading && Ntfs.Same(current,spot.Path) && currentKey==spot.Key)Ui.FindChild<ScrollViewer>(Listing)?.ScrollToVerticalOffset(spot.Scroll);
            }));
        }
        private void TogglePick(object sender,RoutedEventArgs e)
        {
            FinishPick(true);forceBox=!forceBox;UpdateIntro();
        }
        private void UpdateIntro()
        {
            string caption="从空白处拖动框选，拖动文件可预览移动。";
            if(!string.IsNullOrEmpty(contextFolder) && Ntfs.Same(contextFolder,current))
            {
                if(!string.IsNullOrEmpty(targetPath))caption=source.Any(x=>x.Highlight)?"已定位 "+Path.GetFileName(targetPath)+"  ·  浅色标记不会自动勾选":"原项目已变化，未自动选中";
                else if(!string.IsNullOrEmpty(contextScope))caption="完整目录  ·  包括“"+contextScope+"”以外的内容";
                else caption="完整目录  ·  显示该位置的所有可见内容";
            }
            if(forceBox)caption="框选中  ·  拖动任意位置，Ctrl 切换，Shift 追加，Esc 退出";
            Intro.Text=caption;Intro.ToolTip=caption;
            BoxToggle.Style=Ui.Style(forceBox?"Primary":"Flat");
            BoxToggle.Content=forceBox?"退出框选":"框选";
            SelectionGrid.Cursor=forceBox?Cursors.Cross:null;
        }
        internal bool ForwardOne()
        {
            if(reading||future.Count==0)return false;
            var item=future.Peek();
            _=GoAsync(item.Path,false,item.Depth,item.Volume,item.Key,1);
            return true;
        }
        private void ForwardClick(object sender,RoutedEventArgs e)=>ForwardOne();
        private bool HandleFileKeys(KeyEventArgs e)
        {
            var mods=Keyboard.Modifiers;
            if(e.Key==Key.Escape && picking!=null){FinishPick(true);return true;}
            if(e.Key==Key.Escape && forceBox){forceBox=false;UpdateIntro();return true;}
            if(e.Key==Key.System && e.SystemKey==Key.Right)return ForwardOne();
            if(e.Key==Key.System && e.SystemKey==Key.Left && !reading)return BackOne();
            if(e.Key==Key.System && e.SystemKey==Key.D){Address.Focus();Address.SelectAll();return true;}
            if(e.Key==Key.Escape && Address.IsKeyboardFocusWithin){Address.Text=current;Listing.Focus();return true;}
            if(e.Key==Key.Escape && Search.IsKeyboardFocusWithin){Search.Clear();return true;}
            if(Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox || reading)return false;
            if(e.Key==Key.System && e.SystemKey==Key.Enter && Listing.SelectedItems.Count==1)
            {ShowFileDetails((FileRow)Listing.SelectedItem);return true;}
            if(e.Key==Key.Escape && Listing.SelectedItems.Count>0){Listing.UnselectAll();return true;}
            if(mods==ModifierKeys.Control && e.Key==Key.A){SelectScope("all");return true;}
            if(mods==ModifierKeys.Control && e.Key==Key.I){SelectScope("invert");return true;}
            if(e.Key==Key.N && mods==(ModifierKeys.Control|ModifierKeys.Shift)){ChangeName(null);return true;}
            if(e.Key==Key.F2 && mods==ModifierKeys.None && Listing.SelectedItems.Count==1){ChangeName((FileRow)Listing.SelectedItem);return true;}
            if(e.Key==Key.V && mods==ModifierKeys.Control){PasteCopies();return true;}
            if(e.Key==Key.C && mods==(ModifierKeys.Control|ModifierKeys.Shift)){CopyPaths(Selected());return true;}
            if(e.Key==Key.C && mods==ModifierKeys.Control){CopyFiles(Selected());return true;}
            if((e.Key==Key.Apps || e.Key==Key.F10 && mods==ModifierKeys.Shift) && Listing.SelectedItem is FileRow row)
            {FileMenu(Listing,e,row);return true;}
            if(SelectionGrid.IsKeyboardFocused && (e.Key==Key.Delete || e.Key==Key.M || e.Key==Key.Enter))
            {ListKeys(this,e);return e.Handled;}
            return false;
        }
        private void SortFileColumn(object sender,RoutedEventArgs e)
        {
            var tag=(sender as Button)?.Tag as string;
            Order.SelectedIndex=tag switch { "name"=>Order.SelectedIndex==3?4:3,"size"=>Order.SelectedIndex==1?5:1,_=>Order.SelectedIndex==2?6:2 };
        }
        private void CopyPaths(IList<FileRow> list)
        {
            if(list.Count==0)return;
            host.Try(()=>
            {
                if(!host.IsTest)Clipboard.SetText(string.Join(Environment.NewLine,list.Select(f=>f.Path)));
                host.Toast("已复制 "+list.Count+" 个路径。");
            });
        }
        private void CopyFiles(IList<FileRow> list)
        {
            if(list.Count==0)return;
            host.Try(()=>
            {
                ValidateCurrent();
                if(list.Any(row=>row.Link || string.IsNullOrEmpty(row.Identity) || !Ntfs.SafeParents(row.Path,out _) || Ntfs.TryTag(row.Path)!=row.Identity))
                    throw new IOException("所选内容包含链接或已经变化，请刷新后再复制。");
                var files=new System.Collections.Specialized.StringCollection();
                files.AddRange(list.Select(f=>f.Path).ToArray());
                if(!host.IsTest)Clipboard.SetFileDropList(files);
                host.Toast("已复制 "+files.Count+" 项，按 Ctrl+V 预览粘贴，原件保留。");
            });
        }
        private void FavoritesClick(object sender,RoutedEventArgs e)=>FavoriteMenu().IsOpen=true;
        internal ContextMenu FavoriteMenu()
        {            var saved=new List<FileSpot>();
            try{saved=Info.Read<List<FileSpot>>(host.Db.Get("places5","[]"))??saved;}catch(ArgumentException){}
            saved=saved.Where(s=>s!=null && !string.IsNullOrEmpty(s.Path) && !string.IsNullOrEmpty(s.Key) && !string.IsNullOrEmpty(s.Volume)).Take(24).ToList();
            var menu=new ContextMenu{PlacementTarget=FavoriteButton,Placement=PlacementMode.Bottom};
            var here=saved.FirstOrDefault(x=>x.Volume==currentId && x.Key==currentKey && Ntfs.Same(x.Path,current));
            var toggle=new MenuItem{Header=here==null?"固定当前文件夹":"取消固定当前文件夹",IsEnabled=!reading&&!unavailable&&currentKey!=""};
            toggle.Click+=(s,a)=>host.Try(()=>
            {
                ValidateCurrent();
                if(here!=null)saved.Remove(here);
                else
                {
                    if(saved.Count>=24)throw new IOException("最多可固定 24 个文件夹。请先取消一个固定项。");
                    saved.Insert(0,CurrentSpot());
                }
                host.Db.Set("places5",Info.Json(saved));host.Toast(here!=null?"已取消固定。":"已加入快速访问。");
            });
            menu.Items.Add(toggle);
            if(saved.Any())menu.Items.Add(new Separator());
            foreach(var spot in saved)
            {
                var visit=new MenuItem{Header=Info.Clean(spot.Path,70),ToolTip=spot.Path};
                visit.Click+=(s,a)=>_=GoAsync(spot.Path,true,0,spot.Volume,spot.Key);menu.Items.Add(visit);
            }
            if(saved.Any())
            {
                var remove=new MenuItem{Header="取消固定…"};
                foreach(var spot in saved)
                {
                    var entry=new MenuItem{Header=Info.Clean(spot.Path,70),ToolTip=spot.Path};
                    entry.Click+=(s,a)=>host.Try(()=>{saved.Remove(spot);host.Db.Set("places5",Info.Json(saved));});remove.Items.Add(entry);
                }
                menu.Items.Add(new Separator());menu.Items.Add(remove);
            }
            return menu;
        }
        internal void ShowFileDetails(FileRow row)
        {
            if(row==null)return;
            var p=new StackPanel();
            Ui.Explanation(row.Name,"SectionTitle","Ink",17).AddTo(p);
            Ui.PathText(row.Path).Gap(8,15).AddTo(p);
            void Field(string label,string value)=>Ui.Pair(Ui.Text(label,"Body","Sub",13),Ui.Text(value,"Body","Ink",13)).Gap(9).AddTo(p);
            Field("类型",row.Folder?"文件夹":string.IsNullOrEmpty(Path.GetExtension(row.Name))?"无扩展名":Path.GetExtension(row.Name)+" 文件");
            Field("最近修改",row.When);
            Field(row.Measured?"实际占用":"大小",row.Folder&&!row.Measured?"尚未核算，选择“核算目录”可统计":row.Size);
            if(host.Db.Flag("expertView") && row.Identity!="")
            {
                Ui.Explanation("NTFS 文件身份   "+row.Identity,"Hint").Gap(8).AddTo(p);
                if(!row.Folder)Field("逻辑字节",row.Length.ToString("N0",Info.Display));
            }
            if(row.Tags!="")Ui.Explanation("标签    "+row.Tags).Gap(9).AddTo(p);
            if(row.Marker!="")Ui.Explanation("状态    "+row.Marker).Gap(9).AddTo(p);
            Ui.Explanation(row.Link?"链接和云占位只显示位置，不读取目标。":row.Protected?"受保护的内容，请通过所属应用管理。":
                "查看文件用途时，会先展示本机已知的信息。使用 AI 前可以核对发送内容。").Gap(20,8).AddTo(p);
            Ui.Btn("问 AI 这个"+(row.Folder?"文件夹":"文件")+"有什么用",()=>AskRow(row),"Primary").Gap(8).AddTo(p);
            host.ShowPanel("属性与用途",p,Ui.Btn("复制路径",()=>CopyPaths(new[]{row})));
        }
        private void AskClick(object sender,RoutedEventArgs e)
        {
            if(Listing.SelectedItems.Count==1 && Listing.SelectedItem is FileRow row)AskRow(row);
        }
        private void AskRow(FileRow row)=>host.AskAbout(row.Path,row.Folder,row.Folder?row.Allocation:row.Length,"",row.Marker,row.Identity);
    }
}
