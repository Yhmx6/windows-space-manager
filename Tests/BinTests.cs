using System;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Generic;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        internal static bool BringBack(SystemBin.IItem received, string dir, string file)
        {
            if (received == null || !dir.StartsWith(Root, StringComparison.OrdinalIgnoreCase) || !file.StartsWith("WSM-QA-") ||
               File.Exists(Path.Combine(dir, file)) || Directory.Exists(Path.Combine(dir, file)))
                return false;
            var iid = typeof(SystemBin.IItem).GUID;
            Marshal.ThrowExceptionForHR(SystemBin.SHCreateItemFromParsingName(dir, IntPtr.Zero, ref iid, out var parent));
            var op = (SystemBin.IOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true));
            try
            {
                Marshal.ThrowExceptionForHR(op.SetOperationFlags(0x00100000 | 0x0400 | 0x2000 | 4 | 8));
                Marshal.ThrowExceptionForHR(op.MoveItem(received, parent, file, null));
                int ret = op.PerformOperations();
                var code = op.GetAnyOperationsAborted(out var aborted);
                Console.WriteLine("restore HR=" + ret.ToString("X8") + " aborted=" + aborted);
                return ret >= 0 && code >= 0 && !aborted && (File.Exists(Path.Combine(dir, file)) || Directory.Exists(Path.Combine(dir, file)));
            }
            finally { Marshal.ReleaseComObject(parent); Marshal.ReleaseComObject(op); }
        }
        private static void BinTests()
        {
            Case("T33 • 禁止永久删除与中止回调", () =>
            {
                var denied = new SystemBin.Sink("x", () => true);
                Require(denied.PreDeleteItem(0, null) < 0 && denied.Refused);
                Require(!SystemBin.Decide(0, false, denied).Confirmed);
                var a = new SystemBin.Sink("x", () => true) { Accepted = true, Posted = true, Received = true, Success = true };
                Require(!SystemBin.Decide(0, true, a).Confirmed);
                Require(SystemBin.Decide(0, false, a).Confirmed);
                a.Received = false;
                Require(!SystemBin.Decide(0, false, a).Confirmed);
                a.Received = true;
                Require(!SystemBin.Decide(unchecked((int)0x80004005), false, a).Confirmed);
            });
            Case("T32 • 系统 Shell 回收并恢复独立样本", () =>
            {
                string dir = Dir("回收恢复");
                string n = "WSM-QA-" + RunId + ".txt";
                string path = Blob(dir, n, 8192);
                string identity = Ntfs.Fact(path).TagKey;
                var before = File.ReadAllBytes(path);
                var bin = new SystemBin();
                Require(bin.CanUse(Ntfs.VolumeAt(dir), before.Length, out var error), error);
                SystemBin.IItem recycled = null;
                var result = bin.Perform(path, () => File.Exists(path) && identity == Ntfs.Fact(path).TagKey, x => recycled = x);
                Console.WriteLine(result.Explanation + " hr=" + result.Code.ToString("X8") + " post=" + result.Received + " item=" + result.ItemCode.ToString("X8"));
                var removed = !File.Exists(path);
                Require(BringBack(recycled, dir, n), "无法还原测试样本");
                Require(result.Confirmed && removed, result.Explanation);
                Require(File.ReadAllBytes(path).SequenceEqual(before), "回收后内容不一致");
            });
        }
    }
}
