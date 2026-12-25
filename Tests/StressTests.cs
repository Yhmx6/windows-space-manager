using System;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Security.Cryptography;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class CountingProgress : IProgress<ProgressInfo>
        {
            public int Events;
            public bool Partial;
            public readonly HashSet<string> Stages = new HashSet<string>();
            public void Report(ProgressInfo evt)
            {
                Events++;
                Stages.Add(evt.Stage);
                if (evt.Progress.HasValue)
                {
                    Require(evt.Progress >= 0 && evt.Progress <= 1);
                    Partial |= evt.Progress > 0 && evt.Progress < 1;
                }
            }
        }
        private static string FileFingerprint(string file)
        {
            using var sha = SHA256.Create();
            using var f = File.OpenRead(file);
            return Convert.ToBase64String(sha.ComputeHash(f));
        }
        private static void Stress()
        {
            var drive = Ntfs.VolumeAt(SecondaryRoot);
            Require(drive.Root != Ntfs.Root(Root) && drive.CanChange && drive.Available > 1024L * 1024 * 1024 && Ntfs.VolumeAt(Root).Available > 1024L * 1024 * 1024);
            string target = Path.Combine(drive.Root, "WSM-QA-" + RunId);
            if (Directory.Exists(target) || File.Exists(target))
                throw new IOException();
            Directory.CreateDirectory(target);
            string key = Ntfs.Fact(target).TagKey;
            try
            {
                using var db = new Store(Dir("压力任务记录"));
                string src = Dir("一大多小"), big = Path.Combine(src, "64 MiB.data");
                using (var output = File.Open(big, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var random = new Random(631);
                    byte[] chunk = new byte[262144];
                    for (int i = 0; i < 256; i++)
                    {
                        random.NextBytes(chunk);
                        output.Write(chunk, 0, chunk.Length);
                    }
                    output.Flush(true);
                }
                var digest = FileFingerprint(big);
                var guard = new FilePolicy(new Snapshot(), db.DirectoryPath);
                Case("压力 • 复制到首个数据块时取消", () =>
                {
                    var cts = new CancellationTokenSource();
                    var bin = new NoBin();
                    var engine = new Transfers(db, guard, bin) { Checkpoint = (stage, i) => { if (stage == "first-block") cts.Cancel(); } };
                    var job = Preview(engine, big, WorkType.Move, target);
                    engine.Execute(job, cts.Token);
                    Console.WriteLine("mid-stream cancel=" + job.State + " temp=" + job.Items[0].Stage.Length);
                    Eq(FileFingerprint(big), digest);
                    Require(!File.Exists(job.Items[0].Target));
                    Eq(bin.Calls, 0);
                    Eq(job.Items.Single().Stage, "");
                    Eq(job.State, "已取消");
                });
                Case("压力 • 复制期间的写入者被拒绝", () =>
                {
                    var bin = new NoBin();
                    bool blocked = false;
                    var engine = new Transfers(db, guard, bin)
                    {
                        Checkpoint = (stage, i) =>
                    {
                        if (stage == "first-block")
                        {
                            try
                            {
                                using var writer = File.Open(big, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                            }
                            catch (IOException) { blocked = true; }
                            throw new OperationCanceledException();
                        }
                    }
                    };
                    var job = Preview(engine, big, WorkType.Move, target);
                    engine.Execute(job, default);
                    Require(blocked && bin.Calls == 0 && FileFingerprint(big) == digest);
                });
                Case("压力 • 一份 64 MiB 和 512 份小文件的目录", () =>
                {
                    for (int i = 0; i < 512; i++)
                    {
                        string child = Path.Combine(src, "子目录 " + i % 8);
                        Directory.CreateDirectory(child);
                        Blob(child, "样本" + i + ".dat", 1000 + i);
                    }
                    var bin = new NoBin();
                    var progress = new CountingProgress();
                    var worker = new Transfers(db, guard, bin);
                    var timer = Stopwatch.StartNew();
                    var job = Preview(worker, src, WorkType.Move, target);
                    Eq(job.FileCount, 513L);
                    long preview = timer.ElapsedMilliseconds;
                    worker.Execute(job, default, progress);
                    Console.WriteLine("513 files: prepare=" + preview + "ms total=" + timer.ElapsedMilliseconds + "ms progress=" + progress.Events + " phases=" + progress.Stages.Count + " peakMiB=" + (Process.GetCurrentProcess().PeakWorkingSet64 >> 20));
                    var item = job.Items.Single();
                    Require(item.Submitted && !item.Recycled && item.Stage == "" && bin.Calls == 1);
                    Require(progress.Events >= 4 && progress.Stages.Count >= 3);
                    Eq(FileFingerprint(big), digest);
                    Eq(FileFingerprint(Path.Combine(item.Target, Path.GetFileName(big))), digest);
                    foreach (var f in item.Files.Where(f => !f.Folder && f.Size < 1048576))
                        Require(File.ReadAllBytes(f.Original(item.Source)).SequenceEqual(File.ReadAllBytes(f.Original(item.Target))));
                    Eq(db.Integrity(), "ok");
                });
                Case("压力 • 大量顶层项目的清单与逐项检查点", () =>
                {
                    var many = Directory.GetFiles(src, "*.dat", SearchOption.AllDirectories);
                    var engine = new Transfers(db, guard, new NoBin());
                    var job = engine.Prepare(many, WorkType.Move, target, Conflict.Skip, default);
                    var t = Stopwatch.StartNew();
                    db.SaveJob(job);
                    foreach (var i in job.Items)
                    {
                        i.Note = "本地条目检查";
                        i.Step = ItemStep.Stopped;
                        db.SaveStep(job, i);
                    }
                    var restored = db.Job(job.Id);
                    Eq(restored.Items.Count, 512);
                    Require(restored.Items.All(i => i.Step == ItemStep.Stopped && i.Note == "本地条目检查"));
                    Console.WriteLine("saved and re-read 512 item checkpoints in " + t.ElapsedMilliseconds + "ms");
                });
            }
            finally
            {
                if (Ntfs.Same(Path.GetDirectoryName(target), drive.Root) && Path.GetFileName(target) == "WSM-QA-" + RunId &&
                   Ntfs.SafeParents(target, out _) && Ntfs.Fact(target).TagKey == key)
                    ClearOwnFixture(target, target);
            }
        }
    }
}
