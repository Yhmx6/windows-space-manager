using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class BrowserBin : IRecycler
        {
            public string Allowed;
            public SystemBin.IItem Received;
            private readonly SystemBin inner = new SystemBin();
            public bool CanUse(Volume v, long bytes, out string reason) => inner.CanUse(v, bytes, out reason);
            public BinResult Move(string path, Func<bool> test)
            {
                Require(Ntfs.Same(Allowed, path) && Ntfs.Under(path, Root));
                return inner.Perform(path, test, entry => Received = entry);
            }
        }
        private static int BrowserFixture(string id, string vendor)
        {
            Require(Guid.TryParseExact(id, "N", out var parsed) && parsed.ToString("N") == id);
            Require(vendor == "chrome" || vendor == "edge");
            Root = Path.Combine(Environment.CurrentDirectory, "browser-lab", id);
            string product = Path.Combine(Root, vendor);
            var types = Path.Combine(product, "User Data");
            string code = vendor == "chrome" ? BrowserCache.Chrome : BrowserCache.Edge;
            var dir = Path.Combine(types, @"Default\Cache\Cache_Data");
            Require(Ntfs.SafeParents(dir, out _));
            Require(File.ReadAllText(Path.Combine(Root, "WSM-Isolated.txt")) == id);
            RunId = id;
            var rules = new CacheBook();
            var browser = new BrowserCache(code, types, () => 159, () => false);
            rules.AddFixture(browser);
            var rejected = new BrowserCache(code, types, () => 158, () => false);
            Require(!rejected.Inspect(dir, out _, out _, out _));
            var open = new BrowserCache(code, types, () => 159, () => true);
            Require(!open.Inspect(dir, out _, out _, out _));
            Require(!browser.Matches(Path.Combine(types, @"Default\History")));
            Require(!browser.Matches(Path.Combine(types, @"Default\Code Cache")));
            Require(!browser.Matches(Path.Combine(types, @"Default\Cache")));
            Require(!browser.Matches(Path.Combine(types, @"Random\Cache\Cache_Data")));
            Require(browser.Inspect(dir, out string info, out long bytes, out int count), info);
            var list = browser.Find(default, out string note);
            Eq(list.Count, 1);
            Console.WriteLine(vendor + " cache bytes=" + bytes + " count=" + count + " " + note);
            var outsider = Path.Combine(dir, "用户内容.txt");
            File.WriteAllText(outsider, "should be kept");
            Require(!browser.Inspect(dir, out _, out _, out _));
            File.Move(outsider, Path.Combine(product, "保留文件.txt"));
            var bin = new BrowserBin { Allowed = dir };
            string dbPath = Path.Combine(product, "verification");
            using var db = new Store(dbPath);
            var engine = new Transfers(db, new FilePolicy(new Snapshot(), dbPath, rules), bin);
            var snapshot = Directory.GetFiles(dir).ToDictionary(s => Path.GetFileName(s), s => File.ReadAllBytes(s));
            var expected = Path.Combine(product, "WSM-QA-Cache-Original");
            try
            {
                var job = Preview(engine, dir, WorkType.Cache);
                Eq(job.RuleId, code);
                Eq(job.FileCount, (long)count);
                Eq(job.Total, bytes);
                engine.Execute(job, default);
                Console.WriteLine(job.State + " " + job.Note + " " + job.Items[0].Note);
                Require(job.Sent == bytes && job.Items[0].Recycled && !Directory.Exists(dir));
                Require(!Directory.Exists(job.Items[0].Stage));
                Require(File.Exists(Path.Combine(product, "保留文件.txt")));
                Require(Transfers.CanRestore(job));
                var returned=engine.RestoreCached(job.Id,default);
                Require(returned.Items.Single().Restored,returned.Note);
                Require(Ntfs.Under(dir,Root) && Ntfs.Under(expected,Root) && !Directory.Exists(expected));
                foreach(var prior in snapshot)
                    Require(File.ReadAllBytes(Path.Combine(dir,prior.Key)).SequenceEqual(prior.Value));
                Console.WriteLine("内置按组恢复完成，程序校验与测试逐字节比对均一致。");
                Directory.Move(dir,expected);
                bin.Received=null;
            }
            finally
            {
                if (bin.Received != null)
                    Require(BringBack(bin.Received, product, Path.GetFileName(expected)));
            }
            foreach (var f in snapshot)
                Require(File.ReadAllBytes(Path.Combine(expected, f.Key)).SequenceEqual(f.Value));
            Console.WriteLine("Shell restore and all cache byte checks OK");
            return 0;
        }
    }
}
