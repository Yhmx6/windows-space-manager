using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    // 纠正只存储用户元数据，绝不进入任务清单。撤销也是一条新记录。
    internal sealed class ReviewRule
    {
        public long Seq {get;set;}
        public string Volume {get;set;}="";
        public string Key {get;set;}="";
        public string Kind {get;set;}="";
        public string Owner {get;set;}="";
        public string Title {get;set;}="";
        public string Role {get;set;}="";
        public string Association {get;set;}="";
        public string Batch {get;set;}="";
        public string Origin {get;set;}="人工";
        public bool Subtree {get;set;}
        public bool Disabled {get;set;}
        public long Prior {get;set;}
        public long Changed {get;set;}
        public ReviewRule Copy()=>(ReviewRule)MemberwiseClone();
    }
    internal sealed partial class Store
    {
        internal List<ReviewRule> Reviews(string volume=null)
        {
            var list=new List<ReviewRule>();
            Query("SELECT seq,doc FROM review_log WHERE ($0 IS NULL OR vol=$0) ORDER BY seq", r=>
            {
                var decision=Info.Read<ReviewRule>(r.GetString(1));decision.Seq=r.GetInt64(0);list.Add(decision);
            },volume);
            return list;
        }
        internal long RuleRevision(string volume)=>Convert.ToInt64(Scalar("SELECT ifnull(max(seq),0) FROM review_log WHERE vol=$0",volume));
        internal void SaveReviews(IEnumerable<ReviewRule> changes)
        {
            Transaction(tx=>
            {
                foreach(var rule in changes)
                {
                    if(string.IsNullOrWhiteSpace(rule.Volume) || string.IsNullOrWhiteSpace(rule.Key))
                        throw new InvalidOperationException("对象身份不稳定，不能保存规则。");
                    using var last=Command("SELECT ifnull(max(seq),0) FROM review_log WHERE vol=$0 AND entity=$1",tx,rule.Volume,rule.Key);
                    rule.Prior=Convert.ToInt64(last.ExecuteScalar());
                    rule.Changed=DateTime.UtcNow.Ticks;
                    Execute("INSERT INTO review_log(vol,entity,doc) VALUES($0,$1,$2)",tx,rule.Volume,rule.Key,Info.Json(rule));
                }
            });
        }
        internal ReviewRule[] UndoReviews(string batch)
        {
            if(string.IsNullOrWhiteSpace(batch))return Array.Empty<ReviewRule>();
            lock(gate)
            {
                var all=Reviews();
                var restore=new List<ReviewRule>();
                string undo=Guid.NewGuid().ToString("N");
                foreach(var g in all.GroupBy(x=>(x.Volume,x.Key)))
                {
                    var current=g.Last();
                    if(current.Batch!=batch)continue;
                    var prev=g.LastOrDefault(x=>x.Batch!=batch);
                    var change=prev?.Copy()??new ReviewRule{Key=current.Key,Volume=current.Volume,Disabled=true};
                    change.Seq=0;change.Batch=undo;change.Origin="撤销";
                    restore.Add(change);
                }
                SaveReviews(restore);
                return restore.ToArray();
            }
        }
    }
}
