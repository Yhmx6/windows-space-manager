using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SpaceManager
{
    internal sealed class AiSettings
    {
        public bool Enabled {get;set;}
        public string Address {get;set;}=DeepSeek.Address;
        public string Model {get;set;}=DeepSeek.Flash;
        public bool Strict {get;set;}
        public bool Local {get;set;}
        public int DailyRequests {get;set;}
        public int PerRun {get;set;}
        public int DailyTokens {get;set;}
        public decimal InputPerMillion {get;set;}
        public decimal OutputPerMillion {get;set;}
        public decimal DailyCost {get;set;}
        public string Mode {get;set;}="balanced";
        internal bool IsDeepSeek=>!Local && DeepSeek.Matches(Address);
        internal string ServiceName=>IsDeepSeek?"DeepSeek":Local?"本机服务":Uri.TryCreate(Address,UriKind.Absolute,out var uri)?uri.IdnHost:"自定义服务";
        internal string ProviderId=>PrivacyFilter.Hash(Address+"\n"+Model+"\n"+Strict+"\n"+Local);
        internal bool Priced=>InputPerMillion>0 && OutputPerMillion>0;
        internal static AiSettings Load(Store db)
        {
            try
            {
                string raw=db.Get("aiProfile");
                if(string.IsNullOrWhiteSpace(raw) || raw=="{}")return DeepSeek.Default();
                var saved=Info.Read<AiSettings>(raw);
                if(saved==null)return DeepSeek.Default();
                // 仅迁移从未配置过的空白旧预设，不改动现有服务、密钥绑定和主动设置的限额。
                if(!saved.Enabled && !saved.Local && string.IsNullOrWhiteSpace(saved.Model) &&
                   saved.Address=="https://api.openai.com/v1/chat/completions" && !File.Exists(Credential(db)) &&
                   saved.DailyRequests==0 && saved.PerRun==0 && saved.DailyTokens==0 && saved.DailyCost==0 &&
                   saved.InputPerMillion==0 && saved.OutputPerMillion==0 && saved.Mode=="balanced")
                    return DeepSeek.Default();
                return saved;
            }
            catch{return DeepSeek.Default();}
        }
        internal Uri Endpoint()
        {
            if(!Uri.TryCreate(Address,UriKind.Absolute,out Uri u) || u.UserInfo!="" || u.Fragment!="" || u.Query!="" ||
               !string.Equals(u.Scheme,Uri.UriSchemeHttps,StringComparison.OrdinalIgnoreCase) && !(Local && u.Scheme==Uri.UriSchemeHttp && u.IsLoopback)
               || Local && !u.IsLoopback || !Local && u.IsLoopback || Address.Length>360 || Address.Contains("\\") ||
               !u.AbsolutePath.EndsWith("/chat/completions",StringComparison.OrdinalIgnoreCase) ||
               Regex.IsMatch(Address,@"(?i)(^|[/=])(?:sk-|key-|bearer|api[_-]?key)"))
                throw new InvalidOperationException("需要完整的 HTTPS 聊天接口地址，无凭据、查询或片段。仅本机模式允许回环地址与 HTTP。");
            if(string.IsNullOrEmpty(Model) || !Regex.IsMatch(Model,@"^[A-Za-z0-9._:/-]{1,120}$") || Model.StartsWith("sk-"))
                throw new InvalidOperationException("请填写服务商提供的模型标识。");
            return u;
        }
        internal void Validate(bool keyAvailable)
        {
            if (!Enabled)throw new InvalidOperationException("模型未启用，没有发送任何请求。");
            Endpoint();
            if(!Local && !keyAvailable)throw new InvalidOperationException("请先设置当前服务的密钥。");
            if(PerRun<=0 || PerRun>30 || DailyRequests<=0 || DailyRequests>1000 || DailyTokens<=0 || DailyTokens>10000000)
                throw new InvalidOperationException("请求或令牌限额为零，或超过范围。");
            if(InputPerMillion<0 || OutputPerMillion<0 || DailyCost<0 || InputPerMillion>1000000 || OutputPerMillion>1000000 ||
                (InputPerMillion==0)!=(OutputPerMillion==0) || Priced && DailyCost<=0)
                throw new InvalidOperationException("如填写单价，请同时设置输入、输出单价与每日金额上限。");
        }
        internal static string Credential(Store db)=>Path.Combine(db.DirectoryPath,"model.cred");
        internal bool HasKey(Store db)=>db.Get("credentialProvider")==ProviderId && File.Exists(Credential(db));
        internal void Save(Store db,string apiKey)
        {
            if(Enabled || !string.IsNullOrWhiteSpace(apiKey) || Model!="")Endpoint();
            if(!string.IsNullOrWhiteSpace(apiKey))
            {
                ValidateSecret(apiKey);
                var raw=Encoding.UTF8.GetBytes(apiKey);
                try
                {
                    var bytes=ProtectedData.Protect(raw,Encoding.UTF8.GetBytes(ProviderId),DataProtectionScope.CurrentUser);
                    var path=Credential(db);
                    if(!Ntfs.SafeParents(path,out _,false))throw new IOException("密钥存储位置不可写。");
                    if(File.Exists(path) && (!Ntfs.SafeParents(path,out _) || Ntfs.Fact(path).Links!=1 || db.Get("credentialIdentity")!=Ntfs.TryTag(path)))
                        throw new IOException("密钥文件身份已变化，未覆盖文件。");
                    using(var writer=new FileStream(path,File.Exists(path)?FileMode.Open:FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        writer.SetLength(0);writer.Write(bytes,0,bytes.Length);writer.Flush(true);
                    }
                    db.Set("credentialIdentity",Ntfs.Fact(path).TagKey);
                    db.Set("credentialProvider",ProviderId);
                }
                finally{Array.Clear(raw,0,raw.Length);}
            }
            db.Set("aiProfile",Info.Json(this));
        }
        private static void ValidateSecret(string key)
        {
            if(key==null || key.Length<1 || key.Length>2048 || key.Any(c=>c<'!'||c>'~'))
                throw new InvalidOperationException("密钥格式无效。");
        }
        internal string Key(Store db)
        {
            if(!HasKey(db))return "";
            var path=Credential(db);
            try
            {
                if(!Ntfs.SafeParents(path,out _) || db.Get("credentialIdentity")!=Ntfs.Fact(path).TagKey || new FileInfo(path).Length>16384)
                    throw new IOException();
                var raw=ProtectedData.Unprotect(File.ReadAllBytes(path),Encoding.UTF8.GetBytes(ProviderId),DataProtectionScope.CurrentUser);
                try{string key=Encoding.UTF8.GetString(raw);ValidateSecret(key);return key;}
                finally{Array.Clear(raw,0,raw.Length);}
            }
            catch {throw new InvalidOperationException("本机密钥无法读取，请为当前端点重新输入。");}
        }
        internal static void Forget(Store db)
        {
            var path=Credential(db);
            if(File.Exists(path))
            {
                if(!Ntfs.SafeParents(path,out _) || Ntfs.Fact(path).TagKey!=db.Get("credentialIdentity") || Ntfs.Fact(path).Links!=1)
                    throw new IOException("凭据文件已被替换，未删除。");
                File.Delete(path);
            }
            db.Set("credentialProvider","");db.Set("credentialIdentity","");
        }
    }
    internal sealed class AiLedger
    {
        public string Day {get;set;}="";
        public int Requests {get;set;}
        public long Tokens {get;set;}
        public decimal Cost {get;set;}
    }
    internal sealed partial class Store
    {
        internal AiLedger Spending()
        {
            string day=Info.Day(DateTime.Now);
            var ledger=Info.Read<AiLedger>(Get("aiUsage","{}"));
            if(ledger==null)throw new InvalidDataException("本地预算记录异常。");
            return ledger.Day==day?ledger:new AiLedger{Day=day};
        }
        internal string Reserve(AiSettings settings,int input,int output)
        {
            lock(gate)
            {
                var a=Spending();
                decimal price=(input*settings.InputPerMillion+output*settings.OutputPerMillion)/1000000m;
                if(a.Requests>=settings.DailyRequests || a.Tokens+input+output>settings.DailyTokens || settings.Priced && a.Cost+price>settings.DailyCost)
                    throw new InvalidOperationException("达到每日预算，已停止发送。");
                a.Requests++;a.Tokens+=input+output;a.Cost+=price;
                Set("aiUsage",Info.Json(a));return a.Day;
            }
        }
        internal void Settle(AiSettings settings,string day,int reserveIn,int reserveOut,int input,int output)
        {
            if(input<=0 || output<=0)return;
            lock(gate)
            {
                var a=Spending();if(a.Day!=day)return;
                a.Tokens=Math.Max(0,a.Tokens+(long)input+output-reserveIn-reserveOut);
                a.Cost=Math.Max(0,a.Cost+((input-reserveIn)*settings.InputPerMillion+(output-reserveOut)*settings.OutputPerMillion)/1000000m);
                Set("aiUsage",Info.Json(a));
            }
        }
    }
    internal sealed partial class FileIndex
    {
        internal string Cached(string key)
        {
            if(!Exists)return null;
            using var db=Read();
            return db.Scalar("SELECT doc FROM ai_cache WHERE digest=$0 AND expires>$1",key,DateTime.UtcNow.Ticks) as string;
        }
        internal void Cache(string key,string json)
        {
            lock(writer)
            {
                using var db=Write();
                db.Exec("INSERT OR REPLACE INTO ai_cache VALUES($0,$1,$2)",key,json,DateTime.UtcNow.AddDays(30).Ticks);
            }
        }
        internal void ClearAi()
        {
            if(!Exists)return;
            lock(writer)
            {
                using var db=Write();
                db.Exec("DELETE FROM ai_cache");db.Checkpoint();
            }
        }
    }
}
