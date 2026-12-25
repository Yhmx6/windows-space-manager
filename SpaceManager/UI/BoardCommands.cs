using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private Action returnToObject;
        internal RelationBoard Board=>RelationHost.Content as RelationBoard;
        internal void OpenBoard(CatalogEntry start,Action returnTo=null)
        {
            if(start==null || shuttingDown || closeAfter)return;
            HideDrawer();HideToast();
            CloseBoard(false);
            returnToObject=returnTo;
            Rail.IsEnabled=ContentArea.IsEnabled=false;
            var view=new RelationBoard(this);
            RelationHost.Content=view;
            RelationHost.Visibility=Visibility.Visible;
            view.Start(start);
        }
        internal void CloseBoard(bool restore=true)
        {
            if(RelationHost?.Content is not RelationBoard view)return;
            view.Stop();
            RelationHost.Visibility=Visibility.Collapsed;
            RelationHost.Content=null;
            Rail.IsEnabled=ContentArea.IsEnabled=true;
            var action=returnToObject;
            returnToObject=null;
            if(restore && !shuttingDown)
            {
                if(action!=null)action();
                else if(Current==PageId.Collections)Reload();
            }
        }
        internal async void CollectFileRows(string volume,List<FileRow> rows)
        {
            var disk=Data.Drive(volume);
            if(disk==null || disk.Generation<=0 || disk.IndexError!=null)
            {Toast("先在主页扫描这个磁盘，再加入合集。");return;}
            if(rows.Any(r=>r.Link || string.IsNullOrEmpty(r.Identity)))
            {Toast("选中项含有无法核实的链接或占位文件。请调整选择。",true);return;}
            if(rows.Count==0)return;
            var here=Files.DirectoryPath;
            try
            {
                var targets=await Task.Run(()=>{
                    using var db=Index.Read();
                    var result=new List<CatalogEntry>();
                    foreach(var row in rows)
                    {
                        var item=FileIndex.ByKey(db,disk,row.Identity,row.Path);
                        if(item==null || !Ntfs.Same(item.Path,row.Path))throw new IOException("部分内容还未核对，请先在主页刷新该盘。");
                        result.Add(item);
                    }
                    return result;
                });
                if(shuttingDown || Current!=PageId.Files || Files.DirectoryPath!=here || Shade.IsVisible || Board!=null)return;
                ChooseCollection(targets.GroupBy(x=>x.Identity,Info.CI).Select(x=>x.First()).ToList(),true);
            }
            catch(Exception e){if(!shuttingDown)Toast(Info.ShortError(e),true);}
        }
        internal async void OpenRowRelations(AnalysisRow row)
        {
            var disk=Data.Drive(row.Volume);
            if(disk==null || disk.Generation<=0 || row.Key==""){Toast("先在主页扫描这个磁盘，再查看关联。");return;}
            var page=Current;
            try
            {
                var entry=await Task.Run(()=>Index.AtPath(disk,row.Path));
                if(shuttingDown || Current!=page || Board!=null)return;
                if(entry==null || entry.Key!=row.Key){Toast("该条目已变化，请刷新文件地图。",true);return;}
                OpenBoard(entry);
            }
            catch(Exception e){if(!shuttingDown)Toast(Info.ShortError(e),true);}
        }
        partial void OfferRelations(StackPanel panel,ObjectAccount summary,SpaceLeaf leaf,string scope,
            List<CatalogEntry> candidates,CancellationToken token)
        {
            var selected=candidates.FirstOrDefault(x=>!x.Offline)??candidates[0];
            var label=LibraryUi.Trimmed("核对本机关联…",13,"Sub");
            var go=LibraryUi.Compact("查看关联",()=>OpenBoard(selected,()=>{
                if(Current!=PageId.Home || Home.Surface.Selected!=scope)return;
                var current=Home.Surface.Map.Tiles.FirstOrDefault(t=>t.Node.Leaf?.Id==leaf.Id);
                if(current?.Node.Leaf==null)return;
                current.Focus();ShowObject(current.Node.Leaf,scope);
            }),"Link");
            var row=Ui.Pair(label,go);
            LibraryUi.Bordered(row,9).Gap(13,0).AddTo(panel);
            if(!Db.Flag("detailReferences",true))
            {
                label.Text="进入画板后在本机核对引用。";
                label.ToolTip=label.Text;return;
            }
            _=Hint();
            async Task Hint()
            {
                string message;
                try
                {
                    var captured=Data;
                    var state=await Task.Run(()=>Index.Relations(captured,selected,token),token);
                    if(token.IsCancellationRequested)return;
                    int n=state.Items.Count;
                    int cross=state.CrossDisk;
                    message=cross>0?"发现 "+cross+" 项跨盘线索，共 "+n+" 项关联":
                        n>0?"发现 "+n+" 项关联线索":state.Missing>0?state.Missing+" 条引用暂未定位":
                        "暂无已核实的关联，可手动补充";
                    if(state.Limited)message+=" · 部分核对";
                }
                catch(OperationCanceledException){return;}
                catch(Exception){message="关联尚未核实，可在画板中重试。";}
                if(token.IsCancellationRequested)return;
                label.Text=message;label.ToolTip=message;
            }
        }
        internal void RestoreLinks(RelationRead data,Action refresh)
        {
            var body=new StackPanel();
            Ui.Explanation("恢复后重新显示仍有依据的关联。原文件和合集保持不变。").Gap(0,9).AddTo(body);
            foreach(var hit in data.Hidden)
            {
                var text=new StackPanel();
                LibraryUi.Trimmed(hit.Other.Name,14,"Ink",true).AddTo(text);
                LibraryUi.Trimmed(hit.Other.Path,12,"Dim").AddTo(text);
                var restore=Ui.Btn("恢复",()=>Try(()=>{
                    Db.SetLink(data.Center,hit.Other,"reset");
                    HideDrawer();refresh();
                }));
                restore.Tag=hit;
                Ui.Pair(text,restore.Gap(0,0,8)).Gap(10).AddTo(body);
            }
            ShowPanel("已排除的关联",body,null,540,"sheet:hidden");
        }
        internal void EditLink(CatalogEntry center,CatalogEntry target,string action,string initial,Action refresh)
        {
            var body=new StackPanel();
            Ui.Explanation(center.Name+"    ↔    "+target.Name,"SectionTitle","Ink",16).AddTo(body);
            Ui.Explanation(target.Path,"Hint").Gap(7,14).AddTo(body);
            var reason=Ui.Edit(initial,"关联依据");
            reason.MaxLength=180;
            Ui.Text("关联依据","Body","Sub",13).Gap(0,5).AddTo(body);
            reason.AddTo(body);
            var hint=Ui.Explanation("仅记录这两个对象之间的关系。不会改变主归属和磁盘占用。").Gap(7,5).AddTo(body);
            void Submit()
            {
                if(string.IsNullOrWhiteSpace(reason.Text)){hint.Text="请填写关联依据。";return;}
                Try(()=>{
                    Db.SetLink(center,target,action,reason.Text);
                    HideDrawer();refresh();
                });
            }
            var buttons=Ui.Row(Ui.Btn("取消",HideDrawer,"Quiet").Gap(0,0,0,8),Ui.Btn("保存关联",Submit,"Primary"));
            buttons.HorizontalAlignment=HorizontalAlignment.Right;
            ShowPanel(action=="manual"?"人工添加关联":"确认这条关联",body,buttons,512,"sheet:link");
            reason.Focus();reason.SelectAll();
            reason.KeyDown+=(s,e)=>{if(e.Key==Key.Enter){e.Handled=true;Submit();}};
        }
    }

    internal sealed partial class CollectionsView
    {
        partial void ExtraMemberActions(CollectionMember member,Panel actions)
        {
            var related=LibraryUi.Compact("关联",()=>host.OpenBoard(member.Entry),"Link");
            related.ToolTip="以这个成员为中心查看关联";related.Tag=member;related.IsEnabled=member.Ready;
            related.AddTo(actions);
        }
    }
}
