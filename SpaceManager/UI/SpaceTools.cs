using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private SpaceTools tools;
        private void StopSpaceTool(){tools?.Stop();tools=null;}
        internal void ShowSpaceTool(string mode,string scope)
        {
            var view=new SpaceTools(this,mode,scope);view.Open();
        }
        internal void ShowSpaceToolPanel(SpaceTools panel,StackPanel body,UIElement foot)
        {
            ShowPanel("空间分析",body,foot,780,"insights");
            tools=panel;
        }
    }

    internal sealed partial class SpaceTools
    {
        private readonly MainWindow w;
        private string mode,scope;
        private int threshold=2,page;
        private string filter="";
        private readonly string[] modes={"growth","large","folders","move","archives","duplicates","projects","pending","former"};
        private readonly string[] labels={"空间变化","大文件","大文件夹","可迁移资料","安装包和归档","重复内容核对","项目与依赖","归属待核实","旧安装目录核对"};
        private readonly long[] minimum={1L<<20,10L<<20,100L<<20,1L<<30,10L<<30};
        private StackPanel results;
        private CancellationTokenSource loading;
        private const int PageSize=12;
        private int serial;
        internal SpaceTools(MainWindow host,string start,string disk)
        {
            w=host;scope=disk;mode=start;
            if(mode is "projects" or "pending" or "former")threshold=0;
        }
        internal void Stop(){serial++;loading?.Cancel();}
        private static ComboBox Choice(string caption,string[] names,int index,double width)
        {
            var box=new ComboBox{ItemsSource=names,SelectedIndex=index,Width=width,MinHeight=34,VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(box,caption);return box;
        }
        private static TextBlock One(string text,int size=14,string brush="Ink")
        {
            var value=Ui.Text(text,"Body",brush,size);
            value.TextWrapping=TextWrapping.NoWrap;value.TextTrimming=TextTrimming.CharacterEllipsis;value.ToolTip=text;return value;
        }
        private void Switch(string next)
        {
            mode=next;page=0;filter="";
            if(mode is "projects" or "pending" or "former")threshold=0;
            Open();
        }
        internal void Open()
        {
            Stop();
            var body=new StackPanel();
            var volumes=DriveData.Online(w.Data);
            var id=Array.FindIndex(volumes,x=>x.Id==scope)+1;
            if(id==0 && scope!=VolumeScreen.EveryDisk)
            {
                Ui.Explanation("原磁盘已离线或容量不可用，请重新选择分析范围。","Body","Sub",14).AddTo(body);
                results=new StackPanel().AddTo(body);
                w.ShowSpaceToolPanel(this,body,Ui.Btn("查看全部磁盘",()=>{scope=VolumeScreen.EveryDisk;Open();},"Primary"));
                return;
            }
            if(mode=="more")
            {
                Ui.Explanation("选择一种分析方式。所有结果都用于核对，打开分析不会移动或删除文件。","Body","Sub",14).Gap(0,14).AddTo(body);
                for(int k=0;k<modes.Length;k++)
                {
                    string key=modes[k];
                    var line=new StackPanel();
                    Ui.Text(labels[k],"SectionTitle","Ink",15).AddTo(line);
                    Ui.Explanation(Description(key)).Gap(3).AddTo(line);
                    var go=Ui.Btn(labels[k],()=>Switch(key),"Quiet").Gap(2).AddTo(body);
                    go.HorizontalContentAlignment=HorizontalAlignment.Stretch;go.Content=Ui.Pair(line,Ui.Glyph("\uE76C",13));
                }
                results=new StackPanel().AddTo(body);
                w.ShowSpaceToolPanel(this,body,Ui.Btn("关闭",w.HideDrawer));
                return;
            }
            var top=new WrapPanel().AddTo(body);
            var types=Choice("分析方式",labels,Array.IndexOf(modes,mode),151).Gap(0,6,0,8).AddTo(top);
            var disks=Choice("分析磁盘",new[]{"全部在线磁盘"}.Concat(volumes.Select(v=>v.Name+"  "+Desk.Label(v))).ToArray(),id,165).Gap(0,6,0,8).AddTo(top);
            var sizes=Choice("最小占用",minimum.Select(x=>"至少 "+Info.Bytes(x)).ToArray(),threshold,135).Gap(0,6,0,8).AddTo(top);
            sizes.Visibility=Ui.Show(mode!="growth");
            var update=Ui.Btn("重新读取",()=>{page=0;Open();},"Link").Gap(0,6).AddTo(top);
            update.ToolTip="读取最新已完成的索引。要重新扫描磁盘，请在概览按 F5。";
            Ui.Explanation(Description(mode),"Hint","Sub",13).Gap(4,10).AddTo(body);
            results=new StackPanel().AddTo(body);
            var foot=Ui.Pair(Ui.Btn("全部分析",()=>Switch("more"),"Link"),Ui.Btn("返回概览",w.HideDrawer));
            w.ShowSpaceToolPanel(this,body,foot);
            types.SelectionChanged+=(s,e)=>{if(types.SelectedIndex>=0)Switch(modes[types.SelectedIndex]);};
            disks.SelectionChanged+=(s,e)=>{if(disks.SelectedIndex<0)return;scope=disks.SelectedIndex==0?VolumeScreen.EveryDisk:volumes[disks.SelectedIndex-1].Id;page=0;Open();};
            sizes.SelectionChanged+=(s,e)=>{if(sizes.SelectedIndex<0)return;threshold=sizes.SelectedIndex;page=0;Open();};
            if(!volumes.Any()){Ui.Explanation("暂无可分析的在线磁盘。").AddTo(results);return;}
            if(mode=="growth"){LoadChanges(volumes);return;}
            LoadItems();
        }
        private static string Description(string key)=>key switch
        {
            "growth"=>"比较两次真实扫描，查看磁盘、目录和应用占用的增减。未积累的时间段不推算。",
            "large"=>"按实际占用查看索引中的文件，包括只读项目。大文件可能是唯一的素材或工程。",
            "folders"=>"按占用排列目录。父目录包含子目录，不能把多行容量相加。点击目录名可继续向下查看。",
            "move"=>"已初步核对普通资料、文件身份和保留标记。选择目标盘后仍要预览。项目素材迁移可能需要重新关联。",
            "archives"=>"按类型查看安装介质、镜像与压缩包。分卷文件应成套保留，名称无法证明安装包是否仍有用。",
            "duplicates"=>"先按逻辑长度筛选不同实体。仅在你确认后读取候选文件内容并在本机校验，不上传，不自动处理。",
            "projects"=>"仅展示归入项目的占用。点击查看关联位置、素材、依赖与备份。父子目录的统计会重叠。",
            "former"=>"匹配历史安装目录的身份，核对登记已变化但目录仍存在的位置。不能凭此确认卸载或判定可以删除。",
            "pending"=>"只统计缺少可靠归属的部分，可手动核查旧安装目录。未匹配不代表已经卸载或可以删除。",
            _=>""
        };
        private async void LoadItems(bool verify=false,InsightResult candidates=null)
        {
            Stop();int ticket=serial;
            using var cancel=loading=new CancellationTokenSource();
            var ct=cancel.Token;
            var snap=w.Data.Copy();
            var diskId=scope;var tab=mode;long lower=minimum[threshold];
            results.Children.Clear();
            var status=Ui.Explanation(verify?"正在核对文件内容…":"正在读取空间索引…","Body","Sub",14).Gap(16,10).AddTo(results);
            var meter=new ProgressBar{IsIndeterminate=true,Height=5}.AddTo(results);
            Ui.Btn("取消",()=>cancel.Cancel(),"Link").Gap(8).AddTo(results);
            var progress=new Progress<ProgressInfo>(p=>
            {
                if(serial!=ticket||ct.IsCancellationRequested)return;
                meter.IsIndeterminate=false;meter.Maximum=1;meter.Value=p.Progress??0;
                status.Text=p.Stage+"   "+p.Count+"   ·   "+p.Detail;
            });
            try
            {
                var result=await Task.Run(()=>verify?w.Index.ResolveDuplicates(snap,candidates,ct,progress):w.Index.Insights(snap,diskId,tab,lower,ct),ct);
                ct.ThrowIfCancellationRequested();
                if(ticket!=serial)return;
                results.Children.Clear();
                if(result.Notes.Count>0)Ui.Explanation(string.Join("　",result.Notes),"Hint","Sub",12).Gap(3,7).AddTo(results);
                if(result.Included==0)
                {
                    Ui.Explanation("还没有可用的扫描结果。请先扫描所选磁盘。","Body","Ink",15).Gap(15).AddTo(results);
                    Ui.Btn("开始扫描",()=>{w.HideDrawer();if(scope==VolumeScreen.EveryDisk)_=w.RefreshAll();else _=w.RefreshDisk(w.Data.Drive(scope));},"Primary").Gap(10).AddTo(results);
                    return;
                }
                if(result.Limited)
                    Ui.Explanation("已按每盘大小取前 "+(mode=="duplicates"?3000:mode=="move"?1000:500)+" 项，再应用筛选。结果未覆盖全部文件。","Hint").Gap(2,6).AddTo(results);
                if(mode=="duplicates"&&!verify)
                {
                    var same=result.Items.GroupBy(x=>x.Logical).Where(g=>g.Count()>1).SelectMany(g=>g).ToList();
                    Ui.Text(same.Count+" 个同长度候选","SectionTitle","Ink",17).Gap(16).AddTo(results);
                    Ui.Explanation("最多将读取 "+Info.Bytes(same.Sum(x=>x.Logical))+"。匹配时使用完整 SHA-256。不同位置的相同内容可能仍被不同项目引用，任何副本都不会自动选中。","Body","Sub",13).Gap(6,10).AddTo(results);
                    if(same.Any())Ui.Btn("确认在本机比对 "+same.Count+" 个文件",()=>LoadItems(true,result),"Primary").Gap(0,10).AddTo(results);
                    if(same.Count>0)
                    {
                        Ui.Explanation("将读取的候选文件（可滚动查看所有位置）").Gap(4,5).AddTo(results);
                        var preview=new ListBox{ItemsSource=same.Select(x=>Info.Bytes(x.Logical,2)+"    "+x.Path).ToArray(),MaxHeight=310};
                        AutomationProperties.SetName(preview,"候选文件完整清单");
                        ScrollViewer.SetHorizontalScrollBarVisibility(preview,ScrollBarVisibility.Auto);preview.AddTo(results);
                    }
                    return;
                }
                ShowItems(result);
            }
            catch(Exception ex)
            {
                if(ticket!=serial)return;
                results.Children.Clear();
                Ui.Explanation(ct.IsCancellationRequested?"已取消，没有更改文件。":"无法完成分析。"+Info.ShortError(ex),"Body","Sub").Gap(8).AddTo(results);
            }
            finally{if(loading==cancel)loading=null;}
        }
        private void ShowItems(InsightResult data)
        {
            string summary=mode=="duplicates"?data.Sets+" 组内容相同  ·  已校验 "+data.Compared+" 份  ·  "+Info.Bytes(data.CheckedBytes):
                data.Items.Count.ToString("N0")+" 项   ·   "+data.Included+" 块盘";
            if(data.Skipped>0)summary+="  ·  跳过 "+data.Skipped+" 项";
            var search=Ui.Edit(filter,"在结果中筛选名称、路径或类型");search.Width=208;search.ToolTip="筛选结果中的名称、路径或类型";
            var opts=Ui.Row(Ui.Text("筛选","Hint").Gap(0,0,0,7),search);
            Ui.Pair(Ui.Explanation(summary,"Body","Ink",14),opts).Gap(4,9).AddTo(results);
            var list=new StackPanel().AddTo(results);
            var pager=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center}.Gap(8).AddTo(results);
            void Display()
            {
                list.Children.Clear();pager.Children.Clear();
                var rows=data.Items.Where(x=>string.IsNullOrEmpty(filter) ||
                    (x.Path+" "+x.Title+" "+x.Role+" "+x.Category+" "+x.Group).IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0).ToList();
                page=Math.Min(Math.Max(0,(rows.Count-1)/PageSize),page);
                if(rows.Count==0)Ui.Explanation(filter!=""?"没有匹配的项目。":mode=="duplicates"?"未发现符合条件的相同内容。":"当前范围没有符合条件的项目。可切换磁盘或降低大小下限。","Body","Sub",14).Gap(14).AddTo(list);
                foreach(var x in rows.Skip(page*PageSize).Take(PageSize))
                {
                    var b=Ui.Btn(x.Name,()=>ItemDetails(x),"Quiet").Gap(1).AddTo(list);
                    b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    b.ToolTip=x.Path;
                    var label=new StackPanel();One(x.Name,14).AddTo(label);
                    One((x.Group!=null?x.Group+"  ·  ":"")+x.Path,12,"Dim").Gap(3).AddTo(label);
                    string status=x.Kept?"保留":mode=="former"?"仅核对":x.Protected?"只读":mode=="move"?"选目标盘":!string.IsNullOrWhiteSpace(x.Role)?x.Role:"查看";
                    var right=Ui.Row(One(Info.Bytes(x.Size,2),14).Gap(0,0,12,9),Ui.Glyph("\uE76C",11,"Dim"));
                    var role=One(status,12,"Sub");role.MaxWidth=104;
                    var tail=Ui.Row(role,right);
                    b.Content=Ui.Pair(label,tail);
                    Ui.Line().Gap(0).AddTo(list);
                }
                if(rows.Count>PageSize)
                {
                    Ui.PageButton("上一页",()=>{page--;Display();w.PaneScroll.ScrollToTop();},(page+1)*PageSize>=rows.Count).AddTo(pager).IsEnabled=page>0;
                    Ui.Text((page+1)+" / "+((rows.Count+PageSize-1)/PageSize),"Hint").Gap(0,0,9,9).AddTo(pager);
                    Ui.PageButton("下一页",()=>{page++;Display();w.PaneScroll.ScrollToTop();}).AddTo(pager).IsEnabled=(page+1)*PageSize<rows.Count;
                }
            }
            search.TextChanged+=(s,e)=>{filter=search.Text.Trim();page=0;Display();};Display();
        }
        private void ItemDetails(InsightItem item)
        {
            w.Try(()=>
            {
                var disk=w.Data.Drive(item.Volume);
                if(disk?.Supported!=true || !Ntfs.SafeParents(item.Path,out _) || Ntfs.VolumeAt(item.Path).Id!=item.Volume || Ntfs.TryTag(item.Path)!=item.Key)
                    throw new IOException("原位置已经改变，请重新扫描。");
                var info=new StackPanel();
                Ui.Explanation(item.Name,"SectionTitle","Ink",19).AddTo(info);
                Ui.PathText(item.Path).Gap(6,8).AddTo(info);
                Ui.Text(Info.Bytes(item.Size,2)+"   ·   "+(item.Category==""?"混合目录":Kind.Display(item.Category))+"   ·   "+item.Role,"Body","Ink",15).Gap(4).AddTo(info);
                Ui.Explanation(item.Title+"    "+item.Reason,"Hint","Sub",13).Gap(4,9).AddTo(info);
                if(item.Group!=null)Ui.Explanation(item.Group+"。内容相同仍可能分别被其他项目依赖，核对引用后再决定是否处理。").Gap().AddTo(info);
                if(item.Kept||item.Protected)Ui.Explanation(item.Kept?"已标记保留。":"受保护或共享项，仅供查看。").Gap().AddTo(info);
                if(w.Db.Flag("expertView"))Ui.Explanation("本机文件身份 "+item.Key+"  ·  已统计 "+item.Size.ToString("N0")+" 字节").Gap(4).AddTo(info);
                if(item.IsFolder)
                    Ui.Btn("查看目录明细",()=>{
                        w.HideDrawer();w.Home.Surface.Browse(new NavFrame{Volume=item.Volume,Path=item.Path,Key=item.Key,
                            Category=mode is "projects" or "pending"?item.Category:"",Bytes=item.Size});
                    },"Primary").Gap(10).AddTo(info);
                if(mode!="former")Ui.Btn("在文件整理中定位",()=>{w.LocateInFolder(item.Path,item.Volume,item.Key);if(w.Current==PageId.Files)w.Files.ReturnToTool=Open;},"Flat").Gap(8).AddTo(info);
                Ui.Btn("问 AI 这个"+(item.IsFolder?"文件夹":"文件")+"有什么用",()=>w.AskAbout(item.Path,item.IsFolder,item.Logical,item.Category,item.Role,item.Key),"Link").Gap(7).AddTo(info);
                if(item.Owner!="" && !string.IsNullOrEmpty(item.Title))
                    Ui.Btn("查看归属、依赖和关联位置",()=>w.ShowOwnership(item.Owner,item.Title),"Link").Gap(7).AddTo(info);
                if(mode=="pending")Ui.Btn("核对或更正归属",()=>w.EditOwnership(item.Volume,item.Key,item.Path),"Link").Gap(7).AddTo(info);
                if(mode=="move" && MapSelection.FromRow(disk,item.AsRow()) is MapSelection pick)
                {
                    Ui.Section("选择目标磁盘").AddTo(info);
                    Ui.Explanation("下方按已测占用估算。确认移动之前会重新核对文件、同名冲突、权限和空间。原件回收后仍可能占用源盘。").Gap(0,6).AddTo(info);
                    var targets=DriveData.Online(w.Data).Where(d=>VolumeScreen.CanDrop(pick,d)).ToList();
                    if(targets.Count==0)Ui.Explanation("需要另一块可写的本机固定 NTFS 磁盘。").Gap(6).AddTo(info);
                    foreach(var target in targets)
                    {
                        long after=target.Available-item.Size;
                        Ui.Btn(target.Name+"  "+Desk.Label(target)+"   ·   "+(after>=0?"预计还剩 "+Info.Bytes(after):"预计不足 "+Info.Bytes(-after))+"   ›",
                            ()=>_=w.Home.Surface.BeginMapMove(pick,target.Id),"Flat").Gap(7).AddTo(info);
                    }
                }
                w.ShowPanel("查看项目",info,Ui.Btn("返回分析结果",Open),570);
            });
        }
    }
}
