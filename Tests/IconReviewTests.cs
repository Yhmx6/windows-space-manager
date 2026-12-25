using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Collections.Generic;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void IconReviewTests()
        {
            var app=IsolatedApp();
            var db=new Store(Dir("离线取图库"));
            var snap=ReferenceData();AttachPreviewIcons(snap);db.SaveSnapshot(snap);
            var win=QAWindow(db);
            try
            {
                ArtworkIdentityTests(win,snap,db);
                Case("A10f • 标题与文件名不同的主程序、发布商冲突、工具程序与相同分值歧义",()=>{
                    int Rank(string file,string company="样本公司",string desc="样本工作台")=>
                        InstalledArtwork.Score("样本工作台","样本公司",file,"样本工作台",desc,company,file,false);
                    Require(Rank("Sample.exe")>0);
                    Eq(Rank("uninstall.exe"),0);Eq(Rank("SampleHelper.exe"),0);
                    Eq(Rank("Sample.exe","另一个发布商"),0);Eq(Rank("Sample.exe","样本公司","工具"),0);
                    Require(InstalledArtwork.Score("Studio Render File Editor 5.2","Publisher","SRFE.exe","SRFE","SRFE","","srfe.exe",true)>0);
                    Eq(InstalledArtwork.Score("Studio Render File Editor 5.2","Publisher","SRFE.exe","SRFE","SRFE","","srfe.exe",false),0);
                    Require(InstalledArtwork.Pick(new[]{new IconCandidate{Key="A",Rank=122},new IconCandidate{Key="B",Rank=122}},out var ambiguous)==null && ambiguous);
                    string folder=Dir("演示版本元数据");
                    var file=Path.Combine(folder,"SpaceManager.exe");File.Copy(typeof(MainWindow).Assembly.Location,file);
                    var vol=Ntfs.VolumeAt(file);var root=new ArtworkRoot{Path=folder,Volume=vol.Id};
                    var chosen=InstalledArtwork.Find(Info.Title,"YHMX",new[]{root},out _);
                    Require(chosen?.Key==Ntfs.TryTag(file),"版本信息准确匹配真实的程序集"+chosen?.Source);
                    var fake=Path.Combine(folder,"Unknown.exe");File.Copy(file,fake);
                    Require(InstalledArtwork.Find(Info.Title,"YHMX",new[]{root},out _)?.Key==Ntfs.TryTag(file),"文件内部原名与未知副本不能混淆");
                    root.Volume="wrong-volume";Require(InstalledArtwork.Find(Info.Title,"YHMX",new[]{root},out _)==null);
                });
                Case("A10g • 多入口仅使用包级标志，不误选第一个入口，禁止越界",()=>{
                    string r=Dir(@"WindowsApps\Lab.Multiple_2.1.0.0_x64__1234567890abc"),asset=MakeFolder(r,"Assets");
                    File.Copy(snap.Apps[1].IconPath,Path.Combine(asset,"Brand.png"));
                    string file=Path.Combine(r,"AppxManifest.xml");
                    var xml="<Package><Identity Name='Lab.Multiple' Version='2.1.0.0'/><Properties><Logo>Assets/Brand.png</Logo></Properties><Applications>"+
                        "<Application Id='First'><VisualElements DisplayName='一'/></Application><Application Id='Second'><VisualElements DisplayName='二'/></Application></Applications></Package>";
                    File.WriteAllText(file,xml);
                    ManifestArtwork Check(bool whole)=>PackageArtwork.Read(r,"Lab.Multiple_1234567890abc","测试集合","2.1.0.0",128,whole);
                    Require(Check(false).Ambiguous);
                    var found=Check(true);
                    Require(!found.Ambiguous && found.Files.Single().Source=="应用包统一标志");
                    File.WriteAllText(file,xml.Replace("Assets/Brand.png","../Brand.png"));
                    Require(Check(true).Ambiguous&&Check(true).Files.Count==0);
                });
                Case("A10h • 离线核对列表按占用筛选，缺失项可检查，不发起模型与文件任务",()=>{
                    var a=new Installed{Id="no-art-1",Name="星屿编辑器",Kind="桌面应用",Roots={new RootInfo{Bytes=588L<<20,VolId="demo:C",Path=@"Z:\Synthetic\星屿"}}};
                    win.Data.Apps.Add(a);
                    var list=MainWindow.ArtworkTargets(win.Data,100L<<20);
                    Require(list.Any(x=>x.Id==a.Id) && !MainWindow.ArtworkTargets(win.Data,1L<<30).Any(x=>x.Id==a.Id));
                    var task=win.CheckArtwork();SpinUntil(()=>task.IsCompleted,24000);task.GetAwaiter().GetResult();
                    Require(win.PaneTitle.Text.Contains("图标")&&Descendants<TextBlock>(win.PaneContent).Any(t=>t.Text.Contains("星屿编辑器")));
                    Shot(win.Frame,"artwork-review");
                    Eq(db.Jobs().Count,0);Eq(db.Spending().Requests,0);win.HideDrawer();
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
