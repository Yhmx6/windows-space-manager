using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ArtworkRelayTests()
        {
            var app=IsolatedApp();
            var db=new Store(Dir("图标控件库"));
            var g=ReferenceData();AttachPreviewIcons(g);
            string Local(string name,int i)
            {
                var p=Path.Combine(Dir("专用图标"),name+".png"); File.Copy(g.Apps[i].IconPath,p);return p;
            }
            string package=Dir(@"WindowsApps\Lab.ShareTarget_1.0.0.0_x64__0123456789abc");
            string path=Path.Combine(package,"AppxManifest.xml");
            const string family="Lab.ShareTarget_0123456789abc";
            string asset=Path.Combine(MakeFolder(package,"Assets"),"Lab.Square.scale-150.png");
            File.Copy(g.Apps[1].IconPath,asset);
            string manifest="<Package xmlns='http://schemas.microsoft.com/appx/manifest/foundation/windows10' xmlns:uap='http://schemas.microsoft.com/appx/manifest/uap/windows10'>"+
                "<Identity Name='Lab.ShareTarget' Version='1.0.0.0'/><Applications><Application Id='share'><uap:VisualElements DisplayName='协作台' "+
                "AppListEntry='none' Square150x150Logo='Assets\\Lab.Square.png'/></Application></Applications></Package>";
            File.WriteAllText(path,manifest);
            string exe=Path.Combine(Dir("模拟客户端"),"steam.exe");
            File.Copy(typeof(MainWindow).Assembly.Location,exe);
            string client=Path.GetDirectoryName(exe);
            string logo=Path.Combine(client,"Mark.ico");
            File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"SpaceManager.exe"),Path.Combine(client,"辅助程序.exe"));
            File.Copy(g.Apps[2].IconPath,logo);
            var v=Ntfs.VolumeAt(package);
            var steam=Fixture("Steam",client,v);
            steam.Id="synthetic-steam";
            steam.Publisher="Valve Corporation";
            steam.Exe=steam.IconPath=Path.Combine(client,"uninstall.exe");
            var wb=Fixture("协作台",package,v);
            wb.Kind="商店应用";wb.Id="msix:"+family;wb.PackageFamily=family;wb.Version="1.0.0.0";
            wb.Roots[0].Source="系统包安装目录";
            var data=new Snapshot{Apps={steam,wb},Volumes={v}};
            string game1=Local("晨光",2),game2=Local("潮汐",3);
            foreach(var (id,title,file) in new[]{("4294967200","远岸",game1),("4294967201","潮汐",game2)})
                data.Apps.Add(new Installed{SteamId=id,Id="steam:"+id,Name=title,IconPath=file,Kind="Steam 游戏",
                    Roots={new RootInfo{VolId=v.Id,Path=Dir("库"+id),Role="游戏本体"}}});
            var other=new Volume{Id="fixture-b",Online=true,Format="NTFS",Root=Kind.Is(v.Root,@"X:\")?@"Y:\":@"X:\",Total=300L<<30,Free=200L<<30};
            data.Volumes.Add(other);
            foreach(var d in data.Volumes)
            {
                d.Generation=1;d.Measured=0;
                foreach(var a in data.Apps.Where(x=>d==v || x==wb))
                {
                    long amount=(1L<<30)*(data.Apps.IndexOf(a)+1);
                    if(d==v)a.Roots[0].Bytes=amount;
                    else a.Roots.Add(new RootInfo{Path=d.Root+"测试资料",Role="模型资料",Bytes=amount,VolId=d.Id});
                    d.Breakdown.Add(new StoragePart{Owner=a.Id,Kind=a.SteamId!=""?Kind.Game:Kind.App,Title=a.Name,Bytes=amount});
                    d.Measured+=amount;
                }
            }
            var win=QAWindow(db);
            win.Data.Volumes.AddRange(data.Volumes);win.Data.Apps.AddRange(data.Apps);win.Home.Reload();
            var view=win.Home.Surface;
            try
            {
                Case("A10a • 只读包清单、多入口拒绝误配、点号文件名和受限变体",()=>
                {
                    ManifestArtwork Read()=>PackageArtwork.Read(package,family,"协作台","1.0.0.0",144);
                    Require(Read().Files.Any(a=>Ntfs.Same(a.Path,asset)));
                    Require(PackageArtwork.Read(package,family,"协作台","9.0.0.0",96).Files.Count==0);
                    Require(PackageArtwork.Read(package,"Other_0123456789abc","协作台","1.0.0.0",96).Files.Count==0);
                    try
                    {
                        var second="<Application Id='other'><uap:VisualElements DisplayName='协作台' Square150x150Logo='Assets\\Lab.Square.png'/></Application>";
                        File.WriteAllText(path,manifest.Replace("</Applications>",second+"</Applications>"));
                        Require(Read().Ambiguous && Read().Files.Count==0);
                        foreach(var unsafeName in new[]{@"..\Logo.png",@"C:\Logo.png",@"\\server\logo.png","https://invalid.example/logo.png","%Temp%/logo.png"})
                        {
                            File.WriteAllText(path,manifest.Replace(@"Assets\Lab.Square.png",unsafeName));
                            Eq(Read().Files.Count,0);
                        }
                        File.WriteAllText(path,"<!DOCTYPE x [<!ENTITY demo 'bad'>]>"+manifest);
                        Eq(Read().Files.Count,0);
                    }
                    finally{File.WriteAllText(path,manifest);}
                });
                Case("A10b • 只读快捷方式匹配本机目标、资源索引，拒绝网络引用、参数和截断",()=>
                {
                    var bytes=new byte[1024];
                    void I(int pos,int n)=>BitConverter.GetBytes(n).CopyTo(bytes,pos);
                    I(0,76);new Guid("00021401-0000-0000-C000-000000000046").ToByteArray().CopyTo(bytes,4);
                    I(20,0xC2);I(56,-13);
                    int start=76, size=60+Encoding.Unicode.GetByteCount(exe)+2;
                    I(start,size);I(start+4,36);I(start+8,1);I(start+12,36);I(start+16,52);I(start+24,55);I(start+28,60);I(start+36,16);I(start+40,3);
                    Encoding.Unicode.GetBytes(exe).CopyTo(bytes,start+60);
                    BitConverter.GetBytes((ushort)logo.Length).CopyTo(bytes,start+size);
                    Encoding.Unicode.GetBytes(logo).CopyTo(bytes,start+size+2);
                    var lnk=Path.Combine(client,"样本.lnk");File.WriteAllBytes(lnk,bytes);
                    var candidate=ShortcutArtwork.Read(lnk,new IconCandidate{Path=exe,Volume=v.Id,Key=Ntfs.TryTag(exe)});
                    Require(candidate!=null && candidate.Number==-13 && Ntfs.Same(candidate.Path,logo));
                    Require(ShortcutArtwork.Read(lnk,new IconCandidate{Path=exe,Key="replaced"})==null);
                    I(start+8,3);Require(!ShortcutArtwork.Parse(bytes,out _,out _,out _));
                    I(start+8,1);I(20,0xe2);Require(!ShortcutArtwork.Parse(bytes,out _,out _,out _));
                    I(20,0xc2);
                    for(int n=0;n<start+size+2;n+=7)
                        Require(!ShortcutArtwork.Parse(bytes.Take(n).ToArray(),out _,out _,out _));
                });
                Case("A10c • 冷启动、连续刷新、切盘与主题切换后核对控件的实际绘制图案",()=>
                {
                    Icons.UseProfile(db);
                    Console.WriteLine(RenderProof.Verify(win,data.Apps.ToArray(),Pump,3));
                    var fake=data.Apps.Last().Copy();
                    fake.IconPath=exe;fake.Exe=exe;
                    Require(!ProductArtwork.Sources(fake,null).Any());
                    Require(Icons.InfoFor(wb.Id).Source.Contains("清单"));
                    Eq(db.Jobs().Count,0);
                });
                Case("A10d • 手选失效保留偏好、单项重试、旧资源回写与恢复自动",()=>
                {
                    var pinned=Local("自选",6);
                    var untouched=Icons.ForApp(steam,data);
                    var first=Icons.ForApp(wb,data).Result;
                    Icons.SetChoice(db,wb.Id,Icons.LocalChoice(pinned));
                    var manual=Icons.ForApp(wb,data).Result;
                    Require(manual!=null && manual!=first && Icons.HasChoice(wb.Id));
                    Require(ReferenceEquals(untouched,Icons.ForApp(steam,data)));
                    File.Move(pinned,pinned+".失效");
                    Icons.ExpireChanged(new[]{Path.GetDirectoryName(pinned)},false);
                    Require(Icons.ForApp(wb,data).Result!=null && Icons.InfoFor(wb.Id).Note.Contains("失效"));
                    Require(ReferenceEquals(untouched,Icons.ForApp(steam,data)));
                    Icons.SetChoice(db,wb.Id,null);
                    Require(!Icons.HasChoice(wb.Id) && Icons.ForApp(wb,data).Result!=null);
                    win.InspectApp(wb);Pump();
                    var retry=Descendants<Button>(win.PaneContent).Single(x=>AutomationProperties.GetName(x)=="重试图标");
                    long ticket=Icons.Ticket(wb.Id);
                    Click(retry);
                    SpinUntil(()=>Icons.InfoFor(wb.Id)?.Decoded==true);
                    Require(ticket!=Icons.Ticket(wb.Id));
                    Require(ReferenceEquals(untouched,Icons.ForApp(steam,data)));win.HideDrawer();
                    var late=Icons.ForApp(wb,data);
                    Icons.InvalidateOne(wb.Id);
                    var now=Icons.ForApp(wb,data);
                    Require(!ReferenceEquals(now,late) && now.Result!=null);
                    Eq(db.Jobs().Count,0);
                });
                Case("A10e • 非登记游戏跨盘取图，拒绝同名 Mod、卷身份不符与离线来源，手动图标优先",()=>
                {
                    const string owner="product:自建测试游戏";
                    var local=new StoragePart{Kind=Kind.Game,Owner=owner,Title="自建测试游戏",Role="客户端与账户资料",Path=other.Root+"资料",Bytes=216467456};
                    var clientImage=Icons.LocalChoice(game1);
                    clientImage.Source="已核验的本机安装目录";clientImage.Rank=142;
                    var modImage=Icons.LocalChoice(game2);
                    modImage.Source="已核验的本机安装目录";modImage.Rank=192;
                    var here=other.Copy();here.Generation=11;here.Breakdown=new List<StoragePart>{local};
                    var there=v.Copy();there.Generation=15;
                    there.Breakdown=new List<StoragePart>{
                        new StoragePart{Kind=Kind.Game,Owner="game-mod:test",Title=local.Title,Association=owner,Art=new List<IconCandidate>{modImage},Bytes=777},
                        new StoragePart{Kind=Kind.Game,Owner=owner,Title=local.Title,Role="游戏本体",Art=new List<IconCandidate>{clientImage},Bytes=555}
                    };
                    var sample=new Snapshot{Volumes={here,there}};
                    var tree=new DriveData(here,sample,new Dictionary<string,Preference>());
                    var leaf=tree.Group(Kind.Game).Items.Single();
                    Require(ReferenceEquals(leaf.Source,local) && local.Art==null && leaf.Bytes==local.Bytes);
                    var tile=new SpaceTile(SpaceNode.One(leaf),Desk.Focus,false,false);
                    SpinUntil(()=>tile.HasArtwork);
                    Require(Icons.InfoFor(owner).Path==game1);
                    Require(Icons.ForOwner(owner,sample).Result!=null && Icons.InfoFor(owner).Path==game1);
                    var off=sample.Copy();off.Drive(v.Id).Online=false;
                    tile.RefreshProductImage(off,new[]{v.Id});Pump(80);
                    Require(!tile.HasArtwork && Icons.ForOwner(owner,off).Result==null);
                    var unrelated=sample.Copy();
                    unrelated.Drive(v.Id).Breakdown=there.Breakdown.Take(1).ToList();
                    Require(Icons.ForOwner(owner,unrelated).Result==null);
                    var bad=sample.Copy();var wrong=Icons.LocalChoice(game1);wrong.Volume="other-volume";
                    bad.Drive(v.Id).Breakdown.Last().Art=new List<IconCandidate>{wrong};
                    Require(Icons.ForOwner(owner,bad).Result==null);
                    tile.RefreshProductImage(sample,new[]{v.Id});SpinUntil(()=>tile.HasArtwork);
                    Icons.SetChoice(db,owner,Icons.LocalChoice(game2));
                    Require(Icons.ForOwner(owner,sample).Result!=null && Icons.InfoFor(owner).Path==game2);
                    Icons.SetChoice(db,owner,null);
                    Require(Icons.ForOwner(owner,sample).Result!=null && Icons.InfoFor(owner).Path==game1);
                    Require(local.Art==null && tree.Assigned==local.Bytes && db.Jobs().Count==0);
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
