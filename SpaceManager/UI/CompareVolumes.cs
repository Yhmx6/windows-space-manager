using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static SpaceManager.MapPaint;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private readonly UniformGrid comparison=new UniformGrid{Visibility=Visibility.Collapsed};
        private readonly List<DiskCanvas> compareMaps=new List<DiskCanvas>();
        internal bool Comparing=>comparison.IsVisible;
        internal bool Columns {get;private set;}
        internal IReadOnlyList<DiskCanvas> Views=>compareMaps;
        internal void ShowComparison(bool columns)
        {
            if(Searching) DismissSearch(false);
            ReadingArea.Visibility=BackButton.Visibility=Visibility.Collapsed;
            Space.Visibility=Visibility.Visible;
            SpaceTools.Visibility=Visibility.Collapsed;
            Columns=columns;
            comparison.Visibility=Visibility.Visible;
            if(comparison.Parent==null)Space.Children.Add(comparison);
            Map.Visibility=Visibility.Collapsed;
            Host.Db.Toggle("compareVertical",columns);
            RefreshComparison();
        }
        private void RefreshComparison()
        {
            comparison.Children.Clear();
            compareMaps.Clear();
            comparison.Columns=Columns?0:1;
            comparison.Rows=Columns?1:0;
            foreach(var disk in Host.Data.Volumes.Skip(first).Take(3))
            {
                var d=disk;
                var summary=new Grid();
                var title=new MapButton();
                title.Describe(Desk.Label(d)+" "+d.Name,"打开"+d.Name+"存储概览");
                title.Draw=(dc,w,h,p)=>
                {
                    if(w<40||h<25)return;
                    d=Host.Data.Drive(disk.Id)??disk;
                    if(title.IsMouseOver||title.IsKeyboardFocused)
                        dc.DrawRoundedRectangle(Desk.Subtle,Outline(Desk.Line),new Rect(1,1,w-2,h-2),8,8);
                    string label=Desk.Label(d)+" "+d.Name;
                    var point=Columns?21:Math.Max(16,h*.30);
                    Icon(dc,Desk.Drive,18,point,19,Desk.Dim);
                    Write(dc,label,34,point,w-43,14.5,Desk.Ink,p,Strong);
                    if(d.Online && !d.WholeVolumeKnown)
                    {
                        Write(dc,"可用 "+Desk.Amount(d.Available),10,Columns?46:h*.58,w-17,12,Desk.Dim,p);
                        return;
                    }
                    string percent=d.Online?Desk.Percent(d.Used,d.Total):"离线";
                    var line=Columns?46:h*.58;
                    Write(dc,Columns?Desk.Amount(d.Used)+" / "+Desk.Amount(d.Total)+"  "+percent:percent,10,line,w-17,Columns?12.2:20,Desk.Ink,p,Strong);
                    if(!Columns)Write(dc,Desk.Amount(d.Used)+" / "+Desk.Amount(d.Total),10,h*.79,w-14,11.6,Desk.Dim,p);
                };
                title.Click+=(s,e)=>GoToRoot(d);
                var chart=new DiskCanvas{Compact=Columns};
                chart.Open=n=>
                {
                    GoToRoot(d);
                    if(n.IsGroup)Open(n);
                };
                chart.Bind(new DriveData(d,Host.Data,Host.Prefs),"",false,null,"",false);
                if(Columns)
                {
                    summary.RowDefinitions.Add(new RowDefinition{Height=new GridLength(63)});
                    summary.RowDefinitions.Add(new RowDefinition());
                    Grid.SetRow(chart,1);
                }
                else
                {
                    summary.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(ActualWidth<940?134:160)});
                    summary.ColumnDefinitions.Add(new ColumnDefinition());
                    Grid.SetColumn(chart,1);
                }
                summary.Children.Add(title);
                summary.Children.Add(chart);
                compareMaps.Add(chart);
                comparison.Children.Add(new Border{CornerRadius=new CornerRadius(13),Child=summary,Margin=new Thickness(3),Padding=new Thickness(4),BorderThickness=new Thickness(1),BorderBrush=Desk.Line});
            }
            Trail.Children.Clear();
            var back=Tool(Trail,"返回当前磁盘","M19,12 H5 M12,5 L5,12 L12,19",()=>EndComparison(),24);
            var label=Ui.Text("分盘比较","Body",null,14);label.Foreground=Desk.Ink;
            label.Margin=new Thickness(6,0,15,0);Trail.Children.Add(label);
            var swap=Tool(Trail,Columns?"横排比较":"竖排比较",Columns?"M2,3 H22 V10 H2 Z M2,14 H22 V21 H2 Z":"M3,2 H10 V22 H3 Z M14,2 H21 V22 H14 Z",()=>ShowComparison(!Columns),24);
            var caption=Ui.Text(Columns?"切为横排":"切为竖排","Hint",null,12);
            caption.Foreground=Desk.Dim;caption.Margin=new Thickness(3,0,0,0);
            caption.MouseLeftButtonUp+=(s,e)=>ShowComparison(!Columns);
            caption.Cursor=System.Windows.Input.Cursors.Hand;
            Trail.Children.Add(caption);
            ComparisonUsage();
        }
        internal void GoToRoot(Volume d)
        {
            SelectDrive(d.Id);
        }
        private void EndComparison(bool refresh=true)
        {
            comparison.Visibility=Visibility.Collapsed;
            compareMaps.Clear();
            comparison.Children.Clear();
            Map.Visibility=Visibility.Visible;
            if(refresh)Render(false);
        }
    }
}

