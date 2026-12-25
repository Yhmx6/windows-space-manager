using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace SpaceManager
{
    internal sealed class OwnerOption
    {
        internal string Id,Label,Kind;
        public override string ToString()=>Label;
    }
    public partial class MainWindow
    {
        private int requestPanel;
        internal string ObjectName(string id)
        {
            if(string.IsNullOrWhiteSpace(id))return "未归属";
            return Data.Get(id)?.Name??Data.Volumes.SelectMany(x=>x.Breakdown).FirstOrDefault(x=>x.Owner==id)?.Title??"未核实对象";
        }
        private void BrowsePlace(RelatedPlace place)
        {
            HideDrawer();
            if(Current!=PageId.Home)Navigate(PageId.Home);
            var part=Data.Drive(place.Volume)?.Breakdown.FirstOrDefault(x=>x.Owner==place.Owner && x.Kind==place.Category);
            Home.Surface.Browse(new NavFrame {Volume=place.Volume,Owner=place.Owner,Category=place.Category,
                Path=place.Path,Label=place.Title,Mode=place.Path==""?"places":"folder",Bytes=part?.Bytes});
        }
        private static void AddSummary(Panel panel,string text,string value)
        {
            Ui.Pair(Ui.Explanation(text,"Hint","Sub"),Ui.Explanation(value,"Body","Ink",13)).Gap(7).AddTo(panel);
        }
        internal async void ShowOwnership(string id,string label)
        {
            if(string.IsNullOrEmpty(id))return;
            int ticket=++requestPanel;
            var host=new StackPanel();
            var status=Ui.Explanation("正在核对本机索引…","Hint").AddTo(host);
            ShowPanel("归属详情",host,null,514,"owner:"+id);
            try
            {
                var list=await Task.Run(()=>Index.Connections(id));
                if(shuttingDown || ticket!=requestPanel || PaneContent.Content!=host)return;
                host.Children.Clear();
                var owned=list.Where(x=>x.Owner==id).ToArray();
                var associated=list.Where(x=>x.Owner!=id).ToArray();
                var title=owned.FirstOrDefault()?.Title??Data.Get(id)?.Name??label;
                var hero=new StackPanel();
                if(owned.Any(x=>x.Category is Kind.Game or Kind.App))
                {
                    var fallback=Ui.Glyph("\uE7FC",28,"Accent").Gap(0,0,0,12);
                    var bar=Ui.Row(fallback,Ui.Explanation(title,"SectionTitle","Ink",19));
                    bar.AddTo(hero);AttachArtwork(bar,id,fallback,42);
                    ArtworkControls(id,()=>ShowOwnership(id,title)).Gap(6).AddTo(hero);
                }
                else Ui.Explanation(title,"SectionTitle","Ink",19).AddTo(hero);
                long online=owned.Where(x=>Data.Drive(x.Volume)?.Online==true).Sum(x=>x.Bytes);
                Ui.Explanation(Info.Bytes(online),"PageTitle","Ink",26).Gap(6).AddTo(hero);
                Ui.Explanation("已建立索引的在线磁盘合计，关联容量不重复计入。","Hint").Gap(4).AddTo(hero);
                foreach(var byDisk in owned.GroupBy(x=>x.Volume))
                {
                    var v=Data.Drive(byDisk.Key);
                    AddSummary(hero,(v?.Name??"历史磁盘")+(v?.Online==true?"":" · 离线"),Info.Bytes(byDisk.Sum(x=>x.Bytes)));
                }
                Ui.Card(hero,16).AddTo(host);
                var links=owned.SelectMany(x=>x.Related.Split('|')).Where(x=>x!="" && x!=id).Distinct(Info.CI).ToArray();
                if(links.Length>0)
                {
                    Ui.Section(owned.Any(x=>x.Category==Kind.Shared)?"涉及对象":"关联软件与项目").AddTo(host);
                    foreach(var name in links)
                    {
                        Ui.Btn(ObjectName(name),()=>ShowOwnership(name,ObjectName(name)),"Link").Gap(3).AddTo(host);
                        if(Data.Get(name) is Installed a)
                        {
                            var evidence=a.Name+"  ·  "+a.Publisher+"  "+a.Version+"\n"+a.Source;
                            Ui.Explanation(evidence,"Hint").Gap(3).AddTo(host);
                        }
                    }
                }
                void Rows(IEnumerable<RelatedPlace> parts,bool related)
                {
                    foreach(var x in parts.OrderByDescending(t=>t.Bytes))
                    {
                        var card=new StackPanel();var volume=Data.Drive(x.Volume);
                        AddSummary(card,(volume?.Name??"历史")+"  ·  "+(related?x.Title+" · ":"")+x.Role,Info.Bytes(x.Bytes));
                        Ui.Explanation(x.Evidence+"  ·  "+x.Files.ToString("N0")+" 个文件","Hint").Gap(6).AddTo(card);
                        if(x.Path!="")Ui.PathText(x.Path).Gap(7).AddTo(card);
                        var b=Ui.Btn(x.Path==""?"查看计量路径":"在分析中查看",()=>BrowsePlace(x),"Link").Gap(7).AddTo(card);
                        b.IsEnabled=volume?.Generation>0;
                        if(x.Category==Kind.Shared)Ui.Explanation("共享空间只计算一次。确认主归属后会从共享项等量转出。","Hint").Gap(3).AddTo(card);
                        Ui.Card(card,12).Gap(8).AddTo(host);
                    }
                }
                if(owned.Length>0){Ui.Section("计入本对象").AddTo(host);Rows(owned,false);}
                if(associated.Length>0){Ui.Section("关联与共享 · 未重复计入").AddTo(host);Rows(associated,true);}
                if(list.Count==0)Ui.Explanation("尚无已计量的文件位置。","Hint").Gap(16).AddTo(host);
            }
            catch(Exception e){if(PaneContent.Content==host)status.Text="无法核对关联。"+Info.ShortError(e);}
        }
        private List<OwnerOption> Targets()
        {
            var options=Data.Volumes.SelectMany(v=>v.Breakdown)
                .Where(p=>!string.IsNullOrEmpty(p.Owner) && p.Kind is Kind.Game or Kind.App or Kind.Project)
                .Select(p=>new OwnerOption{Id=p.Owner,Kind=p.Kind,Label=p.Title}).ToList();
            options.AddRange(Data.Apps.Select(a=>new OwnerOption{Id=a.Id,Label=a.Name,Kind=AppPurpose.Resolve(a,GetPref(a.Id)).Name}));
            return options.GroupBy(x=>x.Id,Info.CI).Select(g=>g.First()).OrderBy(x=>x.Label,Info.CI).ToList();
        }
        internal async void EditOwnership(string volume,string key,string path)
        {
            var v=Data.Drive(volume);
            if(v==null || key==""){Toast("无法确认对象身份，请刷新。",true);return;}
            var panel=new StackPanel();int ticket=++requestPanel;
            ShowPanel("位置与归属",panel,null,507);
            try
            {
                var detail=await Task.Run(()=>Index.Detail(v,key,path));
                if(shuttingDown || ticket!=requestPanel || PaneContent.Content!=panel)return;
                Ui.Explanation(Path.GetFileName(path),"SectionTitle","Ink",18).AddTo(panel);
                Ui.PathText(path).Gap(6).AddTo(panel);
                AddSummary(panel,detail.Directory?"整个目录计入量":"实际占用",Info.Bytes(detail.Bytes));
                if(detail.Directory)
                {
                    AddSummary(panel,"已计量文件",detail.Files.ToString("N0")+" 个");
                    if(detail.Skipped>0)AddSummary(panel,"受限或跳过",detail.Skipped+" 项");
                    if(detail.Shared>0)AddSummary(panel,"包含共享",Info.Bytes(detail.Shared));
                }
                if(!detail.Directory && (detail.Links>1 || detail.Names.Count>1))
                {
                    Ui.Section("同一文件的多个路径").AddTo(panel);
                    Ui.Explanation("已找到 "+detail.Names.Count+" 个路径，文件系统报告 "+detail.Links+" 个链接。修正作用于同一个文件实体。","Hint").AddTo(panel);
                    foreach(string location in detail.Names.Take(24))Ui.PathText(location).Gap(5).AddTo(panel);
                }
                if(detail.Reason!="")
                {
                    Ui.Section("为什么算在这里").AddTo(panel);
                    Ui.Explanation(detail.Title+" · "+detail.Role+"\n"+detail.Reason,"Body","Sub",13).Gap(4).AddTo(panel);
                }
                else Ui.Explanation("这个目录有不同的用途，子项可分别核对。","Hint").Gap(8).AddTo(panel);
                if(detail.Category==Kind.System)
                {
                    Ui.Explanation("Windows 系统项目仅供查看，不能在这里更正归属或迁移。").Gap(10).AddTo(panel);
                    return;
                }
                if(detail.Owner!="")Ui.Btn("查看关联与跨盘占用",()=>ShowOwnership(detail.Owner,detail.Title),"Link").Gap().AddTo(panel);
                if(!v.Supported || detail.Path.Length<=3)
                {
                    Ui.Explanation("磁盘离线或该位置是卷根，不允许修改归属。","Hint").Gap(12).AddTo(panel);return;
                }
                var last=Db.Reviews(volume).LastOrDefault(x=>x.Key==key);
                if(detail.Directory && detail.Category!=Kind.System && (last==null || last.Disabled))
                {
                    var profile=AiSettings.Load(Db);
                    string label=profile.IsDeepSeek?"用 DeepSeek 复核这个目录…":"用模型复核这个目录…";
                    Ui.Btn(label,()=>ReviewOne(detail),"Flat").Gap(8).AddTo(panel);
                }
                if(last!=null && !last.Disabled)
                    Ui.Btn("撤销上次更正",()=>UndoRule(last),"Link").Gap(8).AddTo(panel);
                if (detail.Directory && detail.Files>0)
                    Ui.Btn("选择其中一部分更正…",()=>SelectRange(detail),"Link").Gap(6).AddTo(panel);
                Ui.Section("更正归属").AddTo(panel);
                Ui.Explanation(detail.Directory?"范围为这个目录及其内容，独立的安装根、子工程和更具体的纠正会单独判断。":"只修改该文件及它的硬链接。","Hint").AddTo(panel);
                var choices=new ComboBox{ItemsSource=Kind.Main.Select(Kind.Display).ToArray(),MinHeight=33}.Gap(10).AddTo(panel);
                var associateOnly=new CheckBox{Content="仅关联，不改变原分类"}.Gap(6).AddTo(panel);
                string Chosen()=>associateOnly.IsChecked==true?"仅关联":Kind.FromDisplay(choices.SelectedItem as string);
                var targets=new ComboBox{MinHeight=33,IsTextSearchEnabled=true}.Gap().AddTo(panel);
                var suggested=Path.GetFileName(path);
                var name=Ui.Edit(suggested,"新归属名称").Gap().AddTo(panel);name.MaxLength=90;
                var options=Targets();
                var note=Ui.Explanation("","Hint","Sub",13).Gap(9).AddTo(panel);
                targets.SelectionChanged+=(s,e)=>name.Visibility=Ui.Show((targets.SelectedItem as OwnerOption)?.Id=="");
                void ChangeTargets()
                {
                    choices.IsEnabled=associateOnly.IsChecked!=true;
                    string cat=Chosen();
                    var list=options.Where(x=>cat=="仅关联" ? x.Id!=detail.Owner : x.Kind==cat).ToList();
                    if(cat!="仅关联")list.Insert(0,new OwnerOption{Id="",Kind=cat,Label=cat==Kind.Project?"设为独立项目 / 拆出子项目":"使用独立名称"});
                    targets.ItemsSource=list;
                    targets.SelectedIndex=list.Count==0?-1:0;
                    notice();
                    void notice()
                    {
                        note.Text=cat=="仅关联"?"主归属和容量保持不变，目标对象可以查到这份资料。":
                            cat==Kind.Project?"选已有项目可以合并归属。原文件的位置和名称保持不变。":"更正只改变本机分类，不能解除系统或应用保护。";
                    }
                }
                choices.SelectionChanged+=(s,e)=>ChangeTargets();
                associateOnly.Click+=(s,e)=>ChangeTargets();
                choices.SelectedItem=Kind.Display(Kind.Personal(detail.Category)?detail.Category:Kind.Project);
                var save=Ui.Btn("预览更正",()=>
                {
                    if(!(targets.SelectedItem is OwnerOption target)){Toast("请选择一个关联对象。");return;}
                    string cat=Chosen();
                    bool link=cat=="仅关联";
                    string title=target.Id!=""?target.Label:Info.Clean(name.Text,90);
                    if(title==""){Toast("请填写名称。");return;}
                    var rule=new ReviewRule{Volume=volume,Key=key,Subtree=detail.Directory,Batch=Guid.NewGuid().ToString("N")};
                    if(link)
                    {
                        if(last!=null && !last.Disabled)
                        {
                            rule.Kind=last.Kind;rule.Role=last.Role;rule.Title=last.Title;rule.Owner=last.Owner;rule.Association=last.Association;
                        }
                        rule.Association=Ownership.MergeLinks(rule.Association,target.Id);
                    }
                    else
                    {
                        rule.Owner=target.Id==""?"manual:"+Info.Id(volume+"|"+key+"|"+cat):target.Id;
                        rule.Kind=cat;rule.Title=title;rule.Role=cat==Kind.Project?"项目资料":"人工归属";
                    }
                    string scope=(detail.Directory?"目录范围共 ":"文件计入 ")+Info.Bytes(detail.Bytes)+"，"+detail.Files+" 个已计量文件。"+
                        (detail.Shared>0?"含共享 "+Info.Bytes(detail.Shared)+"。":"")+(detail.Skipped>0?"跳过 "+detail.Skipped+" 项。":"");
                    if(!Ui.Confirm(this,link?"确认仅添加关联":"确认更正归属",
                        (link?"关联至 ":"归入 "+Kind.Display(cat)+" / ")+title+"\n\n"+scope+"\n仅更新本机分类，可撤销。不会移动、重命名或删除磁盘文件。","保存"))return;
                    _ = ApplyReviews(new[]{(detail,rule)});
                },"Primary").Gap(15).AddTo(panel);
                save.HorizontalAlignment=HorizontalAlignment.Right;
            }
            catch(Exception ex){if(PaneContent.Content==panel)Ui.Explanation(Info.ShortError(ex),"Body","Sub").AddTo(panel);}
        }
        internal async Task<bool> ApplyReviews((IndexedDetail Detail,ReviewRule Rule)[] changes)
        {
            if(!Idle() || changes.Length==0)return false;
            await WaitForSilent();
            var before=Data.Copy();var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            var result=await Run("保存归属并核对占用",(ct,p)=>
            {
                var revisions=new Dictionary<string,long>();
                foreach(var pair in changes)
                {
                    ct.ThrowIfCancellationRequested();
                    var d=pair.Detail;var volume=before.Drive(d.Volume);
                    if(d.Volume!=pair.Rule.Volume || d.Key!=pair.Rule.Key || volume?.Supported!=true ||
                       d.Generation!=volume.Generation || d.Revision!=volume.Revision || !Ntfs.SafeParents(d.Path,out _) ||
                       Ntfs.VolumeAt(d.Path).Id!=volume.Id || Ntfs.TryTag(d.Path)!=d.Key)throw new IOException("对象或索引已变化，请刷新后重新确认。");
                    if(!revisions.ContainsKey(d.Volume))revisions[d.Volume]=Db.RuleRevision(d.Volume);
                }
                Db.SaveReviews(changes.Select(x=>x.Rule));
                var snap=before;
                foreach(string vol in revisions.Keys)
                {
                    var disk=snap.Drive(vol);
                    snap=Index.Update(snap,vol,prefs,ct,p,testRoot:IsTest?disk.IndexRoot:null,metadataOnly:true);
                    if(snap.Drive(vol).Measured!=disk.Measured)throw new IOException("计量发生变化，请重新核对。");
                }
                return snap;
            });
            if(result==null)
            {
                ReloadPersisted();
                Toast("更正未全部核实。已记录的更正会在下次核对时应用，可在设置中撤销。",true);
                return false;
            }
            HideDrawer();ShowIndex(result);Toast("已更新归属，磁盘文件保持原样。");return true;
        }
        private void ReloadPersisted()
        {
            if(shuttingDown)return;
            var durable=Db.ReadSnapshot();
            if(!IsTest)durable.RefreshOnline(Ntfs.Drives());
            Index.Restore(durable);ShowIndex(durable);
        }
        internal async void UndoRule(ReviewRule last)
        {
            if(!Idle() || !Ui.Confirm(this,"撤销这批分类更正","将恢复之前的归属，保留之后的手动修改。不会改动文件。","撤销"))return;
            await WaitForSilent();
            var before=Data.Copy();var prefs=Prefs.ToDictionary(x=>x.Key,x=>x.Value.Copy(),Info.CI);
            var result=await Run("撤销更正",(ct,p)=>
            {
                var changed=Db.UndoReviews(last.Batch);
                var snap=before;
                foreach(string vol in changed.Select(x=>x.Volume).Distinct())
                {
                    var v=snap.Drive(vol);
                    if(v?.Supported==true && v.Generation>0)snap=Index.Update(snap,vol,prefs,ct,p,testRoot:IsTest?v.IndexRoot:null,metadataOnly:true);
                }
                return snap;
            });
            if(result==null){ReloadPersisted();return;}
            HideDrawer();ShowIndex(result);Toast("已撤销仍有效的更正，离线位置将在下次核对时更新。");
        }
        internal void ReviewHistory()
        {
            var body=new StackPanel();
            Ui.Explanation("按批次撤销，后来单独修改过的对象不会被覆盖。","Hint").AddTo(body);
            var entries=Db.Reviews().GroupBy(x=>(x.Volume,x.Key)).Select(x=>x.Last()).Where(x=>!x.Disabled && x.Batch!="")
                .GroupBy(x=>x.Batch).OrderByDescending(g=>g.Max(x=>x.Seq)).ToList();
            if(entries.Count==0)Ui.Explanation("还没有保存过更正。","Body").Gap(15).AddTo(body);
            foreach(var group in entries)
            {
                var first=group.First();
                string name=first.Title!=""?first.Title:"关联记录";
                Ui.Pair(Ui.Explanation(first.Origin+" · "+name+"  ("+group.Count()+")"),Ui.Btn("撤销",()=>UndoRule(first),"Link")).Gap(9).AddTo(body);
                Ui.Explanation(Info.Time(new DateTime(first.Changed,DateTimeKind.Utc)),"Hint").AddTo(body);
            }
            ShowPanel("已保存的归属更正",body);
        }
    }
}
