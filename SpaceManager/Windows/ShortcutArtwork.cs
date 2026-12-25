using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SpaceManager
{
    // MS-SHLLINK 的本地卷子集。仅读取二进制头、目标路径、图标位置和资源序号。
    // 不调用 Shell Resolve，不解析网络路径，不展开命令，不保存或执行链接。
    internal static class ShortcutArtwork
    {
        private sealed class LocalLink
        {
            internal string Target, Resource,Title;
            internal int Index;
        }
        private static readonly Guid ShellLinkId = new Guid("00021401-0000-0000-C000-000000000046");
        private static readonly Dictionary<string,List<LocalLink>> byTarget=new Dictionary<string,List<LocalLink>>(Info.CI);
        private static long checkedAt=-1;
        internal static void Refresh() => System.Threading.Interlocked.Exchange(ref checkedAt,-1);
        internal static bool Parse(byte[] b,out string target,out string icon,out int index,bool allowTargetOnly=false)
        {
            target=icon="";index=0;
            if(b==null || b.Length<80 || b.Length>262144 || BitConverter.ToInt32(b,0)!=76 ||
                new Guid(b.Skip(4).Take(16).ToArray())!=ShellLinkId)return false;
            try
            {
                uint flags=BitConverter.ToUInt32(b,20);
                // 必须是本地 LinkInfo，排除命令参数、环境变量目标、MSI 激活及远程引用。
                if((flags&2)==0 || (flags&(0x20|0x100|0x200|0x1000|0x4000))!=0)return false;
                int begin=76;
                if((flags&1)!=0)begin+=2+BitConverter.ToUInt16(b,begin);
                if(begin>b.Length-28)return false;
                int length=BitConverter.ToInt32(b,begin);
                int header=BitConverter.ToInt32(b,begin+4);
                if(length<28 || length>b.Length-begin || header>length || (header!=28 && header<36) ||
                    BitConverter.ToUInt32(b,begin+8)!=1 || BitConverter.ToUInt32(b,begin+20)!=0)return false;
                int volume=BitConverter.ToInt32(b,begin+12);
                if(volume<header || volume>length-16 || BitConverter.ToUInt32(b,begin+volume+4)!=3)return false;
                int unicode=header>=36?BitConverter.ToInt32(b,begin+28):0;
                int local=unicode>0?unicode:BitConverter.ToInt32(b,begin+16);
                if(local<header || local>=length)return false;
                int n=0,width=unicode>0?2:1;
                while(local+n+width<=length && (b[begin+local+n]!=0 || (width==2 && b[begin+local+n+1]!=0)))n+=width;
                if(local+n+width>length || n<4 || n>65520)return false;
                target=(width==2?Encoding.Unicode:Encoding.Default).GetString(b,begin+local,n);
                if(!Ntfs.Same(target,Ntfs.Normalize(target)) || !target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
                    ProductArtwork.Ignore(target))return false;
                index=BitConverter.ToInt32(b,56);
                if(index is < -65535 or >65535)return false;
                int pos=begin+length;
                for(int field=4;field<=64;field<<=1)
                {
                    if((flags&field)==0)continue;
                    if(pos>b.Length-2)return false;
                    int size=BitConverter.ToUInt16(b,pos)*((flags&128)!=0?2:1);
                    pos+=2;
                    if(size>b.Length-pos || size>65520)return false;
                    if(field==64)icon=((flags&128)!=0?Encoding.Unicode:Encoding.Default).GetString(b,pos,size);
                    pos+=size;
                }
                if(icon=="")icon=target;
                // MSI 的快捷方式可附带 Windows\\Installer 下的独立资源。只使用已解析的本地目标，
                // 不读取或激活 MSI，不访问该资源，不扩大原图标路径许可。
                if(allowTargetOnly && Ntfs.IsDrivePath(icon) && Ntfs.Same(icon,Ntfs.Normalize(icon)) &&
                    Ntfs.Under(icon,Path.Combine(Discovery.Windows,"Installer")))
                {icon=target;index=0;}
                return Ntfs.Same(icon,Ntfs.Normalize(icon)) && Ntfs.Same(Ntfs.Root(icon),Ntfs.Root(target)) &&
                    Ntfs.Inside(icon,Path.GetDirectoryName(target)) && !ProductArtwork.Ignore(icon);
            }
            catch(Exception ex) when(Discovery.Recoverable(ex)){return false;}
        }
        internal static IconCandidate Read(string path, IconCandidate expected)
        {
            var link=Load(path);
            return link==null?null:Check(link,expected);
        }
        private static LocalLink Load(string path)
        {
            try
            {
                if(!Ntfs.SafeParents(path,out _) || !Kind.Is(Path.GetExtension(path),".lnk"))return null;
                using var h=Ntfs.Open(path,Ntfs.ReadData,Ntfs.ShareRead);
                var f=Ntfs.Fact(h,path);
                if(f.Folder || f.Size<80 || f.Size>262144 || f.Links!=1 || !Ntfs.Same(Ntfs.FinalName(h),path))return null;
                using var file=new BinaryReader(new FileStream(h,FileAccess.Read));
                byte[] bytes=file.ReadBytes((int)f.Size);
                if(bytes.Length!=f.Size || !Parse(bytes,out var target,out var icon,out int number,true))return null;
                return new LocalLink{Target=target,Resource=icon,Index=number,Title=Path.GetFileNameWithoutExtension(path)};
            }
            catch(Exception ex) when(Discovery.Recoverable(ex)){return null;}
        }
        private static IconCandidate Check(LocalLink shortcut, IconCandidate expected)
        {
            try
            {
                if(expected==null || !Ntfs.Same(shortcut.Target,expected.Path) ||
                    !Ntfs.SafeParents(shortcut.Target,out _) || !Ntfs.SafeParents(shortcut.Resource,out _))return null;
                using var exe=Ntfs.Open(shortcut.Target);
                var fact=Ntfs.Fact(exe,shortcut.Target);
                if(fact.Folder || !Ntfs.Same(Ntfs.FinalName(exe),expected.Path) ||
                    !string.IsNullOrEmpty(expected.Key) && fact.TagKey!=expected.Key)return null;
                var vol=Ntfs.VolumeAt(shortcut.Target);
                if(!string.IsNullOrEmpty(expected.Volume) && expected.Volume!=vol.Id)return null;
                var image=Ntfs.Fact(shortcut.Resource);
                if(image.Folder || image.Key.Volume!=fact.Key.Volume)return null;
                return new IconCandidate{Path=shortcut.Resource,Number=shortcut.Index,Volume=vol.Id,Key=image.TagKey,
                    Changed=image.Changed,Rank=105,Source="本地快捷方式（目标身份一致）"};
            }
            catch(Exception ex) when(Discovery.Recoverable(ex)){return null;}
        }

        // 仅在专用图标线程调用。遇到重解析点、云文件和不可读目录时保留占位。
        private static void EnsureLinks()
        {
            long now=LocalProgram.GetTickCount64(), last=System.Threading.Interlocked.Read(ref checkedAt);
            if(last>=0 && now-last<600000)return;
            byTarget.Clear();
            int inspected=0;
            foreach(var area in new[]{Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms})
            {
                var basePath=Environment.GetFolderPath(area);
                if(!Ntfs.SafeParents(basePath,out _))continue;
                var dirs=new Stack<(string Path,int Depth)>();dirs.Push((basePath,0));
                while(dirs.Count>0 && inspected<3000)
                {
                    var folder=dirs.Pop();
                    if(!Ntfs.SafeParents(folder.Path,out _))continue;
                    try
                    {
                        foreach(var file in Ntfs.Enumerate(folder.Path))
                        {
                            if(++inspected>3000)break;
                            if(file.Indirect)continue;
                            if(file.Directory){if(folder.Depth<5)dirs.Push((file.Path,folder.Depth+1));continue;}
                            if(!Kind.Is(Path.GetExtension(file.Path),".lnk"))continue;
                            var l=Load(file.Path);
                            if(l==null)continue;
                            if(!byTarget.TryGetValue(l.Target,out var list))byTarget[l.Target]=list=new List<LocalLink>();
                            list.Add(l);
                        }
                    }
                    catch(Exception ex) when(Discovery.Recoverable(ex)){ }
                }
            }
            System.Threading.Interlocked.Exchange(ref checkedAt,now);
        }
        internal static IEnumerable<string> Targets(string title,string folder)
        {
            string BaseName(string value)=>ProductArtwork.NormalizeName(System.Text.RegularExpressions.Regex.Replace(value??"",@"(?i)\s+v?\d+\.\d+(?:\.\d+){0,3}$",""));
            var expected=BaseName(title);
            if(expected.Length<2 || !Ntfs.IsDrivePath(folder))yield break;
            EnsureLinks();
            foreach(var item in byTarget)
                if(Ntfs.Under(item.Key,folder) && item.Value.Any(link=>BaseName(link.Title)==expected))
                    yield return item.Key;
        }
        internal static IEnumerable<IconCandidate> Match(IEnumerable<IconCandidate> known)
        {
            var valid=known.Where(x=>x.Path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && !ProductArtwork.Ignore(x.Path)).ToArray();
            if(valid.Length==0)yield break;
            EnsureLinks();
            foreach(var exe in valid)
            {
                if(!byTarget.TryGetValue(exe.Path,out var hits))continue;
                foreach(var link in hits)
                {
                    var candidate=Check(link,exe);
                    if(candidate!=null)yield return candidate;
                }
            }
        }
    }
}
