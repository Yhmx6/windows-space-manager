using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void ExpandedTests()
        {
            var app=IsolatedApp();
            var files=Dir("全展开连续浏览");
            var database=new Store(Dir("全展开数据库"));
            const int count=719;
            for(int i=1;i<=count;i++)Blob(files,$"文档-{i:D4}.txt",4096*(i%3+1));
            var disk=Ntfs.VolumeAt(files);
            var index=new FileIndex(database);
            var snap=index.Update(new Snapshot{Volumes={disk}},disk.Id,database.Preferences(),default,full:true,testRoot:files);
            database.SaveSnapshot(snap);
            var win=QAWindow(database);
            var view=win.Home.Surface;
            var map=view.Map;
            void Ready()
            {
                Pump(145);
                SpinUntil(()=>!view.LoadingObjects && map.Expanded!=null && !map.Expanded.Reading &&
                    map.Expanded.Rendered.Any() && !Descendants<TextBlock>(map.Expanded).Any(t=>t.Text.Contains("正在读取")),12000);
            }
            void KeyPress(Key key)
            {
                var evt=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(win),Environment.TickCount,key)
                    {RoutedEvent=Keyboard.PreviewKeyDownEvent};
                view.RaiseEvent(evt);Require(evt.Handled,"画布未接收键盘");
            }
            try
            {
                view.SelectDrive(disk.Id);Pump(145);Click(map.Tiles.Single(t=>t.Node.Name==Kind.Docs));
                SpinUntil(()=>!view.LoadingObjects&&map.PageObjects.Length>0);Pump(260);
                Case("EXP01 • 超过单次 512 个查询上限，真实 719 个文件滚动到末端并逐一核对",()=>{
                    Click(view.NextObjects);SpinUntil(()=>!view.LoadingObjects);
                    int original=view.ObjectOffset;string id=map.PageObjects.First().Id;
                    Click(view.ExpandAll);Ready();
                    Require(!view.PageSteps.IsVisible && view.IsExpanded && map.Expanded.Rendered.Any(r=>r.Id==id));
                    var visible=map.Expanded;Eq(visible.Total,(long)count);
                    KeyPress(Key.Home);Ready();
                    var seen=new Dictionary<string,long>(Info.CI);
                    int peak=0;
                    for(int i=0;i<100;i++)
                    {
                        peak=Math.Max(peak,map.Tiles.Count);
                        foreach(var leaf in visible.Rendered)seen[leaf.Id]=leaf.Bytes.Value;
                        if(visible.VerticalOffset+1>=visible.ScrollableHeight)break;
                        KeyPress(Key.PageDown);Ready();
                    }
                    Console.WriteLine($"EXPANDED real={count} distinct={seen.Count} peakControls={peak} totalBytes={seen.Values.Sum()}");
                    Eq(seen.Count,count);Eq(seen.Values.Sum(),map.Group.Bytes.Value);
                    Require(peak<200 && visible.VerticalOffset>1000);
                    var last=map.Tiles.Single(t=>t.Node.Leaf==visible.Rendered.Last());
                    var pt=last.TranslatePoint(new Point(last.ActualWidth*.5,last.ActualHeight*.5),win);
                    Require(Ui.Parent<SpaceTile>(win.InputHitTest(pt) as DependencyObject)==last,"末项命中失败");
                    Click(last);Pump();Require(win.Shade.IsVisible);win.HideDrawer();
                    Click(view.ExpandAll);SpinUntil(()=>!view.LoadingObjects);Eq(view.ObjectOffset,original);
                    Eq(map.PageObjects.First().Id,id);Require(visible!=map.Expanded);
                });
                Case("EXP02 • 频繁跳到首末、改变大小、切分类，不回写过期方块",()=>{
                    Click(view.ExpandAll);Ready();
                    for(int j=0;j<12;j++)
                    {
                        win.Width=900+(j%3)*190;win.Height=585+(j%4)*65;
                        if(map.Expanded!=null)map.Expanded.ScrollToVerticalOffset(j%2==0?0:map.Expanded.ScrollableHeight);
                        Pump(27);
                    }
                    win.Width=840;win.Height=545;Pump(360);Ready();
                    KeyPress(Key.End);Ready();var last=map.Expanded.Rendered.Last().Id;
                    var current=win.Data.Drive(disk.Id);
                    var expected=win.Index.CategoryFiles(new[]{current},Kind.Docs,count-1,1,default).Rows.Single();
                    Eq(last,"entity:"+expected.Identity);
                    KeyPress(Key.Home);Ready();Eq(map.Expanded.TopIndex,0);
                    Require(map.Tiles.All(t=>t.Basis==map.Group.Bytes && t.Node.Category==Kind.Docs));
                    view.SelectDrive(disk.Id);Pump(280);
                    Require(map.Expanded==null && !view.IsExpanded && map.Tiles.All(t=>t.Node.IsGroup));
                    Eq(database.Jobs().Count,0);Eq(System.IO.Directory.GetFiles(files).Length,count);
                });
            }
            finally{win.Close();app.Shutdown();}
        }
    }
}
