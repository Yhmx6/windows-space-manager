using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace SpaceManager
{
    internal sealed partial class LocalClassifier
    {
        private readonly Dictionary<string,Installed> companionApps=new Dictionary<string,Installed>(Info.CI);
        private void IndexCompanions()
        {
            void Find(string id,params string[] names)
            {
                var exact=apps.Values.Where(a=>!a.Offline && names.Contains(a.Name,Info.CI)).Take(2).ToArray();
                if(exact.Length==1)companionApps[id]=exact.Single();
            }
            Find("微信","微信","WeChat","Weixin");
            Find("QQ","QQ","腾讯QQ","腾讯 QQ");
            Find("WorkBuddy","WorkBuddy","腾讯 WorkBuddy");
            Find("DeepSeek Harness","DeepSeek Harness");
            Find("Node.js","Node.js","NodeJS");
            Find("Blender","Blender");
            Find("PyCharm","PyCharm","PyCharm Community Edition","PyCharm Professional");
            Find("豆包工作","豆包工作","DoubaoWork");
            Find("粉笔","粉笔","粉笔课堂");
            Find("米哈游启动器","米哈游启动器","miHoYo Launcher","HoYoPlay");
            Find("Google Chrome","Google Chrome");
            Find("Microsoft Edge","Microsoft Edge");
            Find("Figma","Figma");
            Find("WhaleChat","WhaleChat","Nearnook");
            Find("Antigravity","Antigravity","Google Antigravity");
            Find("WeGame","WeGame","腾讯WeGame");
            void Versioned(string label,string prefix)
            {
                var hits=apps.Values.Where(x=>!x.Offline && x.Name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                if(hits.Length==1)companionApps[label]=hits[0];
            }
            Versioned("NVIDIA App","NVIDIA App ");
            Versioned("NVIDIA 图形驱动程序","NVIDIA 图形驱动程序 ");
            Versioned("PyCharm","PyCharm ");
            Versioned("WPS Office","WPS Office (");
            if(resolve!=null)companionApps["DaVinci Resolve"]=resolve;
            if(qq!=null)companionApps["QQ音乐"]=qq;
        }
        internal static bool IsPrivateData(string path)
        {
            if (FilePolicy.ShaderData(path)) return true;
            string[] folders=path.Split('\\');
            return folders.Any(x=>Kind.Is(x,"xwechat") || Kind.Is(x,"QQ") || Kind.Is(x,"QQEX") || Kind.Is(x,"WeType") ||
                Kind.Is(x,"aclos-highlight") || Kind.Is(x,"LocalHistory") || Kind.Is(x,"sdkdata") || Kind.Is(x,"Endfield") ||
                Kind.Is(x,"WindowsApps") || Kind.Is(x,"xwechat_files") || Kind.Is(x,"Tencent Files") || Kind.Is(x,"WeChat Files") ||
                Kind.Is(x,".codex") || Kind.Is(x,".workbuddy") || Kind.Is(x,".dsh") || Kind.Is(x,".ssh") ||
                Kind.Is(x,".gnupg") || Kind.Is(x,".aws") || Kind.Is(x,".azure") || Kind.Is(x,"User Data") ||
                Kind.Is(x,".gemini") || Kind.Is(x,".config") || Kind.Is(x,".kube") || Kind.Is(x,"Credentials") || Kind.Is(x,"Login Data") || Kind.Is(x,"Vault"));
        }
        // 只依据目录结构、专用程序和已安装产品匹配。聊天库、模型、离线媒体不进入清理规则。
        private bool Companion(FolderFacts f,FolderFacts parent,List<IndexedChild> rows,Ownership known)
        {
            var above=parent.Boundary;
            if(known!=null || above?.Category is Kind.Shared or Kind.System or Kind.Game or Kind.Project ||
               above?.Reason.StartsWith("人工",StringComparison.Ordinal)==true)return false;
            string name=f.Name,ancestor=parent.Name;
            bool Is(string value)=>Kind.Is(name,value);
            bool Parent(string value)=>Kind.Is(ancestor,value);
            bool Folder(string leaf)=>rows.Any(c=>c.Folder && Kind.Is(c.Name,leaf));
            bool File(string leaf)=>rows.Any(c=>!c.Folder && Kind.Is(c.Name,leaf));
            bool Link(string product,string role,string evidence,bool protect=true,bool requireInstalled=false)
            {
                companionApps.TryGetValue(product,out var app);
                if(requireInstalled && app==null)return false;
                if(above!=null && above.Category==Kind.App && above.Owner!=(app?.Id??"local-app:"+product))return false;
                f.Boundary=Identify(f,Kind.App,app?.Name??product,app?.Id??"local-app:"+product,role,evidence);
                f.Protect=protect;return true;
            }
            if(above?.Category==Kind.App)
            {
                if(above.Role is "聊天与用户资料" or "消息数据库" or "聊天附件" or "聊天缓存（只读）")
                {
                    if(Is("msg")||Is("file")||Is("FileRecv")||Is("resource"))f.Boundary=above.AsRole("聊天附件");
                    else if(Is("db_storage")||Is("db"))f.Boundary=above.AsRole("消息数据库");
                    else if(Is("cache"))f.Boundary=above.AsRole("聊天缓存（只读）");
                    return true;
                }
                if(above.Role is "本机工作数据" or "会话与用户资料" or "模型资源" or "扩展组件" or "依赖包存储" or "开发运行环境")
                {
                    if(Is("sessions")||Is("profiles"))f.Boundary=above.AsRole("会话与用户资料");
                    else if(Is("skills")||Is("plugins")||Is("extensions"))f.Boundary=above.AsRole("扩展组件");
                    else if(Is("cache")||Is("caches"))f.Boundary=above.AsRole("应用缓存（只读）");
                    else if(Is("models")||name.EndsWith("-models",StringComparison.OrdinalIgnoreCase))f.Boundary=above.AsRole("模型资源");
                    return true;
                }
                return false;
            }
            bool IsUnder(string area)=>f.Path.IndexOf(area,StringComparison.OrdinalIgnoreCase)>=0;
            if(Is("Temp") && (Ntfs.Same(parent.Path,Discovery.Local)||Ntfs.Same(f.Path,Path.GetTempPath().TrimEnd('\\'))))
            {
                f.Boundary=Identify(f,Kind.System,"当前账户临时目录","system:temp","临时目录（仅计量）","当前账户标准临时目录，含运行中资料，不能按分类直接清理");
                f.Protect=true;return true;
            }
            if(Is("ms-playwright") && Ntfs.Same(parent.Path,Discovery.Local) && Folder(".links") &&
                rows.Any(x=>x.Folder && (x.Name.StartsWith("chromium-",StringComparison.OrdinalIgnoreCase) ||
                    x.Name.StartsWith("firefox-",StringComparison.OrdinalIgnoreCase) || x.Name.StartsWith("webkit-",StringComparison.OrdinalIgnoreCase))))
                return Link("Playwright","浏览器运行环境","Playwright 浏览器与本地依赖目录");
            if(Is("HYP") && Parent("miHoYo") && IsUnder(@"\AppData\Roaming\miHoYo\") && rows.Any(c=>c.Folder))
                return Link("米哈游启动器","平台组件","米哈游启动器漫游资料及登记",true,true);
            if(Is("@deepseek-aidsh-desktop-updater") && Ntfs.Same(parent.Path,Discovery.Local) && File("installer.exe") && Folder("pending"))
                return Link("DeepSeek Harness","更新包","本机 DeepSeek Harness 更新程序与暂存包",true,true);
            if(Is("WhaleChat") && Ntfs.Same(parent.Path,Discovery.Local) && Folder("WebView") && Folder("media"))
                return Link("WhaleChat","本机工作数据","应用专用 WebView 与媒体资料目录，个人数据只读保护");
            if(Is("Office") && Parent("Microsoft") && IsUnder(@"\AppData\Local\Microsoft\") && Folder("SolutionPackages") && Folder("16.0"))
                return Link("Microsoft Office","扩展组件","Office 版本目录和解决方案包");
            if(Is("NVIDIA App") && Parent("NVIDIA Corporation") &&
                ((Folder("CEF") && (Folder("NvContainer")||Folder("NvBackend")||Folder("MessageBus"))) ||
                 Folder("CefCache")&&Folder("NvAccount")))
                return Link("NVIDIA App","应用数据","NVIDIA App 组件与已安装客户端",true,true);
            if(Is("Lenovo") && (Ntfs.Same(parent.Path,Discovery.Common)||Ntfs.Same(parent.Path,Discovery.Local)) &&
               Folder("ImController") && Folder("devicecenter"))
                return Link("Lenovo 设备服务","设备组件","联想设备中心及硬件管理组件");
            if(Is("Chrome") && Parent("Google") && IsUnder(@"\AppData\Local\Google\") && Folder("User Data"))
                return Link("Google Chrome","用户资料","Chrome 专属配置、资料与浏览器状态");
            if(Is("Edge") && Parent("Microsoft") && IsUnder(@"\AppData\Local\Microsoft\") && Folder("User Data"))
                return Link("Microsoft Edge","用户资料","Edge 专属配置、资料与浏览器状态");
            if(Is("GoogleUpdater") && Parent("Google") && (IsUnder(@"\AppData\Local\Google\")||IsUnder(@"\Program Files (x86)\Google\")) &&
               rows.Any(c=>c.Folder && Version.TryParse(c.Name,out _)))
                return Link("Google 更新服务","更新组件","Google 版本化更新服务");
            if(Is("DXCache") || Is("GLCache") || Is("ComputeCache") || Is("OptixCache"))
            {
                if(Parent("NVIDIA") && (Ntfs.Under(f.Path,Discovery.Local) ||
                    f.Path.IndexOf(@"\AppData\LocalLow\NVIDIA\",StringComparison.OrdinalIgnoreCase)>=0 ||
                    f.Path.IndexOf(@"\AppData\Local\NVIDIA\",StringComparison.OrdinalIgnoreCase)>=0) &&
                   rows.Any(x=>!x.Folder && Path.GetExtension(x.Name).ToLowerInvariant() is ".nvph" or ".bin" or ".toc" or ".nvgl" or ".nvcache" or ".nvdrs"))
                    return Link("NVIDIA 图形驱动程序","着色器缓存（只读）","NVIDIA 本地驱动目录与图形缓存文件结构吻合");
            }
            if(Is("NVIDIA App") && Parent("NVIDIA Corporation") && Folder("UpdateFramework") && Ntfs.Under(f.Path,Discovery.Common))
                return Link("NVIDIA App","驱动更新组件","NVIDIA 官方更新框架及安装登记",true,true);
            if(Is("models") && Parent("NGX") && f.Path.IndexOf(@"\ProgramData\NVIDIA\NGX\",StringComparison.OrdinalIgnoreCase)>=0)
                return Link("NVIDIA 图形驱动程序","模型资源","NVIDIA NGX 专用模型目录",true,true);
            if(Is("DoubaoWork") && Folder("Application") && Folder("User Data"))
                return Link("豆包工作","应用数据","豆包工作客户端与独立用户数据",true,true);
            if(Is("antigravity") && Parent(".gemini") && Folder("brain") && Folder("conversations"))
                return Link("Antigravity","本机工作数据","Antigravity 会话与工作目录，个人资料只读保护");
            if(Is("whisper") && Parent(".cache") && rows.Any(x=>x.Folder && x.Name.StartsWith("models--",StringComparison.OrdinalIgnoreCase)))
                return Link("Whisper","模型资源","语音识别的本机模型缓存");
            if((Is("dotnet")||Is(".dotnet")) && File("dotnet.exe") && Folder("host") && Folder("shared"))
                return Link("Microsoft .NET","开发运行环境",".NET 主程序、宿主及共享运行库");
            if(Is("WSL") && (Parent("Program Files") || Parent("Program Files (x86)")) && File("wsl.exe") && (File("wslservice.exe")||File("wslg.exe")))
                return Link("Windows Subsystem for Linux","系统组件","WSL 程序与服务组件");
            if(Is("Package Cache") && Ntfs.Same(parent.Path,Discovery.Common) && rows.Any(x=>x.Folder && x.Name.StartsWith("{")))
            {
                f.Boundary=Identify(f,Kind.System,"Windows 安装程序缓存","system:package-cache","安装维护组件","系统安装维护位置，只读保护");
                f.Protect=true;return true;
            }
            if(Is("WeGame") && Parent("Tencent") && Folder("config") && (Folder("CloudGame")||Folder("login_pic")))
                return Link("WeGame","应用数据","游戏平台配置与运行组件",true,true);
            if(Is("QQMusic") && Parent("Tencent") && Folder("mmkv") && (Folder("Pic")||Folder("log")))
                return Link("QQ音乐","应用数据","腾讯音乐本机配置与组件",true,true);
            if(Is("wps") && Parent("Kingsoft") && Folder("addons") && Folder("startup"))
                return Link("WPS Office","扩展组件","金山办公启动与插件结构",true,true);
            if(Is("fenbi-student") && File("fenbi-student.exe") && Folder("resources"))
                return Link("粉笔","应用本体","粉笔主程序与配套资源");
            if(Is("Tool") && Parent("MTool") && File("MTool.exe") && Folder("loaders"))
                return Link("MTool","应用本体","独立工具及其运行环境");
            if(name.StartsWith("MaaNTE-",StringComparison.OrdinalIgnoreCase) && File("MaaNTE.exe") && Folder("maafw"))
                return Link("MaaNTE","便携应用","压缩包解出的独立主程序和配套运行环境");
            if(Is("xwechat_files") && Folder("all_users") && rows.Any(x=>x.Folder && x.Name.StartsWith("wxid_",StringComparison.OrdinalIgnoreCase)))
                return Link("微信","聊天与用户资料","微信账户数据结构，个人资料只读保护",true,true);
            if(Is("Tencent Files") && Parent("QQ Files") && rows.Any(x=>x.Folder && x.Name.Length is >=5 and <=14 && x.Name.All(char.IsDigit)))
                return Link("QQ","聊天与用户资料","QQ 账户资料目录与本机安装登记，个人资料只读保护",true,true);
            if(Parent("versions") && File("QQNT.dll") && Folder("resources"))
                return Link("QQ","版本组件","QQNT 主组件和配套资源",true,true);
            if(Is("QQMusicCache") && Folder("downloadproxyNew") && (Folder("QQMusicPicture")||Folder("WebkitCache")||Folder("VideoCache")))
                return Link("QQ音乐","音乐缓存候选","QQ 音乐专用组件与目录结构。歌曲、离线媒体和未知内容分别核对。",true,true);
            if(Parent("DaVinci-Shared") && Is("Support") && Folder("plugins") && Folder("Extras"))
                return Link("DaVinci Resolve","共享支持组件","DaVinci 专用支持目录与插件、附加组件",true,true);
            if(File("Resolve.exe") && Folder("Plugins") && (Folder("Electron") || File("libaf.dll")))
                return Link("DaVinci Resolve","应用本体","Resolve 主程序及配套插件、运行库");
            if(Is("nodejs") && File("node.exe") && Folder("node_modules") && (File("npm.cmd")||File("npx.cmd")))
                return Link("Node.js","开发运行环境","Node.js 可执行文件、包管理器和依赖目录");
            if(Parent(".pnpm-store") && name.Length>=2 && name[0]=='v' && name.Skip(1).All(char.IsDigit) && (Folder("files")||Folder("index")))
                return Link("pnpm","依赖包存储","pnpm 版本化公共依赖目录");
            if(Is(".gradle") && Folder("caches") && (Folder("wrapper") || Folder("daemon")))
                return Link("Gradle","开发运行环境","Gradle 版本管理和本地依赖结构");
            if(Is("huggingface") && Parent(".cache") && (Folder("hub")||Folder("xet")))
                return Link("Hugging Face","模型资源","专用模型仓库目录，可能含本机唯一的模型数据");
            if(Is(".workbuddy") && Folder("sessions") && (Folder("app")||Folder("skills")))
                return Link("WorkBuddy","本机工作数据","WorkBuddy 本机工作目录和会话，个人资料只读保护");
            if(Is(".dsh") && Folder("profiles") && Folder("sessions") && Folder("plugins"))
                return Link("DeepSeek Harness","本机工作数据","DeepSeek Harness 账户与扩展位置，个人资料只读保护",true,true);
            if(name.StartsWith("WorkBuddy",StringComparison.OrdinalIgnoreCase) && Folder("llm-models") && (Folder("whisper-models")||Folder("mt-models")))
                return Link("WorkBuddy","模型资源","WorkBuddy 语言与转录模型目录",true,true);
            if(Parent("WorkBuddy Files") && (Folder(".workbuddy") || File(".workbuddy")))
            {
                companionApps.TryGetValue("WorkBuddy",out var app);
                f.Boundary=Identify(f,Kind.Project,name,"project:"+f.Key,"工作区资料","WorkBuddy 工作区及专用标记，保留独立工程和交付物",app);
                return true;
            }
            if(Parent("JetBrains") && name.StartsWith("PyCharm",StringComparison.OrdinalIgnoreCase) &&
                (Folder("system") || (Folder("extensions")&&Folder("plugins"))))
                return Link("PyCharm","开发工具数据","JetBrains 版本目录及系统或扩展组件");
            if(File("blender.exe") && (File("blender-launcher.exe")||rows.Any(x=>x.Folder && Version.TryParse(x.Name,out _))))
                return Link("Blender","应用本体","Blender 主程序与配套版本目录");
            return false;
        }
    }
}
