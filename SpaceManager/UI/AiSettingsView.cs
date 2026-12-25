using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Globalization;

namespace SpaceManager
{
    public partial class MainWindow
    {
        private static string Units(decimal amount)=>amount.ToString("0.######",CultureInfo.InvariantCulture);
        private static string BudgetCaption(AiLedger ledger)=>"今日已记账  "+ledger.Requests+" 次 · "+ledger.Tokens.ToString("N0")+" 令牌 · "+Units(ledger.Cost)+" 计费单位";
        internal void ConfigureAi()=>ConfigureAiFor(null);
        internal void ConfigureAiFor(Action returnToFile)
        {
            var config=AiSettings.Load(Db);
            var body=new StackPanel();
            var on=new CheckBox{Content="启用文件问答与模型辅助复核",IsChecked=config.Enabled || returnToFile!=null}.Gap(2,8).AddTo(body);
            Ui.Explanation("扫描、浏览、刷新与本机分类均可离线使用。只有主动预览并确认的批次才会发送。服务商可能保留请求日志。","Hint").AddTo(body);
            Ui.Section("服务与密钥").AddTo(body);
            int initial=config.IsDeepSeek && config.Address==DeepSeek.Address && (config.Model==DeepSeek.Flash || config.Model==DeepSeek.Pro) && !config.Strict?0:
                config.Local?2:config.Address=="https://api.openai.com/v1/chat/completions"?1:3;
            var preset=new ComboBox{ItemsSource=new[]{"DeepSeek","OpenAI","本机 Ollama","自定义 HTTPS 服务"},MinHeight=34,SelectedIndex=initial};
            var models=new ComboBox{ItemsSource=new[]{"Flash  ·  日常识别","Pro  ·  复杂目录"},MinHeight=34,SelectedIndex=config.Model==DeepSeek.Pro?1:0};
            AutomationProperties.SetName(preset,"模型服务");AutomationProperties.SetName(models,"DeepSeek 模型");
            var selection=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=2}.AddTo(body);
            preset.Gap(0,0,0,5).AddTo(selection);models.Gap(0,0,5).AddTo(selection);
            var serviceNote=Ui.Explanation("","Hint","Sub",12).Gap(7,0).AddTo(body);
            var custom=new StackPanel().AddTo(body);
            TextBox Input(string label,string value)
            {
                Ui.Explanation(label,"Hint").Gap(9,4).AddTo(custom);
                var field=Ui.Edit(value,label).AddTo(custom);field.MaxLength=360;return field;
            }
            var address=Input("完整接口地址",config.Address);
            var model=Input("模型标识",config.Model);
            var strict=new CheckBox{Content="使用严格 JSON Schema（关闭时采用 JSON 对象）",IsChecked=config.Strict}.Gap(10).AddTo(custom);
            var keyHint=Ui.Explanation("","Hint");
            var getKey=Ui.Btn("获取密钥 ↗",OpenDeepSeekKeys,"Link");
            getKey.ToolTip="在浏览器中打开 DeepSeek 官方密钥管理页";
            getKey.MinHeight=24;getKey.Padding=new Thickness(4,1,4,1);getKey.FontSize=12.5;
            Ui.Pair(keyHint,getKey).Gap(8,4).AddTo(body);
            var secret=new PasswordBox{MaxLength=2048,MinHeight=35,Padding=new Thickness(9,6,8,4),Background=Ui.Color("Paper"),Foreground=Ui.Color("Ink"),
                BorderBrush=Ui.Color("Edge")}.AddTo(body);
            AutomationProperties.SetName(secret,"API 密钥");
            bool Official()=>preset.SelectedIndex==0;
            string ModelId()=>Official()?(models.SelectedIndex==1?DeepSeek.Pro:DeepSeek.Flash):model.Text.Trim();
            void CredentialHint()
            {
                bool same=initial==preset.SelectedIndex && ModelId()==config.Model && address.Text.Trim()==config.Address &&
                    (Official() || strict.IsChecked==config.Strict);
                keyHint.Text=same && config.HasKey(Db)?"密钥已保存，留空沿用当前配置":
                    Official()?"DeepSeek API Key · 请粘贴到下方，仅保存在本机":preset.SelectedIndex==2?"本机密钥（可留空）":"API 密钥";
            }
            void ProviderView()
            {
                models.Visibility=Ui.Show(Official());custom.Visibility=Ui.Show(!Official());selection.Columns=Official()?2:1;
                getKey.Visibility=serviceNote.Visibility=Ui.Show(Official());
                serviceNote.Text=ModelId()+"   ·   JSON 输出   ·   非思考模式\n"+DeepSeek.Address;
                CredentialHint();
            }
            ProviderView();
            Ui.Explanation("密钥由 Windows 当前用户保护。服务、模型或输出格式变更后请重新输入。测试连接只发送虚构样本。","Hint").Gap(7).AddTo(body);
            Ui.Section("分析范围").AddTo(body);
            var mode=new ComboBox{MinHeight=32,ItemsSource=new[]{"只看疑难目录","疑难目录与已识别对象抽查（推荐）","深度分析 · 分页查看各层目录"},
                SelectedIndex=config.Mode=="pending"?0:config.Mode=="deep"?2:1}.AddTo(body);
            Ui.Explanation("候选由本机按容量筛选。默认不发送路径、真实项目名、文件清单和正文。仅传递标准标记、类型和数量分档，以及可核对的软件候选。","Hint").Gap(7).AddTo(body);
            Ui.Section("请求与费用上限").AddTo(body);
            var grid=new System.Windows.Controls.Primitives.UniformGrid{Columns=2}.AddTo(body);
            TextBox Count(string label,string value)
            {
                var field=new StackPanel().Gap(4,4,0,10).AddTo(grid);
                Ui.Explanation(label,"Hint").Gap(0,4).AddTo(field);
                return Ui.Edit(value,label).AddTo(field);
            }
            var per=Count("每批请求上限（含重试）",config.PerRun.ToString());
            var daily=Count("每日请求上限",config.DailyRequests.ToString());
            var tokens=Count("每日令牌上限",config.DailyTokens.ToString());
            var cost=Count("每日金额上限",Units(config.DailyCost));
            var input=Count("每百万输入令牌单价",Units(config.InputPerMillion));
            var output=Count("每百万输出令牌单价",Units(config.OutputPerMillion));
            var hint=Ui.Explanation("","Hint","Sub",12).Gap(6).AddTo(body);
            var fill=Ui.Btn("套用 DeepSeek 建议预算",null,"Link").Gap(6).AddTo(body);
            fill.HorizontalAlignment=HorizontalAlignment.Left;
            void Rates(bool all)
            {
                input.Text=models.SelectedIndex==1?"9":"2";output.Text=models.SelectedIndex==1?"27":"8";
                if(all){per.Text="1";daily.Text="10";tokens.Text="50000";cost.Text="1";}
            }
            void PriceHint()
            {
                fill.Visibility=hint.Visibility=Ui.Show(Official());
                hint.Text="DeepSeek 按人民币估算，建议单价采用 2026-12-23 公布的高峰未命中价。可按实际合同调整。默认每批一次、每日最多 10 次或 5 万令牌，金额上限 1 元。";
            }
            PriceHint();
            fill.Click+=(s,e)=>Rates(true);
            preset.SelectionChanged+=(s,e)=>
            {
                secret.Clear();
                bool original=initial==preset.SelectedIndex;
                if(original)
                {
                    address.Text=config.Address;model.Text=config.Model;strict.IsChecked=config.Strict;
                    models.SelectedIndex=config.Model==DeepSeek.Pro?1:0;
                    input.Text=Units(config.InputPerMillion);output.Text=Units(config.OutputPerMillion);
                }
                else
                {
                    address.Text=preset.SelectedIndex switch{0=>DeepSeek.Address,1=>"https://api.openai.com/v1/chat/completions",
                        2=>"http://127.0.0.1:11434/v1/chat/completions",_=>""};
                    strict.IsChecked=preset.SelectedIndex==1; model.Clear();
                    if(Official())Rates(false);
                    else{input.Text="0";output.Text="0";}
                }
                ProviderView();PriceHint();
            };
            models.SelectionChanged+=(s,e)=>{if(Official()){secret.Clear();Rates(false);ProviderView();}};
            address.TextChanged+=(s,e)=>{secret.Clear();CredentialHint();};
            model.TextChanged+=(s,e)=>CredentialHint();
            strict.Click+=(s,e)=>CredentialHint();
            Ui.Explanation("请求或令牌限额为 0 时禁止发送。按服务商报价填写同一币种的金额，单价未知请同时保留 0，仅允许逐批确认试用。限额按预估量控制，最终费用以服务商账单为准。","Hint").Gap(8).AddTo(body);
            Ui.Explanation(BudgetCaption(Db.Spending()),"Hint","Sub").Gap(12).AddTo(body);
            Ui.Line().AddTo(body);
            var clear=Ui.Row(Ui.Btn("移除密钥",()=>Try(()=>
            {
                if(!Ui.Confirm(this,"移除密钥","将移除本程序保存在当前设备的模型密钥，已发送的请求不受影响。","移除"))return;
                AiSettings.Forget(Db);secret.Clear();Toast("本机密钥已移除。");ConfigureAi();
            }),"Link"),Ui.Btn("清空分析缓存",()=>Try(()=>
            {
                if(!Idle() || !Ui.Confirm(this,"清空分析缓存","已保存的归属更正不受影响。后续复核可能需要重新计费。","清空"))return;
                Index.ClearAi();Toast("本地分析缓存已清空。");
            }),"Link"));
            clear.AddTo(body);
            int Integer(TextBox box)=>int.TryParse(box.Text.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:throw new InvalidDataException("请填写非负整数。");
            decimal Price(TextBox box)=>decimal.TryParse(box.Text.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal n)?n:throw new InvalidDataException("金额请使用非负数字，小数点用英文句点。");
            void Save(int action)
            {
                try
                {
                    var settings=new AiSettings{Enabled=on.IsChecked==true,Local=preset.SelectedIndex==2,Strict=!Official() && strict.IsChecked==true,
                        Address=Official()?DeepSeek.Address:address.Text.Trim(),Model=ModelId(),PerRun=Integer(per),DailyRequests=Integer(daily),DailyTokens=Integer(tokens),
                        InputPerMillion=Price(input),OutputPerMillion=Price(output),DailyCost=Price(cost),Mode=mode.SelectedIndex==0?"pending":mode.SelectedIndex==2?"deep":"balanced"};
                    if(settings.Model!="" || settings.Enabled)settings.Endpoint();
                    if(settings.Model=="" && settings.Address!=config.Address)throw new InvalidDataException("变更服务时请填写模型标识。");
                    if(action!=0)
                    {
                        if(!settings.Enabled)throw new InvalidOperationException("请先勾选上方的「启用文件问答与模型辅助复核」。");
                        settings.Validate(!string.IsNullOrWhiteSpace(secret.Password) || settings.HasKey(Db));
                    }
                    settings.Save(Db,secret.Password.Trim());secret.Clear();
                    HideDrawer();if(Current==PageId.Settings)Reload();
                    if(action==0){Toast("设置已保存。没有发送请求。");returnToFile?.Invoke();return;}
                    if(action==1)PreviewModel(settings,new[]{AnalysisQueue.Example()},true);
                    else SelectForModel(Home.Surface.Selected);
                }
                catch(InvalidOperationException e){Toast(Info.ShortError(e),true);}
                catch(InvalidDataException e){Toast(Info.ShortError(e),true);}
                catch {Toast("未能保存模型设置，请检查密钥存储和输入格式。",true);}
            }
            var footer=Ui.Row(Ui.Btn("保存",()=>Save(0)),Ui.Btn("测试连接…",()=>Save(1)).Gap(0,0,8),
                (returnToFile==null?Ui.Btn("选择目录…",()=>Save(2),"Primary"):Ui.Btn("返回问题",returnToFile,"Flat")).Gap(0,0,8));
            footer.HorizontalAlignment=HorizontalAlignment.Right;
            ShowPanel(returnToFile==null?"模型辅助复核":"配置文件问答",body,footer,550);
        }
        internal async void SelectForModel(string volume,int page=0)
        {
            var config=AiSettings.Load(Db);
            if(!config.Enabled){Toast("请先启用模型辅助并配置预算。");ConfigureAi();return;}
            var disks=Data.Volumes.Where(x=>x.Supported && x.Generation>0).ToArray();
            if(disks.Length==0){Toast("请先在首页建立文件索引，扫描过程不会调用模型。");return;}
            var disk=disks.FirstOrDefault(x=>x.Id==volume)??disks[0];
            var body=new StackPanel();
            var tabs=new WrapPanel().AddTo(body);
            foreach(var drive in disks)Ui.Btn(drive.Name+"  "+Desk.Label(drive),()=>SelectForModel(drive.Id),drive==disk?"Primary":"Quiet").Gap(3,3,0,6).AddTo(tabs);
            Ui.Explanation("以下路径仅在本机显示。请勾选需要复核的目录，下一步将显示最终发送内容。","Hint").Gap(12).AddTo(body);
            var selected=new List<ReviewTarget>();
            var prev=Ui.PageButton("上一页",()=>SelectForModel(disk.Id,page-1));prev.IsEnabled=page>0;
            var next=Ui.PageButton("下一页",()=>SelectForModel(disk.Id,page+1));next.IsEnabled=false;
            var review=Ui.Btn("预览选中项",()=>PreviewModel(config,selected.ToArray(),false),"Primary");review.IsEnabled=false;
            var foot=Ui.Pair(Ui.Row(prev,Ui.Explanation("第 "+(page+1)+" 页","Hint"),next),review);
            ShowPanel("选择模型复核目录",body,foot,625);
            var status=Ui.Explanation("正在查找大目录…","Hint").Gap(8).AddTo(body);
            try
            {
                var data=Data;
                var candidates=await Task.Run(()=>Index.ReviewCandidates(data,disk.Id,config.Mode,page,15,CancellationToken.None));
                if(PaneContent.Content!=body)return;
                next.IsEnabled=candidates.Length>0;
                status.Text=candidates.Length==0?"本页没有可复核的目录。":"本页 "+candidates.Length+" 项 · 已手动纠正的位置优先保留";
                foreach(var target in candidates)
                {
                    string name=Path.GetFileName(target.Path);
                    var box=new CheckBox{Content=Ui.Explanation(Info.Clean(name,80)+"    "+Info.Bytes(target.Bytes),"Body","Ink",14),ToolTip=target.Path}.Gap(12).AddTo(body);
                    AutomationProperties.SetName(box,name);
                    Ui.Explanation(target.Reason+"  ·  "+target.Kind+"  ·  "+target.Files.ToString("N0")+" 个文件","Hint").Gap(3,0,24).AddTo(body);
                    Ui.Explanation(target.Path,"Hint","Dim",12).Gap(3,3,24).AddTo(body);
                    box.Click+=(s,e)=>
                    {
                        if(box.IsChecked==true)selected.Add(target);else selected.Remove(target);
                        review.IsEnabled=selected.Count>0;review.Content="预览选中项（"+selected.Count+"）";
                    };
                }
            }
            catch(Exception e){status.Text=Info.ShortError(e);}
        }
        internal async void ReviewOne(IndexedDetail detail)
        {
            var config=AiSettings.Load(Db);
            if(!config.Enabled || !config.Local && !config.HasKey(Db)){ConfigureAi();return;}
            if(!detail.Directory || !Idle())return;
            var snapshot=Data;
            var current=PaneContent.Content;
            try
            {
                var list=await Task.Run(()=>Index.ReviewCandidates(snapshot,detail.Volume,"deep",0,1,CancellationToken.None,detail.Key));
                if(shuttingDown || current!=PaneContent.Content)return;
                if(list.Length!=1 || list[0].Generation!=detail.Generation || list[0].Revision!=detail.Revision)
                {Toast("目录已变化、受保护或已手动确认，未发送。",true);return;}
                PreviewModel(config,list,false);
            }
            catch(Exception ex){Alert("生成复核摘要失败",ex);}
        }
        private void PreviewModel(AiSettings settings,ReviewTarget[] items,bool test)
        {
            Try(()=>
            {
                if(!Idle())return;
                var queue=new AnalysisQueue(Db,Index);
                var plan=queue.Preview(settings,items,test);
                var panel=new StackPanel();
                Ui.Explanation(test?"本次只使用虚构数据测试连接。":"最终请求预览 · 不包含上一步显示的本机路径。","SectionTitle").AddTo(panel);
                Ui.PathText(settings.Address).Gap().AddTo(panel);
                Ui.Explanation(settings.ServiceName+"  ·  "+settings.Model+"  ·  "+(settings.Local?"本机回环":"外部服务")+"  ·  "+items.Length+" 个目录，复用 "+plan.Reused+" 个结果","Body","Sub").Gap().AddTo(panel);
                if(plan.Packet!=null)
                {
                    int tries=settings.Priced||settings.Local?Math.Min(3,settings.PerRun):Math.Min(1,settings.PerRun);
                    Ui.Explanation("预计每次预扣 "+(plan.Packet.InputUpper+plan.Packet.OutputUpper).ToString("N0")+" 令牌，最多 "+tries+" 次请求。"+
                        (settings.Priced?"估计最多 "+Units(tries*plan.Expected(settings))+(settings.IsDeepSeek?" 元。":" 计费单位。"):"未配置单价，费用未知。"),"Body","Sub",13).Gap(8).AddTo(panel);
                    Ui.Explanation(BudgetCaption(Db.Spending()),"Hint").Gap(6).AddTo(panel);
                    Ui.Explanation("服务端可能留存请求和日志。仅授权下列请求及限定次数的同端点重试。模型没有文件操作权限。","Hint").Gap(8).AddTo(panel);
                    Ui.Section("实际发送的摘要").AddTo(panel);
                    foreach(var target in plan.Packet.Items)
                    {
                        var feature=target.features;
                        Ui.Explanation("编号 "+target.id.Substring(0,8)+"…    "+feature.size_band+"    "+feature.file_count_band+
                            " 个文件\n标记  "+(feature.markers.Length==0?"无":string.Join("、",feature.markers))+
                            "\n文件类型  "+(feature.extensions.Length==0?"无":string.Join("、",feature.extensions))+
                            "\n候选  "+(feature.owner_candidates.Length==0?"无":string.Join("、",feature.owner_candidates))+
                            "  ·  "+AiContract.Chinese(feature.local_kind)+(feature.conflict?"  ·  有冲突":""),"Body","Sub",13).Gap(9).AddTo(panel);
                    }
                    Ui.Section("将发送的 JSON 正文").AddTo(panel);
                    Ui.PathText(plan.Packet.Body).Gap(6).AddTo(panel);
                }
                else Ui.Explanation("全部命中已校验的本机缓存，本次不会发送请求。").Gap(12).AddTo(panel);
                var back=Ui.Btn("返回",()=>{if(test)ConfigureAi();else SelectForModel(items[0].Volume);});
                var send=Ui.Btn(plan.Packet==null?"查看建议":"确认并发送这一批",()=>RunModel(settings,queue,plan),"Primary");
                if(plan.Packet!=null)
                {
                    try{settings.Validate(settings.HasKey(Db));}
                    catch(Exception e){send.IsEnabled=false;Ui.Explanation(Info.ShortError(e),"Body","Red").Gap(10).AddTo(panel);}
                }
                ShowPanel("发送前确认",panel,Ui.Pair(back,send),609);
            });
        }
        private async void RunModel(AiSettings settings,AnalysisQueue queue,ReviewPlan plan)
        {
            if(!Idle())return;
            HideDrawer();
            var response=await Run("复核目录摘要",(token,p)=>
            {
                queue.Execute(settings,plan,plan.Permit,token);
                return plan;
            });
            if(response==null || shuttingDown)return;
            var body=new StackPanel();
            var pending=new List<Suggested>();
            Ui.Explanation((plan.Test?"虚构样本连接测试通过。":"待人工复核 · 未写入任何归属。")+"  请求 "+plan.Calls+" 次，复用 "+plan.Reused+" 项。","SectionTitle").AddTo(body);
            Ui.Explanation("报告用量  "+plan.Input+" 输入 / "+plan.Output+" 输出。未返回用量的请求按预扣记录。","Hint").Gap(8).AddTo(body);
            Ui.Explanation(BudgetCaption(Db.Spending()),"Hint").Gap().AddTo(body);
            var accept=Ui.Btn("确认选中建议",()=>AcceptSuggestions(queue,pending),"Primary");accept.IsEnabled=false;
            foreach(var entry in response.Items)
            {
                var d=entry.Decision;var t=entry.Target;
                var card=new StackPanel();
                var check=new CheckBox{Content=plan.Test?"演示目录":Path.GetFileName(t.Path),IsEnabled=!plan.Test &&
                    d.category!="unknown" && d.category!="shared" && !t.Conflict};
                check.AddTo(card);
                check.Click+=(s,e)=>{if(check.IsChecked==true)pending.Add(entry);else pending.Remove(entry);accept.IsEnabled=pending.Count>0;};
                Ui.Explanation("建议  "+d.KindName+" / "+d.RoleName+(d.candidate=="none"?"":"  ·  "+d.candidate),"Body","Ink").Gap(6).AddTo(card);
                Ui.Explanation("依据  "+d.Explanation+"  ·  自报置信度 "+d.confidence.ToString("P0")+"（不代表准确率）","Hint").Gap(4).AddTo(card);
                if(!plan.Test)
                {
                    Ui.PathText(t.Path).Gap(5).AddTo(card);
                    Ui.Explanation(Info.Bytes(t.Bytes)+"  ·  整个目录，独立子项目与更具体的纠正另行核对。","Hint").Gap(4).AddTo(card);
                    if(t.Conflict || d.category=="shared")Ui.Explanation("存在共享争议，需在归属详情中逐项判断。","Hint").Gap(4).AddTo(card);
                }
                Ui.Card(card,12).Gap(10).AddTo(body);
            }
            ShowPanel(plan.Test?"连接测试":"模型建议",body,plan.Test?Ui.Btn("返回设置",ConfigureAi):Ui.Pair(Ui.Btn("放弃本批",HideDrawer),accept),573);
        }
        private async void AcceptSuggestions(AnalysisQueue queue,List<Suggested> pending)
        {
            if(pending.Count==0 || !Idle())return;
            var selected=pending.ToArray();
            if(selected.Any(a=>selected.Any(b=>a!=b && Ntfs.Under(a.Target.Path,b.Target.Path))))
            {Toast("选择的目录有包含关系。请分别确认父目录和子目录。",true);return;}
            if(!Ui.Confirm(this,"将选中建议记为本机分类","共 "+selected.Length+" 个目录，涉及 "+Info.Bytes(selected.Sum(x=>x.Target.Bytes))+"。可在设置中整批撤销。不会改变原文件和操作权限。","保存归属"))return;
            try
            {
                string batch=Guid.NewGuid().ToString("N");
                var changes=new List<(IndexedDetail,ReviewRule)>();
                foreach(var item in selected)
                {
                    var t=item.Target;var answer=item.Decision;
                    if(!queue.Fresh(t))throw new IOException("位置或规则已更新，请重新复核。");
                    var detail=Index.Detail(Data.Drive(t.Volume),t.Key,t.Path);
                    t.Candidates.TryGetValue(answer.candidate,out var candidate);
                    bool attach=(answer.category=="application" || answer.category=="game") && !string.IsNullOrEmpty(candidate);
                    var rule=new ReviewRule{Key=t.Key,Volume=t.Volume,Subtree=true,Kind=answer.KindName,Role=answer.RoleName,
                        Owner=attach?candidate:"review:"+Info.Id(t.Volume+"|"+t.Key),Title=attach?ObjectName(candidate):Path.GetFileName(t.Path),
                        Association=attach?"":candidate??"",Origin="人工复核模型建议",Batch=batch};
                    changes.Add((detail,rule));
                }
                await ApplyReviews(changes.ToArray());
            }
            catch(Exception e){Alert("未采用本批建议",e);}
        }
    }
}
