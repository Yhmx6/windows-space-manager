using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

namespace SpaceManager
{
    public sealed class PlatformTicket
    {
        public string Provider {get;set;}="";
        public string Identifier {get;set;}="";
        public string Title {get;set;}="";
        public string PreviousPath {get;set;}="";
        public string PreviousKey {get;set;}="";
        public string PreviousVolume {get;set;}="";
        public string TargetRoot {get;set;}="";
        public string TargetVolume {get;set;}="";
        public long Before {get;set;}
        public long Free {get;set;}
        public long? Current {get;set;}
        public string VersionBefore {get;set;}="";
        public string VersionAfter {get;set;}="";
        public string Observed {get;set;}="";
        public string ObservedKey {get;set;}="";
        public long CheckedAt {get;set;}
        public bool VerifiedLocation {get;set;}
        public long ConfirmedAt {get;set;}
        public bool Abandoned {get;set;}
        [ScriptIgnore] public string Summary=>(Ntfs.Root(PreviousPath).TrimEnd('\\'))+" → "+
            TargetRoot.TrimEnd('\\')+"  ·  "+Info.Bytes(Current??Before,2);
    }

    internal sealed class PlatformObservation
    {
        internal string Provider,Identifier,Path,Volume,Key,Version;
        internal long Allocated;
        internal bool Complete;
    }

    internal static class PlatformTransfer
    {
        internal const string SteamClient="Steam",WindowsClient="Windows";
        internal const string Waiting="待平台处理",Located="位置已核实";
        internal static bool Family(string value)
        {
            if(string.IsNullOrWhiteSpace(value) || value.Length>96)return false;
            int split=value.IndexOf('_');
            return split>=3 && value.Length-split-1==13 && value.LastIndexOf('_')==split &&
                value.All(x=>x is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '.' or '-' or '_') &&
                !value.StartsWith("Microsoft.Windows.",StringComparison.OrdinalIgnoreCase) &&
                !value.StartsWith("MicrosoftWindows.",StringComparison.OrdinalIgnoreCase) &&
                !value.StartsWith("Microsoft.VCLibs",StringComparison.OrdinalIgnoreCase);
        }
        internal static string Provider(Installed app)
        {
            if(app==null || app.Background || app.Offline || app.OnlyManual)return "";
            if(Steam.Number(app.SteamId) && string.IsNullOrEmpty(app.PackageFamily))return SteamClient;
            if(string.IsNullOrEmpty(app.SteamId) && Family(app.PackageFamily))return WindowsClient;
            return "";
        }
        internal static string Identifier(Installed app)=>Provider(app)==SteamClient?app.SteamId:
            Provider(app)==WindowsClient?app.PackageFamily:"";
        internal static string UriFor(PlatformTicket ticket)
        {
            if(ticket.Provider==SteamClient && Steam.Number(ticket.Identifier))return "steam://nav/games/details/"+ticket.Identifier;
            if(ticket.Provider==WindowsClient && Family(ticket.Identifier))return "ms-settings:appsfeatures";
            throw new IOException("未核实的程序登记不能打开管理入口。");
        }
        internal static PlatformObservation Observe(string provider,string id,CancellationToken ct,
            IEnumerable<string> libraryRoots=null,PackageCatalog registered=null)
        {
            ct.ThrowIfCancellationRequested();
            string path,version;
            if(provider==SteamClient && Steam.Number(id))
            {
                var warnings=new List<string>();
                var games=Steam.Read(libraryRoots??Steam.InstallRoots(),warnings,ct);
                var matches=games.Where(app=>app.SteamId==id).SelectMany(app=>app.Roots)
                    .Where(r=>r.Role=="游戏本体").Select(r=>r.Path).Distinct(Info.CI).ToArray();
                if(matches.Length!=1)throw new IOException("未找到唯一的 Steam 游戏目录。请等待平台完成操作后重试。");
                path=matches[0];
                string common=Path.GetDirectoryName(path);
                var manifest=Path.Combine(Path.GetDirectoryName(common),"appmanifest_"+id+".acf");
                var state=LocalKv.Load(manifest).Child("AppState");
                if(state==null || state.Value("appid")!=id || !Kind.Is(state.Value("installdir"),Path.GetFileName(path)) ||
                   state.Value("StateFlags")!="4")throw new IOException("Steam 清单尚未呈现单一的完整安装状态，请等待下载或更新结束。");
                version=Info.Clean(state.Value("buildid"),80);
            }
            else if(provider==WindowsClient && Family(id))
            {
                var catalog=registered??PackageCatalog.Current(ct,id);
                var matches=catalog.Entries.Where(p=>p.Role=="应用包" && Kind.Is(p.Family,id) &&
                    p.BelongsTo(Ntfs.Root(p.Location))).ToArray();
                if(!catalog.Complete || matches.Length!=1)throw new IOException("当前账户无法核实唯一主应用包。系统组件、框架和资源包不支持此操作。");
                path=matches[0].Location;
                version=matches[0].FullName;
                matches[0].Inspect(Ntfs.VolumeAt(path),Ntfs.Root(path));
            }
            else throw new IOException("暂不支持该应用的官方迁移流程。");
            if(!Ntfs.SafeParents(path,out _) || !Ntfs.Same(Ntfs.Normalize(path),path))
                throw new IOException("登记路径不可访问或包含重定向。");
            var volume=Ntfs.VolumeAt(path);
            if(!volume.CanChange)throw new IOException("安装位置不在在线的本机固定 NTFS 卷。");
            using var home=Ntfs.Open(path);
            var before=Ntfs.Fact(home,path);
            if(!before.Folder || !Ntfs.Same(Ntfs.FinalName(home),path))throw new IOException("安装目录已变化。");
            var todo=new Stack<(string Path,string Key)>();
            todo.Push((path,before.TagKey));
            var files=new HashSet<FileKey>();
            long bytes=0;
            int count=0;
            while(todo.Count>0)
            {
                ct.ThrowIfCancellationRequested();
                var dir=todo.Pop();
                if(!Ntfs.SafeParents(dir.Path,out _) || Ntfs.TryTag(dir.Path)!=dir.Key)
                    throw new IOException("清点时安装位置已变化。");
                foreach(var entry in Ntfs.Enumerate(dir.Path))
                {
                    ct.ThrowIfCancellationRequested();
                    if(++count>350000)throw new IOException("本次安装清单超过 35 万项，需在平台内人工核对。");
                    if(entry.Indirect || !Ntfs.Under(entry.Path,path))throw new IOException("安装范围含链接或占位文件，无法完整核对。");
                    using var h=Ntfs.Open(entry.Path);
                    var f=Ntfs.Fact(h,entry.Path);
                    if(!Ntfs.Same(Ntfs.FinalName(h),entry.Path) || f.Folder!=entry.Directory)
                        throw new IOException("清点期间目录内容已改变。");
                    if(f.Folder)todo.Push((entry.Path,f.TagKey));
                    else if(files.Add(f.Key))bytes=checked(bytes+f.Allocated);
                }
            }
            if(files.Count==0 || bytes==0 || Ntfs.VolumeAt(path).Id!=volume.Id || Ntfs.TryTag(path)!=before.TagKey ||
                Ntfs.Fact(home,path).Changed!=before.Changed)throw new IOException("安装范围为空、无法计量或仍在变化。");
            return new PlatformObservation{Provider=provider,Identifier=id,Path=path,Volume=volume.Id,Key=before.TagKey,
                Allocated=bytes,Version=version,Complete=true};
        }

        internal static WorkPlan Prepare(Installed app,PlatformObservation before,Volume requested)
        {
            string kind=Provider(app),id=Identifier(app);
            if(string.IsNullOrEmpty(kind) || !before.Complete || before.Provider!=kind || before.Identifier!=id ||
                !app.Roots.Any(r=>!r.Historical && !r.RequiresReview && r.VolId==before.Volume && Ntfs.Same(r.Path,before.Path)))
                throw new IOException("当前安装位置和原登记不一致，请先更新应用登记。");
            var source=Ntfs.VolumeAt(before.Path);
            var target=Ntfs.VolumeAt(requested.Root);
            if(!requested.CanChange || target.Id!=requested.Id || target.Id==source.Id || !target.CanChange ||
                source.Id!=before.Volume || !source.CanChange || !Ntfs.SafeParents(before.Path,out _) ||
                Ntfs.TryTag(before.Path)!=before.Key || before.Allocated<=0)
                throw new IOException("请选择另一块在线的本机固定 NTFS 卷。");
            if(target.Available<before.Allocated)throw new IOException("目标剩余空间小于当前安装目录实占，暂不发起。");
            var ticket=new PlatformTicket{Provider=kind,Identifier=id,Title=app.Name,PreviousPath=before.Path,PreviousKey=before.Key,
                PreviousVolume=source.Id,TargetRoot=target.Root,TargetVolume=target.Id,Before=before.Allocated,Free=target.Available,
                VersionBefore=before.Version??""};
            var job=new WorkPlan{Type=WorkType.Platform,Platform=ticket,Destination=target.Root,DestinationVolume=target.Id,
                Available=target.Available,Required=before.Allocated,State=Waiting,Finished=true,Note="等待在官方工具中操作，尚未核实新位置。"};
            job.Items.Add(new PlanItem{Source=before.Path,SourceVolume=before.Volume,Target=target.Root,Step=ItemStep.Check,
                Folder=true,Allocated=before.Allocated,Note=job.Note});
            job.Readings.Add(new VolumeReading{Id=source.Id,Name=source.Name,Before=source.Available,Began=source.LastSeen});
            job.Readings.Add(new VolumeReading{Id=target.Id,Name=target.Name,Before=target.Available,Began=target.LastSeen});
            job.Prepared=true;job.Fingerprint=job.FreezeKey();return job;
        }
        internal static void Begin(WorkPlan job,Store store,Action<string> open)
        {
            if(!job.Prepared || job.Type!=WorkType.Platform || job.Fingerprint!=job.FreezeKey() || job.State!=Waiting)
                throw new IOException("平台预览已失效。");
            job.Prepared=false;
            var ticket=job.Platform;
            string uri=UriFor(ticket);
            if(Ntfs.VolumeAt(ticket.TargetRoot).Id!=ticket.TargetVolume || Ntfs.VolumeAt(ticket.TargetRoot).Available<ticket.Before ||
                !Ntfs.SafeParents(ticket.PreviousPath,out _) || Ntfs.VolumeAt(ticket.PreviousPath).Id!=ticket.PreviousVolume ||
                Ntfs.TryTag(ticket.PreviousPath)!=ticket.PreviousKey)throw new IOException("来源、目标或余量在确认前发生了变化。");
            store.SaveJob(job);
            try{open(uri);}
            catch(Exception){job.Note="官方工具没有成功打开。原件未由本程序移动，可稍后手动打开并核对。";store.SaveJob(job);throw;}
        }
        internal static void Check(WorkPlan job,PlatformObservation latest)
        {
            if(job.Type!=WorkType.Platform || job.Platform==null || job.Platform.Abandoned)throw new IOException("没有可用的平台任务。");
            var record=job.Platform;
            var item=job.Items.Single();
            record.VerifiedLocation=false;record.ConfirmedAt=0;record.CheckedAt=DateTime.UtcNow.Ticks;
            job.State=Waiting;item.Step=ItemStep.Check;
            if(latest==null || latest.Provider!=record.Provider || latest.Identifier!=record.Identifier || !latest.Complete)
            {
                job.Note="无法核实相同的程序标识，保留上次位置。";return;
            }
            record.Observed=latest.Path;record.ObservedKey=latest.Key;record.Current=latest.Allocated;record.VersionAfter=latest.Version??"";
            if(latest.Volume!=record.TargetVolume || !Ntfs.Under(latest.Path,record.TargetRoot) || latest.Allocated<=0 ||
                !Ntfs.SafeParents(latest.Path,out _) || Ntfs.VolumeAt(latest.Path).Id!=record.TargetVolume ||
                Ntfs.TryTag(latest.Path)!=latest.Key)
            {job.Note="登记位置仍在原盘，或与所选目标不同，不能确认完成。";return;}
            if(!Ntfs.SafeParents(record.PreviousPath,out _,false) || Ntfs.VolumeAt(record.PreviousPath).Id!=record.PreviousVolume ||
                Ntfs.TryFlags(record.PreviousPath,out _) || Marshal.GetLastWin32Error() is not (2 or 3))
            {job.Note="原位置仍存在或不可核查，不能确认整项已移动。";return;}
            record.VerifiedLocation=true;
            item.Target=latest.Path;
            job.State=Located;
            job.Note="已核对新位置与占用，仍需确认启动、更新、配置和存档。";
            foreach(var reading in job.Readings)
            {
                var now=Ntfs.VolumeAt(reading.Name+"\\");
                if(reading.Id==now.Id){reading.After=now.Available;reading.Ended=now.LastSeen;}
            }
        }
        internal static void Accept(WorkPlan job,PlatformObservation current,bool start,bool update,bool settings,bool saves)
        {
            var ticket=job.Platform;
            if(ticket==null || !ticket.VerifiedLocation || job.State!=Located || !start || !update || !settings || !saves)
                throw new IOException("请先核对实际位置，并确认四项使用情况。");
            string key=ticket.ObservedKey;long? size=ticket.Current;string version=ticket.VersionAfter;
            Check(job,current);
            if(!ticket.VerifiedLocation || ticket.ObservedKey!=key || size!=ticket.Current || version!=ticket.VersionAfter)
                throw new IOException("再次核对时安装位置、版本或容量变化，请重新检查。");
            ticket.ConfirmedAt=DateTime.UtcNow.Ticks;
            job.State="已完成";
            job.Note="已核对登记和实占。启动、更新、配置及存档由用户确认。";
            job.Items[0].Step=ItemStep.Complete;job.Items[0].Note=job.Note;
        }
    }
}
