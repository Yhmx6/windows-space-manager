using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using System.Security.Principal;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length == 3 && args[0] == "cache-return-abort")
                return ReturnChild(args[1],args[2]);
            if (args.Length == 3 && args[0] == "fixture-abort")
                return InterruptedChild(args[1], args[2]);
            if (args.Length == 3 && args[0] == "browser-fixture")
            {
                try { return BrowserFixture(args[1],args[2]); }
                catch(Exception ex)
                {
                    Console.Error.WriteLine("隔离浏览器验证未通过 · "+ex.GetType().Name+" · "+Info.ShortError(ex));
                    return 1;
                }
            }
            Console.WriteLine("x64 = " + Environment.Is64BitProcess + ", CLR = " + Environment.Version);
            Console.WriteLine("WPF " + typeof(System.Windows.Window).Assembly.GetName().Version +
                "  elevated=" + new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator));
            var supported="base catalog uri usage bin ops twovol ui tree map map-live motion frames ui-soak dpi nuget-rebuild volumes junction interrupt end-to-end stress recorder discover measure full-readonly navigation refresh index ownership index-ui cross-index ai-mock index-scale index-flow gallery native-sample cross-flow deepseek welcome products artwork libraries refresh-boundaries capacity system-space verified-data rendered-artwork cache-return cleanup-safety cache-flow sustained-watch refresh-benchmark feed-scale system-history history-ui identity-ui density expanded map-move icon-review desktop workspace-bounds explorer questions insights filecommands simple ledger previews object-ui collections collection-ui relations board showcase migration projects-v1 move-ui platforms acceptance".Split(' ');
            if(args.Any(a=>!supported.Contains(a))) {Console.Error.WriteLine("未知的测试套件。");return 2;}
            RunId = Guid.NewGuid().ToString("N");
            Root = Path.Combine(Environment.CurrentDirectory, "qa-samples", "空间 测试 " + RunId);
            Directory.CreateDirectory(Root);
            try
            {
                if (args.Length == 0 || args.Contains("base"))
                    BaseTests();
                if (args.Length == 0 || args.Contains("catalog"))
                    CatalogTests();
                if (args.Contains("uri"))
                    UriTests();
                if (args.Length == 0 || args.Contains("usage"))
                    UsageTests();
                if (args.Contains("bin"))
                    BinTests();
                if (args.Contains("ops"))
                    OpTests(args.Contains("twovol"));
                if (args.Contains("ui"))
                    UITests(args);
                if (args.Length == 0 || args.Contains("tree"))
                    TreeTests();
                if (args.Contains("map"))
                    MapTests();
                if (args.Contains("map-live"))
                    LiveMapTests();
                if (args.Contains("motion"))
                    MotionChecks(args.Contains("frames"));
                if (args.Contains("ui-soak") || args.Contains("dpi"))
                    SoakUi(args.Contains("ui-soak"));
                if (args.Contains("nuget-rebuild"))
                    CacheRestoreTest();
                if (args.Contains("volumes"))
                    VolumeTests();
                if (args.Contains("junction"))
                    JunctionTest();
                if (args.Contains("interrupt"))
                    InterruptionTests();
                if (args.Contains("end-to-end"))
                    EndToEnd();
                if (args.Contains("stress"))
                    Stress();
                if (args.Length == 0 || args.Contains("recorder"))
                    RecorderTests();
                if (args.Contains("discover"))
                    ReadOnlyDiscovery(args.Contains("measure"));
                if (args.Contains("full-readonly"))
                    WholeDiskCounts();
                if(args.Contains("navigation")) NavigationTests();
                if(args.Contains("refresh")) RefreshTests();
                if(args.Contains("index")) IndexTests();
                if(args.Contains("ownership")) OwnershipTests();
                if(args.Contains("index-ui")) IndexUITests();
                if(args.Contains("cross-index")) CrossIndexTests();
                if(args.Contains("ai-mock")) AiTests();
                if(args.Contains("deepseek")) DeepSeekTests();
                if(args.Contains("products")) ProductTests();
                if(args.Contains("artwork")) ArtworkTests();
                if(args.Contains("libraries")) LibraryTests();
                if(args.Contains("refresh-boundaries")) RefreshBoundaries();
                if(args.Contains("capacity")) CapacityTests();
                if(args.Contains("verified-data")) EvidenceTests();
                if(args.Contains("rendered-artwork")) ArtworkRelayTests();
                if(args.Contains("cache-return")) CacheReturnTests();
                if(args.Contains("cleanup-safety")) CleanupSafety();
                if(args.Contains("feed-scale")) FeedScale();
                if(args.Contains("system-history")) SystemHistoryTests();
                if(args.Contains("history-ui")) HistoryUi();
                if(args.Contains("identity-ui")) IdentityUi();
                if(args.Contains("density")) DensityTests();
                if(args.Contains("expanded")) ExpandedTests();
                if(args.Contains("map-move")) MapMoveTests();
                if(args.Contains("icon-review")) IconReviewTests();
                if(args.Contains("cache-flow")) CacheFlow();
                if(args.Contains("sustained-watch")) SustainedWatch();
                if(args.Contains("refresh-benchmark")) RefreshBenchmark(false);
                if(args.Contains("welcome")) WelcomeTests();
                if(args.Contains("desktop")) DesktopTests();
                if(args.Contains("workspace-bounds")) WorkspaceBounds();
                if(args.Contains("system-space")) SystemSpace();
                if(args.Contains("explorer")) ExplorerTests();
                if(args.Contains("questions")) QuestionTests();
                if(args.Contains("insights")) InsightTests();
                if(args.Contains("filecommands")) FileCommandTests();
                if(args.Contains("simple")) SimpleViews();
                if(args.Contains("ledger")) LedgerTests();
                if(args.Contains("previews")) PreviewTests();
                if(args.Contains("object-ui")) ObjectTests();
                if(args.Contains("collections")) CollectionTests();
                if(args.Contains("collection-ui")) CollectionUiTests();
                if(args.Contains("relations")) RelationTests();
                if(args.Contains("board")) RelationUiTests();
                if(args.Contains("showcase")) Showcase();
                if(args.Contains("migration")) OrdinaryMoves();
                if(args.Contains("projects-v1")) ProjectMoves();
                if(args.Contains("move-ui")) MoveUi();
                if(args.Contains("platforms")) PlatformTests();
                if(args.Contains("acceptance")) ReleaseAcceptance();
                if(args.Contains("index-scale")) IndexScale();
                if(args.Contains("index-flow")) IndexFlow();
                if(args.Contains("gallery")) Gallery();
                if(args.Contains("native-sample")) NativeSample();
                if(args.Contains("cross-flow")) CrossFlow();
                return Failed == 0 && Passed>0 ? 0 : 1;
            }
            catch (Exception ex) { Console.Error.WriteLine("FATAL " + ex); return 2; }
            finally { Console.WriteLine("PASS=" + Passed + "  FAIL=" + Failed); }
        }

        private static string Root, RunId;
        private static string SecondaryRoot
        {
            get
            {
                string drive = (Environment.GetEnvironmentVariable("WSM_TEST_VOLUME") ?? "E").Trim().TrimEnd('\\', ':').ToUpperInvariant();
                if (drive.Length != 1 || drive[0] < 'A' || drive[0] > 'Z')
                    throw new ArgumentException("WSM_TEST_VOLUME 只接受本机测试盘的一个盘符。");
                var path = drive + ":\\";
                if (Ntfs.Root(Environment.CurrentDirectory) == path || !Ntfs.VolumeAt(path).CanChange)
                    throw new IOException("请选择另一块可写本机 NTFS 测试盘。");
                return path;
            }
        }
        private static int Passed, Failed;
        private static void Require(bool result, string reason = "断言失败")
        {
            if (!result)
                throw new Exception(reason);
        }
        private static void Eq<T>(T actual, T expected, string what = "")
        {
            if (!EqualityComparer<T>.Default.Equals(actual, expected))
                throw new Exception(what + " expected " + expected + " actual " + actual);
        }
        private static void Case(string name, Action action)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                action();
                Passed++;
                Console.WriteLine("OK " + name + " (" + sw.ElapsedMilliseconds + " ms)");
            }
            catch (Exception e) { Failed++; Console.Error.WriteLine("FAIL " + name + " " + e); }
        }
        private static string Dir(string name)
        {
            var p = Path.Combine(Root, name);
            Directory.CreateDirectory(p);
            return p;
        }
        private static string Blob(string folder, string name, int length = 65536)
        {
            var b = new byte[length];
            new Random(42).NextBytes(b);
            var p = Path.Combine(folder, name);
            File.WriteAllBytes(p, b);
            return p;
        }
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateHardLinkW(string name, string original, IntPtr reserved);
    }
}
