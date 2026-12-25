using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Collections.Generic;

namespace SpaceManager
{
    internal sealed class ApiAnswer
    {
        internal int Status;
        internal int RetryAfter;
        internal string Body;
    }
    internal interface IClassificationProvider
    {
        Task<ApiAnswer> Send(Uri endpoint,string credential,AiPacket packet,CancellationToken token);
    }
    internal sealed class ChatCompletions:IClassificationProvider
    {
        public async Task<ApiAnswer> Send(Uri endpoint,string credential,AiPacket packet,CancellationToken token)
        {
            using var handler=new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,UseProxy=!endpoint.IsLoopback};
            using var client=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
            using var request=new HttpRequestMessage(HttpMethod.Post,endpoint);
            if(!string.IsNullOrEmpty(credential))request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",credential);
            request.Content=new StringContent(packet.Body,Encoding.UTF8,"application/json");
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            var result=new ApiAnswer{Status=(int)response.StatusCode};
            var delay=response.Headers.RetryAfter;
            if(delay!=null)result.RetryAfter=(int)Math.Min(86400,Math.Max(0,Math.Ceiling((delay.Delta??(delay.Date-DateTimeOffset.UtcNow)??TimeSpan.Zero).TotalSeconds)));
            if(!response.IsSuccessStatusCode)return result;
            if(response.Content.Headers.ContentLength>524288)throw new InvalidDataException("服务响应过大。");
            using var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var cb=token.Register(()=>input.Dispose());
            using var buffer=new MemoryStream();
            var bytes=new byte[8192];
            while(true)
            {
                int count=await input.ReadAsync(bytes,0,bytes.Length,token).ConfigureAwait(false);
                if(count==0)break;
                if(buffer.Length+count>524288)throw new InvalidDataException("服务响应过大。");
                buffer.Write(bytes,0,count);
            }
            result.Body=new UTF8Encoding(false,true).GetString(buffer.ToArray());
            return result;
        }
    }
    internal sealed class Suggested
    {
        internal ReviewTarget Target;
        internal AiDecision Decision;
        internal bool Reused;
        internal string Id,Digest;
    }
    internal sealed class ReviewPlan
    {
        internal List<Suggested> Items=new List<Suggested>();
        internal AiPacket Packet;
        internal string ServiceId,Permit,Limits;
        internal bool Test,Used;
        internal int Calls,Input,Output;
        internal int Reused=>Items.Count(x=>x.Reused);
        internal decimal Expected(AiSettings profile)=>Packet==null?0:
            (Packet.InputUpper*profile.InputPerMillion+Packet.OutputUpper*profile.OutputPerMillion)/1000000m;
    }
    internal sealed class AnalysisQueue
    {
        private readonly Store store;
        private readonly FileIndex index;
        private readonly IClassificationProvider provider;
        private readonly int timeout;
        internal AnalysisQueue(Store store,FileIndex index,IClassificationProvider provider=null,int timeoutMs=30000)
        {
            this.store=store;this.index=index;
            this.provider=provider??new ChatCompletions();timeout=timeoutMs;
        }
        internal static ReviewTarget Example()
        {
            var sample=new ReviewTarget{Kind=Kind.Pending,Bytes=2048*1048576L,Files=220};
            sample.Candidates["DaVinci Resolve"]="mock";
            sample.Features=PrivacyFilter.Summarize(sample,new[]{"ProxyMedia","CacheClip"},new Dictionary<string,long>{{"mov",142},{"mxf",78}});
            return sample;
        }
        internal ReviewPlan Preview(AiSettings options,IReadOnlyCollection<ReviewTarget> selected,bool test=false)
        {
            if(selected.Count is <1 or >20)throw new InvalidOperationException("请选择 1 至 20 个目录。");
            options.Endpoint();
            if(test && (selected.Count!=1 || selected.First().Key!="" && selected.First().Key!=null))throw new InvalidDataException();
            var plan=new ReviewPlan{Test=test,ServiceId=options.ProviderId,Limits=PrivacyFilter.Hash(Info.Json(options))};
            var outbound=new List<SafeItem>();
            var identical=new Dictionary<string,string>();
            foreach(var target in selected)
            {
                PrivacyFilter.Check(target.Features);
                string hash=target.Hash(options);
                var item=new Suggested{Target=target,Digest=hash};
                if(!test && index.Cached(hash) is string cached)
                {
                    try
                    {
                        var valid=Info.Read<AiDecision>(cached);
                        AiContract.Check(valid,target.Features);item.Decision=valid;item.Reused=true;
                    }
                    catch { /* 损坏的缓存不是有效建议 */ }
                }
                if(item.Decision==null)
                {
                    if(!identical.TryGetValue(hash,out var id))
                    {
                        id=Guid.NewGuid().ToString("N");identical.Add(hash,id);
                        outbound.Add(new SafeItem{id=id,features=target.Features});
                    }
                    else item.Reused=true;
                    item.Id=id;
                }
                plan.Items.Add(item);
            }
            if(outbound.Count>0)plan.Packet=new AiPacket(options,outbound.ToArray());
            plan.Permit=PrivacyFilter.Hash(plan.Limits+"|"+(plan.Packet?.Body??"cache"));
            return plan;
        }
        internal bool Fresh(ReviewTarget t)
        {
            if(!index.Exists || store.RuleRevision(t.Volume)!=t.RuleRevision || string.IsNullOrEmpty(t.Path))return false;
            try
            {
                using var db=index.Read();
                if(FileIndex.Head(db,t.Volume)!=t.Generation || db.Long("SELECT rev FROM scan WHERE g=$0",t.Generation)!=t.Revision)return false;
                if(!Ntfs.SafeParents(t.Path,out _) || Ntfs.VolumeAt(t.Path).Id!=t.Volume)return false;
                var f=Ntfs.Fact(t.Path);
                return f.TagKey==t.Key && f.Changed==t.Changed;
            }
            catch{return false;}
        }
        internal void Execute(AiSettings settings,ReviewPlan plan,string approved,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(plan.Used || approved!=plan.Permit || plan.ServiceId!=settings.ProviderId || PrivacyFilter.Hash(Info.Json(settings))!=plan.Limits ||
               !settings.Enabled || AiSettings.Load(store).ProviderId!=settings.ProviderId || !AiSettings.Load(store).Enabled)
                throw new InvalidOperationException("未授权、预览已使用或设置已变更，请重新预览。");
            plan.Used=true;
            var packet=plan.Packet;
            if(!plan.Test && plan.Items.Any(x=>!Fresh(x.Target)))throw new InvalidOperationException("本批位置或归属已变化，请更新索引后重新预览。");
            if(packet==null)return;
            settings.Validate(settings.HasKey(store));
            string key=settings.Key(store);
            settings.Validate(key!="");
            Uri uri=settings.Endpoint();
            int max=settings.Priced || settings.Local?Math.Min(3,settings.PerRun):1;
            for(int attempt=0;attempt<max;attempt++)
            {
                token.ThrowIfCancellationRequested();
                if(PrivacyFilter.Hash(Info.Json(AiSettings.Load(store)))!=plan.Limits)throw new InvalidOperationException("设置发生变化，发送已停止。");
                string day=store.Reserve(settings,packet.InputUpper,packet.OutputUpper);
                plan.Calls++;
                using var timeoutCts=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeoutCts.CancelAfter(timeout);
                ApiAnswer answer;
                try {answer=provider.Send(uri,key,packet,timeoutCts.Token).GetAwaiter().GetResult();}
                catch(Exception)
                {
                    token.ThrowIfCancellationRequested();
                    throw new IOException("模型连接中断或超时。保留预扣预算与本地结果。");
                }
                token.ThrowIfCancellationRequested();
                if(settings.IsDeepSeek && answer.Status!=200 && (attempt+1==max || answer.RetryAfter>30 || !(answer.Status==429 || answer.Status is >=500 and <=599)))
                    throw new IOException(DeepSeek.Failure(answer.Status));
                if(answer.Status is 401 or 403)throw new IOException("认证失败，已停止。请核对服务地址与密钥。");
                if(answer.Status==429 || answer.Status is >=500 and <=599)
                {
                    if(attempt+1==max || answer.RetryAfter>30)throw new IOException("服务繁忙，本批已暂停。");
                    int wait=answer.RetryAfter>0?answer.RetryAfter*1000:400<<attempt;
                    Task.Delay(wait,token).GetAwaiter().GetResult();continue;
                }
                if(answer.Status!=200)throw new IOException("服务未接受请求，HTTP "+answer.Status+"。未转发至其他地址。");
                string json=AiContract.Extract(answer.Body,out plan.Input,out plan.Output);
                store.Settle(settings,day,packet.InputUpper,packet.OutputUpper,plan.Input,plan.Output);
                var validated=AiContract.Parse(json,packet);
                token.ThrowIfCancellationRequested();
                if(!plan.Test && plan.Items.Any(x=>!Fresh(x.Target)))throw new IOException("目录或规则已有更新，本批迟到结果已丢弃。");
                if(PrivacyFilter.Hash(Info.Json(AiSettings.Load(store)))!=plan.Limits)throw new InvalidOperationException("设置已改变，已丢弃迟到的建议。");
                foreach(var item in plan.Items.Where(x=>x.Decision==null))
                {
                    item.Decision=validated[item.Id];
                    if(!plan.Test && !item.Reused)index.Cache(item.Digest,Info.Json(item.Decision));
                }
                return;
            }
        }
    }
}
