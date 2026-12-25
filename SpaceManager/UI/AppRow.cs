using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Threading;
using System.Threading.Tasks;

namespace SpaceManager
{
    internal static partial class Icons
    {
        private sealed class IconRequest
        {
            public IconCandidate[] Files;
            public string SteamId,CacheId,Family,Title,Owner,Version;
            public string[] PackageRoots;
            public ArtworkRoot[] InstallRoots;
            public string Publisher;
            public int Pixels;
            public bool Dark;
            public long Ticket;
            public TaskCompletionSource<ImageSource> Source;
        }
        private static readonly ConcurrentDictionary<string, Task<ImageSource>> icons = new ConcurrentDictionary<string, Task<ImageSource>>(Info.CI);
        private static readonly BlockingCollection<IconRequest> queue = new BlockingCollection<IconRequest>();
        private static readonly string[][] palette ={
            new[]{"#DAEFEA","#116452"},new[]{"#EBE9F7","#5E5487"},new[]{"#F7E9D6","#956333"},
            new[]{"#E1ECF7","#446C98"},new[]{"#F6E5E3","#A25249"},new[]{"#DBEEF5","#326F82"},
            new[]{"#E7EDE0","#51713B"},new[]{"#E9E8F3","#4C5B86"}
        };
        [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint ExtractIconExW(string file, int index, out IntPtr large, IntPtr small, uint n);
        [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int SHDefExtractIconW(string file,int index,uint flags,out IntPtr big,IntPtr small,uint size);
        private static bool LargeIcon(string path,int index,out IntPtr handle,int pixels=96)
        {
            if(SHDefExtractIconW(path,index,0,out handle,IntPtr.Zero,(uint)pixels)==0 && handle!=IntPtr.Zero) return true;
            if(handle!=IntPtr.Zero)DestroyIcon(handle);
            handle=IntPtr.Zero;
            uint count=ExtractIconExW(path,index,out handle,IntPtr.Zero,1);
            return count!=uint.MaxValue && count>0 && handle!=IntPtr.Zero;
        }
        [DllImport("user32")] private static extern bool DestroyIcon(IntPtr icon);
        static Icons()
        {
            var thread = new Thread(Loop) { IsBackground = true, Name = "SpaceManager 本机图标" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        public static Brush Paint(string key, bool ink = false)
        {
            int i = 0;
            foreach (char c in key ?? "?")
                i = (i * 31 + c) % palette.Length;
            return Ui.Color(palette[i][ink ? 1 : 0]);
        }
    }
    internal sealed class DrivePart
    {
        public string Name
        {
            get; set;
        }
        public string Hint
        {
            get; set;
        }
        public Brush Paint
        {
            get; set;
        }
        public double Width
        {
            get; set;
        }
    }
    internal sealed class AppRow : INotifyPropertyChanged
    {
        public Installed App {get;private set;}
        internal StoragePart Location {get;private set;}
        private readonly string entryId,entryName;
        public string Id => App?.Id??entryId;
        public string Name => App?.Name??entryName;
        public AppPurpose Purpose { get; }
        public string VolumeId { get; }
        public string Letter => App?.Badge??(TagText??"·").Substring(0,1);
        public string Subtitle
        {
            get;
        }
        public long? Bytes
        {
            get;
        }
        public string Size
        {
            get;
        }
        public string Tags
        {
            get;
        }
        public string TagText
        {
            get;
        }
        public string FullText
        {
            get;
        }
        public long UseMs { get; private set; }
        public string Use { get; private set; }
        internal DateTime? Latest { get; private set; }
        public string UseHint { get; private set; }
        internal string OwnerId => App?.Id??Location?.Owner??"";
        internal bool UpdateUsage(HistoryBook book,Dictionary<string,Preference> prefs)
        {
            if(App==null && Location?.Kind is not (Kind.App or Kind.Game))return false;
            var usage=book.Find(OwnerId);
            bool excluded=prefs.TryGetValue(OwnerId,out var pref)&&pref.Excluded;
            string text=book.Label(OwnerId,excluded);
            long time=usage?.Millis??0;
            bool changed=UseMs!=time||Latest!=usage?.Last;
            Latest=usage?.Last;
            if(UseMs!=time){UseMs=time;Changed(nameof(UseMs));}
            if(Use!=text){Use=text;Changed(nameof(Use));}
            string hint=book.Description(OwnerId,excluded);
            if(hint!=UseHint){UseHint=hint;Changed(nameof(UseHint));}
            return changed;
        }
        public string DriveLabel
        {
            get;
        }
        public string DriveSummary
        {
            get;
        }
        public string Hint
        {
            get;
        }
        public string SizeHint
        {
            get;
        }
        public bool Tagged => !string.IsNullOrEmpty(TagText);
        public List<DrivePart> Parts
        {
            get;
        }
        public Visibility HasBar => Ui.Show(Parts.Count > 0);
        public Brush Tile => Icons.Paint(Name);
        public Brush LetterColor => Icons.Paint(Name, true);
        public Brush AmountColor => Ui.Color(Bytes.HasValue ? "Ink" : "Dim");
        public Visibility ShowTag => Ui.Show(Tagged);
        private ImageSource image;
        private bool requested;
        private int requestNumber;
        private Snapshot catalog;
        public string ArtworkHint {get;private set;}
        private bool Software=>App!=null || Location?.Kind is Kind.Game or Kind.App;
        public ImageSource Image
        {
            get
            {
                if(Software && !requested)RefreshImage();
                return image;
            }
        }
        public Visibility HasImage => Ui.Show(image != null);
        public Visibility NoImage => Ui.Show(image == null);
        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        internal Task<ImageSource> RequestImage()=>App!=null?Icons.ForApp(App,catalog):
            Location!=null && catalog!=null?Icons.ForOwner(OwnerId,catalog):Icons.ForPart(Location);

        // 行标识包含磁盘与路径，只用于选择与滚动。图标、历史都按稳定归属标识操作。
        internal void Adopt(AppRow next)
        {
            App=next.App;Location=next.Location;
            if(!ReferenceEquals(catalog,next.catalog))RefreshImage(next.catalog);
        }
        internal void RefreshImage(Snapshot latest=null)
        {
            if(!Software)return;
            if(latest!=null)
            {
                catalog=latest;
                if(App!=null)App=latest.Get(OwnerId)??App;
                if(!requested)return; // 虚拟列表中还未出现的行继续按需加载
            }
            requested=true;
            _=LoadImage(++requestNumber);
        }
        private async Task LoadImage(int number)
        {
            string owner=OwnerId;
            var token=Icons.Ticket(owner);
            var result=await RequestImage();
            if(number!=requestNumber || token!=Icons.Ticket(owner))return;
            var trace=Icons.InfoFor(owner);
            ArtworkHint=(trace?.Label??"暂时没有可用图标")+(result==null?"。右键可重试或更换图标。":"");
            Changed(nameof(ArtworkHint));
            if(ReferenceEquals(image,result))return;
            image=result;
            Changed(nameof(Image));Changed(nameof(HasImage));Changed(nameof(NoImage));
        }
        internal AppRow(Volume disk,SpaceLeaf leaf,HistoryItem usage=null,Snapshot snapshot=null)
        {
            catalog=snapshot;
            Location=(StoragePart)leaf.Source;
            VolumeId=disk.Id;entryId=disk.Id+"|"+leaf.Category+"|"+leaf.Id+"|"+Location.Path;
            entryName=string.IsNullOrEmpty(leaf.Name)?Location.Title:leaf.Name;
            TagText=Kind.Display(leaf.Category);Tags="";Bytes=leaf.Bytes;
            Subtitle=string.IsNullOrEmpty(Location.Path)?TagText:Location.Path;
            FullText=string.Join(" ",Name,Subtitle,TagText,Location.Role);
            DriveLabel=disk.Name;DriveSummary=disk.Name+"  "+Desk.Label(disk);Parts=new List<DrivePart>();
            UseMs=usage?.Millis??0;
            Use=leaf.Category is Kind.App or Kind.Game?(usage?.Focus??"暂无记录"):Location.Files>0?Location.Files.ToString("N0",Info.Display)+" 个":"—";
            Size=(disk.Online?"":"上次 ")+Info.Bytes(Bytes);
            SizeHint=TagText+"  ·  "+Size;
            Hint=Name+"  ·  "+TagText+"\n"+Subtitle;
        }
        public AppRow(Installed a, Snapshot snap, Preference pref, string volume, HistoryItem usage, bool recorded)
        {
            catalog=snap;
            App = a;
            VolumeId = volume ?? "";
            Purpose = AppPurpose.Resolve(a, pref);
            Tags = pref?.Tags ?? "";
            TagText = Purpose.Name;
            Subtitle = string.Join("  ·  ",new[]{a.Publisher,a.Version}.Where(s=>!string.IsNullOrWhiteSpace(s)));
            bool history = !string.IsNullOrEmpty(volume) && snap.Drive(volume)?.Online == false;
            Bytes = a.SizeOn(volume, history);
            Size = (Bytes.HasValue ? (history ? "上次 " : a.HasGap(volume) ? "≥ " : "") + Info.Bytes(Bytes) : a.Offline ? "已离线" : "—");
            SizeHint = (Bytes.HasValue ? (history ? "上次扫描的历史占用" : a.HasGap(volume) ? "已测部分，是当前容量的下限" : "卷上已分配空间") : a.Note != "" ? a.Note : "缺少完整可读取的目录") +
                (a.Estimate.HasValue ? "\n登记估计 " + Info.Bytes(a.Estimate) + "，不参与合计" : "");
            FullText = string.Join(" ", a.Name, a.Publisher, a.Exe, a.Version, Purpose.Name, string.Join(" ", a.Roots.Select(x => x.Path)));
            UseMs = usage?.Millis ?? 0;
            Use = pref?.Excluded == true ? "已排除" : usage != null ? usage.Focus : "暂无记录";
            var groups = a.Roots.Where(r => r.Path.Length > 2 && (VolumeId==""||Info.CI.Equals(r.VolId,VolumeId))).GroupBy(r => r.VolId != "" ? r.VolId : r.Drive).Select(g => new
            {
                name = g.First().Drive,
                bytes = g.Any(x => x.Bytes.HasValue) ? g.Sum(x => x.Bytes ?? 0) : (long?)null,
                history = g.Any(x => x.Historical)
            }).OrderBy(x => x.name, Info.CI).ToList();
            DriveLabel = groups.Count == 0 ? "—" : string.Join("   ", groups.Select(x => x.name + (x.history ? " 离线" : "")));
            DriveSummary = groups.Count == 0 ? "没有可靠位置" : string.Join("  ·  ", groups.Select(x => x.name + " " + Info.Bytes(x.bytes) + (x.history ? "（上次）" : "")));
            Hint = Name + "  ·  " + Purpose.Name + "\n" + DriveSummary;
            Parts = new List<DrivePart>();
            double total = groups.Where(x => !x.history && x.bytes > 0).Sum(x => (double)(x.bytes ?? 0));
            if (total > 0)
            {
                foreach (var g in groups.Where(x => !x.history && x.bytes > 0))
                    Parts.Add(new DrivePart
                    {
                        Name = g.name,
                        Hint = g.name + " " + Info.Bytes(g.bytes),
                        Paint = Ui.DriveColor(g.name),
                        Width = Math.Max(1, Math.Round(88 * g.bytes.Value / total))
                    });
            }
        }
    }
}
