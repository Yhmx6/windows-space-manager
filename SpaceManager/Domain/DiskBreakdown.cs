using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpaceManager
{
    // Snapshot stores only aggregate counters by top-level location, never a file list.
    public sealed class StoragePart
    {
        internal CatalogEntry Entry,Poster; // 只在可见页存在，不写入快照。
        public List<IconCandidate> Art {get;set;}
        public string ArtworkFamily {get;set;}
        public string ArtworkSteamId {get;set;}
        public string ArtworkVersion {get;set;}
        public string[] PackageLocations {get;set;}
        public string Kind {get;set;} = "";
        public string Owner {get;set;} = "";
        public string Title {get;set;} = "";
        public string Role {get;set;} = "";
        public string Reason {get;set;} = "";
        public string Association {get;set;} = "";
        public string Path {get;set;} = "";
        public long Bytes {get;set;}
        public long Files {get;set;}
        public StoragePart Copy() => (StoragePart)MemberwiseClone();
    }

    internal sealed class DiskBreakdown
    {
        internal const string Games="游戏",Apps="应用",SystemFiles="系统",Media="媒体",Documents="文档",Other="其他已用";
        private readonly Dictionary<string,StoragePart> buckets = new Dictionary<string,StoragePart>(Info.CI);
        private static readonly HashSet<string> media = new HashSet<string>(
            ".bmp .png .gif .jpg .jpeg .webp .heif .heic .avif .tif .tiff .cr2 .nef .dng .raw .arw .mp4 .avi .mov .mkv .webm .wmv .m4v .mpg .mpeg .flv .mxf .braw .mp3 .wma .wav .flac .ogg .m4a .aac .opus .aiff".Split(' '),Info.CI);
        private static readonly HashSet<string> docs = new HashSet<string>(
            ".doc .docx .docm .ppt .pptx .xls .xlsx .xlsm .pdf .txt .md .csv .pptm .odt .ods .rtf .epub .mobi .wps .et .pages .key .numbers .one".Split(' '),Info.CI);
        private static readonly HashSet<string> systemRoot = new HashSet<string>(new[]{
            "pagefile.sys","hiberfil.sys","swapfile.sys","bootmgr","bootnxt","dumpstack.log.tmp","memory.dmp"
        },Info.CI);
        private readonly string windows = (Discovery.Windows??"").TrimEnd('\\')+"\\";
        internal StoragePart Add(string path,long bytes)
        {
            string kind=Other;
            int boundary=path.IndexOf('\\',3);
            string dir=boundary<0?path.Substring(0,3):path.Substring(0,boundary);
            if(path.StartsWith(windows,StringComparison.OrdinalIgnoreCase) || (boundary<0 && systemRoot.Contains(path.Substring(3))))
                kind=SystemFiles;
            else
            {
                // Resources under software and profile-data trees are not personal media.
                string top=dir.Length>3?dir.Substring(3):"";
                if (!Info.CI.Equals(top,"Program Files") && !Info.CI.Equals(top,"Program Files (x86)") &&
                    !Info.CI.Equals(top,"ProgramData") && path.IndexOf(@"\AppData\",StringComparison.OrdinalIgnoreCase)<0)
                {
                    string ext=Path.GetExtension(path);
                    if (media.Contains(ext))kind=Media;
                    else if(docs.Contains(ext))kind=Documents;
                    if (Info.CI.Equals(top,"Users") && boundary>=0)
                    {
                        int user=path.IndexOf('\\',boundary+1);
                        int next=user<0?-1:path.IndexOf('\\',user+1);
                        if(next>0)dir=path.Substring(0,next);
                        else if(user>0)dir=path.Substring(0,user);
                    }
                }
            }
            string key=kind+"|"+dir;
            if(!buckets.TryGetValue(key,out var part))
            {
                if(buckets.Count>=1800){key=kind+"|";dir="";}
                if(!buckets.TryGetValue(key,out part))
                    buckets.Add(key,part=new StoragePart {Kind=kind,Path=dir});
            }
            part.Bytes+=bytes;
            part.Files++;
            return part;
        }
        public List<StoragePart> Results()=>buckets.Values.Where(e=>e.Files>0).OrderByDescending(e=>e.Bytes).ToList();
    }
}

