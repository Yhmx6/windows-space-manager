using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceManager
{
    // 登记项匹配采用完整产品别名。目录名只是线索，文件树分类还须通过独立的结构检查。
    internal static class ProductCatalog
    {
        internal const string Brown="BrownDust2", Music="网易云音乐", Hyper="鹰角启动器", Nte="异环", Silver="白银之城";
        internal const string Endfield="明日方舟：终末地", Arknights="明日方舟", MiHoYo="米哈游启动器",
            Zenless="绝区零", Genshin="原神", StarRail="崩坏：星穹铁道";
        private static readonly Dictionary<string,string> Aliases=new Dictionary<string,string>(Info.CI)
        {
            ["明日方舟：终末地"]=Endfield,["明日方舟:终末地"]=Endfield,["终末地"]=Endfield,["Arknights Endfield"]=Endfield,
            ["Arknights: Endfield"]=Endfield,["Endfield"]=Endfield,["Endfield Game"]=Endfield,
            ["明日方舟"]=Arknights,["Arknights"]=Arknights,["Arknights Game"]=Arknights,
            ["miHoYo Launcher"]=MiHoYo,["米哈游启动器"]=MiHoYo,["HoYoPlay"]=MiHoYo,
            ["绝区零"]=Zenless,["Zenless Zone Zero"]=Zenless,["ZenlessZoneZero Game"]=Zenless,["ZenlessZoneZero"]=Zenless,
            ["原神"]=Genshin,["Genshin Impact"]=Genshin,["Genshin Impact Game"]=Genshin,["YuanShen"]=Genshin,
            ["崩坏：星穹铁道"]=StarRail,["崩坏:星穹铁道"]=StarRail,["Honkai: Star Rail"]=StarRail,["Star Rail Games"]=StarRail,
            ["BrownDust2"]=Brown,["Browndsut2"]=Brown,["BrownDust II"]=Brown,["BrownDustII"]=Brown,
            ["Brown Dust II"]=Brown,["Brown Dust 2"]=Brown,["BrownDust 2"]=Brown,["棕色尘埃2"]=Brown,["棕色塵埃2"]=Brown,
            ["BrownDust2Starter"]=Brown,["网易云音乐"]=Music,["CloudMusic"]=Music,["NetEase Cloud Music"]=Music,
            ["鹰角启动器"]=Hyper,["鹰角网络启动器"]=Hyper,["Hypergryph Launcher"]=Hyper,["HypergryphLauncher"]=Hyper,
            ["异环"]=Nte,["異環"]=Nte,["Neverness To Everness"]=Nte,["NevernessToEverness"]=Nte,
            ["NTELauncher"]=Nte,["白银之城"]=Silver,["白銀之城"]=Silver,["Silver Palace"]=Silver,
            ["SilverPalace"]=Silver,["SilverPalaceLauncherCN"]=Silver,["SilverPalaceLauncher"]=Silver
        };
        internal static bool IsGame(string name)=>name is Brown or Hyper or Nte or Silver or Endfield or Arknights or MiHoYo or Zenless or Genshin or StarRail;
        internal static bool IsClientName(string name)
        {
            if(string.IsNullOrEmpty(name))return false;
            if(Aliases.TryGetValue(name,out var id) && id==Brown)return true;
            const string prefix="BrownDust2_";
            return name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && name.Length>prefix.Length && name.Length<=prefix.Length+14 &&
                   name.Skip(prefix.Length).All(c=>c>='0' && c<='9');
        }
        internal static string Hint(string name)
        {
            if(string.IsNullOrEmpty(name))return null;
            if(Aliases.TryGetValue(name,out var value))return value;
            if(IsClientName(name) || Kind.Is(name,"Gamfs_BrownDust II") || Kind.Is(name,"Gamfs_BrownDust2"))return Brown;
            return null;
        }
        internal static string Registered(Installed app)
        {
            if(app==null || !string.IsNullOrEmpty(app.SteamId))return null;
            string name=(app.Name??"").Trim(),issuer=app.Publisher??"";
            string exe=Path.GetFileName(app.Exe??"");
            if(Aliases.TryGetValue(name,out var wanted))
            {
                if(!app.OnlyManual || MatchesProgram(wanted,exe,issuer))return wanted;
            }
            foreach(string id in new[]{Brown,Music,Hyper,Nte,Silver})
                if(MatchesProgram(id,exe,issuer))return id;
            return null;
        }
        private static bool MatchesProgram(string id,string exe,string publisher)
        {
            bool From(string part)=>publisher.IndexOf(part,StringComparison.OrdinalIgnoreCase)>=0;
            return id switch{
                Brown=>(Kind.Is(exe,"BrownDust2Starter.exe")||Kind.Is(exe,"BrownDust II.exe"))&&From("Neowiz"),
                Music=>Kind.Is(exe,"cloudmusic.exe")&&(From("网易")||From("NetEase")),
                Nte=>Kind.Is(exe,"NTELauncher.exe")&&(From("Perfect World")||From("完美世界")),
                Silver=>Kind.Is(exe,"SilverPalaceClient.exe") && (From("HappyElements")||From("Elementa")),
                Hyper=>Kind.Is(exe,"Launcher.exe")&&(From("Hypergryph")||From("鹰角")),
                _=>false};
        }
        internal static bool Affects(string name)=>ClientCode(name)!=null || Hint(name)!=null || Kind.Is(name,"cloudmusic.exe") || Kind.Is(name,"cloudmusic.dll") ||
            Kind.Is(name,"NTELauncher.exe") || Kind.Is(name,"UnityPlayer.dll") || Kind.Is(name,"SilverPalaceClient.exe") ||
            Kind.Is(name,"BrownDust II.exe") || Kind.Is(name,"BrownDust2.exe") || Kind.Is(name,"Launcher.exe") ||
            name.EndsWith(".uc",StringComparison.OrdinalIgnoreCase) || name.EndsWith(".uc!",StringComparison.OrdinalIgnoreCase);

        internal static string ClientCode(string file)=>file?.ToLowerInvariant() switch
        {
            "endfield.exe"=>Endfield,"arknights.exe"=>Arknights,"zenlesszonezero.exe"=>Zenless,
            "yuanshen.exe" or "genshinimpact.exe"=>Genshin,"starrail.exe"=>StarRail,_=>null
        };
        internal static string Platform(string game)=>game switch
        {
            Endfield or Arknights=>Hyper,
            Zenless or Genshin or StarRail=>MiHoYo,
            _=>null
        };
        internal static string Role(string product)=>product switch{
            Hyper or MiHoYo or Brown=>"游戏启动器",Nte or Silver or Arknights or Endfield or Zenless or Genshin or StarRail=>"游戏本体",Music=>"音乐播放器",_=>"应用本体"};
    }

    internal sealed partial class LocalClassifier
    {
        private readonly Dictionary<string,Installed> products=new Dictionary<string,Installed>(Info.CI);
        private readonly HashSet<string> ambiguous=new HashSet<string>(Info.CI);
        private void IndexProducts()
        {
            foreach(var a in apps.Values.Where(a=>!a.Offline))
            {
                var product=ProductCatalog.Registered(a);
                if(product==null || ambiguous.Contains(product))continue;
                if(products.ContainsKey(product)){ambiguous.Add(product);products.Remove(product);}
                else products.Add(product,a);
            }
        }
        private static bool ResourceKey(string name)=>name.Length==32 && name.All(c=>c>='0'&&c<='9' || c>='a'&&c<='f' || c>='A'&&c<='F');
        private static bool MusicCacheFile(string name)=>name.EndsWith(".uc",StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".uc!",StringComparison.OrdinalIgnoreCase) || name.EndsWith(".uc.idx",StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".uc.info",StringComparison.OrdinalIgnoreCase);
        private bool DetectProduct(FolderFacts f,FolderFacts parent,List<IndexedChild> children,Ownership known)
        {
            if(known!=null || parent.Boundary?.Owner=="internal:qa-fixtures" || parent.Boundary?.Category is Kind.Project or Kind.Shared or Kind.System ||
                parent.Boundary?.Reason.StartsWith("人工",StringComparison.Ordinal)==true)return false;
            string name=f.Name;
            bool Has(string n,bool folder=false)=>children.Any(c=>c.Folder==folder&&Kind.Is(c.Name,n));
            bool Registered(string product)=>products.ContainsKey(product);
            bool Assign(string product,string role,string why,bool protect=true)
            {
                if(ambiguous.Contains(product))return false;
                products.TryGetValue(product,out var app);
                if(parent.Boundary is { } prior && prior.Category is Kind.App or Kind.Game && prior.Owner!=app?.Id &&
                    prior.Owner!="product:"+product)return false;
                string kind=ProductCatalog.IsGame(product)?Kind.Game:Kind.App;
                if(app!=null)kind=AppPurpose.Resolve(app,preferences.TryGetValue(app.Id,out var pref)?pref:null).Name;
                f.Protect=protect;
                f.Boundary=Identify(f,kind,app?.Name??product,app?.Id??"product:"+product,role,why);
                return true;
            }
            var hint=ProductCatalog.Hint(name);
            if(hint==ProductCatalog.Brown)
            {
                if(Kind.Is(parent.Name,"Gamfs") && Has("SoundData",true) && (Has("com.unity.addressables",true)||Has("VideoData",true)) && Registered(hint))
                    return Assign(hint,"游戏附属数据","Gamfs 目录、BrownDust2 登记与专用音画资源");
                if(Kind.Is(name,"Gamfs_BrownDust II") || Kind.Is(name,"Gamfs_BrownDust2"))
                {
                    // 资源目录使用内容标识作为子目录名，不能用一个普通的同名文件夹推断整棵树。
                    if(Registered(hint) && children.Count(c=>c.Folder && ResourceKey(c.Name))>=2)
                        return Assign(hint,"游戏资源","BrownDust2 登记与 Gamfs 资源库结构一致");
                }
                else if((Has("BrownDust II.exe")||Has("BrownDust2.exe")) && Has("UnityPlayer.dll") &&
                    (Has("BrownDust II_Data",true)||Has("BrownDust2_Data",true)))
                    return Assign(hint,"游戏本体","BrownDust2 客户端、Unity 运行库和配套数据目录");
                else if(Has("BrownDust2Starter.exe") && Registered(hint))
                    return Assign(hint,"游戏启动器","BrownDust2 启动程序和登记匹配");
            }
            if(hint==ProductCatalog.Music && Has("cloudmusic.exe") && (Has("cloudmusic.dll") ||
                products.TryGetValue(hint,out var client) && Ntfs.Same(client.Exe,Ntfs.Combine(f.Path,"cloudmusic.exe"))))
                return Assign(hint,"音乐播放器","网易云音乐主程序与安装组件或登记位置匹配");
            if(Kind.Is(name,"Cache") && ProductCatalog.Hint(parent.Name)==ProductCatalog.Music && Registered(ProductCatalog.Music) &&
               children.Any(c=>!c.Folder && MusicCacheFile(c.Name)))
                return Assign(ProductCatalog.Music,"音乐缓存（只读）","网易云音乐登记、专用缓存位置与音频缓存格式吻合");
            if(hint==ProductCatalog.Nte && Has("NTELauncher.exe") && (Has("hd",true) || Has("NTELauncher",true)))
                return Assign(hint,"游戏本体","异环专用启动器与客户端目录");
            if(hint==ProductCatalog.Hyper && Has("Launcher.exe") && Has("games",true))
                return Assign(hint,"游戏启动器","鹰角启动器与内置游戏库");
            if(hint==ProductCatalog.Silver && (Has("SilverPalaceClient.exe") && Has("Engine",true) ||
                Has("Launcher.exe") && Has("Silver Palace",true)))
                return Assign(hint,"游戏本体","白银之城专用客户端和引擎结构");
            if(parent.Boundary is {Category:Kind.Game} game)
            {
                if(Kind.Is(name,"NTELauncher") && ProductCatalog.Hint(parent.Name)==ProductCatalog.Nte)
                {f.Boundary=game.AsRole("游戏启动器");return true;}
            }
            return false;
        }
        private static Ownership MusicRole(FolderFacts dir,IndexedChild file,Ownership current)
        {
            if(current==null || current.Role!="音乐缓存（只读）" || !current.Reason.StartsWith("网易云音乐",StringComparison.Ordinal))return null;
            string suffix=Path.GetExtension(file.Name);
            if(MusicCacheFile(file.Name) || Kind.Is(suffix,".idx") || Kind.Is(suffix,".info"))return current;
            if(Media.Contains(suffix) || Kind.Is(suffix,".ncm") || Kind.Is(suffix,".ncm2"))
                return new Ownership{Category=Kind.Media,Title="网易云音乐 · 歌曲与离线资料",Role="歌曲与离线资料",
                    Owner="songs:"+current.Owner,Origin=current.Origin,Reason="音乐文件与缓存分别展示，不能自动回收。",Related=current.Owner};
            return new Ownership{Category=Kind.Pending,Title="网易云音乐 · 待核对",Role="归属不明",Owner="music-unknown:"+dir.Key,
                Origin=dir.Path,Reason="缓存目录中存在非标准文件，保留待核对。",Related=current.Owner};
        }
    }
}
