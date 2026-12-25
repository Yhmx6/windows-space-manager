using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace SpaceManager.Tests
{
    internal static partial class Program
    {
        private sealed class DeepSeekStub:IClassificationProvider
        {
            internal int Status=200,Count;
            internal string Secret;
            public Task<ApiAnswer> Send(Uri address,string key,AiPacket packet,CancellationToken token)
            {
                Count++;
                Eq(address.AbsoluteUri,DeepSeek.Address);
                Eq(key,Secret);
                Require(!packet.Body.Contains(Secret));
                var payload=AiContract.Json(packet.Body);
                Require(payload.ContainsKey("max_tokens") && !payload.ContainsKey("max_completion_tokens") &&
                    !payload.ContainsKey("tools") && !payload.ContainsKey("store"));
                Eq((string)((Dictionary<string,object>)payload["thinking"])["type"],"disabled");
                Eq((string)((Dictionary<string,object>)payload["response_format"])["type"],"json_object");
                Eq((string)payload["model"],DeepSeek.Flash);
                var content=Info.Json(new{request_id=packet.RequestId,decisions=packet.Items.Select(x=>Reply(x.id)).ToArray()});
                return Task.FromResult(new ApiAnswer{Status=Status,Body=Envelope(content)});
            }
        }
        private static void DeepSeekTests()
        {
            using var db=new Store(Dir("模拟协议"));
            var options=AiSettings.Load(db);
            var secret="test-"+Guid.NewGuid().ToString("N");
            var provider=new DeepSeekStub{Secret=secret};
            var queue=new AnalysisQueue(db,new FileIndex(db),provider);
            ReviewPlan Prepare()=>queue.Preview(options,new[]{AnalysisQueue.Example()},true);
            Case("DS-01 • 默认 Flash 未开启，预览无请求，协议参数与鉴权正确",()=>
            {
                Eq(options.ServiceName,"DeepSeek");Eq(options.Model,"deepseek-flash");
                Require(!options.Enabled && !options.Strict && !options.Local);
                Require(!DeepSeek.Matches("https://api.deepseek.com.example.invalid/chat/completions") && !DeepSeek.Matches("http://api.deepseek.com/chat/completions"));
                var before=Prepare();Blocked(()=>queue.Execute(options,before,before.Permit,default));
                Eq(provider.Count,0);
                options.Enabled=true;options.Save(db,secret);
                var plan=Prepare();Require(plan.Packet.Body.Contains("示例 JSON"));
                Eq(provider.Count,0);
                queue.Execute(options,plan,plan.Permit,default);
                Eq(provider.Count,1);Eq(plan.Items.Single().Decision.category,"project");
                Eq(db.Spending().Requests,1);Eq(db.Spending().Tokens,268L);
                Require(db.Spending().Cost>0 && db.Spending().Cost<=plan.Expected(options));
                Eq(db.Jobs().Count,0);
            });
            Case("DS-02 • 余额不足、限流、空白输出和密钥隔离",()=>
            {
                foreach(int status in new[]{402,429,422})
                {
                    provider.Status=status;var plan=Prepare();
                    try{queue.Execute(options,plan,plan.Permit,default);throw new Exception("应拒绝错误状态");}
                    catch(IOException e){Require(e.Message.Contains("DeepSeek") && !e.Message.Contains(secret));}
                    Eq(plan.Calls,1);
                }
                Blocked(()=>AiContract.Extract(Envelope("   "),out _,out _));
                var pro=DeepSeek.Default();pro.Model=DeepSeek.Pro;
                Require(!pro.HasKey(db));
                var another=DeepSeek.Default();another.Address="https://example.invalid/v1/chat/completions";
                Require(!another.HasKey(db) && !another.IsDeepSeek);
                Eq(db.Jobs().Count,0);AiSettings.Forget(db);
            });
            Case("DS-03 • 旧版已选服务与已设预算不会被默认值覆盖",()=>
            {
                var old=LocalConfig();old.PerRun=0;old.Save(db,"");
                var after=AiSettings.Load(db);
                Eq(after.Address,old.Address);Eq(after.Model,old.Model);Eq(after.PerRun,0);
                Require(after.Local && !after.IsDeepSeek);
            });
        }
        private static void WelcomeTests()
        {
            var app=IsolatedApp();
            try
            {
                Case("WELCOME-01 • 首次可选盘，离线可跳过，重启不重复询问",()=>
                {
                    var dir=Dir("首启跳过");
                    var db=new Store(dir);var data=ReferenceData();
                    data.Apps.Clear();data.Whole=false;
                    foreach(var v in data.Volumes){v.Whole=false;v.Breakdown.Clear();v.Other=0;v.Measured=0;v.SweepTime=0;}
                    db.SaveSnapshot(data);
                    var w=QAWindow(db);
                    try
                    {
                        w.Width=1360;w.Height=720;Pump(120);Require(w.OfferWelcome());Pump();
                        Require(w.WelcomeLayer.IsVisible && w.WelcomeSave.IsEnabled && w.WelcomeSkip.IsEnabled && w.WelcomeDisk.Items.Count>1);
                        Shot(w.Frame,"first-launch");
                        w.Home.Surface.ToggleNight();Pump(120);w.Width=840;w.Height=545;Pump(190);Shot(w.Frame,"first-launch-compact");
                        foreach(var button in new[]{w.WelcomeSave,w.WelcomeSkip})
                        {
                            var pt=button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),w.Frame);
                            Require(pt.Y<w.Frame.ActualHeight-20 && pt.X>0 && pt.X<w.Frame.ActualWidth);
                        }
                        Click(w.WelcomeSkip);Pump();
                        Require(!w.WelcomeLayer.IsVisible && !w.Shade.IsVisible && w.ContentArea.IsEnabled);
                        Require(!AiSettings.Load(db).Enabled && !File.Exists(AiSettings.Credential(db)));
                        Eq(db.Spending().Requests,0);
                    }
                    finally {w.ForceExit();Pump();}
                    w=QAWindow(new Store(dir));
                    try{Require(!w.OfferWelcome());}finally{w.ForceExit();Pump();}
                });
                Case("WELCOME-02 • 本地首屏可直接选全部磁盘，不出现凭据框，不自动联网",()=>
                {
                    var db=new Store(Dir("首启选择"));db.SaveSnapshot(ReferenceData());var w=QAWindow(db);
                    try
                    {
                        Require(w.OfferWelcome());Require(!Descendants<PasswordBox>(w.WelcomeLayer).Any());
                        w.WelcomeDisk.SelectedIndex=w.WelcomeDisk.Items.Count-1;Pump();
                        Require(w.WelcomeSave.Content.ToString().Contains("全部"));Click(w.WelcomeSave);Pump();
                        Require(w.Home.Surface.IsCombined && !w.OfferWelcome());Eq(db.Spending().Requests,0);
                        Eq(db.Jobs().Count,0);
                        string key="test-"+Guid.NewGuid().ToString("N");
                        var c=DeepSeek.Default();c.Enabled=true;c.Save(db,key);
                        Eq(AiSettings.Load(db).Key(db),key);Require(!db.Get("aiProfile").Contains(key));AiSettings.Forget(db);
                    }
                    finally{w.ForceExit();Pump();}
                });
                Case("WELCOME-03 • 已配置用户保留选择，手动可切换 DeepSeek Flash / Pro",()=>
                {
                    var db=new Store(Dir("旧服务"));db.SaveSnapshot(ReferenceData());LocalConfig().Save(db,"");
                    var w=QAWindow(db);
                    try
                    {
                        if(w.OfferWelcome())Click(w.WelcomeSkip);
                        w.ConfigureAi();Pump(110);
                        ComboBox Select(string label)=>Descendants<ComboBox>(w.PaneContent).First(c=>AutomationProperties.GetName(c)==label);
                        var service=Select("模型服务");Eq(service.SelectedIndex,2);service.SelectedIndex=0;Pump();
                        var model=Select("DeepSeek 模型");Require(model.IsVisible);model.SelectedIndex=1;Pump();
                        var btn=Descendants<Button>(w.PaneFoot).Single(x=>AutomationProperties.GetName(x)=="保存");
                        Click(btn);var c=AiSettings.Load(db);Require(c.IsDeepSeek && !c.Strict && c.Model==DeepSeek.Pro);
                        Eq(db.Spending().Requests,0);
                    }
                    finally {w.ForceExit();Pump();}
                });
            }
            finally{app.Shutdown();}
        }
    }
}
