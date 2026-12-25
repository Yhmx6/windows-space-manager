using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace SpaceManager
{
    internal static class LocalProgram
    {
        // 仅用于目录变化合并、图标缓存超时。没有窗口监听和输入采集。
        [DllImport("kernel32.dll")] internal static extern long GetTickCount64();
        private static readonly HashSet<string> Hosts = new HashSet<string>(new[]{"rundll32.exe","svchost.exe","dllhost.exe","ApplicationFrameHost.exe",
            "RuntimeBroker.exe","conhost.exe","msiexec.exe","msedgewebview2.exe","sihost.exe","SearchUI.exe","SearchApp.exe","consent.exe"}, Info.CI);
        private static readonly HashSet<string> Sidecars = new HashSet<string>(new[]{"crashpad_handler.exe","updater.exe","update.exe","msedgeupdate.exe",
            "googleupdate.exe","steamwebhelper.exe","squirrel.exe","reporter.exe","installer.exe","uninstaller.exe","setup.exe","crashreportclient.exe"}, Info.CI);
        internal static bool IsMainExecutable(string path)
        {
            string name = Path.GetFileName(path ?? "");
            return name != "" && !Hosts.Contains(name) && !Sidecars.Contains(name) && !name.StartsWith("unins", StringComparison.OrdinalIgnoreCase);
        }
    }
}
