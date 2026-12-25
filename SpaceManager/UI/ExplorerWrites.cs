using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class FilesView
    {
        private void NewFolderClick(object sender,RoutedEventArgs e)=>ChangeName(null);
        private void PasteClick(object sender,RoutedEventArgs e)=>PasteCopies();
        private void PasteCopies()
        {
            if(!host.Idle() || !PasteHere.IsEnabled)return;
            host.Try(()=>
            {
                ValidateCurrent();
                var list=Clipboard.GetFileDropList().Cast<string>().ToArray();
                if(list.Length==0){host.Toast("剪贴板中没有可粘贴的文件。");return;}
                if(list.Length>10000 || list.Any(p=>!Ntfs.IsDrivePath(p)||!Ntfs.LocalDrive(p)))throw new IOException("只支持本机普通资料，最多一万项。");
                host.PlanFiles(list,WorkType.Copy,current,Conflict.Both);
            });
        }
        private async void ChangeName(FileRow sourceItem)
        {
            if(!host.Idle() || !NewFolderButton.IsEnabled)return;
            var path=current;var id=currentId;var key=currentKey;
            try
            {
                ValidateCurrent();
                if(sourceItem!=null && (!source.Contains(sourceItem)||sourceItem.Link || sourceItem.Protected || string.IsNullOrEmpty(sourceItem.Identity)))
                    throw new IOException("请先核对位置。只可重命名当前目录的普通资料。");
                var rename=sourceItem!=null;
                string prompt=rename?"仅更改当前目录中的名称，不覆盖已有文件。原有路径引用可能失效，文件应保留原有扩展名。":"在当前目录创建一个空文件夹，不覆盖同名内容。";
                string proposed=sourceItem?.Name??"新建文件夹";
                if(!rename)
                {
                    var names=new HashSet<string>(source.Select(x=>x.Name),Info.CI);
                    for(int i=2;names.Contains(proposed);i++)proposed="新建文件夹 ("+i+")";
                }
                var name=Ui.AskText(host,rename?"重命名":"新建文件夹",prompt,proposed,rename?"确认更名":"创建",false);
                if(name==null||rename&&name==sourceItem.Name)return;
                if(!Ntfs.Same(current,path)||currentId!=id || key!=currentKey)throw new IOException("目录已经改变，未操作。");
                var worker=new Transfers(host.Db,new FilePolicy(host.Data,host.Db.DirectoryPath));
                var job=await host.Run(rename?"核对并更名":"新建文件夹",(ct,p)=>worker.NameChange(path,id,key,name,sourceItem?.Path,sourceItem?.Identity,ct),delayMs:320);
                if(job==null || !job.Finished || !IsLoaded)return;
                var item=job.Items.Single();
                if(Ntfs.Same(current,path) && currentKey==key)
                {
                    targetPath=item.Target;targetKey=item.Files[0].Key;contextFolder=path;
                    Search.Clear();searchDelay.Stop();ListMode.IsChecked=true;
                    await GoAsync(path,false,folderDepth,id,key);
                    host.DirectoryRefreshed(id,path);
                }
                host.Toast("已"+(rename?"更名为 ":"创建 ")+name+"。可在操作记录查看。");
            }
            catch(Exception ex){host.Toast(Info.ShortError(ex),true);}
        }
    }
}
