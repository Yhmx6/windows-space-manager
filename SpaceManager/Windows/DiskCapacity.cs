using System;
using System.Runtime.InteropServices;

namespace SpaceManager
{
    // 保留量属于整卷已用。只有卷读数能相互校验时才采用保留量解释差额。
    public sealed class DiskCapacity
    {
        public long CallerTotal { get; set; }
        public long? Reserved { get; set; }
        public long? StorageReserve { get; set; }
        public long? FileSystemUsed { get; set; }
        public bool CallerOnly { get; set; }
        public bool Native { get; set; }
        public string Note { get; set; } = "";
        internal DiskCapacity Copy() => (DiskCapacity)MemberwiseClone();
    }

    internal static class DiskReading
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct Units
        {
            public ulong Total, Free, PoolUnavailable, CallerTotal, Available, CallerPoolUnavailable;
            public ulong Used, Reserved, StorageReserve, AvailableCommitted, PoolAvailable;
            public uint SectorsPerUnit, BytesPerSector;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetDiskSpaceInformationW(string rootPath, out Units info);

        internal static void Refresh(Volume v)
        {
            try
            {
                int hr = GetDiskSpaceInformationW(v.Root, out var units);
                if (hr == 0 && Apply(v, units)) return;
                Fallback(v, hr == 0 ? "扩展读数无效" : "扩展读数不可用（0x" + hr.ToString("X8") + "）");
            }
            catch (EntryPointNotFoundException) { Fallback(v, "系统未提供扩展接口"); }
            catch (DllNotFoundException) { Fallback(v, "系统未提供扩展接口"); }
        }

        internal static void Fallback(Volume v, string reason)
        {
            // GetDiskFreeSpaceExW 的总量可能已按配额限制。调用方可用与卷空闲不能交叉相减。
            v.Capacity = new DiskCapacity
            {
                CallerTotal = v.Total, CallerOnly = true,
                Note = reason + "。总量仅反映当前账户，整卷已用量及保留量未核实。"
            };
        }

        internal static bool Apply(Volume v, Units s)
        {
            try
            {
                long cluster = checked((long)s.SectorsPerUnit * s.BytesPerSector);
                if (cluster < 512 || cluster > 2097152 || (cluster & (cluster - 1)) != 0 ||
                    s.Total == 0 || s.Free > s.Total || s.Available > s.CallerTotal || s.CallerTotal > s.Total ||
                    s.Available > s.Free) return false;
                long Bytes(ulong count) => checked((long)count * cluster);
                long total = Bytes(s.Total), free = Bytes(s.Free), available = Bytes(s.Available);
                var evidence = new DiskCapacity { Native = true, CallerTotal = Bytes(s.CallerTotal) };
                if (s.Reserved <= s.Total - s.Free && s.Used == s.Total - s.Free - s.Reserved &&
                    s.StorageReserve <= s.Reserved && s.PoolUnavailable == 0)
                {
                    evidence.Reserved = Bytes(s.Reserved);
                    evidence.StorageReserve = Bytes(s.StorageReserve);
                    evidence.FileSystemUsed = Bytes(s.Used);
                }
                else evidence.Note = "系统分项与卷总量未能互相核验，暂不扣减保留量。";
                v.Total = total;
                v.Free = free;
                v.Available = available;
                v.Cluster = cluster;
                v.Capacity = evidence;
                return true;
            }
            catch (OverflowException) { return false; }
        }
    }
}
