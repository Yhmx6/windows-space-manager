using System;
using System.Globalization;
using System.Management;
using System.Text.RegularExpressions;
using System.Threading;

namespace SpaceManager
{
    internal static class ShadowEvidence
    {
        internal static string Failure(uint code) => code switch
        {
            0x80041014 => "卷影存储提供程序初始化失败（0x80041014）",
            0x80041003 or 0x80070005 => "当前账户无权查询卷影存储",
            0x80041010 => "系统未提供卷影存储类",
            0x80043001 => "卷影存储查询超时",
            _ => "未取得卷影存储信息（0x" + code.ToString("X8") + "）"
        };
        internal static bool SameVolume(string volume, string reference)
        {
            const string pattern=@"Volume(\{[a-fA-F0-9-]{36}\})";
            var a=Regex.Match(volume??"",pattern,RegexOptions.IgnoreCase);
            var b=Regex.Match(reference??"",pattern,RegexOptions.IgnoreCase);
            return a.Success && b.Success && Guid.TryParse(a.Groups[1].Value,out var id) &&
                Guid.TryParse(b.Groups[1].Value,out var diff) && id==diff;
        }
        internal static string Read(string volume,CancellationToken token)
        {
            try
            {
                var options=new EnumerationOptions { ReturnImmediately=true,Rewindable=false,Timeout=TimeSpan.FromSeconds(4) };
                using var query=new ManagementObjectSearcher(@"root\CIMV2",
                    "SELECT DiffVolume,UsedSpace,AllocatedSpace,MaxSpace FROM Win32_ShadowStorage",options);
                using var results=query.Get();
                long used=0,allocated=0,limit=0;
                bool unlimited=false;
                int matches=0;
                foreach(ManagementObject item in results)
                using(item)
                {
                    token.ThrowIfCancellationRequested();
                    if(!SameVolume(volume,item["DiffVolume"] as string))continue;
                    if(item["UsedSpace"]==null || item["AllocatedSpace"]==null || item["MaxSpace"]==null)continue;
                    long a=Convert.ToInt64(item["AllocatedSpace"],CultureInfo.InvariantCulture);
                    long u=Convert.ToInt64(item["UsedSpace"],CultureInfo.InvariantCulture);
                    ulong cap=Convert.ToUInt64(item["MaxSpace"],CultureInfo.InvariantCulture);
                    if(u<0 || a<u || (ulong)a>cap)continue;
                    checked
                    {
                        used+=u;allocated+=a;
                        if(cap>long.MaxValue)unlimited=true; else limit+=(long)cap;
                    }
                    matches++;
                }
                return matches==0 ? "未查到存储在本卷的有效关联" :
                    $"本卷卷影存储已用 {Info.Bytes(used)}，分配 {Info.Bytes(allocated)}，上限 {(unlimited?"未限定":Info.Bytes(limit))}。";
            }
            catch(ManagementException ex) { return Failure(unchecked((uint)ex.ErrorCode)); }
            catch(Exception ex) when (ex is not OperationCanceledException) { return Failure(unchecked((uint)ex.HResult)); }
        }
    }
}
