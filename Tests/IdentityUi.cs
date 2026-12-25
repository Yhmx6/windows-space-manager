using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading.Tasks;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void IdentityUi()
        {
            var app=IsolatedApp();
            var db=new Store(Dir("跨页核对"));
            var seed=ReferenceData();AttachPreviewIcons(seed);db.SaveSnapshot(seed);
            var w=QAWindow(db);
            try
            {
                const string id="product:harbor.test";
                var first=w.Data.Volumes.First();
                var entry=new StoragePart{Kind=Kind.Game,Title="林间港口",Owner=id,Path=first.Root+"林间港口",Role="游戏本体",Bytes=4L<<30,Files=324};
                first.Generation=3;first.IndexRoot=first.Root;first.IndexError=null;first.Breakdown.Clear();first.Breakdown.Add(entry);
                first.Measured=entry.Bytes;
                var path=entry.Path+@"\HarborDemo.exe";
                HistoryRead sample(long millis,int minute)=>new HistoryRead{ReadAt=new DateTime(2026,12,25,11,minute,10),Rows={
                    new HistoryRecord{Program=path,Identity="exe:"+path,Millis=millis,Switches=9,Stamp=DateTime.UtcNow.AddMinutes(-1)}}};
                void Change(long ms,int minute)=>w.History.SetFixture(sample(ms,minute),w.Data,w.Prefs);
                Change(68000,3);
                var h=w.Home;
                var icons=w.Data.Apps.Take(2).Select(a=>Icons.LocalChoice(a.IconPath)).ToArray();
                Icons.SetChoice(db,id,icons[0]);
                w.Navigate(PageId.Apps);h.ChooseCategory(Kind.Game);h.FindBox.Text=entry.Title;Pump(380);
                AppRow Row()=>h.Rows.Items.Cast<AppRow>().Single(x=>x.Location?.Owner==id);
                Image Actual(ListBox list,object row)
                {
                    list.ScrollIntoView(row);Pump(120);
                    var cell=(ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
                    Require(cell!=null && cell.IsVisible,"需要实际可见的列表单元");
                    var image=Descendants<Image>(cell).FirstOrDefault(i=>i.Source!=null && i.IsVisible && i.ActualWidth>0);
                    Require(image!=null,"本机资源可解码但列表没有图标");
                    return image;
                }
                string Pixels(ImageSource image)=>ToolMarks.Fingerprint(image);
                string Expected()=>Pixels(Icons.ForOwner(id,w.Data).Result);
                void Duration()
                {
                    var row=Row();var latest=w.History.Find(id);
                    Console.WriteLine($"  record={latest?.Millis} / {latest?.Focus}, management={row.UseMs} / {row.Use}");
                    Eq(row.UseMs,latest.Millis);Eq(row.Use,latest.Focus);
                    var cell=(ListBoxItem)h.Rows.ItemContainerGenerator.ContainerFromItem(row);
                    Require(Descendants<TextBlock>(cell).Any(t=>t.IsVisible && t.Text==latest.Focus),"管理页时长文本未同步");
                }
                Case("ID01 • 未登记游戏的列表行与归属不同，冷启动显示核实图标与时间",()=>{
                    Require(Row().Id!=id);Eq(Pixels(Actual(h.Rows,Row()).Source),Expected());Duration();
                });
                Case("ID02 • 占用不变，仅更新 Windows 时间",()=>{
                    h.Rows.SelectedItem=Row();
                    Change(8100000,5);h.Incremental(first.Id,Array.Empty<string>());Pump(320);
                    Duration();Eq((h.Rows.SelectedItem as AppRow)?.Id,Row().Id);
                });
                Case("ID03 • 只更新主归属的图标，核对已显示的管理行",()=>{
                    string before=Expected();
                    Icons.SetChoice(db,id,icons[1]);h.Incremental(first.Id,Array.Empty<string>());Pump(360);
                    string after=Expected();Require(before!=after);
                    Eq(Pixels(Actual(h.Rows,Row()).Source),after,"原图仍被显示");
                });
                Case("ID04 • 统计、管理页、详情和 HTML 对照同一批数据",()=>{
                    w.Navigate(PageId.Stats);Pump(170);
                    var stats=(StatsView)w.ContentArea.Content;
                    var row=stats.Leaders.Items.Cast<HistoryItem>().Single(x=>x.Id==id);
                    Eq(Pixels(Actual(stats.Leaders,row).Source),Expected());
                    Require(StatsView.ExportHtml(new[]{row}).Contains(row.Focus));
                    stats.OpenApp(id);Pump();Require(Descendants<TextBlock>(w.PaneContent).Any(x=>x.Text==row.Focus));w.HideDrawer();
                    w.Navigate(PageId.Apps);Pump(210);Duration();
                    Eq(row.Millis,Row().UseMs);Eq(row.Focus,Row().Use);
                    Eq(Pixels(Actual(h.Rows,Row()).Source),Expected());
                });
                Case("ID05 • 统计页只换图，保留原记录与选择",()=>{
                    w.Navigate(PageId.Stats);Pump(120);
                    var stats=(StatsView)w.ContentArea.Content;
                    var row=stats.Leaders.Items.Cast<HistoryItem>().Single(x=>x.Id==id);
                    stats.Leaders.SelectedItem=row;
                    Icons.SetChoice(db,id,icons[0]);Pump(260);
                    Eq(Pixels(Actual(stats.Leaders,row).Source),Expected(),"统计图标未同步");
                    Require(ReferenceEquals(row,stats.Leaders.SelectedItem));
                });
                Case("ID06 • 无可信候选、快速替换和清空、深浅色重取",()=>{
                    w.Navigate(PageId.Apps);Pump(130);
                    Icons.SetChoice(db,id,null);Pump(140);
                    Require(Row().Image==null,"无资源时还保留旧图");
                    Icons.SetChoice(db,id,icons[0]);Icons.SetChoice(db,id,icons[1]);
                    w.SetAppearance(true);Pump(240);
                    Eq(Pixels(Actual(h.Rows,Row()).Source),Expected());
                    w.SetAppearance(false);Pump(120);
                    Eq(Pixels(Actual(h.Rows,Row()).Source),Expected());
                });
                Case("ID07 • 读取中切页、共享一次读取，管理和统计同步更新",()=>{
                    var waiting=new TaskCompletionSource<HistoryRead>();
                    int reads=0;
                    w.History.SetReaderForTest(()=>{reads++;return waiting.Task;});
                    Click(h.ReadUsage);Require(w.History.Loading && !h.ReadUsage.IsEnabled);
                    w.Navigate(PageId.Stats);Pump(70);
                    var stats=(StatsView)w.ContentArea.Content;
                    Require(!stats.Refresh.IsEnabled && !stats.Export.IsEnabled);
                    waiting.SetResult(sample(9000123,12));Pump(180);
                    Eq(reads,1);Eq(Row().UseMs,9000123L);
                    var record=stats.Leaders.Items.Cast<HistoryItem>().Single(r=>r.Id==id);
                    Eq(record.Millis,Row().UseMs);Eq(record.Focus,Row().Use);
                    Require(stats.Current.Text.Contains(h.UsageStatus.Text) && stats.Current.Text.Contains("11:12:10"));
                    Require(StatsView.ExportHtml(new[]{record}).Contains("9000123"));
                    w.History.SetReaderForTest(()=>Task.FromResult(sample(9100001,14)));
                    Click(stats.Refresh);Eq(Row().UseMs,9100001L);
                    Require(stats.Refresh.IsEnabled);w.Navigate(PageId.Apps);Pump();Duration();
                });
                Case("ID08 • 上次成功数据、读取失败、排除与过期回调",()=>{
                    w.History.SetReaderForTest(()=>Task.FromResult(new HistoryRead{Issue="模拟读取失败"}));
                    Click(h.ReadUsage);Eq(Row().UseMs,9100001L);
                    Require(h.UsageStatus.Text.Contains("读取失败")&&h.UsageStatus.Text.Contains("11:14:10"));
                    var pref=w.GetPref(id);pref.Excluded=true;w.WritePref(pref);Pump();
                    Eq(Row().Use,"已排除");Require(w.History.Find(id)==null);
                    pref.Excluded=false;w.WritePref(pref);Pump();Duration();
                    var delayed=new TaskCompletionSource<HistoryRead>();
                    w.History.SetReaderForTest(()=>delayed.Task);Click(h.ReadUsage);
                    Change(9030100,20);delayed.SetResult(sample(1,3));Pump(120);
                    Eq(w.History.Find(id).Millis,9030100L);w.History.SetReaderForTest(null);
                });
                Case("ID09 • 登记应用快速滚动复用、跨盘、冷热缓存和同名不同归属",()=>{
                    var apps=w.Data.Apps;
                    h.ChooseCategory(Kind.App);h.ChooseDrive("");Pump(240);
                    var initial=h.Rows.Items.Cast<AppRow>().Where(x=>x.App!=null).Take(2).ToArray();
                    Require(initial.Length==2);initial[1].App.Name=initial[0].Name;
                    Icons.SetChoice(db,initial[0].Id,icons[0]);Icons.SetChoice(db,initial[1].Id,icons[1]);
                    h.Reload();Pump(180);
                    for(int j=0;j<3;j++)
                    {
                        h.Rows.ScrollIntoView(h.Rows.Items[h.Rows.Items.Count-1]);Pump(40);
                        foreach(var item in initial)
                        {
                            var shown=h.Rows.Items.Cast<AppRow>().Single(x=>x.Id==item.Id);
                            Eq(Pixels(Actual(h.Rows,shown).Source),Pixels(Icons.ForOwner(item.Id,w.Data).Result));
                        }
                    }
                    Require(Pixels(Icons.ForOwner(initial[0].Id,w.Data).Result)!=Pixels(Icons.ForOwner(initial[1].Id,w.Data).Result));
                    var drive=initial[0].App.Roots[0].VolId;
                    h.ChooseDrive(drive);Pump();
                    var single=h.Rows.Items.Cast<AppRow>().Single(x=>x.Id==initial[0].Id);
                    Eq(Pixels(Actual(h.Rows,single).Source),Pixels(Icons.ForOwner(single.Id,w.Data).Result));
                });
            }
            finally{w.Close();app.Shutdown();}
        }
    }
}
