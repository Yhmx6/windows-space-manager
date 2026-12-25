using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SpaceManager
{
    // 仅向离线图标线程提供经识别的安装根。任何返回值都不能充当程序关联、启动或文件操作依据。
    internal sealed class ArtworkRoot
    {
        internal string Path,Volume;
        internal string Stamp=>Path+"|"+Volume;
    }
    internal static class InstalledArtwork
    {
        internal static ArtworkRoot[] Roots(Installed app,Snapshot snapshot)
        {
            if(app==null || app.Offline || snapshot==null || !string.IsNullOrEmpty(app.PackageFamily)
                || !string.IsNullOrEmpty(app.SteamId))return Array.Empty<ArtworkRoot>();
            return app.Roots.Where(r=>!r.Manual && !r.Historical && !r.RequiresReview && r.Role is "应用本体" or "游戏本体" &&
                    Ntfs.IsDrivePath(r.Path) && r.Path.Length>3 && !FilePolicy.ShaderData(r.Path) &&
                    !Discovery.General.Any(x=>Ntfs.Same(r.Path,x)) && !Ntfs.Inside(r.Path,Discovery.Windows) &&
                    snapshot.Drive(r.VolId)?.Supported==true && Ntfs.Same(snapshot.Drive(r.VolId).Root,Ntfs.Root(r.Path)))
                .GroupBy(x=>x.Path,Info.CI).Take(3).Select(g=>new ArtworkRoot{Path=g.Key,Volume=g.First().VolId}).ToArray();
        }
        private static readonly string[] Sections={"","bin","bin64",@"bin\x64","x64","Application",@"Binaries\Win64","Client"};
        private static readonly string[] Tools={"helper","updater","installer","welcome","uninstall","reporter","service","daemon","handler","diagnostic","updatetool","splash","crash","redist","webview","patcher"};
        private static string Name(string s)=>ProductArtwork.NormalizeName(Regex.Replace((s??"").Trim(),
            @"(?i)(?:\s*[\(\[]?(?:x64|x86|32-bit|64-bit)[\)\]]?|\s+v?\d+\.\d+(?:\.\d+){0,3})$",""));
        private static string Vendor(string s)=>ProductArtwork.NormalizeName(Regex.Replace(s??"",
            @"(?i)\b(incorporated|corporation|company|inc|corp|llc|ltd|limited|pty|co|gmbh)\b\.?",""));
        internal static int Score(string title,string publisher,string file,string product,string description,
            string company,string original,bool shortcut)
        {
            if(string.IsNullOrWhiteSpace(file)||ProductArtwork.Ignore(file) ||
               ProductArtwork.NotGameClient(title,file) && ProductCatalog.IsGame(ProductCatalog.Hint(title)))return 0;
            var name=Name(title);var stem=Name(Path.GetFileNameWithoutExtension(file));
            if(name.Length<2 || stem.Length<2 || Tools.Any(x=>stem.EndsWith(x,StringComparison.Ordinal)))return 0;
            string vendor=Vendor(publisher), maker=Vendor(company);
            bool vendorOk=vendor.Length>1 && vendor==maker;
            if(vendor!="" && maker!="" && !vendorOk)return 0;
            bool productOk=Name(product)==name,descOk=Name(description)==name,exact=stem==name;
            bool alias=stem.Length>=5 && (name.EndsWith(stem,StringComparison.Ordinal)||name.StartsWith(stem,StringComparison.Ordinal));
            bool actual=string.IsNullOrEmpty(original)||Info.CI.Equals(Path.GetFileName(original),file);
            if(!actual && !shortcut && !exact)return 0;
            // 缩写要同时得到文件名、内部原名、产品与说明支持，不能只靠首字母猜。
            var capitals=new string((title??"").Where(char.IsUpper).ToArray()).ToLowerInvariant();
            if(actual && !string.IsNullOrEmpty(original) && capitals.Length>=4 && capitals==stem &&
                Name(product)==stem && Name(description)==stem && (shortcut||vendorOk))return 115;
            if(productOk && stem.EndsWith("tray",StringComparison.Ordinal) && (description??"").EndsWith(" Tray",StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrEmpty(vendor) && maker==name+"com" && actual)return 102;
            if(!productOk && !descOk && !(shortcut && exact && string.IsNullOrEmpty(product)))return 0;
            if(!(exact || shortcut || vendorOk && descOk && (alias || productOk)))return 0;
            if(!vendorOk && !shortcut && !(exact && productOk && descOk))return 0;
            if(!descOk && !exact && !shortcut)return 0;
            return 100+(shortcut?10:0)+(exact?8:0)+(descOk?6:0)+(vendorOk?5:0)+(productOk?4:0)+(alias?2:0);
        }
        internal static IconCandidate Pick(IEnumerable<IconCandidate> matches,out bool ambiguous)
        {
            var choices=matches.GroupBy(x=>x.Key,Info.CI).Select(x=>x.OrderByDescending(i=>i.Rank).First())
                .OrderByDescending(x=>x.Rank).Take(2).ToArray();
            ambiguous=choices.Length>1 && choices[0].Rank==choices[1].Rank;
            return choices.Length==0||ambiguous?null:choices[0];
        }
        // 限定常见子目录和读取数量，不扫描任意数据目录。目标保留打开句柄并复核实际卷、实体和最终路径。
        internal static IconCandidate Find(string title,string publisher,ArtworkRoot[] roots,out string note)
        {
            note="";
            if(roots==null||roots.Length==0)return null;
            var found=new List<IconCandidate>();
            var inspected=new HashSet<string>(Info.CI);
            int entries=0;
            foreach(var root in roots)
            {
                try
                {
                    if(!Ntfs.Same(Ntfs.Normalize(root.Path),root.Path)||!Ntfs.SafeParents(root.Path,out _)||
                        Ntfs.VolumeAt(root.Path).Id!=root.Volume)continue;
                    using var anchor=Ntfs.Open(root.Path,Ntfs.ReadAttributes,Ntfs.ShareRead|Ntfs.ShareWrite);
                    if(!Ntfs.Same(Ntfs.FinalName(anchor),root.Path)||!Ntfs.Fact(anchor,root.Path).Folder)continue;
                    void Inspect(string path,bool link)
                    {
                        if(!Ntfs.Under(path,root.Path)||!Ntfs.IsDrivePath(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||
                            ProductArtwork.Ignore(path)||!inspected.Add(path) || !Ntfs.SafeParents(path,out _))return;
                        try
                        {
                            using var held=Ntfs.Open(path,Ntfs.ReadAttributes,Ntfs.ShareRead);
                            var fact=Ntfs.Fact(held,path);
                            if(fact.Folder||Ntfs.Indirect(fact.Flags)||fact.Size<=0||(fact.Flags&Ntfs.Encrypted)!=0 ||
                                !Ntfs.Same(Ntfs.FinalName(held),path) || fact.Key.Volume!=Ntfs.Fact(anchor,root.Path).Key.Volume)return;
                            var info=FileVersionInfo.GetVersionInfo(path);
                            int score=Score(title,publisher,Path.GetFileName(path),info.ProductName,info.FileDescription,
                                info.CompanyName,info.OriginalFilename,link);
                            if(score<=0)return;
                            found.Add(new IconCandidate{Path=path,Key=fact.TagKey,Volume=root.Volume,Changed=fact.Changed,Rank=score,
                                Source=link?"本机快捷方式与主程序信息":"安装目录与程序版本信息"});
                        }
                        catch(Exception ex)when(Discovery.Recoverable(ex)||ex is BadImageFormatException){}
                    }
                    foreach(var path in ShortcutArtwork.Targets(title,root.Path).Take(8))Inspect(path,true);
                    foreach(var section in Sections)
                    {
                        string dir=section==""?root.Path:Path.Combine(root.Path,section);
                        if(!Ntfs.SafeParents(dir,out _))continue;
                        try{
                            foreach(var path in Ntfs.Enumerate(dir))
                            {
                                if(++entries>2000||inspected.Count>=72){note="安装目录候选过多，请手动核对";return null;}
                                if(!path.Directory && !path.Indirect && path.Path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                                    Inspect(path.Path,false);
                            }
                        }catch(Exception e) when(Discovery.Recoverable(e)){}
                    }
                }
                catch(Exception ex)when(Discovery.Recoverable(ex)){note="安装位置不可读或身份已变化";}
            }
            var result=Pick(found,out bool ambiguous);
            if(ambiguous)note="有多个相同优先级的本机程序，请手动选择";
            else if(result==null && note=="")note="安装目录没有与产品身份相符的程序资源";
            return result;
        }
    }
}
