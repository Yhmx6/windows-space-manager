using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceManager
{
    // 首页、弹窗和核对页共用主账。关联、合集及手动预览均不能提供金额。
    internal sealed class VolumeLedger
    {
        internal readonly Volume Volume;
        internal readonly long Visible,Other;
        internal readonly long? Difference;
        internal readonly bool Consistent;
        internal VolumeLedger(Volume v)
        {
            Volume=v;
            Visible=v.Breakdown.Where(p=>Kind.OnHome(p.Kind)).Sum(p=>p.Bytes);
            Other=v.Breakdown.Where(p=>!Kind.OnHome(p.Kind)).Sum(p=>p.Bytes);
            Difference=v.Difference;
            Consistent=v.Generation>0 && checked(Visible+Other)==v.Measured && v.Breakdown.All(p=>p.Bytes>=0 && p.Files>=0);
        }
        internal static void Verify(Volume v)
        {
            if(!new VolumeLedger(v).Consistent || v.Breakdown.Sum(x=>x.Files)!=v.Files)
                throw new InvalidDataException("分类合计、其他占用与主账不一致，已保留上次结果。");
        }
    }

    // 同一时间的整卷读数才用于做减法。不拿离线记录、配额、旧汇总或缺失数据填零。
    internal sealed class UsageSplit
    {
        internal readonly long Personal, SystemFiles, Reserved, Visible, OutsideFiles, Measured;
        internal readonly int MissingReserve;
        internal long SystemTotal=>checked(SystemFiles+Reserved);
        // Reserved 已在 DiskReading.Apply 依据卷总量、剩余空间与存储保留校验过。
        // 这里只把同范围可用的数值投影到地图，绝不写进文件统计或归属表。
        internal static long? ReserveOf(Volume v)
        {
            var r=v.Capacity?.Reserved;
            if(v.Generation<=0 || v.Legacy || v.Total<=0 || !v.WholeVolumeKnown || !r.HasValue ||
                r<0 || r>v.Used || v.Capacity.StorageReserve<0 || v.Capacity.StorageReserve>r ||
                v.Capacity.FileSystemUsed.HasValue && v.Capacity.FileSystemUsed!=v.Used-r)return null;
            return r;
        }
        internal readonly long? Used, Gap, Other;
        internal readonly bool Complete, Inconsistent, Pending;
        internal static string Comparable(long? amount,long? total)
        {
            if(!amount.HasValue || total==null)return "未核实";
            long scale=total>=1L<<30?1L<<30:total>=1L<<20?1L<<20:total>=1024?1024:1;
            string suffix=scale==1L<<30?" GiB":scale==1L<<20?" MiB":scale==1024?" KiB":" B";
            double value=(double)amount.Value/scale;
            if(value>0 && value<.01)return "<0.01"+suffix;
            if(value<0 && value>-.01)return "−<0.01"+suffix;
            return value.ToString("0.##",System.Globalization.CultureInfo.InvariantCulture)+suffix;
        }
        internal UsageSplit(IEnumerable<Volume> scope)
        {
            var disks=scope.Where(x=>x!=null).GroupBy(x=>x.Id,Info.CI)
                .Select(g=>g.OrderByDescending(v=>v.Online).ThenByDescending(v=>v.Generation).First()).ToArray();
            Complete=disks.Length>0 && disks.All(v=>v.Generation>0 && !v.Legacy && v.IndexError==null);
            Pending=disks.Any(v=>v.NeedsCheck || !v.Online);
            if(disks.Length>0 && disks.All(v=>v.Online && v.WholeVolumeKnown && v.Total>0 && v.Free>=0 && v.Free<=v.Total))
                Used=disks.Sum(v=>v.Used);
            foreach(var d in disks)
            {
                var ledger=new VolumeLedger(d);
                var reserve=ReserveOf(d);
                if(!reserve.HasValue)MissingReserve++;
                long system=d.Breakdown.Where(p=>p.Kind==Kind.System).Sum(p=>p.Bytes);
                SystemFiles=checked(SystemFiles+system);
                Reserved=checked(Reserved+(reserve??0));
                Personal=checked(Personal+ledger.Visible-system);
                OutsideFiles=checked(OutsideFiles+ledger.Other);
                Measured=checked(Measured+d.Measured);
                // 分盘先判断，另一块盘的正差不能掩盖冲突。
                Inconsistent|=d.Generation>0 && (!ledger.Consistent || d.Difference<(reserve??0));
            }
            Visible=checked(Personal+SystemTotal);
            if(Complete && Used.HasValue)
            {
                if(!Inconsistent || disks.Length==1)Gap=Used-Measured-Reserved;
                if(!Inconsistent)
                {
                    Other=Used-Visible;
                    Inconsistent=Other!=OutsideFiles+Gap;
                    if(Inconsistent)Other=null;
                }
            }
        }
    }

    // 逐卷解释文件与已核实预留之外的用量。补查证据永远不是新的文件主账或移动许可。
    internal sealed class GapReview
    {
        internal readonly long? Unknown;
        internal readonly long Manager, Extra, Protected, Restricted;
        internal readonly bool Conflict;
        internal long Supplement=>checked(Extra+Protected+Restricted);

        internal GapReview(IEnumerable<Volume> volumes,IReadOnlyList<SpaceEvidence> reports=null)
        {
            var drives=volumes.GroupBy(v=>v.Id,Info.CI).Select(g=>g.OrderByDescending(d=>d.Online)
                .ThenByDescending(d=>d.Generation).First()).ToArray();
            var split=new UsageSplit(drives);
            if(!split.Complete || !split.Used.HasValue || split.Inconsistent){Conflict=split.Inconsistent;return;}
            long rest=0;
            foreach(var disk in drives)
            {
                var report=reports?.FirstOrDefault(r=>Info.CI.Equals(r.Disk.Id,disk.Id));
                if(report!=null && (disk.Generation!=report.Disk.Generation || disk.Revision!=report.Disk.Revision ||
                    disk.Used!=report.Disk.Used || disk.Measured!=report.Disk.Measured))
                { Conflict=true;return; }
                var own=(report==null?disk.Footprint:report.Own)?.Additional??0;
                var evidence=report?.Numbers??new Balance(disk.Used,disk.Measured,UsageSplit.ReserveOf(disk),0,own);
                if(evidence.Inconsistent || !evidence.Residual.HasValue){Conflict=true;return;}
                Manager=checked(Manager+own);
                Extra=checked(Extra+(report?.ExtraBytes??0));
                Protected=checked(Protected+(report?.ProtectedBytes??0));
                Restricted=checked(Restricted+(report?.Restricted.Bytes??0));
                rest=checked(rest+evidence.Residual.Value);
            }
            if(checked(rest+Manager+Supplement)!=split.Gap){Conflict=true;return;}
            Unknown=rest;
        }
    }

    // 预留空间是卷读数，不具备文件路径、实体标识或操作权限。
    internal sealed class VolumeReserve
    {
        internal readonly string VolumeId;
        internal readonly long? Storage;
        internal VolumeReserve(Volume disk){VolumeId=disk.Id;Storage=disk.Capacity?.StorageReserve;}
    }

    internal sealed class ObjectAccount
    {
        internal static bool CanUnify(StoragePart part) =>
            part!=null && part.Kind is Kind.Project or Kind.Game or Kind.App &&
            !string.IsNullOrEmpty(part.Owner) && (part.Owner.StartsWith("project:",StringComparison.Ordinal) ||
                part.Owner.StartsWith("product:",StringComparison.Ordinal) || part.Owner.StartsWith("wegame:",StringComparison.Ordinal) ||
                part.Owner.StartsWith("manual:",StringComparison.Ordinal));

        internal sealed class Piece
        {
            internal Volume Disk;
            internal StoragePart Part;
            internal bool InScope;
        }
        internal readonly List<Piece> Pieces=new List<Piece>();
        internal string Category,Owner,Name;
        internal CatalogEntry File;
        internal long Bytes,Files,CategoryBytes,UsedBytes;
        internal bool UnknownUsed,Partial;
        internal double? CategoryRatio => Ratio(Bytes,CategoryBytes);
        internal double? UsedRatio => UnknownUsed?null:Ratio(Bytes,UsedBytes);
        private static double? Ratio(long bytes,long total)=>total<=0 || bytes>total ? null : (double?)bytes/total;

        internal static ObjectAccount Read(Snapshot snap,string scope,SpaceLeaf leaf)
        {
            var specific=leaf.Source as StoragePart;
            var file=specific?.Entry;
            var owner=leaf.App?.Id ?? specific?.Owner ?? leaf.Id;
            var value=new ObjectAccount{Owner=owner,Category=leaf.Category,Name=leaf.Name,File=file};
            bool all=scope==VolumeScreen.EveryDisk;
            bool global=leaf.App!=null || CanUnify(specific);
            var from=file?.Volume ?? (string.IsNullOrEmpty(leaf.Origin)?scope:leaf.Origin);
            foreach(var disk in snap.Volumes.GroupBy(d=>d.Id,Info.CI).Select(g=>g.OrderByDescending(d=>d.Online).ThenByDescending(d=>d.Generation).First()))
            {
                bool here=all?disk.Online && disk.Total>0:Info.CI.Equals(scope,disk.Id);
                if(here)
                {
                    value.CategoryBytes=checked(value.CategoryBytes+disk.Breakdown.Where(p=>p.Kind==leaf.Category).Sum(p=>p.Bytes));
                    if(leaf.Category==Kind.System)
                        value.CategoryBytes=checked(value.CategoryBytes+(UsageSplit.ReserveOf(disk)??0));
                    value.UsedBytes=checked(value.UsedBytes+disk.Used);
                    value.UnknownUsed|=!disk.WholeVolumeKnown;
                    value.Partial|=disk.NeedsCheck || disk.Generation==0 || disk.IndexError!=null || !disk.Online;
                }
                if(leaf.Source is VolumeReserve reserve)
                {
                    if(here && Info.CI.Equals(reserve.VolumeId,disk.Id))value.Bytes=leaf.Bytes??0;
                    continue;
                }
                if(!global && !Info.CI.Equals(from,disk.Id))continue;
                if(leaf.Category==Kind.System && specific!=null)
                {
                    value.Pieces.Add(new Piece{Disk=disk,Part=specific,InScope=here});
                    if(here){value.Bytes=specific.Bytes;value.Files=specific.Files;}
                    continue;
                }
                var parts=file!=null?new[]{specific}:disk.Breakdown.Where(p=>Info.CI.Equals(p.Owner,owner) && leaf.Category==p.Kind);
                foreach(var part in parts)
                {
                    value.Pieces.Add(new Piece{Disk=disk,Part=part,InScope=here});
                    if(!here)continue;
                    value.Bytes=checked(value.Bytes+part.Bytes);
                    value.Files=checked(value.Files+part.Files);
                }
            }
            if(value.Pieces.Count==0 && leaf.Source is not VolumeReserve)
            {
                value.Partial=true;
                value.Bytes=leaf.Bytes??0;
            }
            return value;
        }
    }
}
