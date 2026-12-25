using Microsoft.Win32.SafeHandles;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;

namespace SpaceManager
{
    internal readonly struct ProcessFact
    {
        public readonly int Pid;
        public readonly long Birth;
        public readonly string Path, Family;
        public ProcessFact(int pid, long birth, string path, string family)
        {
            Pid = pid;
            Birth = birth;
            Path = path ?? "";
            Family = family ?? "";
        }
    }

    /// <summary>采集接口不读标题、文档、命令行、网页或按键内容。</summary>
    internal static class Foreground
    {
        internal delegate void HookProc(IntPtr hook, uint kind, IntPtr hwnd, int obj, int child, uint thread, uint time);
        private delegate bool ChildProc(IntPtr window, IntPtr arg);
        [StructLayout(LayoutKind.Sequential)]
        private struct IdleData
        {
            public uint Size, Time;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size, RefCount, Pid;
            public IntPtr Heap;
            public uint Module, Threads, Parent;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
        }
        [DllImport("user32.dll", SetLastError = true)] private static extern bool GetLastInputInfo(ref IdleData data);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hwnd, ChildProc handler, IntPtr parameter);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr h);
        [DllImport("kernel32.dll")] internal static extern long GetTickCount64();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int length);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern int GetPackageFamilyName(IntPtr process, ref uint length, StringBuilder family);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWinEventHook(uint start, uint end, IntPtr module, HookProc proc, uint processId, uint threadId, uint flags);
        [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(IntPtr h);
        [DllImport("wtsapi32.dll", SetLastError = true)] internal static extern bool WTSRegisterSessionNotification(IntPtr hwnd, uint flags);
        [DllImport("wtsapi32.dll")] internal static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
        public static bool IsInteractive()
        {
            var desk = OpenInputDesktop(0, false, 1);
            if (desk == IntPtr.Zero)
                return false;
            CloseDesktop(desk);
            return true;
        }
        public static bool TryLast(long time, out long at)
        {
            var info = new IdleData { Size = 8 };
            at = 0;
            if (!GetLastInputInfo(ref info))
                return false;
            long delta = unchecked((uint)time - info.Time);
            // 调用期间发生输入时，dwTime 可能略晚于采样点。
            if (delta > uint.MaxValue - 3000)
                delta = 0;
            if (delta > time + 50)
                return false;
            at = Math.Max(0, time - delta);
            return true;
        }
        public static int PID(IntPtr window)
        {
            if (window == IntPtr.Zero)
                return 0;
            return GetWindowThreadProcessId(window, out int id) != 0 ? id : 0;
        }
        public static ProcessFact Read(int pid)
        {
            if (pid <= 0)
                return default;
            var process = OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero)
                return default;
            try
            {
                int size = 1024;
                var sb = new StringBuilder(size);
                if (!QueryFullProcessImageName(process, 0, sb, ref size))
                    return default;
                long start = 0;
                if (GetProcessTimes(process, out var time, out _, out _, out _) && time > 0)
                    start = DateTime.FromFileTimeUtc(time).Ticks;
                var family = new StringBuilder(512);
                uint length = 512;
                string fn = GetPackageFamilyName(process, ref length, family) == 0 ? family.ToString() : "";
                return new ProcessFact(pid, start, sb.ToString(), fn);
            }
            catch (ArgumentException) { return default; }
            finally { CloseHandle(process); }
        }
        public static ProcessFact WindowProcess(IntPtr hwnd)
        {
            var f = Read(PID(hwnd));
            if (!Info.CI.Equals(Path.GetFileName(f.Path), "ApplicationFrameHost.exe"))
                return f;
            int hits = 0;
            var child = default(ProcessFact);
            EnumChildWindows(hwnd, (w, _) =>
            {
                int p = PID(w);
                if (p == 0 || p == f.Pid)
                    return true;
                var next = Read(p);
                if (!string.IsNullOrEmpty(next.Family) && !Info.CI.Equals(child.Family, next.Family))
                {
                    hits++;
                    child = next;
                }
                return hits <= 1;
            }, IntPtr.Zero);
            return hits == 1 ? child : default;
        }
        // 浏览器的多个子进程按同一可执行文件的最早有效祖先进程去重，拒绝重用后的 PID。
        public static ProcessFact MainProcess(ProcessFact focus)
        {
            if (focus.Pid <= 0 || focus.Birth <= 0)
                return focus;
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
                return focus;
            var parents = new Dictionary<int, int>();
            try
            {
                var p = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
                if (Process32First(snapshot, ref p))
                    do
                    {
                        parents[(int)p.Pid] = (int)p.Parent;
                    } while (Process32Next(snapshot, ref p));
            }
            finally { CloseHandle(snapshot); }
            var last = focus;
            for (int i = 0; i < 10; i++)
            {
                if (!parents.TryGetValue(last.Pid, out var parent) || parent <= 0 || last.Pid == parent)
                    break;
                var above = Read(parent);
                if (above.Birth <= 0 || above.Birth > last.Birth || !Info.CI.Equals(last.Path, above.Path))
                    break;
                last = above;
            }
            return last;
        }
    }

    internal sealed class AppResolver
    {
        private readonly Dictionary<string, string> families = new Dictionary<string, string>(Info.CI);
        private readonly Dictionary<string, string> executables = new Dictionary<string, string>(Info.CI);
        private readonly Dictionary<string, string> roots = new Dictionary<string, string>(Info.CI);
        private readonly Dictionary<string, string> friendly = new Dictionary<string, string>(Info.CI);
        private readonly Dictionary<string, (string Id, FolderAnchor Where)> linked = new Dictionary<string, (string, FolderAnchor)>(Info.CI);
        private readonly Dictionary<string, string> system = new Dictionary<string, string>(Info.CI)
        {
            ["explorer.exe"] = "文件资源管理器",
            ["notepad.exe"] = "记事本",
            ["mspaint.exe"] = "画图",
            ["taskmgr.exe"] = "任务管理器",
            ["regedit.exe"] = "注册表编辑器",
            ["mmc.exe"] = "管理控制台",
            ["wordpad.exe"] = "写字板",
            ["cmd.exe"] = "命令提示符",
            ["powershell.exe"] = "Windows PowerShell",
            ["control.exe"] = "控制面板",
            ["snippingtool.exe"] = "截图工具",
            ["mstsc.exe"] = "远程桌面连接",
            ["msinfo32.exe"] = "系统信息",
            ["charmap.exe"] = "字符映射表",
            ["SystemSettings.exe"] = "Windows 设置"
        };
        private static readonly HashSet<string> Hosts = new HashSet<string>(new[]{"rundll32.exe","svchost.exe","dllhost.exe","ApplicationFrameHost.exe",
            "RuntimeBroker.exe","conhost.exe","msiexec.exe","msedgewebview2.exe","sihost.exe","SearchUI.exe","SearchApp.exe","consent.exe"}, Info.CI);
        private static readonly HashSet<string> Sidecars = new HashSet<string>(new[]{"crashpad_handler.exe","updater.exe","update.exe","msedgeupdate.exe",
            "googleupdate.exe","steamwebhelper.exe","squirrel.exe","reporter.exe","installer.exe","uninstaller.exe","setup.exe","crashreportclient.exe"}, Info.CI);
        internal static bool LaunchEligible(string path)
        {
            string name = Path.GetFileName(path ?? "");
            return name != "" && !Hosts.Contains(name) && !Sidecars.Contains(name) && !name.StartsWith("unins", StringComparison.OrdinalIgnoreCase);
        }
        private static void Add(Dictionary<string, string> map, string key, string id)
        {
            if (string.IsNullOrEmpty(key))
                return;
            if (map.TryGetValue(key, out string prior) && !Info.CI.Equals(prior, id))
                map[key] = null;
            else
                map[key] = id;
        }
        public AppResolver(IEnumerable<Installed> apps, IDictionary<string, Preference> preferences = null)
        {
            IReadOnlyList<Volume> attached = null;
            foreach (var app in apps)
            {
                friendly[app.Id] = app.Name;
                if (app.Offline)
                    continue;
                if (preferences != null && preferences.TryGetValue(app.Id, out var p) && p.ProcessLink != null)
                {
                    attached ??= Ntfs.Drives();
                    var drive = attached.FirstOrDefault(d => Info.CI.Equals(d.Id, p.ProcessLink.Volume));
                    if (drive != null && Ntfs.IsDrivePath(p.ProcessLink.Path))
                    {
                        string key = drive.Root + p.ProcessLink.Path.Substring(3);
                        if (linked.ContainsKey(key))
                            linked[key] = (null, null);
                        else
                            linked[key] = (app.Id, p.ProcessLink);
                    }
                }
                Add(families, app.PackageFamily, app.Id);
                if (app.SteamId == "" || app.Exe.IndexOf("steamapps", StringComparison.OrdinalIgnoreCase) >= 0)
                    Add(executables, app.Exe, app.Id);
                foreach (var r in app.Roots.Where(r => !r.Historical &&
                    (r.Role == "应用本体" || r.Role == "游戏本体" || r.Role == "便携目录")))
                    Add(roots, r.Path, app.Id);
            }
            foreach (var s in system)
                friendly["sys:" + s.Key.ToLowerInvariant()] = s.Value;
            friendly["sys:space"] = Info.Title;
        }
        public string Name(string app) => app != null && friendly.TryGetValue(app, out var n) ? n : "未关联或已卸载的应用";
        public string Resolve(ProcessFact p)
        {
            if (!string.IsNullOrEmpty(p.Path) && linked.TryGetValue(p.Path, out var manual))
            {
                if (manual.Where == null || !LaunchEligible(p.Path) || !Ntfs.SafeParents(p.Path, out _))
                    return null;
                return Ntfs.TryTag(p.Path) == manual.Where.Entity ? manual.Id : null;
            }
            if (!string.IsNullOrEmpty(p.Family) && families.TryGetValue(p.Family, out var app))
                return app;
            if (string.IsNullOrEmpty(p.Path))
                return null;
            string name = Path.GetFileName(p.Path);
            if (Hosts.Contains(name) || (Sidecars.Contains(name) && !Info.CI.Equals(name, "steamwebhelper.exe")))
                return null;
            if (Info.CI.Equals(p.Path, typeof(MainWindow).Assembly.Location))
                return "sys:space";
            if (executables.TryGetValue(p.Path, out app))
                return app;
            if (system.ContainsKey(name) && Ntfs.Under(p.Path, Discovery.Windows))
                return "sys:" + name.ToLowerInvariant();
            if (!Ntfs.IsDrivePath(p.Path))
                return null;
            for (string dir = Path.GetDirectoryName(p.Path); !string.IsNullOrEmpty(dir) && dir.Length > 3; dir = Path.GetDirectoryName(dir))
            {
                if (roots.TryGetValue(dir, out app))
                    return app;
                if (Info.CI.Equals(Path.GetFileName(dir), "steamapps"))
                    return null;
            }
            return null;
        }
    }
}
