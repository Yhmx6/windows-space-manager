using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Diagnostics;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    internal sealed partial class Transfers
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool CreateDirectoryW(string dir, IntPtr attrs);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool MoveFileExW(string from, string to, uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int mark, uint length);

        private static void NewFolder(string path)
        {
            if (!CreateDirectoryW(Ntfs.Extended(path), IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        private static string StageData(PlanItem item) => Path.Combine(item.Stage, "payload");
        private static string Digest(string path, CancellationToken token, Action<int> progress = null)
        {
            using var handle = Ntfs.Open(path, Ntfs.ReadData, Ntfs.ShareRead);
            if (!Ntfs.Same(Ntfs.FinalName(handle), path))
                throw new IOException("校验文件路径已改变");
            using var input = new FileStream(handle, FileAccess.Read, 131072);
            return Digest(input, token, null, progress);
        }
        private static string Digest(FileStream input, CancellationToken token, FileStream output = null, Action<int> processed = null)
        {
            using var hash = SHA256.Create();
            var bytes = System.Buffers.ArrayPool<byte>.Shared.Rent((int)Math.Max(4096L, Math.Min(input.Length, 512 * 1024L)));
            try
            {
                int n;
                do
                {
                    token.ThrowIfCancellationRequested();
                    n = input.Read(bytes, 0, bytes.Length);
                    if (n == 0)
                        break;
                    hash.TransformBlock(bytes, 0, n, null, 0);
                    output?.Write(bytes, 0, n);
                    processed?.Invoke(n);
                } while (true);
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Convert.ToBase64String(hash.Hash);
            }
            finally { System.Buffers.ArrayPool<byte>.Shared.Return(bytes, true); }
        }
        private static void MirrorMetadata(string dest, ManifestFile file)
        {
            var created = DateTime.FromFileTimeUtc(file.Created);
            var modified = DateTime.FromFileTimeUtc(file.Modified);
            if (file.Folder)
            {
                Directory.SetCreationTimeUtc(dest, created);
                Directory.SetLastWriteTimeUtc(dest, modified);
            }
            else
            {
                File.SetCreationTimeUtc(dest, created);
                File.SetLastWriteTimeUtc(dest, modified);
            }
            // 目录位由系统自身维护，只复制支持的普通属性。
            uint attrs = file.Flags & (0x20u | 0x2000u);
            File.SetAttributes(dest, attrs == 0 ? FileAttributes.Normal : (FileAttributes)attrs);
        }
        private static bool TargetMatches(ManifestFile x, FileFact f) => x.NewKey == f.TagKey && x.Folder == f.Folder &&
            (x.Folder || (f.Links == 1 && x.Size == f.Size)) && x.Created == f.Created && x.Modified == f.Modified &&
            (x.Flags & ~0x80u) == (f.Flags & ~0x80u);
        private void SetUpStage(WorkPlan job, PlanItem item)
        {
            string parent = job.Type is WorkType.Move or WorkType.Copy ? job.Destination : Path.GetDirectoryName(item.Source);
            if (job.Type is WorkType.Move or WorkType.Copy)
                DestinationValid(job);
            if (!Ntfs.SafeParents(parent, out var why))
                throw new IOException(why);
            item.Stage = Path.Combine(parent, ".WSM-" + Guid.NewGuid().ToString("N") + ".part");
            item.Step = ItemStep.Copying;
            store.SaveStep(job, item);
            NewFolder(item.Stage);
            item.StageKey = Ntfs.Fact(item.Stage).TagKey;
            RequireStage(item);
            store.SaveStep(job, item);
            Checkpoint?.Invoke("stage-created", item);
        }
        private static void RequireStage(PlanItem item)
        {
            if (string.IsNullOrWhiteSpace(item.Stage) || !Path.GetFileName(item.Stage).StartsWith(".WSM-", StringComparison.Ordinal) ||
                !Ntfs.SafeParents(item.Stage, out _) || Ntfs.Fact(item.Stage).TagKey != item.StageKey)
                throw new IOException("暂存区已变化，已停止");
            using var h = Ntfs.Open(item.Stage);
            if (!Ntfs.Same(Ntfs.FinalName(h), item.Stage))
                throw new IOException("暂存区位置不一致");
        }
        private void WriteStage(WorkPlan job, PlanItem item, CancellationToken token, Action<int> report)
        {
            SetUpStage(job, item);
            string root = StageData(item);
            using var lockStage = Ntfs.Open(item.Stage, Ntfs.ReadAttributes, Ntfs.ShareRead | Ntfs.ShareWrite);
            foreach (var file in item.Files)
            {
                token.ThrowIfCancellationRequested();
                var origin = file.Original(item.Source);
                var dest = file.Original(root);
                if (!Ntfs.SafeParents(dest, out var why, false))
                    throw new IOException("暂存目录不可访问。" + why);
                if (file.Folder)
                {
                    NewFolder(dest);
                    file.NewKey = Ntfs.Fact(dest).TagKey;
                    continue;
                }
                using (var inputHandle = Ntfs.Open(origin, Ntfs.ReadData, Ntfs.ShareRead))
                {
                    if (!SourceMatches(file, Ntfs.Fact(inputHandle, origin)) || !Ntfs.Same(origin, Ntfs.FinalName(inputHandle)))
                        throw new IOException("复制前源文件已变化");
                    using var input = new FileStream(inputHandle, FileAccess.Read, 131072);
                    using var output = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 131072, FileOptions.SequentialScan);
                    file.NewKey = Ntfs.Fact(output.SafeFileHandle, dest).TagKey;
                    bool first = true;
                    file.Digest = Digest(input, token, output, n =>
                    {
                        report(n);
                        if (first)
                        {
                            first = false;
                            Checkpoint?.Invoke("first-block", item);
                        }
                    });
                    output.Flush(true);
                    if (input.Position != file.Size || output.Length != file.Size || !SourceMatches(file, Ntfs.Fact(inputHandle, origin)))
                        throw new IOException("复制长度或源元数据已变化");
                }
                if (Ntfs.Fact(dest).TagKey != file.NewKey)
                    throw new IOException("暂存文件已被替换");
                MirrorMetadata(dest, file);
                var after = Ntfs.Fact(dest);
                if (FileIdPart(after.TagKey) != FileIdPart(file.NewKey))
                    throw new IOException("暂存文件身份发生变化");
                file.NewKey = after.TagKey;
            }
            foreach (var file in item.Files.Where(f => f.Folder).Reverse())
            {
                token.ThrowIfCancellationRequested();
                string dir = file.Original(root);
                if (Ntfs.Fact(dir).TagKey != file.NewKey)
                    throw new IOException("暂存子目录已改变");
                MirrorMetadata(dir, file);
                var after = Ntfs.Fact(dir);
                if (FileIdPart(after.TagKey) != FileIdPart(file.NewKey))
                    throw new IOException("暂存子目录身份变化");
                file.NewKey = after.TagKey;
            }
            item.Step = ItemStep.Copied;
            store.SaveStep(job, item);
            Checkpoint?.Invoke("after-copy", item);
            VerifyCopy(item, root, token, true, null, Meter("校验暂存内容", item));
            ValidateSource(item, token);
            item.Step = ItemStep.Staged;
            store.SaveStep(job, item);
        }
        private static string FileIdPart(string key) => key.Substring(0, key.LastIndexOf('-'));
        private static void VerifyCopy(PlanItem item, string root, CancellationToken token, bool hash, HoldHandles hold = null, Action<int> progress = null)
        {
            if (!Ntfs.SafeParents(root, out _))
                throw new IOException("无法确认副本位置");
            var expected = new HashSet<string>(item.Files.Select(f => f.Relative), StringComparer.Ordinal);
            int actual = 1;
            foreach (var file in item.Files)
            {
                token.ThrowIfCancellationRequested();
                var dest = file.Original(root);
                using var h = Ntfs.Open(dest, Ntfs.ReadAttributes, Ntfs.ShareRead);
                if (!Ntfs.Same(Ntfs.FinalName(h), dest) || !TargetMatches(file, Ntfs.Fact(h, dest)))
                    throw new IOException("副本的身份、长度、时间或属性不一致");
                if (hold != null)
                    hold.Add(Ntfs.Open(dest, file.Folder ? Ntfs.ReadAttributes : Ntfs.ReadData, Ntfs.ShareRead));
                if (file.Folder)
                {
                    foreach (var child in Ntfs.Enumerate(dest))
                    {
                        if (child.Indirect || !expected.Contains(child.Path.Substring(root.Length + 1)))
                            throw new IOException("副本中出现意外文件");
                        actual++;
                    }
                }
                else if (Ntfs.OtherStreams(dest) || (hash && Digest(dest, token, progress) != file.Digest))
                    throw new IOException("副本内容校验未通过");
            }
            if (actual != item.Files.Count)
                throw new IOException("副本清单不完整");
        }
        private sealed class HoldHandles : IDisposable
        {
            private readonly List<SafeFileHandle> handles = new List<SafeFileHandle>();
            public void Add(SafeFileHandle handle) => handles.Add(handle);
            public void Dispose()
            {
                foreach (var h in handles)
                    h.Dispose();
                handles.Clear();
            }
        }
        private void Commit(WorkPlan job, PlanItem item, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ValidateTarget(job,item);
            RequireStage(item);
            if (Ntfs.TryFlags(item.Target, out _))
                throw new IOException("已有同名目标，未覆盖");
            var tmp = StageData(item);
            VerifyCopy(item, tmp, token, false);
            ValidateSource(item, token);
            item.Step = ItemStep.Submitting;
            store.SaveStep(job, item);
            Checkpoint?.Invoke("before-rename", item);
            var destinationParent=TargetParent(job,item);
            using (var parent = Ntfs.Open(destinationParent, Ntfs.ReadAttributes, Ntfs.ShareRead | Ntfs.ShareWrite))
            using (var stage = Ntfs.Open(item.Stage, Ntfs.ReadAttributes, Ntfs.ShareRead | Ntfs.ShareWrite))
            {
                if (Ntfs.Fact(parent,destinationParent).TagKey != ParentIdentity(job,item) || !Ntfs.Same(Ntfs.FinalName(parent),destinationParent) ||
                    Ntfs.Fact(stage, item.Stage).TagKey != item.StageKey ||
                    !Info.CI.Equals(Ntfs.VolumeAt(tmp).Id, job.DestinationVolume))
                    throw new IOException("提交前目标位置已变化");
                // 同卷提交，只用 WRITE_THROUGH，绝不启用 REPLACE_EXISTING 或 COPY_ALLOWED。
                if (!MoveFileExW(Ntfs.Extended(tmp), Ntfs.Extended(item.Target), 8))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            item.Submitted = true;
            item.Step = ItemStep.Committed;
            store.SaveStep(job, item);
            Checkpoint?.Invoke("after-rename", item);
            TryRemoveOwnStage(item, false);
            store.SaveStep(job, item);
        }
        private static bool DiscardGenerated(string path, string key)
        {
            if (string.IsNullOrEmpty(key) || !Ntfs.SafeParents(path, out _))
                return false;
            using var own = Ntfs.Open(path, Ntfs.ReadAttributes | 0x10000, 0);
            var fact = Ntfs.Fact(own, path);
            if (fact.TagKey != key || !Ntfs.Same(Ntfs.FinalName(own), path) || (!fact.Folder && fact.Links != 1))
                return false;
            // 只释放刚刚新建、句柄身份完全一致的临时项。系统拒绝删除非空目录。
            int yes = 1;
            return SetFileInformationByHandle(own, 4, ref yes, 4);
        }
        private static bool TryRemoveOwnStage(PlanItem item, bool payload)
        {
            if (string.IsNullOrEmpty(item.Stage))
                return true;
            try
            {
                RequireStage(item);
                if (payload)
                {
                    string root = StageData(item);
                    foreach (var x in item.Files.AsEnumerable().Reverse())
                    {
                        string p = x.Original(root);
                        if (!Ntfs.TryFlags(p, out _))
                            continue;
                        if (!DiscardGenerated(p, x.NewKey))
                            return false;
                    }
                }
                if (!DiscardGenerated(item.Stage, item.StageKey))
                    return false;
                item.Stage = "";
                item.StageKey = "";
                return true;
            }
            catch (Exception e) when (Discovery.Recoverable(e)) { return false; }
        }
    }
}
