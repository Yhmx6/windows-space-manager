using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;

namespace SpaceManager
{
    internal sealed partial class Transfers
    {
        /// <summary>只读核对历史任务的原件、最终目标与临时区，不凭上次的状态继续执行。</summary>
        public static WorkPlan InspectRecord(WorkPlan record, CancellationToken token, IProgress<ProgressInfo> progress = null)
        {
            if (record == null || record.Items == null)
                throw new InvalidDataException("操作清单不可用。");
            var usable = record.Items.Where(i => i.Included).ToArray();
            int seen = 0;
            foreach (var item in usable)
            {
                token.ThrowIfCancellationRequested();
                if (seen % 25 == 0 || seen == usable.Length - 1)
                {
                    progress?.Report(new ProgressInfo
                    {
                        Detail = item.Name,
                        Stage = "只读核对位置与内容",
                        Caption = $"{seen + 1} / {usable.Length}",
                        Progress = usable.Length == 0 ? 0 : (double)seen / usable.Length
                    });
                }
                var messages = new List<string>();
                bool hashes = item.Files.Count > 0 && item.Files.All(f => f.Folder || !string.IsNullOrWhiteSpace(f.Digest));
                if (item.Files.Count == 0 || item.Files[0].Relative != "")
                {
                    item.Review = "缺少根项目身份，请手动核对原位置。";
                    continue;
                }
                try
                {
                    if (!LiveVolume(item.Source, item.SourceVolume))
                        messages.Add("原盘离线或身份不同");
                    else if (!Ntfs.TryFlags(item.Source, out _))
                        messages.Add(item.Relocated?"已在同盘移动，原位置无此项":item.Recycled ? "原位置无此项，请从系统回收站核实" : "原位置不可见");
                    else
                    {
                        if(item.Restored)
                        {
                            CheckReturnPayload(item,item.Source,token,true);
                            messages.Add("已恢复的原件与清单一致");
                        }
                        else
                        {
                            ValidateSource(item, token, hashes);
                            messages.Add(hashes ? "原件内容与清单一致" : "原件身份与元数据一致，尚无完整摘要");
                        }
                    }
                }
                catch (Exception e) when (Discovery.Recoverable(e))
                {
                    messages.Add("原件需核对");
                }
                if (record.Type is WorkType.Move or WorkType.Copy)
                {
                    try
                    {
                        if (!Ntfs.Under(item.Target, record.Destination) || !LiveVolume(item.Target, record.DestinationVolume))
                            messages.Add("目标盘离线或身份不同");
                        else if (!Ntfs.TryFlags(item.Target, out _))
                            messages.Add("最终目标尚不可见");
                        else if (!hashes)
                            messages.Add("目标存在，原清单无完整摘要");
                        else
                        {
                            VerifyCopy(item, item.Target, token, true);
                            messages.Add("目标内容与清单一致");
                        }
                    }
                    catch (Exception e) when (Discovery.Recoverable(e))
                    {
                        messages.Add("目标内容或身份已变化");
                    }
                }
                if (!string.IsNullOrWhiteSpace(item.Stage))
                {
                    try
                    {
                        var volume = record.Type is WorkType.Move or WorkType.Copy ? record.DestinationVolume : item.SourceVolume;
                        if (!LiveVolume(item.Stage, volume))
                            messages.Add("暂存盘不可用");
                        else if (!Ntfs.TryFlags(item.Stage, out _))
                            messages.Add("原临时位置不可见");
                        else
                        {
                            RequireStage(item);
                            if (!Ntfs.Enumerate(item.Stage).Any())
                                messages.Add("暂存区为空");
                            else if (item.Returning)
                            {
                                RecoveryToken.Open(record,item);
                                CheckReturnPayload(item,StageData(item),token,true);
                                messages.Add("恢复暂存内容与原清单一致，确认后可继续恢复");
                            }
                            else if (!hashes)
                                messages.Add("暂存区存在未核实内容");
                            else
                            {
                                VerifyCopy(item, StageData(item), token, true);
                                messages.Add("临时副本内容与清单一致");
                            }
                        }
                    }
                    catch (Exception e) when (Discovery.Recoverable(e))
                    {
                        messages.Add("暂存区需人工核对");
                    }
                }
                item.Review = string.Join("。", messages) + "。";
                seen++;
            }
            return record;
        }

        private static bool LiveVolume(string location, string expected)
        {
            string path = FilePolicy.CleanInput(location);
            return !string.IsNullOrEmpty(expected) && Ntfs.VolumeAt(path).Id == expected && Ntfs.SafeParents(path, out _, false);
        }
    }
}
