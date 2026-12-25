using System;
using System.IO;
using System.Text;
using System.Linq;
using System.ComponentModel;
using System.Threading;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    internal readonly struct DiskItem
    {
        public readonly string Path;
        public readonly uint Flags;
        public readonly long Length;
        public readonly long Modified;
        public bool Directory => (Flags & 0x10) != 0;
        public bool Indirect => Ntfs.Indirect(Flags);
        public DiskItem(string path, uint flags, long length, long modified)
        {
            Path = path;
            Flags = flags;
            Length = length;
            Modified = modified;
        }
    }
    internal readonly struct FileKey : IEquatable<FileKey>
    {
        public readonly ulong Volume, Low, High;
        public FileKey(ulong volume, ulong a, ulong b)
        {
            Volume = volume;
            Low = a;
            High = b;
        }
        public bool Equals(FileKey other) => Volume == other.Volume && Low == other.Low && High == other.High;
        public override bool Equals(object other) => other is FileKey f && Equals(f);
        public override int GetHashCode() => unchecked((Volume.GetHashCode() * 397 ^ Low.GetHashCode()) * 397 ^ High.GetHashCode());
        public override string ToString() => $"{Volume:X16}-{High:X16}{Low:X16}";
    }
    internal readonly struct FileFact
    {
        public readonly FileKey Key;
        public readonly long Size, Allocated, Created, Modified, Changed;
        public readonly uint Flags, Links;
        public bool Folder => (Flags & 16) != 0;
        public string TagKey => Key + "-" + Created.ToString("X16", System.Globalization.CultureInfo.InvariantCulture);
        public FileFact(FileKey key, long length, long bytes, long created, long modified, long changed, uint flags, uint links)
        {
            Key = key;
            Size = length;
            Allocated = bytes;
            Created = created;
            Modified = modified;
            Changed = changed;
            Flags = flags;
            Links = links;
        }
    }
    /// <summary>只接受本机盘符规范路径。扫描只读属性，不跟随联接或读取云端内容。</summary>
    internal static class Ntfs
    {
        public const uint Reparse = 0x400, Offline = 0x1000, Sparse = 0x200, Compressed = 0x800, Encrypted = 0x4000;
        public const uint ReadOnly = 1, Hidden = 2, SystemAttr = 4, DirectoryFlag = 16;
        private const uint NoRecall = 0x00100000, BackUp = 0x02000000, OpenReparse = 0x00200000;
        internal const uint ReadAttributes = 0x80, ReadData = 0x80000000, ReadSecurity = 0x20000;
        internal const uint ShareRead = 1, ShareWrite = 2, ShareDelete = 4, ShareAll = 7;
        public static bool Indirect(uint f) => (f & (Reparse | Offline | 0x00040000 | 0x00400000 | 0x00100000)) != 0;
        public static bool IsDrivePath(string s) => !string.IsNullOrWhiteSpace(s) && s.Length >= 3 && ((s[0] >= 'a' && s[0] <= 'z') || (s[0] >= 'A' && s[0] <= 'Z')) && s[1] == ':' && s[2] == '\\';
        public static string Normalize(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return "";
            string p = input.Trim().Trim('"').Replace('/', '\\');
            if (!IsDrivePath(p) || p.IndexOf(':', 2) >= 0 || p.IndexOfAny(new[] { '<', '>', '"', '|', '?', '*', '\0' }) >= 0)
                return "";
            try
            {
                p = Path.GetFullPath(p);
                if (!IsDrivePath(p))
                    return "";
                p = char.ToUpperInvariant(p[0]) + p.Substring(1);
                return p.Length > 3 ? p.TrimEnd('\\') : p;
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException || e is System.Security.SecurityException) { return ""; }
        }
        public static string Root(string path) => IsDrivePath(path) ? char.ToUpperInvariant(path[0]) + ":\\" : "";
        public static bool Same(string a, string b) => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && Info.CI.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'));
        public static bool Under(string path, string parent)
        {
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(path))
                return false;
            return path.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }
        public static bool Inside(string path, string parent) => Same(path, parent) || Under(path, parent);
        public static string Extended(string normalized) => @"\\?\" + normalized;
        public static string Combine(string dir, string name) => dir.EndsWith("\\", StringComparison.Ordinal) ? dir + name : dir + "\\" + name;
        public static bool LocalDrive(string p)
        {
            string root = Root(p);
            if (root.Length == 0)
                return false;
            uint kind = GetDriveTypeW(root);
            return kind == 3 || kind == 2;
        }
        public static bool SafeParents(string file, out string reason, bool includeFile = true)
        {
            reason = "";
            if (!IsDrivePath(file) || !LocalDrive(file))
            {
                reason = "仅支持已连接的本机卷";
                return false;
            }
            if (file.Length <= 3)
                return true;
            for (int start = 3; start < file.Length;)
            {
                int end = file.IndexOf('\\', start);
                if (end < 0)
                {
                    if (!includeFile)
                        break;
                    end = file.Length;
                }
                var part = file.Substring(start, end - start);
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) || part.IndexOf(':') >= 0)
                {
                    reason = "路径包含不支持的名称";
                    return false;
                }
                uint flags = GetFileAttributesW(Extended(file.Substring(0, end)));
                if (flags == uint.MaxValue)
                {
                    int error = Marshal.GetLastWin32Error();
                    reason = Message(error);
                    return false;
                }
                if (Indirect(flags))
                {
                    reason = "跳过联接、链接或占位文件";
                    return false;
                }
                if (end != file.Length && (flags & DirectoryFlag) == 0)
                {
                    reason = "父级不是目录";
                    return false;
                }
                start = end + 1;
            }
            return true;
        }
        public static bool TryFlags(string p, out uint flags)
        {
            flags = IsDrivePath(p) ? GetFileAttributesW(Extended(p)) : uint.MaxValue;
            return flags != uint.MaxValue;
        }
        public static string Message(int error) => error switch
        {
            2 => "文件不存在",
            3 => "路径不存在",
            5 => "访问受限",
            21 => "磁盘未就绪",
            32 => "文件正被使用",
            33 => "文件已锁定",
            80 => "目标已存在",
            87 => "参数不受支持",
            112 => "磁盘空间不足",
            183 => "目标名称已存在",
            206 => "路径过长",
            995 => "操作已取消",
            _ => new Win32Exception(error).Message
        };
        public static List<Volume> Drives()
        {
            var items = new List<Volume>();
            foreach (string name in Environment.GetLogicalDrives())
            {
                try
                {
                    if (LocalDrive(name))
                        items.Add(VolumeAt(name));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is Win32Exception) { }
            }
            return items;
        }
        public static Volume VolumeAt(string path)
        {
            string root = Root(path);
            if (root.Length == 0 || !LocalDrive(root))
                throw new IOException("未找到本机磁盘。");
            var label = new StringBuilder(261);
            var fs = new StringBuilder(80);
            var guid = new StringBuilder(128);
            if (!GetVolumeInformationW(root, label, 261, out uint serial, out _, out _, fs, 80))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!GetVolumeNameForVolumeMountPointW(root, guid, 128))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!GetDiskFreeSpaceExW(root, out long available, out long total, out long free))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            long cluster = GetDiskFreeSpaceW(root, out var sectors, out var sectorSize, out _, out _) ? (long)sectors * sectorSize : 0;
            var result = new Volume
            {
                Id = guid.ToString().TrimEnd('\\') + "-" + serial.ToString("X8", System.Globalization.CultureInfo.InvariantCulture),
                Root = root,
                Online = true,
                Removable = GetDriveTypeW(root) == 2,
                Total = total,
                Free = free,
                Available = available,
                Cluster = cluster,
                Format = fs.ToString(),
                Label = Info.Clean(label.ToString()),
                LastSeen = DateTime.UtcNow.Ticks
            };
            DiskReading.Refresh(result);
            return result;
        }
        public static SafeFileHandle Open(string file, uint access = ReadAttributes, uint sharing = ShareAll)
        {
            if (!IsDrivePath(file))
                throw new IOException("仅接受已规范化的本机路径。");
            var handle = CreateFileW(Extended(file), access, sharing, IntPtr.Zero, 3, OpenReparse | BackUp | NoRecall, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error, Message(error));
            }
            return handle;
        }
        public static string FinalName(SafeFileHandle handle)
        {
            var sb = new StringBuilder(512);
            uint n = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            if (n >= sb.Capacity)
            {
                sb.Capacity = (int)n + 2;
                n = GetFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
            }
            if (n == 0 || n >= sb.Capacity)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var path = sb.ToString();
            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
        }
        public static FileFact Fact(string normalized)
        {
            using var h = Open(normalized);
            return Fact(h, normalized);
        }
        public static FileFact Fact(SafeFileHandle h, string normalized)
        {
            if (!Basic(h, 0, out var b, 40) || !Standard(h, 1, out var i, 24) || !Identity(h, 18, out var ident, 24))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (Indirect(b.Flags) || i.Pending != 0)
                throw new IOException("链接、云占位或待删除项目");
            long bytes = i.AllocationSize;
            if ((b.Flags & (Compressed | Sparse)) != 0 && (b.Flags & DirectoryFlag) == 0)
            {
                uint low = GetCompressedFileSizeW(Extended(normalized), out uint high);
                int error = Marshal.GetLastWin32Error();
                if (low == uint.MaxValue && error != 0)
                    throw new Win32Exception(error);
                bytes = ((long)high << 32) | low;
            }
            if (bytes < 0 || i.EndOfFile < 0 || (ident.Low == 0 && ident.High == 0))
                throw new IOException("文件身份或容量不可用");
            return new FileFact(new FileKey(ident.Volume, ident.Low, ident.High), i.EndOfFile, bytes, b.Created, b.Modified, b.Changed, b.Flags, i.Links);
        }
        public static string TryTag(string file)
        {
            try
            {
                return Fact(file).TagKey;
            }
            catch { return ""; }
        }
        public static IEnumerable<DiskItem> Enumerate(string directory)
        {
            if (!IsDrivePath(directory))
                throw new IOException("路径无效");
            var f = FindFirstFileExW(Extended(Combine(directory, "*")), 1, out FindData info, 0, IntPtr.Zero, 2);
            if (f == new IntPtr(-1))
            {
                int errno = Marshal.GetLastWin32Error();
                if (errno == 2)
                    yield break;
                throw new Win32Exception(errno, Message(errno));
            }
            try
            {
                do
                {
                    if (info.Name == "." || info.Name == "..")
                        continue;
                    yield return new DiskItem(Combine(directory, info.Name), info.Flags, ((long)info.SizeHigh << 32) | info.SizeLow,
                        ((long)info.WriteHigh << 32) | info.WriteLow);
                } while (FindNextFileW(f, out info));
                int error = Marshal.GetLastWin32Error();
                if (error != 18)
                    throw new Win32Exception(error, Message(error));
            }
            finally { FindClose(f); }
        }
        public static bool OtherStreams(string file)
        {
            var h = FindFirstStreamW(Extended(file), 0, out var s, 0);
            if (h == new IntPtr(-1))
            {
                int code = Marshal.GetLastWin32Error();
                if (code == 38)
                    return false;
                throw new Win32Exception(code, Message(code));
            }
            try
            {
                do
                {
                    if (!Info.CI.Equals(s.Name, "::$DATA"))
                        return true;
                } while (FindNextStreamW(h, out s));
                int code = Marshal.GetLastWin32Error();
                if (code != 38 && code != 18)
                    throw new Win32Exception(code);
                return false;
            }
            finally { FindClose(h); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FindData
        {
            public uint Flags, CreateLow, CreateHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Alternate;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StreamData
        {
            public long Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)] public string Name;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct BasicInfo
        {
            public long Created, Accessed, Modified, Changed; public uint Flags, Pad;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct StandardInfo
        {
            public long AllocationSize, EndOfFile; public uint Links; public byte Pending, IsDir; public ushort Pad;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct IdInfo
        {
            public ulong Volume, Low, High;
        }
        [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern uint GetDriveTypeW(string root);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern bool GetVolumeNameForVolumeMountPointW(string path, StringBuilder result, uint n);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern bool GetVolumeInformationW(string path, StringBuilder label, uint size, out uint serial, out uint max, out uint flags, StringBuilder fs, uint len);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern bool GetDiskFreeSpaceExW(string root, out long available, out long total, out long free);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern bool GetDiskFreeSpaceW(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint clusterCount);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern uint GetFileAttributesW(string path);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr attr, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern uint GetFinalPathNameByHandleW(SafeFileHandle f, StringBuilder result, uint n, uint flags);
        [DllImport("kernel32", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")] private static extern bool Basic(SafeFileHandle f, int type, out BasicInfo data, int length);
        [DllImport("kernel32", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")] private static extern bool Standard(SafeFileHandle f, int type, out StandardInfo data, int length);
        [DllImport("kernel32", SetLastError = true, EntryPoint = "GetFileInformationByHandleEx")] private static extern bool Identity(SafeFileHandle f, int type, out IdInfo data, int length);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern uint GetCompressedFileSizeW(string path, out uint high);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern IntPtr FindFirstFileExW(string pattern, int level, out FindData data, int search, IntPtr filter, uint options);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern bool FindNextFileW(IntPtr handle, out FindData data);
        [DllImport("kernel32", SetLastError = true)] private static extern bool FindClose(IntPtr handle);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern IntPtr FindFirstStreamW(string file, int level, out StreamData data, uint flags);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)] private static extern bool FindNextStreamW(IntPtr h, out StreamData data);
    }
}
