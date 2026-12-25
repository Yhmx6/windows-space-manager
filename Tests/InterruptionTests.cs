using System;
using System.Diagnostics;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Reflection;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static readonly string[] AbortAt = { "planned", "stage-created", "first-block", "after-copy", "before-rename", "after-rename", "before-recycle", "pre-shell", "post-shell" };
        private static int InterruptedChild(string id, string step)
        {
            if (!Guid.TryParseExact(id, "N", out var gid) || gid.ToString("N") != id || !AbortAt.Contains(step))
                return 4;
            string root = Path.Combine(Environment.CurrentDirectory, "qa-samples", "空间 测试 " + id);
            string destination = Path.Combine(SecondaryRoot, "WSM-QA-" + id, step);
            string input = Path.Combine(root, step, "sample.bin");
            string dbPath = Path.Combine(root, step, "sqlite");
            if (!Ntfs.SafeParents(destination, out _) || !Ntfs.SafeParents(input, out _) || !Ntfs.SafeParents(dbPath, out _))
                return 5;
            if (!File.Exists(input) || !File.Exists(Path.Combine(root, "abort-" + id + ".tmp")))
                return 4;
            using var db = new Store(dbPath);
            var bin = new NoBin();
            var engine = new Transfers(db, new FilePolicy(new Snapshot(), dbPath), bin)
            {
                Checkpoint = (at, item) => { if (at == step) Environment.Exit(73); }
            };
            var plan = engine.Prepare(new[] { input }, WorkType.Move, destination, Conflict.Skip, default);
            if (plan.JobCount != 1)
                return 6;
            engine.Execute(plan, default);
            return 7;
        }
        private static void InterruptionTests()
        {
            var d = Ntfs.VolumeAt(SecondaryRoot);
            Require(d.Supported && d.Root != Ntfs.Root(Root));
            string dest = Path.Combine(d.Root, "WSM-QA-" + RunId);
            if (Directory.Exists(dest) || File.Exists(dest))
                throw new IOException();
            Directory.CreateDirectory(dest);
            string key = Ntfs.Fact(dest).TagKey;
            File.WriteAllText(Path.Combine(Root, "abort-" + RunId + ".tmp"), "controlled test data only");
            try
            {
                foreach (string phase in AbortAt)
                {
                    Case("T36 • 子进程中断 " + phase, () =>
                    {
                        string path = Blob(Dir(phase), "sample.bin", 1048627);
                        string target = Path.Combine(dest, phase);
                        Directory.CreateDirectory(target);
                        string dbPath = Dir(Path.Combine(phase, "sqlite"));
                        var bytes = File.ReadAllBytes(path);
                        var settings = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "fixture-abort " + RunId + " " + phase)
                        {
                            WindowStyle = ProcessWindowStyle.Hidden,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            WorkingDirectory = Environment.CurrentDirectory
                        };
                        using (var child = Process.Start(settings))
                        {
                            Require(child.WaitForExit(30000));
                            Eq(child.ExitCode, 73);
                        }
                        Require(File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes));
                        using var store = new Store(dbPath);
                        Eq(store.Integrity(), "ok");
                        var head = store.Jobs().Single();
                        Require(!head.Finished && head.Status == "中断待核对");
                        var loaded = store.Job(head.Id);
                        Require(!loaded.Prepared);
                        var item = loaded.Items.Single();
                        var fake = new NoBin();
                        var engine = new Transfers(store, new FilePolicy(new Snapshot(), dbPath), fake);
                        var copy = Path.Combine(target, "sample.bin");
                        bool submitted = Array.IndexOf(AbortAt, phase) >= Array.IndexOf(AbortAt, "after-rename");
                        Transfers.InspectRecord(loaded, default);
                        Require(item.Review.Contains("原件"), "没有核对源文件");
                        if(submitted)
                            Require(item.Review.Contains("目标内容与清单一致"), item.Review);
                        else
                            Require(item.Review.Contains("最终目标尚不可见"), item.Review);
                        if (submitted)
                            Require(File.ReadAllBytes(copy).SequenceEqual(bytes) && item.Submitted);
                        else
                            Require(!File.Exists(copy));
                        var retry = engine.ReviewRetry(loaded, default);
                        Require(retry.Id != loaded.Id && retry.JobCount == 1 && retry.Prepared);
                        Eq(retry.Type, submitted ? WorkType.Recycle : WorkType.Move);
                        Require(fake.Calls == 0);
                        if (!submitted)
                        {
                            engine.Execute(retry, default);
                            Require(File.ReadAllBytes(copy).SequenceEqual(bytes));
                            Require(File.ReadAllBytes(path).SequenceEqual(bytes));
                            Eq(fake.Calls, 1);
                        }
                        store.MarkReviewed(head.Id);
                        Eq(store.Job(head.Id).Status, "已核对");
                        Require(File.ReadAllBytes(path).SequenceEqual(bytes));
                    });
                }
            }
            finally
            {
                if (Ntfs.Same(Path.GetDirectoryName(dest), d.Root) && Path.GetFileName(dest) == "WSM-QA-" + RunId &&
                    Ntfs.SafeParents(dest, out _) && Ntfs.Fact(dest).TagKey == key)
                    ClearOwnFixture(dest, dest);
            }
        }
    }
}
