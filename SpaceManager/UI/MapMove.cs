using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private int moveRequest;
        internal Func<Volume,string> MovePickerForTest;
        internal IRecycler MoveSinkForTest;
        private bool StillOpen(int ticket)=>ticket==moveRequest && Host.Current==PageId.Home && IsLoaded && IsVisible;
        internal async Task BeginMapMove(MapSelection pick,string targetId)
        {
            if(pick==null || !Host.Idle())return;
            int ticket=++moveRequest;
            var source=Host.Data.Drive(pick.Volume);
            var destination=Host.Data.Drive(targetId);
            if(!pick.SameDisk(source) || !CanDrop(pick,destination))
            {Host.Toast("只能移动到另一块在线的本机固定 NTFS 磁盘。",true);return;}
            if(Host.IsTest && (MoveSinkForTest==null || MovePickerForTest==null))
            {Host.Toast("当前测试窗口没有隔离的移动目标。");return;}
            if(Host.Shade.IsVisible)Host.HideDrawer();
            var policy=new FilePolicy(Host.Data,Host.Db.DirectoryPath);
            var result=await Host.Run("核对方块内容",(ct,p)=>Host.Index.InspectMove(source,pick,policy,ct),delayMs:350);
            if(result==null || !StillOpen(ticket) || Host.Shade.IsVisible)return;
            if(result.Choose){await ChoosePart(result,targetId,0,ticket);return;}
            try
            {
                var disk=Host.Data.Drive(targetId);
                if(!CanDrop(pick,disk) || !pick.SameDisk(Host.Data.Drive(pick.Volume)))throw new IOException("磁盘状态已变化，请重新拖动。");
                var previous=Host.IsTest?disk.Root:Host.Db.Get("to."+disk.Id,disk.Root);
                if(!Ntfs.IsDrivePath(previous)||!Ntfs.Same(Ntfs.Root(previous),disk.Root)||!Ntfs.SafeParents(previous,out _))previous=disk.Root;
                var chosen=Host.IsTest?MovePickerForTest(disk):Shell.SelectFolder(Host,"选择 "+disk.Name+" 的目标文件夹，下一步预览",previous);
                if(string.IsNullOrWhiteSpace(chosen)||!StillOpen(ticket))return;
                var path=FilePolicy.CleanInput(chosen);
                if(!Ntfs.Same(Ntfs.Root(path),disk.Root)||!Ntfs.SafeParents(path,out _)||Ntfs.VolumeAt(path).Id!=targetId)
                    throw new IOException("所选目录与拖入的磁盘不一致，已停止。");
                await Host.MoveFromMap(result,targetId,path,Host.IsTest?MoveSinkForTest:null);
            }
            catch(Exception ex) when(Discovery.Recoverable(ex)){Host.Toast(Info.ShortError(ex),true);}
        }

        private async Task ChoosePart(IndexedMove parent,string targetId,int page,int ticket)
        {
            var source=parent.Pick;
            var from=Host.Data.Drive(source.Volume);
            var target=Host.Data.Drive(targetId);
            if(!source.SameDisk(from)||!CanDrop(source,target)||!StillOpen(ticket))return;
            var f=source.Frame(page);f.Key=parent.Entity;
            var panel=new StackPanel();
            Ui.Pair(Ui.Text(Info.Clean(source.Name,50),"SectionTitle","Ink",17),Ui.Badge("移到 "+target.Name)).AddTo(panel);
            Ui.Explanation(parent.Hint+" 选择一项后再核对目标和移动预览。","Body","Sub",13).Gap(6,10).AddTo(panel);
            Ui.PathText(source.Path).Gap(0,8).AddTo(panel);
            var pending=Ui.Text("正在读取…","Hint").AddTo(panel);
            Host.ShowPanel("选择具体内容",panel,null,560,"pick-move");
            try
            {
                var data=await Task.Run(()=>Host.Index.BrowsePage(f,from,default));
                if(!StillOpen(ticket)||Host.PaneContent.Content!=panel)return;
                if(f.Key!=parent.Entity||!Ntfs.Same(f.Path,source.Path)||f.Mode!="folder")throw new IOException("目录已变化，请刷新后重试。");
                panel.Children.Remove(pending);
                if(data.Items.Count==0)Ui.Explanation("当前没有可核实的普通文件或文件夹。").Gap(10).AddTo(panel);
                foreach(var row in data.Items)
                {
                    var child=MapSelection.FromRow(from,row);
                    var button=Ui.Btn(row.Name,()=>{if(child!=null && StillOpen(ticket))_=BeginMapMove(child,targetId);},"Quiet");
                    button.IsEnabled=child!=null;
                    button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    var title=Ui.Text(row.Name,"Body","Ink",13.5);
                    title.TextWrapping=TextWrapping.NoWrap;
                    title.TextTrimming=TextTrimming.CharacterEllipsis;
                    var hint=Ui.Text(child==null?"仅查看":(row.Directory?"文件夹  ·  ":"")+Info.Bytes(row.Bytes)+"   ›","Hint");
                    button.Content=Ui.Pair(title,hint);
                    button.ToolTip=row.Path;
                    AutomationProperties.SetName(button,"核对 "+row.Name);
                    button.AddTo(panel);
                }
                var foot=Ui.Row(Ui.Btn("取消",Host.HideDrawer,"Quiet"));
                int pages=(data.Total+f.Size-1)/f.Size;
                if(pages>1){
                    Ui.PageButton("上一页",()=>_=ChoosePart(parent,targetId,page-1,ticket),page+1>=pages).Gap(0,0,20).AddTo(foot).IsEnabled=page>0;
                    Ui.Text((page+1)+" / "+pages,"Hint").Gap(0,0,10,10).AddTo(foot);
                    Ui.PageButton("下一页",()=>_=ChoosePart(parent,targetId,page+1,ticket)).AddTo(foot).IsEnabled=page+1<pages;
                }
                Host.PaneFoot.Child=foot;Host.PaneFoot.Visibility=Visibility.Visible;
            }
            catch(Exception e)when(Discovery.Recoverable(e)||e is Microsoft.Data.Sqlite.SqliteException){
                if(Host.PaneContent.Content==panel)pending.Text="无法读取本次范围，原件保留。"+Info.ShortError(e);
            }
        }
    }

    public partial class MainWindow
    {
        internal async Task MoveFromMap(IndexedMove item,string targetId,string destination,IRecycler fixture)
        {
            if(item==null || item.Choose || IsTest!=(fixture!=null) || !Idle())return;
            var pick=item.Pick;
            var conflict=Conflict.Skip;
            while(!shuttingDown && !closeAfter && Current==PageId.Home)
            {
                var source=Data.Drive(pick.Volume);
                var target=Data.Drive(targetId);
                if(!pick.SameDisk(source)||!VolumeScreen.CanDrop(pick,target)){Toast("磁盘状态已经改变，未执行。",true);return;}
                var operatorForPlan=new Transfers(Db,new FilePolicy(Data,Db.DirectoryPath),fixture);
                var plan=await Run("准备跨盘移动预览",(ct,p)=>
                {
                    var result=operatorForPlan.Prepare(new[]{pick.Path},WorkType.Move,destination,conflict,ct,p);
                    if(result.JobCount>0)Index.VerifyMove(source,item,result,targetId,ct);
                    return result;
                },delayMs:350);
                if(plan==null || Current!=PageId.Home || shuttingDown || closeAfter || Shade.IsVisible)return;
                string answer=Preview(plan);
                if(answer=="copy")
                {
                    PlanFiles(new[]{pick.Path},WorkType.Copy,destination,conflict,new[]{
                        new CatalogEntry{Path=pick.Path,Key=item.Entity,Volume=pick.Volume,Folder=item.Folder}});
                    return;
                }
                if(SelectedConflict(answer) is Conflict selected){conflict=selected;continue;}
                if(answer!="ok" || plan.JobCount!=1 || shuttingDown || closeAfter || Current!=PageId.Home)return;
                var now=Data.Drive(pick.Volume);
                if(!pick.SameDisk(now)||!VolumeScreen.CanDrop(pick,Data.Drive(targetId))){Toast("磁盘已经改变，原件保留。",true);return;}
                var confirmed=await Run("复核索引和文件清单",(ct,p)=>{
                    Index.VerifyMove(now,item,plan,targetId,ct);return plan;
                },delayMs:350);
                if(confirmed==null || shuttingDown || closeAfter || Current!=PageId.Home)return;
                await ExecutePlan(operatorForPlan,confirmed);
                return;
            }
        }
    }
}
