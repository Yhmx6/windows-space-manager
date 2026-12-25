using System;
using System.Threading;
using System.Linq;
using System.IO;
using System.Collections.Generic;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static Installed Fixture(string name, string path, Volume disk) => new Installed
        {
            Id = Info.Id(name),
            Name = name,
            Source = "测试",
            Roots = { new RootInfo { Path = path, VolId = disk.Id } }
        };
        private static void BaseTests()
        {
            var drive = Ntfs.VolumeAt(Root);
            string root = Dir("硬链接"), more = Dir("另一应用"), nested = Dir(@"硬链接\内层");
            var file = Blob(root, "原始文件.dat");
            Case("T01 • 普通用户 NTFS、Win32 元数据与卷身份", () =>
            {
                Require(drive.Supported && drive.Total > drive.Free);
                Require(Ntfs.SafeParents(file, out var why), why);
                var f = Ntfs.Fact(file);
                Eq(f.Size, 65536L);
                Require(f.Allocated >= 65536 && f.Created > 0);
                using var h = Ntfs.Open(file);
                Require(Ntfs.Same(file, Ntfs.FinalName(h)));
                Require(!Ntfs.OtherStreams(file));
                Eq(Ntfs.Enumerate(root).Count(), 2);
                Console.WriteLine("volumes=" + Ntfs.Drives().Count + " allocated=" + f.Allocated);
            });
            var snap = new Snapshot { Volumes = { drive }, Apps = { Fixture("图像工具", root, drive) } };
            Case("T06a • 同一文件的三条路径", () =>
            {
                Require(CreateHardLinkW(Path.Combine(root, "别名 1.bin"), file, IntPtr.Zero));
                Require(CreateHardLinkW(Path.Combine(root, "别名 2.bin"), file, IntPtr.Zero));
                var one = Scanner.Measure(snap, false, CancellationToken.None);
                Eq(one.Apps[0].SizeOn(), (long?)65536, "大小");
                Eq(one.Volumes[0].Files, 1L, "文件");
                Eq(one.Apps[0].Roots[0].LinkCount, 2L);
                Eq(one.Volumes[0].Shared, 0L);
            });
            Case("T06b • 跨应用硬链接进入共享项", () =>
            {
                Require(CreateHardLinkW(Path.Combine(more, "跨应用.bin"), file, IntPtr.Zero));
                snap.Apps.Add(Fixture("另一应用", more, drive));
                var r = Scanner.Measure(snap, false, CancellationToken.None);
                Eq(r.Apps[0].SizeOn(), (long?)0L);
                Eq(r.Apps[1].SizeOn(), (long?)0L);
                Eq(r.Volumes[0].Shared, 65536L);
                Eq(r.Volumes[0].Files, 1L);
            });
            Case("T06c • 父子路径只归入最具体的根", () =>
            {
                Blob(nested, "新文件.dat", 32768);
                snap.Apps.Add(Fixture("内层", nested, drive));
                var r = Scanner.Measure(snap, false, CancellationToken.None);
                Eq(r.Apps[0].SizeOn(), (long?)0L);
                Eq(r.Apps[2].SizeOn(), (long?)32768L);
                Eq(r.Volumes[0].Measured, 98304L);
            });
            Case("T05 • 跨三盘 8+12+20 GiB", () =>
            {
                var a = new Installed { Id = "a", Name = "剪辑" };
                string[] ids = { "C", "D", "E" };
                int i = 0;
                foreach (int n in new[] { 8, 12, 20 })
                    a.Roots.Add(new RootInfo { VolId = ids[i++], Bytes = n * 1073741824L });
                Eq(a.SizeOn(), (long?)(40 * 1073741824L));
                Eq(a.SizeOn("D"), (long?)(12 * 1073741824L));
                a.Roots[2].Historical = true;
                Eq(a.SizeOn(), (long?)(20 * 1073741824L));
                Eq(a.SizeOn("E", true), (long?)(20 * 1073741824L));
            });
            Case("T08 • 路径缺失时保留未知", () =>
            {
                var miss = snap.Copy();
                miss.Apps.Add(Fixture("已登记但无路径", Path.Combine(root, "missing"), drive));
                var r = Scanner.Measure(miss, false, CancellationToken.None);
                var item = r.Apps.Last();
                Require(!item.SizeOn().HasValue && item.Roots[0].Status != "待扫描");
                Require(!Ntfs.IsDrivePath(@"\\test\something") && Ntfs.Normalize("D:\\a:x") == "");
            });
            Case("T04b • 损坏快照回退，保留历史并备份", () =>
            {
                string path = Dir("两轮快照");
                string copy = Dir("数据库备份");
                string backup = Path.Combine(copy, "space.db");
                using (var db = new Store(path))
                {
                    var first = Scanner.Measure(snap, false, default);
                    db.SaveSnapshot(first);
                    var second = first.Copy();
                    second.Saved = first.Saved + 100;
                    db.SaveSnapshot(second);
                    Eq(db.ReadSnapshot().Saved, second.Saved);
                    db.Set("snapshot", "{broken");
                    var recovered = db.ReadSnapshot();
                    Eq(recovered.Saved, first.Saved);
                    Require(recovered.Warnings.Count > 0);
                    db.SaveSnapshot(second);
                    db.Set("snapshot", "{broken");
                    Eq(db.ReadSnapshot().Saved, first.Saved);
                    db.SaveSnapshot(first);
                    db.SetRecordingState(true, false);
                    db.SavePreference(new Preference { Id = "ref", Tags = "备份标签" });
                    db.BackupTo(backup);
                    Require(db.Flag("tracking"));
                    try
                    {
                        db.BackupTo(backup);
                        throw new Exception("不得覆盖已有备份");
                    }
                    catch (IOException) { }
                }
                using var alternate = new Store(copy);
                Require(!alternate.Flag("tracking"));
                Eq(alternate.Preferences()["ref"].Tags, "备份标签");
                Eq(alternate.ReadSnapshot().Apps.Count, snap.Apps.Count);
                Eq(alternate.Integrity(), "ok");
            });
            Case("T03/T04/T09 • SQLite 原子提交、取消和重开", () =>
            {
                string where = Dir("数据库");
                var now = Scanner.Measure(snap, false, CancellationToken.None);
                using (var db = new Store(where))
                {
                    Console.WriteLine("SQLite " + db.SQLiteVersion);
                    Eq(db.Flag("tracking"), false);
                    db.SaveSnapshot(now);
                    db.SavePreference(new Preference { Id = now.Apps.First().Id, Tags = "已确认;开发，开发", Keep = true });
                    var abort = new CancellationToken(true);
                    try
                    {
                        db.SaveSnapshot(new Snapshot(), abort);
                        throw new Exception("取消未生效");
                    }
                    catch (OperationCanceledException) { }
                    try
                    {
                        Scanner.Measure(snap, false, abort);
                        throw new Exception("扫描应已取消");
                    }
                    catch (OperationCanceledException) { }
                }
                using (var db = new Store(where))
                {
                    Eq(db.ReadSnapshot().Apps.Count, 3);
                    Eq(db.ReadSnapshot().Volumes.Single().Shared, 65536L);
                    Eq(db.Preferences().Values.Single().Tags, "已确认，开发");
                    Eq(db.Integrity(), "ok");
                }
            });
        }
    }
}
