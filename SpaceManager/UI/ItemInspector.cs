using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;

namespace SpaceManager
{
    public partial class VolumeScreen
    {
        private void TileInfo(SpaceTile tile)
        {
            if(tile.Node.Leaf?.Source is not StoragePart source || string.IsNullOrWhiteSpace(source.Path))return;
            var menu=tile.ContextMenu??new ContextMenu();tile.ContextMenu=menu;
            var explain=new MenuItem{Header="用途、影响和关联位置…"};
            var ask=new MenuItem{Header="问 AI 这个位置有什么用…"};
            void OpenPanel(bool direct)
            {
                if(tile.Node.Leaf?.Source is not StoragePart part)return;
                var disk=IsCombined?Host.Data.Drive(tile.Node.Leaf.Origin):Drive;
                if(disk==null || !disk.Supported || !Ntfs.IsDrivePath(part.Path)){Host.Toast("原磁盘不可用。");return;}
                Host.Try(()=>
                {
                    if(!Ntfs.SafeParents(part.Path,out _)||Ntfs.VolumeAt(part.Path).Id!=disk.Id)throw new IOException("此位置已发生变化，请重新扫描。");
                    var fact=Ntfs.Fact(part.Path);
                    if(part.Entry!=null && (fact.TagKey!=part.Entry.Key || disk.Id!=part.Entry.Volume))
                        throw new IOException("此处已是其他文件，请重新扫描。");
                    var row=new AnalysisRow{Volume=disk.Id,Path=part.Path,Key=fact.TagKey,Owner=part.Owner,Name=part.Title,Role=part.Role,Reason=part.Reason,
                        Bytes=part.Bytes,Directory=fact.Folder,Category=part.Kind};
                    if(direct)Host.AskAbout(part.Path,row.Directory,row.Bytes,row.Category,row.Role,row.Key);
                    else Host.InspectLocation(row);
                });
            }
            explain.Click+=(s,e)=>OpenPanel(false);
            ask.Click+=(s,e)=>OpenPanel(true);
            menu.Items.Insert(0,explain);menu.Items.Insert(1,ask);
        }
    }

    public partial class MainWindow
    {
        internal async void InspectLocation(AnalysisRow row)
        {
            var panel=new StackPanel();
            var caption=string.IsNullOrEmpty(row.Name)?Path.GetFileName(row.Path):row.Name;
            Ui.Explanation(caption,"SectionTitle","Ink",19).AddTo(panel);
            Ui.PathText(row.Path).Gap(7,10).AddTo(panel);
            Ui.Pair(Ui.Text("当前范围内占用","Body","Sub",14),Ui.Text(Info.Bytes(row.Bytes,2),"SectionTitle")).Gap(8).AddTo(panel);
            string label=string.Join("   ·   ",new[]{Kind.Display(row.Category),row.Role}.Where(s=>!string.IsNullOrEmpty(s)));
            Ui.Explanation(label,"Body","Ink",14).Gap(7).AddTo(panel);
            if(!string.IsNullOrWhiteSpace(row.Reason))Ui.Explanation(row.Reason,"Hint").Gap(5).AddTo(panel);
            var state=Ui.Explanation("正在核对位置和修改时间…","Hint").Gap(10).AddTo(panel);
            var brief=new FileBrief(row.Path,row.Directory,row.Logical??row.Bytes,row.Category,row.Role,row.Key);
            Ui.Section("用途与影响").AddTo(panel);
            Ui.Card(Ui.Explanation(brief.Explanation,"Body","Ink",14),14,"Mint").AddTo(panel);
            if(!string.IsNullOrEmpty(row.Owner))
            {
                var name=ObjectName(row.Owner);
                Ui.Section("关联对象").AddTo(panel);
                Ui.Btn(name+"  ·  查看位置与依据",()=>ShowOwnership(row.Owner,name),"Link").AddTo(panel);
            }
            if(Db.Flag("expertView"))
            {
                Ui.Section("计量信息").AddTo(panel);
                Ui.Explanation("物理身份   "+row.Key+"\n主分类占用   "+row.Bytes?.ToString("N0")+" 字节"+
                    (row.Logical.HasValue?"\n逻辑大小   "+row.Logical.Value.ToString("N0")+" 字节":"")).AddTo(panel);
            }
            var location=Ui.Btn("在文件整理中定位",()=>LocateInFolder(row.Path,row.Volume,row.Key));
            var ask=Ui.Btn("问 AI",()=>AskAbout(row.Path,row.Directory,row.Logical??row.Bytes,row.Category,row.Role,row.Key),"Primary");
            location.IsEnabled=ask.IsEnabled=false;
            ShowPanel("用途与影响",panel,Ui.Pair(location,ask.Gap(0,0,10)),500);
            if(row.Blocked||string.IsNullOrEmpty(row.Key)||string.IsNullOrEmpty(row.Path))
            {state.Text="仅有扫描摘要，未核对到具体文件身份。";return;}
            try
            {
                var date=await Task.Run(()=>
                {
                    if(!Ntfs.SafeParents(row.Path,out _) || Ntfs.VolumeAt(row.Path).Id!=row.Volume)throw new IOException();
                    var now=Ntfs.Fact(row.Path);
                    if(now.TagKey!=row.Key || now.Folder!=row.Directory)throw new IOException();
                    return DateTime.FromFileTimeUtc(now.Modified).ToLocalTime();
                });
                if(PaneContent.Content!=panel || shuttingDown)return;
                state.Text="最近修改  "+date.ToString("yyyy-MM-dd HH:mm",Info.Display)+"   ·   不能推断使用频率";
                location.IsEnabled=ask.IsEnabled=true;
            }
            catch{if(PaneContent.Content==panel)state.Text="无法核对原位置或文件已变化，请重新扫描。";}
        }
    }
}
