using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static string MakeFolder(string root,string name)
        {
            string path=Path.Combine(root,name);
            if(!Ntfs.Under(path,Root))throw new InvalidOperationException("仅允许创建独立样本。");
            return Directory.CreateDirectory(path).FullName;
        }
        private static Snapshot DemoLibrary(string root)
        {
            var vol=Ntfs.VolumeAt(root);
            var snap=new Snapshot{Volumes={vol}};
            foreach(string name in new[]{"QQ 音乐","DaVinci Resolve","WeGame","Prism Studio"})
            {
                string dir=MakeFolder(root,@"应用程序\"+name);
                var app=Fixture(name,dir,vol);
                Blob(dir,"product.bin",8192);
                snap.Apps.Add(app);
            }
            void Game(string library,string game,string id)
            {
                var gameFolder=MakeFolder(root,library+@"\WeGameApps\"+game);
                var rail=MakeFolder(gameFolder,"rail_files");
                File.WriteAllText(Path.Combine(rail,"rail_game_identify.json"),"{\"game_id\":\""+id+"\"}");
                Blob(MakeFolder(gameFolder,"WeGameLauncher"),"launcher.exe",4096);
                Blob(MakeFolder(gameFolder,"Content"),"assets.pak",262144);
                Blob(MakeFolder(gameFolder,"Saves"),"player.sav",16384);
            }
            Game("游戏库甲","星岛列车 (711)","711");
            Game("游戏库甲","晨雾山谷","922");
            Game("游戏库乙","星岛列车","711");
            Blob(MakeFolder(root,@"游戏库甲\WeGameApps\Common"),"resource.bin");
            Blob(MakeFolder(root,@"游戏库甲\WeGameApps\Patch"),"update.bin");
            Blob(MakeFolder(root,@"同名反例\WeGameApps"),"notes.bin");
            MakeFolder(root,@"空目录\WeGameApps");
            Blob(MakeFolder(root,@"库外\伪游戏\rail_files"),"rail_game_identify.json",4096);
            var cache=MakeFolder(root,"QQMusicCache");
            Blob(cache,"stream.cache");Blob(cache,"专辑.flac");Blob(cache,"未知.dat");
            Blob(MakeFolder(cache,"Lyric"),"歌词.lrc");
            Blob(MakeFolder(root,@"DaVinci Resolve\ProxyMedia"),"镜头.mov",40960);
            Blob(MakeFolder(root,@"DaVinci Resolve\CacheClip"),"片段.mxf",81920);
            Blob(MakeFolder(root,@"Resolve Disk Database\Users\演示\Projects"),"Project.db");
            Blob(MakeFolder(root,@"用户\AppData\Roaming\Prism Studio\GPUCache"),"data_1");
            var clip=MakeFolder(root,@"创作\海边的一天");
            Blob(clip,"海边的一天.drp",8192);
            Blob(MakeFolder(clip,"素材"),"清晨.mov",524288);
            Blob(MakeFolder(clip,"ProxyMedia"),"代理.mov",131072);
            Blob(MakeFolder(clip,"CacheClip"),"渲染.mxf",98304);
            Blob(MakeFolder(clip,"成片"),"短片.mp4",65536);
            Blob(MakeFolder(clip,"备份"),"旧版.drp",16384);
            var code=MakeFolder(root,@"创作\相册工具");
            Blob(code,"package.json",1024);Blob(MakeFolder(code,"src"),"app.ts",8192);
            for(int i=0;i<12;i++)Blob(MakeFolder(code,@"node_modules\package"+i),"package.json",1024);
            Blob(MakeFolder(code,"dist"),"bundle.js",131072);
            var scene=MakeFolder(root,@"创作\湖畔小屋");
            Blob(scene,"室内.blend",196608);Blob(MakeFolder(scene,"textures"),"木纹.png",24576);
            var design=MakeFolder(root,@"创作\春日海报");
            Blob(design,"春日.psd",81920);Blob(MakeFolder(design,"素材"),"纹理.png",40960);
            var web=MakeFolder(root,@"创作\个人作品集");
            Blob(web,"index.html");Blob(web,"index.js");Blob(web,"style.css");
            Blob(MakeFolder(root,"公共素材库"),"城市航拍.mov",131072);
            Blob(MakeFolder(root,"下载"),"单个模型.max",16384);
            Blob(MakeFolder(root,"下载"),"standalone.html",8192);
            return snap;
        }
        private static void OwnershipTests()
        {
            var path=Dir("合成库");using var store=new Store(Dir("归属库"));
            var source=DemoLibrary(path);
            var index=new FileIndex(store);
            var disk=source.Volumes.Single();
            var data=index.Update(source,disk.Id,store.Preferences(),default,full:true,testRoot:path);
            var v=data.Drive(disk.Id);
            var parts=v.Breakdown;
            string DirUnder(string name)=>Path.Combine(path,name);
            (string kind,string role,string owner) Detail(string name)
            {
                using var db=index.Read();
                return db.Text(@"SELECT kind FROM decision JOIN entry ON entry.bill=decision.t WHERE entry.g=$0 AND entry.k=$1",v.Generation,Ntfs.TryTag(DirUnder(name))) is string kind ?
                    (kind,db.Text("SELECT role FROM decision JOIN entry ON entry.bill=decision.t WHERE entry.g=$0 AND entry.k=$1",v.Generation,Ntfs.TryTag(DirUnder(name))),
                    db.Text("SELECT owner FROM decision JOIN entry ON entry.bill=decision.t WHERE entry.g=$0 AND entry.k=$1",v.Generation,Ntfs.TryTag(DirUnder(name)))):default;
            }
            Case("CLS-01 • 两个 WeGame 库、跨库相同 ID、独立组件和同名反例",()=>
            {
                Eq(parts.Count(x=>x.Kind==Kind.Game),2);
                var game=parts.Single(x=>x.Owner=="wegame:711");
                Eq(game.Files,8L);Eq(game.Title,"星岛列车");
                Eq(Detail(@"游戏库甲\WeGameApps\Common\resource.bin").role,"公共运行库");
                Eq(Detail(@"游戏库甲\WeGameApps\Patch\update.bin").role,"补丁与下载");
                Eq(Detail(@"游戏库甲\WeGameApps\晨雾山谷\Saves\player.sav").role,"游戏存档");
                Eq(Detail(@"同名反例\WeGameApps\notes.bin").kind,Kind.Pending);
                Eq(Detail(@"库外\伪游戏\rail_files\rail_game_identify.json").kind,Kind.Pending);
                Require(new FilePolicy(data,store.DirectoryPath).ProtectedReason(DirUnder(@"游戏库甲\WeGameApps\晨雾山谷"))!="");
            });
            Case("CLS-02 • 剪辑项目、代理、缓存、工程库、软件数据分开",()=>
            {
                Eq(Detail(@"创作\海边的一天\素材\清晨.mov").kind,Kind.Project);
                Eq(Detail(@"创作\海边的一天\ProxyMedia\代理.mov").role,"代理媒体");
                Eq(Detail(@"创作\海边的一天\备份\旧版.drp").role,"工程备份");
                Eq(Detail(@"创作\海边的一天\成片\短片.mp4").role,"导出成品");
                Eq(Detail(@"DaVinci Resolve\CacheClip\片段.mxf").kind,Kind.App);
                Eq(Detail(@"DaVinci Resolve\ProxyMedia\镜头.mov").role,"代理媒体");
                Eq(Detail(@"Resolve Disk Database\Users\演示\Projects\Project.db").role,"工程数据库");
                Eq(Detail(@"用户\AppData\Roaming\Prism Studio\GPUCache\data_1").role,"应用缓存（只读）");
                var resolve=data.Apps.Single(a=>a.Name=="DaVinci Resolve");
                Eq(resolve.SizeOn(),(long?)(8192+40960+81920));
                Require(new FilePolicy(data,store.DirectoryPath).ProtectedReason(DirUnder("Resolve Disk Database"))!="");
            });
            Case("CLS-03 • 缓存、下载歌曲、歌词与不明文件不能混淆",()=>
            {
                Eq(Detail(@"QQMusicCache\stream.cache").role,"音乐缓存（只读）");
                Eq(Detail(@"QQMusicCache\专辑.flac").kind,Kind.Media);
                Eq(Detail(@"QQMusicCache\未知.dat").kind,Kind.Pending);
                Eq(Detail(@"QQMusicCache\Lyric\歌词.lrc").role,"歌词与封面");
            });
            Case("CLS-04 • 开发、网页、建模、设计、剪辑与依赖排除",()=>
            {
                Eq(parts.Count(x=>x.Kind==Kind.Project),6);
                Eq(Detail(@"创作\相册工具\node_modules\package4\package.json").role,"项目依赖");
                Eq(Detail(@"创作\相册工具\dist\bundle.js").role,"构建产物");
                Eq(Detail(@"创作\湖畔小屋\室内.blend").role,"工程文件");
                Eq(Detail(@"公共素材库\城市航拍.mov").kind,Kind.Media);
                Eq(Detail(@"下载\单个模型.max").kind,Kind.Pending);
                Eq(Detail(@"下载\standalone.html").kind,Kind.Docs,"单独保存的 HTML 文档不把下载目录识别为工程");
                Eq(parts.Sum(x=>x.Bytes),v.Measured);
            });
            Case("CLS-06 • 120 组隔离样本及按字节计量的误判检查",ClassificationMatrix);
            Case("CLS-07 • 添加仓库标志与移除后，已有子树同步改判",()=>
            {
                string folder=MakeFolder(path,"形态变化");
                Blob(MakeFolder(folder,"素材"),"镜头.mov");
                data=index.Update(data,disk.Id,store.Preferences(),default,changed:new[]{path},testRoot:path);
                Eq(Detail(@"形态变化\素材\镜头.mov").kind,Kind.Media);
                var marker=MakeFolder(folder,".git");
                data=index.Update(data,disk.Id,store.Preferences(),default,changed:new[]{folder},testRoot:path);
                Eq(Detail(@"形态变化\素材\镜头.mov").kind,Kind.Project);
                Directory.Delete(marker);
                data=index.Update(data,disk.Id,store.Preferences(),default,changed:new[]{folder},testRoot:path);
                Eq(Detail(@"形态变化\素材\镜头.mov").kind,Kind.Media);
                var rescanned=index.Update(data,disk.Id,store.Preferences(),default,full:true,testRoot:path);
                Eq(string.Join(",",rescanned.Volumes[0].Breakdown.Select(x=>x.Kind+"="+x.Bytes).OrderBy(x=>x)),
                    string.Join(",",data.Volumes[0].Breakdown.Select(x=>x.Kind+"="+x.Bytes).OrderBy(x=>x)));
                data=rescanned;v=data.Drive(disk.Id);
            });
            Case("CLS-05 • 身份优先的纠正、同名替换与撤销",()=>
            {
                var music=DirUnder(@"QQMusicCache\未知.dat");
                var key=Ntfs.TryTag(music);
                store.SaveReviews(new[]{new ReviewRule{Volume=disk.Id,Key=key,Owner="my-doc",Title="私人资料",Kind=Kind.Docs,Role="私人资料",Batch="x1"}});
                data=index.Update(data,disk.Id,store.Preferences(),default,testRoot:path,metadataOnly:true);
                Require(data.Drive(disk.Id).Breakdown.Any(p=>p.Owner=="my-doc"));
                File.Move(music,music+".old");Blob(Path.GetDirectoryName(music),Path.GetFileName(music));
                data=index.Update(data,disk.Id,store.Preferences(),default,changed:new[]{Path.GetDirectoryName(music)},testRoot:path);
                Eq(Detail(@"QQMusicCache\未知.dat.old").owner,"my-doc");
                Eq(Detail(@"QQMusicCache\未知.dat").kind,Kind.Pending);
                Eq(store.UndoReviews("x1").Length,1);
                data=index.Update(data,disk.Id,store.Preferences(),default,testRoot:path,metadataOnly:true);
                Require(!data.Drive(disk.Id).Breakdown.Any(p=>p.Owner=="my-doc"));
            });
        }
    }
}
