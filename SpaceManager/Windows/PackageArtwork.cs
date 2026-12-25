using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;

namespace SpaceManager
{
    // 程序包的显示资源只用于绘制。禁止绝对路径、外部解析、未登记位置与跨包猜测。
    internal sealed class ManifestArtwork
    {
        internal bool Ambiguous;
        internal string Reason = "";
        internal List<IconCandidate> Files = new List<IconCandidate>();
    }

    internal static class PackageArtwork
    {
        internal static ManifestArtwork LookUp(string family,string title,string version,string[] locations,int pixels,bool wholePackage=false,bool dark=false)
        {
            var result=new ManifestArtwork();
            if(!ShellArtwork.IsId(family+"!App"))return result;
            string[] roots=locations??Array.Empty<string>();
            if(roots.Length==0)
                roots=PackageCatalog.Current(CancellationToken.None,family).Entries
                    .Where(p=>p.Role=="应用包").Select(p=>p.Location).Distinct(Info.CI).ToArray();
            if(roots.Length!=1)
            {
                result.Ambiguous=roots.Length>1;
                result.Reason=result.Ambiguous?"有多个安装版本，未强行匹配":"未找到本机登记包";
                return result;
            }
            return Read(roots[0],family,title,version,pixels,wholePackage,dark);
        }

        internal static ManifestArtwork Read(string root,string family,string title,string version,int pixels,bool wholePackage=false,bool dark=false)
        {
            var result=new ManifestArtwork();
            try
            {
                string path=Ntfs.Normalize(root);
                int separator=family.LastIndexOf('_');
                string leaf=Path.GetFileName(path);
                if (!Ntfs.Same(path,root) || separator<=0 || !Ntfs.SafeParents(path,out _) ||
                    !Kind.Is(Path.GetFileName(Path.GetDirectoryName(path)),"WindowsApps") ||
                    !leaf.StartsWith(family.Substring(0,separator)+"_",StringComparison.OrdinalIgnoreCase) ||
                    !leaf.EndsWith(family.Substring(separator),StringComparison.OrdinalIgnoreCase))
                {result.Reason="包族与资源位置不一致";return result;}
                using var directory=Ntfs.Open(path);
                if(!Ntfs.Same(Ntfs.FinalName(directory),path) || !Ntfs.Fact(directory,path).Folder)return result;
                string xml=Path.Combine(path,"AppxManifest.xml");
                if(!Ntfs.SafeParents(xml,out _)) {result.Reason="无法读取应用包清单";return result;}
                using var h=Ntfs.Open(xml,Ntfs.ReadData,Ntfs.ShareRead);
                var f=Ntfs.Fact(h,xml);
                if(f.Folder || f.Size<32 || f.Size>2097152 || !Ntfs.Same(Ntfs.FinalName(h),xml))return result;
                using var file=new FileStream(h,FileAccess.Read);
                using var reader=XmlReader.Create(file,new XmlReaderSettings
                {
                    DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2097152,IgnoreComments=true
                });
                var manifest=new XmlDocument{XmlResolver=null};
                manifest.Load(reader);
                var id=manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Identity']") as XmlElement;
                if(id==null || !Kind.Is(id.GetAttribute("Name"),family.Substring(0,separator)) ||
                   !Version.TryParse(id.GetAttribute("Version"),out var actual) ||
                   !leaf.StartsWith(id.GetAttribute("Name")+"_"+actual+"_",StringComparison.OrdinalIgnoreCase) ||
                   !string.IsNullOrEmpty(version) && !Kind.Is(version,actual.ToString()))
                {result.Reason="清单身份或版本已变化";return result;}
                var apps=manifest.SelectNodes("/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application']")
                    .OfType<XmlElement>().Take(129).ToList();
                if(apps.Count>128){result.Ambiguous=true;result.Reason="包内入口过多，无法唯一匹配";return result;}
                var candidates=apps.Select(x=>new
                {
                    Id=x.GetAttribute("Id"),
                    Visual=x.SelectSingleNode("./*[local-name()='VisualElements']") as XmlElement
                }).Where(x=>x.Visual!=null && ShellArtwork.IsId(family+"!"+x.Id)).ToArray();
                string bundle=null;
                if(apps.Count>1)
                {
                    // 只在确定为整包记录时，优先显示在开始菜单中的主入口。单独的分享目标仍可按清单识别。
                    if(wholePackage)
                    {
                        var listed=candidates.Where(x=>!Kind.Is(x.Visual.GetAttribute("AppListEntry"),"none")).ToArray();
                        if(listed.Length>0)candidates=listed;
                    }
                    candidates=candidates.Where(x=> !string.IsNullOrWhiteSpace(title) &&
                        (Kind.Is(x.Visual.GetAttribute("DisplayName"),title) || Kind.Is(x.Id,title))).ToArray();
                    if(candidates.Length!=1)
                    {
                        // 只有整包条目可用包的统一标志。子入口歧义时仍不猜测。
                        var logos=manifest.SelectNodes("/*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='Logo']");
                        if(wholePackage && logos?.Count==1 && RelativeAsset(logos[0].InnerText))bundle=logos[0].InnerText;
                        else {result.Ambiguous=true;result.Reason="包内有多个入口，无法确定当前应用";return result;}
                    }
                }
                if(bundle==null && candidates.Length!=1){result.Reason="清单缺少唯一的可视入口";return result;}
                var visual=bundle==null?candidates[0].Visual:null;
                var seen=new HashSet<string>(Info.CI);
                foreach(string attr in bundle==null?new[]{"Square44x44Logo","Square150x150Logo","Logo"}:new[]{"StoreLogo"})
                {
                    string relative=bundle??visual.GetAttribute(attr);
                    if(!RelativeAsset(relative))continue;
                    var target=Ntfs.Normalize(Path.Combine(path,relative.Replace('/','\\')));
                    if(!Ntfs.Under(target,path))continue;
                    int accepted=0;
                    foreach(string choice in Variants(target,bundle!=null?50:attr=="Square150x150Logo"?150:44,pixels,dark))
                    {
                        if(!seen.Add(choice) || !Ntfs.Under(choice,path) || !Ntfs.SafeParents(choice,out _))continue;
                        try
                        {
                            using var resource=Ntfs.Open(choice);
                            var fact=Ntfs.Fact(resource,choice);
                            if(fact.Folder || fact.Size<=0 || fact.Size>4194304 || fact.Key.Volume!=f.Key.Volume ||
                                !Ntfs.Same(Ntfs.FinalName(resource),choice))continue;
                            result.Files.Add(new IconCandidate { Path=choice, Key=fact.TagKey, Changed=fact.Changed,
                                Source=bundle==null?"当前应用包清单":"应用包统一标志", Rank=135 });
                            if(++accepted>=3)break;
                        }
                        catch(Exception ex) when(Discovery.Recoverable(ex)){ /* 独立候选缺失或被锁时继续 */ }
                    }
                }
                if(result.Files.Count==0 && wholePackage && apps.Count==1 && visual!=null)
                {
                    // 部分精简包会把原 Assets 下的整组资源移到包根。同包的三个声明必须同时对应。
                    string store=manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='Logo']")?.InnerText;
                    var names=new[]{visual.GetAttribute("Square44x44Logo"),visual.GetAttribute("Square150x150Logo"),store};
                    if(names.All(x=>RelativeAsset(x) && Kind.Is(Path.GetDirectoryName(x.Replace('/','\\')),"Assets")) &&
                       !Ntfs.TryFlags(Path.Combine(path,"Assets"),out _))
                    {
                        var group=new List<IconCandidate>();
                        foreach(string leafName in names.Select(Path.GetFileName).Distinct(Info.CI))
                        {
                            string choice=Ntfs.Normalize(Path.Combine(path,leafName));
                            if(!Ntfs.Under(choice,path) || !Ntfs.SafeParents(choice,out _))break;
                            using var resource=Ntfs.Open(choice);
                            var fact=Ntfs.Fact(resource,choice);
                            if(fact.Folder || fact.Size<=0 || fact.Size>4194304 || fact.Key.Volume!=f.Key.Volume ||
                                !Ntfs.Same(Ntfs.FinalName(resource),choice))break;
                            group.Add(new IconCandidate {Path=choice,Key=fact.TagKey,Changed=fact.Changed,Source="应用包统一标志",Rank=133});
                        }
                        if(group.Count==3)result.Files.AddRange(group);
                    }
                }
                if(result.Files.Count==0){result.Ambiguous=bundle!=null;result.Reason="清单图标不存在或不可读取";}
            }
            catch(Exception ex) when(Discovery.Recoverable(ex) || ex is XmlException)
            {result.Reason="应用包资源受限或清单格式不受支持";}
            return result;
        }

        private static bool RelativeAsset(string value)
        {
            if(string.IsNullOrEmpty(value) || value.Length>256 || value.Trim()!=value || value.Contains(':') ||
                value.Contains('%') || value.Contains('/') && value.Contains('\\') || Path.IsPathRooted(value))return false;
            string ext=Path.GetExtension(value).ToLowerInvariant();
            if(ext is not (".png" or ".jpg" or ".jpeg"))return false;
            return value.Split('/','\\').All(p=>p.Length!=0 && !p.EndsWith(".") && !p.EndsWith(" ") &&
                p.IndexOfAny(Path.GetInvalidFileNameChars())<0);
        }

        internal static IEnumerable<string> Variants(string path,int baseSize,int desired,bool dark=false)
        {
            if(!Ntfs.IsDrivePath(path))yield break;
            string dir=Path.GetDirectoryName(path), ext=Path.GetExtension(path),stem=Path.GetFileNameWithoutExtension(path);
            if(stem.Length<1 || !Ntfs.SafeParents(dir,out _))yield break;
            var choices=new List<(string Path,int Size,int Rank)> { (path,baseSize,4) };
            foreach(int pct in new[]{100,125,150,200,250,300,400})
                choices.Add((Ntfs.Combine(dir,stem+".scale-"+pct+ext),baseSize*pct/100,3));
            foreach(int size in new[]{16,20,24,30,32,36,40,44,48,60,64,72,80,96,128,180,256,512})
            {
                var target="targetsize-"+size;
                string theme=dark?"altform-unplated":"altform-lightunplated";
                choices.Add((Ntfs.Combine(dir,stem+"."+target+"_"+theme+ext),size,0));
                choices.Add((Ntfs.Combine(dir,stem+"."+theme+"_"+target+ext),size,0));
                if(!dark)
                {
                    choices.Add((Ntfs.Combine(dir,stem+"."+target+"_altform-unplated"+ext),size,2));
                    choices.Add((Ntfs.Combine(dir,stem+".altform-unplated_"+target+ext),size,2));
                }
                choices.Add((Ntfs.Combine(dir,stem+"."+target+ext),size,1));
            }
            // 先选清晰且适合当前背景的图标。避免小号资源和总带留白的商店磁贴优先。
            foreach(var choice in choices.OrderBy(x=>x.Size<desired*.75?1:0)
                .ThenBy(x=>x.Rank==0?0:x.Rank<=2?1:2)
                .ThenBy(x=>x.Size<desired?2*(desired-x.Size):x.Size-desired).ThenBy(x=>x.Rank))
                if(Ntfs.TryFlags(choice.Path,out uint flags) && (flags&Ntfs.DirectoryFlag)==0 && !Ntfs.Indirect(flags))
                    yield return choice.Path;
        }
    }
}
