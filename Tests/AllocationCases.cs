using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private static void AllocationCases()
        {
            Case("R01 • 账面分项按字节核对，去重、负差、配额和未扫描不互相抵消",()=>{
                var a=new Volume{Id="a",Online=true,Generation=4,Total=10000,Free=1000,Measured=7400,
                    Breakdown={new StoragePart{Kind=Kind.App,Bytes=4000},new StoragePart{Kind=Kind.Archive,Bytes=1300},
                    new StoragePart{Kind=Kind.System,Bytes=1200},new StoragePart{Kind=Kind.Pending,Bytes=500},new StoragePart{Kind=Kind.Shared,Bytes=400}}};
                var b=a.Copy();b.Id="b";
                var old=a.Copy();old.Online=false;old.Free=4000;old.Generation=8;
                var split=new UsageSplit(new[]{a,b,old});
                Eq(split.Personal,10600L);Eq(split.Visible,13000L);Eq(split.SystemFiles,2400L);Eq(split.OutsideFiles,1800L);Eq(split.Gap,3200L);
                Eq(split.Visible+split.OutsideFiles+split.Gap,split.Used);Eq(split.Other,5000L);
                Require(split.Complete && !split.Inconsistent);
                Eq(UsageSplit.Comparable(1536L<<30,2048L<<30),"1536 GiB");
                Eq(UsageSplit.Comparable(1L,2048L<<30),"<0.01 GiB");
                Eq(UsageSplit.Comparable(0,2048L<<30),"0 GiB");
                b.Free=2700;var negative=new UsageSplit(new[]{b});
                Require(negative.Inconsistent);Eq(negative.Gap,-100L);
                Require(new UsageSplit(new[]{a,b}).Inconsistent,"不让其他卷的正差额掩盖矛盾");
                b.Capacity=new DiskCapacity{CallerOnly=true};var quota=new UsageSplit(new[]{a,b});
                Require(!quota.Used.HasValue && !quota.Gap.HasValue && !quota.Other.HasValue);
                b.Generation=0;Require(!new UsageSplit(new[]{a,b}).Complete);
            });
            Case("R02 • 实际 NTFS 目录记录、中文名、卷文件号、根目录边界和取消",()=>{
                string dir=Dir("只读核对目录");
                string file=Blob(dir,"需核对 ✨.dat",16384);
                string other=Blob(dir,"其他记录.bin",8192);
                var key=Ntfs.TryTag(dir);
                var fact=Ntfs.Fact(file);
                var names=new HashSet<string>(StringComparer.Ordinal){Path.GetFileName(file)};
                var rows=DirectoryAllocation.Read(dir,key,names,false,default);
                Eq(rows.Single().Key,fact.TagKey);Eq(rows[0].Bytes,fact.Allocated);
                Eq(rows[0].Label,"其他受限文件");Eq(DirectoryAllocation.Group("pagefile.sys",false,Ntfs.SystemAttr),"其他受限文件");
                Eq(DirectoryAllocation.Group("pagefile.sys",true,Ntfs.SystemAttr),"分页文件");
                try{DirectoryAllocation.Read(dir,Ntfs.TryTag(other),names,false,default);throw new Exception("目录已替换");}
                catch(IOException){}
                try{DirectoryAllocation.Read(dir,key,names,false,new CancellationToken(true));throw new Exception("取消未生效");}
                catch(OperationCanceledException){}
            });
            Case("R03 • 目录证据拒绝越界、重解析点和长度错误，不把两次不同读数强行合计",()=>{
                var buf=Marshal.AllocHGlobal(256);
                try
                {
                    Marshal.Copy(new byte[256],0,buf,256);
                    var names=new HashSet<string>{"X"};
                    var rows=new Dictionary<string,DirectoryAllocation>();
                    void Read()=>DirectoryAllocation.Decode(buf,256,5,false,names,rows);
                    Marshal.WriteInt32(buf,60,2);Marshal.WriteInt16(buf,88,'X');
                    Marshal.WriteInt64(buf,8,20);Marshal.WriteInt64(buf,32,21);Marshal.WriteInt64(buf,72,22);
                    Marshal.WriteInt64(buf,48,4096);
                    foreach(uint flag in new uint[]{Ntfs.Reparse,Ntfs.Offline,Ntfs.Compressed,Ntfs.Sparse,Ntfs.DirectoryFlag})
                    {
                        Marshal.WriteInt32(buf,56,(int)flag);Read();Eq(rows.Count,0);
                    }
                    Marshal.WriteInt32(buf,56,0);Read();Eq(rows.Count,1);
                    foreach(var pair in new[]{(1,2),(240,2),(0,3),(0,220),(0,-1),(0,0),(int.MaxValue,2)})
                    {
                        rows.Clear();Marshal.WriteInt32(buf,0,pair.Item1);Marshal.WriteInt32(buf,60,pair.Item2);
                        try{Read();throw new Exception("未拒绝损坏边界");}catch(InvalidDataException){}
                    }
                }
                finally{Marshal.FreeHGlobal(buf);}
                var ledger=new RestrictedFiles();
                DirectoryAllocation Value(string id,long bytes)=>new DirectoryAllocation{Key=id,Identity=id,Bytes=bytes,Label="受限"};
                ledger.Include(new[]{Value("A",100),Value("A",100),Value("B",200),Value("B",201),Value("C",20)},
                    id=>id=="C",10000);
                Eq(ledger.Count,1);Eq(ledger.Bytes,100L);Eq(ledger.Unverified,2);Eq(ledger.Duplicates,2);
            });
            Case("R04 • 受限文件仅在额外说明出现，已按另一条路径计费的硬链接不再扣减",()=>{
                var folder=Dir("额外说明");
                using var store=new Store(Dir("受限数据库"));
                string first=Blob(folder,"第一路径.bin",8192),alias=Path.Combine(folder,"另一条路径.bin");
                Require(CreateHardLinkW(alias,first,IntPtr.Zero));
                var v=Ntfs.VolumeAt(folder);
                var index=new FileIndex(store);
                var current=index.Update(new Snapshot{Volumes={v}},v.Id,store.Preferences(),default,full:true,testRoot:folder).Drive(v.Id);
                var measured=current.Measured;
                string unbilled=Blob(folder,"仅有目录记录.bin",12288);
                using(var sql=new IndexSql(index.FileName,true))
                {
                    // 模拟目录可列出、另一别名或额外文件不能单独打开的索引状态。
                    Eq(sql.Exec("UPDATE entry SET skip='没有访问权限',k='' WHERE g=$0 AND folder=0 AND bill=0",current.Generation),1);
                    sql.Exec("INSERT INTO entry(g,n,p,depth,name,k,folder,flags,skip) VALUES($0,9999,1,1,$1,'',0,32,'文件正被占用')",current.Generation,Path.GetFileName(unbilled));
                }
                var proof=index.VerifySpace(current,new PackageCatalog(),default,false);
                Eq(proof.Restricted.Count,1);Eq(proof.Restricted.Duplicates,1);
                Eq(proof.Restricted.Bytes,Ntfs.Fact(unbilled).Allocated);Eq(proof.Disk.Measured,measured);
                Eq(proof.Disk.Revision,current.Revision);
                using var check=index.Read();Eq(check.Long("SELECT count(*) FROM entry WHERE g=$0 AND skip IS NOT NULL AND bill=0",current.Generation),2L);
            });
        }
    }
}
