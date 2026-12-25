using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace SpaceManager
{
    public enum WorkType
    {
        Move, Recycle, Cache, Copy, Rename, NewFolder, Platform
    }
    public enum Conflict
    {
        Skip, Both, Folders
    }
    public enum ItemStep
    {
        Ready, Skipped, Copying, Copied, Staged, Submitting, Committed, Recycling, Complete, Retained, Stopped, Check
    }
    public sealed class ManifestFile
    {
        public string Relative
        {
            get; set;
        }
        public bool Folder
        {
            get; set;
        }
        public string Key
        {
            get; set;
        }
        public string NewKey
        {
            get; set;
        }
        public long Modified
        {
            get; set;
        }
        public long Changed
        {
            get; set;
        }
        public long Created
        {
            get; set;
        }
        public long Size
        {
            get; set;
        }
        public long Allocated
        {
            get; set;
        }
        public uint Flags
        {
            get; set;
        }
        public string Digest
        {
            get; set;
        }
        public string Original(string path)
        {
            if (string.IsNullOrEmpty(Relative))
                return path;
            if (Relative.IndexOfAny(new[] { ':', '/', '\0', '*', '?', '"', '<', '>', '|' }) >= 0 ||
                Relative.Split('\\').Any(s => s == "" || s.EndsWith(".", StringComparison.Ordinal) || s.EndsWith(" ", StringComparison.Ordinal)))
                throw new InvalidDataException("操作清单含非规范相对路径，已停止。");
            return Path.Combine(path, Relative);
        }
    }
    public sealed class PlanItem
    {
        public string Source
        {
            get; set;
        }
        public string Target { get; set; } = "";
        public string SourceVolume
        {
            get; set;
        }
        public string Stage { get; set; } = "";
        public string StageKey { get; set; } = "";
        public string ParentKey { get; set; } = "";
        public string RecycleToken { get; set; } = "";
        public bool Restored { get; set; }
        public bool Returning { get; set; }
        public string RestoreNote { get; set; } = "";
        public bool Folder
        {
            get; set;
        }
        public ItemStep Step
        {
            get; set;
        }
        public string Note { get; set; } = "";
        public long Length
        {
            get; set;
        }
        public long Allocated
        {
            get; set;
        }
        public int Count
        {
            get; set;
        }
        public long Projected
        {
            get; set;
        }
        public bool Submitted
        {
            get; set;
        }
        public bool LocalMove {get;set;}
        public bool Relocated {get;set;}
        public string Subfolder {get;set;}="";
        public string SubfolderKey {get;set;}="";
        public string Impact {get;set;}="";
        public bool Project {get;set;}
        public bool PortableCopy {get;set;}
        public bool ReviewOnly {get;set;}
        public bool MappingPending {get;set;}
        public bool Recycled
        {
            get; set;
        }
        public List<ManifestFile> Files { get; set; } = new List<ManifestFile>();
        [ScriptIgnore,System.Runtime.Serialization.IgnoreDataMember] public string Review { get; set; } = "";
        [ScriptIgnore] public bool Included => Step != ItemStep.Skipped;
        [ScriptIgnore] public string Name => Path.GetFileName(Source);
        [ScriptIgnore] public string SizeText => Info.Bytes(Length);
        [ScriptIgnore]
        public string StateText => Restored?"已恢复":Returning?"恢复待核对":Step switch
        {
            ItemStep.Skipped => "跳过",
            ItemStep.Ready => "待确认",
            ItemStep.Copying => "复制中",
            ItemStep.Copied => "已复制",
            ItemStep.Staged => "已校验",
            ItemStep.Submitting => "正在提交",
            ItemStep.Committed => "目标已提交",
            ItemStep.Recycling => "正在回收",
            ItemStep.Complete => "已完成",
            ItemStep.Retained => "源仍保留",
            ItemStep.Stopped => "已中止",
            _ => "待核对"
        };
    }

    public sealed class VolumeReading
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public long Before { get; set; }
        public long? After { get; set; }
        public long Began { get; set; }
        public long Ended { get; set; }
        public long Required { get; set; }
        [ScriptIgnore] public long? Delta => After-Before;
    }

    public sealed class SpaceForecast
    {
        public string Id {get;set;}="";
        public string Name {get;set;}="";
        public long Before {get;set;}
        public long CopyBytes {get;set;}
        public long Peak {get;set;}
        public long Recycle {get;set;}
        public bool Source {get;set;}
        public bool Target {get;set;}
        [ScriptIgnore] public long After=>Math.Max(0,Before-CopyBytes);
    }

    public sealed class WorkPlan
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public long Started { get; set; } = DateTime.UtcNow.Ticks;
        public long Updated
        {
            get; set;
        }
        public WorkType Type
        {
            get; set;
        }
        public Conflict Conflict
        {
            get; set;
        }
        public string Destination { get; set; } = "";
        public string DestinationVolume { get; set; } = "";
        public string DestinationKey { get; set; } = "";
        public long Available
        {
            get; set;
        }
        public long Required
        {
            get; set;
        }
        public PlatformTicket Platform {get;set;}
        public List<SpaceForecast> Forecast {get;set;}=new List<SpaceForecast>();
        public long? FreeChange
        {
            get; set;
        }
        public string State { get; set; } = "待确认";
        public string Note { get; set; } = "";
        public string RuleId { get; set; } = "";
        public string RuleVersion { get; set; } = "";
        public string FormatStamp { get; set; } = "";
        public List<VolumeReading> Readings { get; set; } = new List<VolumeReading>();
        public string PreviousMove { get; set; } = "";
        public string ReturnOf {get;set;}="";
        public string IndexNote { get; set; } = "";
        public bool Finished
        {
            get; set;
        }
        public List<PlanItem> Items { get; set; } = new List<PlanItem>();
        internal bool Prepared;
        internal string Fingerprint;
        internal volatile bool Executing;
        [ScriptIgnore] public int JobCount => Items.Count(i => i.Included);
        [ScriptIgnore] public long FileCount => Items.Where(i => i.Included).Sum(i => (long)i.Count);
        [ScriptIgnore] public long Total => Items.Where(i => i.Included).Sum(i => i.Length);
        [ScriptIgnore] public long TotalAllocated => Items.Where(i=>i.Included).Sum(i=>i.Allocated);
        [ScriptIgnore] public long SentAllocated => Items.Where(i=>i.Recycled).Sum(i=>i.Allocated);
        [ScriptIgnore] public long Sent => Items.Where(i => i.Recycled).Sum(i => i.Length);
        [ScriptIgnore] public int Skips => Items.Count(i => !i.Included);
        [ScriptIgnore] public string Action => Type switch
        {
            WorkType.Platform=>Platform?.Provider+" 迁移核对",
            WorkType.Copy=>string.IsNullOrEmpty(ReturnOf)?"复制":"复制回原位置",WorkType.Rename=>"重命名",WorkType.NewFolder=>"新建文件夹",
            WorkType.Move=>Items.Any(i=>i.Included && i.LocalMove)?
                Items.Any(i=>i.Included && !i.LocalMove)?"移动":"同盘移动":"跨盘移动",WorkType.Cache=>"缓存回收",_=>"移入回收站"
        };
        [ScriptIgnore] public string When => Info.Time(new DateTime(Started, DateTimeKind.Utc));
        [ScriptIgnore] public string Status => Finished ? State : "中断待核对";
        [ScriptIgnore] public string Label => Type==WorkType.Platform?Platform?.Title??"平台任务":Type==WorkType.Cache ? CacheBook.Label(RuleId) : Items.Count == 0 ? Action : Items.Count == 1 ? Items[0].Name : Items[0].Name + " 等 " + Items.Count + " 项";
        [ScriptIgnore] public string Summary => Type==WorkType.Platform?Platform?.Summary??"缺少平台记录":Type==WorkType.NewFolder?"新建了一个空文件夹":Type==WorkType.Rename?"原位置更名，未创建副本":JobCount + " 个项目 · " + FileCount.ToString("N0", Info.Display) + " 个文件 · " + Info.Bytes(Type==WorkType.Cache?TotalAllocated:Total)+(Type==WorkType.Cache?" 实际占用":"");
        internal string FreezeKey()
        {
            // .NET Framework 的反射顺序会随缓存变化。预检仅在内存中比较，使用按名称
            // 稳定排序的数据契约，并保留每组清单的原顺序。持久化格式继续使用 Info.Json。
            var writer=new System.Runtime.Serialization.DataContractSerializer(typeof(WorkPlan),
                new System.Runtime.Serialization.DataContractSerializerSettings{MaxItemsInObjectGraph=int.MaxValue});
            using var hash=System.Security.Cryptography.SHA256.Create();
            using var sink=new System.Security.Cryptography.CryptoStream(Stream.Null,hash,System.Security.Cryptography.CryptoStreamMode.Write);
            writer.WriteObject(sink,this);
            sink.FlushFinalBlock();
            return Convert.ToBase64String(hash.Hash);
        }
    }

    internal sealed class JobHeader
    {
        public string Id
        {
            get; set;
        }
        public long Stamp
        {
            get; set;
        }
        public string Label
        {
            get; set;
        }
        public string Action
        {
            get; set;
        }
        public string Summary
        {
            get; set;
        }
        public string Status
        {
            get; set;
        }
        public string Note
        {
            get; set;
        }
        public bool Finished
        {
            get; set;
        }
        public string Time => Info.Time(new DateTime(Stamp, DateTimeKind.Utc));
    }
    internal static class StaThread
    {
        public static Task<T> Run<T>(Func<T> main)
        {
            var pending = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t = new Thread(() =>
            {
                try
                {
                    pending.TrySetResult(main());
                }
                catch (OperationCanceledException) { pending.TrySetCanceled(); }
                catch (Exception e) { pending.TrySetException(e); }
            })
            {
                IsBackground = true,
                Name = "SpaceManager file operations"
            };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return pending.Task;
        }
    }

    internal sealed partial class Store
    {
        public void SaveJob(WorkPlan job)
        {
            job.Updated = DateTime.UtcNow.Ticks;
            var header = new JobHeader
            {
                Id = job.Id,
                Stamp = job.Started,
                Label = job.Label,
                Action = job.Action,
                Summary = job.Summary,
                Status = job.Status,
                Note = job.Note,
                Finished = job.Finished
            };
            var meta = Info.Json(header);
            var body = Info.Json(job);
            Transaction(tx =>
            {
                Execute("INSERT INTO jobs(id,stamp,state,doc) VALUES ($0,$1,$2,$3) ON CONFLICT(id) DO UPDATE SET state=$2,doc=$3", tx, job.Id, job.Started, meta, body);
                Execute("DELETE FROM jobparts WHERE job=$0", tx, job.Id);
            });
        }
        public void SaveStep(WorkPlan job, PlanItem item)
        {
            // 一个项目完成一个阶段时只更新它自己的清单。大批量回收不会反复重写全部项目。
            Execute("INSERT OR REPLACE INTO jobparts(job,source,doc) VALUES($0,$1,$2)", null, job.Id, item.Source, Info.Json(item));
        }
        internal IEnumerable<string> UnresolvedJobIds()
        {
            var ids=new List<string>();
            Query(@"SELECT id FROM jobs WHERE instr(state,'""Finished"":false')>0 OR instr(state,'""Status"":""需核对""')>0
UNION SELECT job FROM jobparts",r=>ids.Add(r.GetString(0)));
            return ids;
        }
        public List<JobHeader> Jobs(int limit = 250)
        {
            var list = new List<JobHeader>();
            Query("SELECT state FROM jobs ORDER BY stamp DESC LIMIT $0", r => list.Add(Info.Read<JobHeader>(r.GetString(0))), limit);
            return list;
        }
        public WorkPlan Job(string id)
        {
            lock (gate)
            {
                var raw = Scalar("SELECT doc FROM jobs WHERE id=$0", id) as string;
                if (raw == null)
                    return null;
                var record = Info.Read<WorkPlan>(raw);
                var steps = new Dictionary<string, PlanItem>(Info.CI);
                Query("SELECT source,doc FROM jobparts WHERE job=$0", r => steps[r.GetString(0)] = Info.Read<PlanItem>(r.GetString(1)), id);
                for (int i = 0; i < record.Items.Count; i++)
                    if (steps.TryGetValue(record.Items[i].Source, out var stage))
                        record.Items[i] = stage;
                return record;
            }
        }
        public void MarkReviewed(string id)
        {
            var record = Job(id);
            if (record == null)
                return;
            record.Finished = true;
            record.State = "已核对";
            record.Note = "用户已核对现有文件，程序未改动原件。";
            SaveJob(record);
        }
        public void ForgetJob(string id)
        {
            var item = Job(id);
            if (item != null && item.Finished && item.Items.All(x => string.IsNullOrEmpty(x.Stage)))
                Execute("DELETE FROM jobs WHERE id=$0", null, id);
            else
                throw new InvalidOperationException("该任务仍有未核对的副本，请先核对位置。");
        }
    }
}
