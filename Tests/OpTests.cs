using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private class NoBin : IRecycler
        {
            public int Calls;
            public bool Refuse;
            public bool CanUse(Volume v, long n, out string why)
            {
                why = Refuse ? "回收站已关闭" : "";
                return !Refuse;
            }
            public BinResult Move(string p, Func<bool> test)
            {
                Calls++;
                return BinResult.Fail("模拟回收失败");
            }
        }
        private sealed class OwnBin : IRecycler
        {
            private readonly SystemBin real = new SystemBin();
            private readonly List<(string path, SystemBin.IItem obj)> pending = new List<(string, SystemBin.IItem)>();
            public bool CanUse(Volume v, long n, out string why) => real.CanUse(v, n, out why);
            public BinResult Move(string path, Func<bool> fresh)
            {
                if (!Ntfs.Under(path, Root) || !Path.GetFileName(path).StartsWith("WSM-QA-", StringComparison.Ordinal))
                    throw new Exception("测试保护阻止非样本文件进入回收站");
                return real.Perform(path, fresh, x => pending.Add((path, x)));
            }
            public void Restore()
            {
                foreach (var entry in pending)
                    Require(BringBack(entry.obj, Path.GetDirectoryName(entry.path), Path.GetFileName(entry.path)), "专有样本未能恢复");
                pending.Clear();
            }
        }
        private static WorkPlan Preview(Transfers op, string from, WorkType type = WorkType.Recycle, string to = "", Conflict conflict = Conflict.Skip)
        {
            var j = op.Prepare(new[] { from }, type, to, conflict, default);
            if (j.JobCount == 0)
                throw new Exception("预览拒绝 " + j.Items.First().Note);
            return j;
        }
        private static void OpTests(bool two)
        {
            var cache = new CacheBook(Dir("cache-root"), false);
            using var db = new Store(Dir("操作记录"));
            var policy = new FilePolicy(new Snapshot(), db.DirectoryPath, cache);
            var disabled = new NoBin { Refuse = true };
            var fake = new NoBin();
            var real = new OwnBin();
            var original = Dir("自建资料");
            var file = Blob(original, "WSM-QA-资料.txt", 97531);
            var proc = new Transfers(db, policy, fake);
            Case("T28b • 目标卷簇大小影响预留量", () =>
            {
                var all = Enumerable.Range(0, 100).Select(_ => new ManifestFile { Size = 2048 }).ToList();
                Eq(Transfers.Projection(all, 4096), 101L * 4096 + 102400);
                Eq(Transfers.Projection(all, 65536), 101L * 65536 + 102400);
                Require(Ntfs.VolumeAt(Root).Cluster > 0);
            });
            Case("T31a • 拒绝系统根、硬链接及伪缓存", () =>
            {
                var linkFile = Blob(original, "多引用.jpg");
                Require(CreateHardLinkW(Path.Combine(original, "多引用2.jpg"), linkFile, IntPtr.Zero));
                var job = proc.Prepare(new[] { linkFile, Discovery.Windows, Discovery.ProgramFiles, db.DirectoryPath, Ntfs.Root(file) }, WorkType.Recycle, "", Conflict.Skip, default);
                Require(job.Skips == 5 && job.JobCount == 0);
                Require(!cache.Candidate(file, out _));
                var changed = Preview(proc, file);
                changed.Items[0].Source = linkFile;
                try
                {
                    proc.Execute(changed, default);
                    throw new Exception("未拒绝篡改后的预览");
                }
                catch (InvalidOperationException) { }
                var locked = Blob(original, "锁定.bin");
                using var held = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Require(proc.Prepare(new[] { locked }, WorkType.Recycle, "", Conflict.Skip, default).JobCount == 0);
            });
            Case("T33b • 回收站被禁用，保护副本失败时保留源", () =>
            {
                var no = new Transfers(db, policy, disabled);
                var j = no.Prepare(new[] { file }, WorkType.Recycle, "", Conflict.Skip, default);
                Require(j.JobCount == 0 && disabled.Calls == 0);
                var job = Preview(proc, file);
                var result = proc.Execute(job, default);
                Console.WriteLine(result.Note + " state=" + result.Items[0].StateText + " staged=" + (result.Items[0].Stage != ""));
                Require(fake.Calls > 0 && !result.Items[0].Recycled && File.Exists(file));
                Require(result.Items[0].Stage == "", "临时副本遗留");
                try
                {
                    proc.Execute(db.Job(job.Id), default);
                    throw new Exception("任务记录不得直接运行");
                }
                catch (InvalidOperationException) { }
            });
            Case("T29a • 预览后更换同名源", () =>
            {
                string path = Blob(original, "变化.dat");
                var job = Preview(proc, path);
                int calls = fake.Calls;
                File.Move(path, path + ".renamed");
                Blob(original, "变化.dat", 500);
                proc.Execute(job, default);
                Require(fake.Calls == calls && File.Exists(path) && new FileInfo(path).Length == 500 && File.Exists(path + ".renamed"));
            });
            Case("T32b • 独立资料夹回收、恢复和保护副本清理", () =>
            {
                var folder = Dir(@"自建资料\WSM-QA-回收文件夹");
                Directory.CreateDirectory(Path.Combine(folder, "空目录"));
                var path = Blob(folder, "内容.bin", 5000);
                var realOps = new Transfers(db, policy, real);
                var job = Preview(realOps, folder);
                try
                {
                    realOps.Execute(job, default);
                    Console.WriteLine(job.Note + " item=" + job.Items.Single().Note);
                    Require(job.Sent == 5000 && !Directory.Exists(folder) && job.Items.Single().Stage == "", "目录回收验证失败");
                }
                finally { real.Restore(); }
                Require(File.Exists(path) && Directory.Exists(Path.Combine(folder, "空目录")));
            });
            Case("T34a • NuGet 缓存允许清单、格式和时间限制", () =>
            {
                Directory.CreateDirectory(cache.Root);
                string approved = Path.Combine(cache.Root, "list_sample.dat");
                string other = Path.Combine(cache.Root, "list_other.dat");
                string recent = Path.Combine(cache.Root, "list_new.dat");
                string data = Path.Combine(cache.Root, "user.db");
                foreach (var path in new[] { approved, other, recent, data })
                {
                    File.WriteAllText(path, path == other ? "unverified" : "{\"versions\":[\"1.0\"]}");
                    if (path != recent)
                        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-3));
                }
                var list = cache.Find(default, out var info);
                Console.WriteLine(info);
                Eq(list.Count, 1);
                Eq(list[0], approved);
                var plan = Preview(proc, approved, WorkType.Cache);
                int calls = fake.Calls;
                File.WriteAllText(approved, "replaced");
                proc.Execute(plan, default);
                Eq(fake.Calls, calls);
                Require(File.Exists(approved));
            });
            Case("T31b • 附加数据流与只读文件", () =>
            {
                string ads = Blob(original, "有额外数据.txt");
                using (var h = NtfsForTests.OpenWrite(ads + ":Meta"))
                {
                }
                Require(Ntfs.OtherStreams(ads));
                var read = Blob(original, "只读.dat");
                File.SetAttributes(read, FileAttributes.ReadOnly);
                try
                {
                    var plan = proc.Prepare(new[] { read, ads }, WorkType.Recycle, "", Conflict.Skip, default);
                    Eq(plan.Skips, 2);
                }
                finally { File.SetAttributes(read, FileAttributes.Normal); }
            });
            if (!two)
                return;
            var destination = Ntfs.VolumeAt(SecondaryRoot);
            if (destination == null)
                throw new Exception("仅在专用第二固定 NTFS 盘上运行此测试");
            string target = Path.Combine(destination.Root, "WSM-QA-" + RunId);
            if (Directory.Exists(target) || File.Exists(target))
                throw new IOException();
            Directory.CreateDirectory(target);
            var targetKey = Ntfs.Fact(target).TagKey;
            try
            {
                Case("T26 • 双卷文件和文件夹、摘要、时间与标签", () =>
                {
                    var folder = Dir(@"移动\WSM-QA-旅行照片");
                    Directory.CreateDirectory(Path.Combine(folder, "空目录"));
                    var sub = Directory.CreateDirectory(Path.Combine(folder, "一 二")).FullName;
                    var sample = Blob(sub, "杭州 001.jpg", 134555);
                    var before = File.ReadAllBytes(sample);
                    var mod = File.GetLastWriteTimeUtc(sample);
                    db.Tag(Ntfs.Fact(sample).TagKey, sample, "杭州");
                    db.SavePreference(new Preference { Id = "fixture-owner", Folders = { folder }, Tags = "样本归属" });
                    var engine = new Transfers(db, policy, real);
                    var plan = engine.Prepare(new[] { folder, file }, WorkType.Move, target, Conflict.Skip, default);
                    foreach (var x in plan.Items)
                        if (!x.Included)
                            Console.WriteLine("skip " + x.Note);
                    Eq(plan.JobCount, 2);
                    try
                    {
                        engine.Execute(plan, default);
                        Console.WriteLine(plan.State + " " + plan.Note + " " + string.Join(" / ", plan.Items.Select(i => i.Note)));
                        var expected = Path.Combine(target, "WSM-QA-旅行照片", "一 二", "杭州 001.jpg");
                        Require(File.Exists(expected) && File.ReadAllBytes(expected).SequenceEqual(before));
                        Require(Directory.Exists(Path.Combine(target, "WSM-QA-旅行照片", "空目录")));
                        Require(!Directory.Exists(folder) && !File.Exists(file));
                        Eq(File.GetLastWriteTimeUtc(expected), mod);
                        Require(db.FileTags().TryGetValue(Ntfs.Fact(expected).TagKey, out var tag) && tag == "杭州");
                        Eq(db.Preferences()["fixture-owner"].Folders[0], Path.Combine(target, "WSM-QA-旅行照片"));
                        Require(plan.Items.All(i => i.Recycled && i.Stage == ""));
                        Eq(db.Job(plan.Id).State, "已完成");
                    }
                    finally { real.Restore(); }
                    Require(File.Exists(sample) && File.Exists(file));
                });
                Case("T27 • 跳过重名、保留两份、提交瞬间重名", () =>
                {
                    var path = Blob(original, "同名.txt", 5120);
                    var existing = Blob(target, "同名.txt", 116);
                    var skipped = proc.Prepare(new[] { path }, WorkType.Move, target, Conflict.Skip, default);
                    Eq(skipped.Skips, 1);
                    var plan = Preview(proc, path, WorkType.Move, target, Conflict.Both);
                    Require(plan.Items[0].Target != existing);
                    int before = fake.Calls;
                    var worker = new Transfers(db, policy, fake) { Checkpoint = (state, p) => { if (state == "before-rename") File.WriteAllText(p.Target, "reserved"); } };
                    worker.Execute(plan, default);
                    Require(fake.Calls == before && File.Exists(path) && File.ReadAllText(plan.Items[0].Target) == "reserved" && new FileInfo(existing).Length == 116);
                });
                Case("T28 • 中断、空间不足和取消", () =>
                {
                    foreach (var fail in new[] { "掉盘", "写满", "取消" })
                    {
                        string p = Blob(original, fail + ".dat", 262144);
                        var cancel = new CancellationTokenSource();
                        var worker = new Transfers(db, policy, fake)
                        {
                            Checkpoint = (point, item) =>
                        {
                            if (point == "after-copy")
                            {
                                if (fail == "取消")
                                    cancel.Cancel();
                                else
                                    throw new IOException(fail);
                            }
                        }
                        };
                        var plan = Preview(worker, p, WorkType.Move, target);
                        int before = fake.Calls;
                        worker.Execute(plan, cancel.Token);
                        Require(File.Exists(p) && !File.Exists(plan.Items[0].Target) && fake.Calls == before && !plan.Items[0].Recycled);
                        var fresh = worker.ReviewRetry(db.Job(plan.Id), default);
                        Require(fresh.Id != plan.Id && fresh.JobCount == 1);
                    }
                });
                Case("T29b • 修改源和目标，未通过整批验证不清源", () =>
                {
                    foreach (var fail in new[] { "after-copy", "after-rename", "before-recycle" })
                    {
                        string a = Blob(original, fail + "A.dat"), b = Blob(original, fail + "B.dat");
                        var worker = new Transfers(db, policy, fake)
                        {
                            Checkpoint = (point, p) =>
                            {
                                if (point == fail && ((fail == "before-recycle" && p.Source == a) || (fail != "before-recycle" && p.Source == b)))
                                    File.AppendAllText(fail == "after-rename" ? p.Target : p.Source, "change");
                            }
                        };
                        var plan = worker.Prepare(new[] { a, b }, WorkType.Move, target, Conflict.Skip, default);
                        Eq(plan.JobCount, 2);
                        int before = fake.Calls;
                        worker.Execute(plan, default);
                        Require(File.Exists(a) && File.Exists(b) && fake.Calls == before, fail + " 执行了错误清源");
                    }
                });
                Case("T30/T36 • 清源失败、重新读取清单和显式重试", () =>
                {
                    string p = Blob(original, "清源失败.dat", 123456);
                    var plan = Preview(proc, p, WorkType.Move, target);
                    int before = fake.Calls;
                    proc.Execute(plan, default);
                    Console.WriteLine(plan.Note + " " + plan.Items[0].Note);
                    Eq(fake.Calls, before + 1);
                    Require(File.Exists(p) && File.Exists(plan.Items[0].Target));
                    var reloaded = db.Job(plan.Id);
                    Require(reloaded.Finished && reloaded.Items[0].Step == ItemStep.Retained);
                    var confirm = proc.ReviewRetry(reloaded, default);
                    Eq(confirm.Type, WorkType.Recycle);
                    Eq(confirm.Items[0].Source, p);
                    Require(File.Exists(p));
                    int prior = fake.Calls;
                    File.AppendAllText(plan.Items[0].Target, "modified");
                    proc.Execute(confirm, default);
                    Eq(fake.Calls, prior);
                    Require(File.Exists(p) && !confirm.Items[0].Recycled);
                });
            }
            finally
            {
                // 只清理本次随机命名、身份仍匹配的独立样本目录。绝不递归删除未知位置。
                if (Ntfs.Same(Path.GetDirectoryName(target), destination.Root) && Path.GetFileName(target) == "WSM-QA-" + RunId &&
                   Ntfs.Fact(target).TagKey == targetKey && Ntfs.SafeParents(target, out _))
                    ClearOwnFixture(target, target);
            }
        }
        private static void ClearOwnFixture(string root, string dir)
        {
            if (!Ntfs.Inside(dir, root) || !Ntfs.SafeParents(dir, out _) || !Path.GetFileName(root).EndsWith(RunId))
                throw new IOException("测试路径不匹配");
            var entries = Ntfs.Enumerate(dir).ToArray();
            foreach (var e in entries)
            {
                if (e.Indirect || !Ntfs.Under(e.Path, root))
                    throw new IOException("非本次文件");
                if (e.Directory)
                    ClearOwnFixture(root, e.Path);
                else
                {
                    if (Ntfs.Fact(e.Path).Links != 1)
                        throw new IOException();
                    File.Delete(e.Path);
                }
            }
            Directory.Delete(dir, false);
        }
        private static class NtfsForTests
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
            private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr attr, uint mode, uint flags, IntPtr t);
            public static Microsoft.Win32.SafeHandles.SafeFileHandle OpenWrite(string name)
            {
                if (!name.StartsWith(Root + "\\"))
                    throw new Exception();
                var h = CreateFileW(name, 0x40000000, 0, IntPtr.Zero, 1, 0, IntPtr.Zero);
                Require(!h.IsInvalid);
                return h;
            }
        }
    }
}
