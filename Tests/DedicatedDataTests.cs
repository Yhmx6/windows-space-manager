using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void DedicatedDataTests()
        {
            using var db=new Store(Dir("专属目录样本索引"));
            var index=new FileIndex(db);
            string root=Dir("专属路径与重名");
            string D(string rel)=>MakeFolder(root,rel);
            string B(string rel,string name)=>Blob(D(rel),name,4096);
            var v=Ntfs.VolumeAt(root);
            var paths=new ClassificationAreas(D("User"),D("ProgramData"),D("Program Files"));
            const string family=LocalClassifier.OpenAIFamily;
            var client=new Installed{Id="msix:"+family,Name="ChatGPT",Publisher="OpenAI",PackageFamily=family,Kind="商店应用"};
            var s=new Snapshot{Volumes={v},Apps={client,new Installed{Id="fake",Name="ChatGPT",Publisher="其他",Exe=@"C:\Other\chatgpt.exe"}}};
            string personal=B(@"User\.codex\sessions","work.dat");
            string plugin=B(@"User\.codex\plugins\other\assets","icon.png");
            string host=B(@"User\AppData\Local\OpenAI\Codex\bin","codex.exe");
            D(@"User\AppData\Local\OpenAI\Codex\runtimes");
            string web=B(@"User\AppData\Roaming\Codex\web","profile.db");
            string runtime=B(@"User\.cache\codex-runtimes\codex-primary-runtime","bin.dat");
            string unrelated=B(@"Backup\.codex\sessions","work.dat");D(@"Backup\.codex\plugins");
            string cli=B("CLI","codex.exe");
            string plain=B(@"散落\Mods","未核实.dds");
            string config=B(@"整合包\XXMI-Endfield","XXMI Launcher Config.json");
            B(@"整合包\XXMI-Endfield","XXMI_Launcher.exe");D(@"整合包\XXMI-Endfield\Resources");
            string mod=B(@"整合包\XXMI-Endfield\资源\Mods\测试","贴图.dds");
            string untouched=B(@"整合包","购买记录.pdf");
            string generic=B(@"其他\扩展包\Mods","贴图.dds");
            B(@"其他\扩展包","d3dx.ini");B(@"其他\扩展包","d3d11.dll");D(@"其他\扩展包\ShaderFixes");
            D(@"开发目录\.git");D(@"开发目录\ShaderFixes");
            B("开发目录","d3dx.ini");B("开发目录","d3d11.dll");
            string project=B(@"开发目录\Mods","项目.dds");
            string installed=B(@"User\AppData\Local\YHMX\SpaceManager","index.db");
            B(@"User\AppData\Local\YHMX\SpaceManager","space.db");
            string portable=B(@"旧版\Data","index.db");B(@"旧版\Data","space.db");B("旧版","SpaceManager.exe");
            string flag=B("旧版","portable.mode");
            string mixed=B(@"旧版\Data","说明.pdf");
            string fake=B(@"同名\Data","index.db");B(@"同名\Data","space.db");B("同名","portable.mode");
            string archive=B("归档","备份.tar.zst");
            string doc=B("报表","日期.tsv");
            Volume Now()=>s.Drive(v.Id);
            void Change(bool full=false,params string[] dirs)=>s=index.Update(s,v.Id,db.Preferences(),default,
                full:full,changed:dirs,testRoot:root,metadataOnly:!full && dirs.Length==0,areas:paths);
            IndexedDetail Item(string file)=>index.Detail(Now(),Ntfs.TryTag(file),file);
            Change(true);long measured=Now().Measured;
            Case("D01 • 桌面应用用当前包名，命令行、同名备份、个人资料与手动归属互相独立",()=>{
                foreach(string path in new[]{personal,plugin,host,web,runtime})
                {
                    Eq(Item(path).Title,"ChatGPT");Eq(Item(path).Owner,client.Id);
                    Require(new FilePolicy(s,db.DirectoryPath).ProtectedReason(path)!="");
                }
                Require(Item(unrelated).Owner!=client.Id && Item(cli).Owner!=client.Id);
                Eq(Now().Breakdown.Single(p=>p.Owner==client.Id).Bytes,20480L);
                s.Apps.Add(new Installed{Id="cli",Publisher="OpenAI",Name="Codex CLI",Exe=cli,Kind="桌面应用"});
                Change();Eq(Item(personal).Category,Kind.Shared);Eq(Item(host).Owner,client.Id);
                s.Apps.RemoveAll(a=>a.Id=="cli");
                s.Get(client.Id).Publisher="其他";Change();
                Eq(Item(personal).Owner,"local-app:Codex");
                s.Get(client.Id).Publisher="OpenAI";Change();Eq(Item(personal).Title,"ChatGPT");
                Eq(Now().Measured,measured);
            });
            Case("D02 • 外置资源需要成套证据，同名文件和仓库不误判，增量撤销和恢复守恒",()=>{
                Eq(Item(mod).Category,Kind.Game);Eq(Item(mod).Title,"终末地 Mod 整合包");
                Eq(Item(generic).Role,"外置 Mod");Eq(Item(plain).Category,Kind.Pending);
                Eq(Item(project).Category,Kind.Project);Eq(Item(untouched).Category,Kind.Docs);
                Require(new FilePolicy(s,db.DirectoryPath).ProtectedReason(mod)!="");
                File.Move(config,config+".old");Change(false,Path.GetDirectoryName(config));Eq(Item(mod).Category,Kind.Pending);
                File.Move(config+".old",config);Change(false,Path.GetDirectoryName(config));Eq(Item(mod).Category,Kind.Game);
                Eq(Now().Measured,measured);
            });
            Case("D03 • 管理器自身数据按配套证据保护，旁边的文档与同名库不计入，归档独立",()=>{
                Eq(Item(installed).Owner,LocalClassifier.ManagerId);Eq(Item(portable).Owner,LocalClassifier.ManagerId);
                Eq(Item(fake).Category,Kind.Pending);Eq(Item(mixed).Category,Kind.Docs);
                Eq(Item(doc).Category,Kind.Docs);Eq(Item(archive).Category,Kind.Archive);
                Require(new FilePolicy(s,db.DirectoryPath).ProtectedReason(portable)!="");
                File.Move(flag,flag+".old");Change(false,Path.GetDirectoryName(flag));Eq(Item(portable).Category,Kind.Pending);
                File.Move(flag+".old",flag);Change(false,Path.GetDirectoryName(flag));Eq(Item(portable).Owner,LocalClassifier.ManagerId);
                Eq(Now().Measured,measured);Require(new VolumeLedger(Now()).Consistent);
            });
        }
    }
}
