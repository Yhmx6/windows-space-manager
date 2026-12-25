using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    // 只读当前用户 Explorer 的应用记录。不枚举其他账户、快捷方式组、文档或窗口标题。
    internal sealed class HistoryRecord
    {
        internal string Identity="", Label="", Family="", Program="", Product="";
        internal long Millis;
        internal int Switches;
        internal DateTime? Stamp;
        internal bool HasFocus => Millis>0 || Switches>0;
    }

    internal sealed class HistoryRead
    {
        internal readonly List<HistoryRecord> Rows=new List<HistoryRecord>();
        internal string Issue="";
        internal int Ignored;
        internal DateTime? ReadAt;
    }

    internal static class WindowsHistory
    {
        private const string Key=@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count";
        [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        private static extern int RegQueryValueExW(SafeRegistryHandle key,string name,IntPtr reserved,
            out uint type,[Out] byte[] data,ref uint size);

        // 仅展开确定的本机已知目录。不按注册表内容访问网络或启动外部程序。
        private static readonly Dictionary<string,Environment.SpecialFolder> Known=new Dictionary<string,Environment.SpecialFolder>(Info.CI){
            ["{905e63b6-c1bf-494e-b29c-65b732d3d21a}"]=Environment.SpecialFolder.ProgramFiles,
            ["{6d809377-6af0-444b-8957-a3773f02200e}"]=Environment.SpecialFolder.ProgramFiles,
            ["{7c5a40ef-a0fb-4bfc-874a-c0f2e0b9fa8e}"]=Environment.SpecialFolder.ProgramFilesX86,
            ["{f1b32785-6fba-4fcf-9d55-7b8e7f157091}"]=Environment.SpecialFolder.LocalApplicationData,
            ["{3eb685db-65f9-4cf6-a03a-e3ef65729f3d}"]=Environment.SpecialFolder.ApplicationData,
            ["{f38bf404-1d43-42f2-9305-67de0b28fc23}"]=Environment.SpecialFolder.Windows,
            ["{1ac14e77-02e7-4e5d-b744-2eb1ae5198b7}"]=Environment.SpecialFolder.System,
        };
        internal static string ShellName(string name)
        {
            // Explorer 值名的 ROT13 字母表示。中文、数字和标点原样保留。
            var chars=name.ToCharArray();
            for(int i=0;i<chars.Length;i++){
                char c=chars[i];
                if(c>='A' && c<='Z')chars[i]=(char)('A'+(c-'A'+13)%26);
                if(c>='a' && c<='z')chars[i]=(char)('a'+(c-'a'+13)%26);
            }
            return new string(chars);
        }
        private static bool SafeName(string text)=>!string.IsNullOrEmpty(text) && text.Length<=1024 &&
            !text.Any(c=>char.IsControl(c) || (c>='\u202a'&&c<='\u202e') || (c>='\u2066'&&c<='\u2069'));
        internal static HistoryRecord Parse(string label,byte[] bytes,DateTime nowUtc)
        {
            if(bytes?.Length!=72 || !SafeName(label) || label.StartsWith("UEME_",StringComparison.OrdinalIgnoreCase))return null;
            var r=new HistoryRecord();
            if(label.StartsWith("{",StringComparison.Ordinal) && label.Length>39 && label[38]=='\\'){
                string known=label.Substring(0,38);
                if(!Known.TryGetValue(known,out var folder))return null;
                var dir=Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
                if(!Ntfs.IsDrivePath(dir))return null;
                label=dir.TrimEnd('\\')+label.Substring(38);
            }
            if(Ntfs.IsDrivePath(label) && label.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            {
                if(label.Substring(3).IndexOfAny(new[]{':','"','*','?','<','>','|','/'})>=0 ||
                    label.Substring(3).Split('\\').Any(f=>f.Length==0||f[0]==' '||f.EndsWith(".")||f.EndsWith(" ")))return null;
                r.Program=label;
                r.Label=label.Substring(label.LastIndexOf('\\')+1);
                if(r.Label.Length<=4 || r.Label.Length>255 || ProductArtwork.Ignore(r.Label))return null;
                r.Identity="exe:"+label;
                r.Product="桌面程序";
            }
            else if(Regex.IsMatch(label,@"\A[A-Za-z0-9.-]{2,100}_[A-Za-z0-9]{13}![A-Za-z0-9.-]{1,100}\z",RegexOptions.CultureInvariant))
            {
                r.Family=label.Split('!')[0];r.Label=r.Family.Split('_')[0];
                r.Identity="app:"+label;r.Product="打包应用";
            }
            else return null;
            int count=BitConverter.ToInt32(bytes,8);
            uint ms=BitConverter.ToUInt32(bytes,12);
            if(count<0 || ms==uint.MaxValue || ms==0 && count==int.MaxValue)return null;
            r.Switches=count;r.Millis=ms;
            long ft=BitConverter.ToInt64(bytes,60);
            if(ft>0 && ft<=nowUtc.ToFileTimeUtc()){
                var stamp=DateTime.FromFileTimeUtc(ft);
                if(stamp.Year>=2000)r.Stamp=stamp;
            }
            return r.HasFocus || r.Stamp.HasValue ? r : null;
        }
        internal static HistoryRead Read()
        {
            var r=new HistoryRead();
            try{
                using var key=Registry.CurrentUser.OpenSubKey(Key,false);
                if(key==null){r.Issue="此账户没有可用的 Windows 应用历史。";return r;}
                var now=DateTime.UtcNow;
                var names=key.GetValueNames();
                if(names.Length>16000){r.Issue="系统历史超出本次读取上限，未采用部分结果。";return r;}
                var buffer=new byte[72];
                foreach(var name in names)
                {
                    if(!SafeName(name)){r.Ignored++;continue;}
                    uint length=72;
                    int code=RegQueryValueExW(key.Handle,name,IntPtr.Zero,out uint type,buffer,ref length);
                    if(code==5)throw new UnauthorizedAccessException();
                    if(code!=0 || type!=3 || length!=72){r.Ignored++;continue;}
                    try{
                        var item=Parse(ShellName(name),buffer,now);
                        if(item!=null)r.Rows.Add(item);else r.Ignored++;
                    }catch(Exception ex) when(Discovery.Recoverable(ex)){r.Ignored++;}
                }
                r.ReadAt=DateTime.Now;
            }catch(Exception ex) when(Discovery.Recoverable(ex)||ex is SecurityException || ex is EntryPointNotFoundException || ex is DllNotFoundException){
                r.Rows.Clear();r.Issue="无法读取此账户的 Windows 应用历史。系统设置和权限保持原样。";
            }
            return r;
        }
    }

    internal sealed class HistoryItem : System.ComponentModel.INotifyPropertyChanged
    {
        internal string Id="", Match="", Program="";
        public string Name {get;set;}
        public string Source {get;set;}
        public long Millis {get;set;}
        public int Switches {get;set;}
        public DateTime? Last {get;set;}
        public int Rank {get;set;}
        public double Relative {get;set;}
        public long? Occupied { get; set; }
        public string WithSpace => Source+"   ·   "+(Occupied.HasValue?Info.Bytes(Occupied,2):"容量待核实");
        public string Focus => Millis>0 ? Millis<1000 ? "不足 1 秒" : Millis<60000 ? (Millis/1000)+" 秒":Info.Duration(Millis):"暂无记录";
        public string Count => Switches>0?Switches.ToString("N0",Info.Display):"暂无记录";
        public string When => Last?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")??"暂无记录";
        internal bool Observed => Millis>0 || Switches>0;
        public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
        // 屏幕上同一行的应用身份不变时只更新绑定字段。历史重新配对仍由 HistoryBook 完成。
        internal void RefreshFrom(HistoryItem source)
        {
            if(!Info.CI.Equals(Id,source.Id))throw new ArgumentException("统计记录身份不一致。");
            void Changed(string field)=>PropertyChanged?.Invoke(this,new System.ComponentModel.PropertyChangedEventArgs(field));
            Match=source.Match;Program=source.Program;
            if(Name!=source.Name){Name=source.Name;Changed(nameof(Name));}
            if(Source!=source.Source || Occupied!=source.Occupied)
            {
                Source=source.Source;Occupied=source.Occupied;
                Changed(nameof(Source));Changed(nameof(Occupied));Changed(nameof(WithSpace));
            }
            if(Millis!=source.Millis){Millis=source.Millis;Changed(nameof(Millis));Changed(nameof(Focus));}
            if(Switches!=source.Switches){Switches=source.Switches;Changed(nameof(Switches));Changed(nameof(Count));}
            if(Last!=source.Last){Last=source.Last;Changed(nameof(Last));Changed(nameof(When));}
            if(Rank!=source.Rank){Rank=source.Rank;Changed(nameof(Rank));}
            if(Relative!=source.Relative){Relative=source.Relative;Changed(nameof(Relative));}
        }
        internal HistoryItem DisplayCopy()
        {
            var copy=(HistoryItem)MemberwiseClone();
            copy.PropertyChanged=null;
            return copy;
        }
    }

    // 按需读取，内存快照不进入 SQLite、备份、分类或操作清单。
    internal sealed class HistoryBook
    {
        private readonly HashSet<string> conflicts=new HashSet<string>(Info.CI);
        internal string Absence(string id)=>conflicts.Contains(id)?"暂无记录。相同的程序入口对应多个对象，无法唯一归属。":
            "暂无记录。Windows 未提供能唯一匹配的前台记录。";
        private readonly bool simulated;
        private HistoryRead raw;
        private Task<HistoryRead> pending;
        private Func<Task<HistoryRead>> testReader;
        private readonly Dictionary<string,HistoryItem> byApp=new Dictionary<string,HistoryItem>(Info.CI);
        internal List<HistoryItem> Items {get;private set;}=new List<HistoryItem>();
        internal bool Loaded=>raw!=null;
        internal bool Loading=>pending!=null;
        internal string Issue {get;private set;}="";
        internal DateTime? ReadAt=>raw?.ReadAt;
        internal string Status=>Loading?"正在读取历史…":
            (Issue!=""?"读取失败 · ":"")+(ReadAt.HasValue?"上次更新 "+ReadAt.Value.ToString("MM-dd HH:mm:ss"):"暂无成功记录");
        internal HistoryBook(bool isTest){simulated=isTest;if(isTest)raw=new HistoryRead();}
        internal HistoryItem Find(string id)=>!string.IsNullOrEmpty(id)&&byApp.TryGetValue(id,out var v)?v:null;
        internal string Label(string id,bool excluded)
        {
            if(excluded)return "已排除";
            if(Find(id) is HistoryItem row)return row.Focus;
            if(Loading || !Loaded)return "读取中…";
            if(Issue!="" && !ReadAt.HasValue)return "读取失败";
            return conflicts.Contains(id??"")?"匹配冲突":"暂无记录";
        }
        internal string Description(string id,bool excluded)
        {
            if(excluded)return "已在本程序中隐藏此应用的历史。";
            var record=Find(id);
            var text=record==null?Absence(id):"累计前台时间  "+record.Focus+"    ·    最近记录  "+record.When;
            if(Issue!="")return Issue+(ReadAt.HasValue?"\n保留上次结果。"+text+"\n"+Status:"");
            return text+"\n"+Status;
        }
        internal void SetFixture(HistoryRead fixture,Snapshot snap,Dictionary<string,Preference> prefs)
        {
            if(!simulated)throw new InvalidOperationException("仅限独立测试。");
            pending=null;raw=fixture??throw new ArgumentNullException(nameof(fixture));Issue=raw.Issue;Bind(snap,prefs);
        }
        internal void SetReaderForTest(Func<Task<HistoryRead>> reader)
        {
            if(!simulated)throw new InvalidOperationException("仅限独立测试。");
            testReader=reader;
        }
        // 同时进入多个页面共用一次读取。第一个完成的等待者负责发布，过期回调不再改写。
        internal async Task<bool> Acquire(bool force=false)
        {
            if((simulated && testReader==null) || (Loaded&&!force&&pending==null))return false;
            var current=pending??=(simulated?testReader():Task.Run(WindowsHistory.Read));
            try
            {
                var value=await current;
                if(pending!=current)return false;
                Issue=value.Issue;
                if(Issue=="" || !ReadAt.HasValue)raw=value;
                return true;
            }
            finally{if(pending==current)pending=null;}
        }
        private static readonly HashSet<string> SystemHosts=new HashSet<string>(new[]{
            "explorer","searchapp","searchhost","shellexperiencehost","startmenuexperiencehost","systemsettings",
            "conhost","svchost","taskhostw","runtimebroker","textinputhost","backgroundtaskhost","applicationframehost",
            "msiexec","dllhost","rundll32","regsvr32","sihost","cmd","powershell","pwsh","wscript","cscript",
            "install","uninstall","updater","update","werfault","smartscreen","taskeng","mmc","wermgr","setuphost",
            "java","javaw","dotnet","node","python","pythonw","msedgewebview2","cefsharp.browsersubprocess"
        },Info.CI);
        private static bool Interactive(string path)
        {
            if(!Ntfs.IsDrivePath(path) || !path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))return false;
            string file=Path.GetFileName(path);
            if(ProductArtwork.Ignore(file)||SystemHosts.Contains(Path.GetFileNameWithoutExtension(file)))return false;
            return !Regex.IsMatch(file,@"(?i)(?:^|[._ -])(?:uninstall|installation|install|updat(?:e|er)|setup|agent|background|service|helper|bootstrap|launcherhelper|crashpad|redist|patcher)(?:[._ -]|$)");
        }
        private static readonly HashSet<string> GenericGameRoots=new HashSet<string>(new[]{
            "游戏","游戏库","games","game","gamelibrary","steamlibrary","steam","steamapps","common","steamappscommon",
            "program files","program files (x86)","programdata","windows","users","desktop","downloads","documents","appdata"
        },Info.CI);
        private static bool DedicatedGameRoot(string path)
        {
            if(!Ntfs.IsDrivePath(path)||path.TrimEnd('\\').Length<=3)return false;
            return !GenericGameRoots.Contains(Path.GetFileName(path.TrimEnd('\\')));
        }
        private static bool EligibleFamily(string family)=>!Regex.IsMatch(family??"",
            @"(?i)(?:shellexperiencehost|startmenuexperiencehost|windows\.search|windows\.sechealthui|windows\.cloudexperiencehost|immersivecontrolpanel|windows\.apprep|windows\.contentdeliverymanager|webexperience|accountscontrol|windowspicker|desktopappinstaller|sharetarget)[._-]");
        internal void Bind(Snapshot snap,Dictionary<string,Preference> prefs)
        {
            if(raw==null)return;
            byApp.Clear();conflicts.Clear();Items=new List<HistoryItem>();
            var owners=new Dictionary<string,Installed>(Info.CI);
            var manual=new Dictionary<string,Installed>(Info.CI);
            var hidden=new HashSet<string>(Info.CI);
            var games=new Dictionary<string,Installed>(Info.CI);
            var kinds=new Dictionary<string,string>(Info.CI);
            void Add(Dictionary<string,Installed> map,string key,Installed app,bool excluded)
            {
                if(string.IsNullOrWhiteSpace(key))return;
                if(excluded)hidden.Add(key);
                if(map.TryGetValue(key,out var current) && current?.Id!=app.Id)
                {
                    if(current!=null)conflicts.Add(current.Id);
                    conflicts.Add(app.Id);map[key]=null;
                }
                else map[key]=app;
            }
            foreach(var app in snap.Apps)
            {
                prefs.TryGetValue(app.Id,out var prefsFor);
                bool excluded=prefsFor?.Excluded==true;
                if(string.IsNullOrWhiteSpace(app.Id)||string.IsNullOrWhiteSpace(app.Name)||app.Offline&&!excluded)continue;
                var purpose=AppPurpose.Resolve(app,prefsFor).Name;
                if(purpose is not (Kind.App or Kind.Game))continue;
                kinds[app.Id]=purpose;
                if(purpose==Kind.Game && !app.Background)
                    foreach(var root in app.Roots.Where(r=>r.Role=="游戏本体"&&!r.RequiresReview&&!r.Historical &&
                        DedicatedGameRoot(r.Path)))
                        Add(games,root.Path.TrimEnd('\\'),app,excluded);
                if(Interactive(app.Exe) && (string.IsNullOrEmpty(app.SteamId) ||
                    app.Roots.Any(r=>r.Role=="游戏本体"&&!r.Historical&&!r.RequiresReview&&Ntfs.Under(app.Exe,r.Path))))
                    Add(owners,app.Exe,app,excluded);
                Add(owners,app.PackageFamily,app,excluded);
                if(prefsFor?.ProcessLink is FolderAnchor link){
                    var path=link.Mapped(snap.Volumes);
                    if(excluded){Add(manual,path??link.Path,app,true);continue;}
                    if(path!=null && Ntfs.SafeParents(path,out _) && Ntfs.TryTag(path)==link.Entity)
                        Add(manual,path,app,false);
                }
            }
            // 未列入卸载登记的游戏仅使用有确切来源的专属本体目录。未知游戏、启动器和附属目录不提供依据。
            foreach(var disk in snap.Volumes.Where(d=>d.Supported && d.Generation>0 && d.IndexError==null))
            foreach(var part in disk.Breakdown.Where(p=>p.Kind==Kind.Game && p.Role=="游戏本体" && p.Bytes>0 &&
                !string.IsNullOrWhiteSpace(p.Owner)&&!string.IsNullOrWhiteSpace(p.Title)&&DedicatedGameRoot(p.Path) &&
                Ntfs.Under(p.Path,disk.IndexRoot)))
            {
                if(snap.Get(part.Owner)!=null||part.Owner.StartsWith("wegame-candidate:",StringComparison.OrdinalIgnoreCase) ||
                    part.Owner.StartsWith("more:",StringComparison.OrdinalIgnoreCase) || part.Owner.StartsWith("manual:",StringComparison.OrdinalIgnoreCase))continue;
                if(!part.Owner.StartsWith("wegame:",StringComparison.OrdinalIgnoreCase) && !Icons.IsCatalogProduct(part))continue;
                var entry=new Installed{Id=part.Owner,Name=part.Title,Kind=Kind.Game};
                kinds[entry.Id]=Kind.Game;
                Add(games,part.Path.TrimEnd('\\'),entry,prefs.TryGetValue(entry.Id,out var pref)&&pref.Excluded);
            }
            foreach(var group in raw.Rows.GroupBy(x=>x.Identity,Info.CI))
            {
                var row=group.OrderByDescending(x=>x.Millis).ThenByDescending(x=>x.Stamp).First();
                var key=row.Family!=""?row.Family:row.Program;
                if(string.IsNullOrEmpty(key) || hidden.Contains(key))continue;
                if(row.Program!="" && !Interactive(row.Program) || row.Family!="" && !EligibleFamily(row.Family))continue;
                bool linked=manual.TryGetValue(key,out var owner);
                bool gameDirectory=false;
                if(!linked && !owners.TryGetValue(key,out owner) && row.Program!="")
                {
                    // 独立游戏安装目录可作为补充证据；不按相似名称、快捷方式或任意系统标识关联。
                    string path=row.Program;
                    if(Regex.IsMatch(path,@"(?i)\\(?:_?commonredist|redist|installer|uninstall|support|crashreporter|anticheat|tools|prereqs?|redistributables)\\") ||
                       Regex.IsMatch(Path.GetFileName(path),@"(?i)^(launcher|start|steam|setup|update|helper|bootstrap|crashhandler)\.exe$"))continue;
                    while(path.LastIndexOf('\\')>2)
                    {
                        path=path.Substring(0,path.LastIndexOf('\\'));
                        if(!games.TryGetValue(path,out var game))continue;
                        if(game==null || hidden.Contains(path) || owner!=null && !Info.CI.Equals(owner.Id,game.Id))
                        {owner=null;break;}
                        owner=game;gameDirectory=true;
                    }
                }
                if(owner==null || owner.Offline || owner.Background || !kinds.TryGetValue(owner.Id,out var kind))continue;
                if(prefs.TryGetValue(owner.Id,out var preference)&&preference.Excluded)continue;
                var value=new HistoryItem{
                    Name=Info.Clean(owner.Name,156),Id=owner.Id,Program=row.Program,
                    Source=kind,
                    Match=linked?"已核实手动关联的主程序。":gameDirectory?"程序位于已核实的独立游戏安装目录。":
                          row.Family!=""?"与本机应用包匹配。":"与登记的主程序路径匹配。",
                    Millis=row.Millis,Switches=row.Switches,Last=row.Stamp
                };
                // 一款软件只保留一条可解释的 Windows 记录，避免将不同入口的累计值重复相加。
                if(!byApp.TryGetValue(owner.Id,out var prior) || (value.Millis>0 && prior.Millis==0) ||
                    (value.Millis>0)==(prior.Millis>0) && (Nullable.Compare(value.Last,prior.Last)>0 ||
                    value.Last==prior.Last&&value.Millis>prior.Millis))byApp[owner.Id]=value;
            }
            var amounts=snap.Volumes.Where(v=>v.Online && v.Total>0 && v.Generation>0)
                .GroupBy(v=>v.Id,Info.CI).SelectMany(g=>g.First().Breakdown)
                .Where(p=>p.Kind is Kind.App or Kind.Game && !string.IsNullOrEmpty(p.Owner))
                .GroupBy(p=>p.Owner,Info.CI).ToDictionary(g=>g.Key,g=>g.Sum(p=>p.Bytes),Info.CI);
            foreach(var row in byApp.Values)
                if(amounts.TryGetValue(row.Id,out long bytes))row.Occupied=bytes;
            Items=byApp.Values.OrderByDescending(x=>x.Millis).ThenBy(r=>r.Name,Info.CI).ToList();
        }
    }


}
