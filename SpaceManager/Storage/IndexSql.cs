using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace SpaceManager
{
    internal sealed class IndexSql:IDisposable
    {
        internal readonly SqliteConnection Db;
        private SqliteTransaction tx;
        internal SqliteTransaction Transaction => tx;
        private readonly Dictionary<string,SqliteCommand> prepared=new Dictionary<string,SqliteCommand>();
        internal IndexSql(string file,bool write)
        {
            Db=new SqliteConnection(new SqliteConnectionStringBuilder{
                DataSource=file,Mode=write?SqliteOpenMode.ReadWriteCreate:SqliteOpenMode.ReadOnly,Pooling=false,DefaultTimeout=6
            }.ToString());
            try
            {
                if(!Ntfs.SafeParents(file,out var why,false) ||
                   (File.Exists(file) && (!Ntfs.SafeParents(file,out _) || Ntfs.Fact(file).Links!=1)))
                    throw new IOException("索引位置无效或存在重定向。"+why);
                Db.Open();
                Exec("PRAGMA trusted_schema=OFF; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=6000; PRAGMA cache_size=-32768; PRAGMA temp_store=FILE;");
                if(write)
                {
                    if(Long("PRAGMA user_version")>1)throw new IOException("文件索引由更高版本创建，已保留原数据。");
                    Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA wal_autocheckpoint=2048; PRAGMA journal_size_limit=16777216;");
                    if(Long("PRAGMA user_version")==0)Initialize();
                    Exec(ProductArtwork.CreateIndex);
                    Exec(LocalClassifier.CreatePlatformIndex);
                    Exec(FileIndex.PackageSchema);
                    Exec(FileIndex.LargeIndex);
                    Exec(FileIndex.CatalogSchema);
                    Exec(FileIndex.ReferenceSchema);
                    Exec(SpaceHistory.Init);
                }
                else {Exec("PRAGMA query_only=ON;");tx=Db.BeginTransaction(deferred:true);}
            }
            catch {Db.Dispose();throw;}
        }
        private void Initialize()
        {
            if(Long("SELECT count(*) FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'")!=0)
                throw new IOException("同名文件不是空间索引，已停止写入。");
            Begin();
            Exec(@"
CREATE TABLE scan(g INTEGER PRIMARY KEY AUTOINCREMENT,vol TEXT NOT NULL,root TEXT NOT NULL,full INTEGER NOT NULL,
 checked INTEGER DEFAULT 0,stamp TEXT,rev INTEGER DEFAULT 0,doc TEXT);
CREATE TABLE head(vol TEXT PRIMARY KEY,g INTEGER NOT NULL UNIQUE REFERENCES scan(g));
CREATE TABLE dirty(vol TEXT NOT NULL,path TEXT NOT NULL,seq INTEGER NOT NULL,PRIMARY KEY(vol,path)) WITHOUT ROWID;
-- 同一实体可有多个路径。tag 记录路径提供的证据，bill 仅在实际主记账行非零。
-- 文件路径由父目录和名称拼接，避免保存百万次冗长的父路径。
CREATE TABLE entry(g INTEGER NOT NULL,n INTEGER NOT NULL,p INTEGER NOT NULL,depth INTEGER NOT NULL,
 name TEXT NOT NULL,k TEXT NOT NULL,folder INTEGER NOT NULL,dir TEXT,bytes INTEGER,logical INTEGER,
 changed INTEGER,links INTEGER,flags INTEGER,skip TEXT,marker TEXT,tag INTEGER NOT NULL DEFAULT 0,bill INTEGER NOT NULL DEFAULT 0,
 PRIMARY KEY(g,n)) WITHOUT ROWID;
CREATE INDEX skipped ON entry(g,skip) WHERE skip IS NOT NULL;
CREATE INDEX markers ON entry(g,marker) WHERE marker IS NOT NULL;
CREATE INDEX by_parent ON entry(g,p,n);
CREATE INDEX by_identity ON entry(g,k) WHERE k<>'';
CREATE INDEX by_directory ON entry(g,dir COLLATE NOCASE) WHERE folder=1;
CREATE INDEX by_level ON entry(g,depth) WHERE folder=1;
CREATE TABLE decision(t INTEGER PRIMARY KEY,g INTEGER NOT NULL,kind TEXT NOT NULL,owner TEXT NOT NULL,title TEXT NOT NULL,
 role TEXT NOT NULL,why TEXT NOT NULL,related TEXT NOT NULL,origin TEXT NOT NULL);
CREATE INDEX by_owner ON decision(g,owner);
CREATE TABLE roll(g INTEGER NOT NULL,n INTEGER NOT NULL,t INTEGER NOT NULL,bytes INTEGER NOT NULL,logical INTEGER NOT NULL,
 files INTEGER NOT NULL, PRIMARY KEY(g,n,t)) WITHOUT ROWID;
CREATE TABLE ai_cache(digest TEXT PRIMARY KEY,doc TEXT NOT NULL,expires INTEGER NOT NULL);
PRAGMA user_version=1;");
            Commit();
        }
        private SqliteCommand Prepare(string sql,object[] values)
        {
            if(!prepared.TryGetValue(sql,out var cmd))
            {
                cmd=Db.CreateCommand();cmd.CommandText=sql;
                for(int i=0;i<values.Length;i++)cmd.Parameters.AddWithValue("$"+i,values[i]??DBNull.Value);
                prepared.Add(sql,cmd);
            }
            else for(int i=0;i<values.Length;i++)cmd.Parameters[i].Value=values[i]??DBNull.Value;
            cmd.Transaction=tx;
            return cmd;
        }
        private CancellationToken cancellation;
        internal CancellationTokenRegistration CancelOn(CancellationToken token)
        {
            cancellation=token;
            var handle=Db.Handle;
            return token.Register(()=>SQLitePCL.raw.sqlite3_interrupt(handle));
        }
        internal int Exec(string sql,params object[] args)
        {
            cancellation.ThrowIfCancellationRequested();
            try{return Prepare(sql,args).ExecuteNonQuery();}
            catch(SqliteException) when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
        }
        internal object Scalar(string sql,params object[] args)
        {
            cancellation.ThrowIfCancellationRequested();
            try{return Prepare(sql,args).ExecuteScalar();}
            catch(SqliteException) when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
        }
        internal long Long(string sql,params object[] args)
        {
            var value=Scalar(sql,args);
            return value==null || value is DBNull ? 0L : Convert.ToInt64(value);
        }
        internal string Text(string sql,params object[] args)=>Scalar(sql,args) as string??"";
        internal void Read(string sql,Action<SqliteDataReader> accept,params object[] args)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                using var rows=Prepare(sql,args).ExecuteReader();
                while(rows.Read()){cancellation.ThrowIfCancellationRequested();accept(rows);}
            }
            catch(SqliteException) when(cancellation.IsCancellationRequested){throw new OperationCanceledException(cancellation);}
        }
        internal void Begin()
        {
            if(tx!=null)throw new InvalidOperationException("重复的索引事务");
            tx=Db.BeginTransaction();
        }
        internal void Commit()
        {
            tx.Commit();tx.Dispose();tx=null;
        }
        internal void Checkpoint()=>Exec("PRAGMA wal_checkpoint(PASSIVE)");
        public void Dispose()
        {
            foreach(var cmd in prepared.Values)cmd.Dispose();
            tx?.Dispose();Db.Dispose();
        }
    }

    internal sealed partial class FileIndex
    {
        private readonly Store store;
        internal string FileName {get; private set;}
        private readonly object writer=new object();
        internal FileIndex(Store store)
        {
            this.store=store;
            string selected=store.Get("indexFile");
            FileName=Path.Combine(store.DirectoryPath,System.Text.RegularExpressions.Regex.IsMatch(selected,@"^index-[0-9a-f]{32}\.db$")?selected:"index.db");
        }
        internal bool RecoverIfDamaged()
        {
            lock(writer)
            {
                if(!Exists)return false;
                try
                {
                    using var check=Read();
                    if(check.Long("PRAGMA user_version")==1 && check.Text("PRAGMA quick_check")=="ok" &&
                       check.Long("SELECT count(*) FROM sqlite_master WHERE name IN ('entry','roll','decision','head','scan')")==5)return false;
                }
                catch(SqliteException ex) when(ex.SqliteErrorCode==11 || ex.SqliteErrorCode==26){}
                // 不覆盖、删除或移动原文件。损坏时另建一个本程序使用的新索引。
                string name="index-"+Guid.NewGuid().ToString("N")+".db";
                string path=Path.Combine(store.DirectoryPath,name);
                using(var fresh=new IndexSql(path,true))fresh.Checkpoint();
                store.Set("indexFile",name);FileName=path;
                return true;
            }
        }
        internal IndexSql Read()=>new IndexSql(FileName,false);
        internal IndexSql Write()=>new IndexSql(FileName,true);
        internal bool Exists=>File.Exists(FileName);
        internal static long Head(IndexSql sql,string vol)=>sql.Long("SELECT g FROM head WHERE vol=$0",vol);
        internal void MarkDirty(string vol,IEnumerable<string> paths,long seq)
        {
            lock(writer)
            {
                using var db=Write();
                db.Begin();
                foreach(var p in paths.Select(Ntfs.Normalize).Where(Ntfs.IsDrivePath).Distinct(Info.CI))db.Exec("INSERT OR REPLACE INTO dirty(vol,path,seq) VALUES($0,$1,$2)",vol,p,seq);
                db.Commit();
            }
        }
        internal string[] Pending(string id)
        {
            if(!Exists)return Array.Empty<string>();
            using var db=Read();
            var set=new List<string>();db.Read("SELECT path FROM dirty WHERE vol=$0",r=>set.Add(r.GetString(0)),id);
            return set.ToArray();
        }
        private static void DropOld(IndexSql sql,string vol,CancellationToken cancel)
        {
            var ids=new List<long>();
            sql.Read("SELECT g FROM scan WHERE vol=$0 AND g NOT IN (SELECT g FROM head)",r=>ids.Add(r.GetInt64(0)),vol);
            foreach(var g in ids)
            {
                foreach(string t in new[]{"entry","roll"})
                {
                    long step=0;
                    while(true)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var limit=sql.Long("SELECT max(n) FROM (SELECT n FROM "+t+" WHERE g=$0 AND n>$1 ORDER BY n LIMIT 12000)",g,step);
                        if(limit==0)break;
                        sql.Exec("DELETE FROM "+t+" WHERE g=$0 AND n<=$1",g,limit);
                        step=limit;
                    }
                }
                sql.Exec("DELETE FROM package_root WHERE g=$0;DELETE FROM decision WHERE g=$0;DELETE FROM scan WHERE g=$0;",g);
            }
        }
        internal static string[] Issues(IndexSql sql,long generation)
        {
            var rows=new List<string>();
            sql.Read("SELECT skip,count(*) FROM entry WHERE g=$0 AND skip IS NOT NULL GROUP BY skip ORDER BY count(*) DESC LIMIT 24",
                r=>rows.Add(r.GetString(0)+"  ·  "+r.GetInt64(1).ToString("N0")+" 项"),generation);
            return rows.ToArray();
        }
    }
}
