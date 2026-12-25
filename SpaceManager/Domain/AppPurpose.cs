using System;
using System.Linq;

namespace SpaceManager
{
    // 用户标签优先。已安装游戏还可由平台清单或精确产品证据确认。
    internal sealed class AppPurpose
    {
        public const string Games=DiskBreakdown.Games,Apps=DiskBreakdown.Apps,Other="其他";
        public const string Design="创作设计",Dev="开发工具",Office="办公学习",Net="网络通讯",Media="影音娱乐",Tools="系统工具",Support="驱动组件";
        public string Name {get;}
        public string Subtitle {get;}
        public string Reason {get;}
        private AppPurpose(string name,string subtitle,string reason)
        {Name=name;Subtitle=subtitle;Reason=reason;}
        public static AppPurpose Resolve(Installed a, Preference pref=null)
        {
            bool explicitApp=pref?.TagList.Contains(Apps,Info.CI)==true;
            bool explicitGame=pref?.TagList.Contains(Games,Info.CI)==true;
            string product=ProductCatalog.Registered(a);
            bool known=ProductCatalog.IsGame(product);
            bool game=!explicitApp && (explicitGame||known||!string.IsNullOrEmpty(a.SteamId)||a.Kind is "Steam 游戏" or "游戏"||a.Roots.Any(r=>!r.FromIndex && r.Role=="游戏本体"));
            return new AppPurpose(game?Games:Apps,game?Games:Apps,explicitApp||explicitGame?"来自手动标签":
                known?"已登记游戏产品 · "+product:game?"游戏平台登记":"应用登记");
        }
    }
}

