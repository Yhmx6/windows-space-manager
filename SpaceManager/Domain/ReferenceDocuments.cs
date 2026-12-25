using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Xml;
using System.Xml.Linq;

namespace SpaceManager
{
    // 只保留结构化引用字段，不调用脚本、工程程序、外部解析服务或网络地址。
    internal sealed class ReferenceHint
    {
        public string Path {get;set;}="";
        public string Document {get;set;}="";
        public string Instance {get;set;}="";
        public string Type {get;set;}="";
        public string Field {get;set;}="";
        public bool Absolute {get;set;}
    }
    internal sealed class ReferenceDocument
    {
        public List<ReferenceHint> References {get;set;}=new List<ReferenceHint>();
        public List<string> Tools {get;set;}=new List<string>();
        public string Document {get;set;}="";
        public string Instance {get;set;}="";
        public string Format {get;set;}="";
        public string Version {get;set;}="4";
        public bool Incomplete {get;set;}
        public string Note {get;set;}="";
        public long ReadAt {get;set;}=DateTime.UtcNow.Ticks;
        public bool Truncated {get;set;}
    }

    internal sealed class ReferenceReader
    {
        internal const int DocumentLimit=2*1024*1024;
        internal const int HeaderLimit=384*1024;
        private readonly CatalogEntry file;
        private readonly ReferenceDocument doc=new ReferenceDocument();
        private readonly HashSet<string> unique=new HashSet<string>(Info.CI);
        private string basis;
        private ReferenceReader(CatalogEntry entry){file=entry;basis=Path.GetDirectoryName(entry.Path);}
        private static readonly HashSet<string> ProjectExtensions=new HashSet<string>(
            ".fcpxml .kdenlive .mlt .otio .gltf .obj .mtl .usda .csproj .vcproj .vcxproj .vbproj .fsproj .sln .slnx .code-workspace .xmp".Split(' '),Info.CI);
        internal static string IndexMarker(string name)
        {
            int dot=name.LastIndexOf('.');
            if(dot<=0 || name.Length-dot>15)return null;
            string extension=name.Substring(dot);
            if(Kind.Is(extension,".jpg") || Kind.Is(extension,".png") || Kind.Is(extension,".jpeg"))return "ref:photo";
            return ProjectExtensions.Contains(extension) || Kind.Is(name,"package.json")?"ref:doc":null;
        }
        internal static bool Photo(string type)=>type is "JPG" or "JPEG" or "PNG";
        internal static bool Supported(CatalogEntry entry)=>entry.Type is "FCPXML" or "KDENLIVE" or "MLT" or "OTIO" or "GLTF" or
            "OBJ" or "MTL" or "USDA" or "CSPROJ" or "VCPROJ" or "VCXPROJ" or "VBPROJ" or "FSPROJ" or
            "SLN" or "SLNX" or "CODE-WORKSPACE" or "XMP" || Kind.Is(entry.Name,"package.json") || Photo(entry.Type);
        private static readonly HashSet<string> Private=new HashSet<string>(new[]{"node_modules",".git",".cache",".nuget","AppData",
            "Windows","Program Files","Program Files (x86)","ProgramData","$Recycle.Bin","System Volume Information",
            "__pycache__",".venv"},Info.CI);
        internal static bool Eligible(CatalogEntry entry)
        {
            if(entry==null || !Supported(entry) || entry.Folder || entry.Logical<=0 || entry.Key=="" ||
                entry.Kind is Kind.App or Kind.Game or Kind.System or Kind.Shared ||
                entry.Role is "构建产物" or "项目依赖" or "版本历史" ||
                Ntfs.Indirect((uint)entry.Flags) || (entry.Flags&Ntfs.Encrypted)!=0 ||
                !Ntfs.IsDrivePath(entry.Path) || LocalClassifier.IsPrivateData(entry.Path))return false;
            if(!Photo(entry.Type) && entry.Logical>DocumentLimit)return false;
            return !entry.Path.Split('\\').Any(Private.Contains);
        }
        internal static int MaxRead(CatalogEntry entry)=>(int)Math.Min(entry.Logical,Photo(entry.Type)?HeaderLimit:DocumentLimit);
        internal static ReferenceDocument Read(CatalogEntry entry)
        {
            if(!Eligible(entry) || entry.Offline)return null;
            if(!Ntfs.SafeParents(entry.Path,out _) || Ntfs.VolumeAt(entry.Path).Id!=entry.Volume)return null;
            using var h=Ntfs.Open(entry.Path,Ntfs.ReadData|Ntfs.ReadAttributes,Ntfs.ShareRead|Ntfs.ShareDelete);
            var f=Ntfs.Fact(h,entry.Path);
            if(f.TagKey!=entry.Key || f.Changed!=entry.Changed || f.Size!=entry.Logical || f.Folder ||
                (f.Flags&Ntfs.Encrypted)!=0 || !Ntfs.Same(Ntfs.FinalName(h),entry.Path))return null;
            byte[] data;
            using(var reader=new BinaryReader(new FileStream(h,FileAccess.Read)))data=reader.ReadBytes(MaxRead(entry));
            if(data.Length!=MaxRead(entry))return null;
            return Parse(entry,data);
        }
        internal static ReferenceDocument Parse(CatalogEntry entry,byte[] data)
        {
            if(data==null || data.Length==0 || data.Length>DocumentLimit || !Supported(entry))return null;
            var reader=new ReferenceReader(entry);
            try
            {
                string type=entry.Type;
                reader.doc.Format=type;
                if(Photo(type))
                {
                    data=Embedded(data,type);
                    if(data==null){reader.doc.Note="未读到可用的内嵌 XMP";return reader.doc;}
                    reader.doc.Format=type+" · XMP";type="XMP";
                }
                if(type is "XMP" or "FCPXML" or "KDENLIVE" or "MLT" or "CSPROJ" or "VCPROJ" or "VCXPROJ" or "VBPROJ" or "FSPROJ" or "SLNX")
                    reader.Xml(data,type);
                else
                {
                    using var input=new StreamReader(new MemoryStream(data,false),new UTF8Encoding(false,true),true);
                    string text=input.ReadToEnd();
                    if(type is "JSON" or "GLTF" or "OTIO" or "CODE-WORKSPACE")reader.Json(text,type);
                    else reader.Lines(text,type);
                }
                return reader.doc;
            }
            catch(Exception ex) when(ex is ArgumentException or XmlException or FormatException or InvalidOperationException or
                IOException or InvalidDataException or OverflowException or NotSupportedException or InvalidCastException)
            {
                return new ReferenceDocument{Format=entry.Type,Note="文件格式损坏或当前版本不支持"};
            }
        }
        // 解析出的路径只用于对照已发布的本地索引，不直接按引用打开文件。
        internal static string LocalPath(string parent,string original)
        {
            if(string.IsNullOrWhiteSpace(original) || original.Length>1500 || !Ntfs.IsDrivePath(parent))return "";
            string value=original.Trim().Trim('"');
            if(value.Any(char.IsControl) || value.StartsWith(@"\\") || value.StartsWith("//") ||
                value.StartsWith("data:",StringComparison.OrdinalIgnoreCase))return "";
            try
            {
                if(value.StartsWith("file:",StringComparison.OrdinalIgnoreCase))
                {
                    if(value.StartsWith("file://",StringComparison.OrdinalIgnoreCase))
                    {
                        if(!Uri.TryCreate(value,UriKind.Absolute,out var uri) || !uri.IsFile ||
                            uri.Host!="" && !Kind.Is(uri.Host,"localhost") || uri.Query!="" || uri.Fragment!="")return "";
                        value=Uri.UnescapeDataString(uri.AbsolutePath).Replace('/','\\');
                        if(value.StartsWith("\\") && Ntfs.IsDrivePath(value.Substring(1)))value=value.Substring(1);
                    }
                    else value=Uri.UnescapeDataString(value.Substring(5));
                }
                else if(value.Contains("://"))return "";
                else if(value.IndexOf('%')>=0)value=Uri.UnescapeDataString(value);
                value=value.Replace('/','\\');
                const string prefix="$(ProjectDir)";
                if(value.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))value=value.Substring(prefix.Length);
                if(value.StartsWith("\\") || value.Any(char.IsControl) || value.Contains("$(") || value.Contains("$"+"{") ||
                    value.Contains("*") || value.Contains("?") || value.Contains("|") || value.Contains("\""))return "";
                if(!Ntfs.IsDrivePath(value) && value.Contains(":"))return "";
                var normalized=Ntfs.Normalize(Ntfs.IsDrivePath(value)?value:Path.Combine(parent,value));
                return normalized.Length>3?normalized:"";
            }
            catch(Exception e) when(Discovery.Recoverable(e) || e is UriFormatException){return "";}
        }
        private static string Identifier(string value)
        {
            if(string.IsNullOrWhiteSpace(value))return "";
            value=value.Trim();
            if(value.Length is <8 or >192 || value.Any(c=>!char.IsLetterOrDigit(c) && ".:-_{}".IndexOf(c)<0))return "";
            return value;
        }
        private void Add(string raw,string kind,string source,string document="",string instance="")
        {
            if(doc.References.Count>=384){doc.Truncated=true;return;}
            string target=LocalPath(basis,raw);
            string id=Identifier(document),edition=Identifier(instance);
            if(target=="" && id=="" && edition=="")
            {
                if(!string.IsNullOrEmpty(raw) && !raw.StartsWith("data:",StringComparison.OrdinalIgnoreCase))doc.Incomplete=true;
                return;
            }
            if(Ntfs.Same(target,file.Path)){doc.Incomplete=true;return;}
            bool absolute=Ntfs.IsDrivePath((raw??"").Replace('/','\\')) ||
                (raw??"").StartsWith("file:",StringComparison.OrdinalIgnoreCase) ||
                (raw??"").IndexOf("%3a",StringComparison.OrdinalIgnoreCase)>=0;
            if(!unique.Add(target+"|"+id+"|"+edition+"|"+kind))return;
            doc.References.Add(new ReferenceHint{Path=target,Type=kind,Field=source,Document=id,Instance=edition,Absolute=absolute});
        }
        private void Xml(byte[] data,string type)
        {
            var options=new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=DocumentLimit,
                MaxCharactersFromEntities=1024,IgnoreComments=true,IgnoreProcessingInstructions=true};
            using(var guard=XmlReader.Create(new MemoryStream(data,false),options))
            {
                int count=0;
                while(guard.Read())if(guard.Depth>64 || ++count>110000)throw new InvalidDataException("工程层级或节点数超限");
            }
            using var xml=XmlReader.Create(new MemoryStream(data,false),options);
            var root=XElement.Load(xml);
            string name=root.Name.LocalName;
            string Attr(XElement e,string key)=>e.Attribute(key)?.Value??"";
            if(type=="XMP"){Xmp(root);return;}
            if(type=="FCPXML")
            {
                if(name!="fcpxml")throw new InvalidDataException();
                foreach(var item in root.Descendants().Where(x=>x.Name.LocalName is "asset" or "media-rep"))
                {
                    string src=Attr(item,"src");
                    if(src=="")continue;
                    Add(src,Attr(item,"kind").IndexOf("proxy",StringComparison.OrdinalIgnoreCase)>=0?"代理媒体":"工程引用",
                        "FCPXML · "+item.Name.LocalName+".src");
                }
                return;
            }
            if(type is "KDENLIVE" or "MLT")
            {
                if(name!="mlt")throw new InvalidDataException();
                var named=LocalPath(basis,Attr(root,"root"));
                if(named!="")basis=named;
                foreach(var node in root.Descendants().Where(e=>e.Name.LocalName=="property" &&
                    e.Parent?.Name.LocalName is "producer" or "chain"))
                {
                    var property=Attr(node,"name");
                    if(property is "resource" or "kdenlive:originalurl" or "kdenlive:proxy" or "warp_resource")
                        Add(node.Value,property.EndsWith(":proxy")?"代理媒体":"工程引用","MLT · "+property);
                }
                return;
            }
            if(type=="SLNX" && name=="Solution")
            {
                foreach(var item in root.Descendants().Where(e=>e.Name.LocalName=="Project"))Add(Attr(item,"Path"),"项目依赖","SLNX · Project.Path");
                return;
            }
            if(name!="Project")throw new InvalidDataException();
            foreach(var e in root.Descendants())
            {
                string item=e.Name.LocalName;
                if(item=="HintPath")Add(e.Value,"项目依赖","MSBuild · HintPath");
                if(item is "ProjectReference" or "Content" or "Compile" or "None" or "EmbeddedResource" or "Resource" or "Page" or "ClCompile" or "ClInclude")
                    foreach(string path in Attr(e,"Include").Split(';'))Add(path,item=="ProjectReference"?"项目依赖":"工程引用","MSBuild · "+item+".Include");
            }
        }
        private void Xmp(XElement root)
        {
            XNamespace mm="http://ns.adobe.com/xap/1.0/mm/";
            XNamespace xmp="http://ns.adobe.com/xap/1.0/";
            XNamespace reference="http://ns.adobe.com/xap/1.0/sType/ResourceRef#";
            XNamespace evt="http://ns.adobe.com/xap/1.0/sType/ResourceEvent#";
            XNamespace rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#";
            string Field(XElement obj,XName name)=>((string)obj.Attribute(name)??(string)obj.Element(name)??"").Trim();
            void Tool(string text)
            {
                if(text.Length is >0 and <=120 && !text.Any(char.IsControl) && !text.Contains("\\") &&
                    !text.Contains("://") && doc.Tools.Count<12 && !doc.Tools.Contains(text,Info.CI))doc.Tools.Add(text);
            }
            void Resource(XElement node,string label,string key)
            {
                var value=node.Element(rdf+"Description")??node;
                Add(Field(value,reference+"filePath"),label,"XMP · "+key,
                    Field(value,reference+"documentID"),Field(value,reference+"instanceID"));
            }
            foreach(var sheet in root.DescendantsAndSelf(rdf+"RDF").Take(1).Elements(rdf+"Description"))
            {
                if(doc.Document=="")doc.Document=Identifier(Field(sheet,mm+"DocumentID"));
                if(doc.Instance=="")doc.Instance=Identifier(Field(sheet,mm+"InstanceID"));
                var origin=Identifier(Field(sheet,mm+"OriginalDocumentID"));
                if(origin!="" && !Kind.Is(origin,doc.Document))Add("","版本来源","XMP · OriginalDocumentID",origin);
                Tool(Field(sheet,xmp+"CreatorTool"));
                foreach(var original in sheet.Elements(mm+"DerivedFrom"))Resource(original,"版本来源","DerivedFrom");
                foreach(var ingredient in sheet.Elements(mm+"Ingredients").Descendants(rdf+"li"))Resource(ingredient,"共同素材","Ingredients");
                foreach(var action in sheet.Elements(mm+"History").Descendants(rdf+"li"))
                {
                    string op=Field(action,evt+"action");
                    if(op is "saved" or "created" or "converted" or "derived" or "edited")Tool(Field(action,evt+"softwareAgent"));
                }
            }
        }
        private void Json(string input,string type)
        {
            var serializer=new JavaScriptSerializer{MaxJsonLength=DocumentLimit,RecursionLimit=36};
            var root=serializer.DeserializeObject(input) as Dictionary<string,object>;
            if(root==null)throw new InvalidDataException();
            string Value(Dictionary<string,object> map,string key)=>map.TryGetValue(key,out var val)?val as string??"":"";
            IEnumerable<Dictionary<string,object>> Rows(string key)=>root.TryGetValue(key,out var value) && value is object[] rows?
                rows.OfType<Dictionary<string,object>>():Enumerable.Empty<Dictionary<string,object>>();
            if(type=="GLTF")
            {
                if(!root.TryGetValue("asset",out var asset) || asset is not Dictionary<string,object> metadata)
                    throw new InvalidDataException();
                if(Value(metadata,"version")!="2.0" || root.ContainsKey("extensionsRequired") || root.ContainsKey("extensionsUsed") ||
                    root.ContainsKey("extensions") || root.ContainsKey("extras"))doc.Incomplete=true;
                foreach(var view in Rows("images"))Add(Value(view,"uri"),"贴图","glTF · images.uri");
                foreach(var buffer in Rows("buffers"))Add(Value(buffer,"uri"),"模型数据","glTF · buffers.uri");
            }
            else if(type=="CODE-WORKSPACE")
                foreach(var folder in Rows("folders"))Add(Value(folder,"path"),"项目依赖","工作区 · folders.path");
            else if(type=="JSON")
            {
                if(!Kind.Is(file.Name,"package.json"))return;
                foreach(string section in new[]{"dependencies","devDependencies","optionalDependencies"})
                    if(root.TryGetValue(section,out var obj) && obj is Dictionary<string,object> dependencies)
                        foreach(var dep in dependencies.Values.OfType<string>().Where(x=>x.StartsWith("file:",StringComparison.OrdinalIgnoreCase)))
                            Add(dep,"项目依赖","package.json · "+section+" · file");
            }
            else if(type=="OTIO")
            {
                void Inspect(object obj)
                {
                    if(obj is object[] entries){foreach(var entry in entries)Inspect(entry);return;}
                    if(obj is not Dictionary<string,object> map)return;
                    if(Value(map,"OTIO_SCHEMA").StartsWith("ExternalReference.",StringComparison.Ordinal))
                        Add(Value(map,"target_url"),"工程引用","OpenTimelineIO · ExternalReference.target_url");
                    foreach(var value in map.Values)Inspect(value);
                }
                Inspect(root);
            }
        }
        private void Lines(string input,string type)
        {
            using var stream=new StringReader(input);
            string line;
            int count=0;
            while((line=stream.ReadLine())!=null)
            {
                if(++count>60000){doc.Truncated=true;break;}
                line=line.Trim();
                if(line=="" || line.StartsWith("#",StringComparison.Ordinal) || line.Length>4096)continue;
                if(type=="SLN" && line.StartsWith("Project(",StringComparison.Ordinal))
                {
                    string[] fields=line.Split('"');
                    if(fields.Length>5)Add(fields[5],"项目依赖","Visual Studio · Project");
                }
                else if(type=="USDA")
                {
                    var fields=line.Split('@');
                    for(int i=1;i<fields.Length-1;i+=2)Add(fields[i],"贴图或资源","USD · asset");
                }
                else
                {
                    int pos=line.IndexOfAny(new[]{' ','\t'});
                    if(pos<=0)continue;
                    string property=line.Substring(0,pos),value=line.Substring(pos+1).Trim();
                    if(type=="OBJ" && property=="mtllib")Add(value,"材质库","OBJ · mtllib");
                    if(type=="MTL" && value.StartsWith("-",StringComparison.Ordinal))doc.Incomplete=true;
                    if(type=="MTL" && !value.StartsWith("-",StringComparison.Ordinal) && property is
                        "map_Kd" or "map_Ka" or "map_Ks" or "map_d" or "map_Bump" or "bump" or "norm" or "disp" or "map_Ke")
                        Add(value,"贴图","MTL · "+property);
                }
            }
        }
        private static byte[] Embedded(byte[] data,string type)
        {
            // 只检查标准 APP1 或未压缩 iTXt，不把像素或任意文本中的路径猜成关系。
            if(type is "JPG" or "JPEG")
            {
                if(data.Length<4 || data[0]!=255 || data[1]!=216)return null;
                var mark=Encoding.ASCII.GetBytes("http://ns.adobe.com/xap/1.0/\0");
                for(int p=2;p+4<=data.Length;)
                {
                    if(data[p]!=255 || data[p+1] is 218 or 217)break;
                    int length=data[p+2]*256+data[p+3];
                    if(length<2 || p+2+length>data.Length)break;
                    int start=p+4;
                    if(data[p+1]==225 && length>mark.Length+2 && mark.SequenceEqual(data.Skip(start).Take(mark.Length)))
                        return data.Skip(start+mark.Length).Take(length-2-mark.Length).ToArray();
                    p+=2+length;
                }
            }
            else if(type=="PNG" && data.Length>8 && data[0]==137 && Encoding.ASCII.GetString(data,1,3)=="PNG")
            {
                for(int pos=8;pos+12<=data.Length;)
                {
                    long size=((long)data[pos]<<24)+(data[pos+1]<<16)+(data[pos+2]<<8)+data[pos+3];
                    if(size>data.Length-pos-12)break;
                    string name=Encoding.ASCII.GetString(data,pos+4,4);
                    if(name=="iTXt" && size>22 && Encoding.ASCII.GetString(data,pos+8,18)=="XML:com.adobe.xmp\0" && data[pos+26]==0)
                    {
                        int end=pos+8+(int)size;
                        int p=pos+28;
                        for(int n=0;n<2 && p<end;n++){while(p<end && data[p]!=0)p++;p++;}
                        if(p<end)return data.Skip(p).Take(end-p).ToArray();
                    }
                    pos+=12+(int)size;
                }
            }
            return null;
        }
    }
}
