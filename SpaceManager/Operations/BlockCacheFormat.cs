using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Threading;

namespace SpaceManager
{
    // Chromium Windows blockfile v3。只核对固定格式头、分配位、桶和地址；不解释键、访问地址或网页内容。
    // 规范依据见 Docs/清理规则.md。只在明确支持的产品版本和位置调用。
    internal sealed class BlockCacheFormat : IDisposable
    {
        private const int BlockHeader=8192, IndexHeader=368, MaxSlots=(BlockHeader-80)*8;
        private static readonly int[] Widths={36,256,1024,4096};
        private readonly Dictionary<int,Block> blocks=new Dictionary<int,Block>();
        private readonly Dictionary<int,long> externals=new Dictionary<int,long>();
        private readonly HashSet<int> referenced=new HashSet<int>();
        private readonly HashSet<uint> records=new HashSet<uint>();
        private readonly CancellationToken cancel;
        private readonly string root;
        private int last, items, buckets;
        private uint statistics;
        private FileStream index;
        private sealed class Block
        {
            internal FileStream Stream;
            internal byte[] Allocation;
            internal int Width,Capacity,Next,Declared,Visited;
        }
        internal BlockCacheFormat(string folder,CancellationToken token){root=folder;cancel=token;}
        private static void Check(bool valid,string why)
        {
            if (!valid) throw new InvalidDataException(why);
        }
        private static byte[] Read(FileStream stream,int size)
        {
            var data=new byte[size];
            int pos=0;
            while(pos<size)
            {
                int n=stream.Read(data,pos,size-pos);
                if(n==0)throw new EndOfStreamException("缓存头不完整");
                pos+=n;
            }
            return data;
        }
        private FileStream Open(string path)
        {
            if(!Ntfs.Same(Path.GetDirectoryName(path),root) || !Ntfs.SafeParents(path,out _))
                throw new IOException("网页缓存的位置发生变化");
            var handle=Ntfs.Open(path,Ntfs.ReadData,Ntfs.ShareRead);
            try
            {
                var f=Ntfs.Fact(handle,path);
                Check(!f.Folder && f.Links==1 && Ntfs.Same(Ntfs.FinalName(handle),path),"网页缓存身份不匹配");
                return new FileStream(handle,FileAccess.Read,1);
            }
            catch {handle.Dispose();throw;}
        }
        internal void LoadIndex()
        {
            index=Open(Path.Combine(root,"index"));
            var h=Read(index,IndexHeader);
            statistics=BitConverter.ToUInt32(h,24);
            items=BitConverter.ToInt32(h,8);last=BitConverter.ToInt32(h,16);buckets=BitConverter.ToInt32(h,28);
            Check(BitConverter.ToUInt32(h,0)==0xc103cac3u && BitConverter.ToUInt32(h,4)==0x30000u,
                "网页缓存索引版本不受支持");
            Check(items>=0 && last>=0 && last<=0x0fffffff && buckets>=65536 && buckets<=1048576 &&
                (buckets&(buckets-1))==0 && index.Length==IndexHeader+4L*buckets && BitConverter.ToInt64(h,48)>=0,
                "网页缓存索引长度或计数异常");
            Check(BitConverter.ToInt32(h,32)==0 && BitConverter.ToInt32(h,56)==0 && BitConverter.ToInt32(h,328)==0,
                "网页缓存未正常关闭、存在进行中的写入或损坏标志");
        }
        internal void AddBlock(int id,string path)
        {
            Check(id>=0 && id<=255 && !blocks.ContainsKey(id),"块文件编号无效");
            var block=new Block{Stream=Open(path)};
            blocks.Add(id,block);
            var header=Read(block.Stream,BlockHeader);
            Check(BitConverter.ToUInt32(header,0)==0xc104cac3u && BitConverter.ToUInt32(header,4)==0x20000u &&
                BitConverter.ToInt16(header,8)==id,"块头或块编号不匹配");
            block.Next=BitConverter.ToInt16(header,10);
            block.Width=BitConverter.ToInt32(header,12);
            int count=block.Declared=BitConverter.ToInt32(header,16);
            block.Capacity=BitConverter.ToInt32(header,20);
            Check(block.Next==0 || block.Next>=4 && block.Next<=255,"块链指向无效");
            Check(Widths.Contains(block.Width) && (id>=4 || block.Width==Widths[id]) &&
                block.Capacity>=0 && block.Capacity<=MaxSlots && count>=0 && count<=block.Capacity &&
                block.Stream.Length==BlockHeader+(long)block.Capacity*block.Width &&
                BitConverter.ToInt32(header,56)==0,"块文件大小、分配量或写入状态不符");
            block.Allocation=header;
        }
        internal void AddExternal(string name,long size)
        {
            int id=int.Parse(name.Substring(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture);
            Check(id>0 && id<=last && name=="f_"+id.ToString("x6",CultureInfo.InvariantCulture) &&
                !externals.ContainsKey(id) && size>0,"外部资源编号或长度超出支持范围");
            externals.Add(id,size);
        }
        private Block Resolve(uint addr,int kind,int size)
        {
            int actual=(int)(addr>>28)&7;
            int file=(int)((addr>>16)&255);
            int n=(int)((addr>>24)&3)+1;
            int start=(int)(addr&65535);
            if ((addr&0x8c000000u)!=0x80000000u || actual!=kind || kind<1 || kind>4 ||
                !blocks.TryGetValue(file,out var block) || block.Width!=Widths[kind-1] ||
                start+n>block.Capacity || (start/4)!=(start+n-1)/4 || size>n*block.Width)
                throw new InvalidDataException("索引引用的块位置或长度异常");
            // 只在内存中的头部副本逐位核销。不同引用即使起点不同，也不能占用重叠的槽位。
            Check(++block.Visited<=block.Declared,"缓存中实际引用的记录多于块头声明");
            for(int i=start;i<start+n;i++)
            {
                int offset=80+i/8,mask=1<<(i%8);
                Check((block.Allocation[offset]&mask)!=0,"索引引用了未分配或重复的块");
                block.Allocation[offset]=(byte)(block.Allocation[offset]&~mask);
            }
            return block;
        }
        private void Reference(uint addr,int size,bool key)
        {
            Check(size>=0,"缓存数据长度异常");
            if(addr==0){Check(size==0,"缓存地址缺失");return;}
            int kind=(int)(addr>>28)&7;
            if(kind==0)
            {
                int file=(int)(addr&0x0fffffffu);
                Check((addr&0x80000000u)!=0 && externals.TryGetValue(file,out long length) &&
                    (length==size || key && length==size+1L) && referenced.Add(file),"外部缓存资源未能一一核对");
            }
            else
            {
                Check(kind>=2,"普通缓存资源不能引用排名块");
                Resolve(addr,kind,size);
            }
        }
        internal void Validate()
        {
            var chain=new HashSet<int>();
            for(int i=0;i<4;i++)
            {
                int current=i;
                do
                {
                    if(!chain.Add(current) || !blocks.TryGetValue(current,out var data) || data.Width!=Widths[i])
                        throw new InvalidDataException("缓存块缺失或引用链有误");
                    current=data.Next;
                }while(current!=0);
            }
            Check(chain.Count==blocks.Count,"缓存中有与索引无关的额外块");
            // IndexHeader.stats 独立于网页条目。仅接收两款 159 样本核实过的双槽地址，不读取统计正文。
            if(statistics!=0)
            {
                Check((statistics&0x03000000u)==0x01000000u,"统计块的槽数未受支持");
                Resolve(statistics,2,512);
            }
            // 索引后方为 32 位地址表。逐条仅取固定元数据的前 72 字节，不加载后面的键或数据流。
            const int perRead=4096;
            for(int page=0;page<buckets;page+=perRead)
            {
                cancel.ThrowIfCancellationRequested();
                byte[] table=Read(index,perRead*4);
                for(int n=0;n<perRead;n++)
                {
                    uint next=BitConverter.ToUInt32(table,n*4);
                    while(next!=0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        Check(records.Add(next) && records.Count<=items,"索引循环或已登记条目数不一致");
                        int inlineLimit=(((int)(next>>24)&3)+1)*256-96-1;
                        var block=Resolve(next,2,256);
                        block.Stream.Position=BlockHeader+(next&65535u)*256L;
                        var row=Read(block.Stream,72);
                        Check((BitConverter.ToUInt32(row,0)&(buckets-1))==page+n,"索引桶位置不匹配");
                        next=BitConverter.ToUInt32(row,4);
                        uint ranking=BitConverter.ToUInt32(row,8);
                        Check((ranking&0x03000000u)==0,"排名记录的长度异常");
                        Resolve(ranking,1,36);
                        int state=BitConverter.ToInt32(row,20);
                        Check(state==0 || state==1,"存在尚未完成回收的浏览器项");
                        int keySize=BitConverter.ToInt32(row,32);
                        uint key=BitConverter.ToUInt32(row,36);
                        Check(keySize>0 && keySize<1048576,"条目标记长度异常");
                        if (key!=0)Reference(key,keySize,true);
                        else Check(keySize<=inlineLimit,"条目标记超出实际分配的空间");
                        for(int j=0;j<4;j++)
                        {
                            int size=BitConverter.ToInt32(row,40+4*j);
                            uint addr=BitConverter.ToUInt32(row,56+4*j);
                            Reference(addr,size,false);
                        }
                    }
                }
            }
            foreach(var block in blocks.Values)
            {
                cancel.ThrowIfCancellationRequested();
                Check(block.Visited==block.Declared,"块头记录数量和实际引用不匹配");
                for(int i=80;i<block.Allocation.Length;i++)
                    Check(block.Allocation[i]==0,"存在无法对应到已知条目的分配块");
            }
            Check(referenced.Count==externals.Count && records.Count==items,"存在未引用资源、缺失条目或截断记录，保留此组");
        }
        public void Dispose()
        {
            index?.Dispose();
            foreach(var b in blocks.Values)b.Stream.Dispose();
        }
    }
}
