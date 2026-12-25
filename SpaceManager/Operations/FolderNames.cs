using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SpaceManager
{
    internal sealed partial class Transfers
    {
        [DllImport("kernel32.dll",EntryPoint="SetFileInformationByHandle",SetLastError=true)]
        private static extern bool RenameHandle(SafeFileHandle h,int kind,byte[] data,uint size);

        internal static string NameTarget(string parent,string name)
        {
            if(string.IsNullOrWhiteSpace(name)||name.Trim()!=name || name.EndsWith(".",StringComparison.Ordinal) ||
                name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || name.StartsWith(".WSM-",StringComparison.OrdinalIgnoreCase)||
                Regex.IsMatch(name,@"(?i)^(con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*(\.|$)") ||
                Regex.IsMatch(name,@"[\u202a-\u202e\u2066-\u2069]"))
                throw new IOException("请使用普通名称，不含路径、系统保留名、首尾空格或结尾句点。");
            var full=FilePolicy.CleanInput(Path.Combine(parent,name));
            if(full.Length>248 || !Ntfs.Same(Path.GetDirectoryName(full),parent))throw new IOException("名称过长或目标超出当前目录。");
            return full;
        }
        internal WorkPlan NameChange(string directory,string volume,string key,string name,string source,string expected,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var parent=FilePolicy.CleanInput(directory);
            bool rename=!string.IsNullOrEmpty(source);
            var target=NameTarget(parent,name);
            policy.Guard(parent,true);
            if(!string.IsNullOrEmpty(policy.ProtectedReason(target,true)) || LocalClassifier.IsPrivateData(target))
                throw new IOException("目标位置受保护。");
            using var held=Ntfs.Open(parent,Ntfs.ReadAttributes|4,Ntfs.ShareRead|Ntfs.ShareWrite);
            void ValidateParent()
            {
                if(string.IsNullOrEmpty(key) || Ntfs.VolumeAt(parent).Id!=volume || !Ntfs.Same(Ntfs.FinalName(held),parent) ||
                    Ntfs.Fact(held,parent).TagKey!=key || !Ntfs.SafeParents(parent,out _) || Ntfs.TryTag(parent)!=key)
                    throw new IOException("当前目录的身份已改变，请重新打开。");
                if(Ntfs.TryFlags(target,out _))throw new IOException("已存在同名文件或目录，没有覆盖。");
            }
            ValidateParent();
            var job=new WorkPlan{Type=rename?WorkType.Rename:WorkType.NewFolder,Destination=parent,DestinationKey=key,DestinationVolume=volume,State="执行中"};
            var item=new PlanItem{Source=rename?source:target,SourceVolume=volume,Target=target,Folder=!rename,ParentKey=key};
            job.Items.Add(item);
            if(rename)
            {
                if(!Ntfs.Same(Path.GetDirectoryName(FilePolicy.CleanInput(source)),parent)||LocalClassifier.IsPrivateData(source))
                    throw new IOException("仅可重命名当前目录内的普通资料。");
                policy.Guard(source);
                var fact=Ntfs.Fact(source);
                if(string.IsNullOrEmpty(expected)||fact.TagKey!=expected)throw new IOException("原项目已变化，已停止。");
                if(!fact.Folder && !Info.CI.Equals(Path.GetExtension(target),Path.GetExtension(source)))
                    throw new IOException("请保留原文件扩展名。");
                ReadInventory(item,true,token,null);
                var tags=store.FileTags();
                if(item.Files.Any(f=>tags.TryGetValue(f.Key,out string label)&&IsKept(label)))
                    throw new IOException("包含已标为保留的内容，请先核对标签。");
                ValidateSource(item,token);
            }
            token.ThrowIfCancellationRequested();
            store.SaveJob(job);
            try
            {
                ValidateParent();
                token.ThrowIfCancellationRequested();
                if(rename)
                {
                    using var h=Ntfs.Open(source,Ntfs.ReadAttributes|0x10000,Ntfs.ShareRead|Ntfs.ShareWrite);
                    var sourceFact=Ntfs.Fact(h,source);
                    if(!Ntfs.Same(Ntfs.FinalName(h),source)||sourceFact.TagKey!=expected||item.Files[0].Key!=expected ||
                        sourceFact.Changed!=item.Files[0].Changed||!Ntfs.SafeParents(source,out _))throw new IOException("源项目已被替换。");
                    // FILE_RENAME_INFO，ReplaceIfExists 固定为 false，只允许在已核对的同一目录中改名。
                    byte[] path=Encoding.Unicode.GetBytes(target);
                    int lengthOffset=IntPtr.Size*2;
                    var info=new byte[lengthOffset+4+path.Length+2+IntPtr.Size];
                    Buffer.BlockCopy(BitConverter.GetBytes(path.Length),0,info,lengthOffset,4);
                    Buffer.BlockCopy(path,0,info,lengthOffset+4,path.Length);
                    if(!RenameHandle(h,3,info,(uint)info.Length))throw new Win32Exception(Marshal.GetLastWin32Error());
                    item.Submitted=true;
                    if(!Ntfs.Same(Ntfs.FinalName(h),target)||Ntfs.Fact(h,target).TagKey!=expected)
                        throw new IOException("改名后身份需要核对。");
                }
                else
                {
                    NewFolder(target);item.Submitted=true;
                    var fact=Ntfs.Fact(target);
                    if(!fact.Folder||!Ntfs.SafeParents(target,out _))throw new IOException("新建位置发生变化。");
                    item.Files.Add(new ManifestFile{Key=fact.TagKey,NewKey=fact.TagKey,Relative="",Folder=true});
                }
                item.Step=ItemStep.Complete;item.Note=job.Note=rename?"已在原文件夹内更名。":"已新建空文件夹。";
                job.State="已完成";
            }
            catch(Exception ex)
            {
                job.State=item.Submitted?"需核对":ex is OperationCanceledException?"已取消":"已停止";
                item.Note=job.Note=Info.ShortError(ex);
                item.Step=item.Submitted?ItemStep.Check:ItemStep.Stopped;
                throw;
            }
            finally{job.Finished=true;store.SaveJob(job);}
            return job;
        }
    }
}
