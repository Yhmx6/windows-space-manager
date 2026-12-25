using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

namespace SpaceManager
{
    internal sealed class RelatedPlace
    {
        internal string Volume,Owner,Title,Category,Role,Path,Evidence,Related;
        internal long Bytes,Files;
    }
    internal sealed class IndexedDetail
    {
        internal string Volume="",Key="",Path="",Owner="",Category="",Title="",Role="",Reason="",Related="";
        internal long Generation,Revision,Bytes,Files,Shared,Links,Skipped;
        internal bool Directory;
        internal List<string> Names=new List<string>();
    }
    internal sealed partial class FileIndex
    {
        private readonly SemaphoreSlim searches=new SemaphoreSlim(1);
        private static long Active(IndexSql db,Volume volume)
        {
            if(volume==null || volume.IndexError!=null)throw new IOException("该卷需要重新核对，请按 F5。");
            long g=Head(db,volume.Id);
            if(g==0 || g!=volume.Generation || db.Long("SELECT rev FROM scan WHERE g=$0",g)!=volume.Revision)
                throw new IOException("文件索引已变化，请重新打开。");
            return g;
        }
        private const string BrowseSql=@"
WITH items AS (
 SELECT e.n,e.name,e.k,e.folder,e.dir path,sum(r.bytes) amount,sum(r.logical) logical,
     CASE WHEN count(distinct d.role)=1 THEN min(d.role) ELSE '目录 · '||count(distinct d.role)||' 类用途' END role,
     CASE WHEN count(distinct d.owner)=1 THEN min(d.owner) ELSE '' END owner,
     CASE WHEN count(distinct d.kind)=1 THEN min(d.kind) ELSE '' END kind,
     CASE WHEN count(distinct d.why)=1 THEN min(d.why) ELSE '包含多种用途，请展开查看' END why,
     min(d.related) related
 FROM entry e INDEXED BY by_parent CROSS JOIN roll r ON r.g=e.g AND r.n=e.n JOIN decision d ON d.t=r.t
 WHERE e.g=$0 AND e.p=$1 AND e.folder=1 AND ($2='' OR d.owner=$2) AND ($3='' OR d.kind=$3)
 GROUP BY e.n
 UNION ALL
 SELECT e.n,e.name,e.k,0,NULL,e.bytes,e.logical,d.role,d.owner,d.kind,d.why,d.related
 FROM entry e INDEXED BY by_parent JOIN decision d ON d.t=e.bill WHERE e.g=$0 AND e.p=$1 AND e.folder=0 AND e.bill<>0
 AND ($2='' OR d.owner=$2) AND ($3='' OR d.kind=$3)
)
SELECT name,k,folder,path,amount,logical,role,owner,kind,why,related,count(*) OVER() FROM items ";
        private static string Sort(bool byName)=>byName?" ORDER BY name COLLATE NOCASE,n":" ORDER BY amount DESC,name COLLATE NOCASE,n";
        internal AnalysisPage BrowsePage(NavFrame frame,Volume disk,CancellationToken ct)
        {
            using var db=Read();
            using var cancel=db.CancelOn(ct);
            long g=Active(db,disk);
            ct.ThrowIfCancellationRequested();
            frame.Generation=g;
            if(frame.Owner.StartsWith("more:",StringComparison.Ordinal))return More(db,frame,disk,ct);
            if(frame.Mode=="places")return Locations(db,frame,disk,ct);
            var place=FindFolder(db,g,frame.Path);
            if(!string.IsNullOrEmpty(frame.Key) && place?.Key!=frame.Key)
            {
                string moved=db.Text("SELECT dir FROM entry INDEXED BY by_identity WHERE g=$0 AND k=$1 AND k<>'' AND folder=1",g,frame.Key);
                place=moved==""?null:FindFolder(db,g,moved);
            }
            if(place==null && frame.Key=="" && frame.Owner!="")
            {
                frame.Path="";frame.Mode="places";return Locations(db,frame,disk,ct);
            }
            if(place==null)throw new DirectoryNotFoundException();
            bool bridge = (place.Skip != null || place.Key == "") &&
                db.Long("SELECT count(*) FROM sqlite_master WHERE name='package_root' AND type='table'") != 0 &&
                db.Long(@"SELECT 1 FROM package_root b JOIN entry e ON b.g=e.g AND b.n=e.n
WHERE b.g=$0 AND b.attached=1 AND e.p=$1 LIMIT 1",g,place.Id) != 0;
            if(!bridge && (place.Skip!=null || place.Key==""))throw new IOException("此目录只能查看上次汇总。");
            if(bridge) frame.Mode="registered";
            if(!Ntfs.Same(frame.Path,place.Directory) && frame.Key!="")
            {
                if(frame.Label!="")frame.Label=Path.GetFileName(place.Directory);
                if(frame.Owner.StartsWith("location:",StringComparison.Ordinal))
                {
                    var replacement=db.Text(@"SELECT d.owner FROM roll r JOIN decision d ON d.t=r.t
WHERE r.g=$0 AND r.n=$1 AND d.kind=$2 AND d.owner LIKE 'location:%' ORDER BY r.bytes DESC LIMIT 1",g,place.Id,frame.Category);
                    if(replacement!="")frame.Owner=replacement;
                }
            }
            frame.Path=place.Directory;frame.Key=place.Key;
            var page=new AnalysisPage();
            long bytes=db.Long(@"SELECT coalesce(sum(r.bytes),0) FROM roll r JOIN decision d ON d.t=r.t
WHERE r.g=$0 AND r.n=$1 AND ($2='' OR d.owner=$2) AND ($3='' OR d.kind=$3)",g,place.Id,frame.Owner,frame.Category);
            frame.Bytes=bytes;
            string scope=frame.Owner=="" && frame.Category==""?"全部已计量内容":"仅本分类计入";
            page.Note=(bridge?"仅当前账户已登记的可读包 · ":"")+scope+" "+Info.Bytes(bytes)+"  ·  "+frame.Path+(disk.NeedsCheck || !disk.Online?"  ·  上次结果":"");
            db.Read(BrowseSql+Sort(frame.ByName)+" LIMIT $4 OFFSET $5",r=>
            {
                ct.ThrowIfCancellationRequested();
                var row=new AnalysisRow{Volume=frame.Volume,Name=r.GetString(0),Key=r.GetString(1),Directory=r.GetInt32(2)==1,
                    Path=r.IsDBNull(3)?Ntfs.Combine(frame.Path,r.GetString(0)):r.GetString(3),Bytes=r.GetInt64(4),Logical=r.GetInt64(5),
                    Role=r.GetString(6),Owner=r.GetString(7),Category=r.GetString(8),Reason=r.GetString(9),Related=r.GetString(10)};
                page.Items.Add(row);page.Total=r.GetInt32(11);
            },g,place.Id,frame.Owner,frame.Category,frame.Size,(long)frame.Page*frame.Size);
            return page;
        }
        private static AnalysisPage More(IndexSql db,NavFrame f,Volume disk,CancellationToken ct)
        {
            var page=new AnalysisPage{Note="按已计量容量汇总 · "+Info.Bytes(f.Bytes)+" · 点击位置进入目录"};
            db.Read(@"WITH rest AS (
SELECT d.owner,d.title,d.origin,d.role,d.why,sum(r.bytes) amount FROM roll r JOIN decision d ON d.t=r.t
WHERE r.g=$0 AND r.n=1 AND d.kind=$1 AND (d.owner LIKE 'location:%' OR d.owner LIKE 'candidate:%') GROUP BY d.owner
ORDER BY amount DESC,d.owner LIMIT -1 OFFSET $2)
SELECT owner,title,origin,role,why,amount,count(*) OVER() FROM rest "+(f.ByName?"ORDER BY title COLLATE NOCASE":"ORDER BY amount DESC,owner")+" LIMIT $3 OFFSET $4",
                r=>{
                    ct.ThrowIfCancellationRequested();
                    page.Items.Add(new AnalysisRow{Volume=disk.Id,Name=r.GetString(1),Owner=r.GetString(0),Path=r.GetString(2),Role=r.GetString(3),
                        Reason=r.GetString(4),Bytes=r.GetInt64(5),Directory=true,Mode="position",Category=f.Category});
                    page.Total=r.GetInt32(6);
                },disk.Generation,f.Category,PositionLimit,f.Size,(long)f.Size*f.Page);
            return page;
        }
        private static AnalysisPage Locations(IndexSql db,NavFrame f,Volume disk,CancellationToken ct)
        {
            // 多根对象仅从卷根向下投影，避免跨盘以及同一目录的重复合计。
            var root=FindFolder(db,disk.Generation,disk.IndexRoot);
            if(root==null)throw new IOException("缺少索引根。");
            var list=new AnalysisPage {Note=f.Category+" · 本盘计入 "+Info.Bytes(f.Bytes)+" · 可查看其他磁盘和归属依据"};
            db.Read(BrowseSql+Sort(f.ByName)+" LIMIT $4 OFFSET $5",r=>
            {
                ct.ThrowIfCancellationRequested();
                var row=new AnalysisRow{Volume=f.Volume,Name=r.GetString(0),Key=r.GetString(1),Directory=r.GetInt32(2)==1,
                    Path=r.IsDBNull(3)?Ntfs.Combine(root.Directory,r.GetString(0)):r.GetString(3),Bytes=r.GetInt64(4),Logical=r.GetInt64(5),
                    Role=r.GetString(6),Owner=r.GetString(7),Category=r.GetString(8),Reason=r.GetString(9),Related=r.GetString(10)};
                list.Items.Add(row);list.Total=r.GetInt32(11);
            },disk.Generation,root.Id,f.Owner,f.Category,f.Size,(long)f.Page*f.Size);
            return list;
        }

        internal List<RelatedPlace> Connections(string id)
        {
            using var db=Read();
            var results=new List<RelatedPlace>();
            db.Read(@"SELECT h.vol,d.owner,d.title,d.kind,d.role,d.origin,d.why,d.related,r.bytes,r.files
FROM head h JOIN roll r ON r.g=h.g AND r.n=1 JOIN decision d ON d.t=r.t
WHERE d.owner=$0 OR instr('|'||d.related||'|','|'||$0||'|')>0 ORDER BY r.bytes DESC",r=>
            {
                results.Add(new RelatedPlace{Volume=r.GetString(0),Owner=r.GetString(1),Title=r.GetString(2),Category=r.GetString(3),
                    Role=r.GetString(4),Path=r.GetString(5),Evidence=r.GetString(6),Related=r.GetString(7),Bytes=r.GetInt64(8),Files=r.GetInt64(9)});
            },id);
            return results;
        }
        internal IndexedDetail Detail(Volume v,string key,string path)
        {
            using var db=Read();
            var g=Active(db,v);
            var item=new IndexedDetail{Volume=v.Id,Generation=g,Revision=v.Revision,Key=key,Path=path};
            long id=0;
            db.Read(@"SELECT e.n,ifnull(e.dir,''),e.folder,e.bytes,e.links,ifnull(p.dir,''),e.name,d.kind,d.owner,d.title,d.role,d.why,d.related,e.bill
FROM entry e INDEXED BY by_identity LEFT JOIN entry p ON p.g=e.g AND p.n=e.p LEFT JOIN decision d ON d.t=CASE WHEN e.bill=0 THEN e.tag ELSE e.bill END
WHERE e.g=$0 AND e.k=$1 AND e.k<>'' ORDER BY e.bill DESC,e.n",r=>
            {
                bool folder=r.GetInt32(2)==1;
                var location=folder?r.GetString(1):Ntfs.Combine(r.GetString(5),r.GetString(6));
                item.Names.Add(location);
                if(id!=0)return;
                id=r.GetInt64(0);item.Directory=folder;
                if(!folder){item.Bytes=r.GetInt64(3);item.Files=1;}
                item.Links=r.GetInt64(4);
                if(!r.IsDBNull(7))
                {
                    item.Category=r.GetString(7);item.Owner=r.GetString(8);item.Title=r.GetString(9);item.Role=r.GetString(10);
                    item.Reason=r.GetString(11);item.Related=r.GetString(12);
                }
            },g,key);
            if(id==0 || !item.Names.Any(x=>Ntfs.Same(x,path)))throw new IOException("原对象已变化，无法继续。");
            if(item.Directory)
            {
                db.Read(@"SELECT d.kind,sum(r.bytes),sum(r.files) FROM roll r JOIN decision d ON r.t=d.t
WHERE r.g=$0 AND r.n=$1 GROUP BY d.kind",r=>
                {
                    item.Bytes+=r.GetInt64(1);item.Files+=r.GetInt64(2);
                    if(r.GetString(0)==Kind.Shared)item.Shared+=r.GetInt64(1);
                },g,id);
                db.Read(@"SELECT ifnull(e.dir,p.dir) FROM entry e INDEXED BY skipped LEFT JOIN entry p ON p.g=e.g AND p.n=e.p WHERE e.g=$0 AND e.skip IS NOT NULL",
                    r=>{if(!r.IsDBNull(0) && Ntfs.Inside(r.GetString(0),path))item.Skipped++;},g);
            }
            else if(item.Category==Kind.Shared)item.Shared=item.Bytes;
            return item;
        }

        internal AnalysisPage Search(NavFrame f,Snapshot snapshot,Dictionary<string,Preference> prefs,CancellationToken token)
        {
            var output=new AnalysisPage {Note="查找应用、游戏、项目、文件夹及文件。每项标注所在磁盘。"};
            string query=f.Query.Trim();
            if(query.Length==0)return output;
            searches.Wait(token);
            try
            {
                bool Matches(string name)=>name?.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
                var hits=new List<AnalysisRow>();
                foreach(var a in snapshot.Apps)
                {
                    if(!Matches(a.Name) && !Matches(a.Publisher) && !(prefs.TryGetValue(a.Id,out var pref) && Matches(pref.Tags))) continue;
                    hits.Add(new AnalysisRow{Volume=f.Volume,Name=a.Name,Category=Kind.App,Role=a.Kind+" · 应用",Owner=a.Id,Mode="app",Bytes=a.SizeOn(),Reason=a.Publisher});
                }
                foreach(var disk in snapshot.Volumes.Where(v=>v.Generation>0))
                foreach(var group in disk.Breakdown.Where(x=>Matches(x.Title) && !snapshot.Apps.Any(a=>a.Id==x.Owner)))
                    hits.Add(new AnalysisRow{Volume=disk.Id,Name=group.Title,Mode="places",Directory=true,Owner=group.Owner,Category=group.Kind,
                        Role=disk.Name+" · "+group.Kind,Path=group.Path,Bytes=group.Bytes,Reason=group.Reason});
                var sorted=f.ByName?hits.OrderBy(x=>x.Name,Info.CI):hits.OrderByDescending(x=>x.Bytes);
                int offset=f.Page*f.Size;
                output.Items.AddRange(sorted.Skip(offset).Take(f.Size));
                output.Total=hits.Count;
                token.ThrowIfCancellationRequested();
                using var db=Read();
                using var cancel=db.CancelOn(token);
                string pattern="%"+query.Replace(@"\",@"\\").Replace("%",@"\%").Replace("_",@"\_")+"%";
                // 先限定命中集，再取当前页。取消后不会将旧条件的结果交给新页面。
                string filter=@" FROM head h CROSS JOIN entry e ON e.g=h.g
WHERE e.name LIKE $0 ESCAPE '\' AND e.n>1 AND e.skip IS NULL AND e.k<>''";
                var rows=db.Long("SELECT count(*)"+filter,pattern);
                token.ThrowIfCancellationRequested();
                output.Total=(int)Math.Min(int.MaxValue,output.Total+rows);
                if(output.Items.Count<f.Size && rows>0)
                {
                    var order=f.ByName?" ORDER BY e.name COLLATE NOCASE,h.g,e.n":" ORDER BY e.bytes DESC,h.g,e.n";
                    var sql=@"WITH matches AS (SELECT h.vol,e.*"+filter+order+@" LIMIT $1 OFFSET $2)
SELECT m.vol,m.name,m.k,m.folder,ifnull(m.dir,p.dir),coalesce(m.bytes,(SELECT sum(bytes) FROM roll WHERE g=m.g AND n=m.n),0),
m.logical,d.kind,d.owner,d.role,d.why,d.related,m.bill FROM matches m LEFT JOIN entry p ON p.g=m.g AND p.n=m.p
LEFT JOIN decision d ON d.t=CASE WHEN m.bill=0 THEN m.tag ELSE m.bill END";
                    db.Read(sql,r=>
                    {
                        token.ThrowIfCancellationRequested();
                        var disk=snapshot.Drive(r.GetString(0));if(disk==null)return;
                        bool dir=r.GetInt32(3)!=0;string name=r.GetString(1);
                        string Column(int i)=>r.IsDBNull(i)?"":r.GetString(i);
                        var file=dir?r.GetString(4):Ntfs.Combine(r.GetString(4),name);
                        output.Items.Add(new AnalysisRow{Volume=disk.Id,Name=name,Directory=dir,Key=r.GetString(2),Path=file,
                            Bytes=r.GetInt64(5),Logical=r.IsDBNull(6)?null:(long?)r.GetInt64(6),Category=Column(7),Owner=Column(8),
                            Role=disk.Name+" · "+(!disk.Online?"离线 · ":"")+(dir?"文件夹":r.GetInt64(12)==0?"硬链接 · 未重复计入":Column(9)),
                            Reason=Column(10),Related=Column(11)});
                    },pattern,f.Size-output.Items.Count,Math.Max(0,offset-hits.Count));
                }
                output.Note="跨盘搜索 · "+hits.Count+" 个应用或分类对象，"+rows.ToString("N0")+" 个文件或目录。搜索结果按路径展示，不参与容量合计。";
                return output;
            }
            finally{searches.Release();}
        }
    }
}
