using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace SpaceManager
{
    public partial class MainWindow
    {
        // 只处理用户在同一已发布目录里逐项选择的实体。换页保留勾选，批次可从更正历史一次撤销。
        internal void SelectRange(IndexedDetail scope)
        {
            var disk = Data.Drive(scope.Volume);
            if (disk?.Supported!=true || !scope.Directory || scope.Key=="" || disk.Revision!=scope.Revision) return;
            var chosen = new Dictionary<string,AnalysisRow>(Info.CI);
            var panel=new StackPanel();
            Ui.Explanation("只更正选中的文件或子目录。文件位置和保护状态保持不变。所选目录内独立的项目仍按已有边界判断。","Body").AddTo(panel);
            Ui.PathText(scope.Path).Gap(7,10).AddTo(panel);
            var summary=Ui.Text("已选择 0 项","Hint").AddTo(panel);
            var rows=new StackPanel().Gap(6,3).AddTo(panel);
            var pager=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center}.AddTo(panel);
            Ui.Section("归入").AddTo(panel);
            var groups=Kind.Main.Select(Kind.Display).ToArray();
            var kinds=new ComboBox{ItemsSource=groups,MinHeight=33}.AddTo(panel);
            var owners=new ComboBox{MinHeight=33,IsTextSearchEnabled=true}.Gap(6).AddTo(panel);
            var name=Ui.Edit("","新归属名称").Gap(6).AddTo(panel);name.MaxLength=90;
            var info=Ui.Explanation("","Hint","Red").Gap(8).AddTo(panel);
            var options=Targets();
            int page=0, load=0;
            var accept=Ui.Btn("预览更正",null,"Primary");
            accept.IsEnabled=false;
            void Count()
            {
                summary.Text="已选择 "+chosen.Count+" 项  ·  "+Info.Bytes(chosen.Values.Sum(x=>x.Bytes??0));
                accept.IsEnabled=chosen.Count!=0;
            }
            void Choices()
            {
                var key=Kind.FromDisplay(kinds.SelectedItem as string);
                var matching=options.Where(x=>x.Kind==key).ToList();
                matching.Insert(0,new OwnerOption{Kind=key,Id="",Label="使用独立名称"});
                owners.ItemsSource=matching;
                owners.SelectedIndex=0;
            }
            owners.SelectionChanged+=(s,e)=>name.Visibility=Ui.Show((owners.SelectedItem as OwnerOption)?.Id=="");
            kinds.SelectionChanged+=(s,e)=>Choices();
            kinds.SelectedItem=Kind.Personal(scope.Category)?Kind.Display(scope.Category):Kind.Project;
            async void Load(int number)
            {
                int seq=++load;
                var frame=new NavFrame{Volume=scope.Volume,Path=scope.Path,Key=scope.Key,Page=number,Size=12,ByName=true};
                rows.Children.Clear();pager.Children.Clear();
                try
                {
                    var items=await Task.Run(()=>Index.BrowsePage(frame,disk,CancellationToken.None));
                    if(shuttingDown || seq!=load || PaneContent.Content!=panel)return;
                    if(!Ntfs.Same(frame.Path,scope.Path))throw new IOException("目录位置已变化，请重新核对。");
                    page=number;
                    foreach(var item in items.Items)
                    {
                        var mark=new CheckBox{IsChecked=chosen.ContainsKey(item.Key),IsEnabled=!item.Blocked && item.Key!="",
                            HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=item.Path,Content=Ui.Pair(
                                Ui.Text(item.Name,"Body","Ink",13),Ui.Text(Info.Bytes(item.Bytes),"Hint"))}.Gap(2,3).AddTo(rows);
                        System.Windows.Automation.AutomationProperties.SetName(mark,item.Name+" "+Info.Bytes(item.Bytes));
                        mark.Click+=(s,e)=>{if(mark.IsChecked==true)chosen[item.Key]=item;else chosen.Remove(item.Key);Count();};
                    }
                    int last=Math.Max(1,(items.Total+frame.Size-1)/frame.Size);
                    if (last>1)
                    {
                        Ui.PageButton("上一页",()=>Load(page-1),page+1>=last).AddTo(pager).IsEnabled=number>0;
                        Ui.Text((page+1)+" / "+last,"Hint").Gap(9,0,5,5).AddTo(pager);
                        Ui.PageButton("下一页",()=>Load(page+1)).AddTo(pager).IsEnabled=page+1<last;
                    }
                    if(items.Total==0)Ui.Explanation("本目录没有可单独更正的已计量项。").AddTo(rows);
                }
                catch (Exception ex) { if(seq==load)info.Text=Info.ShortError(ex); }
            }
            accept.Click+=async(s,e)=>
            {
                var target=owners.SelectedItem as OwnerOption;
                if (target==null || chosen.Count==0) return;
                string title=target.Id==""?Info.Clean(name.Text,90):target.Label;
                if(title==""){info.Text="请填写归属名称。";name.Focus();return;}
                var selected=chosen.Values.ToArray();
                if(!Ui.Confirm(this,"确认更正所选范围","把选中的 "+selected.Length+" 项归入 "+Kind.Display(target.Kind)+" / "+title+
                    "。\n\n"+summary.Text+"。只影响本机分类，可整批撤销。","保存更正"))return;
                accept.IsEnabled=false;
                try
                {
                    var batch=await Task.Run(()=>BuildSelection(scope,disk,selected,target.Kind,target.Id,title));
                    if(!shuttingDown && PaneContent.Content==panel)await ApplyReviews(batch);
                }
                catch(Exception ex){info.Text=Info.ShortError(ex);}
                finally{Count();}
            };
            ShowPanel("选择更正范围",panel,Ui.Row(Ui.Btn("返回",()=>EditOwnership(scope.Volume,scope.Key,scope.Path)),accept.Gap(0,0,10)),520);
            Load(0);
        }

        internal (IndexedDetail Detail,ReviewRule Rule)[] BuildSelection(IndexedDetail parent, Volume volume,
            IEnumerable<AnalysisRow> rows, string kind, string owner, string name)
        {
            if(!parent.Directory || parent.Key=="" || volume.Id!=parent.Volume || !Kind.Selectable.Contains(kind) ||
                !Ntfs.SafeParents(parent.Path,out _) || Ntfs.TryTag(parent.Path)!=parent.Key ||
                parent.Generation!=volume.Generation || parent.Revision!=volume.Revision)
                throw new IOException("原目录或索引已变化，请重新选择。");
            string batch=Guid.NewGuid().ToString("N");
            if(string.IsNullOrEmpty(owner))owner="manual:"+Info.Id(parent.Volume+"|"+batch);
            var selection=new List<(IndexedDetail,ReviewRule)>();
            foreach(var row in rows.GroupBy(r=>r.Key,Info.CI).Select(g=>g.First()))
            {
                if(row.Blocked || row.Key=="" || row.Volume!=parent.Volume || !Ntfs.Same(Path.GetDirectoryName(row.Path),parent.Path))
                    throw new IOException("所选项目超出目录。");
                var item=Index.Detail(volume,row.Key,row.Path);
                if(item.Directory!=row.Directory || item.Generation!=parent.Generation || item.Revision!=parent.Revision)
                    throw new IOException("归属证据已变化，请重新预览。");
                selection.Add((item,new ReviewRule{Volume=parent.Volume, Key=item.Key, Kind=kind, Owner=owner, Title=name,
                    Subtree=item.Directory, Batch=batch, Role="人工归属"}));
            }
            return selection.ToArray();
        }
    }
}
