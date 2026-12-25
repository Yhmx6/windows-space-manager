using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ArtworkTests()
        {
            var app=IsolatedApp();
            var path=Dir("图标识别");
            var store=new Store(Dir("封面缓存"));
            var sample=DemoLibrary(path);
            var synthetic=ReferenceData();AttachPreviewIcons(synthetic);
            var v=sample.Volumes[0];
            var first=Path.Combine(path,@"游戏库甲\WeGameApps\星岛列车 (711)");
            var art1=Path.Combine(first,"icon.png");
            var art2=Path.Combine(path,@"游戏库甲\WeGameApps\晨雾山谷\gameicon.png");
            File.Copy(synthetic.Apps[0].IconPath,art1);
            File.Copy(synthetic.Apps[1].IconPath,art2);
            string generated=MakeFolder(path,@"dist\verification\qa-samples\空间 测试 "+Guid.NewGuid().ToString("N"));
            string fake=MakeFolder(generated,@"WeGameApps\虚构游戏");
            string marker=MakeFolder(fake,"rail_files");
            File.WriteAllText(Path.Combine(marker,"rail_game_identify.json"),"{\"game_id\":8888}");
            Blob(MakeFolder(fake,"WeGameLauncher"),"launcher.exe");
            Blob(MakeFolder(fake,"content"),"data.pak");
            string steamCache=MakeFolder(path,@"平台\appcache\librarycache\4312");
            string appId="4312";string steamLogo=Path.Combine(steamCache,"icon.png");
            File.Copy(synthetic.Apps[0].IconPath,steamLogo);
            var index=new FileIndex(store);
            var data=index.Update(sample,v.Id,store.Preferences(),default,full:true,testRoot:path);
            var disk=data.Volumes.Single();
            disk.Total=5242880;disk.Available=disk.Free=disk.Total-disk.Measured-8192;
            disk.Label="测试工作盘";
            store.SaveSnapshot(data);
            var win=QAWindow(store);
            try
            {
                ImageSource WaitFor(Task<ImageSource> pending)
                {
                    SpinUntil(()=>pending.IsCompleted,8000);
                    return pending.GetAwaiter().GetResult();
                }
                Case("ART-01 • 按游戏身份匹配本体和图标，排除卸载器与辅助程序",()=>
                {
                    var x=disk.Breakdown.Single(p=>p.Owner=="wegame:711");
                    var y=disk.Breakdown.Single(p=>p.Owner=="wegame:922");
                    Require(x.Art.Any(i=>Ntfs.Same(i.Path,art1)) && y.Art.Any(i=>Ntfs.Same(i.Path,art2)));
                    var image1=WaitFor(Icons.ForPart(x));var image2=WaitFor(Icons.ForPart(y));
                    Require(image1!=null && image2!=null && image1.IsFrozen && image2.IsFrozen && !ReferenceEquals(image1,image2));
                    Eq(ProductArtwork.Score("工具","a",Kind.App,path,path,"Uninstall.exe"),0);
                    Eq(ProductArtwork.Score("游戏","a",Kind.Game,path,path,"CrashReporter.exe"),0);
                    Require(ProductArtwork.Score("白银之城","a",Kind.Game,path,path,"SilverPalaceClient.exe")>120);
                    Eq(Discovery.ResourceIndex("\"C:\\demo, demo.dll\",-125"),-125);
                    Eq(Discovery.ResourceIndex("sample"),0);
                });
                Case("ART-02 • 本机程序和 Steam 按 AppID 取图，无法解码时尝试下一候选",()=>
                {
                    string exe=typeof(MainWindow).Assembly.Location;
                    Require(WaitFor(Icons.Get(exe)) is BitmapSource icon && icon.PixelWidth>=32);
                    var list=ProductArtwork.SteamIcons(appId,new[]{Path.Combine(path,"平台")}).ToArray();
                    Require(list.Contains(steamLogo,Info.CI));
                    Require(!ProductArtwork.SteamIcons("../xx",new[]{path}).Any());
                    var corrupt=Blob(path,"bad.ico");
                    Require(WaitFor(Icons.Resolve("demo",new[]{new IconCandidate{Path=corrupt,Rank=150},new IconCandidate{Path=steamLogo,Rank=90}}))!=null);
                    Require(WaitFor(Icons.Get(@"\\server\拒绝读取\图标.png"))==null);
                });
                Case("ART-03 • 手选图标、重读偏好、同名替换失效与恢复自动",()=>
                {
                    var manual=Path.Combine(path,"自选.png");
                    File.Copy(art2,manual);
                    var item=Icons.LocalChoice(manual);
                    Icons.SetChoice(store,"manual-demo",item);Icons.UseProfile(store);
                    Require(Icons.HasChoice("manual-demo") && WaitFor(Icons.Resolve("manual-demo",null))!=null);
                    File.Move(manual,manual+".old");File.Copy(art1,manual);Icons.Invalidate();
                    Require(WaitFor(Icons.Resolve("manual-demo",null))==null);
                    Icons.SetChoice(store,"manual-demo",null);Require(!Icons.HasChoice("manual-demo"));
                    Require(File.Exists(manual) && File.Exists(manual+".old") && store.Jobs().Count==0);
                });
                Case("ART-04 • 游戏方块实际呈现图标，深浅主题切换后正常",()=>
                {
                    var surface=win.Home.Surface;
                    surface.Level=Kind.Game;surface.Render(false);Pump(100);
                    Require(surface.Map.Tiles.Count==2);
                    SpinUntil(()=>surface.Map.Tiles.All(t=>t.HasArtwork));
                    CheckMap(surface,1);
                    surface.ToggleNight();Pump(120);SpinUntil(()=>surface.Map.Tiles.All(t=>t.HasArtwork));
                    surface.ToggleNight();Pump(120);
                    Eq(win.Db.Jobs().Count,0);
                });
                Case("ART-06 • 商店应用仅按本机包标识取图，拒绝路径与网址",()=>
                {
                    Require(ShellArtwork.IsId("Demo.Reader_0123456789abc!App"));
                    foreach(string unsafeId in new[]{@"X:\Desktop\File","https://example.invalid/a!b","a!b!c","!App","Reader!","App!../bad"})
                        Require(!ShellArtwork.IsId(unsafeId));
                    string variant=Path.Combine(path,"StoreLogo.scale-200.png");
                    File.Copy(art1,variant);
                    var fallback=new Installed{Name="不存在的包",Id="fake-store",PackageFamily="Demo.Offline_0123456789abc",IconPath=Path.Combine(path,"StoreLogo.png")};
                    Require(WaitFor(Icons.ForApp(fallback,data))!=null);
                });
                Case("ART-05 • 隔离样本模拟游戏保留占用但不进真实游戏库",()=>
                {
                    Require(!disk.Breakdown.Any(x=>x.Owner=="wegame:8888"));
                    var test=disk.Breakdown.Single(x=>x.Owner=="internal:qa-fixtures");
                    Eq(test.Kind,Kind.Project);Eq(test.Files,3L);
                    Eq(disk.Breakdown.Sum(x=>x.Bytes),disk.Measured);
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
