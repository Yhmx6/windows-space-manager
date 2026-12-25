using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Diagnostics;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static string Xmp(string fields,string refs="")=>
            "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"+
            "<rdf:Description xmlns:mm='http://ns.adobe.com/xap/1.0/mm/' xmlns:xmp='http://ns.adobe.com/xap/1.0/' "+
            "xmlns:ref='http://ns.adobe.com/xap/1.0/sType/ResourceRef#' xmlns:evt='http://ns.adobe.com/xap/1.0/sType/ResourceEvent#' "+
            fields+">"+refs+"</rdf:Description></rdf:RDF></x:xmpmeta>";
        private static byte[] WithXmp(byte[] jpeg,string xmp)
        {
            var xml=Encoding.UTF8.GetBytes("http://ns.adobe.com/xap/1.0/\0"+xmp);
            var result=new List<byte>{255,216,255,225,(byte)((xml.Length+2)>>8),(byte)((xml.Length+2)&255)};
            result.AddRange(xml);result.AddRange(jpeg.Skip(2));return result.ToArray();
        }
        private sealed class RelationSample
        {
            internal ThreeVolumes Vols;
            internal Snapshot Data;
            internal FileIndex Index;
            internal string Audio,Intro,Cut,Project,Export,Proxy,Design,Texture,Repository,Dependency,Raw,Retouch,Edited,
                Editor,Another,Game,AddOn,Unrelated,ExportSide,Library,Duplicate,Manual;
            internal RelationSample(ThreeVolumes d,Store store,bool dense=false)
            {
                Vols=d;
                string TestFile(string folder,string name,string text)=>d.FileAt(folder,name,Encoding.UTF8.GetBytes(text));
                string Html(string path)=>System.Security.SecurityElement.Escape(path);
                string Url(string path)=>new Uri(path).AbsoluteUri;
                var jpg=TestImage(new JpegBitmapEncoder(),650,390,1);
                var bytes=new byte[12288];
                var photos=d.Folder(d.Second,"照片");
                Raw=d.FileAt(photos,"原片.dng",bytes);
                TestFile(photos,"原片.xmp",Xmp("mm:DocumentID='uuid:original-0001'"));
                Retouch=d.FileAt(d.Third,"海岸修图.jpg",WithXmp(jpg,Xmp("mm:OriginalDocumentID='uuid:original-0001' "+
                    "mm:DocumentID='uuid:edited-0002' xmp:CreatorTool='深蓝相册'",
                    "<mm:History><rdf:Seq><rdf:li evt:action='saved' evt:softwareAgent='晴空修图'/></rdf:Seq></mm:History>")));
                Edited=d.FileAt(d.Third,"另一张图.jpg",WithXmp(jpg,Xmp("xmp:CreatorTool='深蓝相册'")));
                Editor=d.Folder(d.Second,"深蓝相册");d.FileAt(Editor,"data.bin",bytes);
                Another=d.Folder(d.Second,"晴空修图");d.FileAt(Another,"core.bin",bytes);
                Game=d.Folder(d.Second,"山海纪");d.FileAt(Game,"data.pak",bytes);
                AddOn=d.Folder(d.Third,"山海纪资料");d.FileAt(AddOn,"extra.pak",bytes);
                Unrelated=d.FileAt(d.Third,"同名原片.jpg",jpg);
                Duplicate=d.FileAt(d.Second,"同名原片.jpg",jpg);
                Manual=d.FileAt(d.First,"航拍笔记.txt",bytes);
                // 没有音轨，只有用于验证路径和大小的编号占位文件。
                Audio=d.FileAt(d.First,"沿岸配乐.wav",new byte[196608]);
                Intro=d.FileAt(d.Third,"海岛片头.mov",new byte[65536]);
                Project=d.Folder(d.Second,"海岛旅行");
                var src=d.Folder(Project,"素材");
                d.FileAt(Project,"cover.jpg",jpg);
                Proxy=d.FileAt(src,"片头代理.mp4",new byte[24576]);
                string assets="<asset id='r2' src='"+Url(Audio)+"'/><asset id='r3'>"+
                    "<media-rep kind='original-media' src='"+Url(Intro)+"'/>"+
                    "<media-rep kind='proxy-media' src='"+Url(Proxy)+"'/></asset>"+
                    "<asset id='r4' src='"+Url(Audio)+"'/><asset id='r5' src='file:///Z:/unavailable/no.mov'/>";
                if(dense)
                {
                    var group=d.Folder(d.First,"转场");
                    for(int i=0;i<18;i++)assets+="<asset id='r"+(40+i)+"' src='"+Url(d.FileAt(group,"转场-"+i+".mov",bytes))+"'/>";
                }
                Cut=TestFile(Project,"时间线.fcpxml","<?xml version='1.0'?><!DOCTYPE fcpxml><fcpxml version='1.10'><resources>"+
                    assets+"</resources></fcpxml>");
                Export=d.FileAt(d.Third,"海岛旅行 · 成片.mp4",new byte[344064]);
                ExportSide=TestFile(d.Third,"海岛旅行 · 成片.mp4.xmp",Xmp("mm:DocumentID='uuid:out-000005'",
                    "<mm:DerivedFrom ref:filePath='"+Html(Cut)+"'/>"));
                var home=d.Folder(d.Third,"湖畔小屋");d.Folder(home,"textures");
                Texture=d.FileAt(d.First,"木纹贴图.png",TestImage(new PngBitmapEncoder(),420,620,2));
                TestFile(home,"场景.gltf","{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\""+Url(Texture)+"\"},{\"uri\":\"data:image/jpeg;base64,AAA\"}]}");
                Design=home;
                var repo=d.Folder(d.Second,"相册工具");d.Folder(repo,"src");
                var dep=d.Folder(d.Third,"公共组件");d.Folder(dep,"src");
                Dependency=dep;Repository=repo;
                var library=TestFile(dep,"工具集.csproj","<Project Sdk='Microsoft.NET.Sdk'><ItemGroup><None Include='本地.txt'/></ItemGroup></Project>");
                TestFile(repo,"相册.csproj","<Project><ItemGroup><ProjectReference Include='"+Html(library)+"'/></ItemGroup></Project>");
                Library=d.Folder(d.Third,"预告片");d.Folder(Library,"素材");
                TestFile(Library,"剪辑.mlt","<mlt><producer><property name='resource'>"+Html(Audio)+"</property></producer></mlt>");
                var snapshot=new Snapshot{Volumes={d.A,d.B,d.C}};
                snapshot.Apps.Add(Fixture("深蓝相册",Editor,d.B));snapshot.Apps.Add(Fixture("晴空修图",Another,d.B));
                var game=Fixture("山海纪",Game,d.B);game.Kind="游戏";game.Roots[0].Role="游戏本体";
                game.Roots.Add(new RootInfo{VolId=d.C.Id,Path=AddOn,Role="附加内容",Source="受控登记"});
                snapshot.Apps.Add(game);
                Index=new FileIndex(store);
                Data=d.Scan(store,snapshot);
            }
            internal CatalogEntry Item(string path)
            {
                var v=Data.Volumes.Single(x=>Ntfs.Inside(path,x.IndexRoot));
                return Index.AtPath(v,path)??throw new IOException("受控样本未入库 "+Path.GetFileName(path));
            }
            internal RelationRead Links(string path,bool force=false)=>Index.Relations(Data,Item(path),default,true,force);
        }
        private static void RelationTests()
        {
            var app=IsolatedApp();
            try
            {
                using var disks=new ThreeVolumes();
                string state=Dir("关系库");
                using var store=new Store(state);
                var r=new RelationSample(disks,store);
                var bytes=r.Data.Volumes.Sum(x=>x.Measured);
                void Has(RelationRead observed,params string[] expected)
                {
                    foreach(var path in expected)
                        Require(observed.Items.Any(x=>Ntfs.Same(x.Other.Path,path) && !x.Uncertain && x.Checked>0 && x.Source!="" && x.Reason!=""),
                            "中心 "+observed.Center.Name+" 缺少 "+Path.GetFileName(path)+"  已有 "+
                            string.Join(", ",observed.Items.Select(x=>x.Other.Name+" "+x.Label)));
                }
                Case("R01 • 剪辑工程跨三盘、原始素材、代理、反查成片、失效引用与共享素材",()=>{
                    var clock=Stopwatch.StartNew();
                    var first=r.Links(r.Project);
                    Console.WriteLine($"REFERENCE coldMs={clock.ElapsedMilliseconds} sources={first.Sources} links={first.Items.Count} missing={first.Missing} skipped={first.Skipped}");
                    Has(first,r.Audio,r.Proxy,r.Intro,r.Export);
                    Eq(first.Items.Count,4);Eq(first.Missing,1);Eq(first.CrossDisk,3);
                    Require(first.Items.Any(x=>x.Type=="代理媒体"));
                    Has(r.Links(r.Export),r.Project);
                    Has(r.Links(r.Audio),r.Project,r.Library);
                    Has(r.Links(r.Intro),r.Project);
                    Has(r.Links(r.Cut),r.Audio,r.Proxy,r.Intro);
                    Eq(r.Links(r.Audio).Items.Count,2);
                });
                Case("R02 • XMP 原片、JPEG 内嵌编辑工具、两个程序、同名照片均独立",()=>{
                    var photo=r.Links(r.Retouch);Has(photo,r.Raw,r.Editor,r.Another);
                    Has(r.Links(r.Raw),r.Retouch);Has(r.Links(r.Editor),r.Retouch,r.Edited);
                    Require(photo.Items.All(x=>x.Other.Path!=r.Edited));
                    Eq(r.Links(r.Unrelated).Items.Count,0);Eq(r.Links(r.Duplicate).Items.Count,0);
                });
                Case("R03 • 仓库本地依赖、建模贴图、游戏本体与附加位置均可双向定位",()=>{
                    Has(r.Links(r.Repository),r.Dependency);Has(r.Links(r.Dependency),r.Repository);
                    Has(r.Links(r.Design),r.Texture);Has(r.Links(r.Texture),r.Design);
                    Has(r.Links(r.Game),r.AddOn);Has(r.Links(r.AddOn),r.Game);
                });
                Case("R04 • 确认、排除、重启、恢复和人工关系不修改主账与合集",()=>{
                    var center=r.Item(r.Project);var audio=r.Item(r.Audio);var note=r.Item(r.Manual);
                    store.SetLink(center,audio,"hide");
                    Require(r.Links(r.Project).Items.All(x=>x.Other.Path!=r.Audio) && r.Links(r.Audio).Hidden.Count==1);
                    store.SetLink(audio,center,"reset");Has(r.Links(r.Project),r.Audio);
                    store.SetLink(center,audio,"confirm","现场收音");
                    store.SetLink(center,note,"manual","拍摄记录");
                    var alternate=new FileIndex(store);var snap=store.ReadSnapshot();alternate.Restore(snap);
                    var after=alternate.Relations(snap,center,default,true);
                    Has(after,r.Audio,r.Manual);
                    Eq(after.Items.Single(x=>x.Other.Path==r.Audio).Action,"confirm");
                    Eq(after.Items.Single(x=>x.Other.Path==r.Manual).Reason,"拍摄记录");
                    store.SetLink(center,note,"reset");store.SetLink(center,audio,"reset");
                    Eq(r.Links(r.Project).Items.Count,4);
                    Eq(store.ReadSnapshot().Volumes.Sum(x=>x.Measured),bytes);
                    Eq(store.Jobs().Count,0);Eq(store.Collections().Count,0);
                });
                Case("R07 • 有明确依据的 12 对关联逐一核对，错关联和漏识别分账",()=>{
                    var expected=new[]{
                        (r.Project,r.Audio),(r.Project,r.Intro),(r.Project,r.Proxy),(r.Project,r.Export),
                        (r.Library,r.Audio),(r.Raw,r.Retouch),(r.Editor,r.Retouch),(r.Another,r.Retouch),
                        (r.Editor,r.Edited),(r.Design,r.Texture),(r.Repository,r.Dependency),(r.Game,r.AddOn)
                    };
                    string Pair(string a,string b)=>string.CompareOrdinal(a,b)<0?a+"|"+b:b+"|"+a;
                    var gold=new HashSet<string>(expected.Select(x=>Pair(x.Item1,x.Item2)),Info.CI);
                    var observed=new HashSet<string>(Info.CI);
                    foreach(string item in expected.SelectMany(x=>new[]{x.Item1,x.Item2}).Concat(new[]{r.Unrelated,r.Duplicate,r.Manual}).Distinct())
                    {
                        var found=r.Links(item);
                        foreach(var edge in found.Items.Where(x=>!x.Uncertain && !x.Missing))observed.Add(Pair(item,edge.Other.Path));
                    }
                    var wrong=observed.Except(gold).ToArray();var missed=gold.Except(observed).ToArray();
                    Console.WriteLine($"RELATIONS expected={gold.Count} detected={observed.Count} wrong={wrong.Length} missed={missed.Length}");
                    Eq(wrong.Length,0,string.Join(" ; ",wrong.Select(x=>Path.GetFileName(x.Split('|')[1]))));
                    Eq(missed.Length,0,string.Join(" ; ",missed.Select(x=>Path.GetFileName(x.Split('|')[1]))));
                });
                Case("R05 • 离线缓存、重新连接和源变化后去掉失效关联；不读取网络或执行工程",()=>{
                    r.Data.Drive(disks.A.Id).Online=false;
                    var offline=r.Links(r.Project);Require(offline.Items.Single(x=>x.Other.Path==r.Audio).Other.Offline);
                    r.Data.Drive(disks.A.Id).Online=true;
                    var old=r.Links(r.Project);Has(old,r.Audio);
                    disks.Overwrite(r.Cut,Encoding.UTF8.GetBytes("<fcpxml><resources><asset id='r1' src='https://untrusted.invalid/v.mp4'/></resources></fcpxml>"));
                    r.Data=r.Index.Update(r.Data,disks.B.Id,store.Preferences(),default,testRoot:disks.Second,changed:new[]{r.Project});
                    var now=r.Links(r.Project);
                    Require(!now.Items.Any(x=>x.Other.Path==r.Audio || x.Other.Path==r.Intro));
                    Has(now,r.Export);Has(r.Links(r.Audio),r.Library);
                    Require(r.Links(r.Audio).Items.All(x=>x.Other.Path!=r.Project));
                    try{r.Index.Relations(r.Data,r.Item(r.Project),new CancellationToken(true));throw new Exception("应取消");}
                    catch(OperationCanceledException){}
                });
                Case("R08 • 旧索引没有引用标记时仍能解析，XMP 标识冲突降级待核实并允许人工纠正",()=>{
                    var duplicate=disks.FileAt(disks.Third,"另存的原片.dng",new byte[4096]);
                    disks.FileAt(disks.Third,"另存的原片.xmp",Encoding.UTF8.GetBytes(Xmp("mm:DocumentID='uuid:original-0001'")));
                    r.Data=disks.Scan(store,r.Data);
                    using(var sql=r.Index.Write())sql.Exec("UPDATE entry SET marker=NULL WHERE marker LIKE 'ref:%'");
                    var hints=r.Links(r.Retouch,true).Items.Where(x=>x.Type=="版本来源").ToArray();
                    Eq(hints.Length,2);Require(hints.All(x=>x.Uncertain));
                    var a=r.Item(r.Retouch);var b=r.Item(r.Raw);
                    store.SetLink(a,b,"confirm","已人工核对原片");
                    var confirmed=r.Links(r.Retouch);
                    Require(confirmed.Items.Single(x=>x.Other.Path==r.Raw).Manual);
                    Require(confirmed.Items.Single(x=>x.Other.Path==duplicate).Uncertain);
                    store.SetLink(a,b,"reset");
                    Require(r.Links(r.Retouch).Items.Single(x=>x.Other.Path==r.Raw).Uncertain);
                });
                Case("R06 • 有界读取 XML、JSON 与文本格式，拒绝网络、损坏文件、内联脚本和未经解释的变量",()=>{
                    var parent=disks.Second;
                    ReferenceDocument Read(string name,string text)=>ReferenceReader.Parse(new CatalogEntry{Path=Path.Combine(parent,name)},Encoding.UTF8.GetBytes(text));
                    var tests=new[]{
                        ("剪辑.otio","{\"OTIO_SCHEMA\":\"ExternalReference.1\",\"target_url\":\"./画面.mov\"}"),
                        ("剪辑.kdenlive","<mlt><chain><property name='kdenlive:proxy'>./代理.mkv</property></chain></mlt>"),
                        ("材质.mtl","newmtl paint\nmap_Kd 墙面.jpg\n"),
                        ("建筑.obj","mtllib 模型材质.mtl\n"),
                        ("布局.usda","def Xform \"House\" ( references = @./building.usda@ )"),
                        ("组件.sln","Project(\"{ID}\") = \"组件\", \"Core\\Core.csproj\", \"{object}\""),
                        ("组件.slnx","<Solution><Project Path='Core/Core.csproj'/></Solution>"),
                        ("文件.code-workspace","{\"folders\":[{\"path\":\"src\"}]}"),
                        ("package.json","{\"dependencies\":{\"a\":\"file:./lib\",\"b\":\"https://invalid.test\"}}")};
                    foreach(var t in tests)Eq(Read(t.Item1,t.Item2).References.Count,1,t.Item1);
                    foreach(string path in new[]{@"\\server\photos\a.jpg","file://server/share/doc.pdf","data:x","http://a/b",
                        @"\Windows\file","$(Home)/config","../*.txt","%5c%5chost/f","C:relative"})
                        Eq(ReferenceReader.LocalPath(parent,path),"",path);
                    var nested=new CatalogEntry{Path=@"D:\dist\独立项目\编辑.fcpxml",Kind=Kind.Project,Key="test",Role="工程文件",Logical=120};
                    Require(ReferenceReader.Eligible(nested));
                    nested.Role="构建产物";Require(!ReferenceReader.Eligible(nested));
                    nested.Role="工程文件";nested.Path=@"C:\Users\Demo\.ssh\工程.fcpxml";Require(!ReferenceReader.Eligible(nested));
                    Eq(Read("broken.gltf","{{{").References.Count,0);
                    Eq(Read("bad.fcpxml","<!DOCTYPE x [<!ENTITY t SYSTEM 'file:///X:/local.txt'>]><fcpxml><asset src='&t;'/></fcpxml>").References.Count,0);
                    var deep="<fcpxml>"+string.Concat(Enumerable.Repeat("<asset>",70))+string.Concat(Enumerable.Repeat("</asset>",70))+"</fcpxml>";
                    Eq(Read("deep.fcpxml",deep).References.Count,0);
                    Eq(store.Jobs().Count,0);
                });
            }
            finally{app.Shutdown();}
        }
    }
}
