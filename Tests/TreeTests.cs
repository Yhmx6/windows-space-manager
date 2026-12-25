using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void TreeTests()
        {
            Case("M04 • 固定大类归属、标签更正与持久化", ()=>
            {
                var a=new Installed{Id="ID",Name="游戏开发工具",Kind="桌面应用"};
                Eq(AppPurpose.Resolve(a).Name,DiskBreakdown.Apps);
                a.SteamId="777";Eq(AppPurpose.Resolve(a).Name,DiskBreakdown.Games);
                var pref=new Preference{Id=a.Id,Keep=true,Tags="工作，应用"};
                var place=Dir("保留标签");
                using(var db=new Store(place))db.SavePreference(pref);
                using(var db=new Store(place))
                {
                    var p=db.Preferences()[a.Id];
                    Eq(AppPurpose.Resolve(a.Copy(),p).Name,DiskBreakdown.Apps);
                    Require(p.Keep && p.TagList.Count()==2);
                    p.Tags="游戏";
                    Eq(AppPurpose.Resolve(a,p).Name,DiskBreakdown.Games);
                }
                string logo=Blob(Dir("图标样本"),"logo, test.ico",80);
                Eq(Discovery.RegisteredIcon("\""+logo+"\",0"),logo);
                Eq(Discovery.RegisteredIcon(logo+".exe"),"");
            });
            Case("M05 • 可用比例、数据为空、三类空间和硬链接冲销",()=>
            {
                var d=new Volume{Online=true,Total=1000,Free=219};
                Eq(Desk.UsedRatio(d),.781);
                Eq(Desk.Percent(0,0),"");Eq(Desk.Percent(null,5),"");
                Eq(Desk.Amount(1L<<30),"1 GiB");Eq(Desk.Amount(1L<<40),"1 TiB");
                d.Online=false;Eq(Desk.UsedRatio(d),0d);
                d.Total=0;d.Online=true;Eq(Desk.UsedRatio(d),0d);
                var root=Dir("媒体分配");
                var ledger=new DiskBreakdown();
                var media=ledger.Add(Path.Combine(root,"场景.MOV"),400);
                var doc=ledger.Add(Path.Combine(root,"内容.docx"),200);
                var sys=ledger.Add(Path.Combine(Discovery.Windows,"system32","示例.jpg"),120);
                var extra=ledger.Add(Path.Combine(root,"测试.bin"),1024);
                Eq(media.Kind,DiskBreakdown.Media); Eq(doc.Kind,DiskBreakdown.Documents);
                Eq(sys.Kind,DiskBreakdown.SystemFiles);Eq(extra.Kind,DiskBreakdown.Other);
                Eq(ledger.Results().Sum(t=>t.Bytes),1744L);
                media.Files--;media.Bytes-=400;
                Eq(ledger.Results().Count,3);
                var dir=Dir("受控文档");var test=Blob(dir,"样例.JPG",32768);
                Eq(new FileRow{Folder=true,Path=dir,Name="资料"}.Size,"文件夹");
                Eq(new FileRow{Name="文件",Path=test,Measured=true,Allocation=0}.Size,"0 B");
            });
            Case("M06 • 12,000 项明细与固定入口，不重复、不遗漏",()=>
            {
                foreach(int count in new[] {0,1,2,7,15,23,24,25,30,114,206,963,12000})
                {
                    var leaves=Enumerable.Range(0,count).Select(i=>new SpaceLeaf{Id="L"+i,Name="文档 "+i,Bytes=i%11==0?(long?)null:4096}).ToList();
                    var group=SpaceNode.Group("apps",DiskBreakdown.Apps,leaves);
                    foreach(int cap in new[]{12,15,21,24,30})
                    {
                        var shown=DriveData.Visible(group,cap);
                        Require(shown.Count<=cap);
                        var flattened=shown.SelectMany(n=>n.Items).ToList();
                        Eq(flattened.Count,count);
                        Eq(flattened.Select(i=>i.Id).Distinct().Count(),count);
                        Eq(flattened.Sum(i=>i.Bytes??0),leaves.Sum(i=>i.Bytes??0));
                        Require(shown.Count(c=>c.Key=="tail")== (count>cap?1:0));
                        if(count>cap)Eq(shown.Last().Items.Length,count-cap+1);
                    }
                }
            });
            Case("M07 • 3,000 组随机窗口、极端比例和排序稳定性",()=>
            {
                var random=new Random(20261223);
                int checkedCount=0;
                double minSide=1e5;
                for(int scenario=0;scenario<3000;scenario++)
                {
                    int width=random.Next(605,2210),height=random.Next(332,1230);
                    int count=random.Next(1,139);
                    long? Amount(int i) => (scenario%8) switch
                    {
                        0=>0L,1=>4096L,2=>null,3=>i==0?1L<<50:1024L,
                        _=>(long)Math.Pow(2,random.Next(12,43))*random.Next(1,37)
                    };
                    var sample=SpaceNode.Group("a","应用",Enumerable.Range(0,count).Select(i=>new SpaceLeaf{Id="x"+i,Name="应用 "+i,Bytes=Amount(i)}));
                    var nodes=DriveData.Visible(sample,OrderedLayout.Capacity(width,height));
                    var one=OrderedLayout.Arrange(nodes,width,height,false,8);
                    var two=OrderedLayout.Arrange(nodes,width,height,false,8);
                    double area=0,previous=double.MaxValue;
                    for(int i=0;i<one.Length;i++)
                    {
                        checkedCount++;
                        var slot=one[i].Slot;
                        var tile=one[i].Square;
                        Require(!tile.IsEmpty && tile.Width>0 && tile.Height>0);
                        minSide=Math.Min(minSide,Math.Min(tile.Width,tile.Height));
                        Require(tile.Left>=0 && tile.Top>=0 && tile.Right<=width+.01 && tile.Bottom<=height+.01);
                        Require(slot.Contains(tile));Eq(slot,two[i].Slot);
                        for(int j=0;j<i;j++)Require(!one[j].Square.IntersectsWith(tile),"重叠");
                        double size=slot.Width*slot.Height;
                        if(nodes[i].Key!="tail")Require(size<=previous+.001,"容量越大却显示越小");
                        previous=size;
                        area+=size;
                    }
                    Require(Math.Abs(area-width*height)<.01,"留有未分配的矩形");
                }
                Console.WriteLine("rectangles="+checkedCount+" shortest="+minSide.ToString("0.00"));
                Require(minSide>=32,"点击范围太小");
            });
        }
    }
}

