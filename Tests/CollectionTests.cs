using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 只操作本次创建的三个编号目录。逐项核对卷、父链及实体后移除测试样本，不递归清空目录。
        private sealed class ThreeVolumes:IDisposable
        {
            private readonly Dictionary<string,string> made=new Dictionary<string,string>(Info.CI);
            internal readonly string First,Second,Third;
            internal readonly Volume A,B,C;
            internal ThreeVolumes()
            {
                var token="WSM-Lab-"+Guid.NewGuid().ToString("N");
                First=Create(Path.GetTempPath(),token);
                Second=Create(SecondaryRoot,token);
                Third=Create(Root,token);
                A=Ntfs.VolumeAt(First);B=Ntfs.VolumeAt(Second);C=Ntfs.VolumeAt(Third);
                Require(new[]{A.Id,B.Id,C.Id}.Distinct().Count()==3 && A.CanChange && B.CanChange && C.CanChange);
            }
            private string Create(string parent,string name)
            {
                var p=Ntfs.Normalize(Path.Combine(parent,name));
                Require(Ntfs.Under(p,parent) && Ntfs.SafeParents(parent,out _) && !Directory.Exists(p) && !File.Exists(p));
                Directory.CreateDirectory(p);made.Add(p,Ntfs.Fact(p).TagKey);return p;
            }
            private void Known(string path)
            {
                Require(made.TryGetValue(path,out string key)&&Ntfs.SafeParents(path,out _) && Ntfs.TryTag(path)==key);
            }
            internal string Folder(string dir,string name){Known(dir);return Create(dir,name);}
            internal string FileAt(string dir,string name,byte[] body)
            {
                Known(dir);
                var path=Ntfs.Normalize(Path.Combine(dir,name));Require(Ntfs.Same(Path.GetDirectoryName(path),dir));
                using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    stream.Write(body,0,body.Length);
                made.Add(path,Ntfs.Fact(path).TagKey);return path;
            }
            internal string Rename(string path,string destination)
            {
                Known(path);Known(Path.GetDirectoryName(destination));
                File.Move(path,destination);made.Add(destination,made[path]);made.Remove(path);
                Known(destination);return destination;
            }
            internal string RelocateFixtureFolder(string path,string name)
            {
                Known(path);
                string parent=Path.GetDirectoryName(path);Known(parent);
                string target=Path.Combine(parent,name);
                Require(Ntfs.Same(Path.GetDirectoryName(target),parent) && !Directory.Exists(target) && !File.Exists(target));
                var children=made.Where(x=>Ntfs.Inside(x.Key,path)).ToArray();
                foreach(var item in children)Known(item.Key);
                Directory.Move(path,target);
                foreach(var item in children)
                {
                    string next=target+item.Key.Substring(path.Length);made.Remove(item.Key);
                    made.Add(next,item.Value);Known(next);
                }
                return target;
            }
            internal void Overwrite(string path,byte[] bytes)
            {
                Known(path);File.WriteAllBytes(path,bytes);Known(path);
            }
            internal Snapshot Scan(Store store,Snapshot start=null)
            {
                var snap=start??new Snapshot{Volumes={A,B,C}};
                var index=new FileIndex(store);var prefs=store.Preferences();
                foreach(var pair in new[]{(A,First),(B,Second),(C,Third)})
                    snap=index.Update(snap,pair.Item1.Id,prefs,default,full:true,testRoot:pair.Item2);
                return snap;
            }
            public void Dispose()
            {
                foreach(var path in made.Keys.OrderByDescending(p=>p.Length))
                {
                    Require(new[]{First,Second,Third}.Any(r=>!string.IsNullOrEmpty(r)&&Ntfs.Inside(path,r)));
                    Known(path);
                    for(int step=0;;step++)
                    {
                        try
                        {
                            Known(path);
                            if(Directory.Exists(path))Directory.Delete(path,false);else File.Delete(path);
                            break;
                        }
                        catch(IOException) when(step<30){Thread.Sleep(100);}
                    }
                }
            }
        }

        private static void CollectionTests()
        {
            using var disks=new ThreeVolumes();
            var name=Dir("三个卷的合集");
            var photo=disks.FileAt(disks.First,"原始照片.jpg",new byte[8192]);
            var project=disks.Folder(disks.Second,"沿海工程");
            disks.Folder(project,"src");disks.FileAt(project,"地点.csproj",new byte[4096]);
            var note=disks.FileAt(disks.Third,"旅行笔记.md",new byte[16384]);
            var folder=disks.Folder(disks.First,"存档");
            string one="",two="";
            long bytes=0;
            using(var store=new Store(name))
            {
                var snap=disks.Scan(store);var idx=new FileIndex(store);
                bytes=snap.Volumes.Sum(x=>x.Measured);
                Case("K01 • 创建空合集、中英文同名保护、重命名、多卷挑选及多合集不重复",()=>{
                    one=store.NameCollection("海岛记录");two=store.NameCollection("Empty");
                    Require(store.Collections().Count==2 && store.Collections().All(x=>x.Count==0));
                    try{store.NameCollection(" empty ");throw new Exception();}catch(ArgumentException){}
                    try{store.NameCollection("\t");throw new Exception();}catch(ArgumentException){}
                    Eq(store.NameCollection("海岛之旅",one),one);
                    var a=idx.AtPath(snap.Drive(disks.A.Id),photo);var b=idx.AtPath(snap.Drive(disks.B.Id),project);
                    var c=idx.AtPath(snap.Drive(disks.C.Id),note);Require(b.Folder && b.Kind==Kind.Project);
                    var picked=idx.CheckSelection(snap,new[]{a,b,c,a},default);Eq(picked.Length,3);
                    Eq(store.AddMembers(one,picked),3);Eq(store.AddMembers(one,new[]{a}),0);
                    Eq(store.AddMembers(two,new[]{a}),1);
                    Eq(store.Collections().Single(x=>x.Id==one).Volumes,3L);
                    var all=idx.BrowseCatalog(snap.Volumes,"",0,100,default);
                    var names=new List<string>();
                    for(int i=0;i<all.Rows.Count;i+=2)
                    {
                        var page=idx.BrowseCatalog(snap.Volumes,"",i,2,default);
                        names.AddRange(page.Rows.Select(x=>x.Path));
                        Eq(page.HasMore,i+2<all.Rows.Count);
                    }
                    Require(names.SequenceEqual(all.Rows.Select(x=>x.Path)));
                    Eq(store.ReadSnapshot().Volumes.Sum(x=>x.Measured),bytes);Eq(store.Jobs().Count,0);
                    var stale=idx.AtPath(snap.Drive(disks.A.Id),photo);
                    disks.Rename(photo,Path.Combine(folder,"改名的新照片.jpg"));
                    try{idx.CheckSelection(snap,new[]{stale},default);throw new Exception("旧选择失效");}catch(IOException){}
                    disks.FileAt(disks.First,"原始照片.jpg",new byte[32768]);
                });
            }
            using(var store=new Store(name))
            {
                var idx=new FileIndex(store);
                var saved=store.ReadSnapshot();idx.Restore(saved);
                var original=store.Members(one);
                Case("K02 • 重启后原路径同名替换保留旧身份；重扫后追到原实体的新目录",()=>{
                    idx.ResolveMembers(saved,original,default);
                    Eq(original.Single(m=>m.Volume==disks.A.Id).State,MemberState.Replaced);
                    saved=disks.Scan(store,saved);
                    idx.ResolveMembers(saved,original,default);
                    var moved=original.Single(x=>x.Volume==disks.A.Id);
                    Eq(moved.State,MemberState.Moved);Eq(moved.Name,"改名的新照片.jpg");
                    Require(moved.Key!=Ntfs.TryTag(photo));store.RememberLocations(original);
                    Eq(store.Members(two).Single().LastPath,moved.Location);
                    Eq(saved.Volumes.Sum(x=>x.Measured),bytes+32768L);
                });
                Case("K03 • 离线与重新连接、移出和解散只影响当前合集，关闭重开与备份包含个人选择",()=>{
                    var old=store.ReadSnapshot().Volumes.Sum(x=>x.Measured);
                    saved.Drive(disks.B.Id).Online=false;idx.ResolveMembers(saved,original,default);
                    Eq(original.Single(m=>m.Volume==disks.B.Id).State,MemberState.Offline);
                    saved.Drive(disks.B.Id).Online=true;idx.ResolveMembers(saved,original,default);
                    Require(original.All(x=>x.Ready));
                    var backup=Dir("合集备份");store.BackupTo(Path.Combine(backup,"space.db"));
                    using(var check=new Store(backup))Eq(check.Members(one).Count,3);
                    Eq(store.RemoveMembers(one,original.Where(x=>x.Volume==disks.A.Id)),1);
                    Eq(store.Members(two).Count,1);Eq(store.Members(one).Count,2);
                    store.Dissolve(one);Eq(store.Collections().Count,1);Eq(store.Members(one).Count,0);
                    Eq(store.Members(two).Count,1);Eq(store.ReadSnapshot().Volumes.Sum(x=>x.Measured),old);
                    Require(File.Exists(photo) && Directory.Exists(project) && File.Exists(note));
                    Eq(store.Jobs().Count,0);
                });
            }
        }
        private static Button ButtonNamed(DependencyObject element,string name)=>
            Descendants<Button>(element).First(b=>AutomationProperties.GetName(b)==name && b.IsVisible);

        private static void CollectionUiTests()
        {
            var app=IsolatedApp();
            using var disks=new ThreeVolumes();
            var paint=disks.FileAt(disks.First,"山海之间.jpg",TestImage(new JpegBitmapEncoder(),800,560,1));
            var project=disks.Folder(disks.Second,"航拍剪辑");
            disks.FileAt(project,"合成.fcpxml",new byte[8192]);disks.Folder(project,"素材");
            var note=disks.FileAt(disks.Third,"出发日程.pdf",PdfFixture());
            var db=new Store(Dir("合集交互库"));var data=disks.Scan(db);
            var main=QAWindow(db);
            try
            {
                main.Width=1360;main.Height=780;Pump(140);
                main.Home.Surface.SelectDrive(disks.A.Id);main.CollectionsNav.IsChecked=true;Pump();
                var library=(CollectionsView)main.ContentArea.Content;
                Button Foot(string name)=>ButtonNamed(main.PaneFoot,name);
                Button Page(string name)=>ButtonNamed(library,name);
                void TickChoice(string name)
                {
                    CheckBox Box()=>Descendants<CheckBox>(main.PaneContent).FirstOrDefault(x=>
                        x.Tag is CatalogEntry row && row.Name==name);
                    SpinUntil(()=>Box()!=null);var check=Box();check.IsChecked=true;
                    check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,check));Pump(60);
                }
                void Rename(string name)
                {
                    var box=Descendants<TextBox>(main.PaneContent).Single();box.Text=name;
                    Click(Foot(main.PaneTitle.Text=="新建合集"?"创建空合集":"保存名称"));
                    SpinUntil(()=>!main.Shade.IsVisible);
                }
                Case("K04 • 独立侧栏、空合集、地图浏览、切盘和跨盘路径搜索保留勾选",()=>{
                    Eq(main.Current,PageId.Collections);
                    Click(Page("新建合集"));Rename("海岛拍摄");
                    Eq(library.Selected.Count,0L);Shot(main.Frame,"shelf-empty");
                    Click(Page("添加"));
                    var a=Descendants<Button>(main.PaneContent).Single(x=>x.Tag is Volume v && v.Id==disks.A.Id);
                    Click(a);TickChoice(Path.GetFileName(paint));
                    var scope=Descendants<ComboBox>(main.PaneContent).Single();
                    scope.SelectedIndex=Array.FindIndex(data.Volumes.OrderBy(v=>v.Name,Info.CI).ToArray(),v=>v.Id==disks.B.Id)+1;
                    Pump(90);Click(Descendants<Button>(main.PaneContent).Single(x=>x.Tag is Volume v && v.Id==disks.B.Id));
                    TickChoice(Path.GetFileName(project));scope.SelectedIndex=0;
                    var find=Descendants<TextBox>(main.PaneContent).Single();
                    find.Text=note;TickChoice(Path.GetFileName(note));
                    Click(Foot("查看已选成员"));Pump(100);Eq(Descendants<CheckBox>(main.PaneContent).Count(c=>c.IsChecked==true),3);
                    Shot(main.Frame,"shelf-pick");
                    Click(Foot("添加选中项"));
                    SpinUntil(()=>!main.Shade.IsVisible && !library.Loading && library.VisibleMembers.Count==3);
                    Require(library.VisibleMembers.All(x=>x.Ready));
                    Eq(library.Selected.Volumes,3L);Shot(main.Frame,"shelf-filled");
                });
                Case("K05 • 更名、重新打开、过滤、移出、解散与界面窄窗",()=>{
                    Click(Page("改名"));Rename("山海之间");SpinUntil(()=>!library.Loading);
                    Eq(library.Selected.Name,"山海之间");
                    main.Navigate(PageId.Home);main.Navigate(PageId.Collections);Pump(110);SpinUntil(()=>!library.Loading && library.VisibleMembers.Count==3);
                    var search=Descendants<TextBox>(library).Single(b=>AutomationProperties.GetName(b).Contains("成员"));
                    search.Text="日程";Pump();Shot(main.Frame,"shelf-filtered");
                    Eq(Descendants<Button>(library).Count(b=>AutomationProperties.GetName(b)=="打开实际位置"),1,"成员搜索后的定位按钮数");search.Clear();
                    for(int i=0;i<8;i++){main.Navigate(PageId.Home);main.Navigate(PageId.Collections);}
                    Pump(80);SpinUntil(()=>!library.Loading && library.VisibleMembers.Count==3);
                    main.Width=840;main.Height=545;Pump(180);Shot(main.Frame,"shelf-small");
                    var remove=Page("从合集移出");Click(remove);Click(Foot("移出"));SpinUntil(()=>!library.Loading);
                    Eq(library.Selected.Count,2L);
                    Click(Page("解散"));Click(Foot("解散合集"));Pump();
                    Eq(db.Collections().Count,0);Eq(db.Jobs().Count,0);
                    Require(File.Exists(paint) && File.Exists(note) && Directory.Exists(project));
                    main.Width=1360;main.Height=780;Pump();
                });
                Case("K06 • 从文件弹窗加入前先创建空合集，明确提交后定位原件",()=>{
                    main.Navigate(PageId.Home);var map=main.Home.Surface;
                    map.SelectDrive(disks.C.Id);map.Level=Kind.Docs;map.Render(false);
                    SpinUntil(()=>!map.LoadingObjects && map.Map.Tiles.Count==1);Click(map.Map.Tiles.Single());
                    SpinUntil(()=>Descendants<Button>(main.PaneFoot).Any(x=>AutomationProperties.GetName(x)=="加入合集"));
                    Click(Foot("加入合集"));RenameViaDetail();
                    void RenameViaDetail()
                    {
                        Descendants<TextBox>(main.PaneContent).Single().Text="日程";
                        Click(Foot("创建空合集"));
                        SpinUntil(()=>main.PaneTitle.Text=="加入合集");
                    }
                    Eq(db.Collections().Single().Count,0L);Click(Foot("加入合集"));
                    SpinUntil(()=>db.Collections().Single().Count==1);
                    main.Navigate(PageId.Collections);SpinUntil(()=>!library.Loading);
                    Click(Page("打开实际位置"));SpinUntil(()=>main.Current==PageId.Files && main.Files.DirectoryPath==disks.Third);
                    Eq(db.Jobs().Count,0);
                });
            }
            finally{main.ForceExit();Pump();app.Shutdown();}
        }
    }
}
