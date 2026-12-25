using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Collections.Generic;
using System.Windows.Media.Imaging;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 使用正式控件和虚构的显示模型制作离线说明图。不会向这些演示路径发出读取或写入请求。
        private static void Showcase()
        {
            var app=IsolatedApp();
            var store=new Store(Dir("演示窗口"));
            var data=ReferenceData();
            store.SaveSnapshot(data);
            const long m=1L<<20;
            CatalogEntry Entry(string path,string kind,bool folder,long size)=>new CatalogEntry{
                Volume="demo:"+path[0],Key="sample:"+Info.Id(path),Path=path,Kind=kind,Bytes=size*m,Folder=folder,Count=folder?68:1};
            var artFile=Path.Combine(Dir("说明作品图"),"cover.jpg");
            File.WriteAllBytes(artFile,TestImage(new JpegBitmapEncoder(),840,560,1));
            var fact=Ntfs.Fact(artFile);
            var art=new CatalogEntry{Path=artFile,Key=fact.TagKey,Volume=Ntfs.VolumeAt(artFile).Id,
                Logical=fact.Size,Bytes=fact.Allocated,Changed=fact.Changed,Kind=Kind.Media};
            var cut=Entry(@"D:\短片工作室\海岛旅行",Kind.Project,true,32640);cut.Poster=art;
            var sound=Entry(@"C:\音乐\配乐\沿岸配乐.wav",Kind.Media,false,192);
            var intro=Entry(@"E:\片头素材\海岛片头.mov",Kind.Media,false,4512);
            var picture=Entry(@"C:\照片\拍摄花絮\海岸线.jpg",Kind.Media,false,14);picture.Poster=art;
            var proxy=Entry(@"D:\短片工作室\海岛旅行\代理媒体\片头代理.mp4",Kind.Project,false,285);
            var export=Entry(@"E:\成片\海岛旅行 · 成片.mp4",Kind.Media,false,2768);
            var notes=Entry(@"D:\拍摄记录\勘景笔记.pdf",Kind.Docs,false,9);
            var gallery=Entry(@"E:\作品集\青山工作室",Kind.Project,true,804);
            string plan=store.NameCollection("年度作品集");store.AddMembers(plan,new[]{export,picture,gallery});
            string archive=store.NameCollection("旅行影像");store.AddMembers(archive,new[]{intro,picture});
            store.NameCollection("明年春季拍摄");
            string chosen=store.NameCollection("海岛旅行 · 短片");
            store.AddMembers(chosen,new[]{notes,picture,intro,export,sound,cut});
            var all=new[]{cut,sound,export,intro,picture,notes};
            var main=QAWindow(store);
            try
            {
                main.Width=1380;main.Height=800;Pump();
                Case("SHOW01 • 离线说明样例，四个合集和六个成员，仅展示虚构路径",()=>{
                    main.Navigate(PageId.Collections);
                    var shelves=(CollectionsView)main.ContentArea.Content;
                    shelves.Activate(chosen);Pump(150);SpinUntil(()=>!shelves.Loading);
                    var rows=store.Members(chosen);
                    foreach(var row in rows){row.Entry=all.Single(x=>x.Key==row.Key);row.State=MemberState.Present;}
                    shelves.BindMembers(rows);Pump(140);Shot(main.Frame,"show-collections");
                    Eq(shelves.VisibleMembers.Count,6);Eq(shelves.Selected.Volumes,3L);
                    main.ChooseCollection(new[]{cut,sound,export},true);Pump(120);Shot(main.Frame,"show-choose");
                    main.HideDrawer();
                });
                Case("SHOW02 • 虚构工程关联依据及勾选状态，连续渲染深浅外观，不写入任务",()=>{
                    var report=new RelationRead{Center=cut,Sources=18};
                    void Add(CatalogEntry other,string type,string proof,bool backwards=false)
                    {
                        report.Items.Add(new RelationHit{Other=other,Type=type,Incoming=backwards,Reason=proof,
                            Source=backwards?export.Path+".xmp":cut.Path+@"\时间线.fcpxml",
                            Checked=new DateTime(2026,12,24,11,48,0,DateTimeKind.Utc).Ticks});
                    }
                    Add(export,"版本来源","XMP · DerivedFrom 明确记录了此路径。工程文件为 时间线.fcpxml。",true);
                    Add(sound,"工程引用","FCPXML · asset.src 明确记录了此路径。");
                    Add(intro,"工程引用","FCPXML · media-rep.src 明确记录了此路径。");
                    Add(proxy,"代理媒体","FCPXML · media-rep.src 明确记录了此路径。");
                    foreach(bool dark in new[]{false,true})
                    {
                        main.SetAppearance(dark);
                        var board=new RelationBoard(main);
                        main.RelationHost.Content=board;main.RelationHost.Visibility=Visibility.Visible;
                        Pump(120);board.Present(report);Pump(120);
                        Click(ButtonNamed(board,"查看依据 沿岸配乐.wav"));
                        foreach(var file in new[]{sound,intro,export})
                        {
                            var check=Descendants<CheckBox>(board.Scene).Single(x=>x.Tag==file);
                            check.IsChecked=true;check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,check));
                        }
                        board.Fit();Pump(120);
                        Eq(board.SelectedCount,3);Shot(main.Frame,dark?"show-board-dark":"show-board");
                        main.CloseBoard(false);
                    }
                    Eq(store.Jobs().Count,0);
                });
            }
            finally{main.ForceExit();Pump();app.Shutdown();}
        }
    }
}
