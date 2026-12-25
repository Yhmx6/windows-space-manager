using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private readonly RefreshCoordinator updates=new RefreshCoordinator();
        private Task batch;
        internal Task RefreshDisk(Volume disk,string[] paths=null,RefreshOrigin origin=RefreshOrigin.Operation)
        {
            if(disk?.Supported!=true)
            {
                Toast("请选择在线 NTFS 磁盘。",true);
                return Task.CompletedTask;
            }
            if(paths!=null && disk.Generation==0 && !disk.Whole)
            {
                if(!IsTest && !Busy && Data.Apps.Any(a=>a.Roots.Any(r=>paths.Any(p=>Ntfs.Inside(p,r.Path)))))return Scan(false,true);
                return Task.CompletedTask;
            }
            updates.Add(disk.Id, paths == null ? RefreshOrigin.User : origin, paths);
            if (paths == null && silentIndex != null)
            {
                disk.CheckNote = "已排队，稍后刷新";
                if (Current == PageId.Home) Home.Surface.UpdateStatus();
            }
            return ProcessRefresh();
        }
        internal Task RefreshAll()
        {
            updates.Add("*", RefreshOrigin.FullScan);
            return ProcessRefresh();
        }
        internal void DirectoryRefreshed(string id,string path)
        {
            var disk=Data.Drive(id);
            if((!IsTest || isolatedRoots!=null) && disk?.Supported==true && disk.Whole)
                _ = RefreshDisk(disk,new[]{path},RefreshOrigin.Directory);
        }
        private Task ProcessRefresh()
        {
            if(batch==null || batch.IsCompleted)batch=DrainRefresh();
            return batch;
        }
        private async Task DrainRefresh()
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            while(!shuttingDown && !closeAfter && updates.Count>0)
            {
                if(Busy){await Task.Delay(125);continue;}
                var item=updates.Take();
                if(IsTest && isolatedRoots==null)continue;
                await IndexRequest(item);
            }
        }
    }
}
