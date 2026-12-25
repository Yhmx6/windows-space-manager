using System;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.System;
namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void UriTests()
        {
            Case("T35b • 只读核对协议处理器，不启动卸载", () =>
            {
                var demo = new Installed { SteamId = "123" };
                foreach (string route in new[] { Shell.ManageUri(new Installed()), Shell.ManageUri(demo) })
                {
                    var link = new Uri(route);
                    var check = Task.Run(async () => await Launcher.QueryUriSupportAsync(link, LaunchQuerySupportType.Uri));
                    Require(check.Wait(20000), "查询协议支持超时");
                    var state = check.Result;
                    using var k = Registry.ClassesRoot.OpenSubKey(link.Scheme);
                    bool exists = k != null && k.GetValue("URL Protocol") != null;
                    Console.WriteLine(link.Scheme + " support=" + state + " registered=" + exists);
                    Require(state == LaunchQuerySupportStatus.Available || exists);
                }
            });
        }
    }
}
