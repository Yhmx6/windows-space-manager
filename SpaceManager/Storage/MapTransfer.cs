using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpaceManager
{
    // 鼠标拖动只携带窗口内的意图，不把路径放入剪贴板、文件拖放数据或外部程序。
    internal sealed class MapSelection
    {
        internal string Volume="",Root="",Owner="",Category="",Path="",Key="",Name="";
        internal long Generation,Revision;
        internal long? Bytes,Count;
        internal bool? IsDirectory;
        internal bool Collection;
        internal static bool Ordinary(string kind)=>kind is Kind.Media or Kind.Docs or Kind.Archive or Kind.Downloads or Kind.Project;
        internal static bool Allows(string kind)=>Ordinary(kind)||kind==Kind.Pending;
        private static bool Valid(Volume d)=>d?.CanChange==true && d.Generation>0 && d.IndexError==null && !string.IsNullOrEmpty(d.IndexRoot);
        internal bool SameDisk(Volume d)=>Valid(d) && Info.CI.Equals(Volume,d.Id) && Ntfs.Same(Root,d.IndexRoot) && Generation==d.Generation;
        private MapSelection(Volume d){Volume=d.Id;Generation=d.Generation;Revision=d.Revision;Root=d.IndexRoot;}
        internal static MapSelection FromTile(Volume d,SpaceNode node)
        {
            if(!Valid(d)||node==null||node.Leaf?.Category==Kind.System||node.Leaf?.Source is VolumeReserve)return null;
            if(node.IsGroup){
                if(!Ordinary(node.Name)||node.Key!="section:"+node.Name)return null;
                return new MapSelection(d){Name=node.Name,Category=node.Name,Path=d.IndexRoot,Collection=true,IsDirectory=true};
            }
            if(node.Leaf.Source is StoragePart {Entry:CatalogEntry entry})
            {
                if(entry.Folder || entry.Offline || entry.Volume!=d.Id || !entry.Charged || entry.Key=="" ||
                    !Ordinary(entry.Kind) || !Ntfs.Under(entry.Path,d.IndexRoot) || FilePolicy.ShaderData(entry.Path))return null;
                return new MapSelection(d){Path=entry.Path,Key=entry.Key,Name=entry.Name,Bytes=entry.Bytes,
                    Count=1,IsDirectory=false,Owner=entry.Owner,Category=entry.Kind};
            }
            if(node.Leaf.Source is not StoragePart p || !Ordinary(p.Kind) || string.IsNullOrEmpty(p.Owner) || p.Owner.StartsWith("more:",StringComparison.Ordinal) ||
                p.Bytes<=0 || p.Files<=0 || p.Owner!=node.Leaf.Id || p.Bytes!=node.Leaf.Bytes)return null;
            return new MapSelection(d){Name=p.Title,Category=p.Kind,Owner=p.Owner,Bytes=p.Bytes,Count=p.Files,
                Path=string.IsNullOrEmpty(p.Path)?d.IndexRoot:p.Path,Collection=string.IsNullOrEmpty(p.Path)};
        }
        internal static MapSelection FromRow(Volume d,AnalysisRow row)
        {
            if(!Valid(d)||row==null||row.Blocked||row.Mode!="folder" || string.IsNullOrEmpty(row.Key) ||
                !Info.CI.Equals(row.Volume,d.Id) || !Ntfs.IsDrivePath(row.Path) || !Ntfs.Inside(row.Path,d.IndexRoot) ||
                !Allows(row.Category) || string.IsNullOrEmpty(row.Owner) && !row.Directory ||
                FilePolicy.ShaderData(row.Path) || row.Path.Length<=3)return null;
            return new MapSelection(d){Name=row.Name,Category=row.Category,Owner=row.Owner,Path=row.Path,
                Bytes=row.Bytes,Key=row.Key,IsDirectory=row.Directory,Count=row.Directory?(long?)null:1};
        }
        internal NavFrame Frame(int page)=>new NavFrame{Volume=Volume,Generation=Generation,Owner=Owner,Category=Category,Path=Path,Key=Key,
            Mode="folder",Page=page,Size=15,Label=Name,Bytes=Bytes};
    }

    internal sealed class IndexedMove
    {
        internal MapSelection Pick;
        internal string Entity;
        internal bool Folder,Choose;
        internal long Bytes,Files;
        internal string Hint="";
    }

    internal sealed partial class FileIndex
    {
        private const string RefreshMove="原位置或内容已变化，请刷新后重新选择。";
        internal IndexedMove InspectMove(Volume current,MapSelection source,FilePolicy policy,CancellationToken ct)
        {
            if(source==null || !source.SameDisk(current) || !MapSelection.Allows(source.Category) ||
                !Ntfs.Inside(source.Path,current.IndexRoot) || FilePolicy.ShaderData(source.Path))
                throw new IOException("只支持已核实的本机普通资料。");
            if(source.Key=="" && source.Revision!=current.Revision)throw new IOException(RefreshMove);
            if(!source.Collection)FilePolicy.CleanInput(source.Path);
            using var db=Read();using var watcher=db.CancelOn(ct);
            long g=Active(db,current);
            var result=new IndexedMove{Pick=source};
            var dir=FindFolder(db,g,source.Path);
            if(dir!=null)
            {
                if(source.IsDirectory==false || !Ntfs.Same(dir.Directory,source.Path) || string.IsNullOrEmpty(dir.Key) || dir.Skip!=null ||
                    source.Key!="" && dir.Key!=source.Key)throw new IOException(RefreshMove);
                result.Folder=true;result.Entity=dir.Key;
                bool other=false;
                db.Read(@"SELECT d.owner,d.kind,r.bytes,r.files FROM roll r JOIN decision d ON d.t=r.t AND d.g=r.g
WHERE r.g=$0 AND r.n=$1",r=>{
                    if((source.Owner==""||source.Owner==r.GetString(0)) && source.Category==r.GetString(1)){
                        result.Bytes=checked(result.Bytes+r.GetInt64(2));result.Files=checked(result.Files+r.GetInt64(3));
                    }else other=true;
                },g,dir.Id);
                string blocked=policy.ProtectedReason(source.Path);
                if(source.Collection || source.Owner=="" || other || blocked!="" || Ntfs.Same(source.Path,current.IndexRoot))
                {
                    result.Choose=true;
                    result.Hint=source.Collection?"分类只代表部分内容，请选择具体文件或文件夹。":
                        other?"目录内还有其他分类，只列出本次拖动范围内的内容。":
                        blocked!=""?blocked:"请继续选择具体内容。";
                }
            }
            else
            {
                if(source.Collection || source.IsDirectory==true || source.Owner=="" || source.Key=="" && source.Count!=1)
                    throw new IOException(RefreshMove);
                string reason=policy.ProtectedReason(source.Path);
                if(reason!="")throw new IOException(reason);
                var parent=FindFolder(db,g,Path.GetDirectoryName(source.Path));
                if(parent==null || parent.Skip!=null)throw new IOException(RefreshMove);
                db.Read(@"SELECT e.k,e.bytes,e.name,e.links FROM entry e INDEXED BY by_parent
JOIN decision d ON d.t=e.bill AND d.g=e.g
WHERE e.g=$0 AND e.p=$1 AND e.name=$2 COLLATE NOCASE AND e.folder=0 AND e.skip IS NULL AND e.bill>0 AND d.owner=$3 AND d.kind=$4",r=>{
                    if(result.Files>0 || r.GetInt64(3)!=1 || !Ntfs.Same(Ntfs.Combine(parent.Directory,r.GetString(2)),source.Path))
                        throw new IOException(RefreshMove);
                    result.Entity=r.GetString(0);result.Bytes=r.GetInt64(1);result.Files=1;
                },g,parent.Id,Path.GetFileName(source.Path),source.Owner,source.Category);
                if(source.Key!="" && source.Key!=result.Entity)throw new IOException(RefreshMove);
            }
            if(result.Files<=0 || string.IsNullOrEmpty(result.Entity) || !source.Collection &&
                (source.Bytes.HasValue && source.Bytes!=result.Bytes || source.Count.HasValue && source.Count!=result.Files))
                throw new IOException(RefreshMove);
            return result;
        }

        // 不能因目录名相同就接收完整目录。逐条比对实际清单和目录中的索引记录，
        // 确保预览没有夹带未显示的新文件、空目录、新硬链接或属于其他分类的内容。
        internal void VerifyMove(Volume from,IndexedMove selection,WorkPlan job,string requiredTarget,CancellationToken ct)
        {
            var source=selection?.Pick;
            if(source==null || selection.Choose || !source.SameDisk(from) || job==null || !job.Prepared || job.Type!=WorkType.Move ||
                job.Items.Count!=1 || job.DestinationVolume!=requiredTarget || requiredTarget==from.Id || job.Fingerprint!=job.FreezeKey())
                throw new IOException(RefreshMove);
            var item=job.Items.Single();
            if(item.Step!=ItemStep.Ready || item.SourceVolume!=from.Id || item.Folder!=selection.Folder || !Ntfs.Same(source.Path,item.Source) ||
                item.Files.Count==0 || item.Files[0].Key!=selection.Entity || item.Count!=selection.Files || item.Allocated!=selection.Bytes)
                throw new IOException(RefreshMove);
            using var db=Read();using var watcher=db.CancelOn(ct);
            long g=Active(db,from);
            var children=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach(var m in item.Files)
            {
                ct.ThrowIfCancellationRequested();
                if(m.Relative=="")continue;
                var parent=Path.GetDirectoryName(m.Relative)??"";
                children.TryGetValue(parent,out int n);children[parent]=n+1;
            }
            foreach(var member in item.Files)
            {
                ct.ThrowIfCancellationRequested();
                string full=member.Original(source.Path);
                if(!Ntfs.Inside(full,source.Path) || string.IsNullOrEmpty(member.Key) || FilePolicy.ShaderData(full))throw new IOException(RefreshMove);
                long folder=0;int seen=0;
                db.Read(@"SELECT e.n,e.name,e.folder,e.dir,e.bytes,e.logical,e.changed,e.links,e.skip,p.dir,d.kind,d.owner
FROM entry e INDEXED BY by_identity LEFT JOIN entry p ON p.g=e.g AND p.n=e.p
LEFT JOIN decision d ON d.g=e.g AND d.t=e.bill WHERE e.g=$0 AND e.k=$1 AND e.k<>''",r=>{
                    if(++seen!=1 || !r.IsDBNull(8) || (r.GetInt64(2)!=0)!=member.Folder)throw new IOException(RefreshMove);
                    if(member.Folder){
                        if(r.IsDBNull(3) || !string.Equals(r.GetString(3),full,StringComparison.Ordinal))throw new IOException(RefreshMove);
                        folder=r.GetInt64(0);
                    }else if(r.IsDBNull(9) || !string.Equals(Ntfs.Combine(r.GetString(9),r.GetString(1)),full,StringComparison.Ordinal) ||
                        r.IsDBNull(10) || r.GetString(10)!=source.Category || r.IsDBNull(11) || r.GetString(11)!=source.Owner ||
                        r.GetInt64(4)!=member.Allocated || r.GetInt64(5)!=member.Size || r.GetInt64(6)!=member.Changed || r.GetInt64(7)!=1)
                        throw new IOException(RefreshMove);
                },g,member.Key);
                if(seen!=1)throw new IOException(RefreshMove);
                if(folder!=0){
                    children.TryGetValue(member.Relative,out int expected);
                    if(db.Long("SELECT count(*) FROM entry INDEXED BY by_parent WHERE g=$0 AND p=$1",g,folder)!=expected)
                        throw new IOException(RefreshMove);
                }
            }
        }
    }
}
