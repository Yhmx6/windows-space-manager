using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace SpaceManager
{
    public sealed class ManagerFootprint
    {
        public long At { get; set; }
        public long Main { get; set; }
        public long Index { get; set; }
        public long Journals { get; set; }
        public long Archives { get; set; }
        public long Historical { get; set; }
        public int Skipped { get; set; }
        public long AlreadyCounted { get; set; }
        public long Additional => checked(Main + Index + Journals + Archives + Historical - AlreadyCounted);
        internal ManagerFootprint Copy() => (ManagerFootprint)MemberwiseClone();
    }

    internal sealed class Balance
    {
        internal readonly long? Gap, Residual;
        internal readonly long Confirmed;
        internal bool Inconsistent => Gap < 0 || Residual < 0;
        internal Balance(long? used,long measured,long? reserved,long extraPackages,long own)
        {
            Gap = used - measured;
            if (reserved < 0 || extraPackages < 0 || own < 0 || measured < 0)
                throw new InvalidDataException("分配量不能为负。");
            Confirmed = checked((reserved??0) + extraPackages + own);
            Residual = Gap - Confirmed;
        }
    }

    internal sealed class SpaceEvidence
    {
        internal Volume Disk;
        internal long Start, End, BeforeFree, AfterFree;
        internal int Locations, Unreadable, Aliases, Skipped, Overlap, ExtraFiles, OldGenerations, Dirty;
        internal long ExtraBytes, ProtectedBytes;
        internal int ProtectedFiles, PendingCopies;
        internal string Health="", Shadow="";
        internal string[] Issues=Array.Empty<string>();
        internal ManagerFootprint Own;
        internal RestrictedFiles Restricted=new RestrictedFiles();
        internal bool Changed => Math.Abs(AfterFree-BeforeFree) >= Math.Max(1048576L,Disk.Cluster);
        internal Balance Numbers => new Balance(Disk.WholeVolumeKnown?Disk.Used:(long?)null, Disk.Measured,
            UsageSplit.ReserveOf(Disk), ExtraBytes, checked((Own?.Additional??0)+ProtectedBytes+Restricted.Bytes));
    }

    internal sealed partial class FileIndex
    {
        private static string KindOfData(string file,string active)
        {
            if (Kind.Is(file,"space.db")) return "main";
            if (Kind.Is(file,active)) return "index";
            if (Regex.IsMatch(file,@"^(?:space|index(?:-[0-9a-f]{32})?)\.db-(wal|shm|journal)$",RegexOptions.IgnoreCase))return "journal";
            if (Regex.IsMatch(file,@"^before-v[0-9]+-[0-9]+-(?:[0-9a-f]{6}|[0-9a-f]{32})\.db$",RegexOptions.IgnoreCase))return "backup";
            if (Regex.IsMatch(file,@"^index(?:-[0-9a-f]{32})?\.db$",RegexOptions.IgnoreCase))return "history";
            return "";
        }

        private static FileFact CheckedFact(string path)
        {
            using var h=Ntfs.Open(path);
            if(!Ntfs.Same(Ntfs.FinalName(h),path))throw new IOException("文件实际路径不符。");
            return Ntfs.Fact(h,path);
        }

        internal ManagerFootprint MeasureSelf(IndexSql db,Volume disk,HashSet<string> seen,CancellationToken token)
        {
            string area=store.DirectoryPath;
            if (!Ntfs.Inside(area,disk.IndexRoot) || !Ntfs.Same(disk.Root,Ntfs.Root(area)))return null;
            var totals=new ManagerFootprint{At=DateTime.UtcNow.Ticks};
            try
            {
                if(!Ntfs.SafeParents(area,out _) || Ntfs.VolumeAt(area).Id!=disk.Id)throw new IOException("数据目录已变化。");
                string identity=CheckedFact(area).TagKey;
                foreach(var item in Ntfs.Enumerate(area))
                {
                    token.ThrowIfCancellationRequested();
                    if(item.Directory || item.Indirect)continue;
                    string category=KindOfData(Path.GetFileName(item.Path),Path.GetFileName(FileName));
                    if(category=="")continue;
                    try
                    {
                        var f=CheckedFact(item.Path);
                        if(f.Folder || !seen.Add(f.TagKey))continue;
                        switch(category)
                        {
                            case "main": totals.Main+=f.Allocated; break;
                            case "index": totals.Index+=f.Allocated; break;
                            case "journal": totals.Journals+=f.Allocated; break;
                            case "backup": totals.Archives+=f.Allocated; break;
                            case "history": totals.Historical+=f.Allocated; break;
                        }
                        if(db.Long("SELECT 1 FROM entry INDEXED BY by_identity WHERE g=$0 AND k=$1 AND k<>'' AND bill>0 LIMIT 1",
                            disk.Generation,f.TagKey)!=0)totals.AlreadyCounted+=f.Allocated;
                    }
                    catch(Exception ex) when(Discovery.Recoverable(ex)){totals.Skipped++;}
                }
                if(CheckedFact(area).TagKey!=identity)throw new IOException("采样时数据目录已替换。");
            }
            catch(Exception ex) when(Discovery.Recoverable(ex))
            {
                return new ManagerFootprint{At=totals.At,Skipped=totals.Skipped+1};
            }
            return totals;
        }

        private void MeasureProtectedCopies(IndexSql db,SpaceEvidence report,HashSet<string> seen,CancellationToken token)
        {
            var disk=report.Disk;
            foreach(string id in store.UnresolvedJobIds())
            {
                token.ThrowIfCancellationRequested();
                var job=store.Job(id);
                if(job?.Items==null)continue;
                foreach(var item in job.Items.Where(x=>!string.IsNullOrEmpty(x.Stage) && Ntfs.Inside(x.Stage,disk.IndexRoot)))
                {
                    token.ThrowIfCancellationRequested();
                    if((job.Type==WorkType.Move ? job.DestinationVolume : item.SourceVolume)!=disk.Id)continue;
                    try
                    {
                        if(!Regex.IsMatch(Path.GetFileName(item.Stage),@"^\.WSM-[a-fA-F0-9]{32}\.part$") ||
                            !Ntfs.Same(Ntfs.Normalize(item.Stage),item.Stage) || !Ntfs.SafeParents(item.Stage,out _) ||
                            Ntfs.VolumeAt(item.Stage).Id!=disk.Id || CheckedFact(item.Stage).TagKey!=item.StageKey)
                        {report.PendingCopies++;continue;}
                        string holder=Path.Combine(item.Stage,"payload");
                        foreach(var row in item.Files.Where(x=>!x.Folder))
                        {
                            token.ThrowIfCancellationRequested();
                            string expected=item.Returning?row.Key:row.NewKey;
                            if(string.IsNullOrEmpty(expected))continue;
                            string file=row.Original(holder);
                            if(!Ntfs.Inside(file,holder) || !Ntfs.SafeParents(file,out _)){report.PendingCopies++;continue;}
                            var current=CheckedFact(file);
                            if(current.Folder || current.TagKey!=expected || current.Size!=row.Size){report.PendingCopies++;continue;}
                            if(!seen.Add(expected))continue;
                            if(db.Long("SELECT 1 FROM entry INDEXED BY by_identity WHERE g=$0 AND k=$1 AND k<>'' AND bill>0 LIMIT 1",
                                disk.Generation,expected)!=0)continue;
                            report.ProtectedBytes=checked(report.ProtectedBytes+current.Allocated);
                            report.ProtectedFiles++;
                        }
                    }
                    catch(Exception ex) when(Discovery.Recoverable(ex)){report.PendingCopies++;}
                }
            }
        }

        private static void CheckPackageFiles(RegisteredPackage pkg,SpaceEvidence report,HashSet<string> seen,
            Dictionary<string,long> files,CancellationToken token)
        {
            var disk=report.Disk;
            var root=pkg.Inspect(disk,disk.IndexRoot);
            var dirs=new Stack<(string Path,string Key)>();
            dirs.Push((pkg.Location,root.TagKey));
            var local=new Dictionary<string,long>(Info.CI);
            int aliases=0;
            while(dirs.Count>0)
            {
                token.ThrowIfCancellationRequested();
                var dir=dirs.Pop();
                if(!Ntfs.SafeParents(dir.Path,out _) || CheckedFact(dir.Path).TagKey!=dir.Key)
                    throw new IOException("应用包目录已变化。");
                foreach(var child in Ntfs.Enumerate(dir.Path))
                {
                    token.ThrowIfCancellationRequested();
                    if(child.Indirect){report.Skipped++;continue;}
                    try
                    {
                        var f=CheckedFact(child.Path);
                        if(f.Key.Volume!=root.Key.Volume || f.Folder!=child.Directory){report.Skipped++;continue;}
                        if(child.Directory)dirs.Push((child.Path,f.TagKey));
                        else if (local.ContainsKey(f.TagKey) || seen.Contains(f.TagKey))aliases++;
                        else local.Add(f.TagKey,f.Allocated);
                    }
                    catch(Exception ex) when(Discovery.Recoverable(ex)){report.Skipped++;}
                }
                if(CheckedFact(dir.Path).TagKey!=dir.Key)throw new IOException("应用包目录已变化。");
            }
            if(pkg.Inspect(disk,disk.IndexRoot).TagKey!=root.TagKey)throw new IOException("登记安装位置已变化。");
            foreach(var pair in local)if(seen.Add(pair.Key))files.Add(pair.Key,pair.Value);
            report.Aliases+=aliases;
            report.Locations++;
        }

        // 额外核对不会调用 Write/Update。一次只查询定长一批标识，不为每个文件运行全表查询。
        internal SpaceEvidence VerifySpace(Volume source,PackageCatalog catalog,CancellationToken token,bool shadow=true,bool checkIndex=true)
        {
            if(source?.Supported!=true || source.Generation<=0 || string.IsNullOrEmpty(source.IndexRoot))
                throw new IOException("需要在线磁盘和有效的已发布索引。");
            var report=new SpaceEvidence{Disk=source.Copy(),Start=DateTime.UtcNow.Ticks};
            var disk=report.Disk;
            var start=Ntfs.VolumeAt(disk.IndexRoot);
            if(start.Id!=disk.Id || !Ntfs.SafeParents(disk.IndexRoot,out _))throw new IOException("原卷已离线或盘符被替换。");
            report.BeforeFree=start.Free;
            var seen=new HashSet<string>(Info.CI);
            var files=new Dictionary<string,long>(Info.CI);
            catalog ??= PackageCatalog.Current(token);
            foreach(var pkg in catalog.Entries.Where(p=>p.BelongsTo(disk.IndexRoot)))
            {
                token.ThrowIfCancellationRequested();
                try { CheckPackageFiles(pkg,report,seen,files,token); }
                catch(Exception ex) when(Discovery.Recoverable(ex)){ report.Unreadable++; }
            }
            report.Unreadable+=catalog.Unavailable;
            using(var db=Read())
            using(var watch=db.CancelOn(token))
            {
                long g=Active(db,disk);
                if (db.Text("SELECT k FROM entry WHERE g=$0 AND n=1",g)!=CheckedFact(disk.IndexRoot).TagKey)
                    throw new IOException("卷根身份已变，请先按 F5 核对。");
                var keys=files.Keys.ToArray();
                const int batchSize=256;
                for(int i=0;i<keys.Length;i+=batchSize)
                {
                    token.ThrowIfCancellationRequested();
                    int count=Math.Min(batchSize,keys.Length-i);
                    var values=new object[count+1];
                    values[0]=g;
                    for(int j=0;j<count;j++) values[j+1]=keys[i+j];
                    string sql="SELECT k FROM entry INDEXED BY by_identity WHERE g=$0 AND k<>'' AND bill>0 AND k IN ("+
                        string.Join(",",Enumerable.Range(1,count).Select(n=>"$"+n))+")";
                    db.Read(sql,r=>{if(files.Remove(r.GetString(0)))report.Overlap++;},values);
                }
                report.ExtraFiles=files.Count;
                report.ExtraBytes=files.Values.Sum();
                report.Own=MeasureSelf(db,disk,seen,token);
                MeasureProtectedCopies(db,report,seen,token);
                report.Restricted=InspectRestricted(db,disk,seen,token);
                report.Issues=Issues(db,g);
                report.Dirty=(int)db.Long("SELECT count(*) FROM dirty WHERE vol=$0",disk.Id);
                report.OldGenerations=(int)db.Long("SELECT count(*) FROM scan WHERE vol=$0 AND g<>$1",disk.Id,g);
                report.Health=!checkIndex?"共用索引，已在首盘核对":db.Text("PRAGMA quick_check(1)")=="ok"?"索引快速检查通过":"索引需要进一步核对";
            }
            token.ThrowIfCancellationRequested();
            report.Shadow=shadow?ShadowEvidence.Read(disk.Id,token):"未查询卷影存储";
            token.ThrowIfCancellationRequested();
            var after=Ntfs.VolumeAt(disk.IndexRoot);
            if(after.Id!=disk.Id)throw new IOException("核对期间发生换盘。");
            using(var last=Read()) Active(last,disk);
            disk.AdoptSpace(after);
            report.AfterFree=after.Free;
            report.End=DateTime.UtcNow.Ticks;
            return report;
        }
    }
}
