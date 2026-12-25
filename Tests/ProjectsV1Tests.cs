using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ProjectMoves()
        {
            var root=Dir("封闭工程");
            var volume=Ntfs.VolumeAt(root);
            var goal=MakeFolder(root,"工作区");
            var home=MakeFolder(root,"灯塔");
            var texture=Blob(MakeFolder(home,"textures"),"海面.png",4800);
            string scene=Path.Combine(home,"橱窗.gltf");
            File.WriteAllText(scene,"{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"textures/海面.png\"}]}");
            var outside=MakeFolder(root,"外部素材项目");
            MakeFolder(outside,"textures");var picture=Blob(root,"共用.jpg",12345);
            File.WriteAllText(Path.Combine(outside,"房屋.gltf"),"{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"../共用.jpg\"}]}");
            var absolute=MakeFolder(root,"绝对路径");
            var local=Blob(MakeFolder(absolute,"textures"),"草地.jpg");
            File.WriteAllText(Path.Combine(absolute,"建筑.gltf"),"{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\""+new Uri(local).AbsoluteUri+"\"}]}");
            var proprietary=MakeFolder(root,"专有格式");
            Blob(proprietary,"工程.blend");MakeFolder(proprietary,"textures");
            var locked=MakeFolder(root,"占用检测");MakeFolder(locked,"textures");
            var busy=Blob(locked,"纹理.jpg");
            File.WriteAllText(Path.Combine(locked,"测试.gltf"),"{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"纹理.jpg\"}]}");
            var unsafeProject=MakeFolder(root,"远程工程");MakeFolder(unsafeProject,"textures");
            File.WriteAllText(Path.Combine(unsafeProject,"测试.gltf"),"{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"https://example.invalid/data.bin\"}]}");
            var portable=MakeFolder(root,"小工具");
            var descriptor=Path.Combine(MakeFolder(portable,@"App\AppInfo"),"appinfo.ini");
            File.WriteAllText(descriptor,"[Format]\nType=PortableApps.comFormat\nVersion=3.7\n[Details]\nAppID=SampleQAPortable\n[Control]\nStart=SampleQAPortable.exe");
            var app=Path.Combine(portable,"SampleQAPortable.exe");
            File.Copy(typeof(Program).Assembly.Location,app);
            Blob(MakeFolder(portable,"Data"),"设置.ini");
            using var db=new Store(Dir("工程验证库"));
            var index=new FileIndex(db);
            var snap=index.Update(new Snapshot{Volumes={volume}},volume.Id,db.Preferences(),default,full:true,testRoot:root);
            var bin=new IsolatedRecycle();
            var mover=new Transfers(db,new FilePolicy(snap,db.DirectoryPath),bin);
            WorkPlan Plan(string path,WorkType action=WorkType.Move)=>mover.Prepare(new[]{path},action,goal,Conflict.Skip,default);
            Case("MIG05 • 包含相对贴图的完整 glTF 目录，核实引用和身份后移动",()=>{
                var stamp=Ntfs.TryTag(texture);var plan=Plan(home);
                Eq(plan.JobCount,1,plan.Items.Single().Note);Require(plan.Items[0].Impact.Contains("1 条相对资源"));
                mover.Execute(plan,default);
                Eq(plan.State,"已完成",plan.Note);
                Eq(Ntfs.TryTag(Path.Combine(goal,@"灯塔\textures\海面.png")),stamp);
                Require(!Directory.Exists(home));Eq(bin.Calls,0);
            });
            Case("MIG06 • 外部路径、绝对路径、网络资源与不可解析项目只能复制或原位保留",()=>{
                foreach(string p in new[]{outside,absolute,unsafeProject,proprietary})
                {
                    var blocked=Plan(p);var item=blocked.Items.Single();
                    Eq(blocked.JobCount,0);Require(item.ReviewOnly && item.Impact.Length>0 && Directory.Exists(p));
                    var copy=Plan(p,WorkType.Copy);
                    Eq(copy.JobCount,1,copy.Items[0].Note);Require(copy.Items[0].Impact.Length>0);
                }
                var finished=mover.Execute(Plan(outside,WorkType.Copy),default);
                Eq(finished.State,"已完成");Require(Directory.Exists(outside)&&Directory.Exists(finished.Items[0].Target));
                var resource=Plan(picture).Items.Single();
                Require(resource.Impact.Contains("引用"),resource.Impact);
                Eq(bin.Calls,0);
            });
            Case("MIG07 • 工程检查与执行之间出现文件占用或新文件时保留原项目",()=>{
                var plan=Plan(locked);Eq(plan.JobCount,1,plan.Items.Single().Note);
                using(var handle=new FileStream(busy,FileMode.Open,FileAccess.Read,FileShare.Read))
                    mover.Execute(plan,default);
                Require(Directory.Exists(locked)&&!Directory.Exists(plan.Items[0].Target));
                var changed=Plan(locked);Blob(locked,"后来出现的数据.bin");mover.Execute(changed,default);
                Require(Directory.Exists(locked)&&!Directory.Exists(changed.Items[0].Target));
                Eq(bin.Calls,0);
            });
            Case("MIG08 • 便携目录只读识别、只复制验证，不执行；孤立 EXE 和伪清单被阻止",()=>{
                var blocked=Plan(portable);Eq(blocked.JobCount,0);Require(blocked.Items[0].ReviewOnly);
                var copy=Plan(portable,WorkType.Copy);Eq(copy.JobCount,1,copy.Items[0].Note);Require(copy.Items.Single().PortableCopy);
                mover.Execute(copy,default);Eq(copy.State,"已完成",copy.Note);
                Require(File.Exists(app) && File.Exists(Path.Combine(copy.Items[0].Target,Path.GetFileName(app))));
                Eq(Plan(app,WorkType.Copy).JobCount,0);
                File.AppendAllText(descriptor,"\nStart=other.exe");
                var second=mover.Prepare(new[]{portable},WorkType.Copy,goal,Conflict.Both,default);
                Eq(second.JobCount,0);
                Eq(bin.Calls,0);
            });
            Case("MIG09 • 预览范围不得重定向、目标变化或执行两次",()=>{
                var ordinary=Blob(root,"初始普通资料.txt");var selected=TestItem(ordinary);
                var job=Plan(ordinary);
                MainWindow.RequireSelection(job,new[]{selected},job.DestinationKey);
                selected.Key+="new";
                try{MainWindow.RequireSelection(job,new[]{selected},job.DestinationKey);throw new Exception();}catch(IOException){}
                var item=job.Items.Single();item.Target=Path.Combine(root,"擅自改变.txt");
                try{mover.Execute(job,default);throw new Exception();}catch(InvalidOperationException){}
                var fresh=Plan(ordinary);mover.Execute(fresh,default);
                try{mover.Execute(fresh,default);throw new Exception();}catch(InvalidOperationException){}
                Require(!File.Exists(item.Target)&&File.Exists(fresh.Items.Single().Target));
            });
        }
        private static void MoveUi()
        {
            var app=IsolatedApp();
            using var db=new Store(Dir("预览窗口"));
            var folder=Dir("整理入口");var target=MakeFolder(folder,"输出");
            var file=Blob(folder,"步骤.md",8000);var image=Blob(folder,"样图.jpg",12000);
            var disk=Ntfs.VolumeAt(folder);
            var snap=new FileIndex(db).Update(new Snapshot{Volumes={disk}},disk.Id,db.Preferences(),default,full:true,testRoot:folder);
            var shelf=db.NameCollection("两项普通资料");
            db.AddMembers(shelf,new[]{TestItem(file),TestItem(image)});
            var win=QAWindow(db);
            try
            {
                Case("MOVE-UI01 • 合集选择两项，单一目标，确认前取消不写入、没有遗留队列",()=>{
                    win.Navigate(PageId.Collections);
                    var view=(CollectionsView)win.ContentArea.Content;
                    SpinUntil(()=>!view.Loading && view.VisibleMembers.Count==2);
                    foreach(var c in Descendants<CheckBox>(view).Where(x=>x.Tag is CollectionMember))
                    {c.IsChecked=true;c.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,c));}
                    Pump();
                    int seen=0;win.DestinationForTest=name=>{seen++;return target;};
                    DeclineInTestWindow(win,"同盘移动预览",()=>Click(ButtonNamed(view,"移动到…")));
                    Eq(seen,1);Eq(db.Jobs().Count,0);Require(File.Exists(file)&&File.Exists(image)&&!Directory.EnumerateFileSystemEntries(target).Any());
                });
                Case("MOVE-UI02 • 预计余量、峰值、冲突与实际来源显示，窄窗口可取消",()=>{
                    const long gb=1L<<30;
                    var plan=new WorkPlan{Type=WorkType.Move,Destination=@"E:\短片归档",Available=162*gb,Required=7*gb,Conflict=Conflict.Folders};
                    plan.Forecast.Add(new SpaceForecast{Id="E",Name="E:",Target=true,Before=162*gb,CopyBytes=7*gb,Peak=7*gb});
                    plan.Forecast.Add(new SpaceForecast{Id="D",Name="D:",Source=true,Before=85*gb,Recycle=7*gb});
                    plan.Items.Add(new PlanItem{Source=@"D:\旅行影像\海岛片头.mov",Target=@"E:\短片归档\D盘 · 旅行影像\海岛片头.mov",Length=4*gb,Count=1,
                        Impact="另有 1 个工程引用此文件，移动后原路径会失效。"});
                    plan.Items.Add(new PlanItem{Source=@"D:\导出\海岛旅行.mp4",Target=@"E:\短片归档\D盘 · 导出\海岛旅行.mp4",Length=3*gb,Count=1});
                    foreach(var size in new[]{(1320,800),(840,545)})
                    {
                        win.Width=size.Item1;win.Height=size.Item2;Pump(110);
                        var preview=win.BuildPreview(plan,_=>{});
                        preview.Show();Pump(200);
                        try
                        {
                            var list=Ui.FindChild<PlanList>(preview);
                            Require(list.Items.Count==2 && list.ActualHeight>100);
                            Eq(Descendants<ComboBox>(preview).Single().Items.Count,3);
                            var labels=Descendants<TextBlock>(preview).Select(x=>x.Text).ToArray();
                            Require(labels.Any(t=>t.Contains("峰值")) && labels.Any(t=>t.Contains("约余 155 GiB")));
                            if(size.Item1>1000)Shot((FrameworkElement)preview.Content,"show-move");
                            else Shot((FrameworkElement)preview.Content,"show-move-small");
                        }
                        finally{preview.Close();}
                    }
                });
            }
            finally{win.ForceExit();Pump();app.Shutdown();}
        }
    }
}
