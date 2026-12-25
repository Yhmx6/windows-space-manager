using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void LibraryTests()
        {
            using var db=new Store(Dir("多游戏库数据库"));
            var index=new FileIndex(db);
            var disk=Ntfs.VolumeAt(Root);
            string root=Dir("平台与多游戏");
            string Folder(string p)=>MakeFolder(root,p);
            string FileAt(string p,string name,int length=8192)=>Blob(Folder(p),name,length);
            var snap=new Snapshot{Volumes={disk}};
            Installed Add(string name,string folder=null)
            {
                var app=new Installed{Id="item-"+name,Name=name,Kind="桌面应用"};
                if(folder!=null)app.Roots.Add(new RootInfo{Path=Folder(folder),VolId=disk.Id,Role="应用本体",Source="合成样本"});
                snap.Apps.Add(app);return app;
            }
            var hyper=Add("鹰角启动器","Hypergryph Launcher");
            var hoyo=Add("米哈游启动器","miHoYo Launcher");
            var zzz=Add("绝区零","miHoYo Launcher");
            FileAt("Hypergryph Launcher","Launcher.exe",4096);
            FileAt("miHoYo Launcher","launcher.exe",16384);
            string AddGame(string parent,string folder,string binary)
            {
                var path=Path.Combine(parent,"games",folder);
                FileAt(path,binary+".exe");FileAt(path,"UnityPlayer.dll");
                FileAt(Path.Combine(path,binary+"_Data"),"bundle.bin",16384);
                return Path.Combine(root,path);
            }
            string first=AddGame("Hypergryph Launcher","Arknights Endfield","Endfield");
            AddGame("Hypergryph Launcher","明日方舟","Arknights");
            AddGame("Hypergryph Launcher","新作品","ExampleClient");
            string stray=FileAt(@"Hypergryph Launcher\games\新作品","unrelated.exe",0);
            FileAt(@"Hypergryph Launcher\games\名字相仿","notes.txt");
            FileAt(@"Hypergryph Launcher\games\patch","tmp.bin");
            FileAt(@"miHoYo Launcher\games\ZenlessZoneZero Game","ZenlessZoneZero.exe");
            var mod=FileAt("Mod整合包","XXMI-Endfield v2.exe");
            FileAt(@"Mod整合包\XXMI-Endfield","mod.dds");
            Add("DaVinci Resolve");Add("微信");Add("QQ");Add("WorkBuddy");Add("QQ音乐");
            FileAt("DaVinci","Resolve.exe");Folder(@"DaVinci\Plugins");Folder(@"DaVinci\Electron");
            FileAt(@"DaVinci-Shared\Support\plugins","effect.bin");Folder(@"DaVinci-Shared\Support\Extras");
            FileAt(@"xwechat_files\wxid_synthetic\msg","test.dat");Folder(@"xwechat_files\all_users");
            FileAt(@"QQ Files\Tencent Files\100001\nt_qq","data.db");
            FileAt(@"WorkBuddy模型\llm-models","model.gguf");Folder(@"WorkBuddy模型\mt-models");
            FileAt(@"QQMusicCache\downloadproxyNew\tp2p","p.mgg");Folder(@"QQMusicCache\WebkitCache");
            FileAt(@"QQMusicCache\downloadproxyNew\tp2p","p.buffer");
            FileAt(@"AppData\Local\NVIDIA\DXCache","t.nvph");
            FileAt(@"工具\写作\DXCache","假设.bin");
            void Pack(string path,bool nested,bool source)
            {
                FileAt(path,"Game.exe");FileAt(path,"nw.dll");
                if(source)Folder(Path.Combine(path,".git"));
                if(nested)path=Path.Combine(path,"www");
                foreach(var folder in new[]{"data","img","audio","js"})Folder(Path.Combine(path,folder));
                foreach(var item in new[]{"package.json","index.html","style.css"})FileAt(path,item);
                FileAt(Path.Combine(path,"img"),"bg.png");
            }
            Pack("游戏甲",false,false);Pack("游戏乙",true,false);Pack("网页开发",false,true);
            var prefs=db.Preferences();
            snap=index.Update(snap,disk.Id,prefs,default,full:true,testRoot:root);
            var v=snap.Volumes.Single();
            IndexedDetail Detail(string file)
            {
                var path=Path.Combine(root,file);return index.Detail(v,Ntfs.TryTag(path),path);
            }
            Case("LIB-01 • 同一鹰角启动器下多游戏独立、未知作品不吞并、补丁另计",()=>
            {
                var games=v.Breakdown.Where(p=>p.Kind==Kind.Game).ToArray();
                foreach(var title in new[]{"明日方舟：终末地","明日方舟","新作品"})
                {
                    var item=games.Single(x=>x.Title==title);
                    Eq(item.Bytes,32768L);Eq(item.Association,hyper.Id);
                    Require(item.Art.Any(a=>a.Path.EndsWith(".exe")));
                    if(title=="新作品")
                    {
                        Require(item.Art.Any(a=>a.Path.EndsWith("ExampleClient.exe")));
                        Require(item.Art.All(a=>a.Path!=stray),"无同名数据的无关程序不能取代客户端");
                    }
                    Require(index.Connections(hyper.Id).Any(p=>p.Owner==item.Owner));
                }
                Eq(snap.Get(hyper.Id).SizeOn(),(long?)12288);
                Eq(Detail(@"Hypergryph Launcher\games\名字相仿\notes.txt").Category,Kind.Pending);
                Eq(Detail(@"Hypergryph Launcher\games\patch\tmp.bin").Role,"补丁与下载");
                Require(new FilePolicy(snap,db.DirectoryPath).ProtectedReason(first)!="");
            });
            Case("LIB-02 • 外置 Mod 单独记账，只关联终末地",()=>
            {
                var entry=v.Breakdown.Single(x=>x.Role=="外置 Mod");
                var game=v.Breakdown.Single(x=>x.Title==ProductCatalog.Endfield);
                Eq(entry.Association,game.Owner);Eq(entry.Bytes,16384L);
                Eq(game.Bytes,32768L);Require(index.Connections(game.Owner).Any(x=>x.Role=="外置 Mod"));
            });
            Case("LIB-03 • 共同登记缺少客户端证据时保留共享，补齐后分别归属",()=>
            {
                Eq(v.ConflictBytes,24576L);
                string current=@"miHoYo Launcher\games\ZenlessZoneZero Game";
                FileAt(current,"UnityPlayer.dll");
                FileAt(current+@"\ZenlessZoneZero_Data","unity.bin",65536);
                snap=index.Update(snap,disk.Id,prefs,default,testRoot:root,changed:new[]{Folder(current)});
                v=snap.Volumes[0];Eq(v.ConflictBytes,0L);
                Eq(snap.Get(zzz.Id).SizeOn(),(long?)81920);Eq(snap.Get(hoyo.Id).SizeOn(),(long?)16384);
                Eq(v.Breakdown.Single(x=>x.Owner==zzz.Id).Association,hoyo.Id);
                Eq(v.Measured,v.Breakdown.Sum(x=>x.Bytes));
            });
            Case("LIB-04 • 同目录和 www 打包游戏优先于网页识别，仓库保留为项目",()=>
            {
                Eq(Detail(@"游戏甲\index.html").Category,Kind.Game);
                Eq(Detail(@"游戏乙\www\img\bg.png").Category,Kind.Game);
                Eq(Detail(@"网页开发\index.html").Category,Kind.Project);
            });
            Case("APP-01 • 跨位置软件数据、消息资料、GPU 缓存和模型资源",()=>
            {
                Eq(Detail(@"DaVinci\Resolve.exe").Title,"DaVinci Resolve");
                Eq(Detail(@"DaVinci-Shared\Support\plugins\effect.bin").Role,"共享支持组件");
                Eq(Detail(@"xwechat_files\wxid_synthetic\msg\test.dat").Role,"聊天附件");
                Eq(Detail(@"QQ Files\Tencent Files\100001\nt_qq\data.db").Role,"聊天与用户资料");
                Eq(Detail(@"WorkBuddy模型\llm-models\model.gguf").Role,"模型资源");
                Eq(Detail(@"QQMusicCache\downloadproxyNew\tp2p\p.mgg").Category,Kind.Media);
                Eq(Detail(@"AppData\Local\NVIDIA\DXCache\t.nvph").Role,"着色器缓存（只读）");
                Eq(Detail(@"工具\写作\DXCache\假设.bin").Category,Kind.Pending);
                string chat=Folder(@"xwechat_files\wxid_synthetic\msg");
                Eq(index.ReviewCandidates(snap,disk.Id,"deep",0,1,default,Ntfs.TryTag(chat)).Length,0);
                Require(new FilePolicy(snap,db.DirectoryPath).ProtectedReason(chat)!="");
            });
            Case("IDX-10 • 完整扫描补扫中一个目录拒绝，发布其他有效范围且保留后续待核对标记",()=>
            {
                string scope=Dir("补扫故障"),forbidden=MakeFolder(scope,"权限变化"),normal=MakeFolder(scope,"正常");
                Blob(forbidden,"保留.dat",4096);Blob(normal,"固定.dat",8192);
                var store=new Store(Dir("补扫索引"));
                using(store)
                using(var feed=new ChangeFeed(disk,store.DirectoryPath,scope))
                {
                    var idx=new FileIndex(store);
                    var access=new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,FileSystemRights.ListDirectory,
                        InheritanceFlags.None,PropagationFlags.None,AccessControlType.Deny);
                    var progress=new DuringIndex(()=> {
                        var acl=Directory.GetAccessControl(forbidden,AccessControlSections.Access);
                        acl.AddAccessRule(access);Directory.SetAccessControl(forbidden,acl);
                        feed.Queue(Path.Combine(forbidden,"保留.dat"));
                        feed.Queue(Blob(normal,"新增.dat",16384));
                    });
                    Snapshot next=null;
                    try
                    {
                        next=idx.Update(new Snapshot{Volumes={disk.Copy()}},disk.Id,store.Preferences(),default,progress,true,testRoot:scope,feed:feed);
                        var result=next.Volumes.Single();
                        Eq(result.Measured,28672L);Require(result.NeedsCheck && result.DeferredFolders>=1);
                        Require(idx.Pending(disk.Id).Contains(forbidden));
                        Eq(store.ReadSnapshot().Drive(disk.Id).Generation,result.Generation);
                    }
                    finally
                    {
                        var acl=Directory.GetAccessControl(forbidden,AccessControlSections.Access);
                        acl.RemoveAccessRuleSpecific(access);Directory.SetAccessControl(forbidden,acl);
                    }
                    next=idx.Update(next,disk.Id,store.Preferences(),default,testRoot:scope);
                    Eq(next.Drive(disk.Id).DeferredFolders,0);Eq(idx.Pending(disk.Id).Length,0);
                }
            });
        }
        private sealed class DuringIndex:IProgress<ProgressInfo>
        {
            private Action change;
            internal DuringIndex(Action change){this.change=change;}
            public void Report(ProgressInfo update)
            {
                if(update.Stage!="准备归属分析" || change==null)return;
                var action=change;change=null;action();
            }
        }
    }
}
