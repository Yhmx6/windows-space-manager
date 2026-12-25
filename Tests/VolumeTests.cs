using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(SafeFileHandle file, uint code, IntPtr input, uint inSize, IntPtr output, uint outSize, out uint written, IntPtr overlapped);
        private static void VolumeTests()
        {
            var v = Ntfs.VolumeAt(Root);
            Case("T14b • 手动主程序关联拒绝同名替换", () =>
            {
                string area = Dir("手动主程序"), file = Blob(area, "QATool.exe", 5120);
                var pref = new Preference { Id = "a", ProcessLink = FolderAnchor.Capture(file) };
                var app = new Installed { Id = "a", Name = "测试应用" };
                using var db = new Store(Dir("主程序数据库"));
                db.SavePreference(pref);
                var resolver = new AppResolver(new[] { app }, db.Preferences());
                var fact = new ProcessFact(1001, 1, file, "");
                Eq(resolver.Resolve(fact), "a");
                File.Move(file, file + ".old");
                Blob(area, "QATool.exe", 5120);
                Eq(resolver.Resolve(fact), null);
            });
            Case("T07a • 云占位与重解析标记不进入读内容路径", () =>
            {
                foreach (uint flag in new uint[] { 0x400, 0x1000, 0x40000, 0x400000, 0x100000 })
                    Require(Ntfs.Indirect(flag));
                Require(!Ntfs.Indirect(32));
                Require(!Ntfs.Indirect(0x10));
            });
            Case("T08b • 当前测试账户无权枚举样本目录", () =>
            {
                string folder = Dir("访问边界");
                var path = Blob(folder, "保留内容.txt", 4096);
                var denied = Directory.GetAccessControl(folder, AccessControlSections.Access);
                var sid = WindowsIdentity.GetCurrent().User;
                var rule = new FileSystemAccessRule(sid, FileSystemRights.ListDirectory, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Deny);
                denied.AddAccessRule(rule);
                try
                {
                    Directory.SetAccessControl(folder, denied);
                    var snap = Scanner.Measure(new Snapshot { Volumes = { v }, Apps = { Fixture("不可访问", folder, v) } }, false, default);
                    var r = snap.Apps[0].Roots[0];
                    Require(!r.Bytes.HasValue && r.Skip > 0, "未核实不能变成零");
                    Require(snap.Volumes[0].Skipped >= 1);
                }
                finally
                {
                    var current = Directory.GetAccessControl(folder, AccessControlSections.Access);
                    current.RemoveAccessRuleSpecific(rule);
                    Directory.SetAccessControl(folder, current);
                }
                Require(Directory.GetFiles(folder).Length == 1, "恢复样本目录枚举权限");
                Eq(new FileInfo(path).Length, 4096L);
            });
            Case("T09b • 相同盘符换卷与离线历史", () =>
            {
                var nominal = v.Copy();
                var snap = new Snapshot { Volumes = { nominal }, Apps = { Fixture("仅历史", Root, nominal) } };
                var root = snap.Apps[0].Roots[0];
                root.Bytes = 8352;
                root.Scanned = DateTime.UtcNow.Ticks;
                var replacement = v.Copy();
                replacement.Id = "another";
                snap.RefreshOnline(new[] { replacement });
                Require(!nominal.Online && root.Historical);
                Eq(snap.Apps[0].SizeOn(), null);
                Eq(snap.Apps[0].SizeOn(nominal.Id, true), 8352L);
                var remapped = v.Copy();
                remapped.Root = "Z:\\";
                snap.RefreshOnline(new[] { remapped });
                Require(nominal.Online && root.Historical);
                var anchor = FolderAnchor.Capture(Root);
                Eq(anchor.Mapped(new[] { replacement }), null);
                Eq(anchor.Mapped(new[] { remapped }), remapped.Root + Root.Substring(3));
                remapped.Removable = true;
                Require(remapped.Supported && !remapped.CanChange);
            });
            Case("T12a • 稀疏文件分配量", () =>
            {
                var path = Path.Combine(Dir("稀疏样本"), "sparse.bin");
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    if (!DeviceIoControl(stream.SafeFileHandle, 0x900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    stream.SetLength(8 * 1024 * 1024);
                    stream.WriteByte(0x3f);
                    stream.Flush(true);
                }
                var meta = Ntfs.Fact(path);
                Require((meta.Flags & Ntfs.Sparse) != 0 && meta.Allocated < meta.Size && meta.Size == 8388608);
                var s = Scanner.Measure(new Snapshot { Volumes = { v }, Apps = { Fixture("稀疏", Path.GetDirectoryName(path), v) } }, false, default);
                Eq(s.Apps.First().SizeOn(), meta.Allocated);
                Eq(s.Apps.First().Roots[0].Logical, 8388608L);
                Console.WriteLine("sparse logical=" + meta.Size + " allocated=" + meta.Allocated);
                using var db = new Store(Dir("sparse-db"));
                var transfer = new Transfers(db, new FilePolicy(new Snapshot(), db.DirectoryPath), new NoBin());
                Eq(transfer.Prepare(new[] { path }, WorkType.Recycle, "", Conflict.Skip, default).JobCount, 0);
            });
            Case("T12b • NTFS 压缩样本", () =>
            {
                string path = Path.Combine(Dir("压缩样本"), "text.txt");
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    IntPtr format = Marshal.AllocHGlobal(2);
                    try
                    {
                        Marshal.WriteInt16(format, 1);
                        if (!DeviceIoControl(stream.SafeFileHandle, 0x9C040, format, 2, IntPtr.Zero, 0, out _, IntPtr.Zero))
                            throw new Win32Exception(Marshal.GetLastWin32Error());
                        var buffer = Enumerable.Repeat((byte)'A', 131072).ToArray();
                        for (int i = 0; i < 12; i++)
                            stream.Write(buffer, 0, buffer.Length);
                        stream.Flush(true);
                    }
                    finally { Marshal.FreeHGlobal(format); }
                }
                var f = Ntfs.Fact(path);
                Console.WriteLine("compressed logical=" + f.Size + " allocated=" + f.Allocated);
                Require((f.Flags & Ntfs.Compressed) != 0 && f.Size == 1572864 && f.Allocated < f.Size);
                var s = Scanner.Measure(new Snapshot { Volumes = { v }, Apps = { Fixture("压缩", Path.GetDirectoryName(path), v) } }, false, default);
                Eq(s.Apps[0].SizeOn(), f.Allocated);
            });
            Case("T14a • 手动便携关联、重启重扫、撤销和改名标签", () =>
            {
                var appFolder = Dir("便携演示");
                var related = Dir("关联资料");
                var appFile = Blob(appFolder, "示例程序.exe", 8192);
                var extra = Blob(related, "资料.dat", 16384);
                string where = Dir("手动归属");
                var p = new Preference { Id = "portable:" + Info.Id(appFile), ManualName = "测试便携", Portable = true, ManualExe = appFile, Keep = true, Tags = "常用、待查", Folders = { appFolder, related } };
                using (var db = new Store(where))
                {
                    db.SavePreference(p);
                    db.Tag(Ntfs.Fact(extra).TagKey, extra, "样本");
                    var snap = Discovery.Discover(new Snapshot(), db.Preferences(), default,manualOnly:true);
                    snap.Apps.RemoveAll(a => a.Id != p.Id);
                    var measure = Scanner.Measure(snap, false, default);
                    Eq(measure.Apps[0].SizeOn(), 24576L);
                    db.SaveSnapshot(measure);
                }
                var renamed = Path.Combine(related, "新名称.dat");
                File.Move(extra, renamed);
                using (var db = new Store(where))
                {
                    var prefs = db.Preferences();
                    Require(prefs[p.Id].Keep && prefs[p.Id].TagList.Count() == 2);
                    Eq(db.FileTags()[Ntfs.Fact(renamed).TagKey], "样本");
                    db.ObserveTagLocations(new[] { new FileLabel { Entity = Ntfs.Fact(renamed).TagKey, Path = renamed, Tag = "样本" } });
                    Eq(db.TaggedFiles().Single().Path, renamed);
                    Directory.Move(related, related + "-old");
                    Directory.CreateDirectory(related);
                    Blob(related, "同名异物", 32768);
                    var changed = Discovery.Discover(db.ReadSnapshot(), prefs, default,manualOnly:true);
                    changed.Apps.RemoveAll(a => a.Id != p.Id);
                    var result = Scanner.Measure(changed, false, default).Apps[0];
                    Require(result.Roots.Single(r => r.Path == related).RequiresReview);
                    Eq(result.SizeOn(), 8192L);
                    Directory.Move(related, related + "-replacement");
                    Directory.Move(related + "-old", related);
                    p.Folders.Remove(related);
                    db.SavePreference(p);
                    var snap = Discovery.Discover(db.ReadSnapshot(), db.Preferences(), default,manualOnly:true);
                    snap.Apps.RemoveAll(a => a.Id != p.Id);
                    var measure = Scanner.Measure(snap, false, default);
                    Eq(measure.Apps[0].SizeOn(), 8192L);
                    Require(File.Exists(renamed));
                }
            });
            Case("T31c • 超过 260 字符路径的只读计量与回收拒绝", () =>
            {
                var folder = Dir("长路径");
                var deep = folder;
                for (int i = 0; i < 9; i++)
                    deep = Path.Combine(deep, "long-directory-000" + i);
                Directory.CreateDirectory(Ntfs.Extended(deep));
                string file = deep + "\\long.dat";
                File.WriteAllBytes(Ntfs.Extended(file), new byte[8192]);
                Require(file.Length > 260);
                var s = Scanner.Measure(new Snapshot { Volumes = { v }, Apps = { Fixture("长名称", folder, v) } }, false, default);
                Eq(s.Apps[0].SizeOn(), 8192L);
                using var db = new Store(Dir("long-db"));
                var op = new Transfers(db, new FilePolicy(new Snapshot(), db.DirectoryPath), new NoBin());
                Require(op.Prepare(new[] { folder }, WorkType.Recycle, "", Conflict.Skip, default).JobCount == 0);
            });
        }

        private static void JunctionTest()
        {
            Case("T07b • NTFS 目录联接环、经别名处理被拒绝", () =>
            {
                string path = Environment.GetEnvironmentVariable("WSM_QA_JUNCTION");
                Require(Ntfs.IsDrivePath(path) && path.StartsWith(Environment.CurrentDirectory + "\\junction-", StringComparison.OrdinalIgnoreCase));
                var d = Ntfs.VolumeAt(path);
                var link = Path.Combine(path, "loopback");
                Require(!Ntfs.SafeParents(link, out _));
                var count = Scanner.Measure(new Snapshot { Volumes = { d }, Apps = { Fixture("联接", path, d) } }, false, new CancellationTokenSource(3000).Token);
                Eq(count.Volumes[0].Files, 1L);
                Require(count.Volumes[0].Skipped > 0);
                using var db = new Store(Dir("links-db"));
                var op = new Transfers(db, new FilePolicy(new Snapshot(), db.DirectoryPath), new NoBin());
                var p = op.Prepare(new[] { link, Path.Combine(link, "only.bin") }, WorkType.Recycle, "", Conflict.Skip, default);
                Eq(p.JobCount, 0);
            });
            Case("A12g • 配置文件下的嵌套目录联接绝不进入缓存清单", () =>
            {
                string area=Environment.GetEnvironmentVariable("WSM_QA_JUNCTION");
                Require(Ntfs.IsDrivePath(area) && area.StartsWith(Environment.CurrentDirectory+"\\junction-", StringComparison.OrdinalIgnoreCase));
                string userData=Path.Combine(area,"User Data");
                string folder=Path.Combine(userData,@"Default\Cache\Cache_Data");
                Require(!Ntfs.SafeParents(folder,out _));
                var browser=new BrowserCache(BrowserCache.Chrome,userData,()=>159,()=>false);
                var book=new CacheBook(Dir("链接预检"),false);
                book.AddFixture(browser);
                using var db=new Store(Dir("链接状态"));
                var recycler=new NoBin();
                var worker=new Transfers(db,new FilePolicy(new Snapshot(),db.DirectoryPath,book),recycler);
                var check=CleanupCheck.Run(book,worker,default);
                Eq(check.Groups.Count,0);Require(check.Notices.Any());
                Eq(check.Total,0L);Eq(db.Jobs().Count,0);Eq(recycler.Calls,0);
            });
        }
    }
}
