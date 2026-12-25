using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 合成验收仅代表以下预设边界，不用它推断真实用户的数据分布或线上模型准确率。
        private static void ClassificationMatrix()
        {
            var root=Dir("标注目录");
            using var store=new Store(Dir("样本索引"));
            var v=Ntfs.VolumeAt(root);
            var data=new Snapshot{Volumes={v},Apps={new Installed{Id="qq",Name="QQ 音乐"},
                new Installed{Id="resolve",Name="DaVinci Resolve"}, new Installed{Id="wg",Name="WeGame"}}};
            var labels=new List<(string File,string Kind,bool Protect)>();
            for(int n=0;n<120;n++)
            {
                string d=MakeFolder(root,"场景 "+n.ToString("D3"));
                string Folder(string name)=>MakeFolder(d,name);
                void Mark(string folder,string file,string kind,bool personal=true)
                {
                    string p=Blob(folder,file,4096*((n*13)%31+1));
                    labels.Add((p,kind,personal));
                }
                switch(n%20)
                {
                    case 0: Folder(".git");Mark(Folder("src"),"项目.cs",Kind.Project);break;
                    case 1: Blob(d,"Cargo.toml");Mark(Folder("src"),"main.rs",Kind.Project);break;
                    case 2: Blob(d,"package.json");Mark(Folder(@"node_modules\包内"),"package.json",Kind.Pending);break;
                    case 3: Mark(d,"index.html",Kind.Pending);break;
                    case 4: Blob(d,"模型.blend");Mark(Folder("textures"),"砖.png",Kind.Project);break;
                    case 5: Mark(Folder("下载"),"交换文件.obj",Kind.Pending);break;
                    case 6: Blob(d,"视图.psd");Mark(Folder("素材"),"效果.png",Kind.Project);break;
                    case 7: Mark(Folder("公共素材库"),"湖面.mp4",Kind.Media);break;
                    case 8: Blob(d,"项目.drp");Mark(Folder("ProxyMedia"),"原片.mov",Kind.Project);break;
                    case 9: Mark(Folder("CacheClip"),"歌曲.m4a",Kind.Media);break;
                    case 10: Mark(Folder("WeGameApps"),"不能推定.bin",Kind.Pending);break;
                    case 11:
                        var inner=Folder(@"WeGameApps\虚构游戏\rail_files");
                        File.WriteAllText(Path.Combine(inner,"rail_game_identify.json"),"{\"game_id\":"+(n+1)+"}");
                        Mark(Folder(@"WeGameApps\虚构游戏\Save"),"本地存档.sav",Kind.Game);break;
                    case 12: Blob(Folder("QQMusicCache"),"内容.cache");Mark(Folder("QQMusicCache"),"购买的歌.flac",Kind.Media);break;
                    case 13: Mark(Folder("QQMusicCache"),"音乐片段.cache",Kind.App,false);break;
                    case 14: Mark(Folder(@"Resolve Disk Database\Users"),"Project.db",Kind.Project);break;
                    case 15: Mark(d,"年度报表.xlsx",Kind.Docs);break;
                    case 16: Mark(d,"初始版本.7z",Kind.Archive);break;
                    case 17: Mark(d,"安装包.msi",Kind.Downloads,false);break;
                    case 18: Folder("models");Folder(".venv");Mark(Folder("workflows"),"演示.json",Kind.Project);break;
                    case 19: Blob(d,"工具.sln");Mark(Folder("src"),"入口.cs",Kind.Project);break;
                }
            }
            var index=new FileIndex(store);
            var scan=index.Update(data,v.Id,store.Preferences(),default,full:true,testRoot:root);
            using var sql=index.Read();
            int correct=0,high=0;long total=0,ok=0;
            var counts=new Dictionary<string,int>();
            foreach(var mark in labels)
            {
                var key=Ntfs.TryTag(mark.File);
                string actual="",role="";long size=0;
                sql.Read(@"SELECT t.kind,t.role,e.bytes FROM entry e JOIN decision t ON t.t=e.bill WHERE e.g=$0 AND e.k=$1 AND e.k<>''",
                    r=>{actual=r.GetString(0);role=r.GetString(1);size=r.GetInt64(2);},scan.Volumes[0].Generation,key);
                Require(size>0);
                total+=size;
                if(mark.Kind==actual){correct++;ok+=size;}
                else Console.WriteLine("错误 "+labels.IndexOf(mark)+" 期望 "+mark.Kind+" 实际 "+actual);
                if(mark.Protect && role.Contains("缓存"))high++;
                counts[actual]=counts.TryGetValue(actual,out var prev)?prev+1:1;
            }
            Console.WriteLine($"人工合成结构样本 {correct}/{labels.Count} 字节 {ok}/{total} 高风险缓存错误 {high}  "+string.Join(" ",counts.Select(x=>x.Key+"="+x.Value)));
            Eq(high,0);Eq(correct,120);Eq(ok,total);
        }
    }
}
