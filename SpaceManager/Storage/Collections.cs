using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    internal sealed class CollectionInfo
    {
        internal string Id,Name;
        internal long Count,Volumes,Changed;
        public override string ToString()=>Name;
    }
    internal enum MemberState { Present, Moved, Offline, NotIndexed, Missing, Replaced, Unconfirmed }
    internal sealed class CollectionMember
    {
        internal string CollectionId,Volume,Key,LastPath,Kind;
        internal bool Folder;
        internal long Added;
        internal CatalogEntry Entry;
        internal MemberState State=MemberState.Unconfirmed;
        internal string Identity=>Volume+"|"+Key;
        internal string Location=>Entry?.Path??LastPath;
        internal string Name=>Path.GetFileName(Location);
        internal bool Ready=>Entry!=null && State is MemberState.Present or MemberState.Moved;
        internal string Explanation=>State switch{
            MemberState.Present=>"",
            MemberState.Moved=>"位置已更新",
            MemberState.Offline=>"磁盘离线",
            MemberState.NotIndexed=>"等待核对磁盘",
            MemberState.Replaced=>"原路径已被替换",
            MemberState.Missing=>"未找到原件",
            _=>"位置待核实"
        };
    }

    internal sealed partial class Store
    {
        // 与主库备份一起保存。只增表，旧版本仍可读自己的数据。这里没有文件写入或回收入口。
        private const string CollectionsSchema=@"
CREATE TABLE IF NOT EXISTS collections(
 id TEXT PRIMARY KEY,name TEXT NOT NULL,folded TEXT NOT NULL UNIQUE,created INTEGER NOT NULL,modified INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS members(
 shelf TEXT NOT NULL REFERENCES collections(id) ON DELETE CASCADE,vol TEXT NOT NULL,entity TEXT NOT NULL,
 path TEXT NOT NULL,folder INTEGER NOT NULL,kind TEXT NOT NULL,added INTEGER NOT NULL,
 PRIMARY KEY(shelf,vol,entity)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS by_member ON members(vol,entity);
";
        internal static string ValidateCollectionName(string input)
        {
            var text=(input??"").Trim().Normalize();
            if(text.Length==0)throw new ArgumentException("请输入合集名称。");
            if(text.Length>80 || Info.Clean(text,80)!=text)throw new ArgumentException("请使用 1 至 80 个可显示的字符。");
            return text;
        }
        internal List<CollectionInfo> Collections()
        {
            var result=new List<CollectionInfo>();
            Query(@"SELECT c.id,c.name,c.modified,count(m.entity),count(DISTINCT m.vol)
FROM collections c LEFT JOIN members m ON c.id=m.shelf GROUP BY c.id ORDER BY c.modified DESC,c.name",r=>
                result.Add(new CollectionInfo{Id=r.GetString(0),Name=r.GetString(1),Changed=r.GetInt64(2),
                    Count=r.GetInt64(3),Volumes=r.GetInt64(4)}));
            return result;
        }
        internal string NameCollection(string name,string id=null)
        {
            name=ValidateCollectionName(name);
            string folded=name.ToUpperInvariant();
            long now=DateTime.UtcNow.Ticks;
            string target=id??Guid.NewGuid().ToString("N");
            lock(gate)
            {
                if(Scalar("SELECT 1 FROM collections WHERE folded=$0 AND id<>$1",folded,target)!=null)
                    throw new ArgumentException("已有同名合集，请换一个名称。");
                if(id==null)Execute("INSERT INTO collections VALUES($0,$1,$2,$3,$3)",null,target,name,folded,now);
                else if(Execute("UPDATE collections SET name=$1,folded=$2,modified=$3 WHERE id=$0",null,id,name,folded,now)!=1)
                    throw new IOException("找不到这个合集，请刷新。");
            }
            return target;
        }
        internal void Dissolve(string id)=>Execute("DELETE FROM collections WHERE id=$0",null,id);

        internal int AddMembers(string id,IEnumerable<CatalogEntry> input)
        {
            var rows=input.GroupBy(x=>x.Identity,Info.CI).Select(g=>g.First()).ToArray();
            if(rows.Length==0)return 0;
            long at=DateTime.UtcNow.Ticks;
            int written=0;
            Transaction(tx=>{
                foreach(var x in rows)
                {
                    if(string.IsNullOrWhiteSpace(x.Key) || string.IsNullOrWhiteSpace(x.Volume) || !Ntfs.IsDrivePath(x.Path) ||
                        x.Path.Length<=3 || Ntfs.Indirect((uint)x.Flags))throw new IOException("成员缺少可核实的本地身份。");
                    written+=Execute(@"INSERT INTO members(shelf,vol,entity,path,folder,kind,added)
VALUES($0,$1,$2,$3,$4,$5,$6) ON CONFLICT(shelf,vol,entity) DO NOTHING",tx,id,x.Volume,x.Key,x.Path,
                        x.Folder?1:0,x.Kind??"",at++);
                }
                if(written>0)Execute("UPDATE collections SET modified=$0 WHERE id=$1",tx,at,id);
            });
            return written;
        }
        internal List<CollectionMember> Members(string id)
        {
            var result=new List<CollectionMember>();
            Query("SELECT vol,entity,path,folder,kind,added FROM members WHERE shelf=$0 ORDER BY added DESC,path",r=>
                result.Add(new CollectionMember{CollectionId=id,Volume=r.GetString(0),Key=r.GetString(1),
                    LastPath=r.GetString(2),Folder=r.GetInt64(3)!=0,Kind=r.GetString(4),Added=r.GetInt64(5)}),id);
            return result;
        }
        internal int RemoveMembers(string id,IEnumerable<CollectionMember> selected)
        {
            int count=0;
            Transaction(tx=>{
                foreach(var m in selected.Where(x=>x.CollectionId==id))
                    count+=Execute("DELETE FROM members WHERE shelf=$0 AND vol=$1 AND entity=$2 AND added=$3",tx,id,m.Volume,m.Key,m.Added);
                if(count>0)Execute("UPDATE collections SET modified=$0 WHERE id=$1",tx,DateTime.UtcNow.Ticks,id);
            });
            return count;
        }
        internal void RememberLocations(IEnumerable<CollectionMember> input)
        {
            var moved=input.Where(x=>x.Ready && x.Identity==x.Entry.Identity && x.LastPath!=x.Entry.Path).ToArray();
            if(moved.Length==0)return;
            Transaction(tx=>{
                foreach(var item in moved)
                    Execute(@"UPDATE members SET path=$0,kind=$1 WHERE vol=$2 AND entity=$3 AND path=$4",
                        tx,item.Entry.Path,item.Entry.Kind,item.Volume,item.Key,item.LastPath);
            });
        }
    }

    internal sealed partial class FileIndex
    {
        internal void ResolveMembers(Snapshot snapshot,IList<CollectionMember> input,CancellationToken ct)
        {
            using var db=Exists?Read():null;
            using var cancel=db?.CancelOn(ct);
            foreach(var m in input)
            {
                ct.ThrowIfCancellationRequested();
                m.Entry=null;
                var v=snapshot.Drive(m.Volume);
                if(v?.Online!=true){m.State=MemberState.Offline;continue;}
                if(db==null || v.Generation<=0 || v.IndexError!=null || !Ntfs.Same(v.Root,Ntfs.Root(v.IndexRoot)))
                {m.State=MemberState.NotIndexed;continue;}
                try
                {
                    var current=ByKey(db,v,m.Key,m.LastPath);
                    if(current!=null && current.Folder==m.Folder && current.MatchesCurrent())
                    {
                        m.Entry=current;
                        m.State=current.Path==m.LastPath?MemberState.Present:MemberState.Moved;
                        continue;
                    }
                    bool sameVolume=Ntfs.Inside(m.LastPath,v.IndexRoot) && Ntfs.VolumeAt(m.LastPath).Id==m.Volume;
                    if(!sameVolume){m.State=MemberState.Unconfirmed;continue;}
                    string other=Ntfs.SafeParents(m.LastPath,out _)?Ntfs.TryTag(m.LastPath):"";
                    m.State=other!="" && other!=m.Key?MemberState.Replaced:
                        IsMissing(m.LastPath)?MemberState.Missing:MemberState.Unconfirmed;
                }
                catch(Exception ex) when(Discovery.Recoverable(ex)){m.State=MemberState.Unconfirmed;}
            }
        }

        // 重新核对本次选中的索引身份。期间发生改名或替换时不静默扩大选择。
        internal CatalogEntry[] CheckSelection(Snapshot data,IEnumerable<CatalogEntry> choices,CancellationToken ct)
        {
            using var db=Read();
            using var cancel=db.CancelOn(ct);
            var result=new List<CatalogEntry>();
            foreach(var chosen in choices.GroupBy(x=>x.Identity,Info.CI).Select(g=>g.First()))
            {
                ct.ThrowIfCancellationRequested();
                var disk=data.Drive(chosen.Volume);
                var current=ByKey(db,disk,chosen.Key,chosen.Path);
                if(current==null || current.Folder!=chosen.Folder || !Ntfs.Same(current.Path,chosen.Path) ||
                    disk.Online && !current.MatchesCurrent())
                    throw new IOException("“"+Info.Clean(chosen.Name,50)+"” 的位置已变化。请刷新后再选择，原有合集未改动。");
                result.Add(current);
            }
            return result.ToArray();
        }

        internal List<CatalogEntry> ObjectEntries(Snapshot snapshot,ObjectAccount summary,
            IReadOnlyCollection<RelatedPlace> positions,CancellationToken ct)
        {
            if(summary.File!=null)return new List<CatalogEntry>{summary.File};
            var result=new List<CatalogEntry>();
            if(!Exists)return result;
            using var db=Read();
            using var cancel=db.CancelOn(ct);
            foreach(var p in positions.Where(p=>!string.IsNullOrEmpty(p.Path)).GroupBy(p=>(p.Volume,p.Path))
                .Select(g=>g.First()).OrderByDescending(p=>summary.Pieces.Any(x=>x.Disk.Id==p.Volume && x.InScope)))
            {
                ct.ThrowIfCancellationRequested();
                var v=snapshot.Drive(p.Volume);
                if(v==null || v.Generation<=0 || v.IndexError!=null || !Ntfs.Under(p.Path,v.IndexRoot))continue;
                var item=AtPath(db,v,p.Path);
                if(item!=null && !result.Any(x=>x.Identity==item.Identity))result.Add(item);
            }
            return result;
        }
    }
}
