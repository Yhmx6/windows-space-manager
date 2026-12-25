using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    // 目录项是一次只读查询结果。实体的身份由卷和带创建时间的文件标识组成。
    // 单独保留最后路径，原位新文件不继承旧项目的身份。
    internal sealed class CatalogEntry
    {
        internal string Volume="",Key="",Path="",Kind="",Owner="",Title="",Role="",Reason="",Related="";
        internal long Bytes,Logical,Changed,Count,Flags;
        internal bool Folder,Charged,Offline;
        internal CatalogEntry Poster;
        internal string Name => System.IO.Path.GetFileName(Path);
        internal string Identity => Volume+"|"+Key;
        internal string Type => Folder?"文件夹":System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
        internal bool MatchesCurrent(bool requireVersion=false)
        {
            try
            {
                if(Offline || Key.Length==0 || !Ntfs.IsDrivePath(Path) || !Ntfs.LocalDrive(Path) ||
                    !Ntfs.SafeParents(Path,out _) || Ntfs.VolumeAt(Path).Id!=Volume)return false;
                using var h=Ntfs.Open(Path);
                var f=Ntfs.Fact(h,Path);
                return !Ntfs.Indirect(f.Flags) && f.Folder==Folder && f.TagKey==Key &&
                    (!requireVersion || Changed==f.Changed) && Ntfs.Same(Ntfs.FinalName(h),Path);
            }
            catch(Exception e) when(Discovery.Recoverable(e)){return false;}
        }
        internal StoragePart ToPart()=>new StoragePart{
            Owner=Owner,Kind=Kind,Title=Name,Role=Role,Reason=Reason,Path=Path,Bytes=Bytes,
            Files=Count,Association=Related,Entry=this
        };
    }

    internal sealed class CatalogPage
    {
        internal readonly List<CatalogEntry> Rows=new List<CatalogEntry>();
        internal bool HasMore;
        internal long TotalBytes,TotalFiles;
    }

    internal sealed partial class FileIndex
    {
        private const string ChargedFiles="folder=0 AND skip IS NULL AND bill>0 AND bytes>0";
        private const string EmptyFiles="folder=0 AND skip IS NULL AND bill>0 AND bytes=0";
        internal const string CatalogSchema="CREATE INDEX IF NOT EXISTS by_size ON entry(g,bytes DESC,n,bill) WHERE "+ChargedFiles+
            ";CREATE INDEX IF NOT EXISTS by_empty_charge ON entry(g,bill) WHERE "+EmptyFiles;

        private const string CatalogColumns=@"e.k,ifnull(e.dir,p.dir),e.name,e.folder,e.flags,e.changed,
CASE WHEN e.folder=1 THEN (SELECT coalesce(sum(bytes),0) FROM roll WHERE g=e.g AND n=e.n) ELSE e.bytes END,
ifnull(e.logical,0),CASE WHEN e.folder=1 THEN (SELECT coalesce(sum(files),0) FROM roll WHERE g=e.g AND n=e.n) ELSE 1 END,
e.bill,d.kind,d.owner,d.title,d.role,d.why,d.related";
        private const string CatalogJoins=@" LEFT JOIN entry p ON p.g=e.g AND p.n=e.p
LEFT JOIN decision d ON d.g=e.g AND d.t=CASE WHEN e.bill>0 THEN e.bill ELSE e.tag END ";
        private static CatalogEntry ReadEntry(SqliteDataReader row,Volume v)
        {
            string Text(int n)=>row.IsDBNull(n)?"":row.GetString(n);
            bool folder=row.GetInt64(3)==1;
            return new CatalogEntry{Volume=v.Id,Key=Text(0),Path=folder?Text(1):Ntfs.Combine(Text(1),Text(2)),
                Folder=folder,Flags=row.GetInt64(4),Changed=row.GetInt64(5),Bytes=row.GetInt64(6),Logical=row.GetInt64(7),
                Count=row.GetInt64(8),Charged=folder || row.GetInt64(9)>0,Kind=Text(10),Owner=Text(11),Title=Text(12),
                Role=Text(13),Reason=Text(14),Related=Text(15),Offline=!v.Online};
        }

        // 在同一只读事务里解析一批引用，可跨盘。优先返回原路径，硬链接的其他名称不产生第二份占用。
        internal static CatalogEntry ByKey(IndexSql db,Volume v,string key,string preferred="")
        {
            if(v==null || v.Generation<=0 || string.IsNullOrEmpty(key))return null;
            var g=Active(db,v);
            CatalogEntry result=null;
            db.Read("SELECT "+CatalogColumns+" FROM entry e INDEXED BY by_identity "+CatalogJoins+@"
WHERE e.g=$0 AND e.k=$1 AND e.k<>'' AND e.n>1 AND e.skip IS NULL ORDER BY e.bill DESC,e.n",r=>{
                var current=ReadEntry(r,v);
                if(result==null || Ntfs.Same(preferred,current.Path))result=current;
            },g,key);
            return result;
        }
        internal static CatalogEntry AtPath(IndexSql db,Volume v,string path)
        {
            if(v==null || v.Generation<=0 || !Ntfs.IsDrivePath(path) || !Ntfs.Under(path,v.IndexRoot))return null;
            var g=Active(db,v);
            var parent=FindFolder(db,g,Path.GetDirectoryName(path));
            if(parent==null)return null;
            CatalogEntry result=null;
            db.Read("SELECT "+CatalogColumns+" FROM entry e INDEXED BY by_parent "+CatalogJoins+@"
WHERE e.g=$0 AND e.p=$1 AND e.name=$2 COLLATE NOCASE AND e.k<>'' AND e.skip IS NULL ORDER BY e.name=$2",r=>{
                var current=ReadEntry(r,v);
                if(Ntfs.Same(path,current.Path))result=current;
            },g,parent.Id,Path.GetFileName(path));
            return result;
        }
        internal CatalogEntry AtPath(Volume v,string path)
        {
            if(!Exists)return null;
            using var db=Read();
            return AtPath(db,v,path);
        }

        // 文件类直接投影为实际计量的文件。只读取每盘需要的前若干项，跨盘归并保留稳定顺序。
        // 对旧索引可读，下一次写入时自动创建大小索引。
        internal CatalogPage CategoryFiles(IEnumerable<Volume> volumes,string kind,int offset,int size,CancellationToken token)
        {
            if(!Kind.ByFile(kind) || size is <1 or >512 || offset<0)
                throw new ArgumentOutOfRangeException();
            var page=new CatalogPage();
            using var db=Read();
            using var cancel=db.CancelOn(token);
            var hint=db.Long("SELECT 1 FROM sqlite_master WHERE type='index' AND name='by_size'")!=0?" INDEXED BY by_size ":" ";
            bool hasEmpty=db.Long("SELECT 1 FROM sqlite_master WHERE type='index' AND name='by_empty_charge'")!=0;
            var scope=new List<Volume>();
            var sources=new List<string>();
            var args=new List<object>{kind,offset,size+1};
            foreach(var v in volumes.GroupBy(x=>x.Id,Info.CI).Select(x=>x.First()).OrderBy(x=>x.Id,Info.CI))
            {
                token.ThrowIfCancellationRequested();
                if(v.Generation<=0 || !v.Breakdown.Any(p=>p.Kind==kind && p.Bytes>0))continue;
                var g=Active(db,v);
                var parts=v.Breakdown.Where(x=>x.Kind==kind).ToArray();
                page.TotalBytes=checked(page.TotalBytes+parts.Sum(x=>x.Bytes));
                long zero=db.Long("SELECT count(*) FROM entry "+(hasEmpty?"INDEXED BY by_empty_charge ":"")+
                    "WHERE g=$0 AND "+EmptyFiles+" AND bill IN (SELECT t FROM decision WHERE g=$0 AND kind=$1)",g,kind);
                page.TotalFiles=checked(page.TotalFiles+Math.Max(0,parts.Sum(x=>x.Files)-zero));
                // 合并各盘已排序的名次。先确定这一页的主键，最后才为显示行解析路径。
                var parameter="$"+args.Count;
                sources.Add("SELECT g,n,bytes,"+scope.Count+" AS disk FROM entry"+hint+" WHERE g="+parameter+" AND "+ChargedFiles+
                    " AND bill IN (SELECT t FROM decision WHERE g="+parameter+" AND kind=$0) ORDER BY bytes DESC,n");
                args.Add(g);scope.Add(v);
            }
            if(sources.Count==0)return page;
            // 同大小文件可能有数十万，单盘按索引直接截取，多盘先限制每支，再归并可见页。
            string ranked=sources.Count==1?sources[0]:string.Join(" UNION ALL ",sources.Select(q=>
                "SELECT * FROM ("+q+" LIMIT ($1+$2))"))+" ORDER BY bytes DESC,disk,n";
            var sql="WITH ranked AS MATERIALIZED ("+ranked+
                " LIMIT $2 OFFSET $1) SELECT "+CatalogColumns+
                ",a.disk FROM ranked a CROSS JOIN entry e ON e.g=a.g AND e.n=a.n "+CatalogJoins+
                " ORDER BY a.bytes DESC,a.disk,a.n";
            db.Read(sql,r=>{
                if(page.Rows.Count==size){page.HasMore=true;return;}
                page.Rows.Add(ReadEntry(r,scope[r.GetInt32(16)]));
            },args.ToArray());
            return page;
        }

        // 合集和关系选择器只返回已发布索引中的具体文件或目录。路径查找将反斜杠、% 和 _ 视为普通字符。
        internal CatalogPage BrowseCatalog(IEnumerable<Volume> volumes,string query,int offset,int size,CancellationToken token,
            string parentPath=null,string kind=null)
        {
            if(size is <1 or >200 || offset<0)throw new ArgumentOutOfRangeException();
            var page=new CatalogPage();
            if(!Exists)return page;
            using var db=Read();
            using var cancel=db.CancelOn(token);
            query=(query??"").Trim().Replace('/','\\');
            var pathQuery=query.Contains("\\");
            var pattern="%"+query.Replace(@"\",@"\\").Replace("%",@"\%").Replace("_",@"\_")+"%";
            var sources=new List<string>();
            var scope=new List<Volume>();
            var args=new List<object>{pattern,size+1,offset};
            string byName=pathQuery?@"(CASE WHEN e.folder=1 THEN e.dir ELSE rtrim(p.dir,'\')||'\'||e.name END) LIKE $0 ESCAPE '\'":
                @"e.name LIKE $0 ESCAPE '\'";
            foreach(var v in volumes.Where(v=>v.Generation>0 && v.IndexError==null).GroupBy(v=>v.Id,Info.CI).Select(g=>g.First()).OrderBy(v=>v.Name,Info.CI))
            {
                token.ThrowIfCancellationRequested();
                if(parentPath!=null && !Ntfs.Inside(parentPath,v.IndexRoot))continue;
                long g=Active(db,v);
                var parent=parentPath==null?null:FindFolder(db,g,parentPath);
                if(parentPath!=null && parent==null)continue;
                string table=pathQuery?
                    "entry p INDEXED BY by_level CROSS JOIN entry e INDEXED BY by_parent ON e.g=p.g AND e.p=p.n":"entry e";
                string joins=" ";
                if(kind!=null)joins+=" JOIN decision d ON d.g=e.g AND d.t=CASE WHEN e.bill>0 THEN e.bill ELSE e.tag END ";
                string where=" WHERE "+(pathQuery?"p.folder=1 AND p.g=$"+args.Count+" AND ":"")+
                    "e.g=$"+args.Count+" AND e.n>1 AND e.skip IS NULL AND e.k<>'' AND "+byName;
                args.Add(g);
                if(pathQuery && query.LastIndexOf('\\')>0)
                {
                    string pre=query.Substring(0,query.LastIndexOf('\\'));
                    where+=" AND p.dir LIKE $"+args.Count+@" ESCAPE '\'";
                    args.Add("%"+pre.Replace(@"\",@"\\").Replace("%",@"\%").Replace("_",@"\_")+"%");
                }
                if(parent!=null){where+=" AND e.p=$"+args.Count;args.Add(parent.Id);}
                if(kind!=null){where+=" AND d.kind=$"+args.Count+" AND (e.folder=1 OR e.bill>0)";args.Add(kind);}
                sources.Add("SELECT e.g,e.n,e.name,e.folder,"+scope.Count+" AS disk FROM "+table+joins+where);
                scope.Add(v);
            }
            if(sources.Count==0)return page;
            string order=parentPath!=null?"5,4 DESC,3 COLLATE NOCASE,2":"5,2";
            string whereOrder=parentPath!=null?"a.disk,a.folder DESC,a.name COLLATE NOCASE,a.n":"a.disk,a.n";
            db.Read("WITH ranked AS MATERIALIZED ("+string.Join(" UNION ALL ",sources)+" ORDER BY "+order+
                " LIMIT $1 OFFSET $2) SELECT "+CatalogColumns+",a.disk FROM ranked a CROSS JOIN entry e ON e.g=a.g AND e.n=a.n "+
                CatalogJoins+" ORDER BY "+whereOrder,r=>{
                    if(page.Rows.Count==size){page.HasMore=true;return;}
                    page.Rows.Add(ReadEntry(r,scope[r.GetInt32(16)]));
                },args.ToArray());
            return page;
        }
    }
}
