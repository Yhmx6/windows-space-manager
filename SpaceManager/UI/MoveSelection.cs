using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;

namespace SpaceManager
{
    public partial class MainWindow
    {
        internal static void RequireSelection(WorkPlan plan,IReadOnlyList<CatalogEntry> expected,string parent)
        {
            if(parent!=null && plan.DestinationKey!=parent)throw new IOException("修改同名策略时目标目录已改变，请重新选择。");
            if(expected==null)return;
            var byPath=expected.ToDictionary(x=>x.Path,Info.CI);
            if(plan.Items.Count!=byPath.Count)throw new IOException("清单与选择的数量不一致。");
            foreach(var row in plan.Items)
            {
                if(!byPath.TryGetValue(row.Source,out var item))throw new IOException("发现未经选择的来源。");
                if(!row.Included)continue;
                if(item.Offline || string.IsNullOrEmpty(item.Key) || item.Volume!=row.SourceVolume ||
                    item.Key!=row.Files.FirstOrDefault()?.Key || item.Folder!=row.Folder)
                    throw new IOException("“"+item.Name+"”的原件、磁盘或路径已变化，未执行。");
            }
        }
        internal Func<string,string> DestinationForTest;
        internal async void MoveSelection(IReadOnlyCollection<CatalogEntry> selected,WorkType type,bool indexed=true)
        {
            if(type is not (WorkType.Move or WorkType.Copy) || selected.Count==0 || !Idle())return;
            var entries=selected.GroupBy(x=>x.Identity,Info.CI).Select(g=>g.First()).ToArray();
            var originalPage=Current;
            var board=Board;
            if(entries.Length!=selected.Count || entries.Any(x=>x.Offline || string.IsNullOrWhiteSpace(x.Key)))
            {Toast("存在离线、重复或未核实的成员，请重新选择。",true);return;}
            if(indexed)
            {
                var snapshot=Data;
                entries=await Run("核对本次选择",(ct,report)=>Index.CheckSelection(snapshot,entries,ct),delayMs:350);
                if(entries==null || shuttingDown || closeAfter || Current!=originalPage || Board!=board)return;
            }
            Try(()=>{
                var volume=Data.Volumes.FirstOrDefault(v=>v.CanChange && v.Id!=entries[0].Volume)??Data.Drive(entries[0].Volume);
                if(volume?.CanChange!=true)throw new IOException("没有可用的本机固定 NTFS 目标盘。");
                string title="选择一个目标文件夹，下一步确认"+(type==WorkType.Copy?"复制":"移动");
                string target=IsTest?DestinationForTest?.Invoke(title):Shell.SelectFolder(this,title,volume.Root);
                if(string.IsNullOrWhiteSpace(target))return;
                if(!Ntfs.SafeParents(target,out _) || !Ntfs.VolumeAt(target).CanChange)
                    throw new IOException("所选目录不是可核实的本机固定 NTFS 目录。");
                if(Board!=null)CloseBoard(false);
                PlanFiles(entries.Select(x=>x.Path).ToArray(),type,FilePolicy.CleanInput(target),Conflict.Skip,entries);
            });
        }
    }
}
