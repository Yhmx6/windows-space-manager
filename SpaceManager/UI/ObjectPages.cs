using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Collections.Generic;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private CancellationTokenSource objectRead;
        private string objectScope="";
        private bool byLocation,waitingForPage;
        private long objectCount;
        private void ToggleLocations(object sender,RoutedEventArgs args)
        {
            byLocation=!byLocation;expandedAnchor=objectOffset=pivot=0;anchorKey="";Render(false);
        }
        private int objectOffset,objectLimit,displayedOffset=-1;
        internal bool LoadingObjects=>objectRead!=null;
        internal int ObjectOffset=>objectOffset;
        private void PriorObjects(object sender,RoutedEventArgs e)=>StepObjects(-1);
        private void FollowingObjects(object sender,RoutedEventArgs e)=>StepObjects(1);
        private void StepObjects(int direction)
        {
            if(waitingForPage || direction>0 && !NextObjects.IsEnabled || direction<0 && !PrevObjects.IsEnabled)return;
            objectOffset=pivot=Math.Max(0,objectOffset+direction*objectLimit);anchorKey="";
            Render(false);
        }
        private void StopObjectPage()
        {
            waitingForPage=false;
            if(objectRead!=null){objectRead.Cancel();objectRead=null;}
            if(Level==""){expanded=false;objectScope="";objectOffset=pivot=0;anchorKey="";}
        }
        private void Stepper(bool more,bool ready)
        {
            waitingForPage=!ready;
            bool pages=more || objectOffset>0 || (!ready && PageSteps.IsVisible);
            OverviewLinks.Visibility=Visibility.Collapsed;
            DensityTools.Visibility=Ui.Show(objectCount>0);
            PageSteps.Visibility=Ui.Show(!expanded && pages);
            PrevObjects.IsEnabled=!expanded && ready && objectOffset>0;
            NextObjects.IsEnabled=!expanded && ready && more;
            UpdateDensityUi();UpdatePagerCaption();
        }
        private async void ShowObjects(DriveData data,bool motion)
        {
            StopObjectPage();
            tail=false;
            var snapshot=Host.Data;
            string scope=Selected,category=Level;
            string frame=scope+"|"+category;
            bool same=frame==objectScope && Map.Group?.Name==category && Map.Data?.Disk.Id==scope;
            if(expanded && Map.Expanded!=null && same)expandedAnchor=Map.Expanded.TopIndex;
            if(frame!=objectScope){expanded=false;objectOffset=pivot=0;anchorKey="";objectScope=frame;byLocation=false;}
            int priorLimit=objectLimit;
            int priorStart=displayedOffset;
            objectLimit=PageLimit(data.Group(category));
            objectOffset=expanded?0:pivot/objectLimit*objectLimit;
            bool hadFocus=Map.IsKeyboardFocusWithin;
            Map.Automatic=!expanded && density==0;
            Map.ExpandedLayout=expanded;
            var group=data.Group(category);
            if(group==null)
            {
                group=SpaceNode.Group("section:"+category,category,Array.Empty<SpaceLeaf>());
                data.Groups.Add(group);
            }
            bool effects=motion && !Host.IsTest && !Host.Db.Flag("disableMotion") && SystemParameters.ClientAreaAnimation;
            void Display(SpaceLeaf[] rows,string note,bool more,bool ready)
            {
                bool patch=ready && same && !motion && rows.Length>0 && Map.PageObjects?.Length==rows.Length &&
                    Map.Layer!=null && Map.Tiles.Count==rows.Length && Map.PageObjects.Select(RowKey).SequenceEqual(rows.Select(RowKey),Info.CI);
                displayedOffset=ready?objectOffset:-1;
                Map.ShowPage(data,category,rows,note,effects && ready,patch);
                Stepper(more,ready);UpdateTrail();
                Focusable=true;
                if(Diffused.Opacity!=1)UpdateGlass();
                if(ready && rows.Length>0 && !expanded)
                {
                    int target=anchorKey.Length==0?-1:Array.FindIndex(rows,x=>Info.CI.Equals(anchorKey,RowKey(x)));
                    if(target<0)target=Math.Max(0,Math.Min(rows.Length-1,pivot-objectOffset));
                    pivot=objectOffset+target;anchorKey=RowKey(rows[target]);
                    if(hadFocus && !patch && !Host.Shade.IsVisible)
                    {
                        var next=Map.Tiles[target];
                        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{
                            if(next.IsLoaded && !Host.Shade.IsVisible && !Searching &&
                                (System.Windows.Input.Keyboard.FocusedElement==null || Map.IsKeyboardFocusWithin))next.Focus();
                        }));
                    }
                }
            }
            var disks=IsCombined?DriveData.Online(snapshot):new[]{Drive};
            long previousCount=objectCount;
            objectCount=group.Items.Length;
            Map.ToolTip=null;LocationsMode.Visibility=Visibility.Collapsed;
            if(group.Items.Length==0)
            {
                objectOffset=pivot=0;anchorKey="";
                Display(Array.Empty<SpaceLeaf>(),!data.Classified?"当前范围尚未扫描，可按 F5 核对":
                    "这里没有已计量的"+Kind.Display(category)+"，可以切换磁盘或返回概览。",false,true);
                return;
            }
            bool indexed=Host.Index.Exists && disks.All(v=>v!=null && v.IndexError==null && (v.Generation>0 ||
                !v.Breakdown.Any(b=>b.Kind==category && b.Bytes>0)));
            bool files=indexed && Kind.ByFile(category);
            LocationsMode.Visibility=Ui.Show(files);
            LocationsMode.Content=byLocation?"按文件查看":"按位置查看";
            bool direct=files && !byLocation;
            if(!direct)
            {
                if(expanded && group.Items.Length>objectLimit)
                {
                    Map.Expand(data,category,objectCount,expandedAnchor,async (from,size,ct)=>{
                        var list=group.Items.Skip(from).Take(size).ToArray();
                        if(indexed && category==Kind.Project)
                        {
                            var copies=list.Select(l=>new SpaceLeaf{Id=l.Id,Category=l.Category,Origin=l.Origin,
                                OriginLabel=l.OriginLabel,Name=l.Name,Bytes=l.Bytes,Source=l.Source,Subcategory=l.Subcategory}).ToArray();
                            await Task.Run(()=>Host.Index.LoadPosters(copies,snapshot,scope,ct),ct);
                            list=copies;
                        }
                        return list;
                    });
                    Stepper(false,true);UpdateTrail();return;
                }
                if(!expanded && same && anchorKey.Length>0)
                {
                    int pos=Array.FindIndex(group.Items,x=>Info.CI.Equals(anchorKey,RowKey(x)));
                    if(pos>=0){pivot=pos;objectOffset=pos/objectLimit*objectLimit;}
                }
                objectOffset=Math.Min(objectOffset,(group.Items.Length-1)/objectLimit*objectLimit);
                var rows=group.Items.Skip(objectOffset).Take(objectLimit).ToArray();
                Display(rows,"",objectOffset+rows.Length<group.Items.Length,true);
                if(!indexed || category!=Kind.Project)return;
                // 先绘制名称，封面查询在独立连接完成，之后只更新仍在这一页的方块。
                using var source=objectRead=new CancellationTokenSource();
                var originals=rows.Select(x=>new SpaceLeaf{Category=x.Category,Id=x.Id,Origin=x.Origin,Source=x.Source}).ToArray();
                try
                {
                    await Task.Run(()=>Host.Index.LoadPosters(originals,snapshot,scope,source.Token));
                    if(source!=objectRead || scope!=Selected || category!=Level || Analysis!=null || Comparing)return;
                    for(int i=0;i<rows.Length;i++)
                    {
                        rows[i].Source=originals[i].Source;
                        var tile=Map.Tiles.FirstOrDefault(t=>t.Node.Leaf==rows[i]);
                        if(tile!=null)tile.UpdateNode(SpaceNode.One(rows[i]),group.Bytes??0);
                    }
                }
                catch(Exception e) when(e is OperationCanceledException or Microsoft.Data.Sqlite.SqliteException ||
                    Discovery.Recoverable(e)){ /* 封面不可用时仍保留类型图标。 */ }
                finally{if(objectRead==source){objectRead=null;UpdateUsage();}}
                return;
            }
            using var request=objectRead=new CancellationTokenSource();
            int start=objectOffset,limit=objectLimit;
            // 后台重查同一页时保留可见方块。换页、切盘和按位置/文件切换时才显示等待状态。
            if(same && priorStart==start && priorLimit==limit && Map.PageObjects?.Length>0 &&
                Map.PageObjects.All(x=>(x.Source as StoragePart)?.Entry!=null))
            {
                objectCount=previousCount;
                Stepper(objectOffset+Map.PageObjects.Length<objectCount,false);
            }
            else Display(Array.Empty<SpaceLeaf>(),"正在读取"+Kind.Display(category)+"…",group.Items.Length>limit,false);
            try
            {
                var page=await Task.Run(()=>Host.Index.CategoryFiles(disks,category,start,limit,request.Token));
                if(objectRead!=request || Selected!=scope || category!=Level || Analysis!=null || Comparing)return;
                objectRead=null;
                if(page.Rows.Count==0 && start>0)
                {
                    pivot=page.TotalFiles<=start?(int)Math.Max(0,page.TotalFiles-1):0;anchorKey="";
                    objectOffset=pivot/limit*limit;Render(false);return;
                }
                objectCount=page.TotalFiles;
                SpaceLeaf[] ConvertPage(CatalogPage batch)
                {
                    var entries=batch.Rows.Select(entry=>new SpaceLeaf{Id="entity:"+entry.Identity,Name=entry.Name,
                    Bytes=entry.Bytes,Source=entry.ToPart(),Category=category,Subcategory=entry.Type,
                    Origin=entry.Volume,OriginLabel=snapshot.Drive(entry.Volume)?.Name??""}).ToArray();
                    foreach(var duplicates in entries.GroupBy(r=>r.Name,Info.CI).Where(g=>g.Count()>1))
                        foreach(var item in duplicates)item.Name+="  ·  "+item.OriginLabel;
                    return entries;
                }
                if(expanded && page.HasMore)
                {
                    Map.Expand(data,category,objectCount,expandedAnchor,async (from,size,ct)=>{
                        var batch=await Task.Run(()=>Host.Index.CategoryFiles(disks,category,from,size,ct),ct);
                        ct.ThrowIfCancellationRequested();
                        if(batch.TotalFiles!=objectCount || batch.TotalBytes!=group.Bytes)
                            throw new InvalidOperationException("索引已变化");
                        return ConvertPage(batch);
                    });
                    Stepper(false,true);UpdateTrail();return;
                }
                Display(ConvertPage(page),"没有占用磁盘空间的文件。",page.HasMore,true);
            }
            catch(OperationCanceledException){}
            catch(Exception ex)
            {
                if(objectRead!=request || Analysis!=null || Comparing)return;
                objectRead=null;
                Display(Array.Empty<SpaceLeaf>(),"索引已变化，请按 F5 重新核对。",false,true);
                Map.ToolTip=Info.ShortError(ex);
            }
            finally{if(objectRead==request)objectRead=null;}
        }
    }
}
