using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpaceManager
{
    internal sealed class SavedLocation
    {
        public string Volume {get;set;}="";
        public string Key {get;set;}="";
        public string Path {get;set;}="";
        public bool Folder {get;set;}
        internal string Identity=>Volume+"|"+Key;
        internal static SavedLocation From(CatalogEntry item)=>new SavedLocation{
            Volume=item.Volume,Key=item.Key,Path=item.Path,Folder=item.Folder};
    }
    internal sealed class RelationRule
    {
        public SavedLocation From {get;set;}
        public SavedLocation To {get;set;}
        public string Action {get;set;}="";
        public string Reason {get;set;}="";
        public long At {get;set;}
        internal SavedLocation Other(string id)=>From.Identity==id?To:From;
    }

    internal sealed partial class Store
    {
        private const string RelationSchema=@"
CREATE TABLE IF NOT EXISTS link_choices(a TEXT NOT NULL,b TEXT NOT NULL,doc TEXT NOT NULL,
 PRIMARY KEY(a,b)) WITHOUT ROWID;
CREATE INDEX IF NOT EXISTS by_link_end ON link_choices(b);
";
        private static (string a,string b) PairIds(string a,string b)=>string.CompareOrdinal(a,b)<0?(a,b):(b,a);
        internal void SetLink(CatalogEntry from,CatalogEntry to,string action,string reason="")
        {
            if(from==null || to==null || from.Key=="" || to.Key=="" || from.Volume=="" || to.Volume=="" ||
                from.Identity==to.Identity || action is not ("manual" or "confirm" or "hide" or "reset"))
                throw new ArgumentException("请选择两个不同且身份明确的对象。");
            var pair=PairIds(from.Identity,to.Identity);
            if(action=="reset"){Execute("DELETE FROM link_choices WHERE a=$0 AND b=$1",null,pair.a,pair.b);return;}
            var value=new RelationRule{From=SavedLocation.From(from),To=SavedLocation.From(to),
                Action=action,Reason=Info.Clean(reason,180),At=DateTime.UtcNow.Ticks};
            Execute("INSERT OR REPLACE INTO link_choices(a,b,doc) VALUES($0,$1,$2)",null,pair.a,pair.b,Info.Json(value));
        }
        internal List<RelationRule> LinkRules(string id)
        {
            var items=new List<RelationRule>();
            Query("SELECT doc FROM link_choices WHERE a=$0 OR b=$0",r=>{
                var rule=Info.Read<RelationRule>(r.GetString(0));
                if(rule?.From!=null && rule.To!=null && (rule.From.Identity==id || rule.To.Identity==id))items.Add(rule);
            },id);
            return items;
        }
    }

    internal sealed class RelationHit
    {
        internal CatalogEntry Other;
        internal string Type="",Reason="",Source="",Action="";
        internal long Checked;
        internal bool Uncertain,Incoming,Missing;
        internal RelationHit Copy()=>(RelationHit)MemberwiseClone();
        internal bool Hidden=>Action=="hide";
        internal bool Manual=>Action is "manual" or "confirm";
        internal string Label=>Incoming?Type switch{
            "工程引用"=>"引用此项","代理媒体"=>"使用此代理","项目依赖"=>"依赖此项","版本来源"=>"派生版本",
            "贴图"=>"使用此贴图","模型数据"=>"引用此模型","创建工具"=>"相关作品","共同素材"=>"使用此素材",
            "程序归属"=>"所属程序","工程成员"=>"所属工程","材质库"=>"引用此材质","导出成品"=>"来源工程",_=>Type}:Type;
        internal string State=>Missing?"位置待核实":Other.Offline?"磁盘离线":Uncertain?"待核实":
            Action=="confirm"?"已确认":Action=="manual"?"人工添加":"有记录";
    }

    internal sealed class RelationRead
    {
        internal CatalogEntry Center;
        internal List<RelationHit> Items=new List<RelationHit>();
        internal List<RelationHit> Hidden=new List<RelationHit>();
        internal int Sources,Skipped,Missing;
        internal bool Limited;
        internal string Note="";
        internal readonly List<string> Unmatched=new List<string>();
        internal int CrossDisk=>Items.Count(x=>x.Other.Volume!=Center.Volume && !x.Missing);
    }

    // 原始关系是有方向的。画板按中心读取一层，反向查看使用同一证据；人工选择单独叠加。
    internal sealed class RelationMap
    {
        private readonly Dictionary<string,Dictionary<string,RelationHit>> neighbors=
            new Dictionary<string,Dictionary<string,RelationHit>>(Info.CI);
        internal readonly Dictionary<string,int> Unresolved=new Dictionary<string,int>(Info.CI);
        internal readonly Dictionary<string,List<string>> Unmatched=new Dictionary<string,List<string>>(Info.CI);
        internal readonly Dictionary<string,string> Notices=new Dictionary<string,string>(Info.CI);
        internal int Sources,Skipped,Edges;
        internal bool Limited;
        internal string Fingerprint;
        internal readonly HashSet<string> Focused=new HashSet<string>(Info.CI);
        internal bool Full;
        internal void Miss(CatalogEntry origin,string explanation="缺少足够的本机证据。")
        {
            if(origin==null)return;
            var id=origin.Identity;
            Unresolved[id]=(Unresolved.TryGetValue(id,out int old)?old:0)+1;
            if(!Unmatched.TryGetValue(id,out var details))Unmatched[id]=details=new List<string>();
            if(details.Count<12)details.Add(Info.Clean(explanation,220));
        }
        internal void Connect(CatalogEntry a,CatalogEntry b,string type,string reason,string source,long stamp,bool uncertain=false)
        {
            if(a==null || b==null || a.Identity==b.Identity || a.Key=="" || b.Key=="")return;
            if(Edges>=24000){Limited=true;return;}
            void Insert(CatalogEntry first,CatalogEntry last,bool incoming)
            {
                if(!neighbors.TryGetValue(first.Identity,out var list))
                    neighbors.Add(first.Identity,list=new Dictionary<string,RelationHit>(Info.CI));
                if(list.TryGetValue(last.Identity,out var older))
                {
                    if(older.Uncertain!=uncertain && !older.Uncertain)return;
                    if(older.Uncertain==uncertain && older.Type!="工程成员" && older.Type!="程序归属")
                    {
                        if(older.Reason.Length<380 && !older.Reason.Contains(reason))older.Reason+="\n"+reason;
                        return;
                    }
                }
                list[last.Identity]=new RelationHit{Other=last,Incoming=incoming,Type=type,Reason=reason,Source=source,
                    Checked=stamp,Uncertain=uncertain};
            }
            Insert(a,b,false);Insert(b,a,true);Edges++;
        }
        internal IEnumerable<RelationHit> Linked(string identity)=>neighbors.TryGetValue(identity,out var edges)?
            edges.Values:Enumerable.Empty<RelationHit>();
        internal void Forward(CatalogEntry first,CatalogEntry target,string kind,string reason,string source,long at,bool tentative)
        {
            if(!neighbors.TryGetValue(first.Identity,out var links))
                neighbors[first.Identity]=links=new Dictionary<string,RelationHit>(Info.CI);
            if(!links.ContainsKey(target.Identity))
                links.Add(target.Identity,new RelationHit{Other=target,Type=kind,Source=source,Reason=reason,Checked=at,Uncertain=tentative});
        }
        internal RelationRead Read(CatalogEntry center,Store db,Func<SavedLocation,CatalogEntry> resolve)
        {
            string id=center.Identity;
            var result=new RelationRead{Center=center,Sources=Sources,Skipped=Skipped,Limited=Limited,
                Missing=Unresolved.TryGetValue(id,out var missing)?missing:0,Note=Notices.TryGetValue(id,out var note)?note:""};
            if(Unmatched.TryGetValue(id,out var messages))result.Unmatched.AddRange(messages);
            var hits=neighbors.TryGetValue(id,out var known)?
                known.ToDictionary(pair=>pair.Key,pair=>pair.Value.Copy(),Info.CI):new Dictionary<string,RelationHit>(Info.CI);
            foreach(var rule in db.LinkRules(id))
            {
                var saved=rule.Other(id);
                hits.TryGetValue(saved.Identity,out var automatic);
                var target=automatic?.Other??resolve(saved);
                bool gone=target==null;
                target??=new CatalogEntry{Volume=saved.Volume,Path=saved.Path,Key=saved.Key,Folder=saved.Folder,Offline=true};
                var linked=new RelationHit{Other=target,Action=rule.Action,Type=automatic?.Type??"人工关联",
                    Reason=rule.Reason!=""?rule.Reason:rule.Action=="hide"?"已由你排除。":"已由你指定关联。",
                    Incoming=automatic?.Incoming??false,Checked=rule.At,Missing=gone,
                    Source=automatic?.Source??"本机人工记录"};
                if(automatic!=null)linked.Reason+="\n原始依据  "+automatic.Reason;
                if(linked.Hidden){result.Hidden.Add(linked);hits.Remove(saved.Identity);}
                else hits[saved.Identity]=linked;
            }
            result.Items=hits.Values.OrderBy(x=>x.Missing).ThenBy(x=>x.Uncertain)
                .ThenBy(x=>x.Other.Volume==center.Volume).ThenByDescending(x=>x.Manual)
                .ThenBy(x=>x.Other.Path,Info.CI).ToList();
            return result;
        }
    }
}
