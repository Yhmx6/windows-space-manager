using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ArtworkIdentityTests(MainWindow win,Snapshot snap,Store db)
        {
            ImageSource Draw(StoragePart p)
            {
                var task=Icons.ForPart(p);
                SpinUntil(()=>task.IsCompleted,10000);
                return task.GetAwaiter().GetResult();
            }
            Case("I01 • 旧索引插件图被拦截、手动图标优先、启动器不代替客户程序",()=>{
                string root=Dir("真实来源");
                string folder=MakeFolder(root,@"plugins\某插件\assets");
                string file=Path.Combine(folder,"icon.png");File.Copy(snap.Apps[2].IconPath,file);
                string renamed=Path.Combine(root,"厂商.ico");File.Copy(file,renamed);
                var local=Icons.Get(renamed);SpinUntil(()=>local.IsCompleted,6000);
                Require(local.GetAwaiter().GetResult()!=null,"保留 PNG 格式的 .ico 文件");
                Eq(ProductArtwork.Score("文本编辑器","app:1",Kind.App,root,folder,"icon.png"),0);
                var part=new StoragePart{Owner="local-app:Codex",Title="Codex",Kind=Kind.App,Art=new List<IconCandidate>{
                    new IconCandidate{Path=file,Rank=90,Source="已核验的本机安装目录"}}};
                Require(Draw(part)==null);
                Icons.SetChoice(db,part.Owner,Icons.LocalChoice(file));
                Require(Draw(part)!=null);Eq(Icons.InfoFor(part.Owner).Source,"手动指定");
                Icons.SetChoice(db,part.Owner,null);
                Eq(ProductArtwork.Score("异环","app:2",Kind.Game,root,root,"NTELauncher.exe"),0);
                Require(ProductArtwork.Score("异环","app:2",Kind.Game,root,root,"NTEGame.exe")>120);
                Require(ProductArtwork.Score("Java 开发工具包","local-app:Java 开发工具包",Kind.App,root,
                    Path.Combine(root,"bin"),"javaw.exe")>100);
            });
            Case("I02 • 同包隐藏入口与浅色、深色资源，缺失或损坏候选退回，缓存跟随主题",()=>{
                string root=Dir(@"WindowsApps\Lab.Chat_2.0.0.0_x64__1234567890abc");
                string dir=MakeFolder(root,"Assets"),family="Lab.Chat_1234567890abc";
                string xml="<Package><Identity Name='Lab.Chat' Version='2.0.0.0'/><Applications>"+
                    "<Application Id='Aux'><VisualElements DisplayName='ChatGPT' AppListEntry='none' Square44x44Logo='Assets/Other.png'/></Application>"+
                    "<Application Id='App'><VisualElements DisplayName='ChatGPT' Square44x44Logo='Assets/Chat.png' Square150x150Logo='Assets/Tile.png'/></Application>"+
                    "</Applications></Package>";
                File.WriteAllText(Path.Combine(root,"AppxManifest.xml"),xml);
                var part=new StoragePart{Owner="msix:"+family,Title="ChatGPT",ArtworkFamily=family,ArtworkVersion="2.0.0.0",
                    PackageLocations=new[]{root},Kind=Kind.App};
                string light=Path.Combine(dir,"Chat.targetsize-96_altform-lightunplated.png");
                string dark=Path.Combine(dir,"Chat.altform-unplated_targetsize-96.png");
                string tile=Path.Combine(dir,"Tile.png");
                File.Copy(snap.Apps[0].IconPath,light);File.Copy(snap.Apps[1].IconPath,dark);
                File.Copy(snap.Apps[2].IconPath,tile);File.Copy(tile,Path.Combine(dir,"Other.png"));
                win.SetAppearance(false);Icons.SetScale(1);
                var a=Draw(part);Require(a!=null);Eq(Icons.InfoFor(part.Owner).Path,light);
                win.SetAppearance(true);var b=Draw(part);Require(b!=null && ToolMarks.Fingerprint(a)!=ToolMarks.Fingerprint(b));
                Eq(Icons.InfoFor(part.Owner).Path,dark);
                win.SetAppearance(false);Require(Draw(part)!=null);Eq(Icons.InfoFor(part.Owner).Path,light);
                File.WriteAllText(light,"破损");File.Delete(dark);Icons.InvalidateOne(part.Owner,false);
                Require(Draw(part)!=null);Eq(Icons.InfoFor(part.Owner).Path,tile);
            });
            Case("I04 • 应用包根目录必须同时包含三个已声明资源，缺少佐证不猜图",()=>{
                string root=Dir(@"WindowsApps\Lab.Compact_1.2.3.4_x64__1234567890abc");
                File.WriteAllText(Path.Combine(root,"AppxManifest.xml"),"<Package><Identity Name='Lab.Compact' Version='1.2.3.4'/>"+
                    "<Properties><Logo>Assets/Store.png</Logo></Properties><Applications><Application Id='Main'>"+
                    "<VisualElements DisplayName='样本' Square44x44Logo='Assets/Small.png' Square150x150Logo='Assets/Big.png'/>"+
                    "</Application></Applications></Package>");
                ManifestArtwork Select(bool whole=true)=>PackageArtwork.Read(root,"Lab.Compact_1234567890abc","样本","1.2.3.4",96,whole);
                foreach(string key in new[]{"Small","Big"})File.Copy(snap.Apps[0].IconPath,Path.Combine(root,key+".png"));
                Eq(Select().Files.Count,0);
                File.Copy(snap.Apps[1].IconPath,Path.Combine(root,"Store.png"));
                Eq(Select().Files.Count,3);Eq(Select(false).Files.Count,0);
            });
            Case("I03 • 三份离线工具标志可在实际取图线程独立解码，重名应用不套用",()=>{
                var ids=new HashSet<string>();
                foreach(var name in new[]{"pnpm","Hugging Face","Puppeteer","Windows 空间管理器"})
                {
                    var part=new StoragePart{Kind=Kind.App,Owner=name=="Windows 空间管理器"?LocalClassifier.ManagerId:"local-app:"+name,Title=name};
                    var image=Draw(part);
                    Require(image!=null && image.IsFrozen && image.Width>0,name+" "+Icons.InfoFor(part.Owner)?.Label);
                    string fingerprint=ToolMarks.Fingerprint(image);
                    Require(fingerprint!="" && ids.Add(fingerprint));
                    part.Owner="other:"+name;Require(Draw(part)==null);
                }
                var rows=new List<MainWindow.PictureStatus>{
                    new MainWindow.PictureStatus{Id="a",Name="主程序",Pixels="equal"},
                    new MainWindow.PictureStatus{Id="b",Name="组件",Pixels="equal"},
                    new MainWindow.PictureStatus{Id="c",Name="没有图"}};
                Eq(MainWindow.FindSharedArt(rows),1);Eq(rows[0].AlsoUsedBy,"组件");Eq(rows[2].AlsoUsedBy,"");
            });
        }
    }
}
