using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class SampleCacheBin : IRecycler
        {
            private readonly SystemBin system = new SystemBin();
            public string Allowed;
            public SystemBin.IItem Received;
            public bool CanUse(Volume v, long bytes, out string why) => system.CanUse(v, bytes, out why);
            public BinResult Move(string path, Func<bool> check)
            {
                Require(Ntfs.Under(path, Root) && path == Allowed && Path.GetFileName(path) == "nupkg_system.buffers.4.6.1.dat");
                return system.Perform(path, check, r => Received = r);
            }
        }
        private static void CacheRestoreTest()
        {
            Case("T34b • 用官方 NuGet 生成、回收、重新下载并核对包缓存", () =>
            {
                string temp = Dir("n-cache");
                string project = Dir("restore");
                var cache = new CacheBook(temp, false);
                var bin = new SampleCacheBin();
                var dotnet = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT"), "dotnet.exe");
                Require(File.Exists(dotnet));
                string pkg = "nupkg_system.buffers.4.6.1.dat";
                string approved = Path.Combine(cache.Root, pkg);
                bin.Allowed = approved;
                void Generate(int n)
                {
                    var sample = Directory.CreateDirectory(Path.Combine(project, "restore" + n)).FullName;
                    File.WriteAllText(Path.Combine(sample, "Probe.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include=\"System.Buffers\" Version=\"4.6.1\" /></ItemGroup></Project>");
                    File.WriteAllText(Path.Combine(sample, "NuGet.Config"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><configuration><packageSources><clear/><add key=\"NuGet.org\" value=\"https://api.nuget.org/v3/index.json\" /></packageSources></configuration>");
                    var info = new ProcessStartInfo(dotnet, "restore Probe.csproj --configfile NuGet.Config --force -v quiet")
                    {
                        WorkingDirectory = sample,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WindowStyle = ProcessWindowStyle.Hidden,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    info.EnvironmentVariables["NUGET_PACKAGES"] = Path.Combine(sample, "pkg");
                    info.EnvironmentVariables["NUGET_HTTP_CACHE_PATH"] = temp;
                    using var proc = Process.Start(info);
                    var output = proc.StandardOutput.ReadToEndAsync();
                    var error = proc.StandardError.ReadToEndAsync();
                    Require(proc.WaitForExit(135000), "依赖还原超时");
                    Require(proc.ExitCode == 0, output.Result + "\n" + error.Result);
                    Require(File.Exists(approved), "没有生成预期缓存文件");
                }
                Generate(1);
                var before = File.ReadAllBytes(approved);
                Require(!cache.Candidate(approved, out _), "最近更新的包必须保留");
                File.SetLastWriteTimeUtc(approved, DateTime.UtcNow.AddDays(-2));
                var list = cache.Find(default, out var note);
                Console.WriteLine(note);
                Require(list.Contains(approved));
                using var db = new Store(Dir("cache-check-db"));
                var engine = new Transfers(db, new FilePolicy(new Snapshot(), db.DirectoryPath, cache), bin);
                var job = Preview(engine, approved, WorkType.Cache);
                Require(job.Items[0].Length == before.Length);
                try
                {
                    engine.Execute(job, default);
                    Console.WriteLine(job.State + " " + job.Note);
                    Require(job.Sent == before.Length && !File.Exists(approved) && bin.Received != null);
                }
                finally
                {
                    if (bin.Received != null)
                        Require(BringBack(bin.Received, project, "WSM-QA-reference.dat"));
                }
                Generate(2);
                Require(before.SequenceEqual(File.ReadAllBytes(approved)), "重建的包内容不一致");
                Require(before.SequenceEqual(File.ReadAllBytes(Path.Combine(project, "WSM-QA-reference.dat"))));
                Require(!cache.Candidate(approved, out _));
                Console.WriteLine("Verified recreated bytes=" + before.Length + " and retained the original test fixture.");
            });
        }
    }
}
