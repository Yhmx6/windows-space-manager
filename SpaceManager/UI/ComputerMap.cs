using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SpaceManager
{
    internal sealed partial class DriveData
    {
        internal readonly int Included, Unindexed, Missing, Old, Limited;
        internal static Volume[] Online(Snapshot s)=>s.Volumes.Where(x=>x.Online && x.Total>0 && !string.IsNullOrEmpty(x.Id))
            .GroupBy(x=>x.Id,Info.CI).Select(g=>g.OrderByDescending(x=>x.Generation).First()).ToArray();

        // 此对象没有 NTFS 身份，也不发布到 Snapshot。只汇总各卷已计量的主归属。
        internal DriveData(Snapshot snap,Dictionary<string,Preference> prefs)
        {
            var volumes=Online(snap);
            SourceDisks=volumes;
            Included=volumes.Length;
            Missing=snap.Volumes.Count(v=>!v.Online || v.Total<=0 || string.IsNullOrEmpty(v.Id));
            Unindexed=volumes.Count(v=>!v.Legacy && v.Generation<=0);
            Old=volumes.Count(v=>v.Legacy);
            Limited=volumes.Count(v=>!v.WholeVolumeKnown || v.NeedsCheck || v.IndexError!=null || v.Difference<0);
            Classified=Included>0 && Unindexed==0 && Old==0;
            Stale=Old+Limited>0;
            Disk=new Volume{Id=VolumeScreen.EveryDisk,Root="全部磁盘",Format="汇总",Online=Included>0,Removable=true,
                Total=volumes.Sum(v=>v.Total),Free=volumes.Sum(v=>v.WholeVolumeKnown?v.Free:v.Available),
                Available=volumes.Sum(v=>v.Available),Measured=volumes.Sum(v=>v.Measured)};
            var contents=new List<SpaceLeaf>();
            var apps=new Dictionary<string,SpaceLeaf>(Info.CI);
            foreach(var d in volumes)
            {
                var data=new DriveData(d,snap,prefs);
                int n=0;
                foreach(var g in data.Groups)
                foreach(var original in g.Items)
                {
                    if(original.App!=null)
                    {
                        var key=original.Category+"|"+original.App.Id;
                        if(!apps.TryGetValue(key,out var a))
                        {
                            prefs.TryGetValue(original.App.Id,out var pref);
                            a=new SpaceLeaf{Id=original.App.Id,Name=original.Name,Category=original.Category,Subcategory=original.Subcategory,
                                Source=new AppRow(original.App.App,snap,pref,null,null,false),Bytes=0};
                            apps.Add(key,a);
                            contents.Add(a);Applications.Add(a);
                        }
                        a.Bytes=checked((a.Bytes??0)+(original.Bytes??0));
                        a.Partial|=original.Partial;
                        if(!a.OriginLabel.Split('、').Contains(d.Name))
                            a.OriginLabel+=(a.OriginLabel==""?"":"、")+d.Name;
                        continue;
                    }
                    // 只归并已核实的对象标识，不按名称合并目录或同名工程。
                    if(original.Source is StoragePart verified && ObjectAccount.CanUnify(verified))
                    {
                        string code="part|"+verified.Kind+"|"+verified.Owner;
                        if(!apps.TryGetValue(code,out var bucket))
                        {
                            bucket=new SpaceLeaf{Id=original.Id,Name=original.Name,Category=verified.Kind,Source=verified,
                                Subcategory=original.Subcategory,Bytes=0,Origin=d.Id,ArtworkCatalog=original.ArtworkCatalog};
                            apps.Add(code,bucket);contents.Add(bucket);
                        }
                        bucket.Bytes=checked((bucket.Bytes??0)+verified.Bytes);
                        bucket.OriginLabel+=(bucket.OriginLabel==""?"":"、")+d.Name;
                        continue;
                    }
                    contents.Add(new SpaceLeaf{Id=d.Id+"|"+(++n)+"|"+original.Id,Origin=d.Id,OriginLabel=d.Name,
                        Name=original.Name,Category=original.Category,Bytes=original.Bytes,Partial=original.Partial,
                        Subcategory=original.Subcategory,Source=original.Source,ArtworkCatalog=original.ArtworkCatalog});
                }
            }
            foreach(var group in contents.GroupBy(x=>new { x.Category, x.Name }).Where(g=>g.Count()>1))
                foreach(var item in group.Where(x=>x.Origin!=""))item.Name+=" · "+item.OriginLabel;
            Assigned=Applications.Sum(x=>x.Bytes??0);
            Groups=contents.GroupBy(x=>x.Category).Select(g=>SpaceNode.Group("section:"+g.Key,g.Key,g))
                .OrderByDescending(x=>x.Bytes).ThenBy(x=>x.Name).ToList();
        }
    }

    public partial class VolumeScreen
    {
        internal const string EveryDisk="scope:all-online";
        internal bool IsCombined=>Selected==EveryDisk;
        private DriveData ScopeData()=>IsCombined?new DriveData(Host.Data,Host.Prefs):
            Drive==null?null:new DriveData(Drive,Host.Data,Host.Prefs);
        internal void RefreshScope()
        {
            if(IsCombined||Comparing)_=Host.RefreshAll();
            else _=Host.RefreshDisk(Drive);
        }
        private void QuickScan(object sender,RoutedEventArgs e)
        {
            if(IsCombined)ShowDisks(false);else RefreshScope();
        }
        private void OpenComputer(object sender,RoutedEventArgs e)=>SwitchTab(EveryDisk);
        private void ShowProportionClick(object sender,RoutedEventArgs e)=>ShowProportions();
        private void ShowTool(object sender,RoutedEventArgs e)=>Host.ShowSpaceTool((sender as Button)?.Tag as string??"more",Selected);
        private void UpdateCaption(Volume d)
        {
            var section=Map.Group;
            string text=d==null?"连接磁盘后重新扫描":section!=null?
                Kind.Display(section.Name)+"    ·    "+Info.Bytes(section.Bytes??0)+"    ·    "+
                    (waitingForPage?"读取明细中":expanded?(Map.Expanded==null?"已全部展开":"已全部展开  ·  上下滚动查看"):objectCount>objectLimit?
                        $"第 {objectOffset+1:N0}–{Math.Min(objectCount,objectOffset+objectLimit):N0} 项，共 {objectCount:N0} 项":
                        objectCount.ToString("N0")+" 项   ·   占比按本分类计算"):
                (IsCombined?"全部磁盘":d.Name+"  "+Desk.Label(d))+"   ·   已用 "+Info.Bytes(d.Used,2)+" / "+Info.Bytes(d.Total);
            if(section?.Name==Kind.System)
                text="Windows 系统 · 只读    "+Info.Bytes(section.Bytes,2)+(Map.Data.Split.MissingReserve>0?"   ·   部分预留量未知":"");
            if(section==null && d?.Online==true && !IsCombined && d.Generation==0 && !d.Legacy)
                text=d.Supported?d.Name+"   尚未扫描，按 F5 开始":d.Name+"   仅支持 NTFS 磁盘分析";
            if(d?.Online==false)text=IsCombined?"暂无可汇总的在线磁盘":d.Name+" 已离线，显示上次结果";
            if(section==null && Map.Data!=null && Map.Data.Classified)
            {
                var split=Map.Data.Split;
                if(!split.Used.HasValue)text=(IsCombined?"全部磁盘":d.Name)+"   ·   整卷已用待核对";
                if(split.Used.HasValue)
                    text=(IsCombined?"全部磁盘":d.Name+"  "+Desk.Label(d))+"   ·   已用 "+
                        UsageSplit.Comparable(split.Used,split.Used)+" / "+Info.Bytes(d.Total,2);
                text+="   ·   分类合计 "+(split.Used.HasValue?UsageSplit.Comparable(Map.Data.PrimaryBytes,split.Used):Info.Bytes(Map.Data.PrimaryBytes,2));
                if(ActualWidth<1000 && split.Used.HasValue)
                    text="已用 "+UsageSplit.Comparable(split.Used,split.Used)+"   ·   分类 "+UsageSplit.Comparable(Map.Data.PrimaryBytes,split.Used);
            }
            bool unindexed=IsCombined?Host.Data.Volumes.Any(v=>v.Supported && v.Generation==0):d?.Supported==true && d.Generation==0;
            ScanEntry.Visibility=Ui.Show(unindexed && section==null);
            ScanEntry.Content=IsCombined?"选择磁盘":"扫描本盘";
            ScanEntry.IsEnabled=!Host.Busy;
            bool warn=d?.Online==true && d.Total>0 && d.Available<d.Total/10 && Host.Db.Flag("lowSpaceHint");
            if(warn)text="剩余不足 10%   ·   "+text;
            MapCaption.Foreground=warn?Ui.Color("Red"):Desk.Dim;
            MapCaption.Text=text;MapCaption.ToolTip=text;
            RatioLink.IsEnabled=d?.Total>0;
        }
        private sealed class Position
        {
            internal string Level,Focus,Source,Query;
            internal bool Tail,Search;
            internal int Page;
            internal NavFrame Frame;
            internal NavFrame[] Stack;
        }
        private readonly Dictionary<string,Position> positions=new Dictionary<string,Position>(Info.CI);
        private void RememberPlace()
        {
            if(string.IsNullOrEmpty(Selected)||Comparing)return;
            if(positions.Count>=32)positions.Remove(positions.Keys.First());
            positions[Selected]=new Position{Level=Level,Tail=tail,Page=Analysis!=null?mapPage:Map.Lines?.Page??0,
                Search=Searching,Query=Find.Text,Focus=mapFocus,Source=savedDisk,
                Frame=Analysis?.Copy(),Stack=ancestors.Reverse().Select(x=>x.Copy()).ToArray()};
        }
        internal void SwitchTab(string id)
        {
            bool same=id==Selected;
            string category=!same && Analysis==null && !Searching && !Comparing && Kind.Paged(Level)?Level:"";
            bool mapClick=Analysis==null && !Searching && !Comparing;
            if(!same)RememberPlace();
            SelectDrive(id);
            if(id!=Selected || same)return;
            if(mapClick)
            {
                if(category!=""){Level=category;tail=false;Render(false);}
                return;
            }
            if(!positions.TryGetValue(id,out var p))return;
            if(!IsCombined && Drive?.Online!=true)return;
            Level=p.Level;tail=p.Tail;
            savedDisk=p.Source;mapFocus=p.Focus;mapPage=p.Page;
            if(p.Frame!=null)
            {
                if(p.Frame.Mode!="search" && Host.Data.Drive(p.Frame.Volume)?.Online!=true){Level="";tail=false;Render(false);return;}
                Analysis=p.Frame.Copy();
                foreach(var item in p.Stack)ancestors.Push(item.Copy());
                ActivateFrame();
            }
            else
            {
                if(p.Search){Find.Text=p.Query;SearchPanel.Visibility=Visibility.Visible;delay.Stop();}
                Render(false);Map.Lines?.Move(p.Page-Map.Lines.Page);
            }
        }
        internal void ShowDisks(bool browse,IReadOnlyList<SpaceEvidence> reports=null)
        {
            var panel=new StackPanel();
            var snapshot=Host.Data;
            if(!browse && reports==null)
            {
                var checkable=DriveData.Online(snapshot).Where(v=>v.Supported && v.Generation>0 && v.IndexError==null).ToArray();
                var recent=checkable.Select(Host.PreviousBalance).ToArray();
                if(recent.Length>0 && recent.All(r=>r!=null))reports=recent;
            }
            if(reports!=null)
            {
                snapshot=snapshot.Copy();
                foreach(var result in reports)
                {
                    int at=snapshot.Volumes.FindIndex(v=>v.Id==result.Disk.Id);
                    if(at>=0)snapshot.Volumes[at]=result.Disk;
                }
            }
            var all=new DriveData(snapshot,Host.Prefs);
            Ui.Explanation(browse?"选择一块在线磁盘，打开它的根目录。":
                "在线 "+all.Included+" 块    ·    总容量 "+Info.Bytes(all.Disk.Total)+"    ·    可用 "+Info.Bytes(all.Disk.Available),"Body","Ink",15).AddTo(panel);
            if(!browse)
            {
                SummaryOutsideMap(panel,all,reports);
                Ui.Section("逐盘查看").AddTo(panel);
            }
            foreach(var disk in snapshot.Volumes)
            {
                var info=new StackPanel();
                string status=!disk.Online?"已离线，未计入":disk.Total<=0?"暂无容量，未计入":!disk.Supported?"仅显示容量":
                    disk.Legacy?"沿用旧汇总":disk.Generation==0?"尚未完整扫描":!disk.WholeVolumeKnown?"仅可用量可信":
                    disk.IndexError!=null || disk.NeedsCheck || disk.Difference<0?"需要重新扫描":"已扫描";
                Ui.Pair(Ui.Text(disk.Name+"  "+Desk.Label(disk),"SectionTitle"),Ui.Text(status,"Hint")).AddTo(info);
                if(disk.Online && disk.Total>0)
                {
                    var split=new UsageSplit(new[]{disk});
                    string hint=(split.Used.HasValue?"已用 "+Info.Bytes(split.Used,2):"整卷已用待核对")+"    ·    可用 "+Info.Bytes(disk.Available,2);
                    Ui.Text(hint,"Body","Sub",13).Gap(5).AddTo(info);
                    if(!browse && split.Inconsistent)Ui.Explanation("这块磁盘的分项与总量有出入，请复核。","Hint","Red").Gap(4).AddTo(info);
                    if(!browse && split.Other.HasValue)
                        Ui.Explanation("个人内容 "+Info.Bytes(split.Personal,2)+"    ·    Windows 系统 "+Info.Bytes(split.SystemTotal,2)+"    ·    其他已用 "+Info.Bytes(split.Other,2)+
                            "    ·    其中，文件统计以外 "+Info.Bytes(split.Gap,2),"Hint","Dim",12.5).Gap(4).AddTo(info);
                    if(!browse && split.Other.HasValue)
                    {
                        var review=new GapReview(new[]{disk},reports);
                        Ui.Explanation(review.Unknown.HasValue?"还没查明来源的空间  "+Info.Bytes(review.Unknown,2):
                            "读数有出入，请重新核对。","Hint","Green",12.5).Gap(4).AddTo(info);
                    }
                    var row=Ui.Row().Gap(6).AddTo(info);
                    if(browse)
                    {
                        Ui.Btn("浏览根目录",()=>{Host.HideDrawer();Host.OpenFiles(disk.Root,true,disk.Id);},"Link").AddTo(row).IsEnabled=disk.Supported;
                    }
                    else
                    {
                        Ui.Btn("查看概览",()=>{Host.HideDrawer();SelectDrive(disk.Id);},"Link").AddTo(row);
                        Ui.Btn("用量详情",()=>Host.ShowBalance(disk,reports?.FirstOrDefault(x=>x.Disk.Id==disk.Id)),"Link").Gap(0,0,12).AddTo(row);
                        if(disk.Supported)Ui.Btn("扫描本盘",()=>{Host.HideDrawer();_=Host.RefreshDisk(disk);},"Link").Gap(0,0,12).AddTo(row);
                    }
                }
                Ui.Card(info,13).Gap(8).AddTo(panel);
            }
            if(browse){Host.ShowPanel("选择要浏览的磁盘",panel,null,495);return;}
            var footer=Ui.Row();
            if(all.SourceDisks.Any(d=>d.Supported && d.Generation>0 && d.IndexError==null))
                Ui.Btn("再查一次（只读）",Host.VerifyAllBalances,"Flat").Gap(0,0,0,8).AddTo(footer);
            Ui.Btn("扫描全部磁盘",()=>{Host.HideDrawer();_=Host.RefreshAll();},"Primary").AddTo(footer);
            Host.ShowPanel("全部磁盘的用量与核对",panel,footer,550,"balance:all");
        }

        internal void ShowProportions()
        {
            var data=ScopeData();
            if(data==null)return;
            var current=data.Group(Level);
            var list=current==null?data.Primary:current.Items.Select(SpaceNode.One).ToList();
            var basis=current?.Bytes??data.Disk.Total;
            var panel=new StackPanel();
            Ui.Explanation((current==null?"按整盘容量":"按“"+Kind.Display(Level)+"”合计")+" "+Info.Bytes(basis)+" 计算。条形长度使用相同比例。","Body","Ink",14).Gap(0,10).AddTo(panel);
            int limit=0;
            void Next()
            {
                foreach(var node in list.Skip(limit).Take(40))
                {
                    var block=new StackPanel();
                    var name=Ui.Text(Kind.Display(node.Name),"Body","Ink",14);
                    name.ToolTip=node.Name;
                    Ui.Pair(name,Ui.Text(Info.Bytes(node.Bytes)+"    "+Desk.Percent(node.Bytes,basis),"Body","Sub",13)).AddTo(block);
                    new ProgressBar{Height=5,Maximum=Math.Max(1,basis),Value=node.Bytes??0}.Gap(7,3).AddTo(block);
                    var btn=Ui.Btn(node.Name,()=>{Host.HideDrawer();Open(node);},"Quiet").Gap(2).AddTo(panel);
                    btn.Content=block;btn.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                }
                limit+=40;
                if(limit<list.Count)
                {
                    Button more=null;
                    more=Ui.Btn("显示更多",()=>{panel.Children.Remove(more);Next();},"Link").AddTo(panel);
                }
            }
            Next();
            if(current==null)
            {
                var split=data.Split;
                Ui.Explanation("个人内容 "+Info.Bytes(split.Personal,2)+"   ·   Windows 系统 "+Info.Bytes(split.SystemTotal,2)+
                    "   ·   其他已用 "+(split.Other.HasValue?Info.Bytes(split.Other,2):"待核对")+"。当前账户可用 "+
                    Info.Bytes(data.Disk.Available)+"   ·   "+Desk.Percent(data.Disk.Available,data.Disk.Total)+"。").Gap(12).AddTo(panel);
                if(split.MissingReserve>0)Ui.Explanation("系统预留量未全部取得，当前只统计已核实的部分。","Hint").Gap(4).AddTo(panel);
            }
            Host.ShowPanel("按比例查看占用",panel,null,518);
        }
    }
}
