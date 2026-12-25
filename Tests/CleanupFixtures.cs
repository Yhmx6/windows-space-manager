using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        // 纯合成的 Chromium 159 块文件。实际浏览器在 browser-lab.mjs 中另用独立用户目录验证。
        private sealed class CacheSamples
        {
            internal readonly string Area,ChromeRoot,EdgeRoot;
            internal readonly CacheBook Rules;
            internal bool ChromeBusy { get;set; }
            internal bool EdgeBusy { get;set; }
            internal bool Building { get;set; }
            internal bool Redirected { get;set; }
            internal int ChromeVersion { get;set; }=159;
            internal int EdgeVersion { get;set; }=159;
            internal string Build { get;set; }="159.0.1";
            internal CacheSamples(string name)
            {
                Area=Dir(name);
                ChromeRoot=Path.Combine(Area,"chrome","User Data");
                EdgeRoot=Path.Combine(Area,"edge","User Data");
                Rules=new CacheBook(Path.Combine(Area,"official"),false,()=>Building,()=>Redirected);
                Rules.AddFixture(new BrowserCache(BrowserCache.Chrome,ChromeRoot,()=>ChromeVersion,()=>ChromeBusy,()=>Build));
                Rules.AddFixture(new BrowserCache(BrowserCache.Edge,EdgeRoot,()=>EdgeVersion,()=>EdgeBusy,()=>Build));
            }
            internal string Populate(bool edge=false,string profile="Default",int length=24576)
            {
                string app=edge?EdgeRoot:ChromeRoot;
                string folder=MakeFolder(app,profile+@"\Cache\Cache_Data");
                Require(Ntfs.Under(folder,Root));
                File.WriteAllText(Path.Combine(app,"Local State"),"{}");
                File.WriteAllText(Path.Combine(app,profile,"Preferences"),"{}");
                Blob(Path.Combine(app,profile),"History",4096);
                Blob(Path.Combine(app,profile),"Bookmarks",4096);
                byte[] index=new byte[368+65536*4];
                static void Set(byte[] b,int offset,int n)=>BitConverter.GetBytes(n).CopyTo(b,offset);
                Set(index,0,unchecked((int)0xc103cac3));Set(index,4,0x30000);Set(index,8,1);Set(index,16,1);
                Set(index,20,2);Set(index,28,65536);Set(index,48,length);
                Set(index,368+4*84,unchecked((int)0xa0010000));
                File.WriteAllBytes(Path.Combine(folder,"index"),index);
                for(int i=0;i<4;i++)
                {
                    int width=new[]{36,256,1024,4096}[i];
                    byte[] data=new byte[8192+width*(i<2?1024:0)];
                    Set(data,0,unchecked((int)0xc104cac3));Set(data,4,0x20000);
                    Set(data,8,i);Set(data,12,width);Set(data,16,i<2?1:0);Set(data,20,i<2?1024:0);
                    if(i<2)data[80]=1;
                    if(i==1)
                    {
                        Set(data,8192,84);Set(data,8200,unchecked((int)0x90000000));
                        Set(data,8192+32,21);
                        Set(data,8192+44,length);Set(data,8192+60,unchecked((int)0x80000001));
                    }
                    File.WriteAllBytes(Path.Combine(folder,"data_"+i),data);
                }
                using(var external=new FileStream(Path.Combine(folder,"f_000001"),FileMode.CreateNew,FileAccess.Write))
                    external.SetLength(length);
                return folder;
            }
            internal string NuGet(string id,int size=0)
            {
                string f=MakeFeedFile(Rules,id);
                if(size>0)
                {
                    File.AppendAllText(f,new string(' ',size));
                    File.SetLastWriteTimeUtc(f,DateTime.UtcNow.AddDays(-3));
                }
                return f;
            }
            internal static void Patch(string file,int offset,int number)
            {
                Require(Ntfs.Under(file,Root));
                using var stream=new FileStream(file,FileMode.Open,FileAccess.Write,FileShare.None);
                stream.Position=offset;byte[] data=BitConverter.GetBytes(number);stream.Write(data,0,4);
            }
        }

        // 绝不触碰回收站。只在编号样本根内模拟拒绝和部分成功，不用此结果证明 Windows 实际还原。
        private sealed class IsolatedRecycle : IRecycler
        {
            internal bool Available {get;set;}=true;
            internal Action OnCapacity {get;set;}
            internal int FailureAt { get;set; }=int.MaxValue;
            internal int Moved {get;private set;}
            internal int Calls {get;private set;}
            internal readonly Dictionary<string,string> Kept=new Dictionary<string,string>();
            public bool CanUse(Volume v,long size,out string reason)
            {
                OnCapacity?.Invoke();
                reason=Available?"":"测试卷不能使用回收站";return Available;
            }
            public BinResult Move(string path,Func<bool> validate)
            {
                Require(Ntfs.Under(path,Root));
                Calls++;
                if(!Available || Calls==FailureAt || !validate())return BinResult.Fail("测试组拒绝提交");
                var dest=Path.Combine(Dir("模拟接收区"),Guid.NewGuid().ToString("N"));
                Require(Ntfs.Under(dest,Root));
                if(Directory.Exists(path))Directory.Move(path,dest);else File.Move(path,dest);
                Moved++;Kept[path]=dest;
                return new BinResult{Confirmed=true,Received=true};
            }
        }
    }
}
