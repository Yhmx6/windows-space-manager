using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace SpaceManager
{
    internal static class Info
    {
        public const string Title = "Windows 空间管理器";
        public const string Name = "SpaceManager";
        public static string Version => typeof(Info).Assembly.GetName().Version.ToString(3);
        public static bool Portable => File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "portable.mode"));
        public static string DefaultData => Portable ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Data") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YHMX", "SpaceManager");
        public static readonly StringComparer CI = StringComparer.OrdinalIgnoreCase;
        public static readonly CultureInfo Display = CultureInfo.GetCultureInfo("zh-CN");
        public static string Id(string value)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value.ToUpperInvariant())), 0, 16).Replace("-", "").ToLowerInvariant();
        }
        public static string Bytes(long? length, int digits = 1)
        {
            if (!length.HasValue)
                return "未核实";
            var n = (double)length.Value;
            var units = new[] { "B", "KiB", "MiB", "GiB", "TiB", "PiB", "EiB" };
            int i = 0;
            while (Math.Abs(n) >= 1024 && i < units.Length - 1)
            {
                n /= 1024;
                i++;
            }
            string fmt = i == 0 ? "N0" : (digits > 1 ? "0.##" : "0.#");
            return n.ToString(fmt, CultureInfo.InvariantCulture) + " " + units[i];
        }
        public static string Signed(long b) => (b > 0 ? "+" : "") + Bytes(b);
        public static string Duration(long ms)
        {
            if (ms > 0 && ms < 1000)
                return "不到 1 秒";
            var s = Math.Max(0, ms) / 1000;
            if (s < 60)
                return s + " 秒";
            if (s < 3600)
                return s / 60 + " 分" + (s % 60 == 0 ? "" : " " + s % 60 + " 秒");
            return s / 3600 + " 时" + (s % 3600 < 60 ? "" : " " + (s % 3600) / 60 + " 分");
        }
        public static string Time(DateTime? time) => time.HasValue ? time.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", Info.Display) : "暂无";
        public static string Day(DateTime time) => time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public static string Json(object item) => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 }.Serialize(item);
        public static T Read<T>(string json) => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 }.Deserialize<T>(json);
        public static string Clean(string s, int max = 256)
        {
            if (string.IsNullOrWhiteSpace(s))
                return "";
            string x = new string(s.Where(c => !char.IsControl(c) && c != '\u202e' && c != '\u202d').ToArray()).Trim();
            return x.Length > max ? x.Substring(0, max) : x;
        }
        public static string ShortError(Exception e)
        {
            var ex = e.GetBaseException();
            return ex switch
            {
                UnauthorizedAccessException => "没有访问权限",
                FileNotFoundException => "找不到该文件",
                DirectoryNotFoundException => "目录不存在或磁盘已离线",
                PathTooLongException => "路径过长",
                OperationCanceledException => "已取消",
                _ => Clean(ex.Message, 340)
            };
        }
    }

    public sealed class Volume
    {
        public List<string> VerifiedProtected {get;set;}=new List<string>();
        public long Generation {get;set;}
        public int ScanWorkers {get;set;}
        public long Journal {get;set;}
        public long Cursor {get;set;}
        public long Revision {get;set;}
        public long LastFull {get;set;}
        public DiskCapacity Capacity { get; set; }
        public PackageCoverage Packages { get; set; }
        public VolumeChanges Changes { get; set; }
        public ManagerFootprint Footprint { get; set; }
        public long? LastMeasuredUsed { get; set; }
        public long? LastMeasuredReserve { get; set; }
        public long? HistoricalUsed { get; set; }
        public long HistoricalStamp { get; set; }
        [ScriptIgnore] public bool Legacy => Generation == 0 && Whole;
        [ScriptIgnore] public bool WholeVolumeKnown => Capacity?.CallerOnly != true;
        [ScriptIgnore] public long? Difference => WholeVolumeKnown && Generation > 0 ? (long?)(Used - Measured) : null;
        [ScriptIgnore] public DateTime? SummaryTime => HistoricalStamp>0 ? new DateTime(HistoricalStamp,DateTimeKind.Utc) : LastScan;
        public long PendingBytes {get;set;}
        public long ConflictBytes {get;set;}
        public long UnresolvedGames {get;set;}
        public int DeferredFolders {get;set;}
        public string IndexRoot {get;set;}="";
        public string RulesVersion {get;set;}="";
        [ScriptIgnore] public bool NeedsCheck {get;set;}
        [ScriptIgnore] public string CheckNote {get;set;} = "";
        [ScriptIgnore] public int ChangeCount {get;set;}
        public long LastIncremental {get;set;}
        public int LastScopeCount {get;set;}
        [ScriptIgnore] public string IndexError {get;set;}
        public List<StoragePart> Breakdown { get; set; } = new List<StoragePart>();
        public string Id
        {
            get; set;
        }
        public string Root
        {
            get; set;
        }
        public string Label { get; set; } = "";
        public string Format { get; set; } = "";
        public bool Online
        {
            get; set;
        }
        public bool Removable
        {
            get; set;
        }
        public long Total
        {
            get; set;
        }
        public long Free
        {
            get; set;
        }
        public long Available
        {
            get; set;
        }
        public long Cluster
        {
            get; set;
        }
        public long LastSeen
        {
            get; set;
        }
        public long SweepTime
        {
            get; set;
        }
        public long Shared
        {
            get; set;
        }
        public long SharedCount
        {
            get; set;
        }
        public long Other
        {
            get; set;
        }
        public long Skipped
        {
            get; set;
        }
        public long Measured
        {
            get; set;
        }
        public long Files
        {
            get; set;
        }
        public bool Whole
        {
            get; set;
        }
        public string ScanError
        {
            get; set;
        }
        [ScriptIgnore] public bool Supported => Online && Info.CI.Equals(Format, "NTFS");
        [ScriptIgnore] public bool CanChange => Supported && !Removable;
        [ScriptIgnore] public string Name => (Root ?? "?").TrimEnd('\\');
        [ScriptIgnore] public string Text => Name + "  " + (Online ? Info.Bytes(Available) + " 可用" : "已离线");
        [ScriptIgnore] public long Used => Math.Max(0, Total - (WholeVolumeKnown ? Free : Available));
        [ScriptIgnore] public DateTime? LastScan => SweepTime > 0 ? new DateTime(SweepTime, DateTimeKind.Utc) : (DateTime?)null;
        public Volume Copy()
        {
            var v=(Volume)MemberwiseClone();
            v.Capacity=Capacity?.Copy();
            v.Packages=Packages?.Copy();
            v.Changes=Changes?.Copy();
            v.Footprint=Footprint?.Copy();
            v.VerifiedProtected=VerifiedProtected?.ToList()??new List<string>();
            v.Breakdown=(Breakdown??new List<StoragePart>()).Select(x=>x.Copy()).ToList();
            return v;
        }
        public void CaptureSummary(long saved)
        {
            if (Legacy && !HistoricalUsed.HasValue)
            {
                HistoricalUsed = Used;
                HistoricalStamp = SweepTime > 0 ? SweepTime : saved;
            }
        }
        public void AdoptSpace(Volume now)
        {
            Capacity = now.Capacity?.Copy();
            Label = now.Label;
            Root = now.Root;
            Format = now.Format;
            Total = now.Total;
            Free = now.Free;
            Available = now.Available;
            Cluster = now.Cluster;
            Online = now.Online;
            LastSeen = now.LastSeen;
            Removable = now.Removable;
        }
    }

    public sealed class RootInfo
    {
        public string Path { get; set; } = "";
        public string VolId { get; set; } = "";
        public string Role { get; set; } = "应用本体";
        public string Source { get; set; } = "";
        public bool Manual
        {
            get; set;
        }
        public bool FromIndex { get; set; }
        public string SourcePath { get; set; } = "";
        public string ConfirmedIdentity { get; set; } = "";
        public bool RequiresReview
        {
            get; set;
        }
        public long? Bytes
        {
            get; set;
        }
        public long Logical
        {
            get; set;
        }
        public long Count
        {
            get; set;
        }
        public long Skip
        {
            get; set;
        }
        public long LinkCount
        {
            get; set;
        }
        public string Status { get; set; } = "待扫描";
        public long Scanned
        {
            get; set;
        }
        public bool Historical
        {
            get; set;
        }
        public RootInfo Copy() => (RootInfo)MemberwiseClone();
        [ScriptIgnore] public string Size => Info.Bytes(Bytes);
        [ScriptIgnore] public string Drive => Path?.Length > 2 ? Path.Substring(0, 2) : "位置未知";
        public void Reset()
        {
            Bytes = null;
            Count = 0;
            Logical = 0;
            LinkCount = 0;
            Skip = 0;
            Status = "待扫描";
            Historical = false;
            Scanned = 0;
        }
    }

    public sealed class Installed
    {
        public string Id
        {
            get; set;
        }
        public string Name
        {
            get; set;
        }
        public string Publisher { get; set; } = "";
        public string Version { get; set; } = "";
        public string Kind { get; set; } = "桌面应用";
        public string Source { get; set; } = "";
        public string Exe { get; set; } = "";
        public string PackageFamily { get; set; } = "";
        public string SteamId { get; set; } = "";
        public string Note { get; set; } = "";
        public string IconPath { get; set; } = "";
        public int IconNumber {get;set;}
        public long? Estimate
        {
            get; set;
        }
        public List<RootInfo> Roots { get; set; } = new List<RootInfo>();
        public List<string> Keys { get; set; } = new List<string>();
        public long Discovered
        {
            get; set;
        }
        public bool OnlyManual
        {
            get; set;
        }
        public bool Offline
        {
            get; set;
        }
        public bool Background
        {
            get; set;
        }
        [ScriptIgnore] public string Badge => !string.IsNullOrEmpty(Name) ? StringInfo.GetNextTextElement(Name).ToUpperInvariant() : "?";
        public Installed Copy()
        {
            var item = (Installed)MemberwiseClone();
            item.Roots = Roots.Select(r => r.Copy()).ToList();
            item.Keys = new List<string>(Keys);
            return item;
        }
        public IEnumerable<RootInfo> Selected(string volume = null, bool history = false) =>
            Roots.Where(x => (string.IsNullOrEmpty(volume) || Info.CI.Equals(x.VolId, volume)) && (history || !x.Historical));
        public long? SizeOn(string volume = null, bool history = false)
        {
            long total = 0;
            bool found = false;
            foreach (var r in Selected(volume, history))
                if (r.Bytes.HasValue)
                {
                    total += r.Bytes.Value;
                    found = true;
                }
            return found ? total : (long?)null;
        }
        public bool HasGap(string volume = null) => Selected(volume, true).Any(r => r.Skip > 0 || !r.Bytes.HasValue || r.Historical || r.Role == "已知主程序");
        public bool On(string volume) => string.IsNullOrEmpty(volume) || Roots.Any(r => Info.CI.Equals(r.VolId, volume));
    }

    public sealed class FolderAnchor
    {
        public string Path
        {
            get; set;
        }
        public string Volume
        {
            get; set;
        }
        public string Entity
        {
            get; set;
        }
        public FolderAnchor Copy() => (FolderAnchor)MemberwiseClone();
        public static FolderAnchor Capture(string path)
        {
            if (!Ntfs.SafeParents(path, out var reason))
                throw new IOException(reason);
            var d = Ntfs.VolumeAt(path);
            if (!d.Supported)
                throw new IOException("关联位置需要本机 NTFS 卷");
            using var h = Ntfs.Open(path);
            if (!Ntfs.Same(Ntfs.FinalName(h), path))
                throw new IOException("实际位置与选择的路径不符");
            return new FolderAnchor { Path = path, Volume = d.Id, Entity = Ntfs.Fact(h, path).TagKey };
        }
        internal string Mapped(IList<Volume> volumes)
        {
            var d = volumes.FirstOrDefault(v => v.Online && Info.CI.Equals(v.Id, Volume));
            return d == null || !Ntfs.IsDrivePath(Path) ? null : d.Root + Path.Substring(3);
        }
    }
    public sealed class Preference
    {
        public string Id
        {
            get; set;
        }
        public string Tags { get; set; } = "";
        public bool Keep
        {
            get; set;
        }
        public bool Excluded
        {
            get; set;
        }
        public bool Always
        {
            get; set;
        }
        public bool Portable
        {
            get; set;
        }
        public string ManualName { get; set; } = "";
        public string ManualExe { get; set; } = "";
        public FolderAnchor ProcessLink
        {
            get; set;
        }
        public List<string> Folders { get; set; } = new List<string>();
        public List<FolderAnchor> Anchors { get; set; } = new List<FolderAnchor>();
        internal void BindAdded()
        {
            Anchors ??= new List<FolderAnchor>();
            Anchors.RemoveAll(a => !Folders.Any(f => Ntfs.Same(a.Path, f)));
            foreach (var f in Folders)
                if (!Anchors.Any(a => Ntfs.Same(a.Path, f)))
                    Anchors.Add(FolderAnchor.Capture(f));
        }
        [ScriptIgnore] public IEnumerable<string> TagList => (Tags ?? "").Split(new[] { ',', '，', ';', '；', '、', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(x => Info.Clean(x, 35)).Where(x => x.Length > 0).Distinct(Info.CI).Take(20);
        public Preference Copy()
        {
            var p = (Preference)MemberwiseClone();
            p.Folders = new List<string>(Folders);
            p.ProcessLink = ProcessLink?.Copy();
            p.Anchors = (Anchors ?? new List<FolderAnchor>()).Select(a => a.Copy()).ToList();
            return p;
        }
    }

    public sealed class Snapshot
    {
        public List<Volume> Volumes { get; set; } = new List<Volume>();
        public List<Installed> Apps { get; set; } = new List<Installed>();
        public long Saved
        {
            get; set;
        }
        public long DurationMs
        {
            get; set;
        }
        public List<string> Warnings { get; set; } = new List<string>();
        public bool Whole
        {
            get; set;
        }
        public bool DiscoveryOnly
        {
            get; set;
        }
        [ScriptIgnore] public DateTime? Stamp => Saved > 0 ? new DateTime(Saved, DateTimeKind.Utc) : (DateTime?)null;
        public Snapshot Copy() => new Snapshot { Volumes = Volumes.Select(i => i.Copy()).ToList(), Apps = Apps.Select(i => i.Copy()).ToList(), Saved = Saved, DurationMs = DurationMs, Warnings = new List<string>(Warnings), Whole = Whole, DiscoveryOnly = DiscoveryOnly };
        public Installed Get(string id) => Apps.FirstOrDefault(a => Info.CI.Equals(id, a.Id));
        public Volume Drive(string id) => Volumes.FirstOrDefault(a => Info.CI.Equals(id, a.Id));
        public void RefreshOnline(IList<Volume> actual)
        {
            foreach (var disk in Volumes)
            {
                disk.CaptureSummary(Saved);
                var now = actual.FirstOrDefault(d => Info.CI.Equals(d.Id, disk.Id));
                if (now == null)
                    disk.Online = false;
                else
                {
                    bool wasOnline=disk.Online;
                    disk.AdoptSpace(now);
                    if(disk.Generation>0 && !string.IsNullOrEmpty(disk.IndexRoot) && !Ntfs.Same(Ntfs.Root(disk.IndexRoot),disk.Root))
                    {
                        disk.IndexError="盘符已变更，请重新核对";
                        disk.NeedsCheck=true;
                    }
                    else if(!wasOnline && disk.Generation>0)
                    {
                        disk.NeedsCheck=true;
                        disk.CheckNote="磁盘重新连接，显示上次结果";
                    }
                }
            }
            foreach (var disk in actual)
                if (Drive(disk.Id) == null)
                    Volumes.Add(disk.Copy());
            foreach (var a in Apps)
                foreach (var p in a.Roots)
                {
                    var disk = Drive(p.VolId);
                    if (disk == null || !disk.Online)
                    {
                        p.Historical = true;
                        continue;
                    }
                    if (p.Path.Length >= 3 && !p.Path.StartsWith(disk.Root, StringComparison.OrdinalIgnoreCase))
                        p.Historical = true;
                }
            Volumes = Volumes.OrderByDescending(v => v.Online).ThenBy(v => v.Root, Info.CI).ToList();
        }
    }

    internal sealed class ProgressInfo
    {
        public string Stage { get; set; } = "";
        public string Detail { get; set; } = "";
        public string Caption
        {
            get; set;
        }
        public long Count
        {
            get; set;
        }
        public long Bytes
        {
            get; set;
        }
        public double? Progress
        {
            get; set;
        }
    }
}
